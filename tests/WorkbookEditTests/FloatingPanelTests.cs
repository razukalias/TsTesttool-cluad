using LoadTestingTool.Execution;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

/// <summary>The bar and the popups float over the whole window (drawn by the top page), whatever small frame the element is in.</summary>
public class FloatingPanelTests : IAsyncLifetime
{
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IBrowserContext? _context;
    private IPage? _page;
    private readonly List<RecordedAction> _seen = [];
    private static string? ChromePath() => new[] { "/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser" }.FirstOrDefault(File.Exists);

    public async Task InitializeAsync()
    {
        if (ChromePath() is not { } chrome) return;
        _pw = await Playwright.CreateAsync();
        _browser = await _pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true, ExecutablePath = chrome, Args = ["--no-sandbox"] });
        _context = await _browser.NewContextAsync(new BrowserNewContextOptions { ViewportSize = new ViewportSize { Width = 1000, Height = 700 } });
        await _context.ExposeBindingAsync("__tstRecord", (BindingSource source, string json) => { if (BrowserRecorder.ActionFromFrame(source.Frame, json) is { } a) lock (_seen) _seen.Add(a); });
        await _context.AddInitScriptAsync(BrowserRecorder.RecorderScript);
        await _context.RouteAsync("http://old.test/**", async route =>
        {
            var path = new Uri(route.Request.Url).AbsolutePath;
            var body = path switch
            {
                // a narrow menu on the left, and on the right a thin strip over a big page: the element to check is in the thin strip
                "/" => "<html><frameset cols='120,*'><frame name=MENU src='/menu'><frameset rows='34,*'><frame name=THIN src='/thin'><frame name=BIG src='/big'></frameset></frameset></html>",
                "/thin" => "<html><body style='margin:0'><span id=s style='display:inline-block;margin:4px'>Customer</span></body></html>",
                _ => "<html><body>" + path + "</body></html>",
            };
            await route.FulfillAsync(new RouteFulfillOptions { ContentType = "text/html; charset=utf-8", Body = body });
        });
        _page = await _context.NewPageAsync();
        await _page.GotoAsync("http://old.test/");
        await _page.WaitForFunctionAsync("() => frames.length >= 3");
        await _page.WaitForFunctionAsync("() => window.__tstHook.state().topHosting");
        await Task.Delay(300);
    }

    public async Task DisposeAsync() { if (_browser is not null) await _browser.CloseAsync(); _pw?.Dispose(); }

    [Fact]
    public async Task The_bar_is_shown_whole_in_the_top_page_even_when_the_frames_are_small_and_it_can_be_dragged()
    {
        if (_page is null) return;
        var r = await _page.EvaluateAsync<System.Text.Json.JsonElement>("() => { const b = window.__tstHook.ui().bar.getBoundingClientRect(); return { left: b.left, right: b.right, top: b.top, width: b.width, hit: document.elementFromPoint(b.left + b.width / 2, b.top + b.height / 2) === window.__tstHook.ui().host }; }");
        Assert.True(r.GetProperty("hit").GetBoolean());
        Assert.True(r.GetProperty("left").GetDouble() >= 0 && r.GetProperty("right").GetDouble() <= 1000);
        Assert.True(r.GetProperty("width").GetDouble() > 300);   // wider than the menu frame it used to be squeezed into
        // dragged by its grip
        var grip = await _page.EvaluateAsync<System.Text.Json.JsonElement>("() => { const g = window.__tstHook.ui().bar.children[0].getBoundingClientRect(); return { x: g.left + g.width / 2, y: g.top + g.height / 2 }; }");
        var x = (float)grip.GetProperty("x").GetDouble(); var y = (float)grip.GetProperty("y").GetDouble();
        await _page.Mouse.MoveAsync(x, y);
        await _page.Mouse.DownAsync();
        await _page.Mouse.MoveAsync(x + 5, y + 5);
        await _page.Mouse.MoveAsync(x + 120, y + 300, new() { Steps = 4 });   // passing over frames on the way
        await _page.Mouse.UpAsync();
        var moved = await _page.EvaluateAsync<System.Text.Json.JsonElement>("() => { const b = window.__tstHook.ui().bar.getBoundingClientRect(); return { left: b.left, top: b.top }; }");
        Assert.True(moved.GetProperty("top").GetDouble() > 250);
        Assert.True(moved.GetProperty("left").GetDouble() > r.GetProperty("left").GetDouble() + 100);
    }

    [Fact]
    public async Task The_assert_options_of_an_element_in_a_thin_frame_are_drawn_whole_by_the_top_page_and_the_choice_reaches_the_element()
    {
        if (_page is null) return;
        await _page.EvaluateAsync("window.__tstHook.setMode('assert')");
        var thin = _page.Frames.First(f => f.Name == "THIN");
        await thin.WaitForFunctionAsync("() => window.__tstHook.mode() === 'assert'");
        var box = await thin.Locator("#s").BoundingBoxAsync();
        await _page.Mouse.ClickAsync(box!.X + 5, box.Y + 5);
        await _page.WaitForFunctionAsync("() => window.__tstHook.ui().pop.style.display === 'block'");
        var pop = await _page.EvaluateAsync<System.Text.Json.JsonElement>("() => { const p = window.__tstHook.ui().pop.getBoundingClientRect(); return { left: p.left, top: p.top, right: p.right, bottom: p.bottom, height: p.height }; }");
        Assert.True(pop.GetProperty("height").GetDouble() > 100);   // far taller than the 34 px strip the element is in
        Assert.True(pop.GetProperty("left").GetDouble() >= 0 && pop.GetProperty("right").GetDouble() <= 1000 && pop.GetProperty("bottom").GetDouble() <= 700);
        Assert.Equal(0, await thin.EvaluateAsync<int>("() => window.__tstHook.ui() && window.__tstHook.ui().pop.style.display === 'block' ? 1 : 0"));   // nothing is drawn (and cut off) in the strip itself
        int before; lock (_seen) before = _seen.Count;
        await _page.EvaluateAsync("() => [...window.__tstHook.ui().pop.children].find(r => r.textContent.startsWith('Is visible')).click()");
        for (var i = 0; i < 100; i++) { lock (_seen) { if (_seen.Count > before) break; } await Task.Delay(50); }
        RecordedAction added; lock (_seen) added = _seen[^1];
        Assert.Equal("expectvisible", added.Kind);
        Assert.Equal("#s", added.Locator!.Value);
        Assert.Contains("THIN", added.Locator.Frames![0]);
        // it stays open, listing what was added, and the cross takes it back
        Assert.Contains("Added (1)", await _page.EvaluateAsync<string>("() => window.__tstHook.ui().pop.querySelector('[data-tst=added]').textContent"));
        lock (_seen) before = _seen.Count;
        await _page.EvaluateAsync("() => window.__tstHook.ui().pop.querySelector('[data-tst=added] button').click()");
        for (var i = 0; i < 100; i++) { lock (_seen) { if (_seen.Count > before) break; } await Task.Delay(50); }
        lock (_seen) Assert.Equal("remove", _seen[^1].Kind);
    }
}
