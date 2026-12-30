using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace LoadTestingTool.Execution;

/// <summary>One message of a queue, in the same form for every kind of server.</summary>
public sealed class QueueMessage
{
    public string Text { get; init; } = string.Empty;
    public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>id, key, correlationId, replyTo, subject, contentType, partition… whichever the server has.</summary>
    public Dictionary<string, string> Info { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>What the server needs to take or give back the message.</summary>
    public object? Handle { get; init; }

    private JsonNode? _body;
    private bool _read;
    /// <summary>The body as JSON; XML is turned into it; null when it is other text.</summary>
    public JsonNode? Body
    {
        get
        {
            if (_read) return _body;
            var text = Text.Trim().TrimStart('\uFEFF');
            try
            {
                if (text.StartsWith('{') || text.StartsWith('[')) _body = JsonNode.Parse(text);
                else if (text.StartsWith('<')) 
                {
                    var root = XDocument.Parse(text).Root!;
                    var inner = root.Value.Trim();   // .NET Framework programs send a text as <string>…</string>
                    _body = root.Name.LocalName == "string" && !root.HasElements && (inner.StartsWith('{') || inner.StartsWith('[')) ? JsonNode.Parse(inner) : new JsonObject { [root.Name.LocalName] = OfXml(root) };
                }
            }
            catch (Exception ex) when (ex is JsonException or System.Xml.XmlException) { }
            _read = true;
            return _body;
        }
    }

    private static JsonNode? OfXml(XElement element)
    {
        var attributes = element.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.NamespaceName != "http://www.w3.org/2001/XMLSchema-instance").ToList();
        if (!element.HasElements && attributes.Count == 0) return JsonValue.Create(element.Value);
        var result = new JsonObject();
        foreach (var a in attributes) result["@" + a.Name.LocalName] = a.Value;
        if (!element.HasElements) result["#text"] = element.Value;
        foreach (var group in element.Elements().GroupBy(e => e.Name.LocalName))
        {
            var all = group.Select(OfXml).ToArray();
            result[group.Key] = all.Length == 1 ? all[0] : new JsonArray(all);
        }
        return result;
    }

    public JsonObject ToJson()
    {
        var o = new JsonObject { ["body"] = Body?.DeepClone() ?? JsonValue.Create(Text), ["text"] = Text };
        foreach (var (name, value) in Info) if (value.Length > 0) o[name] = value;
        var headers = new JsonObject();
        foreach (var (name, value) in Headers) headers[name] = value;
        o["headers"] = headers;
        return o;
    }

    internal static string Decode(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) ? Encoding.Unicode.GetString(bytes[2..]) : bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? Encoding.UTF8.GetString(bytes[3..]) : Encoding.UTF8.GetString(bytes);
}

/// <summary>Where the messages are, with every value filled in.</summary>
public sealed record QueueAddress(string Kind, string Server, string VirtualHost, string User, string Password, string Tls, string SignIn, string Queue, string Subscription, string Exchange, string Key, string Session)
{
    /// <summary>Steps with the same place share what is open.</summary>
    public string Place => string.Join('\n', Kind, Server, VirtualHost, User, Password, Queue, Subscription, Exchange, Exchange.Length > 0 ? Key : string.Empty, Session);
    public string Shown => Exchange.Length > 0 ? $"exchange {Exchange}{(Key.Length > 0 ? $" ({Key})" : string.Empty)}" : Subscription.Length > 0 ? $"{Queue}/{Subscription}" : Queue;
}

/// <summary>What a message must be to be taken, and what was seen of the others.</summary>
public sealed class QueueSearch(Func<QueueMessage, bool> fits, bool remove, DateTimeOffset deadline)
{
    private readonly ConcurrentDictionary<object, string> _others = new();
    /// <summary>The messages this step already has: with Remove = no the same one must not be given twice.</summary>
    public HashSet<object> Given { get; } = [];
    public bool Remove => remove;
    public DateTimeOffset Deadline => deadline;
    public bool Over => DateTimeOffset.UtcNow >= deadline;
    public int OtherCount => _others.Count;
    public IEnumerable<string> Others => _others.Values;
    /// <param name="id">What is unique for this message on this server.</param>
    public bool Accept(object id, QueueMessage message)
    {
        if (Given.Contains(id)) return false;
        if (fits(message)) return true;
        if (_others.Count < 1000) _others.TryAdd(id, message.Text);
        return false;
    }
}

/// <summary>One place on one kind of server.</summary>
public interface IQueueServer : IAsyncDisposable
{
    /// <summary>Sends; gives what the server said about it (partition, id…).</summary>
    Task<JsonObject> SendAsync(QueueMessage message, CancellationToken token);
    /// <summary>The next message that fits, or null when the time is over.</summary>
    Task<QueueMessage?> TakeAsync(QueueSearch search, CancellationToken token);
    Task<long> CountAsync(CancellationToken token);
    Task<long> ClearAsync(CancellationToken token);
}

/// <summary>What the Queue steps of one data row keep until the row ends: the listeners.</summary>
public static class QueueRows
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<LoadTestingTool.Domain.ExecutionContext, ConcurrentDictionary<string, IQueueServer>> Rows = new();

    public static IQueueServer? Find(LoadTestingTool.Domain.ExecutionContext row, QueueAddress address) => Rows.TryGetValue(row, out var all) && all.TryGetValue(address.Place, out var found) ? found : null;

    public static async Task KeepAsync(LoadTestingTool.Domain.ExecutionContext row, QueueAddress address, IQueueServer server)
    {
        var all = Rows.GetValue(row, _ => new());
        if (all.TryRemove(address.Place, out var old)) await old.DisposeAsync();
        all[address.Place] = server;
    }

    public static async Task CloseAsync(LoadTestingTool.Domain.ExecutionContext row)
    {
        if (!Rows.TryGetValue(row, out var all)) return;
        foreach (var key in all.Keys.ToList())
            if (all.TryRemove(key, out var server)) try { await server.DisposeAsync(); } catch (Exception) { /* the row is over; a server that is gone needs no goodbye */ }
    }
}

