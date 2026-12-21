namespace OES_Leak_Monitor.Remote;

/// <summary>
/// The Remote API's switch and port (<c>settings.json</c> → <c>remoteApi</c>). Off by default:
/// an upgrade opens no port until an Engineer turns it on. Hot-applied — the listener restarts
/// on Apply. Loopback only, whatever the port; see docs/dev/remote-api-plan.md.
/// <para>
/// <see cref="Token"/> authorises commands (queries and events need none). Empty means no
/// command is accepted. It is a shared secret between this App and the program on the same PC,
/// generated on the Configuration tab, and never written to a log.
/// </para>
/// </summary>
public sealed class RemoteApiSettings
{
    public const int DefaultPort = 5180;
    public const int MinPort = 1024;
    public const int MaxPort = 65535;

    public bool Enabled { get; set; }

    public int Port { get; set; } = DefaultPort;

    public string Token { get; set; } = "";

    public RemoteApiSettings Clone() => new() { Enabled = Enabled, Port = Port, Token = Token };

    /// <summary>A new random token: 32 bytes, URL-safe Base64 without padding.</summary>
    public static string NewToken()
    {
        var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
