using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LoadTestingTool.Domain;

namespace LoadTestingTool.Execution;

/// <summary>The Queue step: sends a message to a queue or topic, and waits for the one that fits.</summary>
public sealed class QueueStepExecutor : IStepExecutor
{
    public static readonly string[] Kinds = ["RabbitMQ", "Service Bus", "Kafka", "MSMQ", "Example"];
    public static readonly string[] Actions = ["wait", "send", "listen", "count", "clear"];
    public static readonly string[] TlsChoices = ["no", "yes", "any certificate"];
    public static readonly string[] SignIns = ["PLAIN", "SCRAM-SHA-256", "SCRAM-SHA-512"];
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<LoadTestingTool.Domain.ExecutionContext, HashSet<string>> ReadInRow = new();

    public StepType StepType => StepType.Queue;

    public static string? KindOf(string kind) => kind.Trim().Replace(" ", string.Empty).ToLowerInvariant() switch
    {
        "" or "rabbitmq" or "rabbit" => "RabbitMQ", "servicebus" or "azureservicebus" => "Service Bus", "kafka" => "Kafka", "msmq" => "MSMQ", "example" => "Example", _ => null,
    };
    public static string? ActionOf(string action) => action.Trim().Length == 0 ? "wait" : Actions.FirstOrDefault(a => a.Equals(action.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>What does not fit together, in words; null when it does.</summary>
    public static string? Problem(string kind, string action, string queue, string exchange)
    {
        if (exchange.Length > 0 && kind != "RabbitMQ") return "Only RabbitMQ has an exchange; use Queue.";
        if (exchange.Length > 0 && action is "count" or "clear") return $"An exchange keeps no messages, so there is nothing to {action}.";
        if (queue.Length == 0 && exchange.Length == 0) return kind switch { "RabbitMQ" => "The step has no queue: give Queue, or an Exchange.", "Kafka" => "The step has no topic: give it in Queue.", _ => "The step has no queue: give Queue." };
        if (action == "listen" && !(kind == "Kafka" || kind == "RabbitMQ" && exchange.Length > 0)) return "Listen is for an exchange of RabbitMQ and for Kafka. A queue keeps its messages, so a wait step finds them afterwards.";
        if (action == "clear" && kind == "Kafka") return "A Kafka topic cannot be cleared, and need not be: a wait step only reads the messages since the data row started.";
        return null;
    }

    public async Task<StepResult> ExecuteAsync(StepExecutionRequest request)
    {
        var started = Stopwatch.GetTimestamp();
        var result = new StepResult { StepType = StepType, StepName = request.Step.StepName };
        try { await RunAsync(request, result); result.Succeeded = true; }
        catch (OperationCanceledException) when (request.Stopped) { throw; }
        catch (Exception ex) { result.ErrorMessage = ex is OperationCanceledException ? "The step's time limit (timeout) was over before the server was ready." : ex.Message; }
        result.DurationMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return result;
    }

    private static async Task RunAsync(StepExecutionRequest request, StepResult result)
    {
        var o = StepConfig.Read<QueueStepOptions>(request.Step);
        var token = request.CancellationToken; var row = request.Context;
        string R(string? text) => row.Resolve(text ?? string.Empty);
        string T(string? text) => R(text).Trim();
        Dictionary<string, string> Pairs(Dictionary<string, object?> pairs) => pairs.Where(p => p.Key.Trim().Length > 0).ToDictionary(p => p.Key.Trim(), p => R(p.Value is JsonElement { ValueKind: not JsonValueKind.String } raw ? raw.GetRawText() : p.Value?.ToString()), StringComparer.OrdinalIgnoreCase);

        var kind = KindOf(R(o.Kind)) ?? throw new InvalidDataException($"Unknown Kind '{o.Kind}'. Use {string.Join(", ", Kinds)}.");
        var action = ActionOf(R(o.Action)) ?? throw new InvalidDataException($"Unknown Action '{o.Action}'. Use {string.Join(", ", Actions)}.");
        var password = R(o.Password);
        if (SecretProtector.IsProtected(password)) password = new SecretProtector().Unprotect(password);
        Secrets.Register(password, "password of a Queue step");
        string Choice(string? text, string[] choices, string name) => T(text) is { Length: > 0 } t ? choices.FirstOrDefault(c => c.Equals(t, StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidDataException($"Unknown {name} '{t}'. Use {string.Join(", ", choices)}.") : choices[0];
        var address = new QueueAddress(kind, T(o.Server), T(o.VirtualHost), T(o.User), password, Choice(o.Tls, TlsChoices, "TLS"), Choice(o.SignIn, SignIns, "Sign-in"), T(o.Queue), T(o.Subscription), T(o.Exchange), T(o.Key), T(o.Session));
        if (Regex.Match(address.Server, "SharedAccessKey=([^;{]+)", RegexOptions.IgnoreCase) is { Success: true } key) Secrets.Register(key.Groups[1].Value, "key in a Service Bus connection string");
        if (Problem(kind, action, address.Queue, address.Exchange) is { } problem) throw new InvalidDataException(problem);
        if (kind == "RabbitMQ" && address.Server.Length == 0) throw new InvalidDataException("The step has no server: give Server, for example mq.example.com:5672.");
        result.LogMethod = $"{kind.ToUpperInvariant()} {action.ToUpperInvariant()}";
        var server = kind == "Service Bus" ? Regex.Match(address.Server, @"(?:sb://)([^/;]+)", RegexOptions.IgnoreCase) is { Success: true } m ? m.Groups[1].Value : address.Server : address.Server;
        if (server.Length > 0) result.LogDetails["server"] = server;
        result.LogDetails["queue"] = address.Shown;

        var from = T(o.From).ToLowerInvariant() switch { "" or "row" => row.StartedAt.AddSeconds(-2), "start" => DateTimeOffset.MinValue, var other => throw new InvalidDataException($"Unknown Read from '{other}'. Use row or start.") };
        IQueueServer Open()
        {
            switch (kind)
            {
                case "RabbitMQ": return new RabbitQueue(address);
                case "Service Bus": return new ServiceBusQueue(address);
                case "Kafka": return new KafkaQueue(address, from);
                case "Example": return new ExampleQueue(address);
                default: return OperatingSystem.IsWindows() ? new MsmqQueue(address, Choice(o.Transactional, ["auto", "yes", "no"], "Transactional")) : throw new InvalidDataException("MSMQ only works when the runner is on Windows.");
            }
        }

        if (action == "listen")
        {
            var listener = Open();
            try { await (listener switch { RabbitQueue rabbit => rabbit.ListenAsync(token), KafkaQueue kafka => kafka.OpenAsync(true, token), _ => Task.CompletedTask }); }
            catch { await listener.DisposeAsync(); throw; }
            await QueueRows.KeepAsync(row, address, listener);
            result.ResponseText = new JsonObject { ["listening"] = true }.ToJsonString();
            return;
        }

        // Kafka: the key belongs to the message sent, so it does not tell one place from another
        var kept = action == "wait" ? QueueRows.Find(row, address) : null;
        var queue = kept ?? Open();
        try
        {
            switch (action)
            {
                case "send":
                    var text = string.IsNullOrEmpty(request.TemplateText) ? R(o.Message) : request.TemplateText;
                    if (text.Length == 0) throw new InvalidDataException("There is nothing to send: write the message as the Template.");
                    var headers = Pairs(o.Properties);
                    if (kind == "MSMQ" && headers.Count > 0) throw new InvalidDataException("An MSMQ message has no headers; use Subject for its label.");
                    var type = T(o.ContentType); if (type.Length == 0) type = text.TrimStart().FirstOrDefault() switch { '{' or '[' => "application/json", '<' => "application/xml", _ => "text/plain" };
                    result.RequestText = text; result.LogBody = text;
                    foreach (var (name, value) in headers) result.LogDetails["header " + name] = value;
                    var sent = await queue.SendAsync(new QueueMessage { Text = text, Headers = headers, Info = new(StringComparer.OrdinalIgnoreCase) { ["key"] = address.Key, ["contentType"] = type, ["correlationId"] = T(o.CorrelationId), ["replyTo"] = T(o.ReplyTo), ["subject"] = T(o.Subject) } }, token);
                    sent.Insert(0, "sent", true);
                    result.ResponseText = sent.ToJsonString(Readable);
                    break;
                case "count": result.ResponseText = new JsonObject { ["count"] = await queue.CountAsync(token) }.ToJsonString(); break;
                case "clear": result.ResponseText = new JsonObject { ["cleared"] = await queue.ClearAsync(token) }.ToJsonString(); break;
                default: await WaitAsync(queue, kept is not null); break;
            }
        }
        finally { if (kept is null) await queue.DisposeAsync(); }

        async Task WaitAsync(IQueueServer source, bool listened)
        {
            var match = Pairs(o.Match); var contains = R(o.Contains);
            var rule = string.Join(" and ", match.Select(p => $"{p.Key} = {p.Value}").Concat(contains.Length > 0 ? [$"the text '{contains}'"] : []));
            if (rule.Length > 0) rule = " with " + rule;
            result.LogDetails["waits for"] = rule.Length == 0 ? "any message" : "a message" + rule;
            result.RequestText = result.LogDetails["waits for"];
            var none = T(o.Expect).ToLowerInvariant() switch { "" or "message" => false, "no message" or "none" => true, var other => throw new InvalidDataException($"Unknown Expect '{other}'. Use message or no message.") };
            var remove = !none && T(o.Remove).ToLowerInvariant() is not ("no" or "false" or "0");   // an unwanted message stays there, so it can be looked at
            var seconds = Math.Max(0, o.WaitSeconds);
            // nothing is ever taken off a topic of Kafka; "removed" there means that this row does not get it a second time
            var read = kind == "Kafka" ? ReadInRow.GetValue(row, _ => []) : null;
            bool Fits(QueueMessage message) => (contains.Length == 0 || message.Text.Contains(contains, StringComparison.OrdinalIgnoreCase)) && match.All(p => ValueAt(message, p.Key) is { } value && value.Equals(p.Value, StringComparison.Ordinal));
            var search = new QueueSearch(Fits, remove, DateTimeOffset.UtcNow.AddSeconds(seconds));
            if (read is not null) lock (read) search.Given.UnionWith(read);
            var wanted = none ? 1 : Math.Max(1, o.Messages);
            var found = new List<QueueMessage>();
            while (found.Count < wanted && await source.TakeAsync(search, token) is { } next)
            {
                found.Add(next);
                if (read is not null && remove) lock (read) read.Add((string)next.Handle!);
            }
            if (none)
            {
                if (found.Count > 0) { result.ResponseText = found[0].ToJson().ToJsonString(Readable); throw new InvalidDataException($"A message{rule} came, and none was expected: {Short(found[0].Text)}"); }
                result.ResponseText = new JsonObject { ["count"] = 0, ["messages"] = new JsonArray() }.ToJsonString();
                return;
            }
            if (found.Count < wanted)
            {
                var others = search.Others.TakeLast(3).Select(Short).ToList();
                throw new TimeoutException((found.Count > 0 ? $"Only {found.Count} of {wanted} messages{rule} came to {address.Shown} within {seconds} s." : $"No message{rule} came to {address.Shown} within {seconds} s.")
                    + (search.OtherCount > 0 ? $" {search.OtherCount} other message(s) are there, such as: {string.Join(" | ", others)}" : " Nothing else is there either.")
                    + (address.Exchange.Length > 0 && !listened ? " An exchange keeps nothing: put a step with the action listen before the step that causes the message." : string.Empty));
            }
            result.Outputs["message"] = found[0].Text;
            result.ResponseText = (wanted == 1 ? found[0].ToJson() : new JsonObject { ["count"] = found.Count, ["messages"] = new JsonArray(found.Select(f => (JsonNode)f.ToJson()).ToArray()) }).ToJsonString(Readable);
        }
    }

    /// <summary>The value at a path: in the body (order.lines[0].sku), else of the message itself (headers.tenant, key, correlationId, subject).</summary>
    internal static string? ValueAt(QueueMessage message, string path) => WebSocketStepExecutor.Select(message.Body, path)
        ?? (path.StartsWith("headers.", StringComparison.OrdinalIgnoreCase) ? message.Headers.GetValueOrDefault(path[8..]) : null) ?? message.Info.GetValueOrDefault(path)
        ?? (path.StartsWith("body.", StringComparison.OrdinalIgnoreCase) ? WebSocketStepExecutor.Select(message.Body, path[5..]) : null);

    private static string Short(string text) => text.Length > 200 ? text[..200] + "…" : text;
}
