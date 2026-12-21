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
public sealed class RemoteApiHost : IRemoteApiSource, IRemoteCommands, IDisposable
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
    // A capture begun or cancelled between frames: what status says until a frame agrees.
    private bool? _captureOverride;
    private readonly HashSet<SecsFault> _faultsSet = new();
    private volatile bool _remote;
    private volatile bool _remoteActionPending;
    private volatile string _token = "";
    private object? _levelOverride;   // boxed LeakAlarmLevel from an alarm event, until the next frame
    private long _lastUnauthorizedLogTicks;
    private static readonly TimeSpan UnauthorizedLogInterval = TimeSpan.FromMinutes(1);

    public RemoteApiHost(RemoteEventHub? hub = null, Func<DateTimeOffset>? clock = null,
                         Action<string, Exception?>? log = null)
    {
        _clock = clock ?? (() => DateTimeOffset.Now);
        _hub = hub ?? new RemoteEventHub(_clock);
        _log = log;
        _server = new RemoteApiServer(this, _hub, this, () => _token, log, OnUnauthorized);
    }

    /// <summary>Carries out commands; until set, every command answers 404.</summary>
    public IRemoteCommands? Commands { get; set; }

    Task<RemoteCommandResult> IRemoteCommands.ExecuteAsync(RemoteCommand command, CancellationToken ct) =>
        Commands?.ExecuteAsync(command, ct)
        ?? Task.FromResult(RemoteCommandResult.Fail(404, RemoteErrorCodes.NotFound, "Commands are not available.", Status()));

    /// <summary>Logged at most once a minute: a client stuck on an old token retries forever,
    /// and the log is for noticing that, not for counting it.</summary>
    private void OnUnauthorized(string path)
    {
        long now = _clock().UtcTicks;
        long last = Interlocked.Read(ref _lastUnauthorizedLogTicks);
        if (last != 0 && now - last < UnauthorizedLogInterval.Ticks) return;
        if (Interlocked.CompareExchange(ref _lastUnauthorizedLogTicks, now, last) != last) return;
        _log?.Invoke("RemoteApi_Unauthorized", new UnauthorizedAccessException(
            $"A command to {path} was refused: missing or wrong token. Further refusals are not logged for a minute."));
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
        _token = s.Token ?? "";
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
        var dto = RemoteMapper.Status(new RemoteState(_snapshot, device, Source(), _runs.Active,
                                                      _lastCapture, _lastBatch, _remote), _clock());
        if (Volatile.Read(ref _levelOverride) is LeakAlarmLevel level) dto.OverallLevel = level.ToString();
        lock (_gate)
            if (_captureOverride is bool running) dto.GoldenRun.Capture.Running = running;
        return dto;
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
        Volatile.Write(ref _levelOverride, null);
        bool started;
        lock (_gate)
        {
            bool active = snap.CaptureActive;
            if (_captureOverride is bool o)
            {
                // A frame computed before the begin/cancel can arrive after it; it does not
                // count until the frames agree with what was done.
                if (o == active) _captureOverride = null;
                else active = o;
            }
            started = active && !_captureWasActive;
            _captureWasActive = active;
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

    /// <summary>A composite level change. Also shown on status at once: an acknowledge or reset
    /// changes the level between frames, and the status a command answers with must show it.</summary>
    public void OnAlarmStateChanged(LeakAlarmEventArgs e)
    {
        Volatile.Write(ref _levelOverride, e.NewLevel);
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

    /// <summary>A Golden Run capture was begun (here or remotely). Announced now, with its name,
    /// and on status at once — the frames only show it from the next one.</summary>
    public void OnCaptureBegun(string name)
    {
        lock (_gate)
        {
            _captureOverride = true;
            _captureWasActive = true;   // the frame that shows it is not a second beginning
        }
        _hub.Publish(RemoteEventTypes.GoldenRunCaptureStarted, Source(), new GoldenRunCaptureStartedEvent { Name = name });
    }

    /// <summary>A capture was cancelled: off status at once. No event — it produced no result.</summary>
    public void OnCaptureCancelled()
    {
        lock (_gate)
        {
            _captureOverride = false;
            _captureWasActive = false;
        }
    }

    /// <param name="onLoss">For a remotely started capture, the <c>onLoss</c> that settled it.</param>
    /// <param name="stored">Whether the run was written, when a question about it was settled.</param>
    public void OnCaptureFinished(GoldenRunCaptureResult result, string? onLoss = null, bool? stored = null)
    {
        lock (_gate) _captureOverride = null;
        var dto = RemoteMapper.Capture(result, onLoss, stored);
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
                         source, new AcquisitionEvent { By = TakeRemoteAction() ? "remote" : "ui" });
    }

    /// <summary>The next acquisition start or stop was caused by a remote command.</summary>
    public void MarkRemoteAction() => _remoteActionPending = true;

    private bool TakeRemoteAction()
    {
        bool r = _remoteActionPending;
        _remoteActionPending = false;
        return r;
    }

    /// <summary>Local ↔ Remote; <paramref name="by"/> is <c>ui:&lt;user&gt;</c> or <c>startup</c>.</summary>
    public void OnControlModeChanged(bool remote, string by)
    {
        _remote = remote;
        _hub.Publish(RemoteEventTypes.ControlModeChanged, Source(), new ControlModeChangedEvent
        {
            Mode = remote ? RemoteValues.ControlRemote : RemoteValues.ControlLocal,
            By = by,
        });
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
