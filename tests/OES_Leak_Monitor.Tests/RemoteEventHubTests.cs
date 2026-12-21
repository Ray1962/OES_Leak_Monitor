using System.Text.Json;
using OES_Leak_Monitor.Remote;
using Xunit;

namespace OES_Leak_Monitor.Tests;

/// <summary>
/// The event stream's bookkeeping: numbering, the replay buffer behind <c>Last-Event-ID</c>,
/// the 1 Hz sample throttle, and what a subscriber that cannot keep up is told.
/// </summary>
public class RemoteEventHubTests
{
    private sealed class Clock
    {
        public DateTimeOffset Now = new(2026, 12, 21, 14, 3, 5, TimeSpan.FromHours(8));
        public DateTimeOffset Read() => Now;
    }

    private static List<RemoteEventFrame> Drain(RemoteSubscription sub)
    {
        var got = new List<RemoteEventFrame>();
        while (sub.Reader.TryRead(out var f)) got.Add(f);
        return got;
    }

    [Fact]
    public void A_published_event_reaches_a_subscriber_as_a_numbered_camelCase_envelope()
    {
        var clock = new Clock();
        var hub = new RemoteEventHub(clock.Read);
        using var sub = hub.Subscribe(lastEventId: null, includeSamples: false);

        hub.Publish("alarmLevelChanged", "test", new { OldLevel = "Normal", NewLevel = "Alarm" });

        var f = Assert.Single(Drain(sub));
        Assert.Equal(1, f.Id);
        Assert.Equal("alarmLevelChanged", f.Type);
        using var doc = JsonDocument.Parse(f.Json);
        var root = doc.RootElement;
        Assert.Equal("alarmLevelChanged", root.GetProperty("type").GetString());
        Assert.Equal("test", root.GetProperty("source").GetString());
        Assert.Equal("2026-12-21T14:03:05.000+08:00", root.GetProperty("time").GetString());
        Assert.Equal("Alarm", root.GetProperty("data").GetProperty("newLevel").GetString());
    }

    [Fact]
    public void Ids_increase_across_types()
    {
        var hub = new RemoteEventHub(new Clock().Read);
        Assert.Equal(1, hub.Publish("a", "live", new { }));
        Assert.Equal(2, hub.Publish("b", "live", new { }));
        Assert.Equal(3, hub.Publish("a", "live", new { }));
    }

    [Fact]
    public void Reconnecting_with_a_last_event_id_replays_only_what_came_after_it()
    {
        var hub = new RemoteEventHub(new Clock().Read);
        for (int i = 0; i < 5; i++) hub.Publish("e", "live", new { I = i });

        using var sub = hub.Subscribe(lastEventId: 3, includeSamples: false);

        Assert.False(sub.Resync);
        Assert.Equal(new long[] { 4, 5 }, sub.Backlog.Select(f => f.Id));
    }

    [Fact]
    public void A_fresh_subscriber_gets_no_backlog()
    {
        var hub = new RemoteEventHub(new Clock().Read);
        hub.Publish("e", "live", new { });

        using var sub = hub.Subscribe(lastEventId: null, includeSamples: false);

        Assert.Empty(sub.Backlog);
        Assert.False(sub.Resync);
    }

    [Fact]
    public void A_last_event_id_older_than_the_buffer_asks_the_client_to_resync()
    {
        var hub = new RemoteEventHub(new Clock().Read, capacity: 3);
        for (int i = 0; i < 6; i++) hub.Publish("e", "live", new { });   // 1..3 evicted

        using var sub = hub.Subscribe(lastEventId: 2, includeSamples: false);

        Assert.True(sub.Resync);
        Assert.Equal(new long[] { 4, 5, 6 }, sub.Backlog.Select(f => f.Id));
    }

    [Fact]
    public void A_last_event_id_just_inside_the_buffer_needs_no_resync()
    {
        var hub = new RemoteEventHub(new Clock().Read, capacity: 3);
        for (int i = 0; i < 6; i++) hub.Publish("e", "live", new { });

        using var sub = hub.Subscribe(lastEventId: 3, includeSamples: false);

        Assert.False(sub.Resync);
        Assert.Equal(new long[] { 4, 5, 6 }, sub.Backlog.Select(f => f.Id));
    }

