using LoadTestingTool.Execution;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

public class PopupBarTests
{
    [Theory]
    [InlineData("var w=window.open('http://old.test/p','p','width=500,height=400'); return false;")]
    [InlineData("var w=window.open('about:blank','p'); w.location='http://old.test/p'; return false;")]
    [InlineData("window.open('http://old.test/p','_blank','noopener'); return false;")]
    [InlineData("var w=window.open('','p'); w.document.write('<h1>x</h1>'); w.document.close(); return false;")]
    public async Task The_bar_shows_in_every_kind_of_popup(string open)
    {
        if (!File.Exists("/opt/google/chrome/chrome")) return;
        await using var recorder = new BrowserRecorder();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true, Args = ["--no-sandbox"] });
        var context = await browser.NewContextAsync();
        await recorder.AttachAsync(context);
        await context.RouteAsync("http://old.test/**", r => r.FulfillAsync(new() { ContentType = "text/html", Body = r.Request.Url.EndsWith("/p") ? "<html><body><button>In popup</button></body></html>" : $"<a id=o href=# onclick=\"{open}\">Open</a>" }));
        var page = await context.NewPageAsync();
        await page.GotoAsync("http://old.test/");
        var popup = await context.RunAndWaitForPageAsync(() => page.ClickAsync("#o"));
        var shown = false;
        for (var i = 0; i < 30 && !shown; i++)
        {
            await Task.Delay(100);
            shown = await popup.EvaluateAsync<bool>("() => !!(window.__tstHook && window.__tstHook.ui() && window.__tstHook.ui().host.isConnected)");
        }
        Assert.True(shown, open);
    }

    [Fact]
    public async Task A_popup_that_is_a_frameset_still_gets_a_visible_bar()
    {
        if (!File.Exists("/opt/google/chrome/chrome")) return;
        await using var recorder = new BrowserRecorder();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true, Args = ["--no-sandbox"] });
        var context = await browser.NewContextAsync();
        await recorder.AttachAsync(context);
        await context.RouteAsync("http://old.test/**", r => r.FulfillAsync(new() { ContentType = "text/html", Body = r.Request.Url.EndsWith("/p") ? "<html><frameset rows='*,40'><frame name=MAIN src='/f'><frame name=BOTTOM src='/f'></frameset></html>" : r.Request.Url.EndsWith("/f") ? "<html><body><button>In frame</button></body></html>" : "<a id=o href=# onclick=\"window.open('/p','p'); return false;\">Open</a>" }));
        var page = await context.NewPageAsync();
        await page.GotoAsync("http://old.test/");
        var popup = await context.RunAndWaitForPageAsync(() => page.ClickAsync("#o"));
        await Task.Delay(1500);
        // the bar must be drawn: it is found in a frame of the frameset (the top document cannot show anything)
        var host = false;
        foreach (var f in popup.Frames) host |= await f.EvaluateAsync<bool>("() => { const u = window.__tstHook && window.__tstHook.ui(); return !!(u && u.bar && u.host.isConnected && document.elementFromPoint(innerWidth / 2, 20) === u.host); }");
        Assert.True(host);
        // pressing a button of that bar switches the mode of the whole page set
        foreach (var f in popup.Frames) await f.EvaluateAsync("() => { const u = window.__tstHook && window.__tstHook.ui(); if (u && u.bar && u.buttons) u.buttons.assert.click(); }");
        await Task.Delay(500);
        foreach (var f in popup.Frames) Assert.Equal("assert", await f.EvaluateAsync<string>("() => window.__tstHook ? window.__tstHook.mode() : 'assert'"));
    }

    [Fact]
    public async Task The_bar_comes_back_in_a_popup_whose_document_is_rewritten_without_touching_it()
    {
        if (!File.Exists("/opt/google/chrome/chrome")) return;
        await using var recorder = new BrowserRecorder();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true, Args = ["--no-sandbox"] });
        var context = await browser.NewContextAsync();
        await recorder.AttachAsync(context);
        await context.RouteAsync("http://old.test/**", r => r.FulfillAsync(new() { ContentType = "text/html", Body = "<a id=o href=# onclick=\"var w=window.open('','p'); w.document.open(); w.document.write('<html><body><button id=b>In popup</button></body></html>'); w.document.close(); return false;\">Open</a>" }));
        var page = await context.NewPageAsync();
        var errors = new List<string>();
        context.WebError += (_, e) => errors.Add(e.Error);
        await page.GotoAsync("http://old.test/");
        var popup = await context.RunAndWaitForPageAsync(() => page.ClickAsync("#o"));
        // nobody moves the mouse in the popup: the bar must be there by itself
        var shown = false;
        for (var i = 0; i < 30 && !shown; i++)
        {
            await Task.Delay(100);
            shown = await popup.EvaluateAsync<bool>("() => !!(window.__tstHook && window.__tstHook.ui() && window.__tstHook.ui().host.isConnected)");
        }
        var err = await popup.EvaluateAsync<string>("() => String(window.__tstHook && window.__tstHook.ui())");
        Assert.True(shown, err + " " + string.Join("|", errors));
    }
}
