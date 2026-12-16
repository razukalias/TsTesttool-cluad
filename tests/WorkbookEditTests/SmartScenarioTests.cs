using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using LoadTestingTool.Execution.LocalAi;
using LoadTestingTool.Execution.WebFlow;
using Xunit;
using Xunit.Abstractions;

namespace WorkbookEditTests;

/// <summary>
/// A case site that makes the smart parts work: the local AI's choice among several values, the explanation of failures, the suggestions (time stamps,
/// GUIDs, the Windows user), the noise finder and my changes to the recorded requests. The first session is the browser user (it records); the site can
/// treat the load users (all other sessions) differently, as a real server under load does.
/// </summary>
public sealed class SmartSite : IDisposable
{
    private readonly HttpListener _server = new();
    private int _next = 4710;
    private string? _browser;
    public readonly ConcurrentDictionary<int, string> CaseSession = new();
    public readonly ConcurrentBag<(int Parent, string Session)> SubCases = new();
    public readonly ConcurrentBag<string> Refused = new();
    public readonly ConcurrentDictionary<string, int> Hits = new();   // "session path" → count
    private readonly ConcurrentDictionary<string, bool> _tokens = new();
    public int Port { get; } = new Random().Next(50001, 60000);

    /// <summary>The case page shows the office's newest case of someone else first, with the same kind of link (the pattern's first match is the wrong case).</summary>
    public bool Busy { get; set; }
    /// <summary>The new case form adds a time stamp, a date, a GUID (used once) and the Windows user by script.</summary>
    public bool Stamps { get; set; }
    /// <summary>Pages pull a style, a script, a picture, a keep-alive, a tracking call and an empty frame.</summary>
    public bool Noisy { get; set; }
    /// <summary>The sub case form sends check = the parent's number backwards, made by script; the server checks it.</summary>
    public bool Reversed { get; set; }
    /// <summary>How the site fails the load users (not the browser): signin, error500, slow, or none.</summary>
    public string FailLoadUsers { get; set; } = "none";

    public SmartSite()
    {
        _server.Prefixes.Add($"http://localhost:{Port}/");
        _server.Start();
        _ = Task.Run(Loop);
    }

    /// <summary>A new run: its first session is the browser user again.</summary>
    public void NewRun() { _browser = null; Hits.Clear(); Refused.Clear(); }

    /// <summary>Hits of the load users: sessions that never fetched the picture (a browser fetches it, the load users do not fetch page resources).</summary>
    public int HitsOf(string path)
    {
        var browsers = Hits.Keys.Where(k => k.EndsWith(" /img/logo.png", StringComparison.Ordinal)).Select(k => k.Split(' ')[0]).ToHashSet();
        return Hits.Where(h => h.Key.EndsWith(" " + path, StringComparison.Ordinal) && !browsers.Contains(h.Key.Split(' ')[0])).Sum(h => h.Value);
    }

    private string Page(string title, string body)
    {
        var head = Noisy ? "<link rel='stylesheet' href='/css/site.css'><script src='/js/app.js'></script>" : "";
        var tail = Noisy ? "<img src='/img/logo.png'><iframe src='/emptypage.asp' style='display:none'></iframe><script>fetch('/keepalive.asp');fetch('/collect?e=view');</script>" : "";
        return $"<html><head><title>{title}</title>{head}</head><body>{body}{tail}</body></html>";
    }

    private async Task Loop()
    {
        while (_server.IsListening)
        {
            HttpListenerContext c;
            try { c = await _server.GetContextAsync(); } catch (Exception) { return; }
            _ = Task.Run(async () => { try { await Answer(c); } catch (Exception ex) { try { Write(c, 500, "<html><title>Error</title>" + WebUtility.HtmlEncode(ex.Message) + "</html>"); } catch (Exception) { } } });
        }
    }

    private static void Write(HttpListenerContext c, int status, string text, string type = "text/html")
    {
        c.Response.StatusCode = status; c.Response.ContentType = type;
        var bytes = Encoding.UTF8.GetBytes(text); c.Response.OutputStream.Write(bytes); c.Response.Close();
    }

