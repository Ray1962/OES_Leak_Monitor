using System.Text.Json;
using OES_Leak_Monitor.Remote;
using OesLeakMonitor.RemoteClient;
using Xunit;

namespace OES_Leak_Monitor.Tests;

/// <summary>
/// The glue between the App and the Remote API: which App happening becomes which event, and
/// what <c>/status</c> says between them. The host is fed the way <c>SecsBridge</c> is — the
/// view-model calls it — so these tests drive it directly.
/// </summary>
public sealed class RemoteApiHostTests : IDisposable
{
    private readonly RemoteEventHub _hub = new();
    private readonly RemoteApiHost _host;
    private readonly RemoteSubscription _sub;

    public RemoteApiHostTests()
    {
        _host = new RemoteApiHost(_hub);
        _sub = _hub.Subscribe(lastEventId: null, includeSamples: true);
    }

    public void Dispose()
    {
        _sub.Dispose();
        _host.Dispose();
    }

    private List<(string Type, JsonElement Root)> Events()
    {
        var got = new List<(string, JsonElement)>();
        while (_sub.Reader.TryRead(out var f))
            got.Add((f.Type, JsonDocument.Parse(f.Json).RootElement));
        return got;
    }

    private static RemoteDeviceState Device(bool connected, bool acquiring = false, bool testMode = false) =>
        new(connected, acquiring, Busy: false, testMode, connected ? "Connected" : "Disconnected");

    [Fact]
    public void Status_reflects_the_latest_frame_device_and_baseline()
    {
        _host.OnDeviceState(Device(connected: true, acquiring: true));
        _host.OnGoldenRuns(new[] { new GoldenRun { Name = "Recipe Ar" } }, "Recipe Ar");
        _host.OnSample(SnapshotBuilder.Leaking());

        var s = _host.Status();

        Assert.Equal("Alarm", s.OverallLevel);
        Assert.True(s.Device.Acquiring);
        Assert.Equal("Recipe Ar", s.GoldenRun.Active);
        Assert.Equal("test", s.Source);   // the Leaking snapshot is a test-mode frame
    }

    [Fact]
    public void A_replay_reports_replay_whatever_the_frame_says()
    {
        _host.SetReplayActive(true);
        _host.OnSample(SnapshotBuilder.Leaking());

        Assert.Equal("replay", _host.Status().Source);
        Assert.Equal("replay", Events().Single(e => e.Type == "sample").Root.GetProperty("source").GetString());
    }

    [Fact]
    public void A_live_frame_from_real_hardware_is_live()
    {
        _host.OnDeviceState(Device(connected: true, acquiring: true, testMode: false));
        _host.OnSample(new LeakMonitorSnapshot { TestMode = false, Overall = LeakAlarmLevel.Normal });

        Assert.Equal("live", _host.Status().Source);
    }

    [Fact]
    public void A_test_mode_device_reports_test_before_any_frame()
    {
        _host.OnDeviceState(Device(connected: true, testMode: true));

        Assert.Equal("test", _host.Status().Source);
    }

    [Fact]
    public void Golden_runs_list_every_stored_run_and_the_active_one()
    {
        _host.OnGoldenRuns(new[] { new GoldenRun { Name = "A" }, new GoldenRun { Name = "B" } }, "B");

        var list = _host.GoldenRuns();

        Assert.Equal("B", list.Active);
        Assert.Equal(new[] { "A", "B" }, list.Runs.Select(r => r.Name));
    }

    [Fact]
    public void Selecting_another_golden_run_is_an_event_and_reloading_the_same_one_is_not()
    {
        _host.OnGoldenRuns(new[] { new GoldenRun { Name = "A" } }, "A");
        _host.OnGoldenRuns(new[] { new GoldenRun { Name = "A" } }, "A");
        _host.OnGoldenRuns(new[] { new GoldenRun { Name = "A" }, new GoldenRun { Name = "B" } }, "B");

        var selected = Events().Where(e => e.Type == "goldenRunSelected").ToList();
        Assert.Equal(2, selected.Count);   // null → A, A → B
        Assert.Equal("B", selected[1].Root.GetProperty("data").GetProperty("name").GetString());
    }

