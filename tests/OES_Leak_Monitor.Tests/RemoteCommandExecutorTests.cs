using OES_Leak_Monitor.Remote;
using OesLeakMonitor.RemoteClient;
using Xunit;

namespace OES_Leak_Monitor.Tests;

/// <summary>
/// What a remote command does once the server has let it through: the Local refusal, the
/// checks before acting, the wait for the effect (plan Q10) and what is reported back. The
/// target is a fake App whose device reacts like the real one — asynchronously, through Busy.
/// </summary>
public sealed class RemoteCommandExecutorTests
{
    private sealed class FakeTarget : IRemoteControlTarget
    {
        public bool IsRemote { get; set; } = true;
        public bool Connected, Acquiring, Busy, Capturing, Latched;
        public string StatusText = "Disconnected";
        public string? Active = "Ar 300";
        public readonly HashSet<string> Runs = new() { "Ar 300", "N2" };
        public readonly List<string> Calls = new();

        /// <summary>What a Connect/Start does: by default it succeeds after a short while.</summary>
        public Func<Task>? OnConnect, OnStart;
        public bool CommandEnabled = true;

        public RemoteDeviceState Device => new(Connected, Acquiring, Busy, false, StatusText);
        public bool IsCapturing => Capturing;
        public bool HasLatchedAlarm => Latched;
        public string? ActiveGoldenRun => Active;
        public double DefaultCaptureSeconds => 60;
        public bool HasGoldenRun(string name) => Runs.Contains(name);

        public bool Connect()
        {
            Calls.Add("connect");
            if (!CommandEnabled) return false;
            Busy = true;
            _ = (OnConnect ?? (async () => { await Task.Delay(30); Connected = true; StatusText = "Connected"; Busy = false; }))();
            return true;
        }

        public bool Disconnect()
        {
            Calls.Add("disconnect");
            _ = Task.Run(async () => { await Task.Delay(30); Connected = false; Acquiring = false; });
            return true;
        }

        public bool StartAcquisition()
        {
            Calls.Add("start");
            Busy = true;
            _ = (OnStart ?? (async () => { await Task.Delay(30); Acquiring = true; Busy = false; }))();
            return true;
        }

        public bool StopAcquisition()
        {
            Calls.Add("stop");
            _ = Task.Run(async () => { await Task.Delay(30); Acquiring = false; });
            return true;
        }

        public void SelectGoldenRun(string name) { Calls.Add("select " + name); Active = name; }

        public void BeginCapture(string name, double seconds, bool replaceOnLoss)
        {
            Calls.Add($"capture {name} {seconds} {(replaceOnLoss ? "replace" : "keep-old")}");
            Capturing = true;
        }

        public void CancelCapture() { Calls.Add("cancel"); Capturing = false; }
        public void Acknowledge() { Calls.Add("ack"); Latched = false; }
        public void Reset(bool clearAlarms, string? reason) { Calls.Add($"reset {clearAlarms} {reason}"); if (clearAlarms) Latched = false; }
    }

    private readonly FakeTarget _t = new();
    private readonly List<(string Code, string Detail)> _log = new();

    private RemoteCommandExecutor Executor(TimeSpan? timeout = null) =>
        new(_t, () => new StatusDto { Device = new DeviceDto { Connected = _t.Connected, Acquiring = _t.Acquiring } },
            onUi: f => { f(); return Task.CompletedTask; },
            timeout: timeout ?? TimeSpan.FromSeconds(5),
            log: (code, detail) => { lock (_log) _log.Add((code, detail)); });

    private Task<RemoteCommandResult> Run(RemoteCommand c, TimeSpan? timeout = null) =>
        Executor(timeout).ExecuteAsync(c, CancellationToken.None);

    [Fact]
    public async Task In_local_every_command_is_refused_and_nothing_is_done()
    {
        _t.IsRemote = false;
        foreach (RemoteCommandKind k in Enum.GetValues<RemoteCommandKind>())
        {
            var r = await Run(new RemoteCommand(k, Name: "Ar 300"));
            Assert.Equal((409, RemoteErrorCodes.NotInRemoteMode), (r.HttpStatus, r.ErrorCode));
        }
        Assert.Empty(_t.Calls);
    }

    [Fact]
    public async Task Connect_answers_once_connected_and_the_status_shows_it()
    {
        var r = await Run(new RemoteCommand(RemoteCommandKind.Connect));

        Assert.Equal(200, r.HttpStatus);
        Assert.True(r.Status.Device.Connected);
        Assert.Equal(new[] { "connect" }, _t.Calls);
    }

