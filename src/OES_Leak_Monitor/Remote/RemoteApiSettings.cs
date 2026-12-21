namespace OES_Leak_Monitor.Remote;

/// <summary>
/// The Remote API's switch and port (<c>settings.json</c> → <c>remoteApi</c>). Off by default:
/// an upgrade opens no port until an Engineer turns it on. Hot-applied — the listener restarts
/// on Apply. Loopback only, whatever the port; see docs/dev/remote-api-plan.md.
/// </summary>
public sealed class RemoteApiSettings
{
    public const int DefaultPort = 5180;
    public const int MinPort = 1024;
    public const int MaxPort = 65535;

    public bool Enabled { get; set; }

    public int Port { get; set; } = DefaultPort;

    public RemoteApiSettings Clone() => new() { Enabled = Enabled, Port = Port };
}
