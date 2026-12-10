using System.Net;
using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using LoadTestingTool.Execution.WebFlow;
using Xunit;

namespace WorkbookEditTests;

/// <summary>The WebFlow step against a small local web site: a cookie session, a token taken out of one page and sent with the next request, a column value, and separate sessions for separate data rows.</summary>
public class WebFlowStepTests : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly string _base;
    private int _counter;
    private int _destHits;
    private int _flaky;
    private int _denied;

    public WebFlowStepTests()
    {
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
                string body = string.Empty;
                if (c.Request.HasEntityBody) body = await new StreamReader(c.Request.InputStream).ReadToEndAsync();
                var session = c.Request.Cookies["sid"]?.Value;
                if (path == "/login") { var sid = "s" + Interlocked.Increment(ref _counter); c.Response.AppendCookie(new Cookie("sid", sid, "/")); Write(c, $"<form><input name=\"__csrf\" value=\"tok-{sid}\"></form>"); }
                else if (path == "/search" && session is not null && body.Contains($"__csrf=tok-{session}") && body.Contains("q=invoice%20one")) Write(c, "{\"items\":[{\"id\":4711}]}");
                else if (path == "/hop") { c.Response.StatusCode = 302; c.Response.RedirectLocation = _base + "dest"; Write(c, ""); }
                else if (path == "/dest" && c.Request.Cookies["clientId"]?.Value == "77aa") { Interlocked.Increment(ref _destHits); Write(c, "arrived"); }
                else if (path == "/flaky") { if (Interlocked.Increment(ref _flaky) <= 2) { c.Response.StatusCode = 503; Write(c, "busy"); } else Write(c, "fine"); }
                else if (path == "/denied") { Interlocked.Increment(ref _denied); c.Response.StatusCode = 403; Write(c, "no"); }
                else if (path == "/order/4711" && session is not null) Write(c, "ok " + session);
                else { c.Response.StatusCode = 403; Write(c, "no"); }
            }
        });
    }

    private static void Write(HttpListenerContext c, string text) { var bytes = System.Text.Encoding.UTF8.GetBytes(text); c.Response.OutputStream.Write(bytes); c.Response.Close(); }
    public void Dispose() { _listener.Stop(); _listener.Close(); }

    private string Flow() => new WebFlowDefinition
    {
        Requests =
        [
            new WebFlowRequest { Method = "GET", Url = _base + "login", Extract = [new WebFlowExtract { Name = "csrf", From = "body", Pattern = "name=\"__csrf\" value=\"([^\"]+)\"" }] },
            new WebFlowRequest { Method = "POST", Url = _base + "search", BodyType = "form", Body = "__csrf={{csrf}}&q={{Search text}}", Extract = [new WebFlowExtract { Name = "orderId", From = "json", Pattern = "items[0].id" }] },
            new WebFlowRequest { Method = "GET", Url = _base + "order/{{orderId}}", ExpectStatus = 200 },
        ],
    }.ToJson();

    private static async Task<StepResult> Run(string flow, LoadTestingTool.Domain.ExecutionContext context, string settings = "")
        => await new WebFlowStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "Orders", StepType = StepType.WebFlow, StepConfig = "{\"WindowsSignIn\":\"no\"" + settings + "}" },
            Context = context, WorkspaceRoot = Path.GetTempPath(), CancellationToken = CancellationToken.None, TemplateText = flow,
        });

    [Fact]
    public async Task The_requests_share_one_session_take_values_from_answers_and_use_a_request_column()
    {
        var context = new LoadTestingTool.Domain.ExecutionContext();
        context.Set("Search text", "invoice one");
        var result = await Run(Flow(), context);
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal(3, result.Checks.Count);
        Assert.All(result.Checks, c => Assert.True(c.Passed));
        Assert.Equal("4711", result.Outputs["orderId"]);
        Assert.Contains("\"orderId\":\"4711\"", result.ResponseText);
        Assert.Equal(200, result.StatusCode);
    }

    [Fact]
    public async Task Recorded_redirect_hops_are_sent_as_recorded_and_a_script_cookie_is_in_the_session()
    {
        var flow = new WebFlowDefinition
        {
            Requests = [new WebFlowRequest { Method = "GET", Url = _base + "hop" }, new WebFlowRequest { Method = "GET", Url = _base + "dest", ExpectStatus = 200 }],
            Cookies = { ["clientId"] = "77aa" },
        };
        var result = await Run(flow.ToJson(), new LoadTestingTool.Domain.ExecutionContext());
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal(1, _destHits);   // the redirect was not followed by the client: the recorded second request went to /dest once
    }

    [Fact]
    public async Task Every_request_of_the_flow_is_an_action_that_passed_failed_or_did_not_run()
    {
        var flow = new WebFlowDefinition
        {
            Requests =
            [
                new WebFlowRequest { Name = "Hop", Method = "GET", Url = _base + "hop" },
                new WebFlowRequest { Name = "Missing page", Method = "GET", Url = _base + "nothing", ExpectStatus = 200 },
                new WebFlowRequest { Method = "GET", Url = _base + "order/4711" },
            ],
        };
        var stopped = await Run(flow.ToJson(), new LoadTestingTool.Domain.ExecutionContext());
        Assert.False(stopped.Succeeded);
        Assert.Equal(["passed", "failed", "notrun"], stopped.Actions.Select(a => a.Status));
        Assert.Equal(["Hop", "Missing page", ""], stopped.Actions.Select(a => a.Name));
        Assert.Contains("→  403", stopped.Actions[1].Code);
        Assert.Contains("403", stopped.Actions[1].Error);
        Assert.StartsWith("GET ", stopped.Actions[2].Code);
        var goingOn = await new WebFlowStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "Orders", StepType = StepType.WebFlow, StepConfig = "{\"WindowsSignIn\":\"no\",\"StopOnError\":\"no\"}" },
            Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), CancellationToken = CancellationToken.None, TemplateText = flow.ToJson(),
        });
        Assert.Equal(["passed", "failed", "failed"], goingOn.Actions.Select(a => a.Status));   // the third has no session cookie here, so the site says 403 too
    }

    private string One(string path, int expect = 0) => new WebFlowDefinition { Requests = [new WebFlowRequest { Method = "GET", Url = _base + path, ExpectStatus = expect }] }.ToJson();

    [Fact]
    public async Task A_request_that_failed_is_sent_again_and_the_action_says_how_many_times()
    {
        var result = await Run(One("flaky", 200), new LoadTestingTool.Domain.ExecutionContext(), ",\"RetryCount\":3,\"RetryWaitMs\":10");
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal(3, _flaky);   // 503, 503, 200
        Assert.Contains("sent 3 times", result.Actions[0].Code);
    }

    [Fact]
    public async Task Without_enough_retries_the_step_fails()
    {
        var result = await Run(One("flaky", 200), new LoadTestingTool.Domain.ExecutionContext(), ",\"RetryCount\":1,\"RetryWaitMs\":10");
        Assert.False(result.Succeeded);
        Assert.Equal(2, _flaky);
        Assert.Equal("failed", result.Actions[0].Status);
    }

    [Fact]
    public async Task A_failed_request_and_a_value_not_found_show_the_start_of_the_answer_in_the_action()
    {
        var flow = new WebFlowDefinition { Requests = [new WebFlowRequest { Method = "GET", Url = _base + "denied", ExpectStatus = 200 }] };
        var denied = await Run(flow.ToJson(), new LoadTestingTool.Domain.ExecutionContext(), ",\"StopOnError\":\"no\"");
        Assert.Contains("The answer began: no", denied.Actions[0].Error);
        var take = new WebFlowRequest { Method = "GET", Url = _base + "denied", Extract = [new WebFlowExtract { Name = "XSRF", From = "body", Pattern = "token=(\\w+)" }] };
        var missing = await Run(new WebFlowDefinition { Requests = [take] }.ToJson(), new LoadTestingTool.Domain.ExecutionContext(), ",\"StopOnError\":\"no\"");
        Assert.Contains("XSRF was not found in the answer.  The answer began: no", missing.Actions[0].Error);
    }

    [Fact]
    public async Task A_wrong_answer_is_sent_again_only_when_the_setting_says_any_failure()
    {
        await Run(One("denied", 200), new LoadTestingTool.Domain.ExecutionContext(), ",\"RetryCount\":2,\"RetryWaitMs\":10");
        Assert.Equal(1, _denied);   // 403 is no error of the server: not sent again
        await Run(One("denied", 200), new LoadTestingTool.Domain.ExecutionContext(), ",\"RetryCount\":2,\"RetryWaitMs\":10,\"RetryOn\":\"any failure\"");
        Assert.Equal(1 + 3, _denied);
    }

    [Fact]
    public async Task The_wait_between_requests_is_kept_except_before_the_first_request()
    {
        var flow = new WebFlowDefinition { Requests = [.. Enumerable.Range(0, 3).Select(_ => new WebFlowRequest { Method = "GET", Url = _base + "hop" })] }.ToJson();
        var fixedWait = await Run(flow, new LoadTestingTool.Domain.ExecutionContext(), ",\"WaitBetweenMs\":150");
        Assert.InRange(fixedWait.DurationMs, 290, 1200);   // two pauses of 150 ms
        var random = await Run(flow, new LoadTestingTool.Domain.ExecutionContext(), ",\"WaitBetweenMs\":60,\"WaitBetweenMaxMs\":90");
        Assert.InRange(random.DurationMs, 115, 1200);
        var none = await Run(flow, new LoadTestingTool.Domain.ExecutionContext());
        Assert.True(none.DurationMs < 290);
    }

    [Theory]
    [InlineData(StepType.WebFlow, "", false)]
    [InlineData(StepType.WebFlow, "{\"UnderscoreVariables\":\"replace\"}", true)]
    [InlineData(StepType.Browser, "", true)]
    [InlineData(StepType.Browser, "{\"UnderscoreVariables\":\"ignore\"}", false)]
    [InlineData(StepType.Desktop, "{\"UnderscoreVariables\":\"ignore\"}", false)]
    [InlineData(StepType.Desktop, "{\"UnderscoreVariables\":\"auto\"}", true)]
    [InlineData(StepType.Http, "{\"UnderscoreVariables\":\"ignore\"}", true)]   // an HTTP request always needs its variables
    public void The_setting_decides_whether_names_like_underscore_x_underscore_are_replaced(StepType type, string config, bool replaced)
        => Assert.Equal(replaced, TestRunner.ReplacesUnderscoreNames(new RequestStep { StepType = type, StepConfig = config }));

    [Fact]
    public async Task Another_data_row_has_a_session_of_its_own()
    {
        var a = new LoadTestingTool.Domain.ExecutionContext(); a.Set("Search text", "invoice one");
        var b = new LoadTestingTool.Domain.ExecutionContext(); b.Set("Search text", "invoice one");
        var first = await Run(Flow(), a);
        var second = await Run(Flow(), b);
        Assert.True(first.Succeeded && second.Succeeded);
        Assert.Equal(2, _counter);   // each row logged in once, with its own cookie
    }

    [Fact]
    public async Task A_missing_value_or_a_wrong_answer_stops_the_flow_and_says_which_request()
    {
        var noColumn = await Run(Flow(), new LoadTestingTool.Domain.ExecutionContext());
        Assert.False(noColumn.Succeeded);
        Assert.Contains("Search text", noColumn.ErrorMessage);
        var wrong = new LoadTestingTool.Domain.ExecutionContext(); wrong.Set("Search text", "other");
        var failed = await Run(Flow(), wrong);
        Assert.False(failed.Succeeded);
        Assert.Contains("Request 2", failed.ErrorMessage);
        Assert.Contains(failed.Checks, c => !c.Passed);
    }
}

