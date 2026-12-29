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
        Assert.Equal(["goto", "click", "fill", "expecttitleis"], actions.Select(a => a.Kind));
        Assert.Equal(made, BrowserCode.Generate(actions));
        Assert.Equal("Open http://x.test", actions[0].Describe());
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
            Assert.Equal("#b", seen[0].Locator!.Value);   // the id comes first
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

public class TryActionTests
{
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    private const string Html = "<div id=toolbar><a href=# class=btn alt=Go onclick=\"document.title='toolbar'\">Same</a></div><div id=other><a href=# class=btn alt=Go onclick=\"document.title='other'\">Same</a></div><button id=only>Only</button>";

    private static async Task<(IPlaywright, IBrowser, IPage, BrowserRecorder, List<RecordedAction>)> OpenAsync()
    {
        var seen = new List<RecordedAction>();
        var recorder = new BrowserRecorder();
        recorder.Recorded += a => { lock (seen) seen.Add(a); };
        var playwright = await Playwright.CreateAsync();
        var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true, Args = ["--no-sandbox"] });
        var context = await browser.NewContextAsync();
        await recorder.AttachAsync(context);
        await context.RouteAsync("http://t.test/**", r => r.FulfillAsync(new() { ContentType = "text/html", Body = Html }));
        var page = await context.NewPageAsync();
        await page.GotoAsync("http://t.test/");
        return (playwright, browser, page, recorder, seen);
    }

    [Fact]
    public async Task Look_counts_what_a_locator_finds_and_changes_nothing_and_Run_does_the_action_unrecorded()
    {
        if (!HasChrome) return;
        var (playwright, browser, page, recorder, seen) = await OpenAsync();
        using (playwright) await using (browser) await using (recorder)
        {
            var one = new RecordedAction("click", new RecordedLocator("css", "#only"));
            var many = new RecordedAction("click", new RecordedLocator("css", "a.btn", null, null, 1));
            var none = new RecordedAction("click", new RecordedLocator("css", "#missing"));
            Assert.StartsWith("✓ Finds 1 element: button#only", await recorder.TestAsync(one, false));
            var m = await recorder.TestAsync(many, false);
            Assert.StartsWith("⚠ Finds 2 elements (number 2 is used)", m);
            Assert.StartsWith("✗ Finds nothing", await recorder.TestAsync(none, false));
            Assert.Equal(string.Empty, await page.TitleAsync());                   // looking changed nothing
            Assert.Equal("✓ Done.", await recorder.TestAsync(new RecordedAction("click", new RecordedLocator("css", "#other a")), true));
            Assert.Equal("other", await page.TitleAsync());                        // the action really ran
            Assert.StartsWith("✗", await recorder.TestAsync(new RecordedAction("click", new RecordedLocator("css", "#missing")), true));
            await Task.Delay(300);
            Assert.Empty(seen);                                                    // and none of it was recorded
        }
    }

    [Fact]
    public async Task The_find_by_list_offers_the_container_the_element_sits_in()
    {
        if (!HasChrome) return;
        var (playwright, browser, page, recorder, seen) = await OpenAsync();
        using (playwright) await using (browser) await using (recorder)
        {
            await page.Locator("#toolbar a").ClickAsync();
            for (var i = 0; i < 50 && seen.Count == 0; i++) await Task.Delay(100);
            var click = seen.First(a => a.Kind == "click");
            var inside = click.Choices!.Where(c => c.Label.StartsWith("inside #toolbar")).ToList();
            Assert.NotEmpty(inside);
            Assert.Contains(inside, c => c.Unique && c.Locator.Value.StartsWith("#toolbar a"));
        }
    }
}

