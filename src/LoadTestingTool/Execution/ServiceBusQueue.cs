using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Azure.Messaging.ServiceBus;

namespace LoadTestingTool.Execution;

/// <summary>Azure Service Bus: a queue, or a topic with a subscription.</summary>
internal sealed class ServiceBusQueue : IQueueServer
{
    private const string DeadLetters = "/$deadletterqueue";
    private readonly QueueAddress _address;
    private readonly ServiceBusClient _client;
    private SharedReader? _reader;
    private ServiceBusReceiver? _peeker;
    private QueueSearch? _search;
    private long _next;

    public ServiceBusQueue(QueueAddress address)
    {
        _address = address;
        var server = address.Server;
        var options = new ServiceBusClientOptions { Identifier = "OmniTestEngine", RetryOptions = new ServiceBusRetryOptions { MaxRetries = 1, TryTimeout = TimeSpan.FromSeconds(20) } };
        if (server.Length == 0) throw new InvalidDataException("The step has no server: give the connection string of the namespace, or its name (shop.servicebus.windows.net).");
        try
        {
            if (server.Contains("Endpoint=", StringComparison.OrdinalIgnoreCase))
            {
                if (server.Contains(SqlConnectionStrings.PasswordMarker, StringComparison.Ordinal))
                    server = address.Password.Length > 0 ? server.Replace(SqlConnectionStrings.PasswordMarker, address.Password, StringComparison.Ordinal) : throw new InvalidDataException("The connection string uses {password} but the step has no password. Press Set password… in the step settings.");
                _client = new ServiceBusClient(server, options);
                return;
            }
            var host = server.Replace("sb://", string.Empty, StringComparison.OrdinalIgnoreCase).Trim('/');
            if (!host.Contains('.')) host += ".servicebus.windows.net";
            _client = address.User.Length > 0 ? new ServiceBusClient($"Endpoint=sb://{host}/;SharedAccessKeyName={address.User};SharedAccessKey={address.Password}", options)
                : new ServiceBusClient(host, new Azure.Identity.DefaultAzureCredential(), options);   // the Azure sign-in of this computer (az login, Visual Studio) or of the pipeline
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException) { throw new InvalidDataException($"The Service Bus address cannot be used: {ex.Message}"); }
    }

    private static string? None(string text) => text.Length > 0 ? text : null;

    private Exception Explain(Exception ex) => ex switch
    {
        ServiceBusException { Reason: ServiceBusFailureReason.MessagingEntityNotFound } => new InvalidDataException($"Service Bus has no '{_address.Shown}'."),
        ServiceBusException { Reason: ServiceBusFailureReason.ServiceCommunicationProblem or ServiceBusFailureReason.ServiceTimeout } s => new IOException($"No Service Bus connection to {_client.FullyQualifiedNamespace}: {First(s.InnerException?.Message ?? s.Message)}"),
        ServiceBusException { Reason: ServiceBusFailureReason.SessionCannotBeLocked } => new InvalidDataException($"The session '{_address.Session}' is in use by another program."),
        TimeoutException => new IOException($"Service Bus ({_client.FullyQualifiedNamespace}) did not answer in time."),
        UnauthorizedAccessException => new InvalidDataException($"Service Bus refused the sign-in: {First(ex.Message)}"),
        Azure.Identity.AuthenticationFailedException => new InvalidDataException($"No Azure sign-in on this computer. Give a connection string, or a User (the name of the key) and its key as password; or sign in with az login. ({First(ex.Message)})"),
        ServiceBusException s => new InvalidDataException($"Service Bus: {First(s.Message)}"),
        InvalidOperationException when ex.Message.Contains("session", StringComparison.OrdinalIgnoreCase) => new InvalidDataException($"'{_address.Shown}' has sessions: give the Session."),
        _ => ex,
    };

    private static string First(string text) => text.Split('\n')[0].Trim();

    private async Task<T> Try<T>(Func<Task<T>> work)
    {
        try { return await work(); }
        catch (Exception ex) when (ex is ServiceBusException or TimeoutException or UnauthorizedAccessException or InvalidOperationException or Azure.Identity.AuthenticationFailedException && ex is not InvalidDataException) { throw Explain(ex); }
    }

