using OesLeakMonitor.RemoteClient;
using Xunit;

namespace OES_Leak_Monitor.Tests;

/// <summary>The client's reading of the Server-Sent Events wire form.</summary>
public class RemoteSseParserTests
{
    private static List<SseMessage> Feed(params string[] lines)
    {
        var p = new SseParser();
        var got = new List<SseMessage>();
        foreach (var l in lines)
            if (p.Feed(l) is { } m) got.Add(m);
        return got;
    }

    [Fact]
    public void A_blank_line_completes_a_message_with_its_id_event_and_data()
    {
        var m = Assert.Single(Feed("id: 7", "event: fault", "data: {\"a\":1}", ""));
        Assert.Equal("7", m.Id);
        Assert.Equal("fault", m.Event);
        Assert.Equal("{\"a\":1}", m.Data);
    }

    [Fact]
    public void Several_data_lines_join_with_a_newline()
    {
        var m = Assert.Single(Feed("data: one", "data: two", ""));
        Assert.Equal("one\ntwo", m.Data);
    }

    [Fact]
    public void Comments_and_keep_alives_produce_nothing()
    {
        Assert.Empty(Feed(": ping", ""));
    }

    [Fact]
    public void A_message_without_an_event_name_is_a_plain_message()
    {
        var m = Assert.Single(Feed("data: x", ""));
        Assert.Equal("message", m.Event);
        Assert.Null(m.Id);
    }

    [Fact]
    public void The_space_after_the_colon_is_optional()
    {
        var m = Assert.Single(Feed("event:fault", "data:x", ""));
        Assert.Equal("fault", m.Event);
        Assert.Equal("x", m.Data);
    }

    [Fact]
    public void Consecutive_messages_do_not_leak_fields_into_each_other()
    {
        var got = Feed("id: 1", "event: a", "data: x", "", "data: y", "");
        Assert.Equal(2, got.Count);
        Assert.Equal("message", got[1].Event);
        Assert.Null(got[1].Id);
    }
}
