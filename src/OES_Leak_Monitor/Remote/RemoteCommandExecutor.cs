using System.Diagnostics;
using OesLeakMonitor.RemoteClient;

namespace OES_Leak_Monitor.Remote;

/// <summary>
/// The App as the Remote API's commands see it. Everything here is called on the UI thread
/// (through the executor's <c>onUi</c>), the same thread the buttons run on, so a remote command
/// and the UI can never act on the device at the same moment.
/// </summary>
public interface IRemoteControlTarget
{
    bool IsRemote { get; }
    RemoteDeviceState Device { get; }
    bool IsCapturing { get; }
    bool HasLatchedAlarm { get; }
    string? ActiveGoldenRun { get; }
    double DefaultCaptureSeconds { get; }
    bool HasGoldenRun(string name);

    /// <summary>Device commands return false when the device will not take them now (the
    /// button would have been disabled); the effect then follows asynchronously.</summary>
    bool Connect();
    bool Disconnect();
    bool StartAcquisition();
    bool StopAcquisition();

    void SelectGoldenRun(string name);

    /// <summary>Begins a capture that raises no dialog: when it finishes, a loss of baselines
    /// is settled by <paramref name="replaceOnLoss"/> (plan Q9).</summary>
    void BeginCapture(string name, double seconds, bool replaceOnLoss);

    void CancelCapture();
    void Acknowledge();
    void Reset(bool clearAlarms, string? reason);
}

/// <summary>
/// Carries out a remote command (docs/dev/remote-api-plan.md Q8–Q10): refused unless the App is
/// in Remote, parameters checked, state checked, done on the UI thread, then the effect awaited
/// — a command answers once the App shows it, so the status it returns already says so. One
/// command at a time; a second waits for the first. Every command is audited with its outcome.
/// </summary>
public sealed class RemoteCommandExecutor : IRemoteCommands
{
    public const double MinCaptureSeconds = 5, MaxCaptureSeconds = 600;

    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(50);

    /// <summary>A device that never went Busy after a command has not started on it. Past this,
    /// "not busy and no effect" means the attempt ended without one.</summary>
    private static readonly TimeSpan SettleWithoutBusy = TimeSpan.FromSeconds(2);

    private readonly IRemoteControlTarget _target;
    private readonly Func<StatusDto> _status;
    private readonly Func<Action, Task> _onUi;
    private readonly TimeSpan _timeout;
    private readonly Action<string, string>? _log;
    private readonly SemaphoreSlim _one = new(1, 1);

