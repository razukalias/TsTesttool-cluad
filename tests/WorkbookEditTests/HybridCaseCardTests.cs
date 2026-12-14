using System.Collections.Concurrent;
using System.Net;
using System.Text;
using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

/// <summary>
/// An old-ASP-like case site: saving a case card gives it a new id, a sub case card points at its parent, and the server only takes a sub case whose parent
/// was made in the same session. The browser row records it; the load users must each send their own new case's id. Several ways the id reaches the sub case form.
/// </summary>
[Collection("Hybrid")]
public class HybridCaseCardTests
{
    private sealed class CaseSite : IDisposable
    {
        private readonly HttpListener _server = new();
        private int _next = 4710;
        public readonly ConcurrentDictionary<int, string> CaseSession = new();
        public readonly ConcurrentBag<(int Parent, string Session)> SubCases = new();
        public readonly ConcurrentBag<string> Refused = new();
        public int Port { get; } = new Random().Next(50001, 60000);
        public string Variant { get; }

        public CaseSite(string variant)
        {
            Variant = variant;
            _server.Prefixes.Add($"http://localhost:{Port}/");
            _server.Start();
            _ = Task.Run(Loop);
        }

        private static string Page(string title, string body) => $"<html><head><title>{title}</title></head><body>{body}</body></html>";

        private async Task Loop()
        {
            while (_server.IsListening)
            {
                HttpListenerContext c;
                try { c = await _server.GetContextAsync(); } catch (Exception) { return; }
                try { Answer(c); } catch (Exception ex) { try { Write(c, 500, Page("Error", ex.Message)); } catch (Exception) { } }
            }
        }

        private static void Write(HttpListenerContext c, int status, string html, string type = "text/html")
        {
            c.Response.StatusCode = status; c.Response.ContentType = type;
            var bytes = Encoding.UTF8.GetBytes(html); c.Response.OutputStream.Write(bytes); c.Response.Close();
        }

        private static void Redirect(HttpListenerContext c, string to) { c.Response.StatusCode = 302; c.Response.RedirectLocation = to; c.Response.Close(); }

        private void Answer(HttpListenerContext c)
        {
            var session = c.Request.Cookies["ASPSESSIONIDQS"]?.Value;
            if (session is null) { session = Guid.NewGuid().ToString("N")[..16].ToUpperInvariant(); c.Response.AppendCookie(new Cookie("ASPSESSIONIDQS", session, "/")); }
            var path = c.Request.Url!.AbsolutePath;
            var form = c.Request.HttpMethod == "POST" ? System.Web.HttpUtility.ParseQueryString(new StreamReader(c.Request.InputStream).ReadToEnd()) : new System.Collections.Specialized.NameValueCollection();
            var query = System.Web.HttpUtility.ParseQueryString(c.Request.Url.Query);
            switch (path)
            {
                case "/case_new.asp":
                    if (Variant == "ajax")
                        Write(c, 200, Page("New case", "<input id='title'><button id='save' onclick=\"fetch('case_save.asp',{method:'POST',headers:{'Content-Type':'application/x-www-form-urlencoded'},body:'title='+encodeURIComponent(document.getElementById('title').value)}).then(r=>r.json()).then(j=>location.href='case.asp?id='+j.id)\">Save</button>"));
                    else Write(c, 200, Page("New case", "<form method='post' action='case_save.asp'><input id='title' name='title'><button id='save'>Save</button></form>"));
                    return;
                case "/case_save.asp":
                {
                    var id = Interlocked.Increment(ref _next);
                    CaseSession[id] = session;
                    if (Variant == "ajax") { Write(c, 200, $"{{\"id\":{id}}}", "application/json"); return; }
                    Redirect(c, "case.asp?id=" + id); return;
                }
                case "/case.asp":
                {
                    var id = query["id"];
                    var link = Variant switch
                    {
                        "button" => $"<input type='hidden' id='caseId' value='{id}'><button id='sub' onclick=\"location.href='subcase_new.asp?parent='+document.getElementById('caseId').value\">New sub case</button>",
                        "popup" => $"<button id='sub' onclick=\"window.open('subcase_new.asp?parent={id}','sub','width=600,height=400')\">New sub case</button>",
                        "frame" => $"<iframe id='subframe' src='subcase_new.asp?parent={id}'></iframe>",
                        _ => $"<a id='sub' href='subcase_new.asp?parent={id}'>New sub case</a>",
                    };
                    Write(c, 200, Page("Case " + id, $"<h1>Case</h1><table><tr><th>Case no</th><td>{id}</td></tr></table>{link}" + (query["sub"] is { } s ? $"<p id='done'>Sub case {s} saved</p>" : "")));
                    return;
                }
                case "/subcase_new.asp":
                    Write(c, 200, Page("New sub case", $"<form method='post' action='subcase_save.asp'{(Variant == "frame" ? " target='_top'" : "")}><input type='hidden' name='parentId' value='{query["parent"]}'><input id='subtitle' name='title'><button id='subsave'>Save sub case</button></form>"));
                    return;
                case "/subcase_save.asp":
                {
                    var parent = int.TryParse(form["parentId"], out var p) ? p : 0;
                    if (!CaseSession.TryGetValue(parent, out var owner) || owner != session)
                    {
                        Refused.Add($"parent {form["parentId"]} by {session}");
                        Write(c, 200, Page("New sub case", "<p class='err'>The parent case is not open in this session.</p>")); return;
                    }
                    SubCases.Add((parent, session));
                    Redirect(c, $"case.asp?id={parent}&sub={SubCases.Count}"); return;
                }
                default: Write(c, 404, Page("Not found", "no")); return;
            }
        }

