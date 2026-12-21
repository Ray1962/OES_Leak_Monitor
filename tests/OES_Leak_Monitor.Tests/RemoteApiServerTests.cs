using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using OES_Leak_Monitor.Remote;
using OesLeakMonitor.RemoteClient;
using Xunit;

namespace OES_Leak_Monitor.Tests;

/// <summary>
/// The server and the client library against each other over a real socket: the client the
/// VB.NET program will reference reads exactly what the App writes.
/// </summary>
public sealed class RemoteApiServerTests : IDisposable
{
    private sealed class FakeSource : IRemoteApiSource
    {
        public StatusDto StatusValue = new() { OverallLevel = "Warning", Source = "test" };
        public GoldenRunListDto Runs = new()
        {
            Active = "Ar 300",
            Runs = { new GoldenRunInfoDto { Name = "Ar 300", Baselines = 4 } },
        };
        public StatusDto Status() => StatusValue;
        public GoldenRunListDto GoldenRuns() => Runs;
    }

    private readonly FakeSource _source = new();
    private readonly RemoteEventHub _hub = new(capacity: 3);
    private readonly RemoteApiServer _server;
    private readonly int _port = FreePort();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly OesRemoteClient _client;

    public RemoteApiServerTests()
    {
        _server = new RemoteApiServer(_source, _hub);
        _server.Start(_port);
        _client = new OesRemoteClient(new Uri($"http://localhost:{_port}/"), _http)
        {
            ReconnectDelay = TimeSpan.FromMilliseconds(50),
        };
    }

