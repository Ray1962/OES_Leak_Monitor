using System.Text.Json;

namespace OesLeakMonitor.RemoteClient;

/// <summary>
/// One event from <c>/api/v1/events</c>. <see cref="Data"/> is the payload as JSON; read it with
/// <see cref="DataAs{T}"/> into the class that <see cref="RemoteEventTypes"/> names for its type.
/// </summary>
public sealed class RemoteEvent
{
    /// <summary>The event's number; 0 for an event that has none (<c>resync</c>).</summary>
    public long Id { get; set; }

    public string Type { get; set; } = "";

    /// <summary>ISO 8601 with offset.</summary>
    public string Time { get; set; } = "";

    /// <summary><c>live</c>, <c>test</c> or <c>replay</c>.</summary>
    public string Source { get; set; } = "";

    public JsonElement Data { get; set; }

    public T? DataAs<T>() => Data.ValueKind == JsonValueKind.Undefined
        ? default
        : Data.Deserialize<T>(RemoteJson.Options);
}

/// <summary>Event type names, and the payload class of each.</summary>
public static class RemoteEventTypes
{
    /// <summary><see cref="ControlModeChangedEvent"/>.</summary>
    public const string ControlModeChanged = "controlModeChanged";

    /// <summary><see cref="ConnectionChangedEvent"/>.</summary>
    public const string ConnectionChanged = "connectionChanged";

    /// <summary><see cref="AcquisitionEvent"/>.</summary>
    public const string AcquisitionStarted = "acquisitionStarted";

    /// <summary><see cref="AcquisitionEvent"/>.</summary>
    public const string AcquisitionStopped = "acquisitionStopped";

    /// <summary><see cref="AlarmLevelChangedEvent"/>.</summary>
    public const string AlarmLevelChanged = "alarmLevelChanged";

    /// <summary><see cref="AcknowledgedEvent"/>.</summary>
    public const string Acknowledged = "acknowledged";

    /// <summary><see cref="RuntimeResetEvent"/>.</summary>
    public const string RuntimeReset = "runtimeReset";

    /// <summary><see cref="GoldenRunCaptureStartedEvent"/>.</summary>
    public const string GoldenRunCaptureStarted = "goldenRunCaptureStarted";

    /// <summary><see cref="GoldenRunCaptureResultDto"/>.</summary>
    public const string GoldenRunCaptureFinished = "goldenRunCaptureFinished";

    /// <summary><see cref="GoldenRunSelectedEvent"/>.</summary>
    public const string GoldenRunSelected = "goldenRunSelected";

    /// <summary><see cref="BatchDto"/>.</summary>
    public const string BatchCompleted = "batchCompleted";

    /// <summary><see cref="StepDto"/>.</summary>
    public const string StepCompleted = "stepCompleted";

    /// <summary><see cref="FaultEvent"/>.</summary>
    public const string Fault = "fault";

    /// <summary><see cref="SampleEvent"/>. Only with <c>?samples=1</c>; at most 1 Hz; never replayed.</summary>
    public const string Sample = "sample";

    /// <summary>No payload. The events missed are no longer all held: re-read <c>/status</c>.</summary>
    public const string Resync = "resync";
}

public sealed class ControlModeChangedEvent
{
    /// <summary><c>Local</c> or <c>Remote</c>.</summary>
    public string Mode { get; set; } = "";

    /// <summary>Who changed it: <c>ui:&lt;user&gt;</c>, or <c>startup</c> when the App restored Remote.</summary>
    public string By { get; set; } = "";
}

public sealed class ConnectionChangedEvent
{
    public bool Connected { get; set; }
    public bool TestMode { get; set; }
    public string Status { get; set; } = "";
}

public sealed class AcquisitionEvent
{
    /// <summary><c>ui</c> or <c>remote</c>.</summary>
    public string By { get; set; } = "ui";
}

public sealed class AlarmLevelChangedEvent
{
    public string OldLevel { get; set; } = "";
    public string NewLevel { get; set; } = "";

    /// <summary>The ratios in Warning or Alarm on the frame that caused the change.</summary>
    public System.Collections.Generic.List<RatioDto> Ratios { get; set; } = new();

    /// <summary>The guard entries as they read on that frame.</summary>
    public System.Collections.Generic.List<RatioDto> Guards { get; set; } = new();
}

public sealed class AcknowledgedEvent
{
    public string User { get; set; } = "";
    public System.Collections.Generic.List<string> ClearedRatios { get; set; } = new();
    public string OldLevel { get; set; } = "";
    public string NewLevel { get; set; } = "";
}

public sealed class RuntimeResetEvent
{
    public string Reason { get; set; } = "";
    public bool ClearAlarms { get; set; }
}

public sealed class GoldenRunCaptureStartedEvent
{
    /// <summary>The name the capture will be stored under, when known.</summary>
    public string? Name { get; set; }
}

public sealed class GoldenRunSelectedEvent
{
    public string? Name { get; set; }
}

public sealed class FaultEvent
{
    /// <summary><c>ConnectionLost</c>, <c>AcquisitionError</c> or <c>DataWriteFailure</c>.</summary>
    public string Fault { get; set; } = "";

    /// <summary>True when the fault began, false when it cleared.</summary>
    public bool Set { get; set; }

    public string Detail { get; set; } = "";
}

public sealed class SampleEvent
{
    public string FrameTime { get; set; } = "";
    public string OverallLevel { get; set; } = "";
    public bool PlasmaPresent { get; set; }
    public System.Collections.Generic.List<RatioDto> Ratios { get; set; } = new();
}
