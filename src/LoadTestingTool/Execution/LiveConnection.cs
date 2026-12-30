using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using LoadTestingTool.Domain;

namespace LoadTestingTool.Execution;

/// <summary>A message the server sent: its text and, when the text is JSON, the parsed value. A SignalR message has the name of its event and is <c>{"event":…,"arguments":[…]}</c>.</summary>
public sealed record LiveMessage(long Number, string Event, string Text, JsonNode? Json);

/// <summary>
/// One open WebSocket or SignalR (ASP.NET Core) connection. It collects every message from the moment it is open, so a message that comes while another step runs is not lost.
/// SignalR is spoken here directly (JSON protocol over WebSockets): that way the events need not be known beforehand.
/// </summary>
public sealed class LiveConnection : IAsyncDisposable
{
    private const char Record = '\u001e';
    private const int MaxMessageBytes = 50 * 1024 * 1024;
    private const int MaxKept = 10000;
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly ClientWebSocket _socket;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly object _gate = new();
    private readonly List<LiveMessage> _messages = [];
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonNode?>> _calls = new();
    private TaskCompletionSource _changed = NewSignal();
    private string _leftover = string.Empty;
    private string? _closed;
    private long _number;
    private int _call;
    private Task _reading = Task.CompletedTask;
    private Task _pinging = Task.CompletedTask;

    public bool SignalR { get; }
    public string Url { get; }
    /// <summary>Why the connection is no longer open; null while it is.</summary>
    public string? Closed { get { lock (_gate) return _closed; } }
    /// <summary>The number of the last message that came; a request/answer exchange looks only at later ones.</summary>
    public long LastNumber { get { lock (_gate) return _number; } }
    public int Unread { get { lock (_gate) return _messages.Count; } }

