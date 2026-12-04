using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

/// <summary>Step through "asserts only": ordinary actions run at once, checks run and then wait for Next with their result drawn next to the element.</summary>
public class AssertsOnlyStepThroughTests : IAsyncLifetime
{
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IBrowserContext? _context;
    private IPage? _page;
    private BrowserStepThrough? _engine;
    private BrowserGlobals? _globals;
    private static string? ChromePath() => new[] { "/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser" }.FirstOrDefault(File.Exists);
    private const string Site = "<title>S</title><button id=go onclick=\"document.getElementById('n').value='Ann'\">Go</button><input id=n value=''><p id=out></p>";

    public async Task InitializeAsync()
    {
        if (ChromePath() is not { } chrome) return;
        _pw = await Playwright.CreateAsync();
        _browser = await _pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true, ExecutablePath = chrome, Args = ["--no-sandbox"] });
        _context = await _browser.NewContextAsync();
        _engine = new BrowserStepThrough("Browser1", TimeSpan.FromSeconds(30)) { AssertsOnly = true };
        await _engine.AttachAsync(_context, _browser);
        _page = await _context.NewPageAsync();
        await _page.GotoAsync("data:text/html;charset=utf-8," + Uri.EscapeDataString(Site));
        _globals = new BrowserGlobals { Runtime = new ScriptRuntime(null!, null), page = _page, context = _context, browser = _browser, Visual = true };
    }

    public async Task DisposeAsync() { if (_browser is not null) await _browser.CloseAsync(); _pw?.Dispose(); }

    private Task<object?> Run(string code)
    {
        var options = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly).AddReferences(ScriptMetadataReferences.Create(typeof(IPage).Assembly))
            .AddImports("System", "System.Linq", "System.Collections.Generic", "System.Threading.Tasks", "LoadTestingTool.Domain", "Microsoft.Playwright");
        return Task.Run(() => _engine!.RunAsync(code, options, _globals!, CancellationToken.None));
    }

    private async Task WaitForMode(string mode, int current)
    {
        for (var i = 0; i < 200; i++) { if (_engine!.Mode == mode && _engine.Current == current) return; await Task.Delay(50); }
        throw new Xunit.Sdk.XunitException($"waited for {mode} at {current}, the run is {_engine!.Mode} at {_engine.Current}");
    }

    [Fact]
    public async Task Ordinary_actions_run_at_once_and_a_check_waits_with_its_result_drawn_next_to_the_element()
    {
        if (_page is null) return;
        var task = Run("await page.Locator(\"#go\").ClickAsync();\n"
            + "await Check(\"Value equals 'Ann'\", async () => await Assertions.Expect(page.Locator(\"#n\")).ToHaveValueAsync(\"Ann\"), page.Locator(\"#n\"));\n"
            + "await page.Locator(\"#out\").EvaluateAsync(\"e => e.textContent = 'after'\");\nreturn 1;");
        await WaitForMode("ready", 2);   // the click did not wait, the check did
        Assert.Equal("done", _engine!.Items[0].Status);
        Assert.Equal("done", _engine.Items[1].Status);
        Assert.Contains("✓ Value equals 'Ann'", string.Join("\n", _engine.Items[1].Log));
        Assert.Equal("", await _page.InnerTextAsync("#out"));   // the action after the check has not run yet
        Assert.Contains("\"passed\":true", await _page.EvaluateAsync<string>("() => JSON.stringify(window.__tstMarks)"));
        _engine.Command("next");
        await WaitForMode("finished", 4);   // the rest ran without waiting
        _engine.Command("close");
        Assert.Equal(1, await task.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Equal("after", await _page.InnerTextAsync("#out"));
    }

    [Fact]
    public async Task A_failed_check_shows_what_was_expected_and_found_and_Run_to_end_stops_the_pausing()
    {
        if (_page is null) return;
        var task = Run("await Check(\"Value equals 'Bob'\", async () => await Assertions.Expect(page.Locator(\"#n\")).ToHaveValueAsync(\"Bob\", new() { Timeout = 500 }), page.Locator(\"#n\"));\n"
            + "await Capture(\"Name\", await page.Locator(\"#n\").InputValueAsync(), page.Locator(\"#n\"));\nreturn 2;");
        await WaitForMode("ready", 1);
        var log = string.Join("\n", _engine!.Items[0].Log);
        Assert.Contains("✗ Value equals 'Bob'", log);
        Assert.Contains("expected", log);
        var marks = await _page.EvaluateAsync<string>("() => JSON.stringify(window.__tstMarks)");
        Assert.Contains("\"passed\":false", marks);
        Assert.Contains("expected", marks);
        _engine.Command("runall");
        for (var i = 0; i < 100 && _engine.Mode != "finished"; i++) await Task.Delay(50);
        Assert.Equal(2, await task.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Contains("read: ", await _page.EvaluateAsync<string>("() => JSON.stringify(window.__tstMarks)"));   // the captured value was drawn too
    }

    [Fact]
    public void Which_statements_count_as_checks()
    {
        Assert.True(BrowserStepThrough.IsCheckStatement("await Check(\"x\", async () => { });"));
        Assert.True(BrowserStepThrough.IsCheckStatement("// c\nawait Capture(\"A\", 1);"));
        Assert.True(BrowserStepThrough.IsCheckStatement("await Assertions.Expect(page).ToHaveTitleAsync(\"x\");"));
        Assert.True(BrowserStepThrough.IsCheckStatement("await Manual(page.Locator(\"#a\"), \"ok?\");"));
        Assert.False(BrowserStepThrough.IsCheckStatement("await page.Locator(\"#a\").ClickAsync();"));
    }
}