    [Fact]
    public async Task A_connect_that_fails_is_a_device_error_with_the_device_status()
    {
        _t.OnConnect = async () => { await Task.Delay(30); _t.StatusText = "Error: no device"; _t.Busy = false; };

        var r = await Run(new RemoteCommand(RemoteCommandKind.Connect));

        Assert.Equal((502, RemoteErrorCodes.DeviceError), (r.HttpStatus, r.ErrorCode));
        Assert.Contains("no device", r.Message);
    }

    [Fact]
    public async Task An_effect_that_never_appears_is_a_timeout_carrying_the_status()
    {
        _t.OnStart = () => Task.CompletedTask;   // stays Busy, never acquires
        _t.Connected = true;

        var r = await Run(new RemoteCommand(RemoteCommandKind.Start), TimeSpan.FromMilliseconds(300));

        Assert.Equal((504, RemoteErrorCodes.Timeout), (r.HttpStatus, r.ErrorCode));
        Assert.NotNull(r.Status);
    }

    [Fact]
    public async Task A_command_already_in_effect_succeeds_without_acting()
    {
        _t.Connected = true;
        _t.Acquiring = true;

        Assert.Equal(200, (await Run(new RemoteCommand(RemoteCommandKind.Connect))).HttpStatus);
        Assert.Equal(200, (await Run(new RemoteCommand(RemoteCommandKind.Start))).HttpStatus);
        Assert.Empty(_t.Calls);
    }

    [Fact]
    public async Task Start_while_disconnected_is_invalid_state()
    {
        var r = await Run(new RemoteCommand(RemoteCommandKind.Start));

        Assert.Equal((409, RemoteErrorCodes.InvalidState), (r.HttpStatus, r.ErrorCode));
        Assert.Empty(_t.Calls);
    }

    [Fact]
    public async Task A_busy_device_is_refused_as_busy()
    {
        _t.Busy = true;

        var r = await Run(new RemoteCommand(RemoteCommandKind.Connect));

        Assert.Equal((409, RemoteErrorCodes.Busy), (r.HttpStatus, r.ErrorCode));
        Assert.Empty(_t.Calls);
    }

    [Fact]
    public async Task A_command_the_device_will_not_take_is_invalid_state()
    {
        _t.CommandEnabled = false;

        var r = await Run(new RemoteCommand(RemoteCommandKind.Connect));

        Assert.Equal((409, RemoteErrorCodes.InvalidState), (r.HttpStatus, r.ErrorCode));
    }

    [Fact]
    public async Task Start_then_stop_then_disconnect()
    {
        _t.Connected = true;

        Assert.Equal(200, (await Run(new RemoteCommand(RemoteCommandKind.Start))).HttpStatus);
        Assert.True(_t.Acquiring);
        Assert.Equal(200, (await Run(new RemoteCommand(RemoteCommandKind.Stop))).HttpStatus);
        Assert.False(_t.Acquiring);
        Assert.Equal(200, (await Run(new RemoteCommand(RemoteCommandKind.Disconnect))).HttpStatus);
        Assert.False(_t.Connected);
    }

    [Fact]
    public async Task Selecting_a_stored_run_makes_it_active()
    {
        var r = await Run(new RemoteCommand(RemoteCommandKind.SelectGoldenRun, Name: "N2"));

        Assert.Equal(200, r.HttpStatus);
        Assert.Equal("N2", _t.Active);
    }

    [Fact]
    public async Task Selecting_an_unknown_run_is_404_and_leaves_the_active_one()
    {
        var r = await Run(new RemoteCommand(RemoteCommandKind.SelectGoldenRun, Name: "nope"));

        Assert.Equal((404, RemoteErrorCodes.GoldenRunNotFound), (r.HttpStatus, r.ErrorCode));
        Assert.Equal("Ar 300", _t.Active);
    }

    [Fact]
    public async Task Selecting_without_a_name_is_a_bad_request()
    {
        var r = await Run(new RemoteCommand(RemoteCommandKind.SelectGoldenRun, Name: " "));

        Assert.Equal((400, RemoteErrorCodes.BadRequest), (r.HttpStatus, r.ErrorCode));
    }

    [Fact]
    public async Task A_capture_answers_202_once_begun_with_the_defaults_filled_in()
    {
        _t.Connected = _t.Acquiring = true;

        var r = await Run(new RemoteCommand(RemoteCommandKind.CaptureGoldenRun, Name: "Ar 300"));

        Assert.Equal(202, r.HttpStatus);
        Assert.Equal(new[] { "capture Ar 300 60 keep-old" }, _t.Calls);
    }

