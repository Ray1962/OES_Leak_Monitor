using System.Collections.Generic;

namespace OesLeakMonitor.RemoteClient;

// The JSON contract of /api/v1. Enum-like fields are strings on purpose (docs/dev/remote-api-plan.md
// Q16): the App may add a state, and a client built against an older copy of this library must
// still read the document instead of failing on a name it does not know. The values each field
// can take are listed in its comment and in RemoteValues.
//
// A number the App does not have (no baseline, step judging still warming up) is null, never NaN.

/// <summary><c>GET /api/v1/status</c> — the whole App in one document.</summary>
public sealed class StatusDto
{
    public string ApiVersion { get; set; } = RemoteValues.ApiVersion;

    /// <summary><c>live</c>, <c>test</c> or <c>replay</c> — whether the numbers come from a real plasma.</summary>
    public string Source { get; set; } = RemoteValues.SourceLive;

    /// <summary>When this document was built (ISO 8601 with offset).</summary>
    public string Time { get; set; } = "";

    /// <summary><c>Local</c> or <c>Remote</c>. Always <c>Local</c> until remote control exists.</summary>
    public string ControlMode { get; set; } = RemoteValues.ControlLocal;

    public DeviceDto Device { get; set; } = new();

    /// <summary>When the frame behind <see cref="OverallLevel"/> and <see cref="Ratios"/> was taken;
    /// null before the first frame.</summary>
    public string? FrameTime { get; set; }

    /// <summary><c>Idle</c>, <c>Normal</c>, <c>Warning</c> or <c>Alarm</c>.</summary>
    public string OverallLevel { get; set; } = "Idle";

    public bool PlasmaPresent { get; set; }
    public ProcessDto Process { get; set; } = new();
    public ToolEventDto ToolEvent { get; set; } = new();
    public GoldenRunStatusDto GoldenRun { get; set; } = new();
    public LeakRateDto LeakRate { get; set; } = new();
    public List<RatioDto> Ratios { get; set; } = new();
    public BatchDto? LastBatch { get; set; }
}

public sealed class DeviceDto
{
    public bool Connected { get; set; }
    public bool Acquiring { get; set; }
    public bool Busy { get; set; }
    public bool TestMode { get; set; }
    public string Status { get; set; } = "";
}

public sealed class ProcessDto
{
    /// <summary>Process class of the current step; "" when none is decided.</summary>
    public string Class { get; set; } = "";

    /// <summary><c>NotConfigured</c>, <c>NoStep</c>, <c>Deciding</c>, … — why <see cref="Class"/> is empty.</summary>
    public string State { get; set; } = "";

    public int StepIndex { get; set; }
}

public sealed class ToolEventDto
{
    /// <summary><c>Disabled</c>, <c>Unknown</c>, <c>InWindow</c> or <c>OutsideWindow</c>.</summary>
    public string State { get; set; } = "Disabled";

    public string WindowClass { get; set; } = "";
    public long LastCeid { get; set; }
}

public sealed class GoldenRunStatusDto
{
    /// <summary>Name of the baseline in use; null when none is selected.</summary>
    public string? Active { get; set; }

    public CaptureDto Capture { get; set; } = new();

    /// <summary>The most recent capture's outcome since the App started; null before one.</summary>
    public GoldenRunCaptureResultDto? LastCaptureResult { get; set; }
}

public sealed class CaptureDto
{
    public bool Running { get; set; }

    /// <summary>0–1 while running.</summary>
    public double Progress { get; set; }
}

public sealed class LeakRateDto
{
    /// <summary>Selected calibration's name; null when none.</summary>
    public string? Calibration { get; set; }

    /// <summary><c>NotCalibrated</c>, <c>Active</c> or <c>BaselineMismatch</c>.</summary>
    public string CalibrationStatus { get; set; } = "NotCalibrated";