/// <summary>
/// Reads one queue for every step of this runner that waits on it (rows run in parallel). A message that fits nobody is held, not given back at once: giving it back
/// again and again would count as failed deliveries, and a server moves a message to the dead letters after too many of those. When the last step stops waiting, the rest goes back.
/// </summary>
internal sealed class SharedReader
{
    /// <summary>How a kind of server fills and empties the reader.</summary>
    internal interface ISource : IAsyncDisposable
    {
        /// <summary>Starts to deliver to <paramref name="deliver"/>; <paramref name="broken"/> when the connection is lost.</summary>
        Task StartAsync(Action<object, QueueMessage> deliver, Action<string> broken, CancellationToken token);
        /// <summary>Takes one for good.</summary>
        Task RemoveAsync(QueueMessage message, CancellationToken token);
        // DisposeAsync gives every message that was not removed back.
    }

    private static readonly Dictionary<string, SharedReader> Open = [];
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly string _place;
    private readonly ISource _source;
    private readonly Lock _lock = new();
    private readonly List<(object Id, QueueMessage Message)> _held = [];
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly DateTimeOffset _opened = DateTimeOffset.UtcNow;
    private string? _broken;
    private int _users;

    private SharedReader(string place, ISource source) { _place = place; _source = source; }

    public static async Task<SharedReader> JoinAsync(string place, Func<Task<ISource>> open, CancellationToken token)
    {
        await Gate.WaitAsync(token);
        try
        {
            if (Open.TryGetValue(place, out var running) && running._broken is null) { running._users++; return running; }
            var reader = new SharedReader(place, await open()) { _users = 1 };
            try { await reader._source.StartAsync(reader.Deliver, reader.Break, token); }
            catch { await reader._source.DisposeAsync(); throw; }
            return Open[place] = reader;
        }
        finally { Gate.Release(); }
    }

    public async Task LeaveAsync()
    {
        await Gate.WaitAsync(CancellationToken.None);
        try
        {
            if (--_users > 0) return;
            if (Open.TryGetValue(_place, out var mine) && ReferenceEquals(mine, this)) Open.Remove(_place);
            await _source.DisposeAsync();
        }
        finally { Gate.Release(); }
    }

    private void Deliver(object id, QueueMessage message) { lock (_lock) { _held.Add((id, message)); Wake(); } }
    private void Break(string why) { lock (_lock) { _broken ??= why; Wake(); } }
    private void Wake() { _changed.TrySetResult(); _changed = new(TaskCreationOptions.RunContinuationsAsynchronously); }

    public async Task<QueueMessage?> TakeAsync(QueueSearch search, CancellationToken token)
    {
        while (true)
        {
            QueueMessage? found = null; Task changed;
            lock (_lock)
            {
                changed = _changed.Task;
                var at = _held.FindIndex(h => search.Accept(h.Id, h.Message));
                if (at >= 0)
                {
                    found = _held[at].Message;
                    if (search.Remove) _held.RemoveAt(at); else search.Given.Add(_held[at].Id);
                }
                else if (_broken is not null) throw new IOException(_broken);
            }
            if (found is not null) { if (search.Remove) await _source.RemoveAsync(found, token); return found; }
            // the messages that are there already need a moment to arrive, also with a wait of 0
            var first = _opened.AddSeconds(1.5);
            var left = (search.Deadline > first ? search.Deadline : first) - DateTimeOffset.UtcNow;
            if (left <= TimeSpan.Zero) return null;
            await Task.WhenAny(changed, Task.Delay(left, token));
            token.ThrowIfCancellationRequested();
        }
    }
}

/// <summary>A queue in the memory of the runner: to try the step, and for the example suite.</summary>
internal sealed class ExampleQueue(QueueAddress address) : IQueueServer
{
    private static readonly ConcurrentDictionary<string, List<QueueMessage>> All = new(StringComparer.OrdinalIgnoreCase);
    private static long _number;
    private readonly List<QueueMessage> _queue = All.GetOrAdd(address.Queue, _ => []);

    public Task<JsonObject> SendAsync(QueueMessage message, CancellationToken token)
    {
        var id = Interlocked.Increment(ref _number).ToString();
        lock (_queue) _queue.Add(new QueueMessage { Text = message.Text, Headers = message.Headers, Info = new(message.Info) { ["id"] = message.Info.GetValueOrDefault("id") is { Length: > 0 } own ? own : id }, Handle = id });
        return Task.FromResult(new JsonObject { ["id"] = id });
    }

    public async Task<QueueMessage?> TakeAsync(QueueSearch search, CancellationToken token)
    {
        while (true)
        {
            lock (_queue)
                if (_queue.Find(m => search.Accept(m.Handle!, m)) is { } found)
                {
                    if (search.Remove) _queue.Remove(found); else search.Given.Add(found.Handle!);
                    return found;
                }
            if (search.Over) return null;
            await Task.Delay(50, token);
        }
    }

    public Task<long> CountAsync(CancellationToken token) { lock (_queue) return Task.FromResult((long)_queue.Count); }
    public Task<long> ClearAsync(CancellationToken token) { lock (_queue) { long n = _queue.Count; _queue.Clear(); return Task.FromResult(n); } }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