    [Fact]
    public void An_alarm_transition_names_the_ratios_behind_it_and_the_guards()
    {
        _host.OnSample(SnapshotBuilder.Leaking());
        Events();
        var guard = SnapshotBuilder.Leaking().Ratios[2] with { Role = RatioRole.Guard, DisplayName = "CO / Ar" };

        _host.OnAlarmStateChanged(new LeakAlarmEventArgs
        {
            OldLevel = LeakAlarmLevel.Warning, NewLevel = LeakAlarmLevel.Alarm, Guards = new[] { guard },
        });

        var e = Assert.Single(Events()).Root.GetProperty("data");
        Assert.Equal("Warning", e.GetProperty("oldLevel").GetString());
        Assert.Equal("Alarm", e.GetProperty("newLevel").GetString());
        Assert.Equal(new[] { "Alarm", "Warning" },
            e.GetProperty("ratios").EnumerateArray().Select(r => r.GetProperty("state").GetString()));
        Assert.Equal("CO / Ar", e.GetProperty("guards")[0].GetProperty("name").GetString());
    }

    [Fact]
    public void An_acknowledgement_says_who_and_what_was_cleared()
    {
        _host.OnAcknowledged(new LeakAcknowledgedEventArgs
        {
            User = "eng1", ClearedRatios = new[] { "N2 357 / Ar" },
            OldLevel = LeakAlarmLevel.Alarm, NewLevel = LeakAlarmLevel.Normal,
        });

        var (type, root) = Assert.Single(Events());
        Assert.Equal("acknowledged", type);
        Assert.Equal("eng1", root.GetProperty("data").GetProperty("user").GetString());
        Assert.Equal("N2 357 / Ar", root.GetProperty("data").GetProperty("clearedRatios")[0].GetString());
    }

    [Fact]
    public void A_capture_beginning_is_seen_once_on_the_frames()
    {
        var quiet = SnapshotBuilder.Quiet();
        _host.OnSample(quiet);
        _host.OnSample(new LeakMonitorSnapshot { CaptureActive = true, CaptureProgress01 = 0.1 });
        _host.OnSample(new LeakMonitorSnapshot { CaptureActive = true, CaptureProgress01 = 0.2 });

        Assert.Single(Events(), e => e.Type == "goldenRunCaptureStarted");
        Assert.True(_host.Status().GoldenRun.Capture.Running);
    }

    [Fact]
    public void A_finished_capture_is_an_event_and_stays_on_status()
    {
        var result = new GoldenRunCaptureResult
        {
            Run = new GoldenRun { Name = "Ar 300" }, Accepted = true, ActiveGoldenRun = "Ar 300",
        };

        _host.OnCaptureFinished(result);

        var e = Assert.Single(Events(), x => x.Type == "goldenRunCaptureFinished");
        Assert.True(e.Root.GetProperty("data").GetProperty("accepted").GetBoolean());
        Assert.Equal("Ar 300", _host.Status().GoldenRun.LastCaptureResult?.Name);
    }

    [Fact]
    public void Connecting_and_acquiring_are_events_on_change_only()
    {
        _host.OnDeviceState(Device(connected: false));
        _host.OnDeviceState(Device(connected: true));
        _host.OnDeviceState(Device(connected: true));
        _host.OnDeviceState(Device(connected: true, acquiring: true));
        _host.OnDeviceState(Device(connected: true, acquiring: false));

        Assert.Equal(new[] { "connectionChanged", "acquisitionStarted", "acquisitionStopped" },
            Events().Select(e => e.Type));
    }

    [Fact]
    public void An_acquisition_started_from_the_ui_says_so()
    {
        _host.OnDeviceState(Device(connected: true));
        Events();
        _host.OnDeviceState(Device(connected: true, acquiring: true));

        var e = Assert.Single(Events());
        Assert.Equal("ui", e.Root.GetProperty("data").GetProperty("by").GetString());
    }

    [Fact]
    public void A_completed_batch_is_an_event_and_the_last_batch_on_status()
    {
        var t = new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Local);
        var step = new StepSummary { Index = 1, Class = "A", Start = t, End = t.AddSeconds(30), Complete = true };

        _host.OnStepCompleted(step);
        _host.OnBatchCompleted(new BatchSummary { Index = 4, Start = t, End = t.AddSeconds(30), Steps = new[] { step } });