    public Task<JsonObject> SendAsync(QueueMessage m, CancellationToken token) => Try(async () =>
    {
        string? Info(string name) => m.Info.GetValueOrDefault(name) is { Length: > 0 } v ? v : null;
        var message = new ServiceBusMessage(m.Text) { MessageId = Info("id") ?? Guid.NewGuid().ToString("N") };
        if (Info("contentType") is { } type) message.ContentType = type;
        if (Info("correlationId") is { } correlation) message.CorrelationId = correlation;
        if (Info("replyTo") is { } reply) message.ReplyTo = reply;
        if (Info("subject") is { } subject) message.Subject = subject;
        if (_address.Session.Length > 0) message.SessionId = _address.Session;
        foreach (var (name, value) in m.Headers) message.ApplicationProperties[name] = value;
        await using var sender = _client.CreateSender(_address.Queue);
        await sender.SendMessageAsync(message, token);
        return new JsonObject { ["id"] = message.MessageId };
    });

    private async Task<ServiceBusReceiver> ReceiverAsync(ServiceBusReceiveMode mode, CancellationToken token)
    {
        var queue = _address.Queue; var subscription = _address.Subscription;
        // the dead letters of a queue or subscription: its name with /$deadletterqueue
        var dead = (subscription.Length > 0 ? subscription : queue).EndsWith(DeadLetters, StringComparison.OrdinalIgnoreCase);
        if (dead) if (subscription.Length > 0) subscription = subscription[..^DeadLetters.Length]; else queue = queue[..^DeadLetters.Length];
        if (_address.Session.Length > 0 && !dead)
        {
            var session = new ServiceBusSessionReceiverOptions { ReceiveMode = mode };
            return subscription.Length > 0 ? await _client.AcceptSessionAsync(queue, subscription, _address.Session, session, token) : await _client.AcceptSessionAsync(queue, _address.Session, session, token);
        }
        var options = new ServiceBusReceiverOptions { ReceiveMode = mode, SubQueue = dead ? SubQueue.DeadLetter : SubQueue.None };
        return subscription.Length > 0 ? _client.CreateReceiver(queue, subscription, options) : _client.CreateReceiver(queue, options);
    }

    public Task<QueueMessage?> TakeAsync(QueueSearch search, CancellationToken token) => Try(async () =>
    {
        if (!search.Remove) return await PeekAsync(search, token);
        _reader ??= await SharedReader.JoinAsync(_address.Place, () => Task.FromResult<SharedReader.ISource>(new Source(this)), token);
        return await _reader.TakeAsync(search, token);
    });

    /// <summary>Looks without touching: nothing is locked and nothing counts as a delivery.</summary>
    private async Task<QueueMessage?> PeekAsync(QueueSearch search, CancellationToken token)
    {
        _peeker ??= await ReceiverAsync(ServiceBusReceiveMode.PeekLock, token);
        if (!ReferenceEquals(_search, search)) { _search = search; _next = 0; }
        while (true)
        {
            var batch = await _peeker.PeekMessagesAsync(100, _next, token);
            foreach (var one in batch)
            {
                _next = one.SequenceNumber + 1;
                if (one.State != ServiceBusMessageState.Active) continue;
                var message = Read(one);
                if (search.Accept(one.SequenceNumber, message)) { search.Given.Add(one.SequenceNumber); return message; }
            }
            if (batch.Count > 0) continue;
            if (search.Over) return null;
            await Task.Delay(500, token);
        }
    }

    public Task<long> CountAsync(CancellationToken token) => Try(async () =>
    {
        await using var receiver = await ReceiverAsync(ServiceBusReceiveMode.PeekLock, token);
        long count = 0, next = 0;
        while (await receiver.PeekMessagesAsync(250, next, token) is { Count: > 0 } batch) { count += batch.Count(m => m.State == ServiceBusMessageState.Active); next = batch[^1].SequenceNumber + 1; }
        return count;
    });

    public Task<long> ClearAsync(CancellationToken token) => Try(async () =>
    {
        await using var receiver = await ReceiverAsync(ServiceBusReceiveMode.ReceiveAndDelete, token);
        long count = 0;
        while (await receiver.ReceiveMessagesAsync(250, TimeSpan.FromSeconds(2), token) is { Count: > 0 } batch) count += batch.Count;
        return count;
    });