    /// <summary>Estimated leak rate, mbar·L/s; null when there is no estimate.</summary>
    public double? Value { get; set; }

    public double? Sigma { get; set; }
    public double? Confidence { get; set; }
}

public sealed class RatioDto
{
    /// <summary>Stable key; survives a rename.</summary>
    public string Key { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary><c>Alarm</c>, <c>TrendOnly</c> or <c>Guard</c>.</summary>
    public string Role { get; set; } = "";

    /// <summary><c>Ratio</c> or <c>AbsoluteIntensity</c>.</summary>
    public string Mode { get; set; } = "";

    /// <summary><c>Normal</c>, <c>Warning</c>, <c>Alarm</c>, <c>NoPlasma</c>, <c>LowSignal</c>,
    /// <c>NoBaseline</c>, <c>Disabled</c>, <c>Observing</c>, <c>NotApplicable</c>.</summary>
    public string State { get; set; } = "";

    /// <summary>Which judging paths raised a Warning / Alarm: <c>GoldenRun</c>, <c>Step</c>, both
    /// comma-separated, or "".</summary>
    public string RaisedBy { get; set; } = "";

    public double? Value { get; set; }
    public double? Smoothed { get; set; }

    /// <summary>Per cent of the Golden Run baseline; null for a reading with a pedestal (see
    /// <see cref="SigmaScore"/>) or without a baseline.</summary>
    public double? PercentOfBaseline { get; set; }

    /// <summary>Distance from the baseline in σ, for a reading with a pedestal; otherwise null.</summary>
    public double? SigmaScore { get; set; }

    public double? BaselineMean { get; set; }
    public double? BaselineSigma { get; set; }
    public double? Warn { get; set; }
    public double? Alarm { get; set; }
    public double? SlopePerMinute { get; set; }
    public double? NumeratorSnr { get; set; }
    public double? DenominatorSnr { get; set; }

    /// <summary>Rise against the rolling baseline (step judging), as a fraction; null when not judged.</summary>
    public double? StepRise { get; set; }

    public bool PlasmaPresent { get; set; }
}

/// <summary><c>GET /api/v1/goldenruns</c>.</summary>
public sealed class GoldenRunListDto
{
    public string? Active { get; set; }
    public List<GoldenRunInfoDto> Runs { get; set; } = new();
}

public sealed class GoldenRunInfoDto
{
    public string Name { get; set; } = "";

    /// <summary>When it was captured (ISO 8601 with offset).</summary>
    public string Captured { get; set; } = "";

    public double DurationSeconds { get; set; }

    /// <summary>How many ratios got a baseline from it.</summary>
    public int Baselines { get; set; }
}

public sealed class GoldenRunCaptureResultDto
{
    public string Name { get; set; } = "";

    /// <summary>The run was stored (and is now the active baseline).</summary>
    public bool Accepted { get; set; }

    /// <summary>Finished, but would destroy baselines a stored run of the same name has; nothing
    /// was written yet.</summary>
    public bool NeedsConfirmation { get; set; }

    public int Baselines { get; set; }

    /// <summary>The run was written to the stored Golden Runs (and made active).</summary>
    public bool Stored { get; set; }

    /// <summary>For a remotely started capture, the <c>onLoss</c> that settled it; null for one
    /// started on the App, where the operator answered (or no question arose).</summary>
    public string? OnLoss { get; set; }

    public string? Active { get; set; }
    public List<RatioReasonDto> Rejected { get; set; } = new();
    public List<RatioReasonDto> Lost { get; set; } = new();
}

public sealed class RatioReasonDto
{
    public string Name { get; set; } = "";
    public string Reason { get; set; } = "";
}

public sealed class StepDto
{
    public int Index { get; set; }
    public string Class { get; set; } = "";
    public string Start { get; set; } = "";
    public string End { get; set; } = "";
    public double DurationSeconds { get; set; }
    public int Frames { get; set; }
    public bool Complete { get; set; }