    [Fact]
    public async Task A_capture_passes_its_length_and_replace()
    {
        _t.Connected = _t.Acquiring = true;

        await Run(new RemoteCommand(RemoteCommandKind.CaptureGoldenRun, Name: "new", Seconds: 75, OnLoss: "replace"));

        Assert.Equal(new[] { "capture new 75 replace" }, _t.Calls);
    }

    [Theory]
    [InlineData("", null, null)]
    [InlineData("x", 4.0, null)]
    [InlineData("x", 601.0, null)]
    [InlineData("x", null, "overwrite")]
    public async Task A_capture_with_a_bad_parameter_is_a_bad_request(string name, double? seconds, string? onLoss)
    {
        _t.Connected = _t.Acquiring = true;

        var r = await Run(new RemoteCommand(RemoteCommandKind.CaptureGoldenRun, Name: name, Seconds: seconds, OnLoss: onLoss));

        Assert.Equal((400, RemoteErrorCodes.BadRequest), (r.HttpStatus, r.ErrorCode));
        Assert.Empty(_t.Calls);
    }

    [Fact]
    public async Task A_capture_while_not_acquiring_or_already_capturing_is_invalid_state()
    {
        _t.Connected = true;
        Assert.Equal(RemoteErrorCodes.InvalidState,
            (await Run(new RemoteCommand(RemoteCommandKind.CaptureGoldenRun, Name: "x"))).ErrorCode);

        _t.Acquiring = _t.Capturing = true;
        Assert.Equal(RemoteErrorCodes.InvalidState,
            (await Run(new RemoteCommand(RemoteCommandKind.CaptureGoldenRun, Name: "x"))).ErrorCode);
        Assert.Empty(_t.Calls);
    }

    [Fact]
    public async Task Cancel_needs_a_capture_running()
    {
        Assert.Equal(RemoteErrorCodes.InvalidState, (await Run(new RemoteCommand(RemoteCommandKind.CancelCapture))).ErrorCode);

        _t.Capturing = true;
        Assert.Equal(200, (await Run(new RemoteCommand(RemoteCommandKind.CancelCapture))).HttpStatus);
        Assert.False(_t.Capturing);
    }

    [Fact]
    public async Task Acknowledge_needs_a_latched_alarm()
    {
        Assert.Equal(RemoteErrorCodes.InvalidState, (await Run(new RemoteCommand(RemoteCommandKind.Acknowledge))).ErrorCode);

        _t.Latched = true;
        Assert.Equal(200, (await Run(new RemoteCommand(RemoteCommandKind.Acknowledge))).HttpStatus);
        Assert.Equal(new[] { "ack" }, _t.Calls);
    }

    [Fact]
    public async Task Clearing_alarms_in_a_reset_needs_a_reason()
    {
        var r = await Run(new RemoteCommand(RemoteCommandKind.Reset, ClearAlarms: true));
        Assert.Equal((400, RemoteErrorCodes.BadRequest), (r.HttpStatus, r.ErrorCode));

        Assert.Equal(200, (await Run(new RemoteCommand(RemoteCommandKind.Reset))).HttpStatus);
        Assert.Equal(200, (await Run(new RemoteCommand(RemoteCommandKind.Reset, ClearAlarms: true, Reason: "next lot"))).HttpStatus);
        Assert.Equal(new[] { "reset False ", "reset True next lot" }, _t.Calls);
    }

    [Fact]
    public async Task Every_command_is_audited_with_its_outcome()
    {
        _t.Latched = true;
        await Run(new RemoteCommand(RemoteCommandKind.Acknowledge));
        await Run(new RemoteCommand(RemoteCommandKind.Start));

        Assert.Equal(2, _log.Count);
        Assert.All(_log, l => Assert.Equal("RemoteCommand", l.Code));
        Assert.Contains("Acknowledge", _log[0].Detail);
        Assert.Contains("200", _log[0].Detail);
        Assert.Contains("InvalidState", _log[1].Detail);
    }

    [Fact]
    public async Task Commands_run_one_at_a_time()
    {
        _t.Connected = true;
        var ex = Executor();
        var start = ex.ExecuteAsync(new RemoteCommand(RemoteCommandKind.Start), CancellationToken.None);
        var stop = ex.ExecuteAsync(new RemoteCommand(RemoteCommandKind.Stop), CancellationToken.None);

        await Task.WhenAll(start, stop);

        // Stop waited for Start to finish, so it found acquisition running and stopped it.
        Assert.Equal(new[] { "start", "stop" }, _t.Calls);
        Assert.False(_t.Acquiring);
    }
}
