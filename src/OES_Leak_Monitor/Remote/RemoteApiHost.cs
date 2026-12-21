using OesLeakMonitor.RemoteClient;

namespace OES_Leak_Monitor.Remote;

/// <summary>
/// The App side of the Remote API: it is told what happens (by <c>MainViewModel</c>, the way
/// <see cref="SecsBridge"/> is) and turns that into the <c>/status</c> document and the event
/// stream. It holds the latest of each fact and nothing it computed itself — the same rule as
/// the SECS bridge, so the two can never disagree about the tool.
/// <para>
/// Called from the acquisition thread (frames, engine events, batches) and the UI thread
/// (device, golden runs, settings). Each fact is an immutable value swapped in whole, and the
/// hub is thread-safe, so nothing here waits on anything else.
/// </para>
/// </summary>
public sealed class RemoteApiHost : IRemoteApiSource, IDisposable
{
    private readonly RemoteEventHub _hub;
    private readonly RemoteApiServer _server;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Action<string, Exception?>? _log;
    private readonly object _gate = new();

    private volatile LeakMonitorSnapshot? _snapshot;
    private RemoteDeviceState _device;
    private bool _deviceKnown;
    private volatile bool _replayActive;
    private volatile GoldenRunListDto _runs = new();
    private bool _runsKnown;
    private volatile GoldenRunCaptureResultDto? _lastCapture;
    private volatile BatchDto? _lastBatch;
    private bool _captureWasActive;
    private readonly HashSet<SecsFault> _faultsSet = new();

    public RemoteApiHost(RemoteEventHub? hub = null, Func<DateTimeOffset>? clock = null,
                         Action<string, Exception?>? log = null)
    {
        _clock = clock ?? (() => DateTimeOffset.Now);
        _hub = hub ?? new RemoteEventHub(_clock);
        _log = log;
        _server = new RemoteApiServer(this, _hub, log);
    }

    public bool IsListening => _server.IsListening;

    /// <summary>"Off", "Listening on http://localhost:5180/", or why it is not.</summary>
    public string StatusText { get; private set; } = "Off";

    public DateTimeOffset? LastContact => _server.LastContact;
    public int OpenStreams => _server.OpenStreams;

    /// <summary>Starts, restarts or stops the listener to match <paramref name="s"/>. Never
    /// throws: a port that cannot be bound is reported in <see cref="StatusText"/> and logged.</summary>
    public void Configure(RemoteApiSettings s)
    {
        if (!s.Enabled)
        {
            _server.Stop();
            StatusText = "Off";
            return;
        }
        if (_server.IsListening && _server.Port == s.Port) return;
        try
        {
            _server.Start(s.Port);
            StatusText = $"Listening on http://localhost:{s.Port}/";
        }
        catch (Exception ex)
        {
            StatusText = $"Not listening — port {s.Port}: {ex.Message}";
            _log?.Invoke("RemoteApi_StartFailed", ex);
        }
    }

    // ---- IRemoteApiSource -------------------------------------------------------------------

    public StatusDto Status()
    {
        RemoteDeviceState device;
        lock (_gate) device = _device;
        return RemoteMapper.Status(new RemoteState(_snapshot, device, Source(), _runs.Active,
                                                   _lastCapture, _lastBatch), _clock());
    }

    public GoldenRunListDto GoldenRuns() => _runs;

    private string Source()
    {
        bool testMode;
        lock (_gate) testMode = _device.TestMode;
        return RemoteMapper.Source(_replayActive, testMode || _snapshot?.TestMode == true);
    }

    // ---- what the App tells it --------------------------------------------------------------

    /// <summary>Every engine frame. Acquisition thread.</summary>
    public void OnSample(LeakMonitorSnapshot snap)
    {
        _snapshot = snap;
        bool started;
        lock (_gate)
        {
            started = snap.CaptureActive && !_captureWasActive;
            _captureWasActive = snap.CaptureActive;
        }
        string source = Source();
        if (started)
            _hub.Publish(RemoteEventTypes.GoldenRunCaptureStarted, source, new GoldenRunCaptureStartedEvent());
        _hub.PublishSample(source, () => new SampleEvent
        {
            FrameTime = RemoteMapper.Time(snap.Timestamp),
            OverallLevel = snap.Overall.ToString(),
            PlasmaPresent = snap.PlasmaPresent,
            Ratios = snap.Ratios.Select(RemoteMapper.Ratio).ToList(),
        });
    }