    public void Dispose()
    {
        _server.Dispose();
        _http.Dispose();
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static async Task Until(Func<bool> condition, int ms = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(ms);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("condition not met");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task Status_is_the_sources_document()
    {
        var status = await _client.GetStatusAsync();

        Assert.Equal("Warning", status.OverallLevel);
        Assert.Equal("test", status.Source);
    }

    [Fact]
    public async Task Golden_runs_are_the_sources_list()
    {
        var runs = await _client.GetGoldenRunsAsync();

        Assert.Equal("Ar 300", runs.Active);
        Assert.Equal(4, Assert.Single(runs.Runs).Baselines);
    }

    [Fact]
    public async Task Responses_are_json_in_utf8()
    {
        using var r = await _http.GetAsync($"http://localhost:{_port}/api/v1/status");
        Assert.Equal("application/json", r.Content.Headers.ContentType?.MediaType);
        Assert.Equal("utf-8", r.Content.Headers.ContentType?.CharSet);
    }

    [Fact]
    public async Task An_unknown_path_is_a_404_with_the_error_shape()
    {
        using var r = await _http.GetAsync($"http://localhost:{_port}/api/v1/nothing");
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        var body = RemoteJson.Deserialize<ErrorResponse>(await r.Content.ReadAsStringAsync())!;
        Assert.Equal(RemoteErrorCodes.NotFound, body.Error.Code);
        Assert.False(string.IsNullOrEmpty(body.Error.Message));
    }

    [Fact]
    public async Task A_wrong_method_is_a_405()
    {
        using var r = await _http.PostAsync($"http://localhost:{_port}/api/v1/status", new StringContent(""));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, r.StatusCode);
        var body = RemoteJson.Deserialize<ErrorResponse>(await r.Content.ReadAsStringAsync())!;
        Assert.Equal(RemoteErrorCodes.MethodNotAllowed, body.Error.Code);
    }

    [Fact]
    public async Task The_client_raises_the_error_code_it_was_given()
    {
        var c = new OesRemoteClient(new Uri($"http://localhost:{_port}/api/v1/nothing/"), _http);
        var ex = await Assert.ThrowsAsync<RemoteApiException>(() => c.GetStatusAsync());
        Assert.Equal(404, ex.StatusCode);
        Assert.Equal(RemoteErrorCodes.NotFound, ex.Code);
    }

    [Fact]
    public async Task A_request_counts_as_contact()
    {
        Assert.Null(_server.LastContact);
        await _client.GetStatusAsync();
        Assert.NotNull(_server.LastContact);
    }

    [Fact]
    public async Task A_listening_client_receives_published_events_in_order()
    {
        var got = new List<RemoteEvent>();
        using var cts = new CancellationTokenSource();
        var listen = _client.ListenAsync(e => { lock (got) got.Add(e); }, includeSamples: false, cts.Token);
        await Until(() => _server.OpenStreams == 1);

        _hub.Publish("alarmLevelChanged", "live", new { NewLevel = "Alarm" });
        _hub.Publish("acknowledged", "live", new { User = "Remote" });
        await Until(() => { lock (got) return got.Count == 2; });

        cts.Cancel();
        await listen;
        Assert.Equal(new[] { "alarmLevelChanged", "acknowledged" }, got.Select(e => e.Type));
        Assert.Equal("Alarm", got[0].Data.GetProperty("newLevel").GetString());
        Assert.Equal("live", got[0].Source);
        Assert.Equal(2, _client.LastEventId);
    }

    [Fact]
    public async Task Samples_arrive_only_when_asked_for()
    {
        var got = new List<RemoteEvent>();
        using var cts = new CancellationTokenSource();
        var listen = _client.ListenAsync(e => { lock (got) got.Add(e); }, includeSamples: true, cts.Token);
        await Until(() => _server.OpenStreams == 1);

        Assert.True(_hub.PublishSample("live", () => new { OverallLevel = "Normal" }));
        await Until(() => { lock (got) return got.Count == 1; });

        cts.Cancel();
        await listen;
        Assert.Equal(RemoteEventTypes.Sample, got[0].Type);
    }

    [Fact]
    public async Task A_client_that_reconnects_receives_what_it_missed()
    {
        var got = new List<RemoteEvent>();
        using var cts = new CancellationTokenSource();
        var listen = _client.ListenAsync(e => { lock (got) got.Add(e); }, includeSamples: false, cts.Token);
        await Until(() => _server.OpenStreams == 1);
        _hub.Publish("a", "live", new { });
        await Until(() => { lock (got) return got.Count == 1; });

        _server.DropStreams();                 // the connection breaks…
        _hub.Publish("b", "live", new { });    // …and this is published while it is down
        await Until(() => { lock (got) return got.Count == 2; });

        cts.Cancel();
        await listen;
        Assert.Equal(new[] { "a", "b" }, got.Select(e => e.Type));
        Assert.Equal(new long[] { 1, 2 }, got.Select(e => e.Id));
    }

    [Fact]
    public async Task A_client_too_far_behind_is_told_to_resync_before_the_backlog()
    {
        for (int i = 0; i < 5; i++) _hub.Publish("e", "live", new { });   // capacity 3: 1, 2 evicted

        using var req = new HttpRequestMessage(HttpMethod.Get, $"http://localhost:{_port}/api/v1/events");
        req.Headers.Add("Last-Event-ID", "1");
        using var r = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal("text/event-stream", r.Content.Headers.ContentType?.MediaType);
        using var reader = new StreamReader(await r.Content.ReadAsStreamAsync());
        var parser = new SseParser();
        var got = new List<SseMessage>();
        while (got.Count < 4 && await reader.ReadLineAsync() is { } line)
            if (parser.Feed(line) is { } m) got.Add(m);

        Assert.Equal(RemoteEventTypes.Resync, got[0].Event);
        Assert.Null(got[0].Id);                             // so Last-Event-ID stays where it was
        Assert.Equal(new[] { "3", "4", "5" }, got.Skip(1).Select(m => m.Id));
    }

    [Fact]
    public void Starting_on_a_port_already_taken_fails_loudly()
    {
        using var other = new RemoteApiServer(_source, _hub);
        Assert.ThrowsAny<Exception>(() => other.Start(_port));
        Assert.False(other.IsListening);
    }

    [Fact]
    public async Task Stop_ends_open_streams_and_the_port()
    {
        using var cts = new CancellationTokenSource();
        var listen = _client.ListenAsync(_ => { }, includeSamples: false, cts.Token);
        await Until(() => _server.OpenStreams == 1);

        _server.Stop();

        Assert.False(_server.IsListening);
        await Until(() => _server.OpenStreams == 0);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => _http.GetAsync($"http://localhost:{_port}/api/v1/status"));
        cts.Cancel();
        await listen;
    }
}
