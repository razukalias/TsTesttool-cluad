using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

public class MailStepTests
{
    [Theory]
    [InlineData("Your code is 731904, valid 10 minutes.", @"\b\d{6}\b", "731904")]
    [InlineData("<p>Code: <b>AB12</b></p>", @"Code: (\w+)", "AB12")]
    [InlineData("nothing here", @"\b\d{6}\b", "")]
    [InlineData("12345678", "", "")]
    public void A_code_is_the_first_match_or_its_first_group_and_empty_when_there_is_none(string body, string pattern, string expected) =>
        Assert.Equal(expected, MailFetcher.Find(body, pattern));

    [Fact]
    public void A_link_is_taken_from_an_href_or_from_the_text_and_can_be_picked_by_a_pattern()
    {
        Assert.Equal("https://app.test/confirm?t=1&u=2", MailFetcher.FindLink("<a href=\"https://app.test/confirm?t=1&amp;u=2\">Confirm</a>", ""));
        Assert.Equal("https://app.test/verify/abc", MailFetcher.FindLink("Open https://app.test/verify/abc. Thanks", ""));
        Assert.Equal("https://app.test/verify/abc", MailFetcher.FindLink("See https://app.test/help and https://app.test/verify/abc.", "verify"));
        Assert.Equal(string.Empty, MailFetcher.FindLink("no link", ""));
    }

    [Fact]
    public void Only_a_mail_that_came_after_the_start_and_fits_the_filters_counts()
    {
        var now = DateTimeOffset.UtcNow;
        var mail = new FetchedMail("Welcome to Shop", "no-reply@shop.test", "Anna <anna@test>", now, "x");
        Assert.True(MailFetcher.Matches(mail, "anna@test", "shop", "welcome", now.AddSeconds(-30)));
        Assert.False(MailFetcher.Matches(mail, "bob@test", "", "", now.AddSeconds(-30)));
        Assert.False(MailFetcher.Matches(mail, "", "", "invoice", now.AddSeconds(-30)));
        Assert.False(MailFetcher.Matches(mail, "", "", "", now.AddSeconds(5)));   // an older mail: a code of an earlier run
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_mail_step_waits_for_the_mail_and_gives_its_code_link_and_subject(bool mailhog)
    {
        var port = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); port.Start(); var number = ((System.Net.IPEndPoint)port.LocalEndpoint).Port; port.Stop();
        using var server = new System.Net.HttpListener();
        server.Prefixes.Add($"http://127.0.0.1:{number}/");
        server.Start();
        var asked = 0;
        _ = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                System.Net.HttpListenerContext c;
                try { c = await server.GetContextAsync(); } catch (Exception) { return; }
                var path = c.Request.Url!.AbsolutePath; var now = DateTimeOffset.UtcNow.ToString("o");
                string body; var status = 200;
                if (mailhog && path.StartsWith("/api/v1")) { body = "{}"; status = 404; }
                else if (mailhog) body = "{\"items\":[{\"Created\":\"" + now + "\",\"Content\":{\"Headers\":{\"Subject\":[\"Your sign-in code\"],\"From\":[\"no-reply@shop.test\"],\"To\":[\"anna@test\"]},\"Body\":\"Code 731904. Confirm: https://app.test/confirm/xyz\"}}]}";
                else if (path.StartsWith("/api/v1/search")) body = ++asked < 2 ? "{\"messages\":[]}" : "{\"messages\":[{\"ID\":\"m1\",\"Created\":\"" + now + "\"}]}";   // the mail comes with the second look
                else body = "{\"Subject\":\"Your sign-in code\",\"Date\":\"" + now + "\",\"From\":{\"Address\":\"no-reply@shop.test\"},\"To\":[{\"Address\":\"anna@test\"}],\"Text\":\"Code 731904. Confirm: https://app.test/confirm/xyz\"}";
                var bytes = System.Text.Encoding.UTF8.GetBytes(body);
                c.Response.StatusCode = status; c.Response.ContentType = "application/json"; await c.Response.OutputStream.WriteAsync(bytes); c.Response.Close();
            }
        });
        var step = new LoadTestingTool.Domain.RequestStep { StepName = "Inbox", StepType = LoadTestingTool.Domain.StepType.Mail, StepConfig = $"{{\"server\":\"http://127.0.0.1:{number}\",\"to\":\"anna@test\",\"subject\":\"sign-in\",\"waitSeconds\":10}}" };
        var result = await new MailStepExecutor().ExecuteAsync(new LoadTestingTool.Domain.StepExecutionRequest { Step = step, Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), CancellationToken = CancellationToken.None });
        server.Stop();
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal("731904", result.Outputs["code"]);
        Assert.Equal("https://app.test/confirm/xyz", result.Outputs["link"]);
        Assert.Contains("\"subject\":\"Your sign-in code\"", result.ResponseText);
    }

    [Fact]
    public async Task A_mail_step_without_a_server_or_without_a_mail_fails_with_a_clear_message()
    {
        async Task<LoadTestingTool.Domain.StepResult> Run(string config) => await new MailStepExecutor().ExecuteAsync(new LoadTestingTool.Domain.StepExecutionRequest
        { Step = new LoadTestingTool.Domain.RequestStep { StepName = "Inbox", StepType = LoadTestingTool.Domain.StepType.Mail, StepConfig = config }, Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), CancellationToken = CancellationToken.None });
        Assert.Contains("needs a Server", (await Run("{}")).ErrorMessage);
        var port = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); port.Start(); var number = ((System.Net.IPEndPoint)port.LocalEndpoint).Port; port.Stop();
        using var empty = new System.Net.HttpListener(); empty.Prefixes.Add($"http://127.0.0.1:{number}/"); empty.Start();
        _ = Task.Run(async () => { while (empty.IsListening) { try { var c = await empty.GetContextAsync(); var b = System.Text.Encoding.UTF8.GetBytes("{\"messages\":[]}"); await c.Response.OutputStream.WriteAsync(b); c.Response.Close(); } catch (Exception) { return; } } });
        var none = await Run($"{{\"server\":\"http://127.0.0.1:{number}\",\"to\":\"x@test\",\"waitSeconds\":0}}");
        empty.Stop();
        Assert.False(none.Succeeded);
        Assert.Contains("No mail to x@test", none.ErrorMessage);
    }
}

