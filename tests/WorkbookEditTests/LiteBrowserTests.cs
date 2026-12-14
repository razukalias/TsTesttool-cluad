using System.Collections.Concurrent;
using System.Net;
using System.Text;
using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using LoadTestingTool.Execution.WebFlow;
using Xunit;

namespace WorkbookEditTests;

public class WebFlowFormulaTests
{
    private static WebFlowSession Session() => WebFlowSession.For(new LoadTestingTool.Domain.ExecutionContext(), false, false);

    [Fact]
    public void Time_random_and_formula_values_are_made_for_every_user()
    {
        var session = Session();
        session.Values["parentId"] = "4711";
        var row = new Dictionary<string, object?> { ["owner"] = "anna", ["case no"] = "12" };
        Assert.Matches(@"^\d{14}$", session.Fill("{{$now:yyyyMMddHHmmss}}", row));
        Assert.Matches(@"^\d{4}-\d\d-\d\dT", session.Fill("{{$utcnow:yyyy-MM-ddTHH:mm}}", row));
        for (var i = 0; i < 20; i++) Assert.InRange(int.Parse(session.Fill("{{$random:1000-1002}}", row)), 1000, 1002);
        Assert.Throws<InvalidDataException>(() => session.Fill("{{$random:9-1}}", row));
        Assert.Equal("32977", session.Fill("{{= int.Parse(parentId) * 7 }}", row));
        Assert.Equal("4711-anna", session.Fill("x={{= parentId + \"-\" + owner }}", row)[2..]);
        Assert.Equal("12", session.Fill("{{= V(\"case no\") }}", row));
        Assert.Equal(session.Fill("{{= Md5(owner) }}", row), Convert.ToHexString(System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes("anna"))).ToLowerInvariant());
        Assert.Equal("4711%26x", session.Fill("{{= parentId + \"&x\" }}", row, "url"));
        var wrong = Assert.Throws<InvalidDataException>(() => session.Fill("{{= nothere + 1 }}", row));
        Assert.Contains("formula", wrong.Message);
    }

    [Fact]
    public void Hybrid_formulas_replace_the_browsers_value_in_every_field_of_that_name()
    {
        var flow = new WebFlowDefinition { Requests =
        [
            new WebFlowRequest { Method = "POST", Url = "https://app.local/save.asp", BodyType = "form", Body = "ts=20261214170001&title=x" },
            new WebFlowRequest { Method = "GET", Url = "https://app.local/check.asp?ts=20261214170001&id=4" },
        ] };
        var done = HybridLoad.ApplyFormulas(flow, "# a comment\nts = {{$now:yyyyMMddHHmmss}}\nnothing = 1\n");
        Assert.Equal(["formula ts = {{$now:yyyyMMddHHmmss}}: 2 field(s)"], done);
        Assert.Contains("ts={{$now:yyyyMMddHHmmss}}&title=x", flow.Requests[0].Body);
        Assert.Contains("ts={{$now:yyyyMMddHHmmss}}", flow.Requests[1].Url);
        Assert.Empty(HybridLoad.ApplyFormulas(flow, "ts = {{$now:yyyyMMddHHmmss}}"));   // already there
    }
}

[Collection("Hybrid")]
public class LiteBrowserTests
{
    private static string Script(int port) => $$"""
        await page.GotoAsync("http://localhost:{{port}}/casecards/case_new.asp");
        await page.Locator("#owner").FillAsync(Runtime.Text("owner"));
        await page.Locator("#title").FillAsync("Leak at " + Runtime.Text("owner"));
        // tst-name: Save case
        await page.Locator("#save-script").ClickAsync();
        await page.WaitForURLAsync("**/case.asp?id=*");
        await page.Locator("#new-sub").ClickAsync();
        await page.WaitForURLAsync("**/subcase_new.asp*");
        await page.Locator("#sub-owner").FillAsync(Runtime.Text("owner"));
        await page.Locator("#sub-title").FillAsync("Valve");
        // tst-name: Save sub case
        await page.Locator("#sub-save").ClickAsync();
        await page.WaitForURLAsync("**/case.asp?id=*&sub=*");
        """;

