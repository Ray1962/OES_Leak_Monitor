using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OesLeakMonitor.RemoteClient;

/// <summary>An error response from the App: its HTTP status and the stable <see cref="Code"/>.</summary>
public sealed class RemoteApiException : Exception
{
    public RemoteApiException(int statusCode, string code, string message, StatusDto? status = null) : base(message)
    {
        StatusCode = statusCode;
        Code = code;
        Status = status;
    }

    public int StatusCode { get; }

    /// <summary>One of <see cref="RemoteErrorCodes"/>.</summary>
    public string Code { get; }

    /// <summary>For a refused or timed-out command: the App's status at that moment.</summary>
    public StatusDto? Status { get; }
}

/// <summary>
/// Client for the OES Leak Monitor Remote API (<c>http://localhost:5180/</c> by default).
/// <code>
/// Dim client As New OesRemoteClient(New Uri("http://localhost:5180/"))
/// Dim status = Await client.GetStatusAsync()
/// Await client.ListenAsync(Sub(e) Console.WriteLine(e.Type), includeSamples:=False, ct)
/// client.Token = "…"   ' from the App's Configuration tab; needed for commands only
/// Await client.StartAcquisitionAsync()
/// </code>
/// Every command returns once its effect has appeared in the App (the status it returns already
/// shows it), except <see cref="CaptureGoldenRunAsync"/>, which returns when the capture has
/// begun; its outcome arrives as a <c>goldenRunCaptureFinished</c> event. A command the App
/// refuses throws <see cref="RemoteApiException"/> with one of <see cref="RemoteErrorCodes"/>.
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

    /// <summary>The bearer token for commands, as shown on the App's Configuration tab.
    /// Queries and the event stream do not need it.</summary>
    public string? Token { get; set; }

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

    public Task<StatusDto> ConnectAsync(CancellationToken cancellationToken = default) =>
        PostAsync("api/v1/device/connect", null, cancellationToken);

    public Task<StatusDto> DisconnectAsync(CancellationToken cancellationToken = default) =>
        PostAsync("api/v1/device/disconnect", null, cancellationToken);

    public Task<StatusDto> StartAcquisitionAsync(CancellationToken cancellationToken = default) =>
        PostAsync("api/v1/acquisition/start", null, cancellationToken);

    public Task<StatusDto> StopAcquisitionAsync(CancellationToken cancellationToken = default) =>
        PostAsync("api/v1/acquisition/stop", null, cancellationToken);

    /// <summary>Makes a stored Golden Run the active baseline.</summary>
    public Task<StatusDto> SelectGoldenRunAsync(string name, CancellationToken cancellationToken = default) =>
        PostAsync("api/v1/goldenrun/select", new SelectGoldenRunRequest { Name = name }, cancellationToken);

    /// <summary>Begins a Golden Run capture; returns when it has begun (HTTP 202).</summary>
    /// <param name="name">Name to store the run under.</param>
    /// <param name="seconds">5–600; null for the App's configured length.</param>
    /// <param name="onLoss"><see cref="RemoteOnLoss.KeepOld"/> (null = default) or <see cref="RemoteOnLoss.Replace"/>.</param>
    /// <param name="cancellationToken">Cancels the request, not the capture.</param>
    public Task<StatusDto> CaptureGoldenRunAsync(string name, double? seconds = null, string? onLoss = null,
                                                 CancellationToken cancellationToken = default) =>
        PostAsync("api/v1/goldenrun/capture",
                  new CaptureGoldenRunRequest { Name = name, Seconds = seconds, OnLoss = onLoss }, cancellationToken);

    public Task<StatusDto> CancelGoldenRunCaptureAsync(CancellationToken cancellationToken = default) =>
        PostAsync("api/v1/goldenrun/capture/cancel", null, cancellationToken);

    public Task<StatusDto> AcknowledgeAlarmAsync(CancellationToken cancellationToken = default) =>
        PostAsync("api/v1/alarm/acknowledge", null, cancellationToken);

    /// <summary>Resets the run's statistics; with <paramref name="clearAlarms"/>, also latched alarms,
    /// which needs a <paramref name="reason"/> (it goes into the App's log).</summary>
    public Task<StatusDto> ResetRuntimeAsync(bool clearAlarms = false, string? reason = null,
                                             CancellationToken cancellationToken = default) =>
        PostAsync("api/v1/runtime/reset", new ResetRuntimeRequest { ClearAlarms = clearAlarms, Reason = reason }, cancellationToken);

    private async Task<StatusDto> PostAsync(string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_base, path))
        {
            Content = new StringContent(body is null ? "" : RemoteJson.Serialize(body), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrEmpty(Token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw Error((int)response.StatusCode, text);
        return RemoteJson.Deserialize<StatusDto>(text)
               ?? throw new RemoteApiException((int)response.StatusCode, RemoteErrorCodes.Internal, "Empty response body.");
    }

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
            var r = RemoteJson.Deserialize<ErrorResponse>(body);
            var e = r?.Error;
            if (e is not null && e.Code.Length > 0) return new RemoteApiException(status, e.Code, e.Message, r!.Status);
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