public class MailKindsTests
{
    private static async Task<LoadTestingTool.Domain.StepResult> Run(string config) => await new MailStepExecutor().ExecuteAsync(new LoadTestingTool.Domain.StepExecutionRequest
    { Step = new LoadTestingTool.Domain.RequestStep { StepName = "Inbox", StepType = LoadTestingTool.Domain.StepType.Mail, StepConfig = config }, Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), CancellationToken = CancellationToken.None });

    [Fact]
    public async Task A_microsoft_365_mailbox_is_read_through_graph_with_the_client_secret()
    {
        var port = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); port.Start(); var number = ((System.Net.IPEndPoint)port.LocalEndpoint).Port; port.Stop();
        using var server = new System.Net.HttpListener();
        server.Prefixes.Add($"http://127.0.0.1:{number}/");
        server.Start();
        string? tokenBody = null, bearer = null, graphPath = null;
        _ = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                System.Net.HttpListenerContext c;
                try { c = await server.GetContextAsync(); } catch (Exception) { return; }
                string body;
                if (c.Request.Url!.AbsolutePath.EndsWith("/oauth2/v2.0/token")) { tokenBody = await new StreamReader(c.Request.InputStream).ReadToEndAsync(); body = "{\"access_token\":\"tok123\"}"; }
                else
                {
                    bearer = c.Request.Headers["Authorization"]; graphPath = c.Request.Url.PathAndQuery;
                    body = "{\"value\":[{\"subject\":\"Verify your address\",\"receivedDateTime\":\"" + DateTimeOffset.UtcNow.ToString("o") + "\",\"from\":{\"emailAddress\":{\"address\":\"no-reply@shop.test\"}},\"toRecipients\":[{\"emailAddress\":{\"address\":\"anna@corp.test\"}}],\"body\":{\"contentType\":\"html\",\"content\":\"<p>Code <b>482913</b></p><a href=\\\"https://app.test/verify/q\\\">Verify</a>\"}}]}";
                }
                var bytes = System.Text.Encoding.UTF8.GetBytes(body);
                c.Response.ContentType = "application/json"; await c.Response.OutputStream.WriteAsync(bytes); c.Response.Close();
            }
        });
        var result = await Run($"{{\"provider\":\"Graph\",\"tenant\":\"contoso\",\"clientId\":\"app-1\",\"password\":\"s3cret\",\"mailbox\":\"anna@corp.test\",\"loginUrl\":\"http://127.0.0.1:{number}\",\"graphUrl\":\"http://127.0.0.1:{number}\",\"waitSeconds\":5}}");
        server.Stop();
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal("482913", result.Outputs["code"]);
        Assert.Equal("https://app.test/verify/q", result.Outputs["link"]);
        Assert.Contains("client_id=app-1", tokenBody);
        Assert.Contains("client_secret=s3cret", tokenBody);
        Assert.Equal("Bearer tok123", bearer);
        Assert.Contains("/v1.0/users/anna%40corp.test/messages", graphPath);
    }

    [Fact]
    public async Task A_graph_step_without_tenant_or_client_id_says_what_is_missing()
    {
        Assert.Contains("needs a Tenant, a ClientId", (await Run("{\"provider\":\"Graph\"}")).ErrorMessage);
    }

    [Fact]
    public async Task The_built_in_receiver_takes_a_mail_sent_to_its_port_and_the_step_picks_it_up()
    {
        var free = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); free.Start(); var number = ((System.Net.IPEndPoint)free.LocalEndpoint).Port; free.Stop();
        var sink = SmtpSink.Ensure(System.Net.IPAddress.Loopback, number);   // listening before the system sends
        try
        {
            var waiting = Run($"{{\"server\":\"smtp://127.0.0.1:{number}\",\"to\":\"anna@test\",\"subject\":\"Welcome\",\"waitSeconds\":10}}");
            await Task.Delay(300);
            using (var message = new System.Net.Mail.MailMessage("shop@test", "anna@test", "Welcome Anna", "Your code is 902114. Go to https://app.test/start now."))
            using (var client = new System.Net.Mail.SmtpClient("127.0.0.1", number)) await client.SendMailAsync(message);
            var result = await waiting;
            Assert.True(result.Succeeded, result.ErrorMessage);
            Assert.Equal("902114", result.Outputs["code"]);
            Assert.Equal("https://app.test/start", result.Outputs["link"]);
            Assert.Equal("Welcome Anna", result.Outputs["subject"]);
        }
        finally { sink.Dispose(); }
    }

    [Theory]
    [InlineData("smtp://0.0.0.0:2525", "0.0.0.0", 2525)]
    [InlineData("smtp://:2600", "0.0.0.0", 2600)]
    [InlineData("smtp://2700", "0.0.0.0", 2700)]
    [InlineData("smtp://localhost:25", "127.0.0.1", 25)]
    public void The_receiver_address_is_read_from_the_server_text(string text, string address, int port)
    {
        var parsed = SmtpSink.Parse(text);
        Assert.Equal((address, port), (parsed!.Value.Address.ToString(), parsed.Value.Port));
        Assert.Null(SmtpSink.Parse("http://mail.test:8025"));
    }
}
