using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using OxyPlot;
using OxyPlot.Annotations;
using OxyPlot.Axes;
using OxyPlot.Legends;
using OxyPlot.Series;

namespace OES_Leak_Monitor;

/// <summary>
/// View-model for the Leak Monitor tab. Wraps <see cref="LeakMonitorEngine"/>, exposes the
/// per-ratio rows, the composite alarm banner, the % -of-baseline trend chart, and the
/// Golden Run capture / select / acknowledge commands.
/// </summary>
public sealed class LeakMonitorViewModel : INotifyPropertyChanged, IDisposable
{
    /// <summary>How much history the % -of-baseline chart keeps. Set from
    /// <see cref="AppSettings.TrendRetentionMinutes"/> (Configuration tab); the Monitor tab's
    /// wavelength trend follows the same setting.</summary>
    private TimeSpan _retention = TimeSpan.FromMinutes(AppSettings.DefaultTrendRetentionMinutes);
    private static readonly OxyColor[] TrendPalette =
    {
        OxyColors.SteelBlue, OxyColors.ForestGreen, OxyColors.DarkOrange, OxyColors.MediumPurple,
    };

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly LeakMonitorEngine _engine;
    private readonly SystemLogger? _systemLogger;
    private readonly Dictionary<string, RatioViewModel> _ratioByKey = new();
    private readonly Dictionary<string, List<(TrendSeriesKind Kind, LineSeries Series)>> _seriesByKey = new();
    private readonly Dictionary<string, RatioDefinition> _defByKey = new();
    private readonly Dictionary<LineSeries, OxyColor> _baseColor = new();
    private readonly List<LineAnnotation> _thresholdAnnotations = new();
    private readonly List<RectangleAnnotation> _warmupAnnotations = new();
    private readonly WarmupBands _warmup = new();
    /// <summary>Two unlabelled, markerless points that stretch the auto-scaled Y axis over the
    /// selected ratio's thresholds — OxyPlot sizes an axis from series, never annotations.</summary>
    private ScatterSeries _rangeAnchor = null!;
    /// <summary>Holds the reference line (0) and the whole retained time span on the axes even
    /// while no line has a point yet — during step warm-up the chart would otherwise have no
    /// extent at all, and the warm-up band that explains the gap would not show (#105).</summary>
    private ScatterSeries _zeroAnchor = null!;
    private IEnumerable<LineSeries> AllSeries => _seriesByKey.Values.SelectMany(l => l.Select(t => t.Series));
    private DateTimeAxis _timeAxis = null!;
    private bool _timeAxisZoomed;

    private bool _operatorPlus, _engineerPlus;
    private bool _suppressGoldenRunSelection;

