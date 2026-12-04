using LoadTestingTool.Execution;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

public class SavedChoicesTests
{
    private static RecordedAction Click() => new("click", new RecordedLocator("css", "#save", Frames: ["iframe[name=\"f\"]"]),
        Choices: [new(new RecordedLocator("css", "#save"), "id #save", 1), new(new RecordedLocator("role", "Save", "button"), "role button \"Save\"", 3), new(new RecordedLocator("text", "Save"), "text \"Save\"", 2)]);

    [Fact]
    public void The_ways_to_find_an_element_are_saved_with_the_script_and_come_back_when_it_is_edited()
    {
        var script = BrowserCode.Generate([new RecordedAction("goto", null, "http://x.test"), Click()]);
        Assert.Contains("// tst-choices:", script);
        var back = BrowserCode.ParseScript(script);
        Assert.Equal(2, back.Count);
        Assert.Null(back[0].Choices);
        Assert.Equal(3, back[1].Choices!.Count);
        Assert.DoesNotContain("tst-choices", back[1].Value);
        Assert.Equal(script, BrowserCode.Generate(back));   // saved again unchanged
        // the frame the element is in is part of every saved way
        Assert.All(back[1].Choices!, c => Assert.Contains("FrameLocator", c.Locator.Value));
        Assert.Contains("id #save", back[1].Choices![0].Text);
    }

    [Fact]
    public void Choosing_another_way_rewrites_the_statement_and_every_place_the_locator_stands()
    {
        var statement = "await Check(\"Visible\", async () => await Assertions.Expect(page.Locator(\"#a\")).ToBeVisibleAsync(), page.Locator(\"#a\"));";
        var other = new LocatorChoice(new RecordedLocator("raw", "page.GetByLabel(\"A\", new() { Exact = true })"), "label A", 1);
        var changed = BrowserCode.ApplyChoice(statement, other);
        Assert.DoesNotContain("#a", changed);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(changed, "GetByLabel").Count);
    }

    [Fact]
    public void An_old_script_without_saved_ways_is_read_as_before() =>
        Assert.Null(BrowserCode.ParseScript("await page.Locator(\"#a\").ClickAsync();")[0].Choices);
}

public class ReplayStopsOnFailureTests
{
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");
    private const string Site = "<button id=a onclick=\"document.title='one'\">One</button><button id=b onclick=\"document.title+='-two'\">Two</button>";

    private static async Task<(IPlaywright, IBrowser, IBrowserContext, IPage)> OpenAsync(BrowserRecorder recorder)
    {
        var playwright = await Playwright.CreateAsync();
        var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true, Args = ["--no-sandbox"] });
        var context = await browser.NewContextAsync();
        await recorder.AttachAsync(context);
        var page = await context.NewPageAsync();
        recorder.UseBrowser(browser, page);
        await context.RouteAsync("http://r.test/**", r => r.FulfillAsync(new() { ContentType = "text/html", Body = Site }));
        return (playwright, browser, context, page);
    }

    private static IReadOnlyList<ReplayStep> Steps(params string[] code) => code.Select((c, i) => new ReplayStep(c, i)).ToList();

    [Fact]
    public async Task The_replay_stops_at_the_action_that_fails_and_goes_on_from_there_when_its_locator_is_changed()
    {
        if (!HasChrome) return;
        var seen = new List<RecordedAction>();
        await using var recorder = new BrowserRecorder { ReplayPauseMs = 0 };
        recorder.Recorded += a => { lock (seen) seen.Add(a); };
        var (playwright, browser, context, page) = await OpenAsync(recorder);
        using (playwright) await using (browser)
        {
            var steps = Steps("await page.GotoAsync(\"http://r.test/\");", "var n = 1;", "await page.Locator(\"#nope\").ClickAsync();", "await page.Locator(\"#b\").ClickAsync();");
            var stopped = await recorder.ResumeReplayAsync(steps, 0);
            Assert.False(stopped.Finished);
            Assert.Equal(2, stopped.At);
            Assert.False(stopped.ByPerson);
            Assert.Contains("nope", stopped.Error);
            // the person picks another way to find the element, then retries: only this action and the ones after it run
            var fixedSteps = Steps("await page.GotoAsync(\"http://r.test/\");", "var n = 1;", "await page.Locator(\"#a\").ClickAsync();", "await page.Locator(\"#b\").ClickAsync(); n++;");
            var done = await recorder.ResumeReplayAsync(fixedSteps, 2);
            Assert.True(done.Finished);
            Assert.Equal("one-two", await page.TitleAsync());
            Assert.Empty(seen);   // nothing of it was recorded
        }
    }

    [Fact]
    public async Task Stop_ends_a_replay_that_waits_and_the_pause_between_actions_is_kept()
    {
        if (!HasChrome) return;
        await using var recorder = new BrowserRecorder { ReplayPauseMs = 400 };
        var (playwright, browser, context, page) = await OpenAsync(recorder);
        using (playwright) await using (browser)
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            var fine = await recorder.ResumeReplayAsync(Steps("await page.GotoAsync(\"http://r.test/\");", "await page.Locator(\"#a\").ClickAsync();", "await page.Locator(\"#b\").ClickAsync();"), 0);
            Assert.True(fine.Finished);
            Assert.True(started.ElapsedMilliseconds >= 750, "two pauses of 400 ms between three actions");

            var waiting = recorder.ResumeReplayAsync(Steps("await page.Locator(\"#never\").ClickAsync();"), 0);
            await Task.Delay(500);
            recorder.StopReplay();
            var outcome = await waiting;
            Assert.True(outcome.ByPerson);
            Assert.Equal(0, outcome.At);
            Assert.True(started.ElapsedMilliseconds < 7000);   // it did not wait for the locator's own timeout
        }
    }
}
