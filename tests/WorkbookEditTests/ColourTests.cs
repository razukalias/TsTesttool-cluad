using LoadTestingTool.Execution;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

public class ColourNamesTests
{
    [Theory]
    [InlineData("#2e7d32", "green")]
    [InlineData("#4caf50", "green")]
    [InlineData("rgb(211, 47, 47)", "red")]
    [InlineData("rgb(255, 152, 0)", "orange")]
    [InlineData("#ffeb3b", "yellow")]
    [InlineData("#1976d2", "blue")]
    [InlineData("#9c27b0", "purple")]
    [InlineData("#e91e63", "pink")]
    [InlineData("#795548", "brown")]
    [InlineData("#000000", "black")]
    [InlineData("#fafafa", "white")]
    [InlineData("#9e9e9e", "grey")]
    [InlineData("rgba(0, 150, 136, 0.9)", "cyan")]
    public void A_colour_gets_the_family_word_a_person_uses(string css, string family)
    {
        var c = ColourNames.Parse(css)!.Value;
        Assert.Equal(family, ColourNames.Family(c.R, c.G, c.B));
    }

    [Theory]
    [InlineData(46, 125, 50, "green", true)]
    [InlineData(46, 125, 50, "red", false)]
    [InlineData(46, 125, 50, "#2e7d32", true)]
    [InlineData(56, 135, 60, "#2e7d32", true)]      // within the tolerance
    [InlineData(76, 175, 80, "#2e7d32", false)]     // another green: not this one
    [InlineData(46, 125, 50, "red|green", true)]
    [InlineData(128, 128, 128, "gray", true)]
    public void A_colour_fits_a_family_word_or_a_css_colour(int r, int g, int b, string expected, bool fits) =>
        Assert.Equal(fits, ColourNames.Fits(r, g, b, expected));
}

public class ExpectColourBrowserTests : IAsyncLifetime
{
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IPage? _page;

    private static string? ChromePath() => new[] { "/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser", "/opt/google/chrome/chrome" }.FirstOrDefault(File.Exists);

    public async Task InitializeAsync()
    {
        if (ChromePath() is not { } chrome) return;
        _pw = await Playwright.CreateAsync();
        _browser = await _pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true, ExecutablePath = chrome, Args = ["--no-sandbox"] });
        _page = await _browser.NewPageAsync();
    }

    public async Task DisposeAsync() { if (_browser is not null) await _browser.CloseAsync(); _pw?.Dispose(); }

    private BrowserGlobals Globals() => new() { Runtime = new LoadTestingTool.Domain.ScriptRuntime(new LoadTestingTool.Domain.ExecutionContext(), null), page = _page!, context = _page!.Context, browser = _browser! };

    [Fact]
    public async Task All_status_lights_must_be_green_and_the_red_one_is_named()
    {
        if (_page is null) return;
        await _page.SetContentAsync("""
            <style>.light{display:inline-block;padding:4px 10px;color:#fff;margin:2px}</style>
            <div id=s><span class=light style="background:#2e7d32">Database</span><span class=light style="background:#43a047">Queue</span><span class=light id=mail style="background:#c62828">Mail</span></div>
            <p id=err style="color:#d32f2f">Something went wrong</p><div style="background:#e8f5e9"><span id=inside>see-through</span></div>
            """);
        var g = Globals();
        await g.ExpectColour(_page.Locator(".light").First, "green", timeoutMs: 100);
        var all = await Assert.ThrowsAsync<PlaywrightException>(() => g.ExpectColour(_page.Locator(".light"), "green", timeoutMs: 100));
        Assert.Contains("all 3 to be green, but 1 are not: 'Mail' is red (#c62828)", all.Message);
        await g.ExpectColour(_page.Locator("#err"), "red", "color", timeoutMs: 100);
        await g.ExpectColour(_page.Locator("#mail"), "#c62828", timeoutMs: 100);
        Assert.Equal("green #e8f5e9", await g.Colour(_page.Locator("#inside")));   // a see-through element shows its parent's background
        await _page.EvaluateAsync("() => setTimeout(() => document.getElementById('mail').style.background = '#388e3c', 150)");
        await g.ExpectColour(_page.Locator(".light"), "green", timeoutMs: 2000);     // waits for it to turn green
    }

    [Fact]
    public void The_picker_writes_a_colour_check()
    {
        var action = new RecordedAction("expectcolour", new RecordedLocator("css", "#mail"), "green", Extra: "background-color");
        Assert.Equal("await ExpectColour(page.Locator(\"#mail\"), \"green\", \"background-color\");", BrowserCode.Line(action));
        Assert.Equal("Check #mail has a 'green' background", action.Describe());
    }
}
