using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

/// <summary>Trace on failure, errors inside the page, and self-healing that a person approves.</summary>
public class BrowserSmartTests
{
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    private static async Task<StepResult> Run(string script, string config, string? root = null, string templatePath = "")
    {
        var step = new RequestStep { StepName = "Web", StepType = StepType.Browser, StepConfig = config };
        return await new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest { Step = step, Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = root ?? Path.GetTempPath(), TemplateText = script, TemplatePath = templatePath, CancellationToken = CancellationToken.None });
    }

    private const string Broken = "await page.SetContentAsync(\"<button id='b'>Go</button><script>console.error('boom in console'); setTimeout(() => { throw new Error('kaput'); }, 0); fetch('/missing.json').catch(() => {});</script>\");\nawait page.WaitForTimeoutAsync(400);\n";

    [Fact]
    public void Ignored_page_errors_match_a_part_or_a_pattern_and_a_favicon_never_counts()
    {
        Assert.True(PageErrorWatch.Ignored("404 GET https://x/favicon.ico", []));
        Assert.True(PageErrorWatch.Ignored("Console error: analytics blocked", ["analytics"]));
        Assert.True(PageErrorWatch.Ignored("404 GET https://x/api/v2/ping", ["/v\\d+/ping/"]));
        Assert.False(PageErrorWatch.Ignored("JavaScript error: kaput", ["analytics", "/ping/"]));
        var watch = new PageErrorWatch("ignored");
        watch.Add("JavaScript error: kaput"); watch.Add("Console error: ignored thing"); watch.Add("JavaScript error: kaput");
        Assert.Single(watch.Found);
        Assert.False(watch.Check("fail")!.Passed);
        Assert.True(watch.Check("report")!.Passed);
        Assert.Null(watch.Check("ignore"));
        Assert.Null(new PageErrorWatch(null).Check("fail"));
    }

    [Fact]
    public async Task Errors_inside_the_page_are_reported_or_fail_the_step()
    {
        if (!HasChrome) return;
        var reported = await Run(Broken, "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30}");
        Assert.True(reported.Succeeded, reported.ErrorMessage);
        var row = Assert.Single(reported.Checks, c => c.Name.StartsWith("Errors in the page", StringComparison.Ordinal));
        Assert.True(row.Passed);
        Assert.Contains("kaput", row.Actual);
        Assert.Contains("boom in console", row.Actual);
        var failing = await Run(Broken, "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30,\"PageErrors\":\"fail\",\"IgnorePageErrors\":\"boom\"}");
        var failed = Assert.Single(failing.Checks, c => c.Name.StartsWith("Errors in the page", StringComparison.Ordinal));
        Assert.False(failed.Passed);
        Assert.DoesNotContain("boom", failed.Actual);
        var quiet = await Run(Broken, "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30,\"PageErrors\":\"ignore\"}");
        Assert.DoesNotContain(quiet.Checks, c => c.Name.StartsWith("Errors in the page", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failed_step_keeps_a_trace_and_names_it_and_a_passed_one_does_not()
    {
        if (!HasChrome) return;
        var root = Path.Combine(Path.GetTempPath(), "trace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var failed = await Run("await page.SetContentAsync(\"<p>x</p>\");\nawait page.Locator(\"#none\").ClickAsync(new() { Timeout = 500 });", "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30,\"Trace\":\"on failure\"}", root);
            Assert.False(failed.Succeeded);
            var trace = Assert.IsType<string>(failed.Outputs["trace"]);
            Assert.True(File.Exists(trace) && new FileInfo(trace).Length > 1000);
            Assert.Contains($"(trace: {trace})", failed.ErrorMessage);
            var passed = await Run("await page.SetContentAsync(\"<p>x</p>\");", "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30,\"Trace\":\"on failure\"}", root);
            Assert.True(passed.Succeeded, passed.ErrorMessage);
            Assert.False(passed.Outputs.ContainsKey("trace"));
            var always = await Run("await page.SetContentAsync(\"<p>x</p>\");", "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30,\"Trace\":\"always\"}", root);
            Assert.True(File.Exists(Assert.IsType<string>(always.Outputs["trace"])));
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    private static RecordedAction Click(string chosen, string other)
        => new("click", new RecordedLocator("css", chosen), Choices: [new(new RecordedLocator("css", chosen), "chosen", 1), new(new RecordedLocator("css", other), other, 1)]);

    [Fact]
    public void Healing_changes_the_statements_and_leaves_the_saved_ways_alone()
    {
        var script = "// tst-choices: page.Locator(\"#gone\")\nawait page.Locator(\"#gone\").ClickAsync();\nawait Assertions.Expect(page.Locator(\"#gone\")).ToBeVisibleAsync();\r\n";
        var healed = BrowserHealing.Apply(script, [("page.Locator(\"#gone\")", "page.Locator(\"#real\")")]);
        Assert.StartsWith("// tst-choices: page.Locator(\"#gone\")", healed);
        Assert.Contains("await page.Locator(\"#real\").ClickAsync();", healed);
        Assert.Contains("Expect(page.Locator(\"#real\"))", healed);
        Assert.Contains("\r\n", healed);
    }

    [Fact]
    public async Task A_run_that_needed_another_way_suggests_the_healed_script_and_update_replaces_the_template()
    {
        if (!HasChrome) return;
        var root = Path.Combine(Path.GetTempPath(), "heal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Templates"));
        var template = Path.Combine(root, "Templates", "login.cs");
        var script = "await page.SetContentAsync(\"<button id='real' onclick=\\\"document.title='clicked'\\\">Go</button>\");\n" + BrowserCode.Generate([Click("#gone", "#real")]);
        File.WriteAllText(template, script);
        try
        {
            var result = await Run(script, "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30}", root, template);
            Assert.True(result.Succeeded, result.ErrorMessage);
            var row = Assert.Single(result.Checks, c => c.Name.StartsWith("Locator healed", StringComparison.Ordinal));
            Assert.Contains("(healed script: ", row.Actual);
            var suggestion = BrowserHealing.SuggestionPath(template);
            Assert.Contains("page.Locator(\"#real\").ClickAsync()", File.ReadAllText(suggestion));
            Assert.Equal(script, File.ReadAllText(template));   // nothing changes before the person says yes
            BrowserHealing.Accept(suggestion);
            Assert.False(File.Exists(suggestion));
            Assert.Contains("page.Locator(\"#real\").ClickAsync()", File.ReadAllText(template));
            Assert.Single(Directory.GetFiles(Path.Combine(root, "Templates", ".backup")));
            // the healed script runs without needing another way
            var again = await Run(File.ReadAllText(template), "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30}", root, template);
            Assert.True(again.Succeeded, again.ErrorMessage);
            Assert.DoesNotContain(again.Checks, c => c.Name.StartsWith("Locator healed", StringComparison.Ordinal));
            // update: the template changes at once
            File.WriteAllText(template, script);
            var update = await Run(script, "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30,\"Heal\":\"update\"}", root, template);
            Assert.True(update.Succeeded, update.ErrorMessage);
            Assert.Contains("page.Locator(\"#real\").ClickAsync()", File.ReadAllText(template));
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }
}

/// <summary>API calls, page speed, accessibility, one-time codes and running on several screens.</summary>
public class BrowserBehindThePageTests
{
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    private static async Task<StepResult> Run(string script, string config)
    {
        var step = new RequestStep { StepName = "Web", StepType = StepType.Browser, StepConfig = config };
        return await new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest { Step = step, Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), TemplateText = script, CancellationToken = CancellationToken.None });
    }

    private const string Site = """
        await FakeResponse("site.test/api/orders", 201, "{\"data\":{\"id\":4711,\"items\":[{\"sku\":\"A-1\"}]}}");
        await FakeResponse("site.test/home", 200, "<html><head><title>Shop</title></head><body><h1>Shop</h1><img src='x.png'><input id='q'><button id='buy' onclick=\"fetch('https://site.test/api/orders', { method: 'POST', body: '{}' })\">Buy</button></body></html>", "text/html");
        await page.GotoAsync("https://site.test/home");

        """;

    [Fact]
    public async Task The_pages_api_calls_can_be_checked_and_a_value_taken_out_of_their_answer()
    {
        if (!HasChrome) return;
        var result = await Run(Site + """
            await ExpectResponse("api/orders", 201, "POST", async () => await page.Locator("#buy").ClickAsync());
            await ExpectResponse("api/orders", 500);
            await TakeFromResponse("orderId", "api/orders", "data.id");
            await TakeFromResponse("sku", "api/orders", "$.data.items[0].sku");
            await ExpectResponse("api/never", 200, timeoutMs: 300);
            """, "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30}");
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Contains(result.Checks, c => c.Passed && c.Name == "API POST api/orders answers 201");
        Assert.Contains(result.Checks, c => !c.Passed && c.Name == "API api/orders answers 500" && c.Actual.StartsWith("201 POST"));
        Assert.Contains(result.Checks, c => !c.Passed && c.Actual == "no such call");
        Assert.Equal("4711", Convert.ToString(result.Outputs["orderId"]));
        Assert.Equal("A-1", Convert.ToString(result.Outputs["sku"]));
    }

    [Fact]
    public async Task Page_speed_and_accessibility_are_measured_and_judged()
    {
        if (!HasChrome) return;
        var result = await Run(Site + """
            await PageSpeed("home", maxLoadMs: 60000, maxCls: 0.5);
            await CheckAccessibility("home");
            await CheckAccessibility("only-h1", within: "h1");
            """, "{\"Channel\":\"chrome\",\"TimeoutSeconds\":60,\"MeasureSpeed\":\"yes\"}");
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.True(Convert.ToDouble(result.Outputs["home.loadMs"]) > 0);
        Assert.Contains(result.Checks, c => c.Passed && c.Name == "home: page loaded within 60000 ms");
        Assert.True(result.Outputs.ContainsKey("speed.lcpMs"));   // MeasureSpeed: measured at the end as well
        Assert.Contains(result.Checks, c => !c.Passed && c.Name.StartsWith("home: accessibility · image-alt", StringComparison.Ordinal));
        Assert.Contains(result.Checks, c => !c.Passed && c.Name.StartsWith("home: accessibility · label", StringComparison.Ordinal));
        Assert.Contains(result.Checks, c => c.Passed && c.Name.StartsWith("only-h1: accessibility", StringComparison.Ordinal));
        var setting = await Run(Site, "{\"Channel\":\"chrome\",\"TimeoutSeconds\":60,\"Accessibility\":\"critical\"}");
        Assert.Contains(setting.Checks, c => !c.Passed && c.Name.Contains("image-alt", StringComparison.Ordinal));
    }

    [Fact]
    public void A_one_time_code_is_made_like_an_authenticator_app_and_found_in_a_mail()
    {
        // RFC 6238 test secret "12345678901234567890" at 59 seconds: 94287082 (8 digits)
        Assert.Equal("94287082", BrowserGlobals.Totp("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", 8, 30, DateTimeOffset.FromUnixTimeSeconds(59)));
        Assert.Equal("287082", BrowserGlobals.Totp("gezd gnbv gy3t qojq gezd gnbv gy3t qojq", 6, 30, DateTimeOffset.FromUnixTimeSeconds(59)));
        Assert.Throws<FormatException>(() => BrowserGlobals.Totp("not base32 1!"));
        Assert.Equal("480516", BrowserGlobals.FindCode("<p>Your code is <b>480516</b>.</p> Order 12", @"\b\d{6}\b"));
        Assert.Equal("AB-12", BrowserGlobals.FindCode("Code: AB-12 thanks", @"Code: (\S+)"));
        Assert.Null(BrowserGlobals.FindCode("nothing here", @"\b\d{6}\b"));
    }

    [Fact]
    public async Task A_code_comes_from_a_Mailpit_test_mail_server()
    {
        var port = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); port.Start(); var number = ((System.Net.IPEndPoint)port.LocalEndpoint).Port; port.Stop();
        using var server = new System.Net.HttpListener();
        server.Prefixes.Add($"http://127.0.0.1:{number}/");
        server.Start();
        _ = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                System.Net.HttpListenerContext c;
                try { c = await server.GetContextAsync(); } catch (Exception) { return; }
                var body = c.Request.Url!.AbsolutePath.StartsWith("/api/v1/search") ? "{\"messages\":[{\"ID\":\"m1\",\"Created\":\"" + DateTimeOffset.UtcNow.ToString("o") + "\"}]}" : "{\"Text\":\"Hello, your sign-in code is 731904.\"}";
                var bytes = System.Text.Encoding.UTF8.GetBytes(body);
                c.Response.ContentType = "application/json"; await c.Response.OutputStream.WriteAsync(bytes); c.Response.Close();
            }
        });
        var globals = new BrowserGlobals { Runtime = new ScriptRuntime(new LoadTestingTool.Domain.ExecutionContext(), null), page = null!, context = null!, browser = null! };
        Assert.Equal("731904", await globals.CodeFromTestMail($"http://127.0.0.1:{number}", "anna@test", waitSeconds: 5));
        server.Stop();
    }

    [Fact]
    public async Task One_step_runs_on_several_screens_and_says_which_one_failed()
    {
        if (!HasChrome) return;
        var script = "await page.SetContentAsync(\"<meta name='viewport' content='width=device-width'><p>x</p>\");\nvar width = await page.EvaluateAsync<int>(\"() => window.innerWidth\");\nawait Capture(\"width\", width);\nif (width < 500) throw new Exception(\"too narrow\");\nreturn width;";
        var result = await Run(script, "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30,\"Sizes\":\"1000x700, iPhone 13\"}");
        Assert.False(result.Succeeded, string.Join("; ", result.Outputs.Select(o => o.Key + "=" + System.Text.Json.JsonSerializer.Serialize(o.Value))));
        Assert.Equal(1000L, Convert.ToInt64(result.Outputs["1000x700.width"]));
        Assert.Contains("[iPhone 13] ", result.ErrorMessage);
        Assert.DoesNotContain("[1000x700]", result.ErrorMessage);
        Assert.Contains(result.Checks, c => !c.Passed && c.Name == "Ran on 2 combinations");
        var unknown = await Run(script, "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30,\"Device\":\"iPhone 99\"}");
        Assert.Contains("There is no device called 'iPhone 99'", unknown.ErrorMessage);
        Assert.Contains("iPhone 13", unknown.ErrorMessage);
        Assert.Empty(BrowserMatrix.Variants(new BrowserStepOptions()));
        Assert.Equal(4, BrowserMatrix.Variants(new BrowserStepOptions { Browsers = "chrome, msedge", Sizes = "800x600\niPad Mini" }).Count);
        Assert.Empty(BrowserMatrix.Variants(new BrowserStepOptions { Sizes = "800x600, 1024x768", StepThrough = "yes" }));
    }
}

