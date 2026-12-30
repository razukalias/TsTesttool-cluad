using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;
using MSMQ.Messaging;

namespace LoadTestingTool.Execution;

/// <summary>MSMQ, the message queue of Windows. It is used with the Windows rights of the runner.</summary>
[SupportedOSPlatform("windows")]
internal sealed class MsmqQueue : IQueueServer
{
    private readonly QueueAddress _address;
    private readonly string _transactional;
    private readonly MessageQueue _queue;

    public MsmqQueue(QueueAddress address, string transactional) { _address = address; _transactional = transactional; _queue = new MessageQueue(PathOf(address.Server, address.Queue)); }

    /// <summary>orders is the private queue orders; another computer is reached directly, without the directory service.</summary>
    internal static string PathOf(string server, string queue)
    {
        if (queue.StartsWith("FormatName:", StringComparison.OrdinalIgnoreCase) || queue.StartsWith(@".\", StringComparison.Ordinal)) return queue;
        var name = queue.Contains('\\') ? queue.TrimStart('\\') : @"private$\" + queue;
        var here = server.Length == 0 || server == "." || server.Equals("localhost", StringComparison.OrdinalIgnoreCase) || server.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);
        return here ? @".\" + name : $@"FormatName:DIRECT=OS:{server}\{name}";
    }

    private async Task<T> Try<T>(Func<T> work, CancellationToken token)
    {
        try { return await Task.Run(work, token); }
        catch (MessageQueueException ex)
        {
            throw new InvalidDataException(ex.MessageQueueErrorCode switch
            {
                MessageQueueErrorCode.QueueNotFound => $"MSMQ has no queue '{_queue.Path}'.",
                MessageQueueErrorCode.AccessDenied => $"You have no right to the queue '{_queue.Path}' (the runner uses your Windows user).",
                MessageQueueErrorCode.ServiceNotAvailable => "Message Queuing (MSMQ) is not running on this computer. Turn it on in Windows features.",
                _ => $"MSMQ: {ex.Message}",
            });
        }
        catch (InvalidOperationException ex) { throw new InvalidDataException($"MSMQ: {ex.Message}"); }   // Message Queuing is not installed
    }

    public Task<JsonObject> SendAsync(QueueMessage m, CancellationToken token) => Try(() =>
    {
        bool single;
        if (_transactional == "auto")
            try { single = _queue.Transactional; }
            catch (Exception ex) when (ex is MessageQueueException or InvalidOperationException) { throw new InvalidDataException("Windows cannot say whether a queue on another computer is transactional. Set Transactional to yes or no: with the wrong one MSMQ throws the message away without a word."); }
        else single = _transactional == "yes";
        using var message = new Message { BodyStream = new MemoryStream(Encoding.UTF8.GetBytes(m.Text)), Label = m.Info.GetValueOrDefault("subject") ?? string.Empty, Recoverable = true };
        _queue.Send(message, single ? MessageQueueTransactionType.Single : MessageQueueTransactionType.None);
        return new JsonObject { ["id"] = message.Id, ["transactional"] = single };
    }, token);

    public async Task<QueueMessage?> TakeAsync(QueueSearch search, CancellationToken token)
    {
        while (true)
        {
            var found = await Try(() =>
            {
                _queue.MessageReadPropertyFilter = new MessagePropertyFilter { Id = true, Body = true, Label = true, CorrelationId = true, SentTime = true };
                using var all = _queue.GetMessageEnumerator2();
                while (all.MoveNext(TimeSpan.Zero))
                {
                    using var current = all.Current!;
                    var message = Read(current);
                    if (!search.Accept(current.Id, message)) continue;
                    if (!search.Remove) { search.Given.Add(current.Id); return message; }
                    try { using var taken = _queue.ReceiveById(current.Id); return message; }
                    catch (InvalidOperationException) { return null; }   // somebody else was faster
                }
                return null;
            }, token);
            if (found is not null || search.Over) return found;
            await Task.Delay(300, token);
        }
    }

    private static QueueMessage Read(Message m)
    {
        using var memory = new MemoryStream(); m.BodyStream.CopyTo(memory);
        return new QueueMessage { Text = TextOf(memory.ToArray(), m.BodyType), Info = new(StringComparer.OrdinalIgnoreCase) { ["id"] = m.Id, ["subject"] = m.Label ?? "", ["correlationId"] = m.CorrelationId ?? "", ["time"] = m.SentTime.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'") } };
    }

    /// <summary>Body type 8 is the text of a VB or C++ program (UTF-16), also seen without its type.</summary>
    internal static string TextOf(byte[] body, int type) => type == 8 || body.Length >= 4 && body[1] == 0 && body[3] == 0 && body[0] != 0xFF ? Encoding.Unicode.GetString(body).TrimEnd('\0') : QueueMessage.Decode(body);

    public Task<long> CountAsync(CancellationToken token) => Try(Count, token);
    private long Count()
    {
        _queue.MessageReadPropertyFilter = new MessagePropertyFilter { Id = true };
        long count = 0; using var all = _queue.GetMessageEnumerator2();
        while (all.MoveNext(TimeSpan.Zero)) count++;
        return count;
    }
    public Task<long> ClearAsync(CancellationToken token) => Try(() => { var count = Count(); _queue.Purge(); return count; }, token);
    public ValueTask DisposeAsync() { _queue.Dispose(); return ValueTask.CompletedTask; }
}