    [Fact]
    public void Samples_are_throttled_to_one_per_interval()
    {
        var clock = new Clock();
        var hub = new RemoteEventHub(clock.Read, sampleInterval: TimeSpan.FromSeconds(1));
        using var sub = hub.Subscribe(lastEventId: null, includeSamples: true);
        int built = 0;
        object Build() { built++; return new { }; }

        Assert.True(hub.PublishSample("live", Build));
        clock.Now = clock.Now.AddMilliseconds(400);
        Assert.False(hub.PublishSample("live", Build));
        clock.Now = clock.Now.AddMilliseconds(700);
        Assert.True(hub.PublishSample("live", Build));

        Assert.Equal(2, Drain(sub).Count);
        Assert.Equal(2, built);   // a throttled frame is not even mapped
    }

    [Fact]
    public void Samples_reach_only_subscribers_that_asked_for_them()
    {
        var hub = new RemoteEventHub(new Clock().Read);
        using var quiet = hub.Subscribe(lastEventId: null, includeSamples: false);
        using var loud = hub.Subscribe(lastEventId: null, includeSamples: true);

        hub.PublishSample("live", () => new { });

        Assert.Empty(Drain(quiet));
        Assert.Equal("sample", Assert.Single(Drain(loud)).Type);
    }

    [Fact]
    public void No_sample_is_built_while_nobody_wants_one()
    {
        var hub = new RemoteEventHub(new Clock().Read);
        using var quiet = hub.Subscribe(lastEventId: null, includeSamples: false);

        Assert.False(hub.PublishSample("live", () => throw new InvalidOperationException("mapped")));
    }

    [Fact]
    public void Samples_are_not_replayed()
    {
        var hub = new RemoteEventHub(new Clock().Read);
        using (hub.Subscribe(lastEventId: null, includeSamples: true))
        {
            hub.Publish("e", "live", new { });        // 1
            hub.PublishSample("live", () => new { }); // 2
            hub.Publish("e", "live", new { });        // 3
        }

        using var sub = hub.Subscribe(lastEventId: 0, includeSamples: true);

        Assert.Equal(new long[] { 1, 3 }, sub.Backlog.Select(f => f.Id));
        Assert.False(sub.Resync);
    }

    [Fact]
    public void A_disposed_subscription_is_forgotten()
    {
        var hub = new RemoteEventHub(new Clock().Read);
        var sub = hub.Subscribe(lastEventId: null, includeSamples: false);
        Assert.Equal(1, hub.SubscriberCount);

        sub.Dispose();
        hub.Publish("e", "live", new { });

        Assert.Equal(0, hub.SubscriberCount);
    }

    [Fact]
    public void A_subscriber_that_cannot_keep_up_is_closed_rather_than_silently_skipped()
    {
        var hub = new RemoteEventHub(new Clock().Read, queueLimit: 2);
        using var sub = hub.Subscribe(lastEventId: null, includeSamples: false);

        hub.Publish("e", "live", new { });
        hub.Publish("e", "live", new { });
        hub.Publish("e", "live", new { });   // no room: the stream ends, the client reconnects

        var got = Drain(sub);
        Assert.Equal(new long[] { 1, 2 }, got.Select(f => f.Id));
        Assert.True(sub.Reader.Completion.IsCompleted);
        Assert.Equal(0, hub.SubscriberCount);
    }

    [Fact]
    public void An_sse_frame_carries_id_event_and_data_lines()
    {
        var hub = new RemoteEventHub(new Clock().Read);
        using var sub = hub.Subscribe(lastEventId: null, includeSamples: false);
        hub.Publish("fault", "live", new { Set = true });

        string sse = Assert.Single(Drain(sub)).ToSse();

        Assert.StartsWith("id: 1\nevent: fault\ndata: {", sse);
        Assert.EndsWith("}\n\n", sse);
    }
}
