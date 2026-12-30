using System.Text;
using System.Text.Json.Nodes;
using Confluent.Kafka;

namespace LoadTestingTool.Execution;

/// <summary>Kafka: a topic. Nothing is ever taken off a topic; the step reads it without a consumer group, so the programs that use the topic notice nothing.</summary>
internal sealed class KafkaQueue(QueueAddress address, DateTimeOffset from) : IQueueServer
{
    private IConsumer<byte[], byte[]>? _consumer;
    private List<TopicPartitionOffset>? _start;
    private QueueSearch? _search;
    private readonly HashSet<int> _atEnd = [];
    private string _lastError = string.Empty;

    private T Common<T>(T config) where T : ClientConfig
    {
        if (address.Server.Length == 0) throw new InvalidDataException("The step has no server: give Server, for example kafka.example.com:9092.");
        config.BootstrapServers = address.Server;
        config.ClientId = "OmniTestEngine";
        config.SocketConnectionSetupTimeoutMs = 10000;
        config.AllowAutoCreateTopics = false;
        var tls = address.Tls != "no";
        if (address.User.Length > 0)
        {
            config.SaslMechanism = address.SignIn switch { "SCRAM-SHA-256" => SaslMechanism.ScramSha256, "SCRAM-SHA-512" => SaslMechanism.ScramSha512, _ => SaslMechanism.Plain };
            config.SaslUsername = address.User; config.SaslPassword = address.Password;
            config.SecurityProtocol = tls ? SecurityProtocol.SaslSsl : SecurityProtocol.SaslPlaintext;
        }
        else config.SecurityProtocol = tls ? SecurityProtocol.Ssl : SecurityProtocol.Plaintext;
        if (address.Tls == "any certificate") { config.EnableSslCertificateVerification = false; config.SslEndpointIdentificationAlgorithm = SslEndpointIdentificationAlgorithm.None; }
        return config;
    }

    // the brokers that cannot be reached say why; "all brokers are down" says nothing
    private void Remember(Error error) { if (_lastError.Length == 0 || error.Code != ErrorCode.Local_AllBrokersDown) _lastError = error.Reason; }

    private Exception Explain(KafkaException ex) => ex.Error.Code switch
    {
        ErrorCode.UnknownTopicOrPart or ErrorCode.Local_UnknownTopic or ErrorCode.Local_UnknownPartition => new InvalidDataException($"Kafka has no topic '{address.Queue}'."),
        ErrorCode.TopicAuthorizationFailed => new InvalidDataException($"The user '{address.User}' has no right to the topic '{address.Queue}'."),
        _ when _lastError.Contains("authentication", StringComparison.OrdinalIgnoreCase) => new InvalidDataException($"Kafka refused the sign-in of '{address.User}': {_lastError}"),
        ErrorCode.Local_Transport or ErrorCode.Local_AllBrokersDown or ErrorCode.Local_MsgTimedOut or ErrorCode.Local_TimedOut or ErrorCode.Local_Resolve => new IOException($"No Kafka connection to {address.Server}: {(_lastError.Length > 0 ? _lastError : ex.Error.Reason)}"),
        _ => new InvalidDataException($"Kafka: {ex.Error.Reason}"),
    };

    public async Task<JsonObject> SendAsync(QueueMessage m, CancellationToken token)
    {
        using var producer = new ProducerBuilder<byte[]?, byte[]>(Common(new ProducerConfig { MessageTimeoutMs = 15000, Acks = Acks.All })).SetErrorHandler((_, e) => Remember(e)).Build();
        var headers = new Headers();
        foreach (var (name, value) in m.Headers) headers.Add(name, Encoding.UTF8.GetBytes(value));
        foreach (var (name, header) in new[] { ("contentType", "content-type"), ("correlationId", "correlation-id") })
            if (m.Info.GetValueOrDefault(name) is { Length: > 0 } value && !m.Headers.ContainsKey(header)) headers.Add(header, Encoding.UTF8.GetBytes(value));
        try
        {
            await Task.Run(() => { using var admin = new DependentAdminClientBuilder(producer.Handle).Build(); Check(admin); }, token);   // else a wrong name is only a time-out
            var done = await producer.ProduceAsync(address.Queue, new Message<byte[]?, byte[]> { Key = address.Key.Length > 0 ? Encoding.UTF8.GetBytes(address.Key) : null, Value = Encoding.UTF8.GetBytes(m.Text), Headers = headers }, token);
            return new JsonObject { ["partition"] = done.Partition.Value, ["offset"] = done.Offset.Value };
        }
        catch (KafkaException ex) { throw Explain(ex); }
    }