public class NoteAndManualCheckTests
{
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    private static async Task<(IPlaywright, IBrowser, IPage)> OpenAsync()
    {
        var playwright = await Playwright.CreateAsync();
        var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true, Args = ["--no-sandbox"] });
        var page = await (await browser.NewContextAsync()).NewPageAsync();
        await page.SetContentAsync("<h1 id=t>Total</h1><button id=b>Pay</button>");
        return (playwright, browser, page);
    }

    private static BrowserGlobals Globals(IPage page, bool visual) => new() { Runtime = new LoadTestingTool.Domain.ScriptRuntime(new LoadTestingTool.Domain.ExecutionContext(), null), page = page, context = page.Context, browser = page.Context.Browser!, Visual = visual };

    [Fact]
    public void Notes_and_manual_checks_read_in_plain_words_and_the_step_through_finds_their_element()
    {
        var note = new RecordedAction("note", new RecordedLocator("css", "#t"), "Look here");
        var manual = new RecordedAction("manual", new RecordedLocator("css", "#t"), "Is it right?");
        Assert.Equal("Note on #t: 'Look here'", note.Describe());
        Assert.StartsWith("Manual check on #t", manual.Describe());
        Assert.Equal("page.Locator(\"#t\")", BrowserStepThrough.LocatorExpression(BrowserCode.Line(note)));
        Assert.Equal("page.Locator(\"#t\")", BrowserStepThrough.LocatorExpression(BrowserCode.Line(manual)));
        // a check carries its element so a stepping run can mark it
        var check = BrowserCode.Line(new RecordedAction("expectvisible", new RecordedLocator("css", "#t")), true);
        Assert.Equal("await Check(\"Check #t is visible\", async () => await Assertions.Expect(page.Locator(\"#t\")).ToBeVisibleAsync(), page.Locator(\"#t\"));", check);
    }

    [Fact]
    public async Task A_manual_check_asks_when_stepping_and_the_answer_becomes_the_result_and_a_mark()
    {
        if (!HasChrome) return;
        var (playwright, browser, page) = await OpenAsync();
        using (playwright) await using (browser)
        {
            var g = Globals(page, true);
            var asking = g.Manual(page.Locator("#t"), "Is the total right?");
            for (var i = 0; i < 50 && !await page.EvaluateAsync<bool>("() => !!window.__tstAnswer"); i++) await Task.Delay(100);
            Assert.False(asking.IsCompleted);                                   // it waits for the person
            await page.EvaluateAsync("() => window.__tstAnswer(false, 'shows 12 not 10')");
            await asking;
            var c = Assert.Single(g.Checks);
            Assert.False(c.Passed); Assert.True(c.Answered); Assert.True(c.Manual);
            Assert.Contains("shows 12 not 10", c.Actual);
            // an automatic check leaves its ✓ mark
            await g.Check("Is visible", async () => await Assertions.Expect(page.Locator("#b")).ToBeVisibleAsync(), page.Locator("#b"));
            Assert.True(await page.EvaluateAsync<bool>("() => window.__tstMarks.some(m => m.text === 'Is visible' && m.passed)"));
        }
    }

    [Fact]
    public async Task Without_a_person_a_manual_check_is_not_answered_and_a_note_does_nothing()
    {
        if (!HasChrome) return;
        var (playwright, browser, page) = await OpenAsync();
        using (playwright) await using (browser)
        {
            var g = Globals(page, false);
            await g.Note(page.Locator("#t"), "hello");
            await g.Manual(page.Locator("#t"), "Is it right?");
            var c = Assert.Single(g.Checks);
            Assert.False(c.Answered); Assert.True(c.Manual);
            Assert.False(await page.EvaluateAsync<bool>("() => !!window.__tstAnswer"));
        }
    }

    [Fact]
    public async Task A_recorded_script_with_a_note_and_a_manual_check_runs_unattended_and_reports_not_answered()
    {
        if (!HasChrome) return;
        var script = "await page.SetContentAsync(\"<h1 id=t>Total</h1>\");\n" + BrowserCode.Generate([new RecordedAction("note", new RecordedLocator("css", "#t"), "n"), new RecordedAction("manual", new RecordedLocator("css", "#t"), "Right?")], checks: true);
        var step = new RequestStep { StepName = "Web", StepType = StepType.Browser, StepConfig = "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30}" };
        var result = await new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest { Step = step, Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), TemplateText = script, CancellationToken = CancellationToken.None });
        Assert.True(result.Succeeded, result.ErrorMessage);
        var c = Assert.Single(result.Checks);
        Assert.False(c.Answered);
        Assert.Equal("Right?", c.Name);
    }
}

