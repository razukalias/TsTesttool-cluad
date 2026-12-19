using LoadTestingTool.Execution;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

/// <summary>The smarter picker of the Browser recorder: quality on hover, labels, the keyboard, several elements, an area, search, patterns.</summary>
public class BrowserPickerSmartTests : IAsyncLifetime
{
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IPage? _page;
    private readonly List<RecordedAction> _seen = [];
    private readonly List<string> _errors = [];

    private static string? ChromePath() => new[] { "/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser" }.FirstOrDefault(File.Exists);

    public async Task InitializeAsync()
    {
        if (ChromePath() is not { } chrome) return;
        _pw = await Playwright.CreateAsync();
        _browser = await _pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true, ExecutablePath = chrome, Args = ["--no-sandbox"] });
        var context = await _browser.NewContextAsync(new BrowserNewContextOptions { ViewportSize = new ViewportSize { Width = 900, Height = 700 } });
        await context.ExposeBindingAsync("__tstRecord", (BindingSource _, string json) => { if (BrowserCode.Parse(json) is { } a) lock (_seen) _seen.Add(a); });
        await context.AddInitScriptAsync(BrowserRecorder.RecorderScript);
        _page = await context.NewPageAsync();
        _page.PageError += (_, e) => { lock (_errors) _errors.Add(e); };
        await _page.GotoAsync("data:text/html;charset=utf-8," + Uri.EscapeDataString("""
            <style>body{margin:0;padding:120px 20px 20px}</style>
            <label for=n>Full name</label><input id=n type=text value="Anna Berg">
            <button id=b>Create</button><div class=x>Order ORD-12345</div><span class=y>1 234,50</span>
            <ul id=l><li>alpha</li><li>beta</li></ul>
            <div style="width:200px;height:80px;background:#3a7"></div>
            """));
    }

    public async Task DisposeAsync() { if (_browser is not null) await _browser.CloseAsync(); _pw?.Dispose(); }

    private async Task Mode(string mode) => await _page!.EvaluateAsync("m => window.__tstHook.setMode(m)", mode);
    private async Task Hover(string selector) { var b = await _page!.Locator(selector).BoundingBoxAsync(); await _page.Mouse.MoveAsync(b!.X + b.Width / 2, b.Y + b.Height / 2); }
    private async Task<RecordedAction> Next(int before)
    {
        for (var i = 0; i < 100; i++) { lock (_seen) { if (_seen.Count > before) return _seen[^1]; } await Task.Delay(50); }
        throw new Xunit.Sdk.XunitException("nothing was reported; page errors: " + string.Join(" | ", _errors));
    }
    private int Count() { lock (_seen) return _seen.Count; }

    [Fact]
    public async Task Hovering_shows_the_locator_whether_it_is_unique_and_a_colour_for_how_well_it_holds()
    {
        if (_page is null) return;
        await Mode("assert");
        await Hover("#b");
        var tag = await _page.EvaluateAsync<string>("() => window.__tstHook.ui().tag.textContent + '|' + window.__tstHook.ui().tag.style.background");
        Assert.True(tag.Contains("✓ unique"), tag);
        Assert.Contains("rgb(30, 142, 62)", tag);   // green: an id
        await Hover("ul li:nth-child(2)");
        tag = await _page.EvaluateAsync<string>("() => window.__tstHook.ui().tag.textContent");
        Assert.Contains("li", tag);
    }

    [Fact]
    public async Task A_label_means_its_field_and_the_keyboard_walks_and_picks_without_a_click()
    {
        if (_page is null) return;
        await Mode("pick");
        var before = Count();
        var label = await _page.Locator("label").BoundingBoxAsync();
        await _page.Mouse.ClickAsync(label!.X + 5, label.Y + 5);
        Assert.Equal("#n", (await Next(before)).Locator!.Value);
        await Mode("pick");
        await Hover("ul li:nth-child(2)");
        await _page.Keyboard.PressAsync("ArrowUp");   // the list around the item
        before = Count();
        await _page.Keyboard.PressAsync("Enter");
        Assert.Equal("#l", (await Next(before)).Locator!.Value);
    }

    [Fact]
    public async Task Several_elements_picked_with_shift_get_one_check_each_as_they_are_now()
    {
        if (_page is null) return;
        await Mode("assert");
        foreach (var sel in new[] { "#n", "#b" }) { var b = await _page.Locator(sel).BoundingBoxAsync(); await _page.Keyboard.DownAsync("Shift"); await _page.Mouse.ClickAsync(b!.X + 4, b.Y + 4); await _page.Keyboard.UpAsync("Shift"); }
        await _page.Keyboard.PressAsync("Enter");
        await _page.WaitForFunctionAsync("() => window.__tstHook.ui().pop.style.display === 'block'");
        var before = Count();
        await _page.EvaluateAsync("() => [...window.__tstHook.ui().pop.querySelectorAll('div')].find(d => d.textContent === 'Add 2 checks').click()");
        await Next(before); await Task.Delay(200);
        List<RecordedAction> got; lock (_seen) got = _seen.Skip(before).ToList();
        Assert.Contains(got, a => a.Kind == "expectvalue" && a.Value == "Anna Berg");
        Assert.Contains(got, a => a.Kind == "expecttext" && a.Value == "Create");
    }

    [Fact]
    public async Task A_dragged_area_becomes_a_picture_check_with_the_parts_left_out()
    {
        if (_page is null) return;
        await Mode("assert");
        await _page.Mouse.MoveAsync(20, 300); await _page.Mouse.DownAsync(); await _page.Mouse.MoveAsync(120, 360, new() { Steps = 5 }); await _page.Mouse.UpAsync();
        await _page.WaitForFunctionAsync("() => window.__tstHook.ui().pop.style.display === 'block'");
        await _page.Keyboard.DownAsync("Alt");
        await _page.Mouse.MoveAsync(30, 310); await _page.Mouse.DownAsync(); await _page.Mouse.MoveAsync(50, 320, new() { Steps = 3 }); await _page.Mouse.UpAsync();
        await _page.Keyboard.UpAsync("Alt");
        var before = Count();
        await _page.EvaluateAsync("() => { const b = [...window.__tstHook.ui().pop.querySelectorAll('div')].filter(d => d.textContent === 'Add check').pop(); if (!b) throw new Error('pop: ' + window.__tstHook.ui().pop.textContent + ' / ' + window.__tstHook.ui().pop.style.display); b.click(); }");
        var area = await Next(before);
        Assert.Equal("expectarea", area.Kind);
        Assert.Equal("area", area.Value);
        Assert.Equal("20,300,100,60|10,10,20,10", area.Extra);
        Assert.Equal("await ExpectArea(page, \"area\", \"20,300,100,60|10,10,20,10\");", BrowserCode.Line(area));
    }

    [Fact]
    public async Task A_coloured_element_offers_its_background_and_text_colour_as_checks()
    {
        if (_page is null) return;
        await _page.EvaluateAsync("() => { const d = document.createElement('span'); d.id = 'lamp'; d.textContent = 'Mail down'; d.style.cssText = 'position:fixed;left:420px;top:220px;padding:6px;background:#c62828;color:#ffeb3b;z-index:5'; document.body.append(d); }");
        await Mode("assert");
        var box = await _page.Locator("#lamp").BoundingBoxAsync();
        await _page.Mouse.ClickAsync(box!.X + box.Width / 2, box.Y + box.Height / 2);
        await _page.WaitForFunctionAsync("() => window.__tstHook.ui().pop.style.display === 'block'");
        var text = await _page.EvaluateAsync<string>("() => window.__tstHook.ui().pop.innerText");
        Assert.Contains("Background is red (any shade)", text);
        Assert.Contains("Text colour is yellow (any shade)", text);
        await _page.Keyboard.PressAsync("Escape");
        await _page.EvaluateAsync("() => document.getElementById('lamp').remove()");
    }

    [Fact]
    public async Task Find_it_anywhere_writes_the_element_round_the_area_and_the_area_relative_to_it()
    {
        if (_page is null) return;
        await _page.EvaluateAsync("() => { const d = document.createElement('div'); d.id = 'panel'; d.style.cssText = 'position:fixed;left:10px;top:290px;width:200px;height:100px;background:#eef;z-index:5'; d.innerHTML = '<b>Panel</b>'; document.body.append(d); }");
        await Mode("assert");
        await _page.Mouse.MoveAsync(20, 300); await _page.Mouse.DownAsync(); await _page.Mouse.MoveAsync(120, 360, new() { Steps = 5 }); await _page.Mouse.UpAsync();
        await _page.WaitForFunctionAsync("() => window.__tstHook.ui().pop.style.display === 'block'");
        var before = Count();
        // [0] is the row round the first name box and its button (its text is the button's too), [1] the button of "Find it anywhere"
        await _page.EvaluateAsync("() => [...window.__tstHook.ui().pop.querySelectorAll('div')].filter(d => d.textContent === 'Add check')[1].click()");
        var image = await Next(before);
        Assert.Equal("expectimage", image.Kind);
        Assert.Equal("10,10,100,60", image.Extra);
        Assert.NotNull(image.Locator);
        var line = BrowserCode.Line(image);
        Assert.StartsWith("await ExpectImage(page, \"area\", \"10,10,100,60\", ", line);
        Assert.Contains("panel", line);
        await _page.EvaluateAsync("() => document.getElementById('panel').remove()");
    }

    [Fact]
    public async Task Search_lights_up_the_matches_and_a_text_with_digits_offers_its_shape_and_a_number()
    {
        if (_page is null) return;
        await Mode("assert");
        await Hover("#b");
        await _page.Keyboard.PressAsync("/");
        await _page.Keyboard.TypeAsync("beta");
        await _page.Keyboard.PressAsync("Enter");
        await _page.WaitForFunctionAsync("() => window.__tstHook.ui().pop.style.display === 'block'");
        Assert.Contains("beta", await _page.EvaluateAsync<string>("() => window.__tstHook.ui().pop.textContent"));
        await _page.Keyboard.PressAsync("Escape");
        await Mode("assert");
        var x = await _page.Locator(".x").BoundingBoxAsync(); await _page.Mouse.ClickAsync(x!.X + 4, x.Y + 4);
        await _page.WaitForFunctionAsync("() => window.__tstHook.ui().pop.style.display === 'block'");
        var pattern = await _page.EvaluateAsync<string>("() => [...window.__tstHook.ui().pop.querySelectorAll('input')].map(i => i.value).find(v => v.startsWith('^'))");
        Assert.Equal(@"^Order ORD-\d{5}$", pattern);
        var action = new RecordedAction("expectmatch", new RecordedLocator("css", ".x"), pattern);
        Assert.Equal(@"await Assertions.Expect(page.Locator("".x"")).ToHaveTextAsync(new Regex(""^Order ORD-\\d{5}$""));", BrowserCode.Line(action));
    }

    [Fact]
    public async Task An_area_picture_is_saved_the_first_time_then_compared()
    {
        if (_page is null) return;
        var folder = Path.Combine(Path.GetTempPath(), "area-" + Guid.NewGuid().ToString("N"));
        try
        {
            var globals = new BrowserGlobals { Runtime = new LoadTestingTool.Domain.ScriptRuntime(new LoadTestingTool.Domain.ExecutionContext(), null), page = _page, context = _page.Context, browser = _browser!, BaselineFolder = folder };
            await globals.ExpectArea(_page, "green", "20,300,100,40");
            Assert.True(File.Exists(Path.Combine(folder, "green.png")));
            await globals.ExpectArea(_page, "green", "20,300,100,40");
            await _page.EvaluateAsync("() => document.querySelector('div[style]').style.background = '#c00'");
            var error = await Assert.ThrowsAsync<PlaywrightException>(() => globals.ExpectArea(_page, "green", "20,300,100,40", timeoutMs: 300));
            Assert.Contains("differs", error.Message);
            await globals.ExpectArea(_page, "green", "20,300,100,40|0,0,100,40", timeoutMs: 300);   // all of it left out
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }
}
