using System.IO;
using System.Text.Json;

namespace OES_Leak_Monitor.Remote;

/// <summary>
/// Local or Remote — whether the Remote API's commands are accepted (docs/dev/remote-api-plan.md
/// Q4–Q6). Remote survives a restart, so an unattended tool comes back under the program that
/// was driving it. Kept in <c>remote-control.json</c> beside settings.json and written the
/// moment it changes, never through <c>SettingsService</c>: a switch must not also save whatever
/// unsaved edits the Configuration tab holds.
/// <para>
/// A failed write still changes the mode in memory. Taking control back is the one action
/// that must always work, and a full disk is not a reason to leave a program in charge.
/// </para>
/// </summary>
public sealed class RemoteControlState
{
    private sealed class OnDisk
    {
        public string Mode { get; set; } = "Local";
        public string? ChangedBy { get; set; }
        public DateTimeOffset? Changed { get; set; }
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly string _path;
    private readonly Action<string, Exception?>? _log;
    private readonly object _gate = new();
    private volatile bool _remote;

    public RemoteControlState(string path, Action<string, Exception?>? log = null)
    {
        _path = path;
        _log = log;
        _remote = Load();
        RestoredRemote = _remote;
    }

    public bool IsRemote => _remote;

    /// <summary>The App started in Remote because the file said so.</summary>
    public bool RestoredRemote { get; }

    /// <summary>Raised after a change: the new mode (true = Remote) and who made it.</summary>
    public event Action<bool, string>? Changed;

    public void SetRemote(bool remote, string by)
    {
        lock (_gate)
        {
            if (_remote == remote) return;
            _remote = remote;
            Save(remote, by);
        }
        Changed?.Invoke(remote, by);
    }

    private bool Load()
    {
        try
        {
            if (!File.Exists(_path)) return false;
            var d = JsonSerializer.Deserialize<OnDisk>(File.ReadAllText(_path), Json);
            return string.Equals(d?.Mode, "Remote", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _log?.Invoke("RemoteControl_Load_Failed", ex);
            return false;
        }
    }

    private void Save(bool remote, string by)
    {
        string tmp = _path + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(new OnDisk
            {
                Mode = remote ? "Remote" : "Local",
                ChangedBy = by,
                Changed = DateTimeOffset.Now,
            }, Json));
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.Invoke("RemoteControl_Persist_Failed", ex);
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { }
        }
    }
}
