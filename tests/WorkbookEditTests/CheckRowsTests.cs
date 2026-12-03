using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

public class CheckRowsTests
{
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    [Fact]
    public void A_recorded_assert_becomes_a_Check_line_only_when_asked()
    {
        var a = new RecordedAction("expecttitleis", null, "Home");
        Assert.StartsWith("await Assertions.Expect(", BrowserCode.Generate([a]));
        var line = BrowserCode.Generate([a], checks: true);
        Assert.StartsWith("await Check(\"", line);
        Assert.Contains("async () => await Assertions.Expect(page).ToHaveTitleAsync(", line);
        Assert.EndsWith("));", line.Replace("\"Home\"", "\"Home\"").TrimEnd());
        Assert.DoesNotContain("Check(", BrowserCode.Generate([new RecordedAction("goto", null, "http://x.test")], checks: true));
    }

    [Fact]
    public async Task A_failed_check_is_a_FAIL_row_and_the_script_goes_on()
    {
        if (!HasChrome) return;
        var script = "await page.SetContentAsync(\"<title>Home</title><h1>Hi</h1>\");\n"
            + BrowserCode.Generate([new RecordedAction("expecttitleis", null, "Home"), new RecordedAction("expecttitleis", null, "Other")], checks: true)
            + "\nawait page.EvaluateAsync(\"document.title='reached'\");";
        var step = new RequestStep { StepName = "Web", StepType = StepType.Browser, StepConfig = "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30}" };
        var result = await new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest { Step = step, Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), TemplateText = script, CancellationToken = CancellationToken.None });
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal(2, result.Checks.Count);
        Assert.True(result.Checks[0].Passed);
        Assert.False(result.Checks[1].Passed, result.Checks[1].Message);
        Assert.Contains("Other", result.Checks[1].Expected, StringComparison.Ordinal);
        Assert.True(result.Checks[1].Actual.Contains("Home"), result.Checks[1].Message);
        Assert.Equal("reached", Convert.ToString(result.Outputs["title"]));
    }
}

public class EditOldRecordingTests
{
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    [Fact]
    public void An_old_script_reads_back_one_action_per_statement_and_writes_back_the_same()
    {
        var made = BrowserCode.Generate([
            new RecordedAction("goto", null, "http://x.test"),
            new RecordedAction("click", new RecordedLocator("role", "Go", "button")),
            new RecordedAction("fill", new RecordedLocator("label", "Name"), "Ann"),
            new RecordedAction("expecttitleis", null, "Home")], checks: true);
        var actions = BrowserCode.ParseScript(made);
        Assert.Equal(4, actions.Count);
        Assert.All(actions, a => Assert.Equal("code", a.Kind));
        Assert.Equal(made, BrowserCode.Generate(actions));
        Assert.Contains("GotoAsync", actions[0].Describe());
        Assert.Empty(BrowserCode.ParseScript(""));
    }

    [Fact]
    public void Actions_cut_from_an_old_script_and_new_ones_added_make_one_script()
    {
        var actions = BrowserCode.ParseScript("await page.GotoAsync(\"http://x.test\");\nawait page.Locator(\"#a\").ClickAsync();\nawait page.Locator(\"#c\").ClickAsync();");
        actions.RemoveAt(1);
        actions.Insert(1, new RecordedAction("pause", null, "500"));
        Assert.Equal("await page.GotoAsync(\"http://x.test\");\nawait Task.Delay(500);\nawait page.Locator(\"#c\").ClickAsync();", BrowserCode.Generate(actions));
    }

    private static async Task<(IPlaywright, IBrowser, IBrowserContext, IPage)> HeadlessAsync(BrowserRecorder recorder)
    {
        var playwright = await Playwright.CreateAsync();
        var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true, Args = ["--no-sandbox"] });
        var context = await browser.NewContextAsync();
        await recorder.AttachAsync(context);
        return (playwright, browser, context, await context.NewPageAsync());
    }

    [Fact]
    public async Task Recording_goes_on_after_a_replay_that_itself_is_not_recorded()
    {
        if (!HasChrome) return;
        var seen = new List<RecordedAction>();
        await using var recorder = new BrowserRecorder();
        recorder.Recorded += a => { lock (seen) seen.Add(a); };
        var (playwright, browser, context, page) = await HeadlessAsync(recorder);
        using (playwright) await using (browser)
        {
            await context.RouteAsync("http://r.test/**", r => r.FulfillAsync(new() { ContentType = "text/html", Body = "<button id=a onclick=\"document.title='one'\">One</button><button id=b>Two</button>" }));
            await recorder.ReplayAsync(context, browser, page, "await page.GotoAsync(\"http://r.test/\");\nawait page.GetByRole(AriaRole.Button, new() { Name = \"One\" }).ClickAsync();");
            Assert.Equal("one", await page.TitleAsync());           // the replay really ran
            Assert.Empty(seen);                                     // and was not recorded
            await page.GetByRole(AriaRole.Button, new() { Name = "Two" }).ClickAsync();
            for (var i = 0; i < 50 && seen.Count == 0; i++) await Task.Delay(100);
            Assert.Single(seen);
            Assert.Equal("click", seen[0].Kind);
            Assert.Equal("Two", seen[0].Locator!.Value);
        }
    }

    [Fact]
    public async Task A_replay_that_fails_says_so()
    {
        if (!HasChrome) return;
        await using var recorder = new BrowserRecorder();
        var (playwright, browser, context, page) = await HeadlessAsync(recorder);
        using (playwright) await using (browser)
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => recorder.ReplayAsync(context, browser, page, "await page.Locator(\"#nothing\").ClickAsync(new() { Timeout = 500 });"));
            Assert.Contains("could not be replayed", ex.Message);
        }
    }
}
