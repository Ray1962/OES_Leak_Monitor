using System.Globalization;
using System.Text.Json;
using System.Threading.Channels;
using OesLeakMonitor.RemoteClient;

namespace OES_Leak_Monitor.Remote;

/// <summary>
/// One event as it goes out on <c>/api/v1/events</c>: its number, its type and the serialized
/// envelope <c>{"type","time","source","data"}</c>. Serialized once, at publish, however many
/// clients receive it.
/// </summary>
public sealed class RemoteEventFrame
{
    public RemoteEventFrame(long id, string type, string json)
    {
        Id = id;
        Type = type;
        Json = json;
    }

    public long Id { get; }
    public string Type { get; }
    public string Json { get; }

    /// <summary>The Server-Sent Events wire form. The JSON holds no line break, so one data line.</summary>
    public string ToSse() => $"id: {Id.ToString(CultureInfo.InvariantCulture)}\nevent: {Type}\ndata: {Json}\n\n";
}

/// <summary>
/// A client's view of the event stream: what it missed (<see cref="Backlog"/>), whether it
/// missed more than the buffer still holds (<see cref="Resync"/> — re-read <c>/status</c>),
/// and the live events from here on.
/// </summary>
public sealed class RemoteSubscription : IDisposable
{
    private readonly Action<RemoteSubscription> _onDispose;
    internal readonly Channel<RemoteEventFrame> Channel;
    internal readonly bool IncludeSamples;

    internal RemoteSubscription(IReadOnlyList<RemoteEventFrame> backlog, bool resync, bool includeSamples,
                                int queueLimit, Action<RemoteSubscription> onDispose)
    {
        Backlog = backlog;
        Resync = resync;
        IncludeSamples = includeSamples;
        _onDispose = onDispose;
        Channel = System.Threading.Channels.Channel.CreateBounded<RemoteEventFrame>(
            new BoundedChannelOptions(queueLimit)
            {
                SingleReader = true,
                FullMode = BoundedChannelFullMode.Wait,   // TryWrite then fails instead of dropping
            });
    }

    public IReadOnlyList<RemoteEventFrame> Backlog { get; }
    public bool Resync { get; }
    public ChannelReader<RemoteEventFrame> Reader => Channel.Reader;

    public void Dispose()
    {
        Channel.Writer.TryComplete();
        _onDispose(this);
    }
}

/// <summary>
/// The Remote API's event bus. Publishing never blocks: engine events arrive on the acquisition
/// thread, and a slow HTTP client must not be able to stall a measurement. Each event gets the
/// next number; the last <c>capacity</c> non-sample events are kept for a client that reconnects
/// with <c>Last-Event-ID</c>. A client whose queue is full is disconnected rather than skipped —
/// a gap it cannot see is worse than a reconnect that replays what it missed.
/// </summary>
public sealed class RemoteEventHub
{
    public const string SampleType = "sample";

    private readonly Func<DateTimeOffset> _clock;
    private readonly int _capacity;
    private readonly int _queueLimit;
    private readonly TimeSpan _sampleInterval;

    private readonly object _gate = new();
    private readonly Queue<RemoteEventFrame> _buffer = new();
    private readonly List<RemoteSubscription> _subs = new();
    private long _lastId;
    private long _evictedUpTo;
    private DateTimeOffset? _lastSample;

    public RemoteEventHub(Func<DateTimeOffset>? clock = null, int capacity = 500,
                          TimeSpan? sampleInterval = null, int queueLimit = 1000)
    {
        _clock = clock ?? (() => DateTimeOffset.Now);
        _capacity = Math.Max(1, capacity);
        _queueLimit = Math.Max(1, queueLimit);
        _sampleInterval = sampleInterval ?? TimeSpan.FromSeconds(1);
    }

    public int SubscriberCount
    {
        get { lock (_gate) return _subs.Count; }
    }

    /// <summary>Publishes an event to every subscriber and keeps it for replay. Returns its id.</summary>
    public long Publish(string type, string source, object data)
    {
        lock (_gate)
        {
            var frame = Build(type, source, data);
            _buffer.Enqueue(frame);
            while (_buffer.Count > _capacity) _evictedUpTo = _buffer.Dequeue().Id;
            Fan(frame, sample: false);
            return frame.Id;
        }
    }

    /// <summary>
    /// Publishes a <c>sample</c> event if one is due and anyone asked for samples; otherwise
    /// does nothing — <paramref name="data"/> is only called when the sample will be sent, so a
    /// throttled frame costs nothing. Samples are not kept for replay.
    /// </summary>
    public bool PublishSample(string source, Func<object> data)
    {
        lock (_gate)
        {
            if (!_subs.Any(s => s.IncludeSamples)) return false;
            var now = _clock();
            if (_lastSample is { } last && now - last < _sampleInterval) return false;
            _lastSample = now;
            Fan(Build(SampleType, source, data()), sample: true);
            return true;
        }
    }

    public RemoteSubscription Subscribe(long? lastEventId, bool includeSamples)
    {
        lock (_gate)
        {
            IReadOnlyList<RemoteEventFrame> backlog = Array.Empty<RemoteEventFrame>();
            bool resync = false;
            if (lastEventId is { } after)
            {
                backlog = _buffer.Where(f => f.Id > after).ToList();
                resync = after < _evictedUpTo;
            }
            var sub = new RemoteSubscription(backlog, resync, includeSamples, _queueLimit, Remove);
            _subs.Add(sub);
            return sub;
        }
    }

    private void Remove(RemoteSubscription sub)
    {
        lock (_gate) _subs.Remove(sub);
    }

    // Caller holds _gate.
    private RemoteEventFrame Build(string type, string source, object data)
    {
        long id = ++_lastId;
        var envelope = new Dictionary<string, object?>
        {
            ["type"] = type,
            ["time"] = _clock().ToString(RemoteJson.TimeFormat, CultureInfo.InvariantCulture),
            ["source"] = source,
            ["data"] = data,
        };
        return new RemoteEventFrame(id, type, JsonSerializer.Serialize(envelope, RemoteJson.Options));
    }

    // Caller holds _gate.
    private void Fan(RemoteEventFrame frame, bool sample)
    {
        for (int i = _subs.Count - 1; i >= 0; i--)
        {
            var s = _subs[i];
            if (sample && !s.IncludeSamples) continue;
            if (s.Channel.Writer.TryWrite(frame)) continue;
            s.Channel.Writer.TryComplete();
            _subs.RemoveAt(i);
        }
    }
}