    private static void Redirect(HttpListenerContext c, string to) { c.Response.StatusCode = 302; c.Response.RedirectLocation = to; c.Response.Close(); }

    private async Task Answer(HttpListenerContext c)
    {
        var session = c.Request.Cookies["ASPSESSIONIDQS"]?.Value;
        if (session is null) { session = Guid.NewGuid().ToString("N")[..16].ToUpperInvariant(); c.Response.AppendCookie(new Cookie("ASPSESSIONIDQS", session, "/")); }
        Interlocked.CompareExchange(ref _browser, session, null);
        var loadUser = session != _browser;
        var path = c.Request.Url!.AbsolutePath;
        Hits.AddOrUpdate(session + " " + path, 1, (_, n) => n + 1);
        var form = c.Request.HttpMethod == "POST" ? System.Web.HttpUtility.ParseQueryString(new StreamReader(c.Request.InputStream).ReadToEnd()) : new System.Collections.Specialized.NameValueCollection();
        var query = System.Web.HttpUtility.ParseQueryString(c.Request.Url.Query);
        switch (path)
        {
            case "/css/site.css": Write(c, 200, "body{font-family:Arial}", "text/css"); return;
            case "/js/app.js": Write(c, 200, "window.app=1;", "application/javascript"); return;
            case "/img/logo.png": Write(c, 200, "png", "image/png"); return;
            case "/keepalive.asp": Write(c, 200, "ok", "text/plain"); return;
            case "/collect": Write(c, 204, ""); return;
            case "/emptypage.asp": Write(c, 200, "<html><body></body></html>"); return;
            case "/case_new.asp":
            {
                var stamps = Stamps
                    ? $"<input type='hidden' name='ts' id='ts'><input type='hidden' name='stamp' id='stamp'><input type='hidden' name='token' id='token'><label>Handled by <input id='who' name='user'></label>"
                    : "";
                var script = Stamps
                    ? "<script>document.getElementById('f').onsubmit=function(){var d=new Date();document.getElementById('ts').value=Math.floor(d.getTime()/1000);"
                      + "var p=function(n){return (n<10?'0':'')+n};document.getElementById('stamp').value=d.getFullYear()+'-'+p(d.getMonth()+1)+'-'+p(d.getDate())+'T'+p(d.getHours())+':'+p(d.getMinutes())+':'+p(d.getSeconds());"
                      + "document.getElementById('token').value=crypto.randomUUID();};</script>"
                    : "";
                Write(c, 200, Page("New case", $"<form id='f' method='post' action='case_save.asp'>{stamps}<input id='title' name='title'><button id='save'>Save</button></form>{script}"));
                return;
            }
            case "/case_save.asp":
            {
                if (loadUser && FailLoadUsers == "error500") { Write(c, 500, "<html><title>Server error</title>Internal error</html>"); return; }
                if (Stamps && (form["token"] is not { Length: > 0 } token || !_tokens.TryAdd(token, true)))
                {
                    Refused.Add($"token {form["token"]} used again by {session}");
                    Write(c, 200, Page("New case", "<p class='err'>This form was already sent.</p>")); return;
                }
                var id = Interlocked.Increment(ref _next);
                CaseSession[id] = session;
                // a busy old site keeps the new case in the session and opens "the case" without its number in the address
                Redirect(c, Busy ? "case.asp" : "case.asp?id=" + id); return;
            }
            case "/case.asp":
            {
                if (loadUser && FailLoadUsers == "signin") { Write(c, 200, Page("Logga in", "<form><input name='u'><input name='p' type='password'><button>Logga in</button></form>")); return; }
                if (loadUser && FailLoadUsers == "slow") await Task.Delay(4000);
                var id = query["id"] ?? CaseSession.Where(x => x.Value == session).Select(x => x.Key).DefaultIfEmpty().Max().ToString();
                // a colleague's newest case first, in the same markup (old sites repeat the same table, ids and all)
                var news = Busy && CaseSession.Where(x => x.Value != session).Select(x => x.Key).DefaultIfEmpty().Max() is var other and > 0
                    ? $"<table class='news'><tr><th>Case no</th><td id='no'>{other}</td></tr></table>"
                    : "";
                Write(c, 200, Page(Busy ? "Case card" : "Case " + id, $"{news}<h1>Case card</h1><table><tr><th>Case no</th><td id='no'>{id}</td></tr></table><p><a id='sub' href='subcase_new.asp?parent={id}'>New sub case</a></p>"
                    + (query["sub"] is { } s ? $"<p id='done'>Sub case {s} saved</p>" : "")));
                return;
            }
            case "/subcase_new.asp":
            {
                var check = Reversed ? "<input type='hidden' name='check' id='check'><script>document.getElementById('f').onsubmit=function(){document.getElementById('check').value=document.getElementById('pid').value.split('').reverse().join('');};</script>" : "";
                Write(c, 200, Page("New sub case", $"<form id='f' method='post' action='subcase_save.asp'><input type='hidden' id='pid' name='parentId' value='{query["parent"]}'><input id='subtitle' name='title'><button id='subsave'>Save sub case</button>{check}</form>"));
                return;
            }
            case "/subcase_save.asp":
            {
                var parent = int.TryParse(form["parentId"], out var p) ? p : 0;
                var why = !CaseSession.TryGetValue(parent, out var owner) || owner != session ? "The parent case is not yours."
                    : Reversed && form["check"] != new string((form["parentId"] ?? "").Reverse().ToArray()) ? "The check number is wrong."
                    : null;
                if (why is not null)
                {
                    Refused.Add($"{why} parent {form["parentId"]} check {form["check"]} by {session}");
                    Write(c, 200, Page("New sub case", $"<p class='err'>{why}</p>")); return;
                }
                SubCases.Add((parent, session));
                Redirect(c, $"case.asp?id={parent}&sub={SubCases.Count}"); return;
            }
            default: Write(c, 404, "<html><title>Not found</title></html>"); return;
        }
    }

