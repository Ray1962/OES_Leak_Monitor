using System.IO;
using OES_Leak_Monitor.Remote;
using Xunit;

namespace OES_Leak_Monitor.Tests;

/// <summary>
/// Local / Remote: who may act. It survives a restart (the plan's Q6 — unattended recovery),
/// in a file of its own so that switching never writes settings.json and with it whatever
/// unsaved edits the Configuration tab holds.
/// </summary>
public sealed class RemoteControlStateTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "oeslm-ctl-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_dir, "remote-control.json");

    public RemoteControlStateTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void With_no_file_the_app_starts_in_local()
    {
        var s = new RemoteControlState(FilePath);

        Assert.False(s.IsRemote);
        Assert.False(s.RestoredRemote);
    }

    [Fact]
    public void Remote_survives_a_restart()
    {
        new RemoteControlState(FilePath).SetRemote(true, by: "ui:eng1");

        var again = new RemoteControlState(FilePath);

        Assert.True(again.IsRemote);
        Assert.True(again.RestoredRemote);
    }

    [Fact]
    public void Local_survives_a_restart_too()
    {
        var s = new RemoteControlState(FilePath);
        s.SetRemote(true, by: "ui:eng1");
        s.SetRemote(false, by: "ui:op1");

        Assert.False(new RemoteControlState(FilePath).IsRemote);
    }

    [Fact]
    public void An_unreadable_file_means_local()
    {
        File.WriteAllText(FilePath, "{ not json");

        Assert.False(new RemoteControlState(FilePath).IsRemote);
    }

    [Fact]
    public void A_change_is_announced_with_who_made_it_and_a_repeat_is_not()
    {
        var s = new RemoteControlState(FilePath);
        var seen = new List<(bool, string)>();
        s.Changed += (remote, by) => seen.Add((remote, by));

        s.SetRemote(true, "ui:eng1");
        s.SetRemote(true, "ui:eng1");
        s.SetRemote(false, "ui:op1");

        Assert.Equal(new[] { (true, "ui:eng1"), (false, "ui:op1") }, seen);
    }

    [Fact]
    public void The_write_leaves_no_temp_file_behind()
    {
        new RemoteControlState(FilePath).SetRemote(true, "ui:eng1");

        Assert.Equal(new[] { "remote-control.json" }, Directory.GetFiles(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public void A_write_that_fails_still_changes_the_mode_in_memory_and_says_so()
    {
        // A read-only or vanished folder must not leave the operator unable to take control back.
        string missing = Path.Combine(_dir, "no-such-folder", "remote-control.json");
        string? error = null;
        var s = new RemoteControlState(missing, log: (code, _) => error = code);

        s.SetRemote(true, "ui:eng1");
        s.SetRemote(false, "ui:op1");

        Assert.False(s.IsRemote);
        Assert.Equal("RemoteControl_Persist_Failed", error);
    }
}