    /// <param name="status">The status document after a command (the host's <c>Status()</c>).</param>
    /// <param name="onUi">Runs an action on the UI thread and completes when it has run.</param>
    /// <param name="timeout">How long to wait for an effect before answering 504 (plan: 30 s).</param>
    /// <param name="log">Audit sink: code, detail.</param>
    public RemoteCommandExecutor(IRemoteControlTarget target, Func<StatusDto> status, Func<Action, Task> onUi,
                                 TimeSpan? timeout = null, Action<string, string>? log = null)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        _status = status ?? throw new ArgumentNullException(nameof(status));
        _onUi = onUi ?? throw new ArgumentNullException(nameof(onUi));
        _timeout = timeout ?? TimeSpan.FromSeconds(30);
        _log = log;
    }

    public async Task<RemoteCommandResult> ExecuteAsync(RemoteCommand command, CancellationToken ct)
    {
        await _one.WaitAsync(ct).ConfigureAwait(false);
        RemoteCommandResult result;
        try
        {
            result = await Run(command).ConfigureAwait(false);
        }
        finally
        {
            _one.Release();
        }
        _log?.Invoke("RemoteCommand",
            $"{command.Kind}{Describe(command)} → {result.HttpStatus}" +
            (result.ErrorCode is null ? "" : $" {result.ErrorCode}: {result.Message}"));
        return result;
    }

    private static string Describe(RemoteCommand c) => c.Kind switch
    {
        RemoteCommandKind.SelectGoldenRun => $" “{c.Name}”",
        RemoteCommandKind.CaptureGoldenRun => $" “{c.Name}” {c.Seconds?.ToString("0") ?? "default"} s, onLoss={c.OnLoss ?? RemoteOnLoss.KeepOld}",
        RemoteCommandKind.Reset => c.ClearAlarms ? $" clearing alarms ({c.Reason})" : "",
        _ => "",
    };

    private async Task<RemoteCommandResult> Run(RemoteCommand c)
    {
        // Read the state and act in one UI-thread visit, so nothing changes between the check and
        // the action. The wait for the effect happens afterwards, off the UI thread.
        RemoteCommandResult? early = null;
        Func<RemoteDeviceState, bool>? done = null;
        Func<RemoteDeviceState, bool>? failed = null;
        bool deviceCommand = c.Kind is RemoteCommandKind.Connect or RemoteCommandKind.Disconnect
                                    or RemoteCommandKind.Start or RemoteCommandKind.Stop;

        await _onUi(() =>
        {
            if (!_target.IsRemote)
            {
                early = Fail(409, RemoteErrorCodes.NotInRemoteMode,
                    "The App is in Local control. An operator switches it to Remote on the Monitor tab.");
                return;
            }
            if (Invalid(c) is { } bad) { early = Fail(400, RemoteErrorCodes.BadRequest, bad); return; }

            var d = _target.Device;
            if (deviceCommand && d.Busy)
            {
                early = Fail(409, RemoteErrorCodes.Busy, $"The device is busy: {d.StatusText}");
                return;
            }

            switch (c.Kind)
            {
                case RemoteCommandKind.Connect:
                    if (d.Connected) { early = Ok(); return; }
                    if (!_target.Connect()) { early = Refused(d); return; }
                    done = s => s.Connected;
                    failed = s => !s.Connected && !s.Busy;
                    return;

                case RemoteCommandKind.Disconnect:
                    if (!d.Connected) { early = Ok(); return; }
                    if (!_target.Disconnect()) { early = Refused(d); return; }
                    done = s => !s.Connected;
                    return;

                case RemoteCommandKind.Start:
                    if (d.Acquiring) { early = Ok(); return; }
                    if (!d.Connected) { early = State("Not connected: connect the device first."); return; }
                    if (!_target.StartAcquisition()) { early = Refused(d); return; }
                    done = s => s.Acquiring;
                    failed = s => !s.Acquiring && !s.Busy;
                    return;

                case RemoteCommandKind.Stop:
                    if (!d.Acquiring) { early = Ok(); return; }
                    if (!_target.StopAcquisition()) { early = Refused(d); return; }
                    done = s => !s.Acquiring;
                    return;

                case RemoteCommandKind.SelectGoldenRun:
                    string name = c.Name!.Trim();
                    if (!_target.HasGoldenRun(name))
                    {
                        early = Fail(404, RemoteErrorCodes.GoldenRunNotFound, $"No stored Golden Run named “{name}”.");
                        return;
                    }
                    _target.SelectGoldenRun(name);
                    early = Ok();
                    return;

                case RemoteCommandKind.CaptureGoldenRun:
                    if (!d.Acquiring) { early = State("Not acquiring: a Golden Run is captured from live frames."); return; }
                    if (_target.IsCapturing) { early = State("A Golden Run capture is already running."); return; }
                    _target.BeginCapture(c.Name!.Trim(), c.Seconds ?? _target.DefaultCaptureSeconds,
                                         replaceOnLoss: c.OnLoss == RemoteOnLoss.Replace);
                    early = RemoteCommandResult.Accepted(_status());
                    return;

                case RemoteCommandKind.CancelCapture:
                    if (!_target.IsCapturing) { early = State("No Golden Run capture is running."); return; }
                    _target.CancelCapture();
                    early = Ok();
                    return;

                case RemoteCommandKind.Acknowledge:
                    if (!_target.HasLatchedAlarm) { early = State("No alarm is latched."); return; }
                    _target.Acknowledge();
                    early = Ok();
                    return;

                case RemoteCommandKind.Reset:
                    _target.Reset(c.ClearAlarms, c.ClearAlarms ? c.Reason!.Trim() : null);
                    early = Ok();
                    return;
            }
        }).ConfigureAwait(false);

        if (early is not null) return early;
        return await WaitFor(done!, failed).ConfigureAwait(false);
    }

    private static string? Invalid(RemoteCommand c)
    {
        switch (c.Kind)
        {
            case RemoteCommandKind.SelectGoldenRun:
                return string.IsNullOrWhiteSpace(c.Name) ? "“name” is required." : null;
            case RemoteCommandKind.CaptureGoldenRun:
                if (string.IsNullOrWhiteSpace(c.Name)) return "“name” is required.";
                if (c.Seconds is { } s && (double.IsNaN(s) || s < MinCaptureSeconds || s > MaxCaptureSeconds))
                    return $"“seconds” must be {MinCaptureSeconds:0}–{MaxCaptureSeconds:0}.";
                if (c.OnLoss is not null && c.OnLoss != RemoteOnLoss.KeepOld && c.OnLoss != RemoteOnLoss.Replace)
                    return $"“onLoss” must be “{RemoteOnLoss.KeepOld}” or “{RemoteOnLoss.Replace}”.";
                return null;
            case RemoteCommandKind.Reset:
                return c.ClearAlarms && string.IsNullOrWhiteSpace(c.Reason)
                    ? "Clearing alarms needs a “reason”; it goes into the App's log." : null;
            default:
                return null;
        }
    }

    /// <summary>Polls the device on the UI thread until the effect shows, the attempt visibly
    /// ended without it, or the time is up.</summary>
    private async Task<RemoteCommandResult> WaitFor(Func<RemoteDeviceState, bool> done, Func<RemoteDeviceState, bool>? failed)
    {
        var clock = Stopwatch.StartNew();
        bool sawBusy = false;
        while (true)
        {
            RemoteDeviceState d = default!;
            await _onUi(() => d = _target.Device).ConfigureAwait(false);
            if (done(d)) return Ok();
            sawBusy |= d.Busy;
            if (failed is not null && failed(d) && (sawBusy || clock.Elapsed > SettleWithoutBusy))
                return Fail(502, RemoteErrorCodes.DeviceError, $"The device did not do it: {d.StatusText}");
            if (clock.Elapsed > _timeout)
                return Fail(504, RemoteErrorCodes.Timeout,
                    $"No effect after {_timeout.TotalSeconds:0} s; the command may still complete. Device: {d.StatusText}");
            await Task.Delay(Poll).ConfigureAwait(false);
        }
    }

    private RemoteCommandResult Ok() => RemoteCommandResult.Ok(_status());

    private RemoteCommandResult Fail(int http, string code, string message) =>
        RemoteCommandResult.Fail(http, code, message, _status());

    private RemoteCommandResult State(string message) => Fail(409, RemoteErrorCodes.InvalidState, message);

    private RemoteCommandResult Refused(RemoteDeviceState d) =>
        State($"The device will not take that command now: {d.StatusText}");
}