public class BrowserToWebFlowTests
{
    [Fact]
    public async Task What_a_browser_step_sends_becomes_a_webflow_that_replays()
    {
        if (!File.Exists("/opt/google/chrome/chrome")) return;
        var root = Path.Combine(Path.GetTempPath(), "b2w-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var port = new Random().Next(40001, 50000);
        using var server = new System.Net.HttpListener();
        server.Prefixes.Add($"http://localhost:{port}/");
        server.Start();
        _ = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                System.Net.HttpListenerContext c;
                try { c = await server.GetContextAsync(); } catch (Exception) { return; }
                var html = c.Request.Url!.AbsolutePath == "/" ? "<html><head><title>Start</title></head><body><a id='go' href='/next?token=abc777'>go</a></body></html>" : "<html><head><title>Next</title></head><body>done</body></html>";
                c.Response.ContentType = "text/html"; var bytes = System.Text.Encoding.UTF8.GetBytes(html); c.Response.OutputStream.Write(bytes); c.Response.Close();
            }
        });
        try
        {
            var step = new RequestStep { StepName = "Web", StepType = StepType.Browser, StepConfig = "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30,\"SaveAsWebFlow\":\"shop-load\"}" };
            var script = $"await page.GotoAsync(\"http://localhost:{port}/\");\nawait page.Locator(\"#go\").ClickAsync();\nawait page.WaitForURLAsync(\"**/next**\");";
            var result = await new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest { Step = step, Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = root, TemplateText = script, CancellationToken = CancellationToken.None });
            Assert.True(result.Succeeded, result.ErrorMessage);
            var file = Assert.IsType<string>(result.Outputs["webflow"]);
            Assert.Equal(Path.Combine(root, "Templates", "shop-load.json"), file);
            var flow = LoadTestingTool.Execution.WebFlow.WebFlowDefinition.Parse(File.ReadAllText(file));
            Assert.Contains(flow.Requests, r => r.Url.Contains("token={{token}}", StringComparison.Ordinal));   // the value travels from the first page
            var replay = await new LoadTestingTool.Execution.WebFlow.WebFlowStepExecutor().ExecuteAsync(new StepExecutionRequest
            {
                Step = new RequestStep { StepName = "Load", StepType = StepType.WebFlow, StepConfig = "{\"WindowsSignIn\":\"no\"}" },
                Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = root, TemplateText = File.ReadAllText(file), CancellationToken = CancellationToken.None,
            });
            Assert.True(replay.Succeeded, replay.ErrorMessage);
        }
        finally { server.Stop(); try { Directory.Delete(root, true); } catch (IOException) { } }
    }
}

