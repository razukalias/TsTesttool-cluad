using System.Text.Json;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Microsoft.Extensions.Configuration;
using RabbitMQ.Client;
using Xunit;

namespace WorkbookEditTests;

/// <summary>
/// The Queue step. The example queue always, Service Bus against <see cref="FakeServiceBus"/>; RabbitMQ when OTE_TEST_RABBIT has its address (guest) and Kafka when OTE_TEST_KAFKA has one.
/// </summary>
public class QueueStepTests
{
    private static readonly string Rabbit = Environment.GetEnvironmentVariable("OTE_TEST_RABBIT") ?? "", Kafka = Environment.GetEnvironmentVariable("OTE_TEST_KAFKA") ?? "";

    public static TheoryData<string> Servers()
    {
        var data = new TheoryData<string> { "Example", "Service Bus" };
        if (Rabbit.Length > 0) data.Add("RabbitMQ");
        if (Kafka.Length > 0) data.Add("Kafka");
        return data;
    }

    private static async Task<StepResult> Run(Dictionary<string, object> place, object config, string template = "", LoadTestingTool.Domain.ExecutionContext? row = null)
    {
        var all = place.ToDictionary(p => p.Key, p => (object?)p.Value);
        foreach (var p in JsonSerializer.SerializeToElement(config).EnumerateObject()) all[p.Name] = p.Value;
        return await new QueueStepExecutor().ExecuteAsync(new StepExecutionRequest { Step = new RequestStep { StepName = "Get", StepType = StepType.Queue, StepConfig = JsonSerializer.Serialize(all) }, Context = row ?? new(), WorkspaceRoot = "/tmp", TemplateText = template, CancellationToken = CancellationToken.None });
    }
    private static JsonElement Json(StepResult r) { Assert.True(r.Succeeded, r.ErrorMessage); return JsonDocument.Parse(r.ResponseText).RootElement; }

