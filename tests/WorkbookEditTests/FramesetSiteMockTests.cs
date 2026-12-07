using LoadTestingTool.Execution;
using LoadTestingTool.MockServer;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

/// <summary>The frameset mock site (top, left, centre, right, bottom, each with an iframe) served for real, with the recorder's toolbar on it.</summary>
public class FramesetSiteMockTests : IAsyncLifetime
{
    private MockServerHost? _host;
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IBrowserContext? _context;
    private IPage? _page;
    private string _base = "";
    private readonly List<RecordedAction> _seen = [];
    private readonly List<string> _errors = [];
    private static string? ChromePath() => new[] { "/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser" }.FirstOrDefault(File.Exists);

    public async Task InitializeAsync()
    {
        if (ChromePath() is not { } chrome) return;
        var port = MockServerHost.FreePort();
        _host = new MockServerHost(new MockServerConfig { Name = "frames", Port = port, Routes = MockFramesetSite.Routes() });
        _host.Start();
        _base = $"http://localhost:{port}{MockFramesetSite.DefaultPath}";
        _pw = await Playwright.CreateAsync();
        _browser = await _pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true, ExecutablePath = chrome, Args = ["--no-sandbox"] });
        _context = await _browser.NewContextAsync(new BrowserNewContextOptions { ViewportSize = new ViewportSize { Width = 1100, Height = 760 } });
        await _context.ExposeBindingAsync("__tstRecord", (BindingSource source, string json) => { if (BrowserRecorder.ActionFromFrame(source.Frame, json) is { } a) lock (_seen) _seen.Add(a); });
        await _context.AddInitScriptAsync(BrowserRecorder.RecorderScript);
        _page = await _context.NewPageAsync();
        _page.PageError += (_, e) => _errors.Add(e);
        await _page.GotoAsync(_base);
        await _page.WaitForFunctionAsync("() => frames.length >= 5");
        await WaitInner();
    }

    public async Task DisposeAsync() { if (_browser is not null) await _browser.CloseAsync(); _pw?.Dispose(); _host?.Dispose(); }

    private async Task WaitInner()
    {
        foreach (var name in new[] { "topInner", "leftInner", "partiesFrame", "detailFrame", "notesFrame", "countersFrame" })
            for (var i = 0; i < 100 && _page!.Frames.All(f => f.Name != name || f.Url.Length < 12); i++) await Task.Delay(100);
        await Task.Delay(300);
    }

    private IFrame F(string name) => _page!.Frames.First(f => f.Name == name);

    [Fact]
    public async Task Every_side_has_its_form_and_an_iframe_and_the_frames_reach_each_other()
    {
        if (_page is null) return;
        foreach (var (name, path, _) in MockFramesetSite.Frames) Assert.Contains(_page.Frames, f => f.Name == name && f.Url.EndsWith(MockFramesetSite.DefaultPath + path));
        // an iframe in every side, one inside the centre's iframe, and the notes from another origin
        foreach (var name in new[] { "topInner", "leftInner", "partiesFrame", "detailFrame", "notesFrame", "countersFrame" }) Assert.Contains(_page.Frames, f => f.Name == name);
        Assert.NotEqual(new Uri(F("RIGHT_FRAME").Url).Host, new Uri(F("notesFrame").Url).Host);
        Assert.Equal("detailFrame", F("detailFrame").Name);
        Assert.Equal("partiesFrame", F("detailFrame").ParentFrame!.Name);
        Assert.Equal("CENTER_FRAME", F("partiesFrame").ParentFrame!.Name);

        await _page.EvaluateAsync("() => window.__tstHook.ui().bar.style.display = 'none'");   // the floating bar sits over the top strip
        await F("TOP_FRAME").FillAsync("#q", "927");
        await F("TOP_FRAME").ClickAsync("#search");
        Assert.Equal("Searched 927", await F("TOP_FRAME").InnerTextAsync("#status"));
        Assert.Contains("search 927", await F("BOTTOM_FRAME").InnerTextAsync("#log"));
        await F("LEFT_FRAME").ClickAsync("#m-cases");   // opens in the centre
        await F("CENTER_FRAME").WaitForSelectorAsync("#page-title");
        await F("CENTER_FRAME").ClickAsync("#page-button");
        Assert.Equal("Cases done", await F("CENTER_FRAME").InnerTextAsync("#page-result"));
        await F("LEFT_FRAME").ClickAsync("#m-home");
        await F("CENTER_FRAME").WaitForSelectorAsync("#case-form");
        await F("CENTER_FRAME").ClickAsync("#save-case");
        Assert.Equal("Saved", await F("CENTER_FRAME").InnerTextAsync("#saved"));
        Assert.Equal("Case saved", await F("TOP_FRAME").InnerTextAsync("#status"));
        Assert.Empty(_errors);
    }

    private async Task<RecordedAction> Next(Func<Task> act)
    {
        int before; lock (_seen) before = _seen.Count;
        await act();
        for (var i = 0; i < 100; i++) { lock (_seen) { if (_seen.Count > before) return _seen[^1]; } await Task.Delay(50); }
        throw new Xunit.Sdk.XunitException("nothing was recorded");
    }

    [Fact]
    public async Task Clicks_in_every_side_and_in_every_iframe_are_recorded_with_their_frame_chain()
    {
        if (_page is null) return;
        await _page.EvaluateAsync("() => window.__tstHook.ui().bar.style.display = 'none'");   // out of the way of the clicks
        var cases = new (string Frame, string Selector, string[] Chain)[]
        {
            ("TOP_FRAME", "#search", ["TOP_FRAME"]),
            ("topInner", "#go-quick", ["TOP_FRAME", "topInner"]),
            ("LEFT_FRAME", "#only-mine", ["LEFT_FRAME"]),
            ("leftInner", ".recent-link", ["LEFT_FRAME", "leftInner"]),
            ("CENTER_FRAME", "#save-case", ["CENTER_FRAME"]),
            ("partiesFrame", ".party", ["CENTER_FRAME", "partiesFrame"]),
            ("detailFrame", "#add-party", ["CENTER_FRAME", "partiesFrame", "detailFrame"]),
            ("RIGHT_FRAME", "#refresh", ["RIGHT_FRAME"]),
            ("notesFrame", "#add-note", ["RIGHT_FRAME", "notesFrame"]),
            ("BOTTOM_FRAME", "#clear-log", ["BOTTOM_FRAME"]),
            ("countersFrame", "#plus", ["BOTTOM_FRAME", "countersFrame"]),
        };
        foreach (var (frame, selector, chain) in cases)
        {
            var action = await Next(() => F(frame).Locator(selector).First.ClickAsync());
            Assert.True(action.Kind is "click" or "check", frame + ": " + action.Kind);
            Assert.Equal(chain.Length, action.Locator!.Frames?.Count ?? 0);
            Assert.All(chain.Zip(action.Locator.Frames ?? []), z => Assert.Contains(z.First, z.Second));
        }
    }

    [Fact]
    public async Task The_toolbar_is_whole_and_the_assert_options_are_drawn_whole_for_an_element_in_any_side_or_iframe()
    {
        if (_page is null) return;
        await _page.WaitForFunctionAsync("() => window.__tstHook.state().topHosting");
        var bar = await _page.EvaluateAsync<System.Text.Json.JsonElement>("() => { const b = window.__tstHook.ui().bar.getBoundingClientRect(); return { l: b.left, r: b.right, t: b.top, w: b.width, hit: document.elementFromPoint(b.left + b.width / 2, b.top + b.height / 2) === window.__tstHook.ui().host }; }");
        Assert.True(bar.GetProperty("hit").GetBoolean());
        Assert.True(bar.GetProperty("l").GetDouble() >= 0 && bar.GetProperty("r").GetDouble() <= 1100);

        await _page.EvaluateAsync("window.__tstHook.setMode('assert')");
        await _page.EvaluateAsync("() => window.__tstHook.ui().bar.style.display = 'none'");
        foreach (var f in _page.Frames) await f.WaitForFunctionAsync("() => window.__tstHook && window.__tstHook.mode() === 'assert'");
        var cases = new (string Frame, string Selector, int Depth)[]
        {
            ("TOP_FRAME", "#q", 1), ("topInner", "#quick", 2), ("LEFT_FRAME", "#dept", 1), ("leftInner", ".recent-link", 2),
            ("CENTER_FRAME", "#subject", 1), ("partiesFrame", ".party", 2), ("detailFrame", "#phone", 3),
            ("RIGHT_FRAME", "#refresh", 1), ("notesFrame", "#note", 2), ("BOTTOM_FRAME", "#clear-log", 1), ("countersFrame", "#plus", 2),
        };
        foreach (var (frame, selector, depth) in cases)
        {
            await _page.EvaluateAsync("() => { window.__tstHook.ui().pop.style.display = 'none'; }");
            await F(frame).Locator(selector).First.ScrollIntoViewIfNeededAsync();
            var box = await F(frame).Locator(selector).First.BoundingBoxAsync();
            Assert.NotNull(box);
            await _page.Mouse.ClickAsync(box!.X + 3, box.Y + 3);
            await _page.WaitForFunctionAsync("([f, s]) => window.__tstHook.ui().pop.style.display === 'block' && [...window.__tstHook.ui().pop.children].some(r => r.textContent.startsWith('Is visible'))", new object[] { frame, selector });
            var pop = await _page.EvaluateAsync<System.Text.Json.JsonElement>("() => { const p = window.__tstHook.ui().pop.getBoundingClientRect(); return { l: p.left, t: p.top, r: p.right, b: p.bottom, h: p.height }; }");
            Assert.True(pop.GetProperty("l").GetDouble() >= 0 && pop.GetProperty("t").GetDouble() >= 0 && pop.GetProperty("r").GetDouble() <= 1100 && pop.GetProperty("b").GetDouble() <= 760, frame + ": the options are inside the window");
            Assert.True(pop.GetProperty("h").GetDouble() > 100, frame + ": the options are whole");
            var action = await Next(() => _page.EvaluateAsync("() => [...window.__tstHook.ui().pop.children].find(r => r.textContent.startsWith('Is visible')).click()"));
            Assert.Equal("expectvisible", action.Kind);
            Assert.Equal(depth, action.Locator!.Frames?.Count ?? 0);
        }
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task A_case_link_opens_a_card_popup_made_of_several_iframes_and_the_recorder_works_in_it()
    {
        if (_page is null) return;
        await _page.EvaluateAsync("() => window.__tstHook.ui().bar.style.display = 'none'");
        Assert.Equal(5, await F("LEFT_FRAME").Locator(".case-link").CountAsync());
        var popupTask = _context!.WaitForPageAsync();
        await F("LEFT_FRAME").Locator(".case-link").Nth(1).ClickAsync();
        var popup = await popupTask;
        await popup.WaitForFunctionAsync("() => frames.length >= 4");
        for (var i = 0; i < 100 && popup.Frames.Any(f => f.Url.Length < 12 || f.Url == "about:blank"); i++) await Task.Delay(100);
        for (var i = 0; i < 100 && !popup.Frames.Any(f => f.Name == "detailFrame"); i++) await Task.Delay(100);   // the last frame is made a moment later
        Assert.Contains("id=926", popup.Url);
        foreach (var name in new[] { "cardHeader", "cardForm", "cardNotes", "cardParties", "detailFrame" }) Assert.Contains(popup.Frames, f => f.Name == name);
        Assert.Contains("926", await popup.Frames.First(f => f.Name == "cardHeader").InnerTextAsync("#h-title"));
        await popup.Frames.First(f => f.Name == "cardForm").ClickAsync("#c-save");
        Assert.Equal("Saved 926", await popup.Frames.First(f => f.Name == "cardForm").InnerTextAsync("#c-saved"));
        // the recorder is in the popup too, and its clicks are recorded with the frame
        await popup.EvaluateAsync("() => window.__tstHook.ui().bar.style.display = 'none'");
        var action = await Next(() => popup.Frames.First(f => f.Name == "cardNotes").ClickAsync("#add-comment"));
        Assert.Contains("cardNotes", action.Locator!.Frames![0]);
        await popup.CloseAsync();
    }
}

public class FramesetSiteDelayTests
{
    [Fact]
    public void Every_frame_page_can_be_slow_but_the_frameset_and_the_start_text_are_not()
    {
        var routes = LoadTestingTool.MockServer.MockFramesetSite.Routes("/fs", frameDelayMs: 800);
        foreach (var route in routes)
        {
            var slow = route.Path != "/fs" && route.Path != "/fs/start";
            Assert.Equal(slow ? 800 : 0, route.Response.DelayMaxMs);
            Assert.Equal(slow ? 400 : 0, route.Response.DelayMs);
        }
        Assert.All(LoadTestingTool.MockServer.MockFramesetSite.Routes(), r => Assert.Equal(0, r.Response.DelayMaxMs));
    }
}