public class ManualCheckWindowTests
{
    [Fact]
    public async Task A_manual_check_in_a_visible_run_stops_waiting_when_the_run_is_stopped()
    {
        if (!File.Exists("/opt/google/chrome/chrome")) return;
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true, Args = ["--no-sandbox"] });
        var page = await (await browser.NewContextAsync()).NewPageAsync();
        await page.SetContentAsync("<h1 id=t>Total</h1>");
        using var stop = new CancellationTokenSource();
        var g = new BrowserGlobals { Runtime = new LoadTestingTool.Domain.ScriptRuntime(new LoadTestingTool.Domain.ExecutionContext(), null), page = page, context = page.Context, browser = browser, Visual = true, Cancel = stop.Token };
        var asking = g.Manual(page.Locator("#t"), "Right?");
        await Task.Delay(800);
        Assert.False(asking.IsCompleted);
        stop.Cancel();
        await asking.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(Assert.Single(g.Checks).Answered);
    }

    [Fact]
    public void A_value_assert_judged_by_a_response_column_only_reports_the_value()
    {
        var a = new RecordedAction("expecttext", new RecordedLocator("css", "#t"), "120", Output: "Total");
        Assert.Equal("await Capture(\"Total\", await page.Locator(\"#t\").InnerTextAsync(), page.Locator(\"#t\"));", BrowserCode.Line(a));   // the element comes along: a person watching sees the value read next to it
        Assert.Equal(BrowserCode.Line(a), BrowserCode.Line(a, true));          // not wrapped in Check: the column judges
        Assert.Contains("response column Total", a.Describe());
        Assert.Equal("eq", BrowserCode.ColumnVerb("expecttext"));
        Assert.Equal("contains", BrowserCode.ColumnVerb("expectcontains"));
        Assert.Equal("eq", BrowserCode.ColumnVerb("expectvisible"));   // yes/no checks can be judged by a column too
        Assert.Null(BrowserCode.ColumnVerb("click"));
        Assert.StartsWith("await Assertions.Expect(", BrowserCode.Line(a with { Output = "" }));
        Assert.Equal("await Capture(\"Title\", await page.TitleAsync());", BrowserCode.Line(new RecordedAction("expecttitleis", null, "x", Output: "Title")));
    }

    [Fact]
    public async Task Captured_values_become_the_step_outputs_that_response_columns_judge()
    {
        if (!File.Exists("/opt/google/chrome/chrome")) return;
        var script = "await page.SetContentAsync(\"<h1 id=t>  Total   120 </h1><input id=i value=a@b.se>\");\n"
            + BrowserCode.Generate([new RecordedAction("expecttext", new RecordedLocator("css", "#t"), "x", Output: "Total"), new RecordedAction("expectvalue", new RecordedLocator("css", "#i"), "x", Output: "Email")]);
        var step = new RequestStep { StepName = "Web", StepType = StepType.Browser, StepConfig = "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30}" };
        var result = await new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest { Step = step, Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), TemplateText = script, CancellationToken = CancellationToken.None });
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal("Total 120", result.Outputs["Total"]);
        Assert.Equal("a@b.se", result.Outputs["Email"]);
        Assert.Empty(result.Checks);
        Assert.Contains("\"Total\":\"Total 120\"", result.ResponseText);   // the response paths Step.Total and Step.Email read these
        AssertionDefinition Def(string path, string expected) => new() { TestcaseIndex = 1, Testcase = "t", DataId = "d", StepName = "Web", ResponsePath = path, AssertionVerb = "eq", ExpectedValue = expected };
        var judged = new AssertionEngine().Evaluate(result.ResponseText, "json", [Def("Total", "Total 121 {or} Total 120"), Def("Email", "other@b.se")], "r", "q");
        Assert.Equal("PASS", judged.Single(j => j.ResponsePath == "Total").Result);   // {or} and the other cell functions work, because the engine judges it
        Assert.Equal("FAIL", judged.Single(j => j.ResponsePath == "Email").Result);
    }
}
