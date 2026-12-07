using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

/// <summary>The diagnostic snapshot in a real Chrome: what it holds, what it leaves out, and when the step-through takes it.</summary>
public class DiagnosticSnapshotTests : IAsyncLifetime
{
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IBrowserContext? _context;
    private IPage? _page;
    private BrowserDiagnostics? _diag;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "snap-" + Guid.NewGuid().ToString("N"));
    private static string? ChromePath() => new[] { "/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser" }.FirstOrDefault(File.Exists);

    private const string Frame = "<title>In</title><p id=\"inner\">Inside the frame</p>";
    private static readonly string Site = "<title>Main</title><h1>Hello page</h1><input id=\"u\" value=\"alice\"><input id=\"pw\" type=\"password\" value=\"s3cret-value\">"
        + "<script>console.log('hello-console'); fetch('/missing-thing').catch(()=>{});</script>"
        + "<iframe name=\"inner\" src=\"data:text/html;charset=utf-8," + Uri.EscapeDataString(Frame) + "\"></iframe>";

    public async Task InitializeAsync()
    {
        if (ChromePath() is not { } chrome) return;
        _pw = await Playwright.CreateAsync();
        _browser = await _pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true, ExecutablePath = chrome, Args = ["--no-sandbox"] });
        _context = await _browser.NewContextAsync();
        _diag = BrowserDiagnostics.Attach(_context);
        await _context.RouteAsync("http://site.test/**", async route =>
        {
            if (route.Request.Url.EndsWith("missing-thing")) await route.FulfillAsync(new() { Status = 404, Body = "no" });
            else await route.FulfillAsync(new() { Status = 200, ContentType = "text/html", Body = Site });
        });
        _page = await _context.NewPageAsync();
        await _page.GotoAsync("http://site.test/");
        await _page.WaitForTimeoutAsync(300);
    }

    public async Task DisposeAsync()
    {
        if (_browser is not null) await _browser.CloseAsync();
        _pw?.Dispose();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public async Task The_snapshot_holds_the_action_the_frames_the_console_and_the_failed_requests_but_no_password()
    {
        if (_page is null) return;
        var folder = await _diag!.CaptureAsync(_context!, _page, _root, "Browser1", "action 2: click", "await page.Locator(\"#nope\").ClickAsync();", "page.Locator(\"#nope\")", ["Finds 0 elements now"], "Timeout 500ms exceeded");
        var text = await File.ReadAllTextAsync(Path.Combine(folder, "snapshot.txt"));
        Assert.Equal(text, _diag.LastText);
        Assert.Contains("page.Locator(\"#nope\")", text);
        Assert.Contains("Finds 0 elements now", text);
        Assert.Contains("Timeout 500ms exceeded", text);
        Assert.Contains("Hello page", text);
        Assert.Contains("frame name=\"inner\"", text);
        Assert.Contains("Inside the frame", text);
        Assert.Contains("hello-console", text);
        Assert.Contains("404 GET http://site.test/missing-thing", text);
        Assert.True(File.Exists(Path.Combine(folder, "page1.png")));
        var html = string.Concat(Directory.GetFiles(folder, "*.html").Select(File.ReadAllText));
        Assert.Contains("alice", html);
        Assert.DoesNotContain("s3cret-value", html + text);
        Assert.Contains("(left out)", html);
    }

    [Fact]
    public async Task The_step_through_takes_a_snapshot_when_an_action_fails_and_on_the_Snapshot_command()
    {
        if (_page is null) return;
        var engine = new BrowserStepThrough("Browser1", TimeSpan.FromSeconds(30)) { Diagnostics = _diag, LogsRoot = _root, Page = _page };
        await engine.AttachAsync(_context!, _browser!);
        var options = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly).AddReferences(ScriptMetadataReferences.Create(typeof(IPage).Assembly))
            .AddImports("System", "System.Threading.Tasks", "LoadTestingTool.Domain", "Microsoft.Playwright");
        var globals = new BrowserGlobals { Runtime = new ScriptRuntime(null!, null), page = _page, context = _context!, browser = _browser! };
        var task = Task.Run(() => engine.RunAsync("await page.Locator(\"#nope\").ClickAsync(new() { Timeout = 400 });", options, globals, CancellationToken.None));
        async Task Wait(string mode) { for (var i = 0; i < 200 && engine.Mode != mode; i++) await Task.Delay(50); Assert.Equal(mode, engine.Mode); }
        await Wait("ready");
        engine.Command("snapshot");
        for (var i = 0; i < 200 && !engine.Items[0].Log.Any(l => l.StartsWith("Snapshot saved")); i++) await Task.Delay(50);
        Assert.Single(Directory.GetDirectories(Path.Combine(_root, "Logs")));
        engine.Command("next");
        await Wait("failed");
        for (var i = 0; i < 200 && Directory.GetDirectories(Path.Combine(_root, "Logs")).Length < 2; i++) await Task.Delay(50);
        Assert.Equal(2, Directory.GetDirectories(Path.Combine(_root, "Logs")).Length);
        Assert.Contains("Timeout", _diag!.LastText);
        engine.Command("stop");
        engine.Command("close");
        try { await task; } catch (Exception) { }
    }

    [Fact]
    public async Task Pressing_the_Snapshot_and_Copy_snapshot_buttons_in_the_panel_does_not_move_to_the_next_action()
    {
        if (_page is null) return;
        await _context!.AddInitScriptAsync("window.__tstDbgOpen = true;");
        var engine = new BrowserStepThrough("Browser1", TimeSpan.FromSeconds(60)) { Diagnostics = _diag, LogsRoot = _root, Page = _page };
        await engine.AttachAsync(_context!, _browser!);
        var options = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly).AddReferences(ScriptMetadataReferences.Create(typeof(IPage).Assembly))
            .AddImports("System", "System.Threading.Tasks", "LoadTestingTool.Domain", "Microsoft.Playwright");
        var globals = new BrowserGlobals { Runtime = new ScriptRuntime(null!, null), page = _page, context = _context!, browser = _browser! };
        var task = Task.Run(() => engine.RunAsync("await page.Locator(\"#a\").ClickAsync();\nawait page.Locator(\"#b\").ClickAsync();", options, globals, CancellationToken.None));
        async Task Wait(string mode) { for (var i = 0; i < 200 && engine.Mode != mode; i++) await Task.Delay(50); Assert.Equal(mode, engine.Mode); }
        await Wait("ready");
        await _page.GotoAsync("data:text/html,<button id=a>A</button><button id=b>B</button>");   // the panel's script runs in pages opened after it was added
        await _page.GetByText("📸 Snapshot", new() { Exact = true }).WaitForAsync();
        await Task.Delay(800);
        Assert.Equal(1, engine.Current);
        Assert.True(await _page.GetByText("📸 Snapshot", new() { Exact = true }).IsVisibleAsync());
        await _page.GetByText("📸 Snapshot", new() { Exact = true }).ClickAsync();
        for (var i = 0; i < 200 && !engine.Items[0].Log.Any(l => l.StartsWith("Snapshot saved")); i++) await Task.Delay(50);
        await Task.Delay(1000);
        Assert.Equal(1, engine.Current);
        Assert.Equal("ready", engine.Mode);
        await _page.GetByText("📋 Copy snapshot", new() { Exact = true }).ClickAsync();
        await Task.Delay(1000);
        Assert.Equal(1, engine.Current);
        Assert.Equal("ready", engine.Mode);
        Assert.Equal("pending", engine.Items[0].Status);
        // the panel moves by its title bar and has a help text
        var title = _page.GetByText("Step through: ").First;
        var before = await title.BoundingBoxAsync();
        await _page.Mouse.MoveAsync(before!.X + 10, before.Y + 5);
        await _page.Mouse.DownAsync();
        await _page.Mouse.MoveAsync(before.X - 150, before.Y - 120, new() { Steps = 6 });
        await _page.Mouse.UpAsync();
        var after = await title.BoundingBoxAsync();
        Assert.True(before.X - after!.X > 100 && before.Y - after.Y > 80, $"moved from {before.X},{before.Y} to {after.X},{after.Y}");
        Assert.False(await _page.GetByText("Drag the title bar").IsVisibleAsync());
        await _page.GetByText("?", new() { Exact = true }).ClickAsync();
        Assert.True(await _page.GetByText("Drag the title bar").IsVisibleAsync());
        Assert.Equal(1, engine.Current);
        engine.Command("stop"); engine.Command("close");
        try { await task; } catch (Exception) { }
    }

    [Fact]
    public async Task Every_button_of_the_panel_works_when_it_is_pressed_with_the_mouse()
    {
        if (_page is null) return;
        await _context!.AddInitScriptAsync("window.__tstDbgOpen = true;");
        var engine = new BrowserStepThrough("Browser1", TimeSpan.FromSeconds(60)) { Diagnostics = _diag, LogsRoot = _root, Page = _page };
        await engine.AttachAsync(_context!, _browser!);
        var options = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly).AddReferences(ScriptMetadataReferences.Create(typeof(IPage).Assembly))
            .AddImports("System", "System.Threading.Tasks", "LoadTestingTool.Domain", "Microsoft.Playwright");
        var globals = new BrowserGlobals { Runtime = new ScriptRuntime(null!, null), page = _page, context = _context!, browser = _browser! };
        var task = Task.Run(() => engine.RunAsync("await page.Locator(\"#a\").ClickAsync();\nawait page.Locator(\"#b\").ClickAsync();\nawait page.Locator(\"#c\").ClickAsync();\nawait page.Locator(\"#d\").ClickAsync();", options, globals, CancellationToken.None));
        async Task Wait(string mode, int current) { for (var i = 0; i < 200 && !(engine.Mode == mode && engine.Current == current); i++) await Task.Delay(50); Assert.Equal((mode, current), (engine.Mode, engine.Current)); }
        await Wait("ready", 1);
        await _page.GotoAsync("data:text/html,<button id=a>A</button><button id=b>B</button><button id=c>C</button><button id=d>D</button>");
        async Task Press(string label) { var b = _page.GetByText(label, new() { Exact = true }); await b.WaitForAsync(); await Task.Delay(400); await b.ClickAsync(); }
        await Press("Skip");
        await Wait("ready", 2);
        // the buttons follow the state: Retry (only after a failure) and Close (only at the end) are not there
        Assert.False(await _page.GetByText("↻ Retry", new() { Exact = true }).IsVisibleAsync());
        Assert.False(await _page.GetByText("Close · passed", new() { Exact = true }).IsVisibleAsync());
        Assert.Equal("", await _page.EvaluateAsync<string>("() => window.__tstDbg.error()"));
        Assert.Equal("skipped", engine.Items[0].Status);
        Assert.Contains("Skipped action 1.", engine.StateJson());   // the panel's log says what the button did
        await Press("▶ Next");
        await Wait("ready", 3);
        Assert.Equal("done", engine.Items[1].Status);
        await Press("Run to end");
        await Wait("finished", 4);
        Assert.Contains("Running all the remaining actions", engine.StateJson());
        await _page.GetByText("Close · passed", new() { Exact = true }).WaitForAsync();
        Assert.True(await _page.GetByText("▶ Next", new() { Exact = true }).IsDisabledAsync());   // nothing left to run
        Assert.True(await _page.GetByText("Skip", new() { Exact = true }).IsDisabledAsync());
        Assert.True(await _page.GetByText("■ Stop", new() { Exact = true }).IsDisabledAsync());
        await Press("Close · passed");
        await task;
        Assert.Equal("done", engine.Items[3].Status);
    }

    [Fact]
    public async Task The_Stop_button_ends_the_run()
    {
        if (_page is null) return;
        await _context!.AddInitScriptAsync("window.__tstDbgOpen = true;");
        var engine = new BrowserStepThrough("Browser1", TimeSpan.FromSeconds(60)) { Diagnostics = _diag, LogsRoot = _root, Page = _page };
        await engine.AttachAsync(_context!, _browser!);
        var options = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly).AddReferences(ScriptMetadataReferences.Create(typeof(IPage).Assembly))
            .AddImports("System", "System.Threading.Tasks", "LoadTestingTool.Domain", "Microsoft.Playwright");
        var globals = new BrowserGlobals { Runtime = new ScriptRuntime(null!, null), page = _page, context = _context!, browser = _browser! };
        var task = Task.Run(() => engine.RunAsync("await page.Locator(\"#a\").ClickAsync();\nawait page.Locator(\"#b\").ClickAsync();", options, globals, CancellationToken.None));
        for (var i = 0; i < 200 && engine.Mode != "ready"; i++) await Task.Delay(50);
        await _page.GotoAsync("data:text/html,<button id=a>A</button><button id=b>B</button>");
        var stop = _page.GetByText("■ Stop", new() { Exact = true }); await stop.WaitForAsync(); await Task.Delay(400); await stop.ClickAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public async Task Stop_ends_a_run_that_is_under_way_with_Run_to_end()
    {
        if (_page is null) return;
        var engine = new BrowserStepThrough("Browser1", TimeSpan.FromSeconds(60)) { Diagnostics = _diag, LogsRoot = _root, Page = _page };
        await engine.AttachAsync(_context!, _browser!);
        var options = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly).AddReferences(ScriptMetadataReferences.Create(typeof(IPage).Assembly))
            .AddImports("System", "System.Threading.Tasks", "LoadTestingTool.Domain", "Microsoft.Playwright");
        var globals = new BrowserGlobals { Runtime = new ScriptRuntime(null!, null), page = _page, context = _context!, browser = _browser! };
        var task = Task.Run(() => engine.RunAsync("await Task.Delay(300);\nawait Task.Delay(300);\nawait Task.Delay(30000);\nawait Task.Delay(300);", options, globals, CancellationToken.None));
        for (var i = 0; i < 200 && engine.Mode != "ready"; i++) await Task.Delay(50);
        engine.Command("runall");
        for (var i = 0; i < 200 && engine.Current < 3; i++) await Task.Delay(50);   // now in the long wait
        engine.Command("stop");
        var finished = await Task.WhenAny(task, Task.Delay(5000));
        Assert.Same(task, finished);   // stopped long before the 30 s are over
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    private static Microsoft.CodeAnalysis.Scripting.ScriptOptions StepOptions() => ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly).AddReferences(ScriptMetadataReferences.Create(typeof(IPage).Assembly))
        .AddImports("System", "System.Threading.Tasks", "LoadTestingTool.Domain", "Microsoft.Playwright");

    [Fact]
    public async Task An_element_that_was_missing_when_the_action_came_up_is_looked_for_again_while_the_run_waits()
    {
        if (_page is null) return;
        var engine = new BrowserStepThrough("Browser1", TimeSpan.FromSeconds(60)) { Diagnostics = _diag, LogsRoot = _root, Page = _page };
        await engine.AttachAsync(_context!, _browser!);
        await _page.GotoAsync("data:text/html,<body><script>setTimeout(()=>{document.body.insertAdjacentHTML('beforeend','<button id=late>L</button>')},2500)</script></body>");
        var globals = new BrowserGlobals { Runtime = new ScriptRuntime(null!, null), page = _page, context = _context!, browser = _browser! };
        var task = Task.Run(() => engine.RunAsync("await page.Locator(\"#late\").ClickAsync();", StepOptions(), globals, CancellationToken.None));
        for (var i = 0; i < 200 && engine.Mode != "ready"; i++) await Task.Delay(50);
        Assert.Contains("Finds 0", engine.StateJson());
        for (var i = 0; i < 160 && !engine.StateJson().Contains("Finds 1 element"); i++) await Task.Delay(50);   // the panel looks again on its own
        Assert.Contains("Finds 1 element", engine.StateJson());
        engine.Command("stop");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public async Task An_action_that_waits_for_a_missing_element_says_how_long_it_has_been_working_and_then_fails()
    {
        if (_page is null) return;
        _context!.SetDefaultTimeout(4000);
        var engine = new BrowserStepThrough("Browser1", TimeSpan.FromSeconds(60)) { Diagnostics = _diag, LogsRoot = _root, Page = _page, WaitSeconds = 4 };
        await engine.AttachAsync(_context!, _browser!);
        await _page.GotoAsync("data:text/html,<button id=a>A</button>");
        var globals = new BrowserGlobals { Runtime = new ScriptRuntime(null!, null), page = _page, context = _context!, browser = _browser! };
        var task = Task.Run(() => engine.RunAsync("await page.Locator(\"#nope\").ClickAsync();", StepOptions(), globals, CancellationToken.None));
        for (var i = 0; i < 200 && engine.Mode != "ready"; i++) await Task.Delay(50);
        engine.Command("next");
        for (var i = 0; i < 100 && !engine.StateJson().Contains("Working on it"); i++) await Task.Delay(50);
        Assert.Contains("Working on it", engine.StateJson());
        Assert.Contains("up to 4 s", engine.StateJson());
        for (var i = 0; i < 200 && engine.Mode != "failed"; i++) await Task.Delay(50);
        Assert.Equal("failed", engine.Mode);
        engine.Command("stop");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public async Task A_second_step_through_run_in_the_same_browser_gets_the_panel_on_the_page_that_is_already_open()
    {
        if (_page is null) return;
        var first = new BrowserStepThrough("Browser1", TimeSpan.FromSeconds(60)) { Diagnostics = _diag, LogsRoot = _root, Page = _page };
        await first.AttachAsync(_context!, _browser!);
        await _page.GotoAsync("data:text/html,<body><button id=a>A</button></body>");
        await _page.WaitForFunctionAsync("() => window.__tstDbgOn === true");
        // a later step works in this browser: its engine is attached to the same context, with the page already loaded
        var second = new BrowserStepThrough("Browser3", TimeSpan.FromSeconds(60)) { Diagnostics = _diag, LogsRoot = _root, Page = _page };
        await second.AttachAsync(_context!, _browser!);   // used to fail: the panel's channel was registered twice
        var state = await _page.EvaluateAsync<string>("() => window.__tstDbgState()");
        Assert.Contains("\"title\":\"Browser3\"", state);   // the panel on the page now talks to the second step
        await _page.EvaluateAsync("() => window.__tstDbgCmd(JSON.stringify({ name: 'stop' }))");
        Assert.Contains("Stopping the run", second.StateJson());   // and its buttons reach the second step
        Assert.DoesNotContain("Stopping the run", first.StateJson());
    }

    [Fact]
    public void The_diagnostic_log_setting_is_off_by_default() => Assert.Equal("no", new BrowserStepOptions().Diagnostics);
}