    public void Dispose() { _server.Stop(); _server.Close(); }
}

[Collection("Hybrid")]
public class SmartScenarioTests(ITestOutputHelper output)
{
    private static bool NoChrome => !File.Exists("/opt/google/chrome/chrome");

    private static string Script(int port) => $$"""
        await page.GotoAsync("http://localhost:{{port}}/case_new.asp");
        await page.Locator("#title").FillAsync("case of " + Runtime.Text("user"));
        if (await page.Locator("#who").CountAsync() > 0) await page.Locator("#who").FillAsync(System.Environment.UserName);   // the person types their Windows user
        // tst-name: Save case
        await page.Locator("#save").ClickAsync();
        await page.WaitForURLAsync("**/case.asp*");
        await page.Locator("#sub").ClickAsync();
        await page.WaitForURLAsync("**/subcase_new.asp*");
        await page.Locator("#subtitle").FillAsync("sub of " + Runtime.Text("user"));
        // tst-name: Save sub case
        await page.Locator("#subsave").ClickAsync();
        await page.WaitForURLAsync("**/case.asp?id=*&sub=*");
        """;

    private sealed class Workspace : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "smart-" + Guid.NewGuid().ToString("N"));
        public Workspace() => Directory.CreateDirectory(Path.Combine(Root, "Templates"));
        public void Dispose() { HybridLoad.Clear(); try { Directory.Delete(Root, true); } catch (IOException) { } }
    }

    /// <summary>One hybrid run: row 1 is the browser user (anna), the others replay. Returns the rows and the saved requests.</summary>
    private static async Task<(StepResult[] Rows, WebFlowDefinition? Flow)> Run(Workspace ws, SmartSite site, string config, params string[] loadUsers)
    {
        HybridLoad.Clear();
        site.NewRun();
        var script = Script(site.Port);
        var template = Path.Combine(ws.Root, "Templates", "cases.cs");
        File.WriteAllText(template, script);
        var step = new RequestStep { StepName = "Cases", StepType = StepType.Browser, StepConfig = config };
        Task<StepResult> Row(string id, string user)
        {
            var context = new LoadTestingTool.Domain.ExecutionContext();
            context.Set("user", user);
            return new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest { Step = step, Context = context, WorkspaceRoot = ws.Root, TemplateText = script, TemplatePath = template, RowLabel = "Load · " + id, CancellationToken = CancellationToken.None });
        }
        var first = Row("D1", "anna");
        await Task.Delay(300);
        var rows = await Task.WhenAll(loadUsers.Select((u, i) => Row("D" + (i + 2), u)).Prepend(first));
        var saved = HybridLoad.SavedPath(new StepExecutionRequest { Step = step, Context = new(), WorkspaceRoot = ws.Root, TemplatePath = template, CancellationToken = default });
        HybridLoad.Clear();
        return (rows, File.Exists(saved) ? WebFlowDefinition.Parse(File.ReadAllText(saved)) : null);
    }

    private const string Hybrid = "\"Channel\":\"chrome\",\"TimeoutSeconds\":30,\"HybridLoad\":\"yes\"";

    private static string Report(StepResult[] rows, SmartSite site) =>
        "rows: " + string.Join(" | ", rows.Select(r => (r.Succeeded ? "ok " : "FAIL ") + r.ErrorMessage)) + $"\nsub cases {site.SubCases.Count}, refused: {string.Join("; ", site.Refused)}";

    /// <summary>The local AI setting for a test (a file of its own), put back afterwards.</summary>
    private sealed class AiSetting : IDisposable
    {
        private readonly string _before = LocalAiSettings.FilePath;
        public AiSetting(LocalAiMode mode)
        {
            LocalAiSettings.FilePath = Path.Combine(Path.GetTempPath(), "local-ai-" + Guid.NewGuid().ToString("N") + ".json");
            new LocalAiSettings { Mode = mode, KeepExamples = true }.Save();
        }
        public void Dispose() { try { File.Delete(LocalAiSettings.FilePath); } catch (IOException) { } LocalAiSettings.FilePath = _before; }
    }

    // 1. Picking the right value: the case page shows a colleague's case first, with the same kind of link
    [Fact]
    public async Task The_local_AI_picks_the_users_own_case_where_the_pattern_finds_a_colleagues_case_first()
    {
        if (NoChrome) return;
        // without the local AI: the pattern's first match is the colleague's case, and the server refuses the sub case
        using (var ws = new Workspace())
        using (var site = new SmartSite { Busy = true })
        using (new AiSetting(LocalAiMode.Off))
        {
            var (rows, offFlow) = await Run(ws, site, "{" + Hybrid + "}", "bob", "cid");
            output.WriteLine("AI off: " + Report(rows, site));
            output.WriteLine(string.Join("\n", offFlow!.Requests.SelectMany(r => r.Extract.Select(e => $"{r.Method} {r.Url}: {e.Name} {e.From} {e.Pattern}"))));
            Assert.Contains(rows.Skip(1), r => !r.Succeeded);
            Assert.NotEmpty(site.Refused);
        }
        // with it: every load user's sub case is under its own case, the choice is noted, and the choices become examples it learns from
        using (var ws = new Workspace())
        using (var site = new SmartSite { Busy = true })
        using (new AiSetting(LocalAiMode.Linking))
        {
            var (rows, flow) = await Run(ws, site, "{" + Hybrid + "}", "bob", "cid");
            var report = Report(rows, site);
            output.WriteLine("AI on: " + report);
            Assert.True(site.Refused.IsEmpty && site.SubCases.Count == 3, report);
            Assert.All(site.SubCases, s => Assert.Equal(site.CaseSession[s.Parent], s.Session));
            Assert.All(rows, r => Assert.True(r.Succeeded, report));
            var log = string.Join("\n", rows.Skip(1).Select(r => r.ResponseText));   // the load users' request lines (step details)
            Assert.Contains("chosen by the local AI among", log);
            var examples = LinkClassifier.Examples(ws.Root);
            Assert.NotEmpty(examples);
            var before = LinkClassifier.For(ws.Root);
            var (count, right) = LinkClassifier.TrainInstance(ws.Root);
            Assert.Equal(count, right);   // after training it picks the right one in every example
            var trained = LinkClassifier.For(ws.Root);
            var sample = examples[0];
            double Sure(LinkClassifier m) => m.Probability(sample.Candidates.Single(c => c.Value == sample.Right).F);
            output.WriteLine($"sure before {Sure(before):0.000}, after {Sure(trained):0.000} on {count} examples");
            Assert.True(Sure(trained) > 0.5);   // still sure of the right one (few examples move it little either way)
        }
    }

    // 2. Why rows failed: the site fails the load users in different ways
    [Theory]
    [InlineData("signin", "sign-in page", "the server")]
    [InlineData("error500", "the server failed (500)", "the server")]
    [InlineData("slow", "no answer in time", "the server")]
    [InlineData("wrongvalue", "a save the server did not take", "your test")]
    public async Task Why_rows_failed_names_the_cause_and_whose_it_is(string failure, string cause, string whose)
    {
        if (NoChrome) return;
        using var ws = new Workspace();
        using var site = new SmartSite { FailLoadUsers = failure, Busy = failure == "wrongvalue" };
        using var ai = new AiSetting(LocalAiMode.Off);
        var (rows, _) = await Run(ws, site, "{" + Hybrid + ",\"RequestTimeoutSeconds\":2}", "bob", "cid");
        output.WriteLine(Report(rows, site));
        Assert.True(rows[0].Succeeded, rows[0].ErrorMessage);   // the browser user is not touched
        var failed = rows.Skip(1).Where(r => !r.Succeeded).Select((r, i) => ($"D{i + 2}", "Cases", r.ErrorMessage ?? string.Empty)).ToList();
        Assert.Equal(2, failed.Count);
        var groups = FailureExplainer.Explain(failed);
        foreach (var g in groups) output.WriteLine($"{g.Count}× {g.Where} · {g.Cause} · {g.Whose}");
        var group = Assert.Single(groups);
        output.WriteLine($"{group.Where} · {group.Cause} · {group.Whose} · {group.Suggestion}");
        Assert.Equal(2, group.Count);
        Assert.Contains(cause, group.Cause);
        Assert.Equal(whose, group.Whose);
        Assert.StartsWith("request ", group.Where);
    }

    // 3. Suggestions: the page makes a time stamp, a date, a GUID and sends the Windows user
    [Fact]
    public async Task The_suggestions_find_what_the_page_makes_and_with_them_the_load_users_pass()
    {
        if (NoChrome) return;
        using var ws = new Workspace();
        using var site = new SmartSite { Stamps = true };
        using var ai = new AiSetting(LocalAiMode.Off);
        var (rows, flow) = await Run(ws, site, "{" + Hybrid + "}", "bob", "cid");
        output.WriteLine("without: " + Report(rows, site));
        Assert.Contains(rows.Skip(1), r => !r.Succeeded);   // the GUID is sent again: refused
        Assert.NotNull(flow);
        var suggestions = flow!.Suggestions.ToDictionary(s => s.Field, s => s.Formula);
        output.WriteLine(string.Join("\n", flow.Suggestions.Select(s => $"{s.Field} = {s.Formula}  ({s.Why})")));
        Assert.Equal("{{$unixtime}}", suggestions["ts"]);
        Assert.Equal("{{$now:yyyy-MM-ddTHH:mm:ss}}", suggestions["stamp"]);
        Assert.Equal("{{$guid}}", suggestions["token"]);
        Assert.Equal("{{WindowsUser}}", suggestions["user"]);

        // Use all (but the Windows user: these rows all run as this PC's user)
        var formulas = string.Join("\\n", flow.Suggestions.Where(s => s.Field != "user").Select(s => $"{s.Field} = {s.Formula}"));
        site.Refused.Clear();
        var (again, _) = await Run(ws, site, "{" + Hybrid + ",\"HybridFormulas\":\"" + formulas + "\"}", "bob", "cid");
        var report = Report(again, site);
        output.WriteLine("with: " + report);
        Assert.All(again, r => Assert.True(r.Succeeded, report));
        Assert.Empty(site.Refused);
    }

    // 4. Noise: background calls, an empty frame, styles and pictures; never a save or a request a value comes from
    [Fact]
    public async Task The_noise_finder_names_the_background_calls_and_leaving_them_out_keeps_the_flow_working()
    {
        if (NoChrome) return;
        using var ws = new Workspace();
        using var site = new SmartSite { Noisy = true };
        using var ai = new AiSetting(LocalAiMode.Off);
        var (rows, flow) = await Run(ws, site, "{" + Hybrid + "}", "bob", "cid");
        output.WriteLine(Report(rows, site));
        Assert.NotNull(flow);
        output.WriteLine(string.Join("\n", flow!.Noise.Select(n => $"{n.Path} ×{n.Count} ({n.Why})")));
        var noise = flow.Noise.Select(n => n.Path).ToList();
        Assert.Contains("/keepalive.asp", noise);
        Assert.Contains("/collect", noise);
        Assert.Contains("/emptypage.asp", noise);
        Assert.DoesNotContain(noise, p => p.Contains("save", StringComparison.OrdinalIgnoreCase));
        var linkedPaths = flow.Requests.Where(r => r.Extract.Count > 0).Select(r => WebFlowChanges.PathOf(r.Url)).ToList();
        Assert.DoesNotContain(noise, linkedPaths.Contains);
        Assert.True(site.HitsOf("/keepalive.asp") > 0, "the load users sent the keep-alive before it was left out");

        // Use all: the load users no longer send them, and still make their sub cases
        site.Hits.Clear();
        var leaveOut = string.Join("\\n", noise);
        var (again, _) = await Run(ws, site, "{" + Hybrid + ",\"HybridLeaveOut\":\"" + leaveOut + "\"}", "bob", "cid");
        var report = Report(again, site);
        output.WriteLine(report);
        Assert.All(again, r => Assert.True(r.Succeeded, report));
        Assert.Equal(0, site.HitsOf("/keepalive.asp"));
        Assert.Equal(0, site.HitsOf("/collect"));
        Assert.Equal(0, site.HitsOf("/emptypage.asp"));
        Assert.True(site.HitsOf("/subcase_save.asp") >= 2);
    }

    // 5. My changes: a value the page's script makes from another value; fixed once in View requests, kept for every new recording
    [Fact]
    public async Task My_change_fixes_a_value_the_page_makes_and_is_used_again_on_a_new_recording()
    {
        if (NoChrome) return;
        using var ws = new Workspace();
        using var site = new SmartSite { Reversed = true };
        using var ai = new AiSetting(LocalAiMode.Off);
        var (rows, flow) = await Run(ws, site, "{" + Hybrid + "}", "bob", "cid");
        output.WriteLine("without: " + Report(rows, site));
        Assert.Contains(rows.Skip(1), r => !r.Succeeded);
        Assert.Contains(site.Refused, r => r.StartsWith("The check number is wrong", StringComparison.Ordinal));

        // what the person does in View requests: the body of the sub case save gets check = the parent's number backwards
        var save = WebFlowChanges.Keys(flow!.Requests).Single(k => k.Request.Method == "POST" && k.Path == "/subcase_save.asp");
        var parent = Regex.Match(save.Request.Body ?? "", @"parentId=\{\{(\w+)\}\}") is { Success: true } m ? m.Groups[1].Value : throw new Xunit.Sdk.XunitException("parentId is not linked: " + save.Request.Body);
        var body = Regex.Replace(save.Request.Body!, @"check=\d+", "check={{= new string(" + parent + ".Reverse().ToArray()) }}");
        output.WriteLine("my change: " + body);
        var changes = WebFlowChanges.ToJson([new WebFlowChange { Method = "POST", Path = save.Path, Nth = save.Nth, Body = body }]);
        var json = System.Text.Json.JsonSerializer.Serialize(changes);

        // a new recording (the load users wait for it): the change goes on it, and every load user passes
        site.Refused.Clear();
        var (again, newFlow) = await Run(ws, site, "{" + Hybrid + ",\"HybridStart\":\"new recording\",\"RequestChanges\":" + json + "}", "bob", "cid");
        var report = Report(again, site);
        output.WriteLine("with: " + report);
        Assert.All(again, r => Assert.True(r.Succeeded, report));
        Assert.Empty(site.Refused);
        Assert.DoesNotContain("{{=", newFlow!.Requests.Single(r => r.Method == "POST" && WebFlowChanges.PathOf(r.Url) == "/subcase_save.asp").Body);   // the file stays the recording
    }
}
