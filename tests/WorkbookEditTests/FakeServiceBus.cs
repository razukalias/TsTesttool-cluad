using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Amqp;
using Amqp.Framing;
using Amqp.Handler;
using Amqp.Listener;
using Amqp.Types;

namespace WorkbookEditTests;

/// <summary>Just enough of Azure Service Bus for its own client library: sign-in, one queue with locks, looking without taking, and renewing. It is not Service Bus: rights, sessions and topics are not there.</summary>
public sealed class FakeServiceBus : IAsyncDisposable
{
    private sealed class Item { public required Message Message; public long Number; public Guid Lock; public bool Locked; public int Deliveries; }
    private readonly ContainerHost _host;
    private readonly List<Item> _items = [];
    private long _number;
    private readonly string _queue;
    public string ConnectionString { get; }
    public int Renewals { get; private set; }
    public int MostDeliveries { get; private set; }

    public FakeServiceBus(string queue)
    {
        _queue = queue;
        var free = new TcpListener(IPAddress.Loopback, 0); free.Start(); var port = ((IPEndPoint)free.LocalEndpoint).Port; free.Stop();
        ConnectionString = $"Endpoint=sb://localhost:{port};SharedAccessKeyName=test;SharedAccessKey={{password}};UseDevelopmentEmulator=true";
        _host = new ContainerHost(new Address($"amqp://localhost:{port}"));
        _host.Listeners[0].SASL.EnableAnonymousMechanism = true;
        _host.Listeners[0].SASL.EnableMechanism("MSSBCBS", Amqp.Sasl.SaslProfile.Anonymous);
        _host.Listeners[0].HandlerFactory = _ => new LockTokens();
        _host.RegisterRequestProcessor("$cbs", new Requests(m => new Message { ApplicationProperties = new ApplicationProperties { ["status-code"] = 202, ["status-description"] = "Accepted" } }));
        _host.RegisterRequestProcessor(queue + "/$management", new Requests(Manage));
        _host.RegisterLinkProcessor(new Links(this));
        _host.Open();
    }

    public ValueTask DisposeAsync() { _host.Close(); return ValueTask.CompletedTask; }

    private Message Manage(Message request)
    {
        var body = (Map)request.Body;
        Message Answer(int code, Map map) => new(map) { ApplicationProperties = new ApplicationProperties { ["statusCode"] = code, ["statusDescription"] = "ok" } };
        switch ((string)request.ApplicationProperties["operation"])
        {
            case "com.microsoft:peek-message":
                List<Item> found;
                lock (_items) found = _items.Where(i => i.Number >= (long)body["from-sequence-number"]).OrderBy(i => i.Number).Take((int)body["message-count"]).ToList();
                if (found.Count == 0) return Answer(204, []);
                var list = new List(); foreach (var i in found) list.Add(new Map { ["message"] = Bytes(Copy(i)) });
                return Answer(200, new Map { ["messages"] = list });
            case "com.microsoft:renew-lock": Renewals++; return Answer(200, new Map { ["expirations"] = new[] { DateTime.UtcNow.AddSeconds(30) } });
            case "com.microsoft:update-disposition":   // a message given back by another receiver than the one that got it
                lock (_items) foreach (var token in (Guid[])body["lock-tokens"]) if (_items.Find(i => i.Lock == token) is { } item) item.Locked = false;
                return Answer(200, []);
            default: return Answer(501, []);
        }
    }

    private static byte[] Bytes(Message m) { var buffer = m.Encode(); var bytes = new byte[buffer.Length]; Buffer.BlockCopy(buffer.Buffer, buffer.Offset, bytes, 0, buffer.Length); return bytes; }

    private static Message Copy(Item i)
    {
        var copy = Message.Decode(i.Message.Encode());
        copy.Header = new Header { DeliveryCount = (uint)i.Deliveries };
        copy.MessageAnnotations = new MessageAnnotations { [new Symbol("x-opt-sequence-number")] = i.Number, [new Symbol("x-opt-enqueued-time")] = DateTime.UtcNow, [new Symbol("x-opt-locked-until")] = DateTime.UtcNow.AddSeconds(30) };
        return copy;
    }

    /// <summary>The tag of a delivery is its lock token: 16 bytes, where this library makes 4.</summary>
    private sealed class LockTokens : IHandler
    {
        public bool CanHandle(EventId id) => id == EventId.SendDelivery;
        public void Handle(Event e)
        {
            var delivery = (IDelivery)e.Context; var token = Guid.NewGuid();
            delivery.Tag = token.ToByteArray();
            if (delivery.UserToken is ReceiveContext { UserToken: Item item }) item.Lock = token;
        }
    }

    private sealed class Requests(Func<Message, Message> answer) : IRequestProcessor
    {
        public int Credit => 100;
        public void Process(RequestContext context) => context.Complete(answer(context.Message));
    }

    private sealed class Links(FakeServiceBus bus) : ILinkProcessor
    {
        public void Process(AttachContext context)
        {
            var name = context.Attach.Role ? ((Source)context.Attach.Source).Address : ((Target)context.Attach.Target).Address;
            if (name.TrimStart('/') != bus._queue) { context.Complete(new Error(ErrorCode.NotFound) { Description = $"The messaging entity '{name}' could not be found." }); return; }
            context.Attach.MaxMessageSize = 262144;
            if (context.Attach.Role) context.Complete(new SourceLinkEndpoint(new Out(bus, context.Attach.SndSettleMode == SenderSettleMode.Settled), context.Link), 0);
            else context.Complete(new TargetLinkEndpoint(new In(bus), context.Link), 100);
        }
    }

    private sealed class In(FakeServiceBus bus) : IMessageProcessor
    {
        public int Credit => 100;
        public void Process(MessageContext context) { lock (bus._items) bus._items.Add(new Item { Message = context.Message, Number = ++bus._number }); context.Complete(); }
    }

    private sealed class Out(FakeServiceBus bus, bool settled) : IMessageSource
    {
        public async Task<ReceiveContext> GetMessageAsync(ListenerLink link)
        {
            while (!link.IsClosed)
            {
                lock (bus._items)
                    if (bus._items.OrderBy(i => i.Number).FirstOrDefault(i => !i.Locked) is { } item)
                    {
                        if (settled) { bus._items.Remove(item); return new ReceiveContext(link, Copy(item)) { UserToken = null }; }
                        item.Locked = true; bus.MostDeliveries = Math.Max(bus.MostDeliveries, ++item.Deliveries);
                        var message = Copy(item);
                        return new ReceiveContext(link, message) { UserToken = item };
                    }
                if (link.IsDraining) return null!;   // the client stops asking and wants to hear that nothing more comes
                await Task.Delay(30);
            }
            return null!;
        }

        public void DisposeMessage(ReceiveContext receiveContext, DispositionContext dispositionContext)
        {
            lock (bus._items)
                if (receiveContext.UserToken is Item item)
                    if (dispositionContext.DeliveryState is Accepted) bus._items.Remove(item); else item.Locked = false;
            dispositionContext.Complete();
        }
    }
}