/// <summary>A hybrid load in one Browser step: the first row drives the browser, the others send its requests with their own values.</summary>
[Collection("Hybrid")]
public class HybridLoadTests
{
    [Fact]
    public async Task The_first_row_drives_the_browser_and_the_others_send_its_requests_as_their_own_users()
    {
        if (!File.Exists("/opt/google/chrome/chrome")) return;
        HybridLoad.Clear();
        var root = Path.Combine(Path.GetTempPath(), "hyb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Templates"));
        var port = new Random().Next(50001, 60000);
        var signedIn = new System.Collections.Concurrent.ConcurrentBag<string>();
        var ordersSeen = new System.Collections.Concurrent.ConcurrentBag<string>();
        using var server = new System.Net.HttpListener();
        server.Prefixes.Add($"http://localhost:{port}/");
        server.Start();
        _ = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                System.Net.HttpListenerContext c;
                try { c = await server.GetContextAsync(); } catch (Exception) { return; }
                var path = c.Request.Url!.AbsolutePath;
                string html;
                if (path == "/") html = "<html><head><title>Sign in</title></head><body><form method='post' action='/signin'><input name='user' id='user'><button id='go'>Sign in</button></form></body></html>";
                else if (path == "/signin")
                {
                    var user = new StreamReader(c.Request.InputStream).ReadToEnd().Split('=')[1];
                    signedIn.Add(user);
                    c.Response.AppendCookie(new System.Net.Cookie("sid", "S-" + user, "/"));
                    c.Response.StatusCode = 302; c.Response.RedirectLocation = "/orders"; c.Response.Close(); continue;
                }
                else if (path == "/orders" && c.Request.Cookies["sid"] is { } sid) { ordersSeen.Add(sid.Value); html = $"<html><head><title>Orders of {sid.Value[2..]}</title></head><body><a id='o' href='/orders/7'>Order 7</a></body></html>"; }
                else if (path == "/orders/7" && c.Request.Cookies["sid"] is not null) html = "<html><head><title>Order 7</title></head><body>ok</body></html>";
                else html = "<html><head><title>Sign in</title></head><body>who are you?</body></html>";
                c.Response.ContentType = "text/html"; var bytes = System.Text.Encoding.UTF8.GetBytes(html); c.Response.OutputStream.Write(bytes); c.Response.Close();
            }
        });
        try
        {
            var script = $"""
                await page.GotoAsync("http://localhost:{port}/");
                // tst-name: Fill in the user name
                await page.Locator("#user").FillAsync(Runtime.Text("user"));
                // tst-name: Sign in
                await page.Locator("#go").ClickAsync();
                await page.WaitForURLAsync("**/orders");
                // tst-name: Open order 7
                await page.Locator("#o").ClickAsync();
                await page.WaitForURLAsync("**/orders/7");
                """;
            var template = Path.Combine(root, "Templates", "shop.cs");
            File.WriteAllText(template, script);
            var step = new RequestStep { StepName = "Shop", StepType = StepType.Browser, StepConfig = "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30,\"HybridLoad\":\"yes\",\"HybridSla\":\"* 60000\"}" };
            Task<StepResult> Row(string id, string user)
            {
                var context = new LoadTestingTool.Domain.ExecutionContext();
                context.Set("user", user);
                return new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest { Step = step, Context = context, WorkspaceRoot = root, TemplateText = script, TemplatePath = template, RowLabel = "Load · " + id, CancellationToken = CancellationToken.None });
            }
            var first = Row("D1", "anna");
            await Task.Delay(300);   // the browser row takes the step first
            var loads = new[] { Row("D2", "bob"), Row("D3", "cid") };
            var results = await Task.WhenAll(loads.Prepend(first));
            Assert.All(results, r => Assert.True(r.Succeeded, r.ErrorMessage));
            Assert.Equal("browser user", results[0].Outputs["hybrid"]);
            Assert.Equal("load user", results[1].Outputs["hybrid"]);
            Assert.Equal(["anna", "bob", "cid"], signedIn.Order().ToArray());   // every load user signed in as its own row's user
            Assert.Contains("S-bob", ordersSeen);
            var saved = HybridLoad.SavedPath(new StepExecutionRequest { Step = step, Context = new(), WorkspaceRoot = root, TemplatePath = template, CancellationToken = default });
            var flow = LoadTestingTool.Execution.WebFlow.WebFlowDefinition.Parse(File.ReadAllText(saved));
            Assert.Contains(flow.Requests, r => r.Body?.Contains("{{user}}", StringComparison.Ordinal) == true);
            Assert.True(flow.Requests.Any(r => r.Transaction == "Sign in"), string.Join(" / ", flow.Requests.Select(r => r.Method + " " + r.Url + " = " + r.Transaction)));
            Assert.Contains(flow.Requests, r => r.Transaction == "Open order 7");
            Assert.Contains(flow.Requests, r => r.Transaction == "Open /");
            Assert.Contains(results[1].Checks, c => c.Passed && c.Name.StartsWith("Transaction “Sign in”", StringComparison.Ordinal));
            // a new run: the load users start at once with the saved requests
            HybridLoad.Clear();
            var quick = System.Diagnostics.Stopwatch.StartNew();
            HybridLoad.RunAsync(new StepExecutionRequest { Step = step, Context = new(), WorkspaceRoot = root, TemplateText = script, TemplatePath = template, RowLabel = "Load · D9", CancellationToken = CancellationToken.None }, new BrowserStepOptions(), _ => Task.FromResult(new StepResult())).Wait();   // D9 takes the browser part (a fake one here)
            var again = await Row("D4", "dan");
            Assert.True(again.Succeeded, again.ErrorMessage);
            Assert.Contains("dan", signedIn);
            Assert.True(quick.ElapsedMilliseconds < 10000);
        }
        finally { server.Stop(); HybridLoad.Clear(); try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    [Fact]
    public void A_row_can_sign_in_with_its_own_Windows_account_and_browsers_get_the_sites()
    {
        var account = LoadTestingTool.Execution.WebFlow.WebFlowSession.WindowsAccount(new Dictionary<string, object?> { ["WindowsUser"] = "CORP\\tester7", ["WindowsPassword"] = "pw" })!;
        Assert.Equal(("tester7", "CORP", "pw"), (account.UserName, account.Domain, account.Password));
        Assert.Null(LoadTestingTool.Execution.WebFlow.WebFlowSession.WindowsAccount(new Dictionary<string, object?> { ["user"] = "x" }));
        var chrome = BrowserLaunch.Options("chrome", true, null, false);
        BrowserLaunch.AddWindowsSignIn(chrome, "chrome", "*.corp.local; intranet");
        Assert.Contains("--auth-server-allowlist=*.corp.local,intranet", chrome.Args!);
        var firefox = BrowserLaunch.Options("firefox", true, null, false);
        BrowserLaunch.AddWindowsSignIn(firefox, "firefox", "*.corp.local");
        Assert.Contains(firefox.FirefoxUserPrefs!, p => p.Key == "network.negotiate-auth.trusted-uris" && Equals(p.Value, ".corp.local"));
    }
}
