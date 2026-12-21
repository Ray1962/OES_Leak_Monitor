using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OesLeakMonitor.RemoteClient;

namespace OES_Leak_Monitor.Remote;

/// <summary>What the server reports; the App implements it over its latest state.</summary>
public interface IRemoteApiSource
{
    StatusDto Status();
    GoldenRunListDto GoldenRuns();
}

/// <summary>
/// The Remote API's HTTP side: <c>HttpListener</c> on <c>http://localhost:{port}/</c> only
/// (docs/dev/remote-api-plan.md). It reads, it does not compute — every answer comes from the
/// <see cref="IRemoteApiSource"/> or the <see cref="RemoteEventHub"/>, built elsewhere. Nothing a
/// request does can block the acquisition thread: the hub never waits on a client.
/// </summary>
public sealed class RemoteApiServer : IDisposable
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(15);

    private readonly IRemoteApiSource _source;
    private readonly RemoteEventHub _hub;
    private readonly Action<string, Exception?>? _log;
    private readonly IRemoteCommands? _commands;
    private readonly Func<string?> _token;
    private readonly Action<string>? _onUnauthorized;
    private readonly object _gate = new();
    private HttpListener? _listener;
    private CancellationTokenSource? _streams;
    private int _openStreams;
    private long _lastContactTicks;   // UTC ticks; 0 = never

    /// <param name="commands">Carries out POSTed commands; null for a read-only server, which
    /// then answers every command path 404.</param>
    /// <param name="token">The current bearer token. Read per request, so a new token takes effect
    /// without a restart. Null or empty: no command is accepted.</param>
    /// <param name="onUnauthorized">Told the path of each command refused for its token.</param>
    public RemoteApiServer(IRemoteApiSource source, RemoteEventHub hub, IRemoteCommands? commands = null,
                           Func<string?>? token = null, Action<string, Exception?>? log = null,
                           Action<string>? onUnauthorized = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _hub = hub ?? throw new ArgumentNullException(nameof(hub));
        _commands = commands;
        _token = token ?? (() => null);
        _log = log;
        _onUnauthorized = onUnauthorized;
    }

    private static readonly Dictionary<string, RemoteCommandKind> CommandPaths = new()
    {
        ["/api/v1/device/connect"] = RemoteCommandKind.Connect,
        ["/api/v1/device/disconnect"] = RemoteCommandKind.Disconnect,
        ["/api/v1/acquisition/start"] = RemoteCommandKind.Start,
        ["/api/v1/acquisition/stop"] = RemoteCommandKind.Stop,
        ["/api/v1/goldenrun/select"] = RemoteCommandKind.SelectGoldenRun,
        ["/api/v1/goldenrun/capture"] = RemoteCommandKind.CaptureGoldenRun,
        ["/api/v1/goldenrun/capture/cancel"] = RemoteCommandKind.CancelCapture,
        ["/api/v1/alarm/acknowledge"] = RemoteCommandKind.Acknowledge,
        ["/api/v1/runtime/reset"] = RemoteCommandKind.Reset,
    };

    public bool IsListening
    {
        get { lock (_gate) return _listener?.IsListening == true; }
    }

    public int Port { get; private set; }

    /// <summary>Number of event streams currently open.</summary>
    public int OpenStreams => Volatile.Read(ref _openStreams);

    /// <summary>When a client last made a request or held a stream open; null if never.</summary>
    public DateTimeOffset? LastContact
    {
        get
        {
            long t = Interlocked.Read(ref _lastContactTicks);
            return t == 0 ? null : new DateTimeOffset(t, TimeSpan.Zero).ToLocalTime();
        }
    }

    /// <summary>Starts listening. Throws (and stays stopped) if the port cannot be bound.</summary>
    public void Start(int port)
    {
        lock (_gate)
        {
            StopLocked();
            var listener = new HttpListener();
            // "localhost", not "+" or "*": binds loopback only and needs no URL ACL, so it runs
            // as a normal user. Nothing on the network can reach it.
            listener.Prefixes.Add($"http://localhost:{port.ToString(CultureInfo.InvariantCulture)}/");
            try
            {
                listener.Start();
            }
            catch
            {
                listener.Close();
                throw;
            }
            _listener = listener;
            _streams = new CancellationTokenSource();
            Port = port;
            _ = Task.Run(() => AcceptLoop(listener));
        }
    }

    public void Stop()
    {
        lock (_gate) StopLocked();
    }

    /// <summary>Ends every open event stream but keeps listening — clients reconnect. For tests
    /// and for a hub reset; a normal stop goes through <see cref="Stop"/>.</summary>
    public void DropStreams()
    {
        lock (_gate)
        {
            if (_listener is null) return;
            _streams?.Cancel();
            _streams = new CancellationTokenSource();   // streams opened from now on use this one
        }
    }

    private void StopLocked()
    {
        _streams?.Cancel();
        _streams = null;
        var l = _listener;
        _listener = null;
        if (l is null) return;
        try { l.Stop(); } catch (ObjectDisposedException) { }
        l.Close();
    }

    public void Dispose() => Stop();

    private async Task AcceptLoop(HttpListener listener)
    {
        while (listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;   // stopped
            }
            CancellationToken token;
            lock (_gate) token = _streams?.Token ?? new CancellationToken(canceled: true);
            _ = Task.Run(() => Handle(ctx, token));
        }
    }

    private async Task Handle(HttpListenerContext ctx, CancellationToken streamToken)
    {
        Touch();
        var req = ctx.Request;
        var res = ctx.Response;
        try
        {
            string path = req.Url?.AbsolutePath.TrimEnd('/') ?? "";
            switch (path)
            {
                case "/api/v1/status":
                    if (!await RequireGet(req, res).ConfigureAwait(false)) return;
                    await WriteJson(res, 200, _source.Status()).ConfigureAwait(false);
                    return;
                case "/api/v1/goldenruns":
                    if (!await RequireGet(req, res).ConfigureAwait(false)) return;
                    await WriteJson(res, 200, _source.GoldenRuns()).ConfigureAwait(false);
                    return;
                case "/api/v1/events":
                    if (!await RequireGet(req, res).ConfigureAwait(false)) return;
                    await StreamEvents(req, res, streamToken).ConfigureAwait(false);
                    return;
                default:
                    if (_commands is not null && CommandPaths.TryGetValue(path, out var kind))
                    {
                        await Command(req, res, path, kind).ConfigureAwait(false);
                        return;
                    }
                    await WriteError(res, 404, RemoteErrorCodes.NotFound, $"No resource at {path}.").ConfigureAwait(false);
                    return;
            }
        }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or IOException)
        {
            // The client went away mid-response. Nothing to tell it.
        }
        catch (Exception ex)
        {
            _log?.Invoke("RemoteApi_RequestFailed", ex);
            try { await WriteError(res, 500, RemoteErrorCodes.Internal, ex.Message).ConfigureAwait(false); }
            catch { /* the response may already be under way */ }
        }
        finally
        {
            try { res.Close(); } catch { /* already closed */ }
        }
    }

    private async Task Command(HttpListenerRequest req, HttpListenerResponse res, string path, RemoteCommandKind kind)
    {
        if (req.HttpMethod != "POST")
        {
            res.AddHeader("Allow", "POST");
            await WriteError(res, 405, RemoteErrorCodes.MethodNotAllowed, $"{req.HttpMethod} is not allowed here; use POST.")
                .ConfigureAwait(false);
            return;
        }
        if (!Authorized(req.Headers["Authorization"]))
        {
            _onUnauthorized?.Invoke(path);
            await WriteError(res, 401, RemoteErrorCodes.Unauthorized,
                "Missing or wrong token: send 'Authorization: Bearer <token>' with the token from the Configuration tab.")
                .ConfigureAwait(false);
            return;
        }

        RemoteCommand command;
        try
        {
            string body;
            using (var reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Utf8))
                body = await reader.ReadToEndAsync().ConfigureAwait(false);
            command = Parse(kind, body);
        }
        catch (JsonException ex)
        {
            await WriteError(res, 400, RemoteErrorCodes.BadRequest, $"Body is not valid JSON: {ex.Message}").ConfigureAwait(false);
            return;
        }

        var result = await _commands!.ExecuteAsync(command, CancellationToken.None).ConfigureAwait(false);
        if (result.Succeeded)
            await WriteJson(res, result.HttpStatus, result.Status).ConfigureAwait(false);
        else
            await WriteBody(res, result.HttpStatus, RemoteJson.Serialize(new ErrorResponse
            {
                Error = new ErrorDto { Code = result.ErrorCode!, Message = result.Message ?? "" },
                Status = result.Status,
            })).ConfigureAwait(false);
    }

    private static RemoteCommand Parse(RemoteCommandKind kind, string body)
    {
        bool empty = string.IsNullOrWhiteSpace(body);
        switch (kind)
        {
            case RemoteCommandKind.SelectGoldenRun:
            {
                var r = empty ? new SelectGoldenRunRequest() : RemoteJson.Deserialize<SelectGoldenRunRequest>(body) ?? new();
                return new RemoteCommand(kind, Name: r.Name);
            }
            case RemoteCommandKind.CaptureGoldenRun:
            {
                var r = empty ? new CaptureGoldenRunRequest() : RemoteJson.Deserialize<CaptureGoldenRunRequest>(body) ?? new();
                return new RemoteCommand(kind, Name: r.Name, Seconds: r.Seconds, OnLoss: r.OnLoss);
            }
            case RemoteCommandKind.Reset:
            {
                var r = empty ? new ResetRuntimeRequest() : RemoteJson.Deserialize<ResetRuntimeRequest>(body) ?? new();
                return new RemoteCommand(kind, ClearAlarms: r.ClearAlarms, Reason: r.Reason);
            }
            default:
                if (!empty) JsonDocument.Parse(body).Dispose();   // still has to be JSON if sent
                return new RemoteCommand(kind);
        }
    }

    /// <summary>Constant-time comparison, so the time a wrong guess takes says nothing about
    /// how much of it was right.</summary>
    private bool Authorized(string? header)
    {
        string? expected = _token();
        if (string.IsNullOrEmpty(expected) || header is null) return false;
        const string scheme = "Bearer ";
        if (!header.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) return false;
        byte[] given = Utf8.GetBytes(header.Substring(scheme.Length).Trim());
        byte[] want = Utf8.GetBytes(expected);
        return CryptographicOperations.FixedTimeEquals(given, want);
    }

    private static async Task<bool> RequireGet(HttpListenerRequest req, HttpListenerResponse res)
    {
        if (req.HttpMethod == "GET") return true;
        res.AddHeader("Allow", "GET");
        await WriteError(res, 405, RemoteErrorCodes.MethodNotAllowed, $"{req.HttpMethod} is not allowed here.")
            .ConfigureAwait(false);
        return false;
    }

    private async Task StreamEvents(HttpListenerRequest req, HttpListenerResponse res, CancellationToken streamToken)
    {
        long? lastId = long.TryParse(req.Headers["Last-Event-ID"], NumberStyles.Integer,
                                     CultureInfo.InvariantCulture, out long id) ? id : null;
        bool samples = req.QueryString["samples"] is "1" or "true";

        res.StatusCode = 200;
        res.ContentType = "text/event-stream; charset=utf-8";
        res.AddHeader("Cache-Control", "no-cache");
        res.SendChunked = true;
        var output = res.OutputStream;

        using var sub = _hub.Subscribe(lastId, samples);
        Interlocked.Increment(ref _openStreams);
        try
        {
            if (sub.Resync)
                await Send(output, $"event: {RemoteEventTypes.Resync}\ndata: {{}}\n\n", streamToken).ConfigureAwait(false);
            foreach (var f in sub.Backlog)
                await Send(output, f.ToSse(), streamToken).ConfigureAwait(false);
            // Headers must reach the client even when there is nothing to send yet.
            await Send(output, ": connected\n\n", streamToken).ConfigureAwait(false);

            while (!streamToken.IsCancellationRequested)
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(streamToken);
                wait.CancelAfter(KeepAlive);
                RemoteEventFrame? frame = null;
                try
                {
                    if (!await sub.Reader.WaitToReadAsync(wait.Token).ConfigureAwait(false)) return;   // dropped by the hub
                    sub.Reader.TryRead(out frame);
                }
                catch (OperationCanceledException) when (!streamToken.IsCancellationRequested)
                {
                    // Keep-alive: a write to a client that has gone is how we find out it has.
                }
                await Send(output, frame?.ToSse() ?? ": ping\n\n", streamToken).ConfigureAwait(false);
                Touch();
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            Interlocked.Decrement(ref _openStreams);
        }
    }

    private static async Task Send(Stream output, string text, CancellationToken ct)
    {
        byte[] bytes = Utf8.GetBytes(text);
        await output.WriteAsync(bytes, ct).ConfigureAwait(false);
        await output.FlushAsync(ct).ConfigureAwait(false);
    }

    private static Task WriteJson<T>(HttpListenerResponse res, int status, T body) =>
        WriteBody(res, status, RemoteJson.Serialize(body));

    private static Task WriteError(HttpListenerResponse res, int status, string code, string message) =>
        WriteBody(res, status, RemoteJson.Serialize(new ErrorResponse { Error = new ErrorDto { Code = code, Message = message } }));

    private static async Task WriteBody(HttpListenerResponse res, int status, string json)
    {
        byte[] bytes = Utf8.GetBytes(json);
        res.StatusCode = status;
        res.ContentType = "application/json; charset=utf-8";
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
    }

    private void Touch() => Interlocked.Exchange(ref _lastContactTicks, DateTime.UtcNow.Ticks);
}