public class WebFlowHarTests
{
    private static string Entry(string started, string method, string url, int status, string mime, string body, string? post = null, string postMime = "application/x-www-form-urlencoded")
    {
        var request = new System.Text.Json.Nodes.JsonObject
        {
            ["method"] = method, ["url"] = url,
            ["headers"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["name"] = "Cookie", ["value"] = "a=b" }, new System.Text.Json.Nodes.JsonObject { ["name"] = "Accept", ["value"] = "*/*" }, new System.Text.Json.Nodes.JsonObject { ["name"] = "Host", ["value"] = "x" }),
        };
        if (post is not null) request["postData"] = new System.Text.Json.Nodes.JsonObject { ["mimeType"] = postMime, ["text"] = post };
        return new System.Text.Json.Nodes.JsonObject
        {
            ["startedDateTime"] = started, ["time"] = 120, ["request"] = request,
            ["response"] = new System.Text.Json.Nodes.JsonObject { ["status"] = status, ["headers"] = new System.Text.Json.Nodes.JsonArray(), ["content"] = new System.Text.Json.Nodes.JsonObject { ["mimeType"] = mime, ["text"] = body } },
        }.ToJsonString();
    }

    private static string Har() => "{\"log\":{\"entries\":[" + string.Join(",",
        Entry("2026-01-01T10:00:00.000Z", "GET", "https://app.local/orders", 401, "text/html", ""),
        Entry("2026-01-01T10:00:00.100Z", "GET", "https://app.local/orders", 200, "text/html", "<form><input name=\"__csrf\" value=\"a81fC2d9e0\"></form>"),
        Entry("2026-01-01T10:00:00.200Z", "GET", "https://app.local/logo.png", 200, "image/png", ""),
        Entry("2026-01-01T10:00:00.300Z", "POST", "https://www.google-analytics.com/collect", 200, "text/plain", "", "x=1"),
        Entry("2026-01-01T10:00:02.000Z", "POST", "https://app.local/orders/search", 200, "application/json", "{\"items\":[{\"id\":10482}]}", "__csrf=a81fC2d9e0&q=invoice"),
        Entry("2026-01-01T10:00:03.000Z", "GET", "https://app.local/orders/10482", 200, "text/html", "ok")) + "]}}";

    [Fact]
    public void Noise_and_the_windows_sign_in_are_hidden_with_a_reason()
    {
        var entries = WebFlowHar.Parse(Har());
        Assert.Equal(["Windows sign-in", "", "picture, font or media", "analytics", "", ""], entries.Select(e => e.Hidden).ToArray());
        Assert.All(entries, e => { Assert.False(e.Request.Headers.ContainsKey("Cookie")); Assert.False(e.Request.Headers.ContainsKey("Host")); });
        Assert.Equal(["form", "raw"], new[] { entries[4].Request.BodyType, entries[1].Request.BodyType });
    }

    [Fact]
    public void A_value_of_a_later_request_that_was_in_an_earlier_answer_is_taken_out_and_reused()
    {
        var entries = WebFlowHar.Parse(Har());
        var report = WebFlowHar.Correlate(entries);
        Assert.Equal(2, report.Count);
        var page = entries[1].Request; var search = entries[4].Request; var order = entries[5].Request;
        Assert.Contains(page.Extract, e => e.Name == "_csrf" || e.Name == "csrf");
        Assert.Contains("{{", search.Body);
        Assert.Contains("q=invoice", search.Body);                       // too short or not in an earlier answer: stays as recorded
        Assert.Contains(search.Extract, e => e.From == "json" && e.Pattern == "items[0].id");
        Assert.Contains("{{", order.Url);
        var flow = WebFlowHar.ToFlow(entries);
        Assert.Equal(3, flow.Requests.Count);
        Assert.Equal(3, WebFlowDefinition.Parse(flow.ToJson()).Requests.Count);
    }

    [Fact]
    public void A_long_ASP_NET_WebForms_view_state_is_taken_from_the_page_and_sent_back()
    {
        var viewState = "/wEPDwUKLTE" + string.Concat(Enumerable.Repeat("AbCdEfGh0123", 250)) + "==";   // about 3000 characters
        var page = $"<form method=\"post\"><input type=\"hidden\" name=\"__VIEWSTATE\" id=\"__VIEWSTATE\" value=\"{viewState}\" /><input type=\"hidden\" name=\"__EVENTVALIDATION\" value=\"/wEdAAZxyz0987654321\" /></form>";
        var get = WebFlowHar.FromParts("GET", "https://app.local/Login.aspx", [], null, string.Empty, 200, [], "text/html", page, 20, DateTimeOffset.Parse("2026-01-01T10:00:00Z"));
        var post = WebFlowHar.FromParts("POST", "https://app.local/Login.aspx", [new("Content-Type", "application/x-www-form-urlencoded")], "__VIEWSTATE=" + Uri.EscapeDataString(viewState) + "&__EVENTVALIDATION=" + Uri.EscapeDataString("/wEdAAZxyz0987654321") + "&txtUser=anna", "application/x-www-form-urlencoded", 302, [], "text/html", string.Empty, 20, DateTimeOffset.Parse("2026-01-01T10:00:02Z"));
        var report = WebFlowHar.Correlate([get, post]);
        Assert.Equal(2, report.Count);
        Assert.Contains("__VIEWSTATE={{VIEWSTATE}}&__EVENTVALIDATION={{EVENTVALIDATION}}", post.Request.Body);
        Assert.Contains("txtUser=anna", post.Request.Body);
    }

    [Fact]
    public void A_view_state_in_an_UpdatePanel_answer_is_taken_out_whatever_the_length_in_front_of_it()
    {
        var state = "/wEPDwUKMTIzNDU2Nzg5" + string.Concat(Enumerable.Repeat("QrStUv9876", 40)) + "==";
        string Delta(string s) => $"1|#||4|12|updatePanel|up1|<div>ok</div>|{s.Length}|hiddenField|__VIEWSTATE|{s}|0|asyncPostBackControlIDs|||";
        var first = WebFlowHar.FromParts("POST", "https://app.local/Page.aspx", [new("X-MicrosoftAjax", "Delta=true")], "__ASYNCPOST=true", "application/x-www-form-urlencoded", 200, [], "text/plain", Delta(state), 20, DateTimeOffset.Parse("2026-01-01T10:00:00Z"));
        var second = WebFlowHar.FromParts("POST", "https://app.local/Page.aspx", [new("X-MicrosoftAjax", "Delta=true")], "__VIEWSTATE=" + Uri.EscapeDataString(state) + "&__ASYNCPOST=true", "application/x-www-form-urlencoded", 200, [], "text/plain", Delta(state), 20, DateTimeOffset.Parse("2026-01-01T10:00:02Z"));
        Assert.Single(WebFlowHar.Correlate([first, second]));
        var take = first.Request.Extract.Single();
        Assert.StartsWith(@"\|hiddenField\|__VIEWSTATE\|", take.Pattern);
        var longer = Delta(state + "ZZ");   // an answer with another length in front: the same pattern still finds the value
        Assert.Equal(state + "ZZ", WebFlowStepExecutor.Take(take, longer, new Dictionary<string, string>(), first.Request.Url));
    }

    [Fact]
    public void A_parameter_can_be_pointed_at_a_request_column()
    {
        var request = new WebFlowRequest { Method = "POST", Url = "https://app.local/s?lang=sv&term=invoice+one", BodyType = "form", Body = "q=invoice+one&x=1" };
        var p = WebFlowParams.List(request);
        Assert.Contains(p, x => x.Location == "form" && x.Name == "q" && x.Value == "invoice one");
        WebFlowParams.Replace(request, p.First(x => x.Location == "form" && x.Name == "q"), "{{Search text}}");
        Assert.Equal("q={{Search text}}&x=1", request.Body);
    }
}

