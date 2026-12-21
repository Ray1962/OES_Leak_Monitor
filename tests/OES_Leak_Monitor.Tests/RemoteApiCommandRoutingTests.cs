using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using OES_Leak_Monitor.Remote;
using OesLeakMonitor.RemoteClient;
using Xunit;

namespace OES_Leak_Monitor.Tests;

/// <summary>
/// The command half of the HTTP side: the token, the body, the route to the executor, and the
/// response shape — against the client library the VB.NET program will use. What a command
/// then does is <see cref="RemoteCommandExecutorTests"/>.
/// </summary>
public sealed class RemoteApiCommandRoutingTests : IDisposable
{
    private const string Token = "s3cret-token";

    private sealed class Source : IRemoteApiSource
    {
        public StatusDto Status() => new() { OverallLevel = "Normal" };
        public GoldenRunListDto GoldenRuns() => new();
    }

    private sealed class FakeCommands : IRemoteCommands
    {
        public readonly List<RemoteCommand> Received = new();
        public RemoteCommandResult Next = RemoteCommandResult.Ok(new StatusDto { OverallLevel = "Normal" });

        public Task<RemoteCommandResult> ExecuteAsync(RemoteCommand command, CancellationToken ct)
        {
            lock (Received) Received.Add(command);
            return Task.FromResult(Next);
        }
    }

    private readonly FakeCommands _commands = new();
    private readonly List<string> _rejected = new();
    private string? _token = Token;
    private readonly RemoteApiServer _server;
    private readonly int _port = FreePort();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public RemoteApiCommandRoutingTests()
    {
        _server = new RemoteApiServer(new Source(), new RemoteEventHub(), _commands, () => _token,
                                      onUnauthorized: path => { lock (_rejected) _rejected.Add(path); });
        _server.Start(_port);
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

    private OesRemoteClient Client(string? token = Token) =>
        new(new Uri($"http://localhost:{_port}/"), _http) { Token = token };

    private async Task<HttpResponseMessage> Post(string path, string? body = null, string? token = Token)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, $"http://localhost:{_port}/api/v1/{path}");
        if (token is not null) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        if (body is not null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return await _http.SendAsync(req);
    }

    private static async Task<ErrorResponse> Error(HttpResponseMessage r) =>
        RemoteJson.Deserialize<ErrorResponse>(await r.Content.ReadAsStringAsync())!;

    [Fact]
    public async Task A_command_without_a_token_is_401_and_never_reaches_the_executor()
    {
        using var r = await Post("device/connect", token: null);

        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.Equal(RemoteErrorCodes.Unauthorized, (await Error(r)).Error.Code);
        Assert.Empty(_commands.Received);
        Assert.Equal(new[] { "/api/v1/device/connect" }, _rejected);
    }

    [Fact]
    public async Task A_wrong_token_is_401()
    {
        using var r = await Post("device/connect", token: "guess");

        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.Empty(_commands.Received);
    }

    [Fact]
    public async Task With_no_token_configured_no_command_is_accepted()
    {
        _token = "";
        using var r = await Post("device/connect", token: "");

        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.Empty(_commands.Received);
    }

    [Fact]
    public async Task Queries_need_no_token()
    {
        using var r = await _http.GetAsync($"http://localhost:{_port}/api/v1/status");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
    }

    [Fact]
    public async Task An_accepted_command_answers_with_the_status_after_it()
    {
        var status = await Client().ConnectAsync();

        Assert.Equal("Normal", status.OverallLevel);
        Assert.Equal(RemoteCommandKind.Connect, Assert.Single(_commands.Received).Kind);
    }

    [Fact]
    public async Task Every_client_method_reaches_its_command()
    {
        var c = Client();
        await c.ConnectAsync();
        await c.DisconnectAsync();
        await c.StartAcquisitionAsync();
        await c.StopAcquisitionAsync();
        await c.SelectGoldenRunAsync("Ar 300");
        await c.CaptureGoldenRunAsync("Ar 300", 75, RemoteOnLoss.Replace);
        await c.CancelGoldenRunCaptureAsync();
        await c.AcknowledgeAlarmAsync();
        await c.ResetRuntimeAsync(clearAlarms: true, reason: "next run");

        Assert.Equal(new[]
        {
            RemoteCommandKind.Connect, RemoteCommandKind.Disconnect, RemoteCommandKind.Start,
            RemoteCommandKind.Stop, RemoteCommandKind.SelectGoldenRun, RemoteCommandKind.CaptureGoldenRun,
            RemoteCommandKind.CancelCapture, RemoteCommandKind.Acknowledge, RemoteCommandKind.Reset,
        }, _commands.Received.Select(x => x.Kind));
        Assert.Equal("Ar 300", _commands.Received[4].Name);
        var capture = _commands.Received[5];
        Assert.Equal(("Ar 300", 75.0, "replace"), (capture.Name, capture.Seconds, capture.OnLoss));
        Assert.True(_commands.Received[8].ClearAlarms);
        Assert.Equal("next run", _commands.Received[8].Reason);
    }

    [Fact]
    public async Task A_capture_without_seconds_or_onLoss_leaves_them_to_the_app()
    {
        using var r = await Post("goldenrun/capture", """{"name":"Ar 300"}""");

        var c = Assert.Single(_commands.Received);
        Assert.Null(c.Seconds);
        Assert.Null(c.OnLoss);
    }

    [Fact]
    public async Task A_202_is_passed_through()
    {
        _commands.Next = RemoteCommandResult.Accepted(new StatusDto());
        using var r = await Post("goldenrun/capture", """{"name":"x"}""");

        Assert.Equal(HttpStatusCode.Accepted, r.StatusCode);
    }

    [Fact]
    public async Task A_malformed_body_is_400_and_never_reaches_the_executor()
    {
        using var r = await Post("goldenrun/select", "{ name: ");

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal(RemoteErrorCodes.BadRequest, (await Error(r)).Error.Code);
        Assert.Empty(_commands.Received);
    }

    [Fact]
    public async Task A_refusal_carries_its_code_and_the_status_at_that_moment()
    {
        _commands.Next = RemoteCommandResult.Fail(409, RemoteErrorCodes.NotInRemoteMode, "Local",
                                                   new StatusDto { ControlMode = "Local" });

        var ex = await Assert.ThrowsAsync<RemoteApiException>(() => Client().StartAcquisitionAsync());

        Assert.Equal(409, ex.StatusCode);
        Assert.Equal(RemoteErrorCodes.NotInRemoteMode, ex.Code);
        Assert.Equal("Local", ex.Status?.ControlMode);
    }

    [Fact]
    public async Task A_command_path_takes_only_post()
    {
        using var r = await _http.GetAsync($"http://localhost:{_port}/api/v1/device/connect");

        Assert.Equal(HttpStatusCode.MethodNotAllowed, r.StatusCode);
        Assert.Empty(_commands.Received);
    }

    [Fact]
    public async Task An_unknown_command_is_404()
    {
        using var r = await Post("device/explode");

        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Empty(_commands.Received);
    }

    [Fact]
    public async Task Without_an_executor_commands_are_404()
    {
        int port = FreePort();
        using var readOnly = new RemoteApiServer(new Source(), new RemoteEventHub());
        readOnly.Start(port);
        var req = new HttpRequestMessage(HttpMethod.Post, $"http://localhost:{port}/api/v1/device/connect");
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + Token);

        using var r = await _http.SendAsync(req);

        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
    }
}