    private static async Task<(Dictionary<string, object> Place, IAsyncDisposable? Server)> Make(string kind)
    {
        var name = "t" + Guid.NewGuid().ToString("N")[..8];
        var place = new Dictionary<string, object> { ["Kind"] = kind, ["Queue"] = name, ["WaitSeconds"] = 10 };
        switch (kind)
        {
            case "RabbitMQ":
                place["Server"] = Rabbit;
                await using (var c = await new ConnectionFactory { Uri = new Uri("amqp://" + Rabbit) }.CreateConnectionAsync())
                await using (var channel = await c.CreateChannelAsync()) await channel.QueueDeclareAsync(name, true, false, false, new Dictionary<string, object?> { ["x-queue-type"] = "quorum", ["x-delivery-limit"] = 20 });
                break;
            case "Kafka":
                place["Server"] = Kafka;
                using (var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = Kafka }).Build()) await admin.CreateTopicsAsync([new TopicSpecification { Name = name, NumPartitions = 3, ReplicationFactor = 1 }]);
                break;
            case "Service Bus":
                var bus = new FakeServiceBus(name);
                place["Server"] = bus.ConnectionString; place["Password"] = "c2VjcmV0";
                return (place, bus);
        }
        return (place, null);
    }

    [Theory]
    [MemberData(nameof(Servers))]
    public async Task Every_kind_sends_and_finds_its_own_message(string kind)
    {
        var (q, server) = await Make(kind);
        await using var _ = server;
        var row = new LoadTestingTool.Domain.ExecutionContext(); row.Set("order", "17");
        foreach (var n in (int[])[16, 17, 18])
            Assert.True(Json(await Run(q, new { Action = "send", Key = "k" + n, Properties = new { tenant = "T" + n }, CorrelationId = "c" + n }, $"{{\"order\":{{\"id\":{n},\"name\":\"Åsa\"}}}}", row)).GetProperty("sent").GetBoolean());
        Assert.Equal(3, Json(await Run(q, new { Action = "count" })).GetProperty("count").GetInt32());

        var looked = Json(await Run(q, new { Match = new Dictionary<string, object> { ["order.id"] = "_order_" }, Remove = "no" }, row: row));   // looks, takes nothing
        Assert.Equal("Åsa", looked.GetProperty("body").GetProperty("order").GetProperty("name").GetString());
        var got = Json(await Run(q, new { Match = new Dictionary<string, object> { ["order.id"] = "_order_", ["headers.tenant"] = "T17" }, WaitSeconds = 0 }, row: row));
        Assert.Equal(17, got.GetProperty("body").GetProperty("order").GetProperty("id").GetInt32());
        Assert.Equal("T17", got.GetProperty("headers").GetProperty("tenant").GetString());
        if (kind == "Kafka") Assert.Equal("k17", got.GetProperty("key").GetString()); else Assert.Equal("c17", got.GetProperty("correlationId").GetString());

        // it is taken: this row does not get it again, and the others are still there
        var gone = await Run(q, new { Match = new Dictionary<string, object> { ["order.id"] = 17 }, WaitSeconds = 1 }, row: row);
        Assert.False(gone.Succeeded); Assert.Contains("within 1 s. 2 other message(s) are there", gone.ErrorMessage);
        if (kind != "Kafka") Assert.Equal(2, Json(await Run(q, new { Action = "count" })).GetProperty("count").GetInt32());

        var both = Json(await Run(q, new { Contains = "åsa", Messages = 2 }, row: row));
        Assert.Equal(["16", "18"], both.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("body").GetProperty("order").GetProperty("id").ToString()).Order());
        Assert.Equal(0, Json(await Run(q, new { Expect = "no message", WaitSeconds = 1 }, row: row)).GetProperty("count").GetInt32());

        var late = Task.Run(async () => { await Task.Delay(1500); return await Run(q, new { Action = "send", Message = "plain _order_" }, row: row); });
        Assert.Equal("plain 17", Json(await Run(q, new { }, row: row)).GetProperty("body").GetString());
        Json(await late);
        Json(await Run(q, new { Action = "send" }, "again"));
        Assert.Contains("none was expected: again", (await Run(q, new { Expect = "no message", WaitSeconds = 1 }, row: row)).ErrorMessage);
        if (kind == "Kafka") { Assert.Contains("cannot be cleared", (await Run(q, new { Action = "clear" })).ErrorMessage); return; }
        Assert.Equal(1, Json(await Run(q, new { Action = "clear" })).GetProperty("cleared").GetInt32());
        Assert.Equal(0, Json(await Run(q, new { Action = "count" })).GetProperty("count").GetInt32());
    }

    [Theory]
    [MemberData(nameof(Servers))]
    public async Task Rows_that_run_at_the_same_time_each_get_their_own(string kind)
    {
        var (q, server) = await Make(kind);
        await using var _ = server;
        var rows = Enumerable.Range(0, 30).Select(n => { var row = new LoadTestingTool.Domain.ExecutionContext(); row.Set("n", n.ToString()); return (n, row); }).ToList();
        var waits = rows.Select(r => Task.Run(() => Run(q, new { Match = new { n = "_n_" }, WaitSeconds = 40 }, row: r.row))).ToList();
        await Task.WhenAll(rows.AsEnumerable().Reverse().Select(r => Task.Run(async () => Json(await Run(q, new { Action = "send" }, $"{{\"n\":{r.n}}}")))));
        var all = await Task.WhenAll(waits);
        for (var n = 0; n < all.Length; n++) Assert.Equal(n, Json(all[n]).GetProperty("body").GetProperty("n").GetInt32());
        if (kind != "Kafka") Assert.Equal(0, Json(await Run(q, new { Action = "count" })).GetProperty("count").GetInt32());
    }

    [Theory]
    [MemberData(nameof(Servers))]
    public async Task What_is_wrong_is_said_in_words(string kind)
    {
        var (q, server) = await Make(kind);
        await using var _ = server;
        Assert.Contains("nothing to send", (await Run(q, new { Action = "send" })).ErrorMessage);
        Assert.Contains("Unknown Action 'fetch'", (await Run(q, new { Action = "fetch" })).ErrorMessage);
        if (kind == "Example") return;
        foreach (var action in (string[])["wait", "send", "count"])
        {
            var missing = await Run(q, new { Queue = "nosuch", Action = action }, "x");
            Assert.False(missing.Succeeded); Assert.True(missing.ErrorMessage!.Contains("nosuch"), $"{action}: {missing.ErrorMessage}");
        }
        var nobody = await Run(q, new { Server = kind == "Service Bus" ? "Endpoint=sb://localhost:1;SharedAccessKeyName=a;SharedAccessKey=b;UseDevelopmentEmulator=true" : "127.0.0.1:1" });
        Assert.True(nobody.ErrorMessage!.Contains($"No {kind} connection to"), nobody.ErrorMessage);
        if (kind == "RabbitMQ") Assert.Contains("refused the sign-in of 'eva'", (await Run(q, new { User = "eva", Password = "x" })).ErrorMessage);
        if (kind == "RabbitMQ") Assert.Contains("vhost", (await Run(q, new { VirtualHost = "none" })).ErrorMessage);
    }

    [Fact]
    public async Task An_exchange_is_listened_to_and_other_messages_go_back_to_their_queue()
    {
        if (Rabbit.Length == 0) return;
        var row = new LoadTestingTool.Domain.ExecutionContext();
        var x = new Dictionary<string, object> { ["Kind"] = "RabbitMQ", ["Server"] = "amqp://" + Rabbit, ["Exchange"] = "amq.topic", ["WaitSeconds"] = 2 };
        Assert.False(Json(await Run(x, new { Action = "send", Key = "shop.none" }, "x")).GetProperty("routed").GetBoolean());
        var lost = await Run(x, new { Key = "shop.*.created" }); Assert.Contains("action listen before", lost.ErrorMessage);
        Json(await Run(x, new { Action = "listen", Key = "shop.*.created" }, row: row));
        Assert.True(Json(await Run(x, new { Action = "send", Key = "shop.order.created" }, "<Order xmlns=\"u:x\"><Id>5</Id><Line n=\"1\"/><Line n=\"2\"/></Order>")).GetProperty("routed").GetBoolean());
        await Task.Delay(300);
        var got = Json(await Run(x, new { Key = "shop.*.created", Match = new Dictionary<string, object> { ["Order.Id"] = 5, ["key"] = "shop.order.created" } }, row: row));
        Assert.Equal("2", got.GetProperty("body").GetProperty("Order").GetProperty("Line")[1].GetProperty("@n").GetString());
        await QueueRows.CloseAsync(row);
        Assert.False(Json(await Run(x, new { Action = "send", Key = "shop.order.created" }, "x")).GetProperty("routed").GetBoolean());   // the listener is gone with the row
        Assert.Contains("no exchange 'nosuch'", (await Run(x, new { Action = "listen", Exchange = "nosuch" })).ErrorMessage);
        Assert.Contains("no exchange 'nosuch'", (await Run(x, new { Action = "send", Exchange = "nosuch" }, "x")).ErrorMessage);
    }

    [Fact]
    public async Task Service_bus_holds_the_messages_of_others_only_once_and_keeps_their_locks()
    {
        var (q, server) = await Make("Service Bus");
        await using var _ = server;
        Json(await Run(q, new { Action = "send" }, "somebody else's"));
        var row = new LoadTestingTool.Domain.ExecutionContext();
        var waiting = Task.Run(() => Run(q, new { Contains = "mine", WaitSeconds = 30 }, row: row));
        await Task.Delay(12000);   // the locks are renewed after 10 s
        Json(await Run(q, new { Action = "send" }, "mine"));
        Json(await waiting);
        Assert.Equal(1, ((FakeServiceBus)server!).MostDeliveries); Assert.True(((FakeServiceBus)server).Renewals > 0);
        Assert.Equal("somebody else's", Json(await Run(q, new { WaitSeconds = 0 })).GetProperty("text").GetString());   // given back at once
    }

    /// <summary>Only with OTE_TEST_QUEUE_TLS=1: RabbitMQ with TLS on 5671, Kafka with sign-in on 9094 and with TLS on 9095 (eva p;w PLAIN, bo sc SCRAM), all with a certificate of their own.</summary>
    [Fact]
    public async Task Sign_in_and_tls_work()
    {
        if (Environment.GetEnvironmentVariable("OTE_TEST_QUEUE_TLS") != "1") return;
        var (r, _) = await Make("RabbitMQ");
        Json(await Run(r, new { Action = "send", Server = "localhost:5671", Tls = "any certificate" }, "x"));
        Assert.Contains("No RabbitMQ connection", (await Run(r, new { Action = "count", Server = "amqps://localhost" })).ErrorMessage);   // not trusted
        var (k, _) = await Make("Kafka");
        Json(await Run(k, new { Action = "send", Server = "localhost:9094", User = "eva", Password = "p;w" }, "a"));
        Json(await Run(k, new { Action = "send", Server = "localhost:9095", User = "bo", Password = "sc", SignIn = "scram-sha-256", Tls = "any certificate" }, "b"));
        Assert.Equal(2, Json(await Run(k, new { Server = "localhost:9095", User = "eva", Password = "p;w", Tls = "any certificate", Messages = 2 })).GetProperty("count").GetInt32());
        var wrong = (await Run(k, new { Action = "send", Server = "localhost:9094", User = "eva", Password = "no" }, "a")).ErrorMessage; Assert.True(wrong!.Contains("refused the sign-in of 'eva'"), wrong);
        var untrusted = (await Run(k, new { Action = "send", Server = "localhost:9095", User = "eva", Password = "p;w", Tls = "yes" }, "a")).ErrorMessage; Assert.True(untrusted!.Contains("certificate"), untrusted);
    }

    [Fact]
    public async Task Kafka_reads_from_the_start_of_the_row_from_listen_or_everything()
    {
        if (Kafka.Length == 0) return;
        var (q, _) = await Make("Kafka");
        Json(await Run(q, new { Action = "send" }, "old"));
        await Task.Delay(2500);
        var row = new LoadTestingTool.Domain.ExecutionContext();
        Assert.Contains("Nothing else is there", (await Run(q, new { WaitSeconds = 0 }, row: row)).ErrorMessage);
        Assert.Equal("old", Json(await Run(q, new { From = "start", WaitSeconds = 0, Remove = "no" }, row: row)).GetProperty("text").GetString());
        Json(await Run(q, new { Action = "send" }, "before"));
        Json(await Run(q, new { Action = "listen" }, row: row));
        Json(await Run(q, new { Action = "send" }, "after"));
        Assert.Equal("after", Json(await Run(q, new { }, row: row)).GetProperty("text").GetString());
        await QueueRows.CloseAsync(row);
    }

    [Fact]
    public void Texts_of_other_programs_are_read()
    {
        Assert.Equal("{\"a\":1}", new QueueMessage { Text = "<?xml version=\"1.0\"?>\n<string>{\"a\":1}</string>" }.Body!.ToJsonString());
        Assert.Equal("Hej å", MsmqText("Hej å", System.Text.Encoding.Unicode)); Assert.Equal("Hej å", MsmqText("Hej å", System.Text.Encoding.UTF8));
        Assert.Equal(@".\private$\orders", Msmq("", "orders")); Assert.Equal(@"FormatName:DIRECT=OS:srv\private$\orders", Msmq("srv", @"private$\orders")); Assert.Equal(@".\orders", Msmq("srv", @".\orders"));
        if (!OperatingSystem.IsWindows()) Assert.Contains("only works when the runner is on Windows", Run(new() { ["Kind"] = "MSMQ", ["Queue"] = "x" }, new { }).Result.ErrorMessage);
    }
#pragma warning disable CA1416 // only the text parts, which need no Windows
    private static string Msmq(string server, string queue) => MsmqQueue.PathOf(server, queue);
    private static string MsmqText(string text, System.Text.Encoding e) => MsmqQueue.TextOf(e.GetBytes(text), 0);
#pragma warning restore CA1416
}