    private static QueueMessage Read(ServiceBusReceivedMessage m) => new()
    {
        Text = Body(m), Handle = m,
        Headers = m.ApplicationProperties.ToDictionary(p => p.Key, p => Convert.ToString(p.Value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty, StringComparer.OrdinalIgnoreCase),
        Info = new(StringComparer.OrdinalIgnoreCase) { ["id"] = m.MessageId ?? "", ["correlationId"] = m.CorrelationId ?? "", ["replyTo"] = m.ReplyTo ?? "", ["subject"] = m.Subject ?? "", ["contentType"] = m.ContentType ?? "", ["session"] = m.SessionId ?? "", ["deliveryCount"] = m.DeliveryCount.ToString(), ["deadLetterReason"] = m.DeadLetterReason ?? "" },
    };

    private static string Body(ServiceBusReceivedMessage m)
    {
        try { return QueueMessage.Decode(m.Body.ToMemory().Span); }
        catch (NotSupportedException)   // some senders put a text or a list in the message, not bytes
        {
            var body = m.GetRawAmqpMessage().Body;
            return body.TryGetValue(out var value) ? value?.ToString() ?? string.Empty : body.TryGetSequence(out var list) ? System.Text.Json.JsonSerializer.Serialize(list) : string.Empty;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_reader is not null) await _reader.LeaveAsync();
        await _client.DisposeAsync();
    }

    /// <summary>Holds the messages locked while steps wait, and gives them back afterwards. It has a client of its own: it may outlive the step that opened it.</summary>
    private sealed class Source(ServiceBusQueue owner) : SharedReader.ISource
    {
        private readonly ServiceBusQueue _own = new(owner._address);
        private readonly CancellationTokenSource _stop = new();
        private readonly ConcurrentDictionary<long, ServiceBusReceivedMessage> _held = new();
        private ServiceBusReceiver? _receiver;
        private Task _work = Task.CompletedTask;

        public async Task StartAsync(Action<object, QueueMessage> deliver, Action<string> broken, CancellationToken token)
        {
            _receiver = await _own.ReceiverAsync(ServiceBusReceiveMode.PeekLock, token);
            await _receiver.PeekMessageAsync(0, token);   // a wrong name or key is said at once, not after the whole wait
            _work = Task.WhenAll(ReceiveAsync(deliver, broken), RenewAsync());
        }

        private async Task ReceiveAsync(Action<object, QueueMessage> deliver, Action<string> broken)
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                    foreach (var m in await _receiver!.ReceiveMessagesAsync(100, TimeSpan.FromSeconds(1))) { _held[m.SequenceNumber] = m; deliver(m.SequenceNumber, Read(m)); }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { broken(_own.Explain(ex).Message); }
        }

        private async Task RenewAsync()
        {
            try
            {
                while (true)
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), _stop.Token);
                    if (_receiver is ServiceBusSessionReceiver session) { await session.RenewSessionLockAsync(_stop.Token); continue; }
                    foreach (var m in _held.Values.Where(m => m.LockedUntil < DateTimeOffset.UtcNow.AddSeconds(25)))
                        try { await _receiver!.RenewMessageLockAsync(m, _stop.Token); } catch (ServiceBusException) { /* gone: it goes back by itself */ }
                }
            }
            catch (OperationCanceledException) { }
            catch (ServiceBusException) { }
        }

        public async Task RemoveAsync(QueueMessage message, CancellationToken token)
        {
            var m = (ServiceBusReceivedMessage)message.Handle!;
            _held.TryRemove(m.SequenceNumber, out _);
            await _receiver!.CompleteMessageAsync(m, token);
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _work;
            // The receiver closes first, and another one gives the messages back: as long as this one is open the server may send it more,
            // and a message given back would come here once more and count as another delivery. Only a session gives back what it holds itself.
            var back = _receiver;
            if (_receiver is { } mine and not ServiceBusSessionReceiver && !_held.IsEmpty)
            {
                await mine.DisposeAsync();
                back = await _own.ReceiverAsync(ServiceBusReceiveMode.PeekLock, CancellationToken.None);
            }
            await Task.WhenAll(_held.Values.Select(async m => { try { await back!.AbandonMessageAsync(m); } catch (ServiceBusException) { /* its lock ends by itself */ } }));
            if (back is not null) await back.DisposeAsync();
            await _own.DisposeAsync();
            _stop.Dispose();
        }
    }
}