        public void Dispose() { _server.Stop(); _server.Close(); }
    }

    private static string Script(int port, string variant)
    {
        var open = variant switch
        {
            "popup" => """
                var popup = await page.RunAndWaitForPopupAsync(async () => await page.Locator("#sub").ClickAsync());
                await popup.Locator("#subtitle").FillAsync("sub of " + Runtime.Text("user"));
                // tst-name: Save sub case
                await popup.Locator("#subsave").ClickAsync();
                await popup.WaitForURLAsync("**/case.asp?id=*&sub=*");
                """,
            "frame" => """
                await page.FrameLocator("#subframe").Locator("#subtitle").FillAsync("sub of " + Runtime.Text("user"));
                // tst-name: Save sub case
                await page.FrameLocator("#subframe").Locator("#subsave").ClickAsync();
                await page.WaitForURLAsync("**/case.asp?id=*&sub=*");
                """,
            _ => """
                await page.Locator("#sub").ClickAsync();
                await page.WaitForURLAsync("**/subcase_new.asp*");
                await page.Locator("#subtitle").FillAsync("sub of " + Runtime.Text("user"));
                // tst-name: Save sub case
                await page.Locator("#subsave").ClickAsync();
                await page.WaitForURLAsync("**/case.asp?id=*&sub=*");
                """,
        };
        return $$"""
            await page.GotoAsync("http://localhost:{{port}}/case_new.asp");
            await page.Locator("#title").FillAsync("case of " + Runtime.Text("user"));
            // tst-name: Save case
            await page.Locator("#save").ClickAsync();
            await page.WaitForURLAsync("**/case.asp?id=*");
            """ + "\n" + open;
    }

    private static async Task<(StepResult[] Results, CaseSite Site, string Flow)> Run(string variant)
    {
        HybridLoad.Clear();
        var root = Path.Combine(Path.GetTempPath(), "case-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Templates"));
        var site = new CaseSite(variant);
        var script = Script(site.Port, variant);
        var template = Path.Combine(root, "Templates", "cases.cs");
        File.WriteAllText(template, script);
        var step = new RequestStep { StepName = "Cases", StepType = StepType.Browser, StepConfig = "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30,\"HybridLoad\":\"yes\"}" };
        Task<StepResult> Row(string id, string user)
        {
            var context = new LoadTestingTool.Domain.ExecutionContext();
            context.Set("user", user);
            return new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest { Step = step, Context = context, WorkspaceRoot = root, TemplateText = script, TemplatePath = template, RowLabel = "Load · " + id, CancellationToken = CancellationToken.None });
        }
        var first = Row("D1", "anna");
        await Task.Delay(300);
        var results = await Task.WhenAll(new[] { Row("D2", "bob"), Row("D3", "cid") }.Prepend(first));
        var saved = HybridLoad.SavedPath(new StepExecutionRequest { Step = step, Context = new(), WorkspaceRoot = root, TemplatePath = template, CancellationToken = default });
        var flow = File.Exists(saved) ? File.ReadAllText(saved) : "(no flow)";
        HybridLoad.Clear();
        try { Directory.Delete(root, true); } catch (IOException) { }
        return (results, site, flow);
    }

    [Theory]
    [InlineData("redirect")]
    [InlineData("button")]
    [InlineData("popup")]
    [InlineData("frame")]
    [InlineData("ajax")]
    public async Task Every_load_user_makes_a_sub_case_under_its_own_new_case(string variant)
    {
        if (!File.Exists("/opt/google/chrome/chrome")) return;
        var (results, site, flow) = await Run(variant);
        using (site)
        {
            var report = $"variant {variant}\nrows: " + string.Join(" | ", results.Select(r => $"{(r.Succeeded ? "ok" : "FAIL")} {r.ErrorMessage}"))
                + $"\nsub cases: {site.SubCases.Count}, refused: {string.Join("; ", site.Refused)}\nflow:\n" + string.Join('\n', flow.Split('\n').Where(l => l.Contains("\"Url\"") || l.Contains("\"Body\"") || l.Contains("\"Pattern\"") || l.Contains("\"From\"")).Select(l => l.Trim()));
            Assert.True(site.Refused.IsEmpty && site.SubCases.Count == 3, report);
            Assert.All(site.SubCases, s => Assert.Equal(site.CaseSession[s.Parent], s.Session));
            Assert.All(results, r => Assert.True(r.Succeeded, report));
        }
    }
}