    /// <summary>Median of each ratio over the step's sampling window, by ratio key.</summary>
    public Dictionary<string, double> Medians { get; set; } = new();
}

public sealed class BatchDto
{
    public int Index { get; set; }
    public string Start { get; set; } = "";
    public string End { get; set; } = "";
    public List<StepDto> Steps { get; set; } = new();
}

/// <summary>The body of every error response: <c>{"error":{"code","message"}}</c>. A refused or
/// timed-out command also carries the App's <see cref="Status"/> at that moment, so the caller
/// can decide what to do next without a second request.</summary>
public sealed class ErrorResponse
{
    public ErrorDto Error { get; set; } = new();
    public StatusDto? Status { get; set; }
}

public sealed class ErrorDto
{
    /// <summary>Stable; compare against <see cref="RemoteErrorCodes"/>.</summary>
    public string Code { get; set; } = "";

    public string Message { get; set; } = "";
}

/// <summary>Error codes. They never change meaning; new ones may be added.</summary>
public static class RemoteErrorCodes
{
    /// <summary>400 — malformed body, or a parameter missing or out of range.</summary>
    public const string BadRequest = "BadRequest";

    /// <summary>401 — the command carried no token or the wrong one (or none is configured).</summary>
    public const string Unauthorized = "Unauthorized";

    /// <summary>404 — no such resource.</summary>
    public const string NotFound = "NotFound";

    /// <summary>404 — the named Golden Run is not stored.</summary>
    public const string GoldenRunNotFound = "GoldenRunNotFound";

    /// <summary>405 — wrong HTTP method for the resource.</summary>
    public const string MethodNotAllowed = "MethodNotAllowed";

    /// <summary>409 — the App is in Local; an operator has control.</summary>
    public const string NotInRemoteMode = "NotInRemoteMode";

    /// <summary>409 — not possible in the current state (e.g. start while disconnected,
    /// acknowledge without an alarm, capture while not acquiring).</summary>
    public const string InvalidState = "InvalidState";

    /// <summary>409 — the device is in the middle of something.</summary>
    public const string Busy = "Busy";

    /// <summary>502 — the device reported an error doing it.</summary>
    public const string DeviceError = "DeviceError";

    /// <summary>504 — the command was given but its effect did not appear in time.</summary>
    public const string Timeout = "Timeout";

    /// <summary>500.</summary>
    public const string Internal = "Internal";
}

/// <summary><c>POST /api/v1/goldenrun/select</c>.</summary>
public sealed class SelectGoldenRunRequest
{
    public string Name { get; set; } = "";
}

/// <summary><c>POST /api/v1/goldenrun/capture</c>.</summary>
public sealed class CaptureGoldenRunRequest
{
    /// <summary>Name to store the run under.</summary>
    public string Name { get; set; } = "";

    /// <summary>Capture length, 5–600 s; null for the App's configured length.</summary>
    public double? Seconds { get; set; }

    /// <summary>What to do if storing it would destroy baselines a stored run of the same name
    /// still has: <c>keep-old</c> (default — discard the new capture) or <c>replace</c>.</summary>
    public string? OnLoss { get; set; }
}

/// <summary><c>POST /api/v1/runtime/reset</c>.</summary>
public sealed class ResetRuntimeRequest
{
    /// <summary>Also clear latched alarms. Needs a <see cref="Reason"/>.</summary>
    public bool ClearAlarms { get; set; }

    public string? Reason { get; set; }
}

public static class RemoteOnLoss
{
    public const string KeepOld = "keep-old";
    public const string Replace = "replace";
}

/// <summary>Fixed strings of the contract.</summary>
public static class RemoteValues
{
    public const string ApiVersion = "1";
    public const string SourceLive = "live";
    public const string SourceTest = "test";
    public const string SourceReplay = "replay";
    public const string ControlLocal = "Local";
    public const string ControlRemote = "Remote";
}
