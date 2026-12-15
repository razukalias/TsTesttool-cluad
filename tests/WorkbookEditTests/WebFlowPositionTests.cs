using System.Text.Json.Nodes;
using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using LoadTestingTool.Execution.WebFlow;
using Xunit;

namespace WorkbookEditTests;

public class WebFlowPositionTests
{
    private static string AspPage(string caseRef, string diary, string docRef) => $$"""
        <HTML><HEAD><TITLE>TSTRKK 2026/{{diary}} &Auml;rende</TITLE>
        <SCRIPT Language="Javascript">
            var g_diaryref = 2;
            var g_caseref = {{caseRef}};
            function OnLoad() { location.href="/FileUploadApplication/?userId=rael02&CASEREF={{caseRef}}&DOCUMENTREF={{docRef}}&MULTIPLE=1"; }
        </SCRIPT></HEAD>
        <FRAME NAME="TOOLBAR_FRAME" SRC="/Asp/Form_T.asp?DIARYREF=2&CASEREF={{caseRef}}&CACHED=1">
        <table><tr><th>Diarienr</th><td>2026/{{diary}}</td></tr></table></HTML>
        """;

    [Fact]
    public void The_value_at_the_same_place_is_found_however_the_page_writes_it()
    {
        var recorded = AspPage("209359", "7937", "890504");
        var mine = AspPage("209360", "7938", "890505");
        Assert.Equal("209360", WebFlowPosition.Find(recorded, mine, "209359"));
        Assert.Equal("890505", WebFlowPosition.Find(recorded, mine, "890504"));
        Assert.Equal("2026/7938", WebFlowPosition.Find(recorded, mine, "2026/7937"));
        // other spacing and an extra line elsewhere do not matter
        var moved = "<!-- build 2 -->\n" + mine.Replace("var g_caseref = 209360;", "var g_caseref    =   209360;");
        Assert.Equal("209360", WebFlowPosition.Find(recorded, moved, "209359"));
    }

    [Fact]
    public void Nothing_is_taken_when_the_page_is_another_or_the_value_does_not_look_like_the_recorded_one()
    {
        var recorded = AspPage("209359", "7937", "890504");
        Assert.Null(WebFlowPosition.Find(recorded, "<html><title>Logga in</title><form>user</form></html>", "209359"));
        Assert.Null(WebFlowPosition.Find(recorded, AspPage("not a number", "7938", "890505"), "209359"));
        Assert.Null(WebFlowPosition.Find(recorded, AspPage("209360", "7938", "890505"), "nothere"));
    }
}

[Collection("Hybrid")]
public class HybridPositionRepairTests
{
    [Fact]
    public async Task Load_users_find_values_whose_patterns_no_longer_match_and_the_patterns_are_made_again()
    {
        if (!File.Exists("/opt/google/chrome/chrome")) return;
        HybridLoad.Clear();
        var root = Path.Combine(Path.GetTempPath(), "repair-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Templates"));
        var servers = Path.Combine(root, "servers");
        LoadTestingTool.MockServer.MockCaseCardSite.EnsureDatabase(servers);
        var port = LoadTestingTool.MockServer.MockServerHost.FreePort();
        using var host = new LoadTestingTool.MockServer.MockServerHost(new LoadTestingTool.MockServer.MockServerConfig { Name = "cases", Port = port, Routes = LoadTestingTool.MockServer.MockCaseCardSite.Routes() }, servers);
        host.Start();
        try
        {
            var script = $$"""
                await page.GotoAsync("http://localhost:{{port}}/casecards/case_new.asp");
                await page.Locator("#owner").FillAsync(Runtime.Text("owner"));
                await page.Locator("#title").FillAsync("Leak at " + Runtime.Text("owner"));
                // tst-name: Save case
                await page.Locator("#save").ClickAsync();
                await page.WaitForURLAsync("**/case.asp?id=*");
                await page.Locator("#new-sub").ClickAsync();
                await page.WaitForURLAsync("**/subcase_new.asp*");
                await page.Locator("#sub-owner").FillAsync(Runtime.Text("owner"));
                await page.Locator("#sub-title").FillAsync("Valve");
                // tst-name: Save sub case
                await page.Locator("#sub-save").ClickAsync();
                await page.WaitForURLAsync("**/case.asp?id=*&sub=*");
                """;
            var template = Path.Combine(root, "Templates", "cases.cs");
            File.WriteAllText(template, script);
            var step = new RequestStep { StepName = "Cases", StepType = StepType.Browser, StepConfig = "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30,\"HybridLoad\":\"yes\"}" };
            Task<StepResult> Row(string id, string owner)
            {
                var context = new LoadTestingTool.Domain.ExecutionContext();
                context.Set("owner", owner);
                return new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest { Step = step, Context = context, WorkspaceRoot = root, TemplateText = script, TemplatePath = template, RowLabel = "Load · " + id, CancellationToken = CancellationToken.None });
            }
            var first = await Row("D1", "anna");   // records the requests
            Assert.True(first.Succeeded, first.ErrorMessage);
            var saved = HybridLoad.SavedPath(new StepExecutionRequest { Step = step, Context = new(), WorkspaceRoot = root, TemplatePath = template, CancellationToken = default });
            // every body pattern broken, as if the site wrote its values another way since the recording
            var flow = JsonNode.Parse(File.ReadAllText(saved))!;
            var broken = 0;
            foreach (var take in flow["Requests"]!.AsArray().SelectMany(r => r!["Extract"]!.AsArray()).OfType<JsonObject>().Where(t => (string?)t["From"] == "body"))
            {
                take["Pattern"] = "NOT-ON-THE-PAGE([0-9]+)"; broken++;
            }
            Assert.True(broken > 0, File.ReadAllText(saved));
            File.WriteAllText(saved, flow.ToJsonString());
            HybridLoad.Clear();
            var browser = Row("D1", "anna");
            await Task.Delay(300);
            var load = await Task.WhenAll(Row("D2", "bertil"), Row("D3", "cecilia"));
            await browser;
            Assert.All(load, r => Assert.True(r.Succeeded, r.ErrorMessage));
            Assert.Contains(load, r => r.Outputs.ContainsKey("hybridRepaired"));
            Assert.DoesNotContain("NOT-ON-THE-PAGE", File.ReadAllText(saved));   // made again and saved
            using var http = new HttpClient();
            var cases = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync($"http://localhost:{port}/casecards/report.asp")).RootElement.EnumerateArray().ToList();
            Assert.True(cases.Where(c => c.GetProperty("owner").GetString() is "bertil" or "cecilia").All(c => c.GetProperty("subcases").GetInt32() == 1));
        }
        finally { host.Stop(); HybridLoad.Clear(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(root, true); } catch (IOException) { } }
    }
}
