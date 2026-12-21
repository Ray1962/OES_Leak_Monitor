using System.Text.Json;
using OES_Leak_Monitor.Remote;
using OesLeakMonitor.RemoteClient;
using Xunit;

namespace OES_Leak_Monitor.Tests;

/// <summary>
/// What the Remote API says about the App: the engine's snapshot and results as the JSON
/// contract has them — names not numbers, null not NaN, a σ-score never passed off as a
/// percentage.
/// </summary>
public class RemoteMapperTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 14, 3, 5, TimeSpan.FromHours(8));

    private static RemoteDeviceState Device(bool connected = true, bool acquiring = true) =>
        new(connected, acquiring, Busy: false, TestMode: true, StatusText: "Acquiring");

    private static RatioSnapshot Ratio(RatioState state = RatioState.Normal, bool pedestal = false,
                                       double percent = 101, bool hasBaseline = true) =>
        new("R_1", "N2 357 / Ar 750.4", state,
            RawRatio: 0.05, SmoothedRatio: 0.051,
            HasBaseline: hasBaseline, BaselineMean: 0.05, BaselineSigma: 0.001,
            PercentOfBaseline: percent,
            WarnThreshold: 0.0525, AlarmThreshold: 0.056,
            SlopePerMinute: 0.4, PlasmaPresent: true,
            NumeratorIntensity: 900, DenominatorIntensity: 18000,
            RatioNoiseSigma: 0.0008, NumeratorSnr: 40, DenominatorSnr: 120,
            Mode: MonitorMode.Ratio, Role: RatioRole.Alarm, HasPedestal: pedestal);

    [Fact]
    public void Status_carries_the_snapshot_level_ratios_and_leak_rate_by_name()
    {
        var status = RemoteMapper.Status(new RemoteState(
            SnapshotBuilder.Leaking(), Device(), RemoteValues.SourceTest, "Recipe Ar", null, null), Now);

        Assert.Equal("1", status.ApiVersion);
        Assert.Equal("test", status.Source);
        Assert.Equal("Local", status.ControlMode);
        Assert.Equal("2026-12-21T14:03:05.000+08:00", status.Time);
        Assert.Equal("Alarm", status.OverallLevel);
        Assert.True(status.PlasmaPresent);
        Assert.Equal("Recipe Ar", status.GoldenRun.Active);
        Assert.Equal(new[] { "Alarm", "Warning", "Normal" }, status.Ratios.Select(r => r.State));
        Assert.Equal("N2 337.1 / Ar 750.4", status.Ratios[0].Name);
        Assert.Equal("R_ec3adb8f", status.Ratios[0].Key);
        Assert.Equal("Active", status.LeakRate.CalibrationStatus);
        Assert.Equal("Air 2026-08", status.LeakRate.Calibration);
        Assert.Equal(1.8e-4, status.LeakRate.Value);
        Assert.True(status.Device.Connected);
        Assert.True(status.Device.TestMode);
        Assert.Equal("Acquiring", status.Device.Status);
        Assert.NotNull(status.FrameTime);
    }

    [Fact]
    public void Before_the_first_frame_status_is_idle_with_no_ratios()
    {
        var status = RemoteMapper.Status(new RemoteState(
            null, Device(connected: false, acquiring: false), RemoteValues.SourceLive, null, null, null), Now);

        Assert.Equal("Idle", status.OverallLevel);
        Assert.Empty(status.Ratios);
        Assert.Null(status.FrameTime);
        Assert.Null(status.GoldenRun.Active);
        Assert.False(status.Device.Connected);
    }

    [Fact]
    public void A_frame_without_a_timestamp_has_no_frame_time_instead_of_throwing()
    {
        // DateTime.MinValue shifted to a positive UTC offset is before year 1.
        var status = RemoteMapper.Status(new RemoteState(
            new LeakMonitorSnapshot { Overall = LeakAlarmLevel.Normal }, Device(), "live", null, null, null), Now);

        Assert.Null(status.FrameTime);
        Assert.Equal("Normal", status.OverallLevel);
        Assert.Equal("", RemoteMapper.Time(default(DateTime)));
    }

    [Fact]
    public void A_leak_rate_estimate_that_has_none_is_null()
    {
        var snap = SnapshotBuilder.Quiet();

        var status = RemoteMapper.Status(new RemoteState(snap, Device(), "live", null, null, null), Now);

        Assert.Null(status.LeakRate.Value);
        Assert.Equal("NotCalibrated", status.LeakRate.CalibrationStatus);
    }

    [Fact]
    public void A_pedestal_reading_reports_a_sigma_score_and_no_percentage()
    {
        var dto = RemoteMapper.Ratio(Ratio(pedestal: true, percent: 3.2));

        Assert.Null(dto.PercentOfBaseline);
        Assert.Equal(3.2, dto.SigmaScore);
    }

    [Fact]
    public void An_ordinary_reading_reports_a_percentage_and_no_sigma_score()
    {
        var dto = RemoteMapper.Ratio(Ratio(percent: 112));

        Assert.Equal(112, dto.PercentOfBaseline);
        Assert.Null(dto.SigmaScore);
    }

    [Fact]
    public void Without_a_baseline_there_is_no_percentage_either()
    {
        var dto = RemoteMapper.Ratio(Ratio(RatioState.NoBaseline, percent: 0, hasBaseline: false));

        Assert.Null(dto.PercentOfBaseline);
        Assert.Null(dto.BaselineMean);
        Assert.Null(dto.BaselineSigma);
    }

    [Fact]
    public void A_number_the_engine_does_not_have_is_null_not_NaN()
    {
        var dto = RemoteMapper.Ratio(Ratio() with { StepRise = double.NaN });
        Assert.Null(dto.StepRise);

        string json = RemoteJson.Serialize(dto);
        Assert.DoesNotContain("NaN", json);
    }

    [Theory]
    [InlineData(JudgingPaths.None, "")]
    [InlineData(JudgingPaths.GoldenRun, "GoldenRun")]
    [InlineData(JudgingPaths.Step, "Step")]
    [InlineData(JudgingPaths.GoldenRun | JudgingPaths.Step, "GoldenRun,Step")]
    public void Raised_by_names_the_paths(JudgingPaths paths, string expected) =>
        Assert.Equal(expected, RemoteMapper.Ratio(Ratio(RatioState.Alarm) with { RaisedBy = paths }).RaisedBy);

    [Theory]
    [InlineData(RatioState.NotApplicable, "NotApplicable")]
    [InlineData(RatioState.LowSignal, "LowSignal")]
    [InlineData(RatioState.Observing, "Observing")]
    public void States_go_out_as_their_names(RatioState state, string expected) =>
        Assert.Equal(expected, RemoteMapper.Ratio(Ratio(state)).State);

    [Theory]
    [InlineData(true, true, "replay")]
    [InlineData(true, false, "replay")]
    [InlineData(false, true, "test")]
    [InlineData(false, false, "live")]
    public void Source_is_replay_before_test_before_live(bool replay, bool testMode, string expected) =>
        Assert.Equal(expected, RemoteMapper.Source(replay, testMode));

    [Fact]
    public void A_capture_result_names_every_ratio_left_without_a_baseline_and_why()
    {
        var result = new GoldenRunCaptureResult
        {
            Run = new GoldenRun { Name = "2026-12-21" },
            Accepted = false,
            NeedsConfirmation = true,
            ActiveGoldenRun = "2026-12-20",
            Rejected = new[] { new GoldenRunRatioRejection { Key = "R_1", DisplayName = "NO / Ar", Reason = "low SNR" } },
            Lost = new[] { new GoldenRunRatioRejection { Key = "R_2", DisplayName = "OH / Ar", Reason = "would be lost" } },
        };

        var dto = RemoteMapper.Capture(result);

        Assert.Equal("2026-12-21", dto.Name);
        Assert.False(dto.Accepted);
        Assert.True(dto.NeedsConfirmation);
        Assert.Equal("2026-12-20", dto.Active);
        Assert.Equal("NO / Ar", Assert.Single(dto.Rejected).Name);
        Assert.Equal("low SNR", dto.Rejected[0].Reason);
        Assert.Equal("OH / Ar", Assert.Single(dto.Lost).Name);
    }

    [Fact]
    public void A_batch_carries_its_steps_with_times_and_medians()
    {
        var start = new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Local);
        var step = new StepSummary
        {
            Index = 3, Class = "A", Start = start, End = start.AddSeconds(40), Frames = 36, Complete = true,
            Medians = new Dictionary<string, double> { ["R_1"] = 0.0123 },
        };
        var batch = new BatchSummary { Index = 7, Start = start, End = start.AddSeconds(40), Steps = new[] { step } };

        var dto = RemoteMapper.Batch(batch);

        Assert.Equal(7, dto.Index);
        var s = Assert.Single(dto.Steps);
        Assert.Equal("A", s.Class);
        Assert.Equal(40, s.DurationSeconds);
        Assert.Equal(0.0123, s.Medians["R_1"]);
        Assert.Equal(start, DateTimeOffset.Parse(s.Start).LocalDateTime);
    }

    [Fact]
    public void A_golden_run_lists_its_name_capture_time_and_baseline_count()
    {
        var run = new GoldenRun
        {
            Name = "Ar 300", CapturedUtc = new DateTime(2026, 12, 21, 1, 0, 0, DateTimeKind.Utc),
            DurationSeconds = 60,
            Baselines = new List<GoldenRunRatioBaseline> { new(), new() },
        };

        var dto = RemoteMapper.Run(run);

        Assert.Equal("Ar 300", dto.Name);
        Assert.Equal(2, dto.Baselines);
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 1, 0, 0, TimeSpan.Zero), DateTimeOffset.Parse(dto.Captured));
        // Written in the App's local offset like every other time in the API, not as +00:00.
        var localOffset = TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 21, 1, 0, 0, DateTimeKind.Utc));
        Assert.EndsWith(RemoteMapper.Time(DateTimeOffset.Now.ToOffset(localOffset))[^6..], dto.Captured);
    }

    [Fact]
    public void Json_text_is_readable_not_escaped()
    {
        string json = RemoteJson.Serialize(new GoldenRunInfoDto { Name = "製程 A", Captured = "2026-12-21T14:03:05.000+08:00" });

        Assert.Contains("+08:00", json);
        Assert.Contains("製程 A", json);
    }

    [Fact]
    public void Status_json_uses_camelCase_names_the_client_reads_back()
    {
        var status = RemoteMapper.Status(new RemoteState(
            SnapshotBuilder.Leaking(), Device(), "live", "Recipe Ar", null, null), Now);

        string json = RemoteJson.Serialize(status);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("Alarm", doc.RootElement.GetProperty("overallLevel").GetString());
        Assert.Equal("Recipe Ar", doc.RootElement.GetProperty("goldenRun").GetProperty("active").GetString());

        var back = RemoteJson.Deserialize<StatusDto>(json)!;
        Assert.Equal(3, back.Ratios.Count);
        Assert.Equal("Alarm", back.OverallLevel);
    }
}
