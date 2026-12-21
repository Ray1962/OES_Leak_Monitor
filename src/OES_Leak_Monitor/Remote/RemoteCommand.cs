using OesLeakMonitor.RemoteClient;

namespace OES_Leak_Monitor.Remote;

/// <summary>The nine things a remote program may do (docs/dev/remote-api-plan.md Q8).</summary>
public enum RemoteCommandKind
{
    Connect,
    Disconnect,
    Start,
    Stop,
    SelectGoldenRun,
    CaptureGoldenRun,
    CancelCapture,
    Acknowledge,
    Reset,
}

/// <summary>One command as the server parsed it; the executor validates the values.</summary>
public sealed record RemoteCommand(
    RemoteCommandKind Kind,
    string? Name = null,
    double? Seconds = null,
    string? OnLoss = null,
    bool ClearAlarms = false,
    string? Reason = null);

/// <summary>What a command came to: the HTTP status, and for a failure its stable code.
/// Always carries the status after (or at the moment of refusing) the command.</summary>
public sealed record RemoteCommandResult(int HttpStatus, StatusDto Status, string? ErrorCode = null, string? Message = null)
{
    public bool Succeeded => ErrorCode is null;

    public static RemoteCommandResult Ok(StatusDto status) => new(200, status);

    /// <summary>Begun, not finished — a Golden Run capture.</summary>
    public static RemoteCommandResult Accepted(StatusDto status) => new(202, status);

    public static RemoteCommandResult Fail(int httpStatus, string code, string message, StatusDto status) =>
        new(httpStatus, status, code, message);
}

/// <summary>Carries out commands. The server only authenticates and parses.</summary>
public interface IRemoteCommands
{
    Task<RemoteCommandResult> ExecuteAsync(RemoteCommand command, CancellationToken ct);
}