        Assert.Equal(new[] { "stepCompleted", "batchCompleted" }, Events().Select(e => e.Type));
        Assert.Equal(4, _host.Status().LastBatch?.Index);
    }

    [Fact]
    public void A_fault_says_which_whether_it_began_and_why()
    {
        _host.OnFault(SecsFault.ConnectionLost, set: true, "USB unplugged");

        var d = Assert.Single(Events()).Root.GetProperty("data");
        Assert.Equal("ConnectionLost", d.GetProperty("fault").GetString());
        Assert.True(d.GetProperty("set").GetBoolean());
        Assert.Equal("USB unplugged", d.GetProperty("detail").GetString());
    }

    [Fact]
    public void A_fault_is_an_event_when_it_begins_or_ends_not_each_time_it_is_restated()
    {
        // The App restates "not lost" on every device property change while connected; a
        // client must not be told a fault cleared that never began.
        _host.OnFault(SecsFault.ConnectionLost, set: false, null);
        _host.OnFault(SecsFault.ConnectionLost, set: false, null);
        _host.OnFault(SecsFault.ConnectionLost, set: true, "Disconnected");
        _host.OnFault(SecsFault.ConnectionLost, set: true, "Disconnected");
        _host.OnFault(SecsFault.AcquisitionError, set: true, "timeout");
        _host.OnFault(SecsFault.ConnectionLost, set: false, null);

        var faults = Events().Select(e => e.Root.GetProperty("data"))
            .Select(d => (d.GetProperty("fault").GetString(), d.GetProperty("set").GetBoolean())).ToList();
        Assert.Equal(new (string?, bool)[]
        {
            ("ConnectionLost", true), ("AcquisitionError", true), ("ConnectionLost", false),
        }, faults);
    }

    [Fact]
    public void A_reset_says_why_and_whether_alarms_were_cleared()
    {
        _host.OnRuntimeReset("operator reset", clearAlarms: false);

        var (type, root) = Assert.Single(Events());
        Assert.Equal("runtimeReset", type);
        Assert.False(root.GetProperty("data").GetProperty("clearAlarms").GetBoolean());
    }

    [Fact]
    public void A_frame_becomes_a_sample_with_its_ratios()
    {
        _host.OnSample(SnapshotBuilder.Leaking());

        var d = Events().Single(e => e.Type == "sample").Root.GetProperty("data");
        Assert.Equal("Alarm", d.GetProperty("overallLevel").GetString());
        Assert.Equal(3, d.GetProperty("ratios").GetArrayLength());
    }

    [Fact]
    public void Configured_off_nothing_listens()
    {
        _host.Configure(new RemoteApiSettings { Enabled = false, Port = 5180 });

        Assert.False(_host.IsListening);
        Assert.Equal("Off", _host.StatusText);
    }

    // ---- PR 2: control ------------------------------------------------------------------

    [Fact]
    public void The_control_mode_is_on_status_and_a_change_is_an_event_saying_who()
    {
        Assert.Equal("Local", _host.Status().ControlMode);

        _host.OnControlModeChanged(remote: true, by: "ui:eng1");

        Assert.Equal("Remote", _host.Status().ControlMode);
        var e = Assert.Single(Events(), x => x.Type == "controlModeChanged").Root.GetProperty("data");
        Assert.Equal(("Remote", "ui:eng1"), (e.GetProperty("mode").GetString(), e.GetProperty("by").GetString()));
    }

    [Fact]
    public void An_acquisition_a_remote_command_caused_says_remote_and_the_next_one_ui()
    {
        _host.OnDeviceState(Device(connected: true));
        Events();

        _host.MarkRemoteAction();
        _host.OnDeviceState(Device(connected: true, acquiring: true));
        _host.OnDeviceState(Device(connected: true, acquiring: false));

        var by = Events().Where(x => x.Type.StartsWith("acquisition"))
                         .Select(x => x.Root.GetProperty("data").GetProperty("by").GetString());
        Assert.Equal(new[] { "remote", "ui" }, by);
    }

    [Fact]
    public void A_remote_capture_reports_what_was_stored_and_the_onLoss_applied()
    {
        var result = new GoldenRunCaptureResult
        {
            Run = new GoldenRun { Name = "Ar 300" }, Accepted = true, NeedsConfirmation = true,
        };

        _host.OnCaptureFinished(result, onLoss: RemoteOnLoss.KeepOld, stored: false);

        var d = Assert.Single(Events(), x => x.Type == "goldenRunCaptureFinished").Root.GetProperty("data");
        Assert.False(d.GetProperty("stored").GetBoolean());
        Assert.Equal("keep-old", d.GetProperty("onLoss").GetString());
        Assert.True(d.GetProperty("needsConfirmation").GetBoolean());
    }

    [Fact]
    public void A_capture_from_the_ui_is_stored_when_accepted_without_a_question()
    {
        _host.OnCaptureFinished(new GoldenRunCaptureResult { Run = new GoldenRun { Name = "a" }, Accepted = true });
        Assert.True(_host.Status().GoldenRun.LastCaptureResult!.Stored);
        Assert.Null(_host.Status().GoldenRun.LastCaptureResult!.OnLoss);

        _host.OnCaptureFinished(new GoldenRunCaptureResult { Run = new GoldenRun { Name = "a" }, Accepted = true, NeedsConfirmation = true });
        Assert.False(_host.Status().GoldenRun.LastCaptureResult!.Stored);
    }

    [Fact]
    public void An_alarm_change_shows_on_status_at_once_not_a_frame_later()
    {
        // An acknowledge answers with the status after it; that must not still say Alarm.
        _host.OnSample(SnapshotBuilder.Leaking());
        Assert.Equal("Alarm", _host.Status().OverallLevel);

        _host.OnAlarmStateChanged(new LeakAlarmEventArgs { OldLevel = LeakAlarmLevel.Alarm, NewLevel = LeakAlarmLevel.Normal });

        Assert.Equal("Normal", _host.Status().OverallLevel);
    }

    [Fact]
    public async Task A_wrong_token_is_logged_once_however_often_it_is_tried()
    {
        var log = new List<string>();
        int port = FreePort();
        using var host = new RemoteApiHost(new RemoteEventHub(), log: (code, _) => { lock (log) log.Add(code); });
        host.Configure(new RemoteApiSettings { Enabled = true, Port = port, Token = "right" });
        using var http = new System.Net.Http.HttpClient();
        var client = new OesRemoteClient(new Uri($"http://localhost:{port}/"), http) { Token = "wrong" };

        for (int i = 0; i < 3; i++)
        {
            var ex = await Assert.ThrowsAsync<RemoteApiException>(() => client.ConnectAsync());
            Assert.Equal(RemoteErrorCodes.Unauthorized, ex.Code);
        }

        Assert.Single(log, c => c == "RemoteApi_Unauthorized");
    }

    [Fact]
    public async Task A_new_token_takes_effect_on_configure_without_a_restart()
    {
        int port = FreePort();
        using var host = new RemoteApiHost(new RemoteEventHub());
        host.Commands = new AlwaysOk(host);
        host.Configure(new RemoteApiSettings { Enabled = true, Port = port, Token = "one" });
        using var http = new System.Net.Http.HttpClient();
        var client = new OesRemoteClient(new Uri($"http://localhost:{port}/"), http) { Token = "two" };
        await Assert.ThrowsAsync<RemoteApiException>(() => client.ConnectAsync());

        host.Configure(new RemoteApiSettings { Enabled = true, Port = port, Token = "two" });

        await client.ConnectAsync();
    }

    private sealed class AlwaysOk : IRemoteCommands
    {
        private readonly RemoteApiHost _h;
        public AlwaysOk(RemoteApiHost h) => _h = h;
        public Task<RemoteCommandResult> ExecuteAsync(RemoteCommand c, CancellationToken ct) =>
            Task.FromResult(RemoteCommandResult.Ok(_h.Status()));
    }

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        int port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    [Fact]
    public void A_capture_begun_is_on_status_at_once_with_its_name_and_announced_once()
    {
        // The capture command answers with the status after it; it must already say running.
        _host.OnCaptureBegun("Ar 300");

        Assert.True(_host.Status().GoldenRun.Capture.Running);
        _host.OnSample(new LeakMonitorSnapshot { CaptureActive = false });   // a frame from before it
        Assert.True(_host.Status().GoldenRun.Capture.Running);
        _host.OnSample(new LeakMonitorSnapshot { CaptureActive = true });

        var started = Assert.Single(Events(), x => x.Type == "goldenRunCaptureStarted");
        Assert.Equal("Ar 300", started.Root.GetProperty("data").GetProperty("name").GetString());
    }

    [Fact]
    public void A_cancelled_capture_is_off_status_at_once()
    {
        _host.OnCaptureBegun("Ar 300");
        _host.OnSample(new LeakMonitorSnapshot { CaptureActive = true });

        _host.OnCaptureCancelled();

        Assert.False(_host.Status().GoldenRun.Capture.Running);
        _host.OnSample(new LeakMonitorSnapshot { CaptureActive = true });    // a frame from before it
        Assert.False(_host.Status().GoldenRun.Capture.Running);
    }
}
