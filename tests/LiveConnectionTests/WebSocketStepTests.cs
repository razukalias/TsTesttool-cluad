using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using ExecutionContext = LoadTestingTool.Domain.ExecutionContext;

namespace LiveConnectionTests;

/// <summary>The WebSocket step against a real ASP.NET Core server: a real SignalR hub and a plain WebSocket.</summary>
public sealed class WebSocketStepTests : IAsyncLifetime
{
    public sealed class OrderHub : Hub
    {
        public async Task<object> Join(string group, int number) { await Groups.AddToGroupAsync(Context.ConnectionId, group); return new { joined = group, number, user = Context.GetHttpContext()!.Request.Headers.Authorization.ToString() }; }
        public Task Nothing() => Task.CompletedTask;
        public Task Fail() => throw new HubException("Not your order");
        public Task Shout(string text) => Clients.All.SendAsync("Shouted", text, 7);
        public void Leave() => Context.Abort();
    }

    private WebApplication _app = null!;
    private string _origin = "";
    private readonly HttpClient _client = new();

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelCore().UseUrls("http://127.0.0.1:0");
        builder.Services.AddSignalR();
        _app = builder.Build();
        _app.UseWebSockets();
        _app.MapHub<OrderHub>("/hub");
        _app.MapPost("/push/{group}/{id:int}", async (string group, int id, IHubContext<OrderHub> hub) => { await hub.Clients.Group(group).SendAsync("OrderCreated", new { orderId = id, status = "NEW", lines = new[] { new { sku = "A" } } }); return Results.Ok(); });
        _app.MapPost("/login", () => Results.Json(new { token = "T" + Interlocked.Increment(ref _logins) }));
        _app.Map("/ws/{mode}", async (HttpContext http, string mode) =>
        {
            if (mode == "secret" && http.Request.Headers.Authorization != "Bearer T2") { http.Response.StatusCode = 401; return; }   // the first token is refused: the step signs in again
            using var socket = await http.WebSockets.AcceptWebSocketAsync(http.WebSockets.WebSocketRequestedProtocols.FirstOrDefault());
            async Task Send(string text) => await socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, default);
            await Send($"{{\"hello\":\"{http.Request.Headers["X-User"]}\",\"protocol\":\"{socket.SubProtocol}\"}}");
            if (mode == "bye") { await socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, "too many users", default); return; }
            var buffer = new byte[200_000];
            while (true)
            {
                var length = 0; WebSocketReceiveResult part;
                do { part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), default); length += part.Count; } while (!part.EndOfMessage && part.MessageType != WebSocketMessageType.Close);
                if (part.MessageType == WebSocketMessageType.Close) { await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", default); return; }
                await Send(Encoding.UTF8.GetString(buffer, 0, length));
            }
        });
        await _app.StartAsync();
        _origin = _app.Urls.First();
    }

    private int _logins;
    public async Task DisposeAsync() { await LiveConnections.CloseAsync(_row); await _app.DisposeAsync(); _client.Dispose(); }

    private readonly ExecutionContext _row = new();
    private async Task<StepResult> Run(string config, string url = "", string template = "", Dictionary<string, string>? headers = null, HttpClient? client = null)
        => await new WebSocketStepExecutor(client ?? _client).ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "Live", StepType = StepType.WebSocket, StepConfig = config, TargetUrl = url, Headers = headers ?? [] }, Context = _row, WorkspaceRoot = Path.GetTempPath(), TemplateText = template, CancellationToken = CancellationToken.None,
        });
    private static JsonElement Json(StepResult result) { Assert.True(result.Succeeded, result.ErrorMessage); return JsonDocument.Parse(result.ResponseText).RootElement; }

    [Fact]
    public async Task A_real_hub_answers_calls_and_its_pushes_are_kept_until_a_step_wants_them()
    {
        var joined = Json(await Run("{\"Kind\":\"SignalR\",\"Method\":\"Join\"}", _origin + "/hub", "[\"north\", 5]", new() { ["Authorization"] = "Bearer abc" }));
        Assert.Equal("north", joined.GetProperty("result").GetProperty("joined").GetString());
        Assert.Equal(5, joined.GetProperty("result").GetProperty("number").GetInt32());
        Assert.Equal("Bearer abc", joined.GetProperty("result").GetProperty("user").GetString());

        foreach (var id in new[] { 1, 2, 3 }) (await _client.PostAsync($"{_origin}/push/north/{id}", null)).EnsureSuccessStatusCode();
        await _client.PostAsync($"{_origin}/push/south/9", null);
        var second = Json(await Run("kind=SignalR;action=wait;event=OrderCreated;contains=\"orderId\":2;waitSeconds=5"));   // the short form of the settings, numbers as text
        Assert.Equal(2, second.GetProperty("arguments")[0].GetProperty("orderId").GetInt32());
        Assert.Equal("OrderCreated", second.GetProperty("event").GetString());
        var rest = Json(await Run("{\"Action\":\"wait\",\"Messages\":\"2\",\"Match\":{\"status\":\"NEW\",\"lines[0].sku\":\"A\"},\"WaitSeconds\":5}"));   // the kind need not be said again
        Assert.Equal([1, 3], rest.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("arguments")[0].GetProperty("orderId").GetInt32()));

        Assert.True(Json(await Run("{\"Action\":\"wait\",\"Expect\":\"no message\",\"Match\":{\"orderId\":9},\"WaitSeconds\":1}")).GetProperty("count").GetInt32() == 0);
        var shouted = Json(await Run("{\"Method\":\"Shout\",\"Event\":\"Shouted\"}", template: "hello there"));   // one plain text is one argument; the step waits for the event
        Assert.Equal("hello there", shouted.GetProperty("arguments")[0].GetString()); Assert.Equal(7, shouted.GetProperty("arguments")[1].GetInt32());
        Assert.Equal(JsonValueKind.Null, Json(await Run("{\"Method\":\"Nothing\"}")).GetProperty("result").ValueKind);
    }

    [Fact]
    public async Task Hub_problems_are_told_in_words()
    {
        Assert.Contains("404", (await Run("{\"Kind\":\"SignalR\",\"Action\":\"open\"}", _origin + "/nohub")).ErrorMessage);
        Assert.Contains("no SignalR hub", (await Run("{\"Kind\":\"SignalR\",\"Action\":\"open\"}", _origin + "/nohub")).ErrorMessage);
        Json(await Run("{\"Kind\":\"SignalR\",\"Action\":\"open\"}", _origin + "/hub"));
        Assert.Contains("Not your order", (await Run("{\"Method\":\"Fail\"}")).ErrorMessage);
        Assert.Contains("Missing", (await Run("{\"Method\":\"Missing\"}")).ErrorMessage);
        var late = await Run("{\"Action\":\"wait\",\"Event\":\"Never\",\"WaitSeconds\":1}");
        Assert.Contains("No message 'Never' came within 1 s", late.ErrorMessage);
        Json(await Run("{\"Method\":\"Shout\"}", template: "x"));
        var unwanted = await Run("{\"Action\":\"wait\",\"Expect\":\"no message\",\"WaitSeconds\":3}");
        Assert.False(unwanted.Succeeded); Assert.Contains("none was expected", unwanted.ErrorMessage);
        var gone = await Run("{\"Method\":\"Leave\",\"WaitSeconds\":10}");
        Assert.False(gone.Succeeded); Assert.True(gone.DurationMs < 5000, gone.ErrorMessage);
        Assert.Contains("There is no open connection 'other'", (await Run("{\"Connection\":\"other\",\"Action\":\"wait\"}")).ErrorMessage);
        Assert.Contains("Unknown Action 'jump'", (await Run("{\"Action\":\"jump\"}")).ErrorMessage);
    }

    [Fact]
    public async Task A_plain_websocket_exchanges_messages_and_keeps_two_users_apart()
    {
        var address = _origin.Replace("http", "ws") + "/ws/echo";
        var hello = Json(await Run("{\"Action\":\"wait\",\"SubProtocol\":\"chat, chat2\"}", address, headers: new() { ["X-User"] = "anna" }));   // opens and waits for what the server says first
        Assert.Equal("anna", hello.GetProperty("hello").GetString()); Assert.Equal("chat", hello.GetProperty("protocol").GetString());
        Json(await Run("{\"Action\":\"open\",\"Connection\":\"bertil\"}", address, headers: new() { ["X-User"] = "bertil" }));
        var big = new string('x', 100_000);
        Assert.Equal(big, Json(await Run("{}", template: $"{{\"text\":\"{big}\"}}")).GetProperty("text").GetString());
        Assert.Equal("not json", Json(await Run("{}", template: "not json")).GetProperty("text").GetString());
        Assert.Equal("bertil", Json(await Run("{\"Connection\":\"bertil\",\"Action\":\"wait\"}")).GetProperty("hello").GetString());
        Assert.Contains("another Connection name", (await Run("{}", address + "2", "x")).ErrorMessage);
        Assert.True(Json(await Run("{\"Action\":\"send\"}", template: "later")).GetProperty("sent").GetBoolean());
        var nothing = await Run("{\"Action\":\"wait\",\"Contains\":\"orange\",\"WaitSeconds\":1}");
        Assert.Contains("contains 'orange'", nothing.ErrorMessage); Assert.Contains("later", nothing.ErrorMessage);   // says what came instead
        Assert.Equal(1, Json(await Run("{\"Action\":\"close\"}")).GetProperty("unread").GetInt32());
        Assert.Contains("no open connection 'main'", (await Run("{\"Action\":\"wait\"}")).ErrorMessage);
    }

    [Fact]
    public async Task A_server_that_closes_or_refuses_is_said_at_once()
    {
        Json(await Run("{\"Action\":\"wait\"}", _origin + "/ws/bye"));
        var closed = await Run("{\"Action\":\"wait\",\"WaitSeconds\":20}");
        Assert.Contains("too many users", closed.ErrorMessage); Assert.True(closed.DurationMs < 5000);
        Assert.Contains("401", (await Run("{\"Action\":\"open\",\"Connection\":\"a\"}", _origin + "/ws/secret")).ErrorMessage);
        Assert.Contains("404", (await Run("{\"Action\":\"open\",\"Connection\":\"b\"}", _origin + "/nothing")).ErrorMessage);
        Assert.Contains("not an address", (await Run("{\"Action\":\"open\",\"Connection\":\"c\"}", "ftp://x")).ErrorMessage);
        Assert.Contains("could not be opened", (await Run("{\"Action\":\"open\",\"Connection\":\"d\"}", "ws://127.0.0.1:1/x")).ErrorMessage);
    }

    [Fact]
    public async Task The_sign_in_profile_of_the_suite_is_used_and_renewed()
    {
        var profile = new AuthProfile { Type = "bearer", LoginUrl = _origin + "/login", TokenPath = "$.token" };
        var manager = new AuthManager(new AuthSettings { Default = "api", Profiles = { ["api"] = profile } }, _client);
        using var signedIn = new HttpClient(new AuthHandler(new HttpClientHandler(), manager)) { Timeout = Timeout.InfiniteTimeSpan };
        using var scope = AuthScope.Enter(new AuthScope { ProfileName = "api", Profile = profile });
        Assert.Equal("", Json(await Run("{\"Action\":\"wait\"}", _origin + "/ws/secret", client: signedIn)).GetProperty("hello").GetString());
        var joined = Json(await Run("{\"Kind\":\"SignalR\",\"Method\":\"Join\",\"Connection\":\"hub\"}", _origin + "/hub", "[\"g\",1]", client: signedIn));
        Assert.Equal("Bearer T2", joined.GetProperty("result").GetProperty("user").GetString());
    }

    [Fact]
    public void The_validator_and_the_reader_know_the_step()
    {
        Assert.Equal(StepType.WebSocket, StepTypeParser.Parse("SignalR"));
        Assert.Equal("WebSocket", StepType.WebSocket.WireName());
        Assert.Equal("ws://127.0.0.1:9/live?a=1", LoadTestingTool.MockServer.MockUrls.Repoint("wss://shop.test/live?a=1", "http://127.0.0.1:9", includeRemote: true));
        Assert.Equal("https://shop.test", LoadTestingTool.MockServer.MockUrls.OriginOf("wss://shop.test/live"));
    }
}
