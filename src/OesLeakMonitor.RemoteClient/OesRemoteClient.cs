using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OesLeakMonitor.RemoteClient;

/// <summary>An error response from the App: its HTTP status and the stable <see cref="Code"/>.</summary>
public sealed class RemoteApiException : Exception
{
    public RemoteApiException(int statusCode, string code, string message) : base(message)
    {
        StatusCode = statusCode;
        Code = code;
    }

    public int StatusCode { get; }

    /// <summary>One of <see cref="RemoteErrorCodes"/>.</summary>
    public string Code { get; }
}

/// <summary>
/// Client for the OES Leak Monitor Remote API (<c>http://localhost:5180/</c> by default).
/// <code>
/// Dim client As New OesRemoteClient(New Uri("http://localhost:5180/"))
/// Dim status = Await client.GetStatusAsync()
/// Await client.ListenAsync(Sub(e) Console.WriteLine(e.Type), includeSamples:=False, ct)
/// </code>
/// </summary>
public sealed class OesRemoteClient
{
    private readonly HttpClient _http;
    private readonly Uri _base;

    /// <param name="baseAddress">The App's address, e.g. <c>http://localhost:5180/</c>.</param>
    /// <param name="http">An <see cref="HttpClient"/> to use; a new one when null. Its timeout
    /// does not apply to <see cref="ListenAsync"/>, which runs until cancelled.</param>
    public OesRemoteClient(Uri baseAddress, HttpClient? http = null)
    {
        if (baseAddress is null) throw new ArgumentNullException(nameof(baseAddress));
        _base = baseAddress.AbsoluteUri.EndsWith("/", StringComparison.Ordinal)
            ? baseAddress
            : new Uri(baseAddress.AbsoluteUri + "/");
        _http = http ?? new HttpClient();
    }

    /// <summary>How long <see cref="ListenAsync"/> waits before reconnecting after the stream breaks.</summary>
    public TimeSpan ReconnectDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>The id of the last event received; sent as <c>Last-Event-ID</c> on reconnect so
    /// nothing published while the connection was down is missed.</summary>
    public long? LastEventId { get; set; }

    /// <summary>Raised (on the listening thread) each time the event stream breaks, before the
    /// client waits <see cref="ReconnectDelay"/> and reconnects.</summary>
    public event EventHandler<Exception?>? Disconnected;

    public Task<StatusDto> GetStatusAsync(CancellationToken cancellationToken = default) =>
        GetAsync<StatusDto>("api/v1/status", cancellationToken);

    public Task<GoldenRunListDto> GetGoldenRunsAsync(CancellationToken cancellationToken = default) =>
        GetAsync<GoldenRunListDto>("api/v1/goldenruns", cancellationToken);

    private async Task<T> GetAsync<T>(string path, CancellationToken ct)
    {
        using var response = await _http.GetAsync(new Uri(_base, path), ct).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw Error((int)response.StatusCode, body);
        return RemoteJson.Deserialize<T>(body)
               ?? throw new RemoteApiException((int)response.StatusCode, RemoteErrorCodes.Internal, "Empty response body.");
    }

    private static RemoteApiException Error(int status, string body)
    {
        try
        {
            var e = RemoteJson.Deserialize<ErrorResponse>(body)?.Error;
            if (e is not null && e.Code.Length > 0) return new RemoteApiException(status, e.Code, e.Message);
        }
        catch (JsonException)
        {
        }
        return new RemoteApiException(status, RemoteErrorCodes.Internal, $"HTTP {status}");
    }

    /// <summary>
    /// Receives events until <paramref name="cancellationToken"/> is cancelled, reconnecting
    /// whenever the stream breaks (the App restarting, the API switched off and on) and resuming
    /// after <see cref="LastEventId"/>. <paramref name="onEvent"/> is called on the listening
    /// thread, one event at a time, in order. A <c>resync</c> event means events were missed
    /// beyond what the App still holds: re-read <see cref="GetStatusAsync"/>. Returns when cancelled.
    /// </summary>
    public async Task ListenAsync(Action<RemoteEvent> onEvent, bool includeSamples = false,
                                  CancellationToken cancellationToken = default)
    {
        if (onEvent is null) throw new ArgumentNullException(nameof(onEvent));
        while (!cancellationToken.IsCancellationRequested)
        {
            Exception? failure = null;
            try
            {
                await ReadStreamAsync(onEvent, includeSamples, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (cancellationToken.IsCancellationRequested &&
                                       (ex is OperationCanceledException || ex is IOException ||
                                        ex is ObjectDisposedException || ex is HttpRequestException))
            {
                return;
            }
            catch (Exception ex) when (ex is IOException || ex is HttpRequestException ||
                                       ex is RemoteApiException || ex is ObjectDisposedException)
            {
                failure = ex;
            }
            if (cancellationToken.IsCancellationRequested) return;
            Disconnected?.Invoke(this, failure);
            try
            {
                await Task.Delay(ReconnectDelay, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task ReadStreamAsync(Action<RemoteEvent> onEvent, bool includeSamples, CancellationToken ct)
    {
        var uri = new Uri(_base, includeSamples ? "api/v1/events?samples=1" : "api/v1/events");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (LastEventId is { } last) request.Headers.TryAddWithoutValidation("Last-Event-ID", last.ToString(System.Globalization.CultureInfo.InvariantCulture));
        // The stream outlives any HttpClient.Timeout; only the token ends it.
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw Error((int)response.StatusCode, await response.Content.ReadAsStringAsync().ConfigureAwait(false));

        using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        // ReadLineAsync takes no token on netstandard2.0: closing the stream is what unblocks it.
        using var reg = ct.Register(() => stream.Dispose());
        var parser = new SseParser();
        while (true)
        {
            string? line = await reader.ReadLineAsync().ConfigureAwait(false);
            if (line is null) throw new IOException("The event stream ended.");
            if (parser.Feed(line) is not { } message) continue;

            var e = RemoteJson.Deserialize<RemoteEvent>(message.Data) ?? new RemoteEvent();
            if (string.IsNullOrEmpty(e.Type)) e.Type = message.Event;
            if (message.Id is { } idText && long.TryParse(idText, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out long id))
            {
                e.Id = id;
                LastEventId = id;
            }
            onEvent(e);
        }
    }
}