public class WebFlowGapTests
{
    [Fact]
    public void A_cookie_the_page_made_and_a_made_up_value_are_found()
    {
        WebFlowEntry E(string method, string url, string cookie, string setCookie, string? post = null)
        {
            var e = WebFlowHar.FromParts(method, url, cookie.Length > 0 ? [new("Cookie", cookie)] : [], post, "application/x-www-form-urlencoded", 200, setCookie.Length > 0 ? [new("Set-Cookie", setCookie)] : [], "text/html", "ok", 10, DateTimeOffset.Now);
            return e;
        }
        var first = E("GET", "https://app.local/a", string.Empty, "sid=abc; Path=/; HttpOnly");
        first.Started = DateTimeOffset.Parse("2026-01-01T10:00:00Z");
        var second = E("POST", "https://app.local/b", "sid=abc; clientId=77aa88bb99cc", string.Empty, "fp=9f8e7d6c5b4a39281716&q=hello");
        second.Started = DateTimeOffset.Parse("2026-01-01T10:00:02Z");
        var entries = new[] { first, second };
        var cookies = WebFlowHar.ScriptCookies(entries);
        Assert.Equal(["clientId"], cookies.Keys.ToArray());   // sid was set by an answer
        var odd = WebFlowHar.Unexplained(entries);
        Assert.Equal(["fp"], odd.Select(x => x.Param.Name).ToArray());   // q=hello is a word
        Assert.Equal("77aa88bb99cc", WebFlowHar.ToFlow(entries).Cookies["clientId"]);
    }
}
