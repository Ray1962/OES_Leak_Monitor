using System.Globalization;
using OesLeakMonitor.RemoteClient;

namespace OES_Leak_Monitor.Remote;

/// <summary>The spectrometer as the Remote API reports it, read off the device view-model.</summary>
public readonly record struct RemoteDeviceState(bool Connected, bool Acquiring, bool Busy, bool TestMode, string StatusText);

/// <summary>Everything a <c>/status</c> document is built from, captured at one moment.</summary>
public sealed record RemoteState(
    LeakMonitorSnapshot? Snapshot,
    RemoteDeviceState Device,
    string Source,
    string? ActiveGoldenRun,
    GoldenRunCaptureResultDto? LastCapture,
    BatchDto? LastBatch,
    bool Remote = false);

/// <summary>
/// Engine types → the JSON contract. Pure, so it is tested on its own and can run on any
/// thread. Enum values go out as their <b>names</b>: several of these enums are SECS wire
/// formats whose declaration order is the encoding, and the JSON must not inherit that.
/// </summary>
public static class RemoteMapper
{
    public static string Source(bool replayActive, bool testMode) =>
        replayActive ? RemoteValues.SourceReplay
        : testMode ? RemoteValues.SourceTest
        : RemoteValues.SourceLive;

    public static string Time(DateTimeOffset t) => t.ToString(RemoteJson.TimeFormat, CultureInfo.InvariantCulture);

