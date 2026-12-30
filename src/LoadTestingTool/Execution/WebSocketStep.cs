using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LoadTestingTool.Domain;

namespace LoadTestingTool.Execution;

/// <summary>The WebSocket step: opens a WebSocket or SignalR connection, sends, and waits for the message that fits. The connection stays open for the later steps of the row.</summary>
public sealed class WebSocketStepExecutor(HttpClient client) : IStepExecutor
{
    public static readonly string[] Actions = ["send and wait", "open", "send", "wait", "close"];
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public StepType StepType => StepType.WebSocket;

    public static bool IsSignalR(string kind) => kind.Trim().Equals("SignalR", StringComparison.OrdinalIgnoreCase);

    /// <summary>The action in its written form; empty is "send and wait", null when it is none of them.</summary>
    public static string? ActionOf(string action) => action.Trim().ToLowerInvariant() switch
    {
        "" or "send and wait" or "sendandwait" or "exchange" or "request" => "send and wait",
        "open" or "connect" => "open", "send" or "call" => "send", "wait" or "receive" => "wait", "close" or "disconnect" => "close", _ => null,
    };

    public async Task<StepResult> ExecuteAsync(StepExecutionRequest request)
    {
        var started = Stopwatch.GetTimestamp();
        var result = new StepResult { StepType = StepType, StepName = request.Step.StepName };
        try { await RunAsync(request, result); }
        catch (OperationCanceledException) when (request.Stopped) { throw; }
        catch (Exception ex) { result.ErrorMessage = ex is OperationCanceledException ? "The step's time limit (timeout) was over before the server answered." : ex.Message; }
        result.DurationMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return result;
    }