    /// <summary>Opens the reader and remembers the end of the topic (listen), or the place that belongs to the start of the data row.</summary>
    public Task OpenAsync(bool atEnd, CancellationToken token) => _start is not null ? Task.CompletedTask : Task.Run(() =>
    {
        try
        {
            var partitions = Partitions();
            var ends = partitions.Select(p => new TopicPartitionOffset(p, _consumer!.QueryWatermarkOffsets(p, TimeSpan.FromSeconds(15)).High)).ToList();
            if (atEnd) _start = ends;
            else if (from == DateTimeOffset.MinValue) _start = partitions.Select(p => new TopicPartitionOffset(p, Offset.Beginning)).ToList();
            else
            {
                var times = _consumer!.OffsetsForTimes(partitions.Select(p => new TopicPartitionTimestamp(p, new Timestamp(from))), TimeSpan.FromSeconds(15));
                _start = times.Select(t => t.Offset == Offset.End ? ends.First(e => e.Partition == t.Partition) : t).ToList();
            }
        }
        catch (KafkaException ex) { throw Explain(ex); }
    }, token);

    private List<TopicPartition> Partitions()
    {
        _consumer ??= new ConsumerBuilder<byte[], byte[]>(Common(new ConsumerConfig { GroupId = "omnitestengine-" + Guid.NewGuid().ToString("N"), EnableAutoCommit = false, EnableAutoOffsetStore = false, AutoOffsetReset = AutoOffsetReset.Earliest, EnablePartitionEof = true })).SetErrorHandler((_, e) => Remember(e)).Build();
        using var admin = new DependentAdminClientBuilder(_consumer.Handle).Build();
        return Check(admin).Partitions.Select(p => new TopicPartition(address.Queue, p.PartitionId)).ToList();
    }

    /// <summary>The topic, or why it cannot be used.</summary>
    private TopicMetadata Check(IAdminClient admin)
    {
        var topic = admin.GetMetadata(address.Queue, TimeSpan.FromSeconds(15)).Topics.FirstOrDefault(t => t.Topic == address.Queue);
        return topic is { Error.IsError: false, Partitions.Count: > 0 } ? topic : throw new KafkaException(topic?.Error is { IsError: true } e ? e : new Error(ErrorCode.UnknownTopicOrPart));
    }

    public async Task<QueueMessage?> TakeAsync(QueueSearch search, CancellationToken token)
    {
        await OpenAsync(false, token);
        return await Task.Run(() =>
        {
            try
            {
                if (!ReferenceEquals(_search, search)) { _consumer!.Assign(_start!); _atEnd.Clear(); _search = search; }   // a new step reads from the start again
                var latest = DateTimeOffset.UtcNow.AddSeconds(15);
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    // what is there already is always read to its end, also with a wait of 0
                    if (search.Over && (_atEnd.Count == _start!.Count || DateTimeOffset.UtcNow > latest && DateTimeOffset.UtcNow > search.Deadline.AddSeconds(15))) return null;
                    var next = _consumer!.Consume(TimeSpan.FromMilliseconds(200));
                    if (next is null) continue;
                    if (next.IsPartitionEOF) { _atEnd.Add(next.Partition.Value); continue; }
                    _atEnd.Remove(next.Partition.Value);
                    var message = Read(next);
                    if (search.Accept(message.Handle!, message)) return message;
                }
            }
            catch (KafkaException ex) { throw Explain(ex); }
        }, token);
    }

    private static QueueMessage Read(ConsumeResult<byte[], byte[]> r)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in r.Message.Headers) headers[h.Key] = Encoding.UTF8.GetString(h.GetValueBytes() ?? []);
        return new QueueMessage
        {
            Text = QueueMessage.Decode(r.Message.Value ?? []), Headers = headers, Handle = r.TopicPartitionOffset.ToString(),
            Info = new(StringComparer.OrdinalIgnoreCase) { ["key"] = Encoding.UTF8.GetString(r.Message.Key ?? []), ["partition"] = r.Partition.Value.ToString(), ["offset"] = r.Offset.Value.ToString(), ["time"] = r.Message.Timestamp.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'") },
        };
    }

    public Task<long> CountAsync(CancellationToken token) => Task.Run(() =>
    {
        try { return Partitions().Select(p => _consumer!.QueryWatermarkOffsets(p, TimeSpan.FromSeconds(15))).Sum(w => w.High.Value - w.Low.Value); }
        catch (KafkaException ex) { throw Explain(ex); }
    }, token);

    public Task<long> ClearAsync(CancellationToken token) => throw new InvalidDataException("A Kafka topic cannot be cleared by a step, and need not be: a wait step only reads the messages since the data row started.");

    public async ValueTask DisposeAsync()
    {
        if (_consumer is { } consumer) await Task.Run(() => { consumer.Close(); consumer.Dispose(); });
    }
}