    /// <summary>A <see cref="DateTime"/> as the App stores it: Local or Utc kind, Unspecified read
    /// as local. "" for an unset one — <c>default(DateTime)</c> shifted to a positive UTC offset
    /// is before year 1 and would throw.</summary>
    public static string Time(DateTime t)
    {
        if (t == default) return "";
        // A UTC time is written in the App's local offset too, so every time in the API reads
        // the same way (a Golden Run's capture time is stored in UTC).
        return Time(t.Kind == DateTimeKind.Utc
            ? new DateTimeOffset(t).ToLocalTime()
            : new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Local)));
    }

    public static StatusDto Status(RemoteState s, DateTimeOffset now)
    {
        var snap = s.Snapshot;
        var dto = new StatusDto
        {
            Source = s.Source,
            ControlMode = s.Remote ? RemoteValues.ControlRemote : RemoteValues.ControlLocal,
            Time = Time(now),
            Device = new DeviceDto
            {
                Connected = s.Device.Connected,
                Acquiring = s.Device.Acquiring,
                Busy = s.Device.Busy,
                TestMode = s.Device.TestMode,
                Status = s.Device.StatusText ?? "",
            },
            GoldenRun = new GoldenRunStatusDto
            {
                Active = s.ActiveGoldenRun,
                LastCaptureResult = s.LastCapture,
            },
            LastBatch = s.LastBatch,
        };
        if (snap is null) return dto;

        dto.FrameTime = snap.Timestamp == default ? null : Time(snap.Timestamp);
        dto.OverallLevel = snap.Overall.ToString();
        dto.PlasmaPresent = snap.PlasmaPresent;
        dto.Process = new ProcessDto
        {
            Class = snap.ProcessClass,
            State = snap.ProcessClassState.ToString(),
            StepIndex = snap.ProcessStepIndex,
        };
        dto.ToolEvent = new ToolEventDto
        {
            State = snap.ToolEventState.ToString(),
            WindowClass = snap.ToolWindowClass,
            LastCeid = snap.LastToolCeid,
        };
        dto.GoldenRun.Capture = new CaptureDto { Running = snap.CaptureActive, Progress = snap.CaptureProgress01 };
        var rate = snap.LeakRate;
        dto.LeakRate = new LeakRateDto
        {
            Calibration = snap.ActiveCalibration,
            CalibrationStatus = snap.CalibrationStatus.ToString(),
            Value = rate is { HasEstimate: true } ? N(rate.LeakRate) : null,
            Sigma = rate is { HasEstimate: true } ? N(rate.Sigma) : null,
            Confidence = rate is { HasEstimate: true } ? N(rate.Confidence) : null,
        };
        dto.Ratios = snap.Ratios.Select(Ratio).ToList();
        return dto;
    }

    public static RatioDto Ratio(RatioSnapshot r) => new()
    {
        Key = r.Key,
        Name = r.DisplayName,
        Role = r.Role.ToString(),
        Mode = r.Mode.ToString(),
        State = r.State.ToString(),
        RaisedBy = Paths(r.RaisedBy),
        Value = N(r.RawRatio),
        Smoothed = N(r.SmoothedRatio),
        // One number, two meanings: for a reading with a pedestal the engine puts a σ-score
        // where the percentage would be. Two fields, so neither is ever read as the other.
        PercentOfBaseline = r.HasBaseline && !r.HasPedestal ? N(r.PercentOfBaseline) : null,
        SigmaScore = r.HasBaseline && r.HasPedestal ? N(r.PercentOfBaseline) : null,
        BaselineMean = r.HasBaseline ? N(r.BaselineMean) : null,
        BaselineSigma = r.HasBaseline ? N(r.BaselineSigma) : null,
        Warn = r.HasBaseline ? N(r.WarnThreshold) : null,
        Alarm = r.HasBaseline ? N(r.AlarmThreshold) : null,
        SlopePerMinute = N(r.SlopePerMinute),
        NumeratorSnr = N(r.NumeratorSnr),
        DenominatorSnr = N(r.DenominatorSnr),
        StepRise = N(r.StepRise),
        PlasmaPresent = r.PlasmaPresent,
    };

    /// <param name="onLoss">The remote capture's <c>onLoss</c>; null for one started on the App.</param>
    /// <param name="stored">Whether the run was written. Null: as the engine left it — stored
    /// when accepted and no question arose.</param>
    public static GoldenRunCaptureResultDto Capture(GoldenRunCaptureResult r, string? onLoss = null, bool? stored = null) => new()
    {
        Name = r.Run.Name,
        Accepted = r.Accepted,
        NeedsConfirmation = r.NeedsConfirmation,
        Stored = stored ?? (r.Accepted && !r.NeedsConfirmation),
        OnLoss = onLoss,
        Baselines = r.BaselineCount,
        Active = r.ActiveGoldenRun,
        Rejected = r.Rejected.Select(Reason).ToList(),
        Lost = r.Lost.Select(Reason).ToList(),
    };

    public static GoldenRunInfoDto Run(GoldenRun g) => new()
    {
        Name = g.Name,
        Captured = Time(g.CapturedUtc.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(g.CapturedUtc, DateTimeKind.Utc)
            : g.CapturedUtc),
        DurationSeconds = g.DurationSeconds,
        Baselines = g.Baselines.Count,
    };

    public static StepDto Step(StepSummary s) => new()
    {
        Index = s.Index,
        Class = s.Class,
        Start = Time(s.Start),
        End = Time(s.End),
        DurationSeconds = s.DurationSeconds,
        Frames = s.Frames,
        Complete = s.Complete,
        Medians = s.Medians.Where(kv => N(kv.Value) is not null).ToDictionary(kv => kv.Key, kv => kv.Value),
    };

    public static BatchDto Batch(BatchSummary b) => new()
    {
        Index = b.Index,
        Start = Time(b.Start),
        End = Time(b.End),
        Steps = b.Steps.Select(Step).ToList(),
    };

    private static RatioReasonDto Reason(GoldenRunRatioRejection r) => new() { Name = r.DisplayName, Reason = r.Reason };

    private static string Paths(JudgingPaths p)
    {
        var parts = new List<string>(2);
        if (p.HasFlag(JudgingPaths.GoldenRun)) parts.Add(nameof(JudgingPaths.GoldenRun));
        if (p.HasFlag(JudgingPaths.Step)) parts.Add(nameof(JudgingPaths.Step));
        return string.Join(",", parts);
    }

    /// <summary>NaN and infinities have no JSON form; the contract says null.</summary>
    private static double? N(double v) => double.IsNaN(v) || double.IsInfinity(v) ? null : v;
}
