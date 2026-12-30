using System.Collections.Concurrent;
using System.Net.Security;
using System.Text;
using System.Text.Json.Nodes;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace LoadTestingTool.Execution;

/// <summary>RabbitMQ (AMQP 0-9-1): a queue, or an exchange (then it listens on a queue of its own that disappears with the connection).</summary>
internal sealed class RabbitQueue(QueueAddress address) : IQueueServer
{
    private readonly QueueAddress _address = address;
    private IConnection? _connection;   // to send, count and clear; a reader has its own, which may outlive this step
    private SharedReader? _reader;

    private async Task<IChannel> ChannelAsync(CreateChannelOptions? options, CancellationToken token) => await (_connection ??= await OpenAsync(_address, token)).CreateChannelAsync(options, token);

    private static async Task<IConnection> OpenAsync(QueueAddress a, CancellationToken token)
    {
        var address = System.Text.RegularExpressions.Regex.Match(a.Server, @"^(?:(?<scheme>amqps?)://)?(?<host>\[[^\]]+\]|[^:/@]+)(?::(?<port>\d+))?(?:/(?<vhost>[^/]*))?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!address.Success) throw new InvalidDataException($"'{a.Server}' is not a RabbitMQ server. Write name:port, for example mq.example.com:5672; user and password have their own fields.");
        var tls = a.Tls != "no" || address.Groups["scheme"].Value.Equals("amqps", StringComparison.OrdinalIgnoreCase);
        var host = address.Groups["host"].Value.Trim('[', ']');
        var factory = new ConnectionFactory
        {
            HostName = host, Port = address.Groups["port"].Success ? int.Parse(address.Groups["port"].Value) : tls ? 5671 : 5672,
            VirtualHost = a.VirtualHost.Length > 0 ? a.VirtualHost : address.Groups["vhost"].Value is { Length: > 0 } v ? Uri.UnescapeDataString(v) : "/",
            UserName = a.User.Length > 0 ? a.User : "guest", Password = a.User.Length > 0 ? a.Password : a.Password.Length > 0 ? a.Password : "guest",
            AutomaticRecoveryEnabled = false, RequestedConnectionTimeout = TimeSpan.FromSeconds(15), ClientProvidedName = "OmniTestEngine",
        };
        if (tls) factory.Ssl = new SslOption(host, enabled: true) { AcceptablePolicyErrors = a.Tls == "any certificate" ? SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateNotAvailable : SslPolicyErrors.None };
        try { return await factory.CreateConnectionAsync(token); }
        catch (BrokerUnreachableException ex)
        {
            var all = new List<Exception>(); for (Exception? e = ex; e is not null; e = e.InnerException) all.Add(e);
            if (all.OfType<AuthenticationFailureException>().Any()) throw new InvalidDataException($"RabbitMQ refused the sign-in of '{factory.UserName}'.{(a.User.Length == 0 ? " Without a User the step signs in as guest, which RabbitMQ only allows on its own computer." : string.Empty)}");
            if (all.OfType<OperationInterruptedException>().FirstOrDefault() is { } closed) throw new InvalidDataException($"RabbitMQ refused the connection: {Reason(closed)}");
            throw new IOException($"No RabbitMQ connection to {host}:{factory.Port}: {all[^1].Message}");
        }
        catch (OperationInterruptedException ex) { throw new InvalidDataException($"RabbitMQ refused the connection: {Reason(ex)}"); }
    }

    private static string Reason(OperationInterruptedException ex) => ex.ShutdownReason?.ReplyText ?? ex.Message;

    public async Task<JsonObject> SendAsync(QueueMessage m, CancellationToken token)
    {
        await using var channel = await ChannelAsync(new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), token);
        string? Info(string name) => m.Info.GetValueOrDefault(name) is { Length: > 0 } v ? v : null;
        var properties = new BasicProperties
        {
            Persistent = true, ContentType = Info("contentType"), CorrelationId = Info("correlationId"), ReplyTo = Info("replyTo"), Type = Info("subject"),
            MessageId = Info("id") ?? Guid.NewGuid().ToString("N"), Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
            Headers = m.Headers.ToDictionary(h => h.Key, h => (object?)h.Value),
        };
        var toExchange = _address.Exchange.Length > 0;
        var routed = true;
        try { await channel.BasicPublishAsync(_address.Exchange, toExchange ? _address.Key : _address.Queue, mandatory: true, properties, Encoding.UTF8.GetBytes(m.Text), token); }
        catch (PublishException ex) when (ex.IsReturn)
        {
            if (!toExchange) throw new InvalidDataException($"RabbitMQ has no queue '{_address.Queue}' in the virtual host '{(_address.VirtualHost.Length > 0 ? _address.VirtualHost : "/")}'.");
            routed = false;   // nobody is bound to this key: normal for an exchange, but worth knowing
        }
        catch (Exception ex) when (channel.CloseReason is { } reason && ex is not OperationCanceledException) { throw new InvalidDataException($"RabbitMQ did not take the message: {reason.ReplyText}"); }
        return new JsonObject { ["id"] = properties.MessageId, ["routed"] = routed };
    }