    public void OnAlarmStateChanged(LeakAlarmEventArgs e)
    {
        var raised = _snapshot?.Ratios
            .Where(r => r.State is RatioState.Warning or RatioState.Alarm)
            .Select(RemoteMapper.Ratio).ToList() ?? new List<RatioDto>();
        _hub.Publish(RemoteEventTypes.AlarmLevelChanged, Source(), new AlarmLevelChangedEvent
        {
            OldLevel = e.OldLevel.ToString(),
            NewLevel = e.NewLevel.ToString(),
            Ratios = raised,
            Guards = e.Guards.Select(RemoteMapper.Ratio).ToList(),
        });
    }

    public void OnAcknowledged(LeakAcknowledgedEventArgs e) =>
        _hub.Publish(RemoteEventTypes.Acknowledged, Source(), new AcknowledgedEvent
        {
            User = e.User,
            ClearedRatios = e.ClearedRatios.ToList(),
            OldLevel = e.OldLevel.ToString(),
            NewLevel = e.NewLevel.ToString(),
        });

    public void OnCaptureFinished(GoldenRunCaptureResult result)
    {
        var dto = RemoteMapper.Capture(result);
        _lastCapture = dto;
        _hub.Publish(RemoteEventTypes.GoldenRunCaptureFinished, Source(), dto);
    }

    /// <summary>The stored runs and the active one, whenever either may have changed. A change
    /// of the active run is published; the same list again is not.</summary>
    public void OnGoldenRuns(IEnumerable<GoldenRun> runs, string? active)
    {
        var list = new GoldenRunListDto { Active = active, Runs = runs.Select(RemoteMapper.Run).ToList() };
        bool changed;
        lock (_gate)
        {
            changed = !_runsKnown || !string.Equals(_runs.Active, active, StringComparison.Ordinal);
            _runsKnown = true;
            _runs = list;
        }
        if (changed)
            _hub.Publish(RemoteEventTypes.GoldenRunSelected, Source(), new GoldenRunSelectedEvent { Name = active });
    }

    public void OnDeviceState(RemoteDeviceState state)
    {
        RemoteDeviceState old;
        bool known;
        lock (_gate)
        {
            old = _device;
            known = _deviceKnown;
            _device = state;
            _deviceKnown = true;
        }
        string source = Source();
        if (!known ? state.Connected : old.Connected != state.Connected)
            _hub.Publish(RemoteEventTypes.ConnectionChanged, source, new ConnectionChangedEvent
            {
                Connected = state.Connected, TestMode = state.TestMode, Status = state.StatusText,
            });
        if (!known ? state.Acquiring : old.Acquiring != state.Acquiring)
            _hub.Publish(state.Acquiring ? RemoteEventTypes.AcquisitionStarted : RemoteEventTypes.AcquisitionStopped,
                         source, new AcquisitionEvent { By = "ui" });
    }

    public void SetReplayActive(bool active) => _replayActive = active;

    public void OnStepCompleted(StepSummary step) =>
        _hub.Publish(RemoteEventTypes.StepCompleted, Source(), RemoteMapper.Step(step));

    public void OnBatchCompleted(BatchSummary batch)
    {
        var dto = RemoteMapper.Batch(batch);
        _lastBatch = dto;
        _hub.Publish(RemoteEventTypes.BatchCompleted, Source(), dto);
    }

    /// <summary>
    /// An equipment fault beginning (<paramref name="set"/>) or ending. Published on a change
    /// only: the App restates "not lost" on every device property change, and a client told
    /// that a fault cleared which never began would have to second-guess every clear.
    /// </summary>
    public void OnFault(SecsFault fault, bool set, string? detail)
    {
        bool changed;
        lock (_gate) changed = set ? _faultsSet.Add(fault) : _faultsSet.Remove(fault);
        if (!changed) return;
        _hub.Publish(RemoteEventTypes.Fault, Source(), new FaultEvent
        {
            Fault = fault.ToString(), Set = set, Detail = detail ?? "",
        });
    }

    public void OnRuntimeReset(string reason, bool clearAlarms) =>
        _hub.Publish(RemoteEventTypes.RuntimeReset, Source(), new RuntimeResetEvent
        {
            Reason = reason, ClearAlarms = clearAlarms,
        });

    public void Dispose() => _server.Dispose();
}