    private async Task RunAsync(StepExecutionRequest request, StepResult result)
    {
        var options = StepConfig.Read<WebSocketStepOptions>(request.Step);
        var token = request.CancellationToken;
        string R(string? text) => request.Context.Resolve(text ?? string.Empty);
        var signalR = IsSignalR(R(options.Kind));
        var action = ActionOf(R(options.Action)) ?? throw new InvalidDataException($"Unknown Action '{options.Action}'. Use {string.Join(", ", Actions)}.");
        var name = R(options.Connection).Trim() is { Length: > 0 } given ? given : LiveConnections.DefaultName;
        var url = request.Context.ResolveUrl(request.Step.TargetUrl).Trim();
        result.LogMethod = $"{(signalR ? "SIGNALR" : "WEBSOCKET")} {action.ToUpperInvariant()}";
        result.LogDetails["connection"] = name;

        var connection = LiveConnections.Find(request.Context, name);
        if (action == "close")
        {
            if (connection is null) throw new InvalidDataException($"There is no open connection '{name}' in this data row to close.");
            var unread = connection.Unread;
            await LiveConnections.CloseAsync(request.Context, name);
            Answer(result, new JsonObject { ["closed"] = true, ["unread"] = unread });
            return;
        }
        if (connection is not null && url.Length > 0 && !connection.Url.Equals(url, StringComparison.OrdinalIgnoreCase) && action != "open")
            throw new InvalidDataException($"The connection '{name}' of this data row is open to {connection.Url}, not to {url}. Give this step another Connection name, or leave its address empty to use the open one.");
        if (connection is null || action == "open" || (connection.Closed is not null && action == "send and wait" && url.Length > 0))
        {
            if (url.Length == 0) throw new InvalidDataException($"There is no open connection '{name}' in this data row. Give this step an address (Target URL), or open the connection in an earlier step.");
            var headers = request.Step.Headers.ToDictionary(h => h.Key, h => R(h.Value), StringComparer.OrdinalIgnoreCase);
            connection = await LiveConnection.OpenAsync(client, url, signalR, R(options.SubProtocol), headers, token);
            await LiveConnections.KeepAsync(request.Context, name, connection);
        }
        signalR = connection.SignalR;   // a step that uses an open connection need not say its kind again

        var method = R(options.Method).Trim(); var eventName = R(options.Event).Trim(); var contains = R(options.Contains);
        var match = options.Match.Where(p => p.Key.Trim().Length > 0).ToDictionary(p => p.Key.Trim(), p => R(p.Value is JsonElement { ValueKind: not JsonValueKind.String } raw ? raw.GetRawText() : p.Value?.ToString()), StringComparer.OrdinalIgnoreCase);
        var text = string.IsNullOrWhiteSpace(request.TemplateText) ? R(options.Message) : R(request.TemplateText);
        var wantsMessage = action == "wait" || action == "send and wait";
        long after = 0;
        var sent = false;
        JsonNode? called = null;
        if (action == "send" || action == "send and wait" && (signalR ? method.Length > 0 : text.Trim().Length > 0) || signalR && action == "open" && method.Length > 0)
        {
            if (action == "send and wait") after = connection.LastNumber;   // an answer can only come after the question
            if (signalR)
            {
                if (method.Length == 0) throw new InvalidDataException("A SignalR step that sends needs a Hub method: the name of the method to call, for example JoinGroup.");
                var arguments = Arguments(text);
                result.RequestText = $"{method}({string.Join(", ", arguments.Select(a => a?.ToJsonString(Readable) ?? "null"))})";
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, options.WaitSeconds)));
                try { called = await connection.CallAsync(method, arguments, limit.Token); }
                catch (InvalidDataException ex) { throw new InvalidDataException($"The hub method {method} failed: {ex.Message}"); }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new TimeoutException($"The hub method {method} gave no answer within {options.WaitSeconds} s."); }
            }
            else
            {
                if (text.Length == 0) throw new InvalidDataException("There is nothing to send: write the message as the Template (or Message in the step settings).");
                result.RequestText = text;
                await connection.SendAsync(text, token);
            }
            result.LogBody = result.RequestText;
            sent = true;
        }

        // a hub method answers by itself; only a named event or a rule makes the step wait for a message as well
        if (signalR && action == "send and wait" && sent && eventName.Length == 0 && contains.Length == 0 && match.Count == 0) wantsMessage = false;
        if (!wantsMessage)
        {
            var answer = new JsonObject { ["connected"] = true };
            if (sent) { answer["sent"] = true; if (signalR) answer["result"] = called; }
            Answer(result, answer);
            return;
        }

        var rule = Describe(eventName, contains, match);
        result.LogDetails["waits for"] = rule.Length == 0 ? "any message" : "a message" + rule;
        bool Fits(LiveMessage m) => m.Number > after
            && (eventName.Length == 0 || m.Event.Equals(eventName, StringComparison.OrdinalIgnoreCase))
            && (contains.Length == 0 || m.Text.Contains(contains, StringComparison.OrdinalIgnoreCase))
            && match.All(p => ValueAt(m, signalR, p.Key) is { } value && value.Equals(p.Value, StringComparison.Ordinal));
        var seconds = Math.Max(0, options.WaitSeconds);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(seconds);
        var expect = R(options.Expect).Trim().ToLowerInvariant();
        if (expect is "no message" or "none" or "nothing")
        {
            if (await connection.TakeAsync(Fits, deadline, token) is { } unwanted)
            {
                result.ResponseText = Shown(unwanted).ToJsonString(Readable);
                throw new InvalidDataException($"A message{rule} came, and none was expected: {Short(unwanted.Text)}");
            }
            Answer(result, new JsonObject { ["count"] = 0, ["messages"] = new JsonArray() });
            return;
        }
        if (expect is not ("" or "message")) throw new InvalidDataException($"Unknown Expect '{options.Expect}'. Use message or no message.");
        var wanted = Math.Max(1, options.Messages);
        var found = new List<LiveMessage>();
        while (found.Count < wanted)
        {
            var next = await connection.TakeAsync(Fits, deadline, token);
            if (next is not null) { found.Add(next); continue; }
            var others = connection.Others(3);
            throw new TimeoutException((found.Count > 0 ? $"Only {found.Count} of {wanted} messages{rule} came within {seconds} s." : $"No message{rule} came within {seconds} s.")
                + (others.Count > 0 ? $" {connection.Unread} other message(s) came, the last: {string.Join(" | ", others.Select(o => Short(o.Text)))}" : " Nothing else came either."));
        }
        result.Outputs["message"] = found[0].Text;
        Answer(result, wanted == 1 ? Shown(found[0]) : new JsonObject { ["count"] = found.Count, ["messages"] = new JsonArray(found.Select(f => f.Json?.DeepClone() ?? (JsonNode)JsonValue.Create(f.Text)).ToArray()) });
    }

    private static void Answer(StepResult result, JsonNode answer) { result.ResponseText = answer.ToJsonString(Readable); result.Succeeded = true; }

    /// <summary>A JSON object or list is the answer itself; any other text is <c>{"text":…}</c>, so it can be checked by a name.</summary>
    private static JsonNode Shown(LiveMessage message) => message.Json is JsonObject or JsonArray ? message.Json.DeepClone() : new JsonObject { ["text"] = message.Text };

    /// <summary>The arguments of a hub method: a JSON list gives them one by one, anything else is the only one; empty = none.</summary>
    internal static JsonArray Arguments(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        try { var node = JsonNode.Parse(text); return node as JsonArray ?? [node]; }
        catch (JsonException) { return [text.Trim()]; }
    }

    /// <summary>The value at a path such as order.lines[0].sku; for SignalR it is looked for in the first argument, then in the whole message.</summary>
    internal static string? ValueAt(LiveMessage message, bool signalR, string path)
    {
        if (signalR && message.Json?["arguments"] is JsonArray { Count: > 0 } arguments && Select(arguments[0], path) is { } first) return first;
        return Select(message.Json, path);
    }

    internal static string? Select(JsonNode? node, string path)
    {
        foreach (Match part in Regex.Matches(path.TrimStart('$', '.'), @"\[(\d+)\]|[^.\[\]]+"))
        {
            node = part.Groups[1].Success
                ? node is JsonArray list && int.Parse(part.Groups[1].Value) < list.Count ? list[int.Parse(part.Groups[1].Value)] : null
                : (node as JsonObject)?.FirstOrDefault(p => p.Key.Equals(part.Value, StringComparison.OrdinalIgnoreCase)).Value;
            if (node is null) return null;
        }
        return node is JsonValue value ? value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString() : node?.ToJsonString(Readable);
    }

    private static string Describe(string eventName, string contains, IReadOnlyDictionary<string, string> match)
    {
        var parts = new List<string>();
        if (eventName.Length > 0) parts.Add($"'{eventName}'");
        if (match.Count > 0) parts.Add("with " + string.Join(" and ", match.Select(p => $"{p.Key} = {p.Value}")));
        if (contains.Length > 0) parts.Add($"that contains '{contains}'");
        return parts.Count == 0 ? string.Empty : " " + string.Join(" ", parts);
    }

    private static string Short(string text) => text.Length > 200 ? text[..200] + "…" : text;
}