    /// <summary>From now on the messages of the exchange are kept for this row.</summary>
    public async Task ListenAsync(CancellationToken token)
    {
        if (_reader is not null) return;
        // a queue shares its reader between rows; every listener to an exchange has a queue of its own
        var shared = _address.Exchange.Length == 0;
        _reader = await SharedReader.JoinAsync(shared ? _address.Place : _address.Place + Guid.NewGuid(), async () => new Source(_address, await OpenAsync(_address, token)), token);
    }

    public async Task<QueueMessage?> TakeAsync(QueueSearch search, CancellationToken token)
    {
        await ListenAsync(token);
        return await _reader!.TakeAsync(search, token);
    }

    public Task<long> CountAsync(CancellationToken token) => OnQueue(async c => (long)(await c.QueueDeclarePassiveAsync(_address.Queue, token)).MessageCount, token);
    public Task<long> ClearAsync(CancellationToken token) => OnQueue(async c => (long)await c.QueuePurgeAsync(_address.Queue, token), token);

    private async Task<long> OnQueue(Func<IChannel, Task<long>> work, CancellationToken token)
    {
        await using var channel = await ChannelAsync(null, token);
        try { return await work(channel); }
        catch (OperationInterruptedException ex) { throw new InvalidDataException($"RabbitMQ: {Reason(ex)}"); }
    }

    public async ValueTask DisposeAsync()
    {
        if (_reader is not null) await _reader.LeaveAsync();
        if (_connection is not null) await _connection.DisposeAsync();
    }

    private sealed class Source(QueueAddress address, IConnection connection) : SharedReader.ISource
    {
        private const ushort MaxHeld = 5000;
        private IChannel? _channel;

        public async Task StartAsync(Action<object, QueueMessage> deliver, Action<string> broken, CancellationToken token)
        {
            _channel = await connection.CreateChannelAsync(cancellationToken: token);
            _channel.ChannelShutdownAsync += (_, e) => { if (e.Initiator != ShutdownInitiator.Application) broken($"RabbitMQ closed the connection: {e.ReplyText}"); return Task.CompletedTask; };
            try
            {
                var queue = address.Queue;
                if (address.Exchange.Length > 0)
                {
                    queue = (await _channel.QueueDeclareAsync(string.Empty, durable: false, exclusive: true, autoDelete: true, cancellationToken: token)).QueueName;
                    await _channel.QueueBindAsync(queue, address.Exchange, address.Key, cancellationToken: token);
                }
                await _channel.BasicQosAsync(0, MaxHeld, false, token);
                var consumer = new AsyncEventingBasicConsumer(_channel);
                consumer.ReceivedAsync += (_, d) => { deliver(d.DeliveryTag, Read(d)); return Task.CompletedTask; };
                await _channel.BasicConsumeAsync(queue, autoAck: false, consumer, token);
            }
            catch (OperationInterruptedException ex) { throw new InvalidDataException($"RabbitMQ: {Reason(ex)}"); }
        }

        private static QueueMessage Read(BasicDeliverEventArgs d)
        {
            var p = d.BasicProperties;
            return new QueueMessage
            {
                Text = QueueMessage.Decode(d.Body.Span), Handle = d.DeliveryTag,
                Headers = (p.Headers ?? new Dictionary<string, object?>()).ToDictionary(h => h.Key, h => h.Value is byte[] b ? Encoding.UTF8.GetString(b) : h.Value is System.Collections.IEnumerable and not string ? System.Text.Json.JsonSerializer.Serialize(Plain(h.Value)) : Convert.ToString(h.Value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty, StringComparer.OrdinalIgnoreCase),
                Info = new(StringComparer.OrdinalIgnoreCase) { ["id"] = p.MessageId ?? "", ["key"] = d.RoutingKey, ["exchange"] = d.Exchange, ["correlationId"] = p.CorrelationId ?? "", ["replyTo"] = p.ReplyTo ?? "", ["subject"] = p.Type ?? "", ["contentType"] = p.ContentType ?? "" },
            };
        }

        /// <summary>Lists and tables in a header (x-death of a dead letter) hold their texts as bytes.</summary>
        private static object? Plain(object? value) => value switch
        {
            byte[] b => Encoding.UTF8.GetString(b),
            System.Collections.IDictionary d => d.Keys.Cast<object>().ToDictionary(k => k.ToString()!, k => Plain(d[k])),
            AmqpTimestamp t => DateTimeOffset.FromUnixTimeSeconds(t.UnixTime).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
            System.Collections.IEnumerable l and not string => l.Cast<object?>().Select(Plain).ToList(),
            _ => value,
        };

        public async Task RemoveAsync(QueueMessage message, CancellationToken token) => await _channel!.BasicAckAsync((ulong)message.Handle!, false, token);

        public async ValueTask DisposeAsync()
        {
            // closing the channel puts everything that was not taken back, in its old order
            if (_channel is { IsOpen: true }) await _channel.CloseAsync();
            await connection.DisposeAsync();
        }
    }
}
