using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LoadTestingTool.MockServer;

/// <summary>
/// Live connections. A route with the method WS answers every text message a WebSocket client sends to its path (the message is the request body); a route with the method SIGNALR
/// answers a hub call (body <c>{"method":…,"arguments":[…]}</c>, the answer is the result). A route's Push is sent to everybody connected to a path.
/// </summary>
public sealed partial class MockServerHost
{
    public const string SocketMethod = "WS";
    public const string SignalRMethod = "SIGNALR";
    private const char Record30 = '\u001e';

    private sealed class LiveClient(WebSocket socket, string path, bool signalR)
    {
        private readonly SemaphoreSlim _sending = new(1, 1);
        public WebSocket Socket { get; } = socket;
        public string Path { get; } = path;
        public bool SignalR { get; } = signalR;
        public async Task SendAsync(string text, CancellationToken token)
        {
            await _sending.WaitAsync(token);
            try { if (Socket.State == WebSocketState.Open) await Socket.SendAsync(Encoding.UTF8.GetBytes(SignalR ? text + Record30 : text), WebSocketMessageType.Text, true, token); }
            finally { _sending.Release(); }
        }
    }

    private readonly ConcurrentDictionary<LiveClient, byte> _live = new();
    /// <summary>How many clients are connected to a WS or SIGNALR route now.</summary>
    public int LiveClients => _live.Count;

    private static MockServerConfig Only(MockServerConfig config, string method) => new() { BasePath = config.BasePath, Routes = config.Routes.Where(r => r.Enabled && r.Method.Trim().Equals(method, StringComparison.OrdinalIgnoreCase)).ToList() };

    private static bool HasPath(MockServerConfig config, string method, string path)
    {
        var only = Only(config, method);
        foreach (var route in only.Routes) if (MockRouteMatcher.Find(new MockServerConfig { BasePath = only.BasePath, Routes = [new MockRoute { Method = method, Path = route.Path }] }, new MockRequest(method, path, Empty, Empty, "")) is not null) return true;
        return false;
    }

    private static readonly Dictionary<string, string> Empty = [];