/// <summary>The same site as a mock server site with a database (Route wizard → Case cards): what the person can try in the program.</summary>
[Collection("Hybrid")]
public class MockCaseCardSiteTests
{
    [Theory]
    [InlineData("#save")]
    [InlineData("#save-script")]
    public async Task Every_load_user_saves_a_sub_case_under_its_own_case_on_the_mock_case_site(string saveButton)
    {
        if (!File.Exists("/opt/google/chrome/chrome")) return;
        HybridLoad.Clear();
        var root = Path.Combine(Path.GetTempPath(), "mcase-" + Guid.NewGuid().ToString("N"));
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
                await page.Locator("{{saveButton}}").ClickAsync();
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
            var first = Row("D1", "anna");
            await Task.Delay(300);
            var results = await Task.WhenAll(new[] { Row("D2", "bertil"), Row("D3", "cecilia") }.Prepend(first));
            using var http = new HttpClient();
            var report = await http.GetStringAsync($"http://localhost:{port}/casecards/report.asp");
            var saved = HybridLoad.SavedPath(new StepExecutionRequest { Step = step, Context = new(), WorkspaceRoot = root, TemplatePath = template, CancellationToken = default });
            var flow = File.Exists(saved) ? string.Join('\n', File.ReadAllLines(saved).Where(l => l.Contains("\"Url\"") || l.Contains("\"Body\"") || l.Contains("\"Pattern\"")).Select(l => l.Trim())) : "(no flow)";
            report += "\n" + flow + "\nrows: " + string.Join(" | ", results.Select(r => (r.Succeeded ? "ok " : "FAIL ") + r.ErrorMessage));
            Assert.All(results, r => Assert.True(r.Succeeded, r.ErrorMessage + "\n" + report));
            var cases = System.Text.Json.JsonDocument.Parse(report.Split('\n')[0]).RootElement.EnumerateArray().ToList();
            Assert.Equal(3, cases.Count);
            Assert.True(cases.All(c => c.GetProperty("subcases").GetInt32() == 1), report);
            Assert.Equal(4711, cases[0].GetProperty("id").GetInt32());
        }
        finally { host.Stop(); HybridLoad.Clear(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task A_sub_case_under_someone_elses_case_is_refused_with_a_normal_page()
    {
        var root = Path.Combine(Path.GetTempPath(), "mcase-" + Guid.NewGuid().ToString("N"));
        var servers = Path.Combine(root, "servers");
        LoadTestingTool.MockServer.MockCaseCardSite.EnsureDatabase(servers);
        var port = LoadTestingTool.MockServer.MockServerHost.FreePort();
        using var host = new LoadTestingTool.MockServer.MockServerHost(new LoadTestingTool.MockServer.MockServerConfig { Name = "cases", Port = port, Routes = LoadTestingTool.MockServer.MockCaseCardSite.Routes() }, servers);
        host.Start();
        try
        {
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            FormUrlEncodedContent Form(params (string, string)[] f) => new(f.Select(x => new KeyValuePair<string, string>(x.Item1, x.Item2)));
            var saved = await http.PostAsync($"http://localhost:{port}/casecards/case_save.asp", Form(("owner", "anna"), ("title", "Leak")));
            Assert.Equal(302, (int)saved.StatusCode);
            Assert.EndsWith("/casecards/case.asp?id=4711", saved.Headers.Location!.ToString());
            var script = await http.PostAsync($"http://localhost:{port}/casecards/case_save_script.asp", Form(("owner", "bertil"), ("title", "Crack")));
            Assert.Equal("{\"id\":4712}", await script.Content.ReadAsStringAsync());
            Assert.Contains("<td id='case-no'>4711</td>", await http.GetStringAsync($"http://localhost:{port}/casecards/case.asp?id=4711"));
            Assert.Contains("value='4711'", await http.GetStringAsync($"http://localhost:{port}/casecards/subcase_new.asp?parent=4711"));
            var wrong = await http.PostAsync($"http://localhost:{port}/casecards/subcase_save.asp", Form(("parentId", "4711"), ("owner", "bertil"), ("title", "Valve")));
            Assert.Equal(200, (int)wrong.StatusCode);
            Assert.Null(wrong.Headers.Location);
            Assert.Contains("The parent case 4711 is not yours", await wrong.Content.ReadAsStringAsync());
            var right = await http.PostAsync($"http://localhost:{port}/casecards/subcase_save.asp", Form(("parentId", "4711"), ("owner", "anna"), ("title", "Valve")));
            Assert.Equal(302, (int)right.StatusCode);
            Assert.Contains("\"subcases\":1", await http.GetStringAsync($"http://localhost:{port}/casecards/report.asp"));
        }
        finally { host.Stop(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(root, true); } catch (IOException) { } }
    }
}

[CollectionDefinition("Hybrid", DisableParallelization = true)]
public class HybridCollection;
