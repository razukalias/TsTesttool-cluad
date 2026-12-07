using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

/// <summary>A visible Browser step shows a panel with its progress, the checks have a placeholder before they run, and a step that shares its browser offers "Go to next step".</summary>
public class BrowserProgressPanelTests
{
    private static bool CanShow => File.Exists("/opt/google/chrome/chrome") && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"));

    private static Task<StepResult> Run(LoadTestingTool.Domain.ExecutionContext row, string name, string config, string script, string rowLabel = "")
        => new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = name, StepType = StepType.Browser, StepConfig = config },
            Context = row, WorkspaceRoot = Path.GetTempPath(), TemplateText = script, RowLabel = rowLabel, CancellationToken = CancellationToken.None
        });

    private const string Notes = "() => [...document.querySelectorAll('[data-tst-note]')].map(n => n.getAttribute('data-tst-note')).join(',')";

    [Fact]
    public async Task A_visible_step_without_stepping_shows_the_row_the_step_and_its_actions_in_a_panel()
    {
        if (!CanShow) return;
        var row = new LoadTestingTool.Domain.ExecutionContext();
        var result = await Run(row, "Browser1", "{\"Channel\":\"chrome\",\"Window\":\"visible\"}",
            "await page.SetContentAsync(\"<input id='q'>\");\nawait page.Locator(\"#q\").FillAsync(\"x\");\nawait Task.Delay(700);\n"
            + "return (await page.EvaluateAsync<string>(\"() => window.__tstDbg ? window.__tstDbg.title() + '#' + window.__tstDbg.list() : 'no panel'\"));", "Login · row 3");
        Assert.True(result.Succeeded, result.ErrorMessage);
        var text = System.Text.Json.JsonSerializer.Deserialize<string>(result.ResponseText)!;
        Assert.Contains("Browser1", text);
        Assert.Contains("Login · row 3", text);
        Assert.Contains("✓ 1.", text);   // the first actions are marked done, the panel did not wait for a button
        Assert.Contains("✓ 2.", text);
    }

    [Fact]
    public async Task A_check_has_a_placeholder_on_its_element_before_it_runs_and_a_mark_afterwards_that_goes_when_the_step_ends()
    {
        if (!CanShow) return;
        var row = new LoadTestingTool.Domain.ExecutionContext();
        var first = await Run(row, "Browser1", "{\"Channel\":\"chrome\",\"Window\":\"visible\",\"ShareBrowser\":\"yes\"}",
            "await page.SetContentAsync(\"<p id='p'>price 12</p>\");\nvar during = \"\";\n"
            + "await Check(\"price shown\", async () => { during = await page.EvaluateAsync<string>(\"" + Notes + "\"); await Assertions.Expect(page.Locator(\"#p\")).ToBeVisibleAsync(); }, page.Locator(\"#p\"));\n"
            + "var after = await page.EvaluateAsync<string>(\"" + Notes + "\");\nreturn during + \"|\" + after;");
        Assert.True(first.Succeeded, first.ErrorMessage);
        Assert.Equal("\"pending:price shown|mark\"", first.ResponseText);   // the placeholder was there while the check ran, the result replaced it
        var next = await Run(row, "Browser3", "{\"UseBrowserOf\":\"Browser1\",\"CloseSharedBrowser\":\"yes\"}", "return await page.EvaluateAsync<string>(\"" + Notes + "\");");
        Assert.True(next.Succeeded, next.ErrorMessage);
        Assert.Equal("\"\"", next.ResponseText);   // the next step does not find the marks of the one before
    }

    [Fact]
    public async Task A_failed_check_is_marked_red_and_a_passed_one_green()
    {
        if (!CanShow) return;
        var row = new LoadTestingTool.Domain.ExecutionContext();
        var result = await Run(row, "Browser1", "{\"Channel\":\"chrome\",\"Window\":\"visible\"}",
            "await page.SetContentAsync(\"<p id='p'>price 12</p>\");\n"
            + "await Check(\"is visible\", async () => await Assertions.Expect(page.Locator(\"#p\")).ToBeVisibleAsync(), page.Locator(\"#p\"));\n"
            + "await Check(\"has text 99\", async () => await Assertions.Expect(page.Locator(\"#p\")).ToHaveTextAsync(\"price 99\", new() { Timeout = 500 }), page.Locator(\"#p\"));\n"
            + "return await page.EvaluateAsync<string>(\"() => window.__tstMarks.map(m => m.text + '=' + m.passed).join(',')\");");
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal("\"is visible=true,has text 99=false\"", result.ResponseText);
        Assert.Contains(result.Checks, c => c.Name == "has text 99" && !c.Passed);
    }

    [Fact]
    public async Task A_failing_action_still_fails_the_step_with_the_panel_shown()
    {
        if (!CanShow) return;
        var row = new LoadTestingTool.Domain.ExecutionContext();
        var result = await Run(row, "Browser1", "{\"Channel\":\"chrome\",\"Window\":\"visible\",\"TimeoutSeconds\":3}",
            "await page.SetContentAsync(\"<p>x</p>\");\nawait page.Locator(\"#nope\").ClickAsync(new() { Timeout = 500 });\nreturn 1;");
        Assert.False(result.Succeeded);
        Assert.Contains("nope", result.ErrorMessage);
    }

    [Fact]
    public async Task The_finished_panel_of_a_step_that_shares_offers_Go_to_next_step_and_Close_browser_closes_it()
    {
        if (!CanShow) return;
        var pw = await Playwright.CreateAsync();
        var browser = await pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = false, ExecutablePath = "/opt/google/chrome/chrome", Args = ["--no-sandbox"] });
        try
        {
            var context = await browser.NewContextAsync();
            await context.AddInitScriptAsync("window.__tstDbgOpen = true;");
            var page = await context.NewPageAsync();
            var shares = new BrowserStepThrough("Browser1", TimeSpan.FromSeconds(60)) { Shares = true, RowLabel = "Login · row 1", Page = page };
            await shares.AttachAsync(context, browser);
            var globals = new BrowserGlobals { Runtime = new ScriptRuntime(null!, null), page = page, context = context, browser = browser };
            var options = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly).AddReferences(ScriptMetadataReferences.Create(typeof(IPage).Assembly))
                .AddImports("System", "System.Threading.Tasks", "Microsoft.Playwright");
            var run = Task.Run(() => shares.RunAsync("await page.SetContentAsync(\"<p>x</p>\");", options, globals, CancellationToken.None));
            shares.Command("next");
            for (var i = 0; i < 100 && shares.Mode != "finished"; i++) await Task.Delay(100);
            Assert.Equal("finished", shares.Mode);
            await page.WaitForFunctionAsync("() => window.__tstDbg && window.__tstDbg.button('continue') && window.__tstDbg.button('continue').visible");
            Assert.Contains("Login · row 1", await page.EvaluateAsync<string>("() => window.__tstDbg.title()"));
            Assert.True(await page.EvaluateAsync<bool>("() => window.__tstDbg.button('close').visible"));
            shares.Command("continue");
            await run;
            Assert.False(shares.BrowserClosed);   // the browser goes on to the next step

            var closes = new BrowserStepThrough("Browser1", TimeSpan.FromSeconds(60)) { Shares = true };
            await closes.AttachAsync(context, browser);
            var run2 = Task.Run(() => closes.RunAsync("var a = 1;", options, globals, CancellationToken.None));
            closes.Command("next");
            for (var i = 0; i < 100 && closes.Mode != "finished"; i++) await Task.Delay(100);
            closes.Command("close");
            await run2;
            Assert.True(closes.BrowserClosed);   // the person closed it: the step does not hand it on
        }
        finally { await browser.CloseAsync(); pw.Dispose(); }
    }

    [Fact]
    public async Task A_step_that_does_not_share_has_no_Go_to_next_step_button()
    {
        if (!CanShow) return;
        var pw = await Playwright.CreateAsync();
        var browser = await pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = false, ExecutablePath = "/opt/google/chrome/chrome", Args = ["--no-sandbox"] });
        try
        {
            var context = await browser.NewContextAsync();
            await context.AddInitScriptAsync("window.__tstDbgOpen = true;");
            var page = await context.NewPageAsync();
            var engine = new BrowserStepThrough("Browser1", TimeSpan.FromSeconds(60)) { Page = page };
            await engine.AttachAsync(context, browser);
            var globals = new BrowserGlobals { Runtime = new ScriptRuntime(null!, null), page = page, context = context, browser = browser };
            var options = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly).AddReferences(ScriptMetadataReferences.Create(typeof(IPage).Assembly))
                .AddImports("System", "System.Threading.Tasks", "Microsoft.Playwright");
            var run = Task.Run(() => engine.RunAsync("await page.SetContentAsync(\"<p>x</p>\");", options, globals, CancellationToken.None));
            engine.Command("next");
            for (var i = 0; i < 100 && engine.Mode != "finished"; i++) await Task.Delay(100);
            await page.WaitForFunctionAsync("() => window.__tstDbg && window.__tstDbg.button('close') && window.__tstDbg.button('close').visible");
            Assert.False(await page.EvaluateAsync<bool>("() => window.__tstDbg.button('continue').visible"));
            engine.Command("close");
            await run;
            Assert.Equal(string.Empty, engine.Verdict);   // Close · passed: the step passes
        }
        finally { await browser.CloseAsync(); pw.Dispose(); }
    }

    [Fact]
    public async Task A_finished_step_can_be_closed_as_passed_or_as_failed()
    {
        if (!CanShow) return;
        var pw = await Playwright.CreateAsync();
        var browser = await pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = false, ExecutablePath = "/opt/google/chrome/chrome", Args = ["--no-sandbox"] });
        try
        {
            var context = await browser.NewContextAsync();
            await context.AddInitScriptAsync("window.__tstDbgOpen = true;");
            var page = await context.NewPageAsync();
            var engine = new BrowserStepThrough("Browser1", TimeSpan.FromSeconds(60)) { Page = page };
            await engine.AttachAsync(context, browser);
            var globals = new BrowserGlobals { Runtime = new ScriptRuntime(null!, null), page = page, context = context, browser = browser };
            var options = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly).AddReferences(ScriptMetadataReferences.Create(typeof(IPage).Assembly))
                .AddImports("System", "System.Threading.Tasks", "Microsoft.Playwright");
            var run = Task.Run(() => engine.RunAsync("await page.SetContentAsync(\"<p>x</p>\");", options, globals, CancellationToken.None));
            engine.Command("next");
            for (var i = 0; i < 100 && engine.Mode != "finished"; i++) await Task.Delay(100);
            await page.WaitForFunctionAsync("() => window.__tstDbg && window.__tstDbg.button('closefail') && window.__tstDbg.button('closefail').visible");
            Assert.True(await page.EvaluateAsync<bool>("() => window.__tstDbg.button('close').visible"));
            engine.Command("closefail");
            await run;
            Assert.Equal("failed", engine.Verdict);
        }
        finally { await browser.CloseAsync(); pw.Dispose(); }
    }
}

public class SteppedBrowserTimeoutTests
{
    private static bool Stepped(string config, StepType type = StepType.Browser)
        => (bool)typeof(TestRunner).GetMethod("IsSteppedBrowserStep", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .Invoke(null, [new RequestStep { StepName = "S", StepType = type, StepConfig = config }])!;

    [Theory]
    [InlineData("{\"StepThrough\":\"yes\"}", true)]
    [InlineData("{\"StepThrough\":\"asserts only\"}", true)]
    [InlineData("{\"StepThrough\":\"no\"}", false)]
    [InlineData("{}", false)]
    public void A_step_that_waits_for_a_person_is_not_cut_off_by_the_step_timeout(string config, bool expected)
        => Assert.Equal(expected, Stepped(config));

    [Fact]
    public void Other_step_types_keep_their_timeout() => Assert.False(Stepped("{\"StepThrough\":\"yes\"}", StepType.Http));
}