    public LeakMonitorViewModel(LeakMonitorEngine engine, SystemLogger? systemLogger = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _systemLogger = systemLogger;

        Ratios = new ObservableCollection<RatioViewModel>();
        GoldenRunNames = new ObservableCollection<string>();

        BuildPlot();

        BuildRatioRows();

        RefreshGoldenRunNames();
        _selectedGoldenRun = _engine.Settings.ActiveGoldenRun;

        // While a program has control (Remote API, Remote mode) these are its to press, not the
        // operator's: the buttons disable, and the Monitor tab's strip says why.
        CaptureGoldenRunCommand = new RelayCommand(CaptureGoldenRun,
            () => _engineerPlus && !_captureActive && !_remote);
        CancelCaptureCommand = new RelayCommand(CancelCapture,
            () => _captureActive && !_remote);
        AcknowledgeCommand = new RelayCommand(() => _engine.Acknowledge(_username),
            () => _operatorPlus && _overallState == LeakAlarmLevel.Alarm && !_remote);
        ZoomAllCommand = new RelayCommand(ZoomAll);

        _engine.SampleProcessed   += OnSampleProcessed;
        _engine.AlarmStateChanged += OnAlarmStateChanged;
        _engine.GoldenRunCaptured += OnGoldenRunCaptured;
        _engine.GoldenRunCaptureFinished += OnGoldenRunCaptureFinished;
        _engine.RatiosReloaded    += OnRatiosReloaded;

        _bannerTimer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher)
        {
            Interval = BannerMinHold,
        };
        _bannerTimer.Tick += (_, _) => { if (_bannerDirty) FlushBanner(); };
        _bannerTimer.Start();
    }

    /// <summary>Builds one bindable row and one trend series per monitored ratio.</summary>
    private void BuildRatioRows()
    {
        int idx = 0;
        foreach (var def in _engine.MonitoredRatios)
        {
            var rvm = new RatioViewModel(def.Key, def.DisplayName);
            _defByKey[def.Key] = def;
            _ratioByKey[def.Key] = rvm;
            Ratios.Add(rvm);
            AddSeries(def, idx++);
        }
    }

    /// <summary>Rebuilds the rows and trend series after the engine reloads its ratio set
    /// (a Ratio Setup edit applied on acquisition restart).</summary>
    private void RebuildRatios()
    {
        Ratios.Clear();
        _ratioByKey.Clear();
        _defByKey.Clear();
        foreach (var s in AllSeries) PlotModel.Series.Remove(s);
        _seriesByKey.Clear();
        _baseColor.Clear();
        _selectedKey = null;
        ClearThresholdOverlay();
        BuildRatioRows();
        PlotModel.InvalidatePlot(true);
        StatusMessage = "Ratio configuration applied.";
    }

    public ObservableCollection<RatioViewModel> Ratios { get; }
    public ObservableCollection<string> GoldenRunNames { get; }
    public PlotModel PlotModel { get; private set; } = null!;

    public RelayCommand CaptureGoldenRunCommand { get; }
    public RelayCommand CancelCaptureCommand { get; }
    public RelayCommand AcknowledgeCommand { get; }
    public RelayCommand ZoomAllCommand { get; }

    // --- composite status ----------------------------------------------------

    private LeakAlarmLevel _overallState = LeakAlarmLevel.Idle;
    private bool _testMode;

    // --- banner readability throttle -----------------------------------------
    // The banner texts are recomputed every spectrum frame, but flushing them to the UI at the
    // frame rate makes them change faster than they can be read (leak-rate digits churn, a ratio
    // flickering at its SNR floor toggles the LOW SIGNAL line, an Idle<->OK flip that outlives the
    // state-machine grace). Each frame writes the latest values to the _pending* fields; a timer
    // flushes them at most once per BannerMinHold. An escalation to a MORE severe alarm bypasses
    // the throttle and flushes immediately — a worsening leak is never delayed for readability.
    private static readonly TimeSpan BannerMinHold = TimeSpan.FromSeconds(1.2);
    private DispatcherTimer? _bannerTimer;
    private bool _bannerDirty;
    private LeakAlarmLevel _pendingOverall = LeakAlarmLevel.Idle;
    private string _pendingLeakRateText = "Leak rate: not calibrated";
    private Brush _pendingLeakRateBrush = Brushes.SlateGray;
    private string _pendingSignalWarning = "";

    private static int Severity(LeakAlarmLevel l) => l switch
    {
        LeakAlarmLevel.Alarm   => 3,
        LeakAlarmLevel.Warning => 2,
        LeakAlarmLevel.Normal  => 1,
        _                      => 0,
    };

    /// <summary>Pushes the latest computed banner values to the bound properties. Called on the
    /// throttle timer and immediately on alarm escalation.</summary>
    private void FlushBanner()
    {
        if (_overallState != _pendingOverall)
        {
            _overallState = _pendingOverall;
            OnPropertyChanged(nameof(OverallText));
            OnPropertyChanged(nameof(OverallBrush));
            RaiseCanExec();
        }
        LeakRateText = _pendingLeakRateText;
        LeakRateBrush = _pendingLeakRateBrush;
        SignalWarningNote = _pendingSignalWarning;
        _bannerDirty = false;
    }

    /// <summary>
    /// The banner sentence. Deliberately names no species: what a leak actually moves depends on
    /// the process — one machine's known-leak measurement put the whole response in nitrogen with
    /// oxygen not moving at all — and a recipe that admits the watched gas changes it again.
    /// Naming O₂ told an operator to look for something the tool may not be watching.
    /// <para>It also stops short of asserting a leak. The instrument measures a sustained
    /// deviation from a Golden Run; that the chamber is leaking is the conclusion, and it belongs
    /// to whoever checks. Saying "suspected" every time had the opposite problem — a red banner
    /// that always hedges is one that gets read as "here we go again".</para>
    /// </summary>
    public string OverallText => _overallState switch
    {
        LeakAlarmLevel.Alarm   => "ALARM — leak signal confirmed",
        LeakAlarmLevel.Warning => "WARNING — leak signal rising",
        LeakAlarmLevel.Normal  => "OK — within baseline",
        _                      => "Idle — waiting for plasma / baseline",
    };

    public Brush OverallBrush => _overallState switch
    {
        LeakAlarmLevel.Alarm   => Brushes.Firebrick,
        LeakAlarmLevel.Warning => Brushes.DarkOrange,
        LeakAlarmLevel.Normal  => Brushes.ForestGreen,
        _                      => Brushes.SlateGray,
    };

    public bool TestMode
    {
        get => _testMode;
        private set
        {
            if (!Set(ref _testMode, value)) return;
            OnPropertyChanged(nameof(TestModeNote));
            RaiseToolContextNote();
        }
    }

    private string _testModeSourceNote = "synthetic spectra";
    private bool _testModeAlarmsSuppressed = true;

    /// <summary>
    /// Tells the banner what the test-mode frames actually are and whether alarms are being
    /// raised for them. Both halves change during a recorded-spectrum replay: the spectra are
    /// a real recording, and the alarm gate is switchable from the Replay tab — a banner
    /// hard-coded to "synthetic spectra; alarms are suppressed" would then be wrong twice over,
    /// on the one screen an operator reads to decide whether an alarm means anything.
    /// <para><paramref name="toolEventsApplied"/> is the third half since the tool's process
    /// windows arrived: whether they decide which ratios judge these frames (null = tool events
    /// are not in use, and the banner says nothing about them). A test-mode screen whose ratios
    /// read "Not this process" with nothing to say why is the same trap.</para>
    /// </summary>
    public void SetTestModeContext(string sourceNote, bool alarmsSuppressed, bool? toolEventsApplied = null)
    {
        _testModeSourceNote = string.IsNullOrWhiteSpace(sourceNote) ? "synthetic spectra" : sourceNote;
        _testModeAlarmsSuppressed = alarmsSuppressed;
        _testModeToolEventsApplied = toolEventsApplied;
        OnPropertyChanged(nameof(TestModeNote));
        RaiseToolContextNote();
    }

    private bool? _testModeToolEventsApplied;

    /// <summary>The banner's sentence, as a function of what it reports.</summary>
    public static string FormatTestModeNote(string sourceNote, bool alarmsSuppressed, bool? toolEventsApplied) =>
        $"TEST MODE — {sourceNote}; alarms are " + (alarmsSuppressed ? "suppressed" : "active") +
        toolEventsApplied switch
        {
            true => "; tool events are applied to these spectra.",
            false => "; tool events are not applied — judged as without them.",
            null => ".",
        };

    public string TestModeNote => _testMode
        ? FormatTestModeNote(_testModeSourceNote, _testModeAlarmsSuppressed, _testModeToolEventsApplied)
        : "";

    private ToolEventContext _toolContext = ToolEventContext.Disabled;

    /// <summary>
    /// The banner line for an unknown process context: tool events are in use, but no window is in
    /// force — no edge has arrived yet, the last window timed out, or the events are not applied to
    /// these spectra. Empty when it would say nothing new: inside or outside a known window, with
    /// tool events off, or when the test-mode line already says the events are not applied (the
    /// same fact, said once).
    /// </summary>
    public static string FormatToolContextNote(ToolEventContext state, bool testMode, bool? testModeToolEventsApplied) =>
        state != ToolEventContext.Unknown || (testMode && testModeToolEventsApplied == false)
            ? ""
            : "PROCESS CONTEXT UNKNOWN — no process window from the main tool is in force (no window edge yet, " +
              "or the last window timed out); ratios are judged as without tool events.";

    public string ToolContextNote => FormatToolContextNote(_toolContext, _testMode, _testModeToolEventsApplied);

    public bool HasToolContextNote => ToolContextNote.Length > 0;

    private void SetToolContext(ToolEventContext context)
    {
        if (_toolContext == context) return;
        _toolContext = context;
        RaiseToolContextNote();
    }

    private void RaiseToolContextNote()
    {
        OnPropertyChanged(nameof(ToolContextNote));
        OnPropertyChanged(nameof(HasToolContextNote));
    }

    private string _signalWarningNote = "";
    /// <summary>Banner shown when one or more enabled ratios are below their SNR floor — the
    /// detection wavelength's plasma emission is too weak for the ratio to be reliable.</summary>
    public string SignalWarningNote
    {
        get => _signalWarningNote;
        private set { if (Set(ref _signalWarningNote, value)) OnPropertyChanged(nameof(HasSignalWarning)); }
    }

    public bool HasSignalWarning => _signalWarningNote.Length > 0;

    private string _statusMessage = "Leak monitor ready.";
    public string StatusMessage { get => _statusMessage; private set => Set(ref _statusMessage, value); }

    // --- quantitative leak rate (from the active calibration) ----------------

    private string _leakRateText = "Leak rate: not calibrated";
    public string LeakRateText { get => _leakRateText; private set => Set(ref _leakRateText, value); }

    private Brush _leakRateBrush = Brushes.SlateGray;
    public Brush LeakRateBrush { get => _leakRateBrush; private set => Set(ref _leakRateBrush, value); }

    /// <summary>Formats the per-frame leak-rate estimate (and its validity) into the pending
    /// banner fields — the throttle timer flushes it to the readout above the trend.</summary>
    private void ApplyLeakRate(LeakMonitorSnapshot snap)
    {
        switch (snap.CalibrationStatus)
        {
            case CalibrationStatus.NotCalibrated:
                _pendingLeakRateText = "Leak rate: not calibrated";
                _pendingLeakRateBrush = Brushes.SlateGray;
                return;

            case CalibrationStatus.BaselineMismatch:
                // A calibration is selected but the active baseline isn't the one it was
                // captured against — estimation is suspended rather than silently wrong.
                _pendingLeakRateText = $"Leak rate: calibration “{snap.ActiveCalibration}” needs its " +
                               "baseline — select that Golden Run to enable estimation";
                _pendingLeakRateBrush = Brushes.DarkOrange;
                return;

            case CalibrationStatus.Active:
                var est = snap.LeakRate;
                if (est is not { HasEstimate: true })
                {
                    _pendingLeakRateText = "Leak rate: — (waiting for plasma / baseline)";
                    _pendingLeakRateBrush = Brushes.SlateGray;
                    return;
                }
                string s = $"Leak rate ≈ {est.LeakRate:G3} ± {est.Sigma:G2} mbar·L/s" +
                           $"   ·   {est.Confidence * 100:0}% confidence";
                if (est.OutOfCalibratedRange) s += "   ·   extrapolated";
                _pendingLeakRateText = s;
                _pendingLeakRateBrush = est.OutOfCalibratedRange ? Brushes.DarkOrange : Brushes.MidnightBlue;
                return;
        }
    }

    // --- Golden Run ----------------------------------------------------------

    private string? _selectedGoldenRun;
    public string? SelectedGoldenRun
    {
        get => _selectedGoldenRun;
        set
        {
            if (!Set(ref _selectedGoldenRun, value)) return;
            if (_suppressGoldenRunSelection) return;
            _engine.SelectGoldenRun(value);
            StatusMessage = value is null ? "No baseline selected." : $"Baseline: {value}";
            _systemLogger?.LogSystemEvent(LogSeverity.Information, "GoldenRunSelected",
                $"Active leak-monitor baseline set to {value ?? "(none)"}");
        }
    }

    private bool _captureActive;
    public bool CaptureActive
    {
        get => _captureActive;
        private set { if (Set(ref _captureActive, value)) RaiseCanExec(); }
    }

    private double _captureProgressPercent;
    public double CaptureProgressPercent
    {
        get => _captureProgressPercent;
        private set => Set(ref _captureProgressPercent, value);
    }

    // --- role gating ---------------------------------------------------------

    /// <summary>Propagates the signed-in role: Operator+ may acknowledge, Engineer+ may capture.
    /// The username comes along because acknowledging an alarm is logged, and "who" is the
    /// first thing anyone asks of that entry.</summary>
    public void SetRole(bool operatorOrHigher, bool engineerOrHigher, string? username = null)
    {
        _operatorPlus = operatorOrHigher;
        _engineerPlus = engineerOrHigher;
        _username = username;
        RaiseCanExec();
    }

    private string? _username;

    // --- Remote API ------------------------------------------------------------

    private bool _remote;

    /// <summary>Set while a capture a remote program started is running: how to settle a loss of
    /// baselines when it finishes. Read on the acquisition thread too (<see cref="RemoteCapturePending"/>).</summary>
    private volatile int _remoteCapture;   // RemoteCaptureNone / Keep / Replace
    private const int RemoteCaptureNone = 0, RemoteCaptureKeep = 1, RemoteCaptureReplace = 2;

    /// <summary>Remote mode: the capture, cancel and acknowledge buttons and the baseline picker
    /// are the remote program's, and disable here.</summary>
    public void SetRemote(bool remote)
    {
        _remote = remote;
        OnPropertyChanged(nameof(CanSelectGoldenRun));
        OnPropertyChanged(nameof(RemoteLockNote));
        RaiseCanExec();
    }

    public bool CanSelectGoldenRun => !_remote;

    /// <summary>Tooltip for the controls Remote mode disables; null in Local.</summary>
    public string? RemoteLockNote =>
        _remote ? "A program has control (Remote). Switch to Local on the Monitor tab to use this here." : null;

    /// <summary>A capture started by a remote program (plan Q9): no dialog, here or when it
    /// finishes. A finished capture that would destroy baselines the stored run of the same name
    /// has is settled by <paramref name="replaceOnLoss"/> instead of by asking.</summary>
    public void BeginRemoteCapture(string name, double seconds, bool replaceOnLoss)
    {
        _remoteCapture = replaceOnLoss ? RemoteCaptureReplace : RemoteCaptureKeep;
        _engine.BeginGoldenRunCapture(name, seconds);
        CaptureBegun?.Invoke(name);
        StatusMessage = $"Capturing Golden Run “{name}” for the remote program — keep the process steady…";
        _systemLogger?.LogSystemEvent(LogSeverity.Information, "GoldenRunCaptureStarted",
            $"Golden Run capture started by the remote program: {name}",
            related: "User=Remote",
            value: $"Seconds={seconds:F0},OnLoss={(replaceOnLoss ? "replace" : "keep-old")}");
        RaiseCanExec();
    }

    /// <summary>A remote capture is running, so its finish is settled here, not by a dialog —
    /// and reported through <see cref="RemoteCaptureSettled"/>, not straight from the engine.</summary>
    public bool RemoteCapturePending => _remoteCapture != RemoteCaptureNone;

    /// <summary>A remote capture finished and was settled: the result, the onLoss that settled
    /// it, and whether the run was stored. UI thread.</summary>
    public event Action<GoldenRunCaptureResult, string, bool>? RemoteCaptureSettled;

    /// <summary>A capture began (from either side), with its name; and one was cancelled.
    /// The engine shows both only from its next frame; the Remote API reports them at once.</summary>
    public event Action<string>? CaptureBegun;
    public event Action? CaptureCancelled;

    public void CancelCapture()
    {
        _remoteCapture = RemoteCaptureNone;
        _engine.CancelGoldenRunCapture();
        CaptureCancelled?.Invoke();
    }

    public void AcknowledgeFromRemote() => _engine.Acknowledge("Remote");

    // --- engine events -------------------------------------------------------

    private void OnSampleProcessed(object? sender, LeakMonitorSnapshot snap) =>
        _dispatcher.BeginInvoke(() => ApplySnapshot(snap));

    private void OnAlarmStateChanged(object? sender, LeakAlarmEventArgs e) =>
        _dispatcher.BeginInvoke(() =>
        {
            if (e.NewLevel == LeakAlarmLevel.Alarm)
                StatusMessage = "ALARM raised — a monitored ratio stayed above the alarm " +
                                "threshold. Check the chamber.";
            else if (e.NewLevel == LeakAlarmLevel.Normal && e.OldLevel != LeakAlarmLevel.Idle)
                StatusMessage = "Recovered to baseline.";
        });

    private void OnGoldenRunCaptured(object? sender, GoldenRun run) =>
        _dispatcher.BeginInvoke(() =>
        {
            // Suppress for the whole refresh: ObservableCollection.Clear() makes the
            // bound ComboBox null its SelectedItem, which would otherwise round-trip
            // through the setter as SelectGoldenRun(null) and wipe the baseline that
            // was just captured (the "100% appears then vanishes" bug).
            _suppressGoldenRunSelection = true;
            RefreshGoldenRunNames();
            SelectedGoldenRun = run.Name;
            _suppressGoldenRunSelection = false;
            StatusMessage =
                $"Golden Run “{run.Name}” captured — {run.Baselines.Count} ratio baseline(s).";
        });

    /// <summary>
    /// Reports the outcome of a capture to the operator. A capture is a deliberate action they
    /// stood and waited a minute for, so neither failure mode is left to the Logs tab: a
    /// discarded capture is an error dialog (nothing changed — say so), and a partial one is a
    /// warning naming the ratios that came back without a baseline, because those silently stop
    /// taking part in the leak alarm. Fires after <see cref="OnGoldenRunCaptured"/>, so the
    /// dialog is shown with the new baseline already selected.
    /// </summary>
    private void OnGoldenRunCaptureFinished(object? sender, GoldenRunCaptureResult result) =>
        _dispatcher.BeginInvoke(() =>
        {
            int remote = _remoteCapture;
            if (remote != RemoteCaptureNone)
            {
                _remoteCapture = RemoteCaptureNone;
                SettleRemoteCapture(result, replace: remote == RemoteCaptureReplace);
                return;
            }

            if (result.NeedsConfirmation)
            {
                ConfirmReplacement(result);
                return;
            }

            if (!result.Accepted)
            {
                string active = string.IsNullOrEmpty(result.ActiveGoldenRun)
                    ? "No baseline is active."
                    : $"The active baseline “{result.ActiveGoldenRun}” is unchanged.";
                StatusMessage =
                    $"Golden Run “{result.Run.Name}” failed — no ratio produced a usable " +
                    $"baseline, so the capture was discarded. {active}";
                ShowCaptureDialog("Golden Run capture failed",
                    $"Golden Run “{result.Run.Name}” produced no usable ratio baseline and was " +
                    $"discarded — nothing was saved.\n{active}\n" + FormatRejections(result),
                    MessageBoxImage.Error);
                return;
            }

            if (result.Rejected.Count == 0) return;

            ShowCaptureDialog("Golden Run captured with warnings",
                $"Golden Run “{result.Run.Name}” is now the active baseline with " +
                $"{result.BaselineCount} ratio baseline(s).\n\nThe following ratio(s) got no " +
                "baseline and will not take part in the leak alarm:\n" + FormatRejections(result),
                MessageBoxImage.Warning);
        });

    /// <summary>
    /// Asks before a capture destroys baselines the stored run of the same name still has. One
    /// dialog, not two: "these ratios came back without a baseline" and "you are about to lose
    /// these" are the two halves of one sentence, and a second window saying it again is a
    /// window that gets clicked away. Answering either way is what finally stores or discards
    /// the run — until then nothing has been written.
    /// </summary>
    /// <summary>The remote counterpart of the dialogs below: the decision was made up front, the
    /// outcome goes to the status line and the log, and nobody is asked anything.</summary>
    private void SettleRemoteCapture(GoldenRunCaptureResult result, bool replace)
    {
        bool stored;
        if (result.NeedsConfirmation)
        {
            _engine.ConfirmCapturedRun(result.Run, keep: replace);   // logs a discard itself
            stored = replace;
        }
        else
        {
            stored = result.Accepted;
        }
        StatusMessage = stored
            ? $"Golden Run “{result.Run.Name}” captured for the remote program — {result.BaselineCount} ratio baseline(s)."
            : $"Golden Run “{result.Run.Name}” from the remote program was not stored" +
              (result.NeedsConfirmation ? " (onLoss = keep-old)." : " — no ratio produced a usable baseline.");
        RaiseCanExec();
        RemoteCaptureSettled?.Invoke(result, replace ? "replace" : "keep-old", stored);
    }

    private void ConfirmReplacement(GoldenRunCaptureResult result)
    {
        var run = result.Run;
        string captured = result.Replaced is null
            ? ""
            : $" (captured {result.Replaced.CapturedUtc.ToLocalTime():yyyy-MM-dd HH:mm}, " +
              $"{result.Replaced.Baselines.Count} baseline(s))";
        var sb = new System.Text.StringBuilder();
        sb.Append($"Golden Run “{run.Name}” finished with {result.BaselineCount} ratio " +
                  $"baseline(s). Saving it replaces the stored “{run.Name}”{captured}, which " +
                  "cannot be undone.\n\nThese ratio(s) have a baseline there and none here:");
        foreach (var l in result.Lost) sb.Append("\n• ").Append(l.DisplayName);
        if (result.Rejected.Count > 0)
            sb.Append("\n\nWhy this capture got no baseline for them:")
              .Append(FormatRejections(result));
        sb.Append("\n\nReplace the stored Golden Run?");

        var owner = Application.Current?.MainWindow;
        var answer = owner is not null
            ? MessageBox.Show(owner, sb.ToString(), "Replace Golden Run?",
                              MessageBoxButton.YesNo, MessageBoxImage.Warning)
            : MessageBox.Show(sb.ToString(), "Replace Golden Run?",
                              MessageBoxButton.YesNo, MessageBoxImage.Warning);

        bool keep = answer == MessageBoxResult.Yes;
        _engine.ConfirmCapturedRun(run, keep);   // stores + raises GoldenRunCaptured, or logs
        if (!keep)
            StatusMessage =
                $"Golden Run “{run.Name}” discarded — the stored baseline of that name is " +
                "unchanged.";
    }

    private static string FormatRejections(GoldenRunCaptureResult result)
    {
        if (result.Rejected.Count == 0) return "";
        var sb = new System.Text.StringBuilder();
        foreach (var r in result.Rejected)
            sb.Append("\n• ").Append(r.DisplayName).Append(" — ").Append(r.Reason).Append('.');
        return sb.ToString();
    }

    private static void ShowCaptureDialog(string title, string text, MessageBoxImage icon)
    {
        text += "\n\nSee the Logs tab for the full record.";
        var owner = Application.Current?.MainWindow;
        if (owner is not null) MessageBox.Show(owner, text, title, MessageBoxButton.OK, icon);
        else MessageBox.Show(text, title, MessageBoxButton.OK, icon);
    }

    private void ApplySnapshot(LeakMonitorSnapshot snap)
    {
        TestMode = snap.TestMode;
        SetToolContext(snap.ToolEventState);
        CaptureActive = snap.CaptureActive;
        CaptureProgressPercent = snap.CaptureProgress01 * 100.0;
        ApplyLeakRate(snap);          // writes _pendingLeakRate*
        _pendingOverall = snap.Overall;

        double x = DateTimeAxis.ToDouble(snap.Timestamp);
        double cutoff = DateTimeAxis.ToDouble(snap.Timestamp - _retention);
        var lowSignal = new List<string>();
        foreach (var rs in snap.Ratios)
        {
            if (_ratioByKey.TryGetValue(rs.Key, out var rvm)) rvm.Apply(rs);
            if (rs.State == RatioState.LowSignal) lowSignal.Add(rvm?.DisplayName ?? rs.Key);
            if (_seriesByKey.TryGetValue(rs.Key, out var lines))
            {
                foreach (var (kind, series) in lines)
                {
                    double v = TrendProjection.Value(kind, rs);
                    if (double.IsNaN(v)) continue;
                    var pts = series.Points;
                    pts.Add(new DataPoint(x, v));
                    int drop = 0;
                    while (drop < pts.Count && pts[drop].X < cutoff) drop++;
                    if (drop > 0) pts.RemoveRange(0, drop);
                }
            }
        }

        var z = _zeroAnchor.Points;
        if (z.Count == 0) { z.Add(new ScatterPoint(x, 0)); z.Add(new ScatterPoint(x, 0)); }
        else
        {
            if (z[0].X < cutoff) z[0] = new ScatterPoint(cutoff, 0);
            z[1] = new ScatterPoint(x, 0);
        }
        UpdateWarmupBands(snap, x, cutoff);
        _lastSnap = snap; _lastX = x;
        UpdateSelectionOverlay(snap, x);

        var warnings = new List<string>();
        if (lowSignal.Count > 0)
            warnings.Add($"LOW SIGNAL — {string.Join(", ", lowSignal)} near the noise floor; " +
                         "leak detection unreliable. Raise plasma intensity / exposure or " +
                         "recapture the baseline.");
        // The baseline was captured under different acquisition settings — absolute-intensity
        // readings scale with those, so this belongs next to the alarm, not only in the log.
        if (!string.IsNullOrEmpty(snap.AcquisitionWarning))
            warnings.Add(snap.AcquisitionWarning + " — capture a new Golden Run.");
        _pendingSignalWarning = string.Join("\n", warnings);

        // Flush the banner immediately on alarm escalation (never delay a worsening leak);
        // otherwise mark it dirty and let the throttle timer flush at BannerMinHold so the
        // text stays readable instead of churning at the frame rate.
        if (Severity(_pendingOverall) > Severity(_overallState)) FlushBanner();
        else _bannerDirty = true;

        // Once the user zooms or pans the time axis, OxyPlot stops auto-scaling it.
        // Keep the zoomed window sliding forward with live data so the newest samples
        // stay visible; the Zoom All button clears the zoom to fit all retained data.
        if (_timeAxisZoomed)
        {
            double width = _timeAxis.ActualMaximum - _timeAxis.ActualMinimum;
            if (width > 0) _timeAxis.Zoom(x - width, x);
        }
        PlotModel.InvalidatePlot(true);
    }

    /// <summary>Tracks whether the operator has zoomed / panned the time axis, so live
    /// updates can keep a zoomed window following the latest data.</summary>
    private void OnTimeAxisChanged(object? sender, AxisChangedEventArgs e) =>
        _timeAxisZoomed = e.ChangeType != AxisChangeTypes.Reset;

    /// <summary>
    /// Clears the % -of-baseline trend series so the chart restarts from the next frame —
    /// driven by the Monitor-tab Reset so the ratio trend aligns with a fresh experiment run.
    /// The per-ratio rows keep showing live values; only the historical curve is dropped.
    /// Must be called on the UI thread.
    /// </summary>
    /// <summary>
    /// Sets how much history the trend keeps. Shortening trims what is already plotted rather
    /// than waiting for frames to age it out — with acquisition stopped that would be for ever.
    /// Trimmed against the newest plotted point, not the wall clock, since the chart's clock is
    /// the spectrum stream. Must be called on the UI thread.
    /// </summary>
    public void SetRetention(TimeSpan retention)
    {
        var clamped = TimeSpan.FromMinutes(Math.Clamp(retention.TotalMinutes,
            AppSettings.MinTrendRetentionMinutes, AppSettings.MaxTrendRetentionMinutes));
        if (clamped == _retention) return;
        bool shorter = clamped < _retention;
        _retention = clamped;
        if (!shorter) return;

        double newest = double.NegativeInfinity;
        foreach (var s in AllSeries)
            if (s.Points.Count > 0 && s.Points[^1].X > newest) newest = s.Points[^1].X;
        if (double.IsNegativeInfinity(newest)) return;

        double cutoff = newest - clamped.TotalDays;   // OxyPlot's time axis counts in days
        foreach (var s in AllSeries)
        {
            int drop = 0;
            while (drop < s.Points.Count && s.Points[drop].X < cutoff) drop++;
            if (drop > 0) s.Points.RemoveRange(0, drop);
        }
        PlotModel.InvalidatePlot(true);
    }

    public void ResetTrend()
    {
        foreach (var s in AllSeries) s.Points.Clear();
        _rangeAnchor.Points.Clear();
        _zeroAnchor.Points.Clear();
        _warmup.Clear();
        SyncWarmupAnnotations();
        PlotModel.ResetAllAxes();
        _timeAxisZoomed = false;
        PlotModel.InvalidatePlot(true);
        StatusMessage = "Reset — trend cleared for a new run.";
    }

    /// <summary>Resets the trend chart axes to fit all retained data.</summary>
    private void ZoomAll()
    {
        PlotModel.ResetAllAxes();
        _timeAxisZoomed = false;
        PlotModel.InvalidatePlot(true);
    }

    // --- commands ------------------------------------------------------------

    private void OnRatiosReloaded(object? sender, EventArgs e) =>
        _dispatcher.BeginInvoke(RebuildRatios);

    private void CaptureGoldenRun()
    {
        double seconds = _engine.Settings.GoldenRunCaptureSeconds;
        var dlg = new GoldenRunCaptureDialog(_selectedGoldenRun ?? "Recipe 1", seconds,
                                             _engine.Settings.FindGoldenRun)
        {
            Owner = Application.Current?.MainWindow,
        };
        if (dlg.ShowDialog() != true) return;

        _remoteCapture = RemoteCaptureNone;
        _engine.BeginGoldenRunCapture(dlg.RunName, seconds);
        CaptureBegun?.Invoke(dlg.RunName);
        StatusMessage = $"Capturing Golden Run “{dlg.RunName}” — keep the process steady…";
        _systemLogger?.LogSystemEvent(LogSeverity.Information, "GoldenRunCaptureStarted",
            $"Golden Run capture started: {dlg.RunName}", value: $"Seconds={seconds:F0}");
        RaiseCanExec();
    }

    // --- plot setup ----------------------------------------------------------

    private void BuildPlot()
    {
        PlotModel = new PlotModel
        {
            Title = "Ratio trend (" + TrendProjection.AxisTitle + ")",
            TitleFontSize = 13,
            Background = OxyColors.White,
            PlotAreaBorderColor = OxyColor.FromRgb(0xCC, 0xCC, 0xCC),
        };
        _timeAxis = new DateTimeAxis
        {
            Position = AxisPosition.Bottom,
            StringFormat = "HH:mm:ss",
            MajorGridlineStyle = LineStyle.Solid,
            MajorGridlineColor = OxyColor.FromRgb(0xE8, 0xE8, 0xE8),
        };
        PlotModel.Axes.Add(_timeAxis);
#pragma warning disable CS0618 // AxisChanged: still the supported zoom/pan hook in OxyPlot 2.2.
        _timeAxis.AxisChanged += OnTimeAxisChanged;
#pragma warning restore CS0618
        PlotModel.Axes.Add(new LinearAxis
        {
            Position = AxisPosition.Left,
            Title = TrendProjection.AxisTitle,
            // Auto-scales to the data, but never shows a window narrower than 10 percentage
            // points. 0 is the reference; a baseline drifting below its Golden Run, or a rise
            // below the rolling reference, is negative and must stay visible (#102).
            MinimumRange = 10,
            MajorGridlineStyle = LineStyle.Solid,
            MajorGridlineColor = OxyColor.FromRgb(0xE8, 0xE8, 0xE8),
        });
        // Only the reference line: the old fixed ~120 / ~150 lines belonged to no ratio. A
        // ratio's own thresholds are drawn when its row is selected (#104).
        AddThresholdLine(0, OxyColors.Gray, "reference");
        _rangeAnchor = new ScatterSeries { MarkerType = MarkerType.None, Title = null };
        PlotModel.Series.Add(_rangeAnchor);
        _zeroAnchor = new ScatterSeries { MarkerType = MarkerType.None, Title = null };
        PlotModel.Series.Add(_zeroAnchor);
        PlotModel.Legends.Add(new Legend
        {
            LegendPosition = LegendPosition.LeftTop,
            LegendPlacement = LegendPlacement.Inside,
            LegendFontSize = 11,
            LegendBackground = OxyColor.FromAColor(0xC0, OxyColors.White),
        });
    }

    private void AddThresholdLine(double y, OxyColor color, string text) =>
        PlotModel.Annotations.Add(new LineAnnotation
        {
            Type = LineAnnotationType.Horizontal,
            Y = y,
            Color = color,
            LineStyle = LineStyle.Dash,
            Text = text,
            TextColor = color,
            FontSize = 10,
        });

    /// <summary>Adds the ratio's lines (one or two, <see cref="TrendProjection.SeriesFor(RatioDefinition)"/>)
    /// in one colour; a Golden Run line beside a step line is dashed.</summary>
    private void AddSeries(RatioDefinition def, int index)
    {
        var color = TrendPalette[index % TrendPalette.Length];
        var lines = new List<(TrendSeriesKind, LineSeries)>(2);
        foreach (var spec in TrendProjection.SeriesFor(def))
        {
            var series = new LineSeries
            {
                Title = spec.Title,
                Color = color,
                StrokeThickness = 1.5,
                LineStyle = spec.Dashed ? LineStyle.Dash : LineStyle.Solid,
                CanTrackerInterpolatePoints = false,
                IsVisible = def.Enabled,
            };
            PlotModel.Series.Add(series);
            _baseColor[series] = color;
            lines.Add((spec.Kind, series));
        }
        _seriesByKey[def.Key] = lines;
    }

    // --- row selection: the selected ratio's own thresholds (#104) -------------

    private string? _selectedKey;
    /// <summary>The newest frame, so a selection made while no frames arrive (replay finished,
    /// acquisition stopped) still draws its lines at once instead of on a frame that never comes.</summary>
    private LeakMonitorSnapshot? _lastSnap;
    private double _lastX;

    /// <summary>Selects <paramref name="row"/>, or clears the selection when it is already the
    /// selected one. A selected row draws its own Warn / Alarm lines and dims the other lines.</summary>
    public void ToggleSelection(RatioViewModel row) =>
        Select(_selectedKey == row.Key ? null : row.Key);

    public void ClearSelection() => Select(null);

    private void Select(string? key)
    {
        if (key == _selectedKey) return;
        _selectedKey = key;
        foreach (var r in Ratios) r.IsSelected = r.Key == key;
        foreach (var (k, lines) in _seriesByKey)
            foreach (var (_, series) in lines)
            {
                var c = _baseColor[series];
                series.Color = key is null || k == key ? c : OxyColor.FromAColor(60, c);
            }
        ClearThresholdOverlay();
        if (_lastSnap is { } last) UpdateSelectionOverlay(last, _lastX);
        PlotModel.InvalidatePlot(true);
    }

    private void UpdateSelectionOverlay(LeakMonitorSnapshot snap, double x)
    {
        if (_selectedKey is null || !_defByKey.TryGetValue(_selectedKey, out var def)) return;
        RatioSnapshot? found = null;
        foreach (var rs in snap.Ratios) if (rs.Key == _selectedKey) { found = rs; break; }
        if (found is not { } s) return;

        var lines = TrendProjection.ThresholdsFor(def, s);
        bool same = _thresholdAnnotations.Count == lines.Count;
        for (int i = 0; same && i < lines.Count; i++)
            same = Math.Abs(_thresholdAnnotations[i].Y - lines[i].Value) < 0.05;
        if (!same)
        {
            ClearThresholdOverlay();
            foreach (var l in lines)
            {
                var color = l.IsAlarm ? OxyColors.Firebrick : OxyColors.DarkOrange;
                var a = new LineAnnotation
                {
                    Type = LineAnnotationType.Horizontal, Y = l.Value, Color = color,
                    LineStyle = l.Kind == TrendSeriesKind.GoldenRunDeviation ? LineStyle.Dot : LineStyle.Dash,
                    Text = l.Label, TextColor = color, FontSize = 10,
                };
                _thresholdAnnotations.Add(a);
                PlotModel.Annotations.Add(a);
            }
        }
        _rangeAnchor.Points.Clear();
        if (TrendProjection.RequiredRange(lines) is { } range)
        {
            _rangeAnchor.Points.Add(new ScatterPoint(x, range.Min));
            _rangeAnchor.Points.Add(new ScatterPoint(x, range.Max));
        }
    }

    private void ClearThresholdOverlay()
    {
        foreach (var a in _thresholdAnnotations) PlotModel?.Annotations.Remove(a);
        _thresholdAnnotations.Clear();
        _rangeAnchor?.Points.Clear();
    }

    // --- step warm-up band (#105) ---------------------------------------------

    private void UpdateWarmupBands(LeakMonitorSnapshot snap, double x, double cutoff)
    {
        bool anyStep = false, warming = false;
        foreach (var rs in snap.Ratios)
        {
            if (!rs.EnabledPaths.HasFlag(JudgingPaths.Step)) continue;
            anyStep = true;
            if (rs.StepWarmupSecondsRemaining > 0) warming = true;
        }
        if (!anyStep && _warmup.Bands.Count == 0) return;
        _warmup.Observe(x, warming);
        _warmup.DropBefore(cutoff);
        SyncWarmupAnnotations();
    }

    private void SyncWarmupAnnotations()
    {
        var bands = _warmup.Bands;
        while (_warmupAnnotations.Count > bands.Count)
        {
            PlotModel.Annotations.Remove(_warmupAnnotations[^1]);
            _warmupAnnotations.RemoveAt(_warmupAnnotations.Count - 1);
        }
        while (_warmupAnnotations.Count < bands.Count)
        {
            var a = new RectangleAnnotation
            {
                Fill = OxyColor.FromAColor(40, OxyColors.Gray),
                Text = "warming up", TextColor = OxyColors.DimGray, FontSize = 10,
                TextVerticalAlignment = OxyPlot.VerticalAlignment.Top,
                Layer = AnnotationLayer.BelowSeries,
            };
            _warmupAnnotations.Add(a);
            PlotModel.Annotations.Add(a);
        }
        for (int i = 0; i < bands.Count; i++)
        {
            _warmupAnnotations[i].MinimumX = bands[i].Start;
            _warmupAnnotations[i].MaximumX = bands[i].End;
        }
    }

    private void RefreshGoldenRunNames()
    {
        GoldenRunNames.Clear();
        foreach (var run in _engine.Settings.GoldenRuns)
            GoldenRunNames.Add(run.Name);
    }

    private void RaiseCanExec()
    {
        CaptureGoldenRunCommand.RaiseCanExecuteChanged();
        CancelCaptureCommand.RaiseCanExecuteChanged();
        AcknowledgeCommand.RaiseCanExecuteChanged();
    }

    public void Dispose()
    {
        _bannerTimer?.Stop();
        _bannerTimer = null;
        _engine.SampleProcessed   -= OnSampleProcessed;
        _engine.AlarmStateChanged -= OnAlarmStateChanged;
        _engine.GoldenRunCaptured -= OnGoldenRunCaptured;
        _engine.GoldenRunCaptureFinished -= OnGoldenRunCaptureFinished;
        _engine.RatiosReloaded    -= OnRatiosReloaded;
#pragma warning disable CS0618 // AxisChanged: still the supported zoom/pan hook in OxyPlot 2.2.
        _timeAxis.AxisChanged     -= OnTimeAxisChanged;
#pragma warning restore CS0618
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}
