using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

/// <summary>A picture that is not on the page any more: a red rectangle shows where it was.</summary>
public class MissingPictureTests : IAsyncLifetime
{
    private IPlaywright? _pw; private IBrowser? _browser; private IPage? _page;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N"));

    public async Task InitializeAsync()
    {
        if (!File.Exists("/opt/google/chrome/chrome")) return;
        _pw = await Playwright.CreateAsync();
        _browser = await _pw.Chromium.LaunchAsync(new() { Headless = true, Channel = "chrome", Args = ["--no-sandbox"] });
        _page = await _browser.NewPageAsync(new() { ViewportSize = new() { Width = 900, Height = 600 } });
        await _page.SetContentAsync("<h2>Case</h2><iframe name=FORM width=860 height=480></iframe>");
        await _page.EvaluateAsync("""() => { document.querySelector('iframe').srcdoc = '<body style="margin:0"><div style="height:700px">Long</div><div id=wrap style="padding:10px;width:400px;height:120px;background:#eee"><div id=pic style="width:200px;height:80px;background:linear-gradient(90deg,#06c,#6c0)">Logo</div></div><div style="height:500px">End</div></body>'; }""");
        await Assertions.Expect(Pic).ToBeVisibleAsync();
    }

    public async Task DisposeAsync() { if (_browser is not null) await _browser.CloseAsync(); _pw?.Dispose(); if (Directory.Exists(_folder)) Directory.Delete(_folder, true); }

    private ILocator Pic => _page!.FrameLocator("[name=FORM]").Locator("#pic");
    private IFrame Form => _page!.Frame("FORM")!;
    private BrowserGlobals Run(bool visible) => new() { Runtime = new ScriptRuntime(new LoadTestingTool.Domain.ExecutionContext(), null), page = _page!, context = _page!.Context, browser = _browser!, BaselineFolder = _folder, Visual = visible };
    private Task<string> Marks() => Form.EvaluateAsync<string>("() => JSON.stringify((window.__tstMarks || []).filter(m => m.missing).map(m => m.missing))");

    [Theory, InlineData("none"), InlineData("gone")]
    public async Task The_place_of_a_hidden_or_removed_picture_is_shown_in_red(string how)
    {
        if (_page is null) return;
        await Run(false).ExpectImage(_page, "logo", "", Pic);
        Assert.Equal(new PicturePlace("name:FORM", 10, 710, 200, 80), ImageReferenceStore.Load(Path.Combine(_folder, "logo.png")).Info.Place);
        await Form.EvaluateAsync("h => { const p = document.getElementById('pic'); if (h === 'none') p.style.display = 'none'; else p.remove(); window.scrollTo(0, 0); }", how);

        var run = Run(true);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await run.Check("Check #pic looks like the picture 'logo'", async () => await run.ExpectImage(_page, "logo", "", Pic, timeoutMs: 600), Pic);
        Assert.True(watch.ElapsedMilliseconds < 8000, $"{watch.ElapsedMilliseconds} ms");
        var check = run.Checks.Single();
        Assert.False(check.Passed);
        Assert.Contains(how == "none" ? "is hidden" : "is not on the page", check.Message);
        Assert.Equal("[{\"x\":10,\"y\":710,\"w\":200,\"h\":80}]", await Marks());             // once, at its place in the frame
        Assert.True(await Form.EvaluateAsync<double>("() => scrollY") > 200);                  // scrolled to it
        Assert.True(File.Exists(Path.Combine(_folder, "logo.actual.png")));
        if (Environment.GetEnvironmentVariable("MISSING_PICTURE") is { } picture) File.Copy(Path.Combine(_folder, "logo.actual.png"), picture, true);

        // a hidden run keeps the picture of it and leaves the page clean
        await PageNotes.ClearAsync(_page);
        var quiet = Run(false);
        await quiet.Check("x", async () => await quiet.ExpectImage(_page, "logo", "", Pic, timeoutMs: 100), Pic);
        Assert.False(quiet.Checks.Single().Passed);
        Assert.Equal(0, await Form.EvaluateAsync<int>("() => document.querySelectorAll('[data-tst-note]').length"));
    }

    [Fact]
    public async Task A_picture_of_an_earlier_version_learns_its_place_and_other_checks_show_what_the_hidden_element_sits_in()
    {
        if (_page is null) return;
        await Run(false).ExpectImage(_page, "logo", "", Pic);
        var (picture, info) = ImageReferenceStore.Load(Path.Combine(_folder, "logo.png")); info.Place = null; ImageReferenceStore.Save(Path.Combine(_folder, "logo.png"), picture, info);
        await Run(false).ExpectImage(_page, "logo", "", Pic);
        var place = ImageReferenceStore.Load(Path.Combine(_folder, "logo.png")).Info.Place!;
        Assert.InRange(place.X, 9, 11); Assert.InRange(place.Y, 709, 711);

        await Form.EvaluateAsync("() => { document.getElementById('pic').style.display = 'none'; }");
        var run = Run(true);
        await run.Check("Check #pic is visible", async () => await Assertions.Expect(Pic).ToBeVisibleAsync(new() { Timeout = 200 }), Pic);
        Assert.Equal("[{\"x\":0,\"y\":700,\"w\":420,\"h\":140}]", await Marks());              // the box round it
    }

    [Fact]
    public async Task The_window_stays_a_moment_when_the_red_rectangle_was_the_last_thing_drawn()
    {
        if (_page is null || Environment.GetEnvironmentVariable("DISPLAY") is null) return;
        Directory.CreateDirectory(_folder);
        async Task<StepResult> Step(string css) => await new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "B", StepType = StepType.Browser, StepConfig = "{\"Channel\":\"chrome\",\"Window\":\"visible\",\"TimeoutSeconds\":60}" },
            Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = _folder, CancellationToken = CancellationToken.None,
            TemplateText = "await page.SetContentAsync(\"<div id=pic style='width:200px;height:80px;background:#06c;" + css + "'>Logo</div>\");\nawait Check(\"picture\", async () => await ExpectImage(page, \"logo\", \"\", page.Locator(\"#pic\"), timeoutMs: 300), page.Locator(\"#pic\"));",
        });
        Assert.True((await Step("")).Checks.Single().Passed);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var gone = await Step("display:none");
        Assert.False(gone.Checks.Single().Passed);
        // its own picture for every failure, named in the text for the Overview
        await Step("display:none");
        var files = NamedFiles.In(gone.Checks.Single().Message).ToDictionary(f => f.What, f => f.Path);
        Assert.Equal(["picture now", "saved picture"], files.Keys);
        Assert.All(files.Values, f => Assert.True(File.Exists(f), f));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(_folder, "Screenshots"), "logo-*.actual.png").Length);
        Assert.DoesNotContain("Screenshots", NamedFiles.Without(gone.Checks.Single().Message));
        // another look: the differences too
        var changed = await Step("background:#c00");
        Assert.Contains("difference", NamedFiles.In(changed.Checks.Single().Message).Select(f => f.What));
        Assert.Contains("is hidden", gone.Checks.Single().Message);
        Assert.True(watch.ElapsedMilliseconds > 3000);
    }
}
