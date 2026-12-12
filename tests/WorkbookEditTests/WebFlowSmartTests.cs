using System.Net;
using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using LoadTestingTool.Execution.WebFlow;
using Xunit;

namespace WorkbookEditTests;

/// <summary>Record twice and compare, automatic page checks, the recorded answer next to the replayed one, transactions, page resources, signing in again, unique data and the load profile.</summary>
public class WebFlowSmartTests : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly string _base;
    private int _sessions;
    private int _resourceHits;
    private int _orders;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wfsmart-" + Guid.NewGuid().ToString("N"));

    public WebFlowSmartTests()
    {
        Directory.CreateDirectory(_root);
        var port = new Random().Next(20000, 40000);
        _base = $"http://localhost:{port}/";
        _listener.Prefixes.Add(_base);
        _listener.Start();
        _ = Task.Run(async () =>
        {
            while (_listener.IsListening)
            {
                HttpListenerContext c;
                try { c = await _listener.GetContextAsync(); } catch (Exception) { return; }
                var path = c.Request.Url!.AbsolutePath;
                var session = c.Request.Cookies["sid"]?.Value;
                if (path == "/signin") { c.Response.AppendCookie(new Cookie("sid", "s" + Interlocked.Increment(ref _sessions), "/")); Write(c, "<html><head><title>Signed in</title></head><body>hi</body></html>", "text/html"); }
                else if (path == "/home" && session is not null) Write(c, "<html><head><title>My orders</title><link rel=stylesheet href='/site.css'></head><body><img src='logo.png'><img src='/missing.png'><script src=\"/app.js\"></script></body></html>", "text/html");
                else if (path == "/home") { c.Response.StatusCode = 200; Write(c, "<html><head><title>Please sign in</title></head><body>form</body></html>", "text/html"); }
                else if (path is "/site.css" or "/logo.png" or "/app.js") { Interlocked.Increment(ref _resourceHits); Write(c, "x", "text/plain"); }
                else if (path == "/expire") { c.Response.StatusCode = 401; Write(c, "expired", "text/plain"); }
                else if (path == "/orders" && session is not null && Interlocked.Increment(ref _orders) == 1) { c.Response.StatusCode = 401; Write(c, "session ended", "text/plain"); }
                else if (path == "/orders" && session is not null) Write(c, "{\"count\":3}", "application/json");
                else if (path == "/echo") Write(c, c.Request.Url.Query, "text/plain");
                else { c.Response.StatusCode = 404; Write(c, "no", "text/plain"); }
            }
        });
    }

    private static void Write(HttpListenerContext c, string text, string type) { c.Response.ContentType = type; var bytes = System.Text.Encoding.UTF8.GetBytes(text); c.Response.OutputStream.Write(bytes); c.Response.Close(); }
    public void Dispose() { _listener.Stop(); _listener.Close(); try { Directory.Delete(_root, true); } catch (IOException) { } }

    private async Task<StepResult> Run(WebFlowDefinition flow, string settings = "", LoadTestingTool.Domain.ExecutionContext? context = null)
        => await new WebFlowStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "Shop", StepType = StepType.WebFlow, StepConfig = "{\"WindowsSignIn\":\"no\"" + settings + "}" },
            Context = context ?? new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = _root, CancellationToken = CancellationToken.None, TemplateText = flow.ToJson(),
        });

    private static WebFlowEntry Entry(string method, string url, string body = "", string mime = "text/html", int status = 200, string? post = null, string bodyType = "raw")
        => new() { Request = new WebFlowRequest { Method = method, Url = url, Body = post, BodyType = bodyType }, ResponseBody = body, MimeType = mime, Status = status, Keep = true, Started = DateTimeOffset.Now };

    [Fact]
    public void Two_recordings_show_which_values_change_and_each_gets_the_right_fix()
    {
        var first = new List<WebFlowEntry>
        {
            Entry("GET", "https://shop.test/start", "<html><title>Hello Anna</title><input name='token' value='T-abc123'></html>"),
            Entry("POST", "https://shop.test/cart", "{}", "application/json", 200, "token=T-abc123&qty=2&nonce=a7f3c2d9e8b1f4a6&id=1d6f8a10-1111-4c2e-9a3b-0f1e2d3c4b5a&at=" + DateTimeOffset.Now.ToUnixTimeMilliseconds(), "form"),
            Entry("GET", "https://shop.test/order/1001", "<html><title>Order</title></html>"),
        };
        var second = new List<WebFlowEntry>
        {
            Entry("GET", "https://shop.test/start", "<html><title>Hello Bo</title><input name='token' value='T-zzz999'></html>"),
            Entry("POST", "https://shop.test/cart", "{}", "application/json", 200, "token=T-zzz999&qty=2&nonce=9c1b77aa31ee4d02&id=2a7e9b20-2222-4c2e-9a3b-0f1e2d3c4b5a&at=" + (DateTimeOffset.Now.ToUnixTimeMilliseconds() + 9000), "form"),
            Entry("GET", "https://shop.test/order/2002", "<html><title>Order</title></html>"),
        };
        Assert.Equal(3, WebFlowCompare.Pair(first, second).Count);   // /order/1001 and /order/2002 are the same request
        var differences = WebFlowCompare.Differences(first, second);
        Assert.DoesNotContain(differences, d => d.Name == "qty");
        Assert.Contains(differences, d => d.Name == "token");
        var (report, done) = WebFlowCompare.Apply(first, second);
        var body = first[1].Request.Body!;
        Assert.Contains("token={{token}}", body);                 // taken from the earlier answer
        Assert.Contains("id={{$guid}}", body);                    // made fresh
        Assert.Contains("at={{$timestamp}}", body);
        Assert.Contains("qty=2", body);                           // the same in both: left alone
        Assert.Contains("nonce=a7f3c2d9e8b1f4a6", body);          // nobody can tell how it is made: listed
        Assert.Contains(report, r => r.StartsWith("nonce", StringComparison.Ordinal) && r.Contains("request column"));
        Assert.Equal(string.Empty, first[0].Request.ExpectText);  // the title holds the user's name: not a check
        Assert.Contains(done, d => d.Name == "id" && d.Fix.StartsWith("made fresh"));
    }

    [Fact]
    public void Generated_values_are_recognised_and_built_in_values_are_made()
    {
        var now = DateTimeOffset.Now;
        Assert.Equal("{{$guid}}", WebFlowCompare.Generated("1d6f8a10-1111-4c2e-9a3b-0f1e2d3c4b5a", "x", now));
        Assert.Equal("{{$unixtime}}", WebFlowCompare.Generated(now.ToUnixTimeSeconds().ToString(), "x", now));
        Assert.Equal("{{$now}}", WebFlowCompare.Generated("2026-12-12T09:00:00Z", "x", now));
        Assert.Null(WebFlowCompare.Generated("hello", "world", now));
        var session = WebFlowSession.For(new LoadTestingTool.Domain.ExecutionContext(), false, false);
        Assert.Matches("^[0-9a-f-]{36}$", session.Fill("{{$guid}}", new Dictionary<string, object?>()));
        Assert.Matches(@"^\d{13}$", session.Fill("{{ $timestamp }}", new Dictionary<string, object?>()));
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", session.Fill("{{$today}}", new Dictionary<string, object?>()));
        Assert.Throws<InvalidDataException>(() => session.Fill("{{$nope}}", new Dictionary<string, object?>()));
    }

    [Fact]
    public void Unique_values_go_to_one_user_each_and_say_when_they_run_out()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Files"));
        File.WriteAllLines(Path.Combine(_root, "Files", "customers.csv"), ["CustomerNo,Name", "C-1,Anna", "C-2,Bo", "C-3,Cid"]);
        var got = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.For(0, 3, _ => got.Add(UniqueValues.Next(_root, "customers")));
        Assert.Equal(["C-1", "C-2", "C-3"], got.OrderBy(x => x).ToArray());
        var error = Assert.Throws<InvalidDataException>(() => UniqueValues.Next(_root, "customers.csv"));
        Assert.Contains("All 3 values", error.Message);
        File.Delete(Path.Combine(_root, "Files", ".used", "customers.csv.pos"));
        var session = WebFlowSession.For(new LoadTestingTool.Domain.ExecutionContext(), false, false);
        session.WorkspaceRoot = _root;
        var one = session.Fill("{{$unique:customers}}", new Dictionary<string, object?>());
        Assert.Equal(one, session.Fill("{{$unique:customers}}", new Dictionary<string, object?>()));   // the same one for the whole row
    }

    [Fact]
    public async Task A_sign_in_page_that_comes_back_with_200_fails_and_shows_the_recorded_answer_next_to_it()
    {
        var flow = new WebFlowDefinition { Requests = [new WebFlowRequest { Name = "Home", Method = "GET", Url = _base + "home", ExpectText = "My orders", RecordedStatus = 200, RecordedBody = "<html><head><title>My orders</title></head><body>list</body></html>" }] };
        var result = await Run(flow);
        Assert.False(result.Succeeded);
        Assert.Contains("did not show “My orders”", result.ErrorMessage);
        Assert.Contains("Please sign in", result.ErrorMessage);
        var file = System.Text.RegularExpressions.Regex.Match(result.ErrorMessage, @"\(comparison: ([^()]+)\)").Groups[1].Value;
        Assert.True(File.Exists(file));
        var html = File.ReadAllText(file);
        Assert.Contains("Recorded: 200", html);
        Assert.Contains("Please sign in", html);
        Assert.Contains("class=d", html);
        var off = await Run(flow, ",\"AutoChecks\":\"no\"");
        Assert.True(off.Succeeded, off.ErrorMessage);
    }

    [Fact]
    public async Task Transactions_get_their_time_and_limit_and_page_resources_are_fetched_once_per_user()
    {
        TransactionLog.Clear();
        var flow = new WebFlowDefinition
        {
            Requests =
            [
                new WebFlowRequest { Method = "GET", Url = _base + "signin", Transaction = "Sign in" },
                new WebFlowRequest { Method = "GET", Url = _base + "home", Transaction = "Open home", ExpectText = "My orders" },
                new WebFlowRequest { Method = "GET", Url = _base + "home", Transaction = "Open home" },
            ],
        };
        var result = await Run(flow, ",\"PageResources\":\"yes\",\"Sla\":\"Sign in < 60000\\n* 1\"");
        Assert.Equal(3, _resourceHits);   // css, logo, js once; the second visit has them in its cache
        Assert.Contains(result.Checks, c => !c.Passed && c.Name.EndsWith("page resources", StringComparison.Ordinal) && c.Message.Contains("missing.png"));
        Assert.Contains(result.Checks, c => c.Passed && c.Name == "Transaction “Sign in” within 60000 ms");
        Assert.Contains(result.Checks, c => c.Name == "Transaction “Open home” within 1 ms");
        Assert.True(result.Outputs.ContainsKey("tx.Open home.ms"));
        var summary = Assert.Single(TransactionLog.Summaries(), s => s.Name == "Open home");
        Assert.Equal(1, summary.Count);
        Assert.Equal(1, summary.LimitMs);
        Assert.Equal(2000, TransactionLog.LimitFor("Sign in now", "Sign in: 2 s"));
        Assert.Equal(0, TransactionLog.LimitFor("Other", "Sign in < 2000"));
    }

    [Fact]
    public async Task An_expired_session_signs_in_again_and_the_request_is_sent_once_more()
    {
        var flow = new WebFlowDefinition
        {
            Requests =
            [
                new WebFlowRequest { Method = "GET", Url = _base + "signin" },
                new WebFlowRequest { Method = "GET", Url = _base + "orders" },
            ],
        };
        var result = await Run(flow, ",\"SignInRequests\":\"1\"");
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal(2, _sessions);
        Assert.Equal(1, Convert.ToInt32(result.Outputs["signedInAgain"]));
        Assert.Contains(result.Checks, c => c.Passed && c.Name.StartsWith("Signed in again", StringComparison.Ordinal));
        Assert.Equal([1, 2, 3, 5], WebFlowStepExecutor.Numbers("1-3, 5, 9", 6).Order().ToArray());
    }

    [Fact]
    public void The_recording_keeps_titles_answers_and_actions_and_page_resources_are_found()
    {
        var entry = Entry("GET", "https://shop.test/home", "<html><head><title>  My   orders </title></head></html>");
        entry.Action = 2;
        var flow = WebFlowHar.ToFlow([entry], [new WebFlowAction { Number = 2, Name = "Click link “Orders”" }]);
        Assert.Equal("My orders", flow.Requests[0].ExpectText);
        Assert.Equal("Click link “Orders”", flow.Requests[0].Transaction);
        Assert.Equal(200, flow.Requests[0].RecordedStatus);
        var resources = PageResources.Of("<base href='https://cdn.test/a/'><img src='x.png'><script src=\"//other.test/s.js\"></script><link rel='stylesheet' href='/c.css'><img src='data:image/png;base64,AA'>", "https://shop.test/p");
        Assert.Equal(["https://cdn.test/a/x.png", "https://other.test/s.js", "https://cdn.test/c.css"], resources.ToArray());
    }

    [Fact]
    public void One_user_only_lets_the_first_row_run_the_step_in_every_iteration()
    {
        OneUser.Clear();
        Assert.True(OneUser.Claim("Load", "Measure", "qa", "D1"));
        Assert.False(OneUser.Claim("Load", "Measure", "qa", "D2"));
        Assert.True(OneUser.Claim("Load", "Measure", "qa", "D1"));
        Assert.True(OneUser.Claim("Load", "Measure", "prod", "D2"));
        Assert.True(OneUser.Wanted(new RequestStep { StepName = "Measure", StepType = StepType.Browser, StepConfig = "{\"OneUserOnly\":\"yes\"}" }));
        Assert.False(OneUser.Wanted(new RequestStep { StepName = "Measure", StepType = StepType.Browser, StepConfig = "{}" }));
        OneUser.Clear();
    }
}

[CollectionDefinition("Request pacer", DisableParallelization = true)]
public sealed class RequestPacerCollection;

/// <summary>The pacer is one for the whole process: while this runs no other test may send requests, so it runs alone.</summary>
[Collection("Request pacer")]
public class RequestPacerTests
{
    public static async Task Run()
    {
        RequestPacer.PerSecond = 20;
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < 11; i++) await RequestPacer.WaitAsync(CancellationToken.None);
            Assert.InRange(watch.ElapsedMilliseconds, 450, 2000);   // 10 gaps of 50 ms
        }
        finally { RequestPacer.PerSecond = 0; }
        var free = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 100; i++) await RequestPacer.WaitAsync(CancellationToken.None);
        Assert.True(free.ElapsedMilliseconds < 100);
    }

    [Fact]
    public async Task Requests_per_second_are_kept_to_the_target_alone() => await Run();
}