    private LiveConnection(ClientWebSocket socket, string url, bool signalR) { _socket = socket; Url = url; SignalR = signalR; }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Opens the connection. <paramref name="client"/> is the run's own client, so cookies, sign-in profiles and certificates work as they do for an HTTP step.</summary>
    public static async Task<LiveConnection> OpenAsync(HttpClient client, string url, bool signalR, string subProtocol, IReadOnlyDictionary<string, string> headers, CancellationToken token)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme is not ("ws" or "wss" or "http" or "https"))
            throw new InvalidDataException($"'{url}' is not an address for a live connection. Write it as ws://…, wss://…, http://… or https://….");
        var target = address;
        IDisposable? otherAuth = null;
        try
        {
            if (signalR)
            {
                (target, var accessToken) = await NegotiateAsync(client, address, headers, token);
                if (accessToken is not null)
                {
                    headers = headers.Where(h => !h.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase)).Append(new("Authorization", "Bearer " + accessToken)).ToDictionary(h => h.Key, h => h.Value, StringComparer.OrdinalIgnoreCase);
                    otherAuth = AuthScope.Enter(null);   // Azure SignalR: the hub handed out a token of its own for the service
                }
            }
            var socket = new ClientWebSocket();
            socket.Options.CollectHttpResponseDetails = true;
            foreach (var (name, value) in headers) socket.Options.SetRequestHeader(name, value);
            foreach (var part in subProtocol.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) socket.Options.AddSubProtocol(part);
            try { await socket.ConnectAsync(WithScheme(target, socket: true), client, token); }
            catch (Exception ex) when (ex is WebSocketException or HttpRequestException)
            {
                var status = (int)socket.HttpStatusCode;
                socket.Dispose();
                throw new IOException($"The {(signalR ? "SignalR" : "WebSocket")} connection to {url} could not be opened: {Why(status, ex)}", ex);
            }
            catch { socket.Dispose(); throw; }
            var connection = new LiveConnection(socket, url, signalR);
            try { if (signalR) await connection.HandshakeAsync(token); }
            catch { await connection.DisposeAsync(); throw; }
            connection._reading = Task.Run(connection.ReadLoopAsync, CancellationToken.None);
            if (signalR) connection._pinging = Task.Run(connection.PingLoopAsync, CancellationToken.None);
            return connection;
        }
        finally { otherAuth?.Dispose(); }
    }

    private static string Why(int status, Exception ex) => status switch
    {
        401 => "the server answered 401 (not signed in). Choose an authentication profile, or add an Authorization header.",
        403 => "the server answered 403 (not allowed). Some servers also want the right Origin header.",
        404 => "the server answered 404: there is nothing at this address.",
        >= 200 and not 101 => $"the server answered {status} instead of switching to a WebSocket.",
        _ => (ex.InnerException ?? ex).Message,
    };

    private static Uri WithScheme(Uri uri, bool socket)
    {
        var secure = uri.Scheme is "https" or "wss";
        var builder = new UriBuilder(uri) { Scheme = socket ? secure ? "wss" : "ws" : secure ? "https" : "http" };
        if (uri.IsDefaultPort) builder.Port = secure ? 443 : 80;
        return builder.Uri;
    }

    /// <summary>Asks the hub how to connect. A hub behind Azure SignalR Service sends the client on to another address with a token.</summary>
    private static async Task<(Uri Address, string? AccessToken)> NegotiateAsync(HttpClient client, Uri hub, IReadOnlyDictionary<string, string> headers, CancellationToken token)
    {
        string? accessToken = null;
        for (var hop = 0; hop < 10; hop++)
        {
            var http = WithScheme(hub, socket: false);
            var builder = new UriBuilder(http) { Path = http.AbsolutePath.TrimEnd('/') + "/negotiate" };
            builder.Query = (builder.Query.Length > 1 ? builder.Query[1..] + "&" : string.Empty) + "negotiateVersion=1";
            using var request = new HttpRequestMessage(HttpMethod.Post, builder.Uri) { Content = new ByteArrayContent([]) };
            foreach (var (name, value) in headers)
                if (accessToken is null || !name.Equals("Authorization", StringComparison.OrdinalIgnoreCase)) request.Headers.TryAddWithoutValidation(name, value);
            if (accessToken is not null) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + accessToken);
            using var noProfile = accessToken is null ? null : AuthScope.Enter(null);
            string text;
            try
            {
                using var response = await client.SendAsync(request, token);
                text = await response.Content.ReadAsStringAsync(token);
                if (!response.IsSuccessStatusCode)
                    throw new IOException($"The SignalR connection to {hub} could not be opened: {((int)response.StatusCode == 404 ? "the server answered 404 to the negotiate call: there is no SignalR hub at this address." : Why((int)response.StatusCode, new IOException()))}");
            }
            catch (HttpRequestException ex) { throw new IOException($"The SignalR connection to {hub} could not be opened: {(ex.InnerException ?? ex).Message}", ex); }
            JsonNode? answer;
            try { answer = JsonNode.Parse(text); } catch (JsonException) { answer = null; }
            if (answer is not JsonObject) throw new IOException($"There is no SignalR (ASP.NET Core) hub at {hub}: the negotiate call did not answer JSON.");
            if (answer["ProtocolVersion"] is not null) throw new IOException($"The hub at {hub} is the older ASP.NET SignalR (not ASP.NET Core), which this step does not speak.");
            if (answer["error"]?.ToString() is { Length: > 0 } error) throw new IOException($"The hub at {hub} refused the connection: {error}");
            if (answer["url"]?.ToString() is { Length: > 0 } next)
            {
                hub = new Uri(hub, next);
                accessToken = answer["accessToken"]?.ToString() ?? accessToken;
                if (accessToken is not null) Secrets.Register(accessToken, "SignalR access token");
                continue;
            }
            if (answer["availableTransports"] is JsonArray transports && !transports.Any(t => string.Equals(t?["transport"]?.ToString(), "WebSockets", StringComparison.OrdinalIgnoreCase)))
                throw new IOException($"The hub at {hub} does not offer WebSockets (only {string.Join(", ", transports.Select(t => t?["transport"]?.ToString()))}), which this step needs. On IIS the WebSocket Protocol feature may be off.");
            var id = answer["connectionToken"]?.ToString() ?? answer["connectionId"]?.ToString() ?? throw new IOException($"The hub at {hub} gave no connection id.");
            var target = new UriBuilder(hub);
            target.Query = (target.Query.Length > 1 ? target.Query[1..] + "&" : string.Empty) + "id=" + Uri.EscapeDataString(id);
            return (target.Uri, accessToken);
        }
        throw new IOException($"The hub at {hub} keeps sending the connection on to another address.");
    }

    private async Task HandshakeAsync(CancellationToken token)
    {
        await SendRawAsync("{\"protocol\":\"json\",\"version\":1}" + Record, token);
        while (true)
        {
            var (text, _) = await ReceiveAsync(token) ?? throw new IOException($"The hub at {Url} closed the connection during the handshake{Reason()}.");
            _leftover += text;
            var end = _leftover.IndexOf(Record);
            if (end < 0) continue;
            var answer = JsonNode.Parse(_leftover[..end]);
            _leftover = _leftover[(end + 1)..];
            if (answer?["error"]?.ToString() is { Length: > 0 } error) throw new IOException($"The hub at {Url} refused the handshake: {error}");
            return;
        }
    }

    private string Reason() => string.IsNullOrWhiteSpace(_socket.CloseStatusDescription) ? _socket.CloseStatus is { } status ? $" ({(int)status} {status})" : string.Empty : $" ({_socket.CloseStatusDescription})";

    /// <summary>One whole message, or null when the server closed the connection.</summary>
    private async Task<(string Text, bool Binary)?> ReceiveAsync(CancellationToken token)
    {
        var buffer = new byte[16 * 1024];
        using var whole = new MemoryStream();
        while (true)
        {
            var part = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), token);
            if (part.MessageType == WebSocketMessageType.Close) return null;
            whole.Write(buffer, 0, part.Count);
            if (whole.Length > MaxMessageBytes) throw new IOException($"The server sent a message bigger than {MaxMessageBytes / 1024 / 1024} MB.");
            if (!part.EndOfMessage) continue;
            var binary = part.MessageType == WebSocketMessageType.Binary;
            return (binary ? Convert.ToBase64String(whole.GetBuffer(), 0, (int)whole.Length) : Encoding.UTF8.GetString(whole.GetBuffer(), 0, (int)whole.Length), binary);
        }
    }

    private async Task ReadLoopAsync()
    {
        string why;
        try
        {
            if (SignalR) Records(string.Empty);   // what came together with the handshake
            while (true)
            {
                if (await ReceiveAsync(_stop.Token) is not { } message) { why = $"the server closed the connection{Reason()}"; break; }
                if (SignalR) { if (!Records(message.Text)) { why = Closed ?? "the hub closed the connection"; break; } }
                else Add(message.Binary ? "binary" : string.Empty, message.Text, message.Binary ? null : TryParse(message.Text));
            }
        }
        catch (OperationCanceledException) { why = "the connection was closed by the test"; }
        catch (Exception ex) { why = $"the connection was lost ({ex.Message})"; }
        TaskCompletionSource changed;
        lock (_gate) { _closed ??= why; changed = _changed; _changed = NewSignal(); }
        foreach (var call in _calls.Values) call.TrySetException(new IOException(_closed));
        changed.TrySetResult();
    }

    /// <summary>The SignalR messages in a piece of text; false when the hub said goodbye.</summary>
    private bool Records(string text)
    {
        _leftover += text;
        int end;
        while ((end = _leftover.IndexOf(Record)) >= 0)
        {
            var record = _leftover[..end];
            _leftover = _leftover[(end + 1)..];
            if (TryParse(record) is not JsonObject message) continue;
            switch (message["type"]?.GetValue<int>())
            {
                case 1:
                    var name = message["target"]?.ToString() ?? string.Empty;
                    var shown = new JsonObject { ["event"] = name, ["arguments"] = message["arguments"]?.DeepClone() ?? new JsonArray() };
                    Add(name, shown.ToJsonString(Readable), shown);
                    break;
                case 3:
                    if (message["invocationId"]?.ToString() is { } id && _calls.TryRemove(id, out var call))
                    {
                        if (message["error"]?.ToString() is { } error) call.TrySetException(new InvalidDataException(error));
                        else call.TrySetResult(message["result"]?.DeepClone());
                    }
                    break;
                case 7:
                    lock (_gate) _closed = "the hub closed the connection" + (message["error"]?.ToString() is { Length: > 0 } reason ? $": {reason}" : string.Empty);
                    return false;
            }
        }
        return true;
    }

    private static JsonNode? TryParse(string text)
    {
        try { return JsonNode.Parse(text); } catch (JsonException) { return null; }
    }

    private void Add(string name, string text, JsonNode? json)
    {
        TaskCompletionSource changed;
        lock (_gate)
        {
            _messages.Add(new LiveMessage(++_number, name, text, json));
            if (_messages.Count > MaxKept) _messages.RemoveAt(0);
            changed = _changed; _changed = NewSignal();
        }
        changed.TrySetResult();
    }

    private async Task PingLoopAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
            while (await timer.WaitForNextTickAsync(_stop.Token)) await SendRawAsync("{\"type\":6}" + Record, _stop.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    private async Task SendRawAsync(string text, CancellationToken token)
    {
        await _sending.WaitAsync(token);
        try { await _socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, token); }
        finally { _sending.Release(); }
    }

    /// <summary>Sends a text message (WebSocket).</summary>
    public async Task SendAsync(string text, CancellationToken token)
    {
        if (Closed is { } why) throw new IOException($"The message could not be sent: {why}.");
        await SendRawAsync(text, token);
    }

    /// <summary>Calls a method of the hub and waits for its answer (null when the method gives none).</summary>
    public async Task<JsonNode?> CallAsync(string method, JsonArray arguments, CancellationToken token)
    {
        if (Closed is { } why) throw new IOException($"The hub method could not be called: {why}.");
        var id = Interlocked.Increment(ref _call).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var answer = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _calls[id] = answer;
        try
        {
            await SendRawAsync(new JsonObject { ["type"] = 1, ["invocationId"] = id, ["target"] = method, ["arguments"] = arguments }.ToJsonString(Readable) + Record, token);
            if (Closed is { } gone) throw new IOException(gone);
            return await answer.Task.WaitAsync(token);
        }
        finally { _calls.TryRemove(id, out _); }
    }

    /// <summary>Takes the first message that fits, waiting for it until the deadline; null when none came. Messages that do not fit stay for a later step.</summary>
    public async Task<LiveMessage?> TakeAsync(Func<LiveMessage, bool> fits, DateTimeOffset deadline, CancellationToken token)
    {
        while (true)
        {
            Task changed; string? closed;
            lock (_gate)
            {
                var at = _messages.FindIndex(m => fits(m));
                if (at >= 0) { var found = _messages[at]; _messages.RemoveAt(at); return found; }
                changed = _changed.Task; closed = _closed;
            }
            if (closed is not null) throw new IOException($"No message that fits came: {closed}.");
            var left = deadline - DateTimeOffset.UtcNow;
            if (left <= TimeSpan.Zero) return null;
            try { await changed.WaitAsync(left, token); } catch (TimeoutException) { return null; }
        }
    }

    /// <summary>The messages nobody took yet, the last few, for the text of an error.</summary>
    public IReadOnlyList<LiveMessage> Others(int count) { lock (_gate) return _messages.TakeLast(count).ToList(); }

    public async ValueTask DisposeAsync()
    {
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
            try { if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived) await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "test done", limit.Token); }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException or IOException) { }
        await _stop.CancelAsync();
        try { await Task.WhenAll(_reading, _pinging).WaitAsync(TimeSpan.FromSeconds(2)); } catch (TimeoutException) { }
        _socket.Dispose();
    }
}

/// <summary>The live connections of a data row, by name: a step opens one, later steps use it, and the end of the row closes what is still open.</summary>
public static class LiveConnections
{
    public const string DefaultName = "main";
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<LoadTestingTool.Domain.ExecutionContext, ConcurrentDictionary<string, LiveConnection>> Rows = new();

    public static LiveConnection? Find(LoadTestingTool.Domain.ExecutionContext row, string name) => Rows.TryGetValue(row, out var all) && all.TryGetValue(name, out var found) ? found : null;

    public static async Task KeepAsync(LoadTestingTool.Domain.ExecutionContext row, string name, LiveConnection connection)
    {
        await CloseAsync(row, name);
        Rows.GetValue(row, _ => new(StringComparer.OrdinalIgnoreCase))[name] = connection;
    }

    /// <summary>Closes one connection (name given) or all of the row.</summary>
    public static async Task CloseAsync(LoadTestingTool.Domain.ExecutionContext row, string? name = null)
    {
        if (!Rows.TryGetValue(row, out var all)) return;
        foreach (var key in name is null ? all.Keys.ToList() : [name])
            if (all.TryRemove(key, out var connection)) await connection.DisposeAsync();
    }
}