    private static async Task<(StepResult[] Results, string Report)> Run(string config, params string[] owners)
    {
        HybridLoad.Clear();
        var root = Path.Combine(Path.GetTempPath(), "lite-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Templates"));
        var servers = Path.Combine(root, "servers");
        LoadTestingTool.MockServer.MockCaseCardSite.EnsureDatabase(servers);
        var port = LoadTestingTool.MockServer.MockServerHost.FreePort();
        using var host = new LoadTestingTool.MockServer.MockServerHost(new LoadTestingTool.MockServer.MockServerConfig { Name = "cases", Port = port, Routes = LoadTestingTool.MockServer.MockCaseCardSite.Routes() }, servers);
        host.Start();
        try
        {
            var script = Script(port);
            var template = Path.Combine(root, "Templates", "cases.cs");
            File.WriteAllText(template, script);
            var step = new RequestStep { StepName = "Cases", StepType = StepType.Browser, StepConfig = config };
            Task<StepResult> Row(string id, string owner)
            {
                var context = new LoadTestingTool.Domain.ExecutionContext();
                context.Set("owner", owner);
                return new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest { Step = step, Context = context, WorkspaceRoot = root, TemplateText = script, TemplatePath = template, RowLabel = "Load · " + id, CancellationToken = CancellationToken.None });
            }
            var first = Row("D1", owners[0]);
            await Task.Delay(300);
            var results = await Task.WhenAll(owners.Skip(1).Select((o, i) => Row("D" + (i + 2), o)).Prepend(first));
            using var http = new HttpClient();
            return (results, await http.GetStringAsync($"http://localhost:{port}/casecards/report.asp"));
        }
        finally { host.Stop(); HybridLoad.Clear(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    private static void EveryOwnerHasItsSubCase(string report, int owners)
    {
        var cases = System.Text.Json.JsonDocument.Parse(report).RootElement.EnumerateArray().ToList();
        Assert.True(cases.Count == owners && cases.All(c => c.GetProperty("subcases").GetInt32() == 1), report);
    }

    [Fact]
    public async Task Every_row_runs_the_script_in_a_shared_lite_browser()
    {
        if (!File.Exists("/opt/google/chrome/chrome")) return;
        await LiteBrowsers.CloseAllAsync();
        var (results, report) = await Run("{\"Channel\":\"chrome\",\"TimeoutSeconds\":30,\"LiteBrowser\":\"yes\",\"LiteUsersPerChrome\":2}", "anna", "bertil", "cecilia", "david");
        Assert.All(results, r => Assert.True(r.Succeeded, r.ErrorMessage + "\n" + report));
        Assert.All(results, r => Assert.StartsWith("shared headless browser", r.Outputs["liteBrowser"]!.ToString()));
        EveryOwnerHasItsSubCase(report, 4);
        Assert.Equal(2, LiteBrowsers.Processes);   // two rows per browser process
        await LiteBrowsers.CloseAllAsync();
        Assert.Equal(0, LiteBrowsers.Processes);
    }

    [Fact]
    public async Task Hybrid_load_with_two_browser_users_runs_the_second_row_as_a_lite_browser()
    {
        if (!File.Exists("/opt/google/chrome/chrome")) return;
        var (results, report) = await Run("{\"Channel\":\"chrome\",\"TimeoutSeconds\":30,\"HybridLoad\":\"yes\",\"HybridBrowserUsers\":2}", "anna", "bertil", "cecilia", "david");
        Assert.All(results, r => Assert.True(r.Succeeded, r.ErrorMessage + "\n" + report));
        Assert.Equal("browser user", results[0].Outputs["hybrid"]);
        Assert.Equal(1, results.Count(r => Equals(r.Outputs["hybrid"], "lite browser user")));
        Assert.Equal(2, results.Count(r => Equals(r.Outputs["hybrid"], "load user")));
        EveryOwnerHasItsSubCase(report, 4);
        await LiteBrowsers.CloseAllAsync();
    }

    [Fact]
    public async Task A_lite_browser_does_not_load_pictures_fonts_and_styles_unless_asked()
    {
        if (!File.Exists("/opt/google/chrome/chrome")) return;
        var hits = new ConcurrentBag<string>();
        var port = new Random().Next(50001, 60000);
        using var server = new HttpListener();
        server.Prefixes.Add($"http://localhost:{port}/");
        server.Start();
        _ = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                HttpListenerContext c;
                try { c = await server.GetContextAsync(); } catch (Exception) { return; }
                hits.Add(c.Request.Url!.AbsolutePath);
                var html = c.Request.Url.AbsolutePath == "/" ? "<html><head><title>Pic</title><link rel='stylesheet' href='/s.css'></head><body><img src='/p.png'><script src='/a.js'></script><p id='t'>hi</p></body></html>" : "";
                c.Response.ContentType = c.Request.Url.AbsolutePath.EndsWith(".css") ? "text/css" : c.Request.Url.AbsolutePath.EndsWith(".js") ? "text/javascript" : "text/html";
                var bytes = Encoding.UTF8.GetBytes(html); c.Response.OutputStream.Write(bytes); c.Response.Close();
            }
        });
        try
        {
            async Task Once(string resources)
            {
                var step = new RequestStep { StepName = "Pic", StepType = StepType.Browser, StepConfig = "{\"Channel\":\"chrome\",\"TimeoutSeconds\":20,\"LiteBrowser\":\"yes\",\"LiteResources\":\"" + resources + "\"}" };
                var script = $"await page.GotoAsync(\"http://localhost:{port}/\"); await page.Locator(\"#t\").WaitForAsync();";
                var r = await new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest { Step = step, Context = new(), WorkspaceRoot = Path.GetTempPath(), TemplateText = script, RowLabel = "Load · D1", CancellationToken = CancellationToken.None });
                Assert.True(r.Succeeded, r.ErrorMessage);
            }
            await Once("no");
            Assert.Contains("/a.js", hits); Assert.DoesNotContain("/p.png", hits); Assert.DoesNotContain("/s.css", hits);
            hits.Clear();
            await Once("yes");
            Assert.Contains("/p.png", hits); Assert.Contains("/s.css", hits);
        }
        finally { server.Stop(); await LiteBrowsers.CloseAllAsync(); }
    }
}