    /// <summary>Handles a WebSocket upgrade or a SignalR negotiate call to a live route; false when the request is an ordinary one.</summary>
    private async Task<bool> HandleLiveAsync(HttpListenerContext context, string path, CancellationToken token)
    {
        var http = context.Request;
        MockServerConfig config;
        lock (_gate) config = _config;
        const string negotiate = "/negotiate";
        if (!http.IsWebSocketRequest)
        {
            if (http.HttpMethod != "POST" || !path.EndsWith(negotiate, StringComparison.OrdinalIgnoreCase) || !HasPath(config, SignalRMethod, path[..^negotiate.Length])) return false;
            var id = Guid.NewGuid().ToString("N");
            var answer = Encoding.UTF8.GetBytes(new JsonObject
            {
                ["negotiateVersion"] = 1, ["connectionId"] = id, ["connectionToken"] = id,
                ["availableTransports"] = new JsonArray(new JsonObject { ["transport"] = "WebSockets", ["transferFormats"] = new JsonArray("Text") }),
            }.ToJsonString());
            context.Response.ContentType = "application/json"; context.Response.ContentLength64 = answer.Length;
            await context.Response.OutputStream.WriteAsync(answer, token);
            context.Response.Close();
            return true;
        }
        var signalR = HasPath(config, SignalRMethod, path);
        if (!signalR && !HasPath(config, SocketMethod, path)) return false;
        var asked = http.Headers["Sec-WebSocket-Protocol"]?.Split(',')[0].Trim();
        var socket = (await context.AcceptWebSocketAsync(string.IsNullOrEmpty(asked) ? null : asked)).WebSocket;
        var client = new LiveClient(socket, path, signalR);
        var headers = http.Headers.AllKeys.OfType<string>().ToDictionary(k => k, k => http.Headers[k] ?? "", StringComparer.OrdinalIgnoreCase);
        var query = http.QueryString.AllKeys.OfType<string>().ToDictionary(k => k, k => http.QueryString[k] ?? "", StringComparer.OrdinalIgnoreCase);
        var remote = http.RemoteEndPoint?.ToString() ?? "";
        try
        {
            if (!signalR) { _live[client] = 0; Log(client, "connected", "", remote); }
            var pending = "";
            var shaken = !signalR;
            while (await ReadAsync(socket, token) is { } text)
            {
                if (!signalR) { await AnswerAsync(client, new MockRequest(SocketMethod, path, query, headers, text), null, remote, token); continue; }
                pending += text;
                int end;
                while ((end = pending.IndexOf(Record30)) >= 0)
                {
                    var record = JsonNode.Parse(pending[..end])!.AsObject();
                    pending = pending[(end + 1)..];
                    if (!shaken) { shaken = true; await client.SendAsync("{}", token); _live[client] = 0; Log(client, "connected", "", remote); continue; }
                    if (record["type"]?.GetValue<int>() != 1) continue;   // a ping or a goodbye
                    var body = new JsonObject { ["method"] = record["target"]?.DeepClone(), ["arguments"] = record["arguments"]?.DeepClone() ?? new JsonArray() }.ToJsonString(ReadableJson);
                    await AnswerAsync(client, new MockRequest(SignalRMethod, path, query, headers, body), record["invocationId"]?.ToString(), remote, token);
                }
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or HttpListenerException or IOException or ObjectDisposedException or JsonException) { }
        finally
        {
            _live.TryRemove(client, out _);
            Log(client, "disconnected", "", remote);
            try { if (socket.State is WebSocketState.CloseReceived or WebSocketState.Open) { using var limit = new CancellationTokenSource(1000); await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", limit.Token); } }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or HttpListenerException or IOException or ObjectDisposedException or InvalidOperationException) { }
            socket.Dispose();
        }
        return true;
    }

    private static async Task<string?> ReadAsync(WebSocket socket, CancellationToken token)
    {
        var buffer = new byte[8192];
        using var whole = new MemoryStream();
        while (true)
        {
            var part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token);
            if (part.MessageType == WebSocketMessageType.Close) return null;
            whole.Write(buffer, 0, part.Count);
            if (whole.Length > BodyLimit) return null;
            if (part.EndOfMessage) return Encoding.UTF8.GetString(whole.ToArray());
        }
    }

    /// <summary>One message of a client: the first WS or SIGNALR route whose path and conditions fit answers it (an empty body: no answer; for a hub call: no result).</summary>
    private async Task AnswerAsync(LiveClient client, MockRequest request, string? call, string remote, CancellationToken token)
    {
        MockServerConfig config;
        lock (_gate) config = _config;
        var trace = new List<string>();
        var match = MockRouteMatcher.Find(Only(config, request.Method), request, StateOf, trace);
        var text = "";
        if (match is not null)
        {
            var response = match.Route.Response;
            if (response.DelayMs + config.ExtraDelayMs > 0) await Task.Delay(response.DelayMs + Math.Max(0, config.ExtraDelayMs), token);
            text = MockTemplate.Render(response.Body, request, match.PathParams, new MockTemplateData { State = StateOf });
        }
        Record(new MockLogEntry { Time = DateTimeOffset.Now, Method = request.Method, Url = request.Path, Route = match?.Route.Title ?? "", Matched = match is not null, Remote = remote, RequestBody = Clip(request.Body), ResponseBody = Clip(text), Status = match is null ? 0 : 200, Explanation = trace });
        if (client.SignalR)
        {
            if (call is not null)
            {
                var completion = new JsonObject { ["type"] = 3, ["invocationId"] = call };
                if (match is null) completion["error"] = "Method does not exist (no SIGNALR route fits this call).";
                else completion["result"] = Node(text);
                await client.SendAsync(completion.ToJsonString(ReadableJson), token);
            }
        }
        else if (text.Length > 0) await client.SendAsync(text, token);
        if (match?.Route.Push is { } push) _ = PushAsync(push, request, match.PathParams, token);
    }

    /// <summary>Sends a route's push to everybody who is connected to its path.</summary>
    private async Task PushAsync(MockPush push, MockRequest request, IReadOnlyDictionary<string, string> pathParams, CancellationToken token)
    {
        try
        {
            if (push.DelayMs > 0) await Task.Delay(push.DelayMs, token);
            var data = new MockTemplateData { State = StateOf };
            var path = Config.BasePath.TrimEnd('/') + MockTemplate.Render(push.Path, request, pathParams, data);
            var text = MockTemplate.Render(push.Body, request, pathParams, data);
            var name = MockTemplate.Render(push.Event, request, pathParams, data);
            foreach (var client in _live.Keys.Where(c => c.Path.TrimEnd('/').Equals(path.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    await client.SendAsync(client.SignalR ? new JsonObject { ["type"] = 1, ["target"] = name, ["arguments"] = Node(text) switch { JsonArray list => list, null => new JsonArray(), var one => new JsonArray(one) } }.ToJsonString(ReadableJson) : text, token);
                    Log(client, "push" + (name.Length > 0 ? " " + name : ""), text, "");
                }
                catch (Exception ex) when (ex is WebSocketException or IOException or HttpListenerException or ObjectDisposedException) { }
            }
        }
        catch (OperationCanceledException) { }
    }

    private static JsonNode? Node(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return JsonNode.Parse(text); } catch (JsonException) { return JsonValue.Create(text); }
    }

    private void Log(LiveClient client, string what, string text, string remote) =>
        Record(new MockLogEntry { Time = DateTimeOffset.Now, Method = client.SignalR ? SignalRMethod : SocketMethod, Url = client.Path, Matched = true, Status = 101, Note = what, ResponseBody = Clip(text), Remote = remote });
}
