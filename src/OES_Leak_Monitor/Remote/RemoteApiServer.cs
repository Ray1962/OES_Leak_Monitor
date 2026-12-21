using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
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
    private readonly object _gate = new();
    private HttpListener? _listener;
    private CancellationTokenSource? _streams;
    private int _openStreams;
    private long _lastContactTicks;   // UTC ticks; 0 = never

    public RemoteApiServer(IRemoteApiSource source, RemoteEventHub hub, Action<string, Exception?>? log = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _hub = hub ?? throw new ArgumentNullException(nameof(hub));
        _log = log;
    }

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
