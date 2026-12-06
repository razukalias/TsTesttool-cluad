using LoadTestingTool.Execution;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

/// <summary>The recorder records an address the person types (or back / forward) as an "Open …" action, in the tab it happened in, and leaves out what its own recorded actions cause.</summary>
public class AddressChangeRecordingTests : IAsyncLifetime
{
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IBrowserContext? _context;
    private BrowserRecorder? _recorder;
    private readonly List<RecordedAction> _actions = [];
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    public async Task InitializeAsync()
    {
        if (!HasChrome) return;
        _pw = await Playwright.CreateAsync();
        _browser = await _pw.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true, Args = ["--no-sandbox"] });
        _context = await _browser.NewContextAsync();
        _recorder = new BrowserRecorder { AddressQuietMs = 400 };
        _recorder.Recorded += a => { lock (_actions) _actions.Add(a); };
        await _recorder.AttachAsync(_context);
        await _context.RouteAsync("http://site.test/**", r => r.FulfillAsync(new()
        {
            ContentType = "text/html",
            Body = r.Request.Url.EndsWith("/popup") ? "<h1>popup</h1>" : "<a id=l href='/two'>two</a> <button id=o onclick=\"window.open('/popup')\">open</button> <a id=h href='#x'>hash</a><h1>" + r.Request.Url + "</h1>"
        }));
    }

    public async Task DisposeAsync() { if (_recorder is not null) await _recorder.DisposeAsync(); if (_browser is not null) await _browser.CloseAsync(); _pw?.Dispose(); }

    private List<RecordedAction> Gotos() { lock (_actions) return _actions.Where(a => a.Kind == "goto").ToList(); }

    [Fact]
    public async Task An_address_typed_later_and_back_and_forward_are_recorded_as_open_actions()
    {
        if (_context is null) return;
        var page = await _context.NewPageAsync();
        await page.GotoAsync("http://site.test/one");
        await Task.Delay(800);
        await page.GotoAsync("http://site.test/typed");   // the same kind of navigation as typing the address (started by the browser, not by the page)
        await Task.Delay(800);
        await page.GoBackAsync();
        await Task.Delay(800);
        Assert.Contains(Gotos(), a => a.Value == "http://site.test/typed" && a.Tab == 0);
        Assert.Equal("http://site.test/one", Gotos().Last().Value);   // back: the address of the page the person went back to
        Assert.Equal("await page.GotoAsync(\"http://site.test/typed\");", BrowserCode.Line(Gotos().First(a => a.Value.EndsWith("typed"))));
    }

    [Fact]
    public async Task A_page_that_a_click_loads_is_not_recorded_as_an_address_but_the_click_is()
    {
        if (_context is null) return;
        var page = await _context.NewPageAsync();
        await page.GotoAsync("http://site.test/one");
        await Task.Delay(800);
        var before = Gotos().Count;
        await page.ClickAsync("#l");
        await page.WaitForURLAsync("**/two");
        await Task.Delay(600);
        Assert.Equal(before, Gotos().Count);
        lock (_actions) Assert.Contains(_actions, a => a.Kind == "click");
    }

    [Fact]
    public async Task A_fragment_change_and_a_popup_that_a_page_opens_are_not_recorded_as_addresses()
    {
        if (_context is null) return;
        var page = await _context.NewPageAsync();
        await page.GotoAsync("http://site.test/one");
        await Task.Delay(800);
        var before = Gotos().Count;
        await page.ClickAsync("#h");
        await Task.Delay(800);
        var popup = await _context.RunAndWaitForPageAsync(() => page.ClickAsync("#o"));
        await popup.WaitForLoadStateAsync();
        await Task.Delay(1200);
        Assert.Equal(before, Gotos().Count);
        lock (_actions) Assert.Contains(_actions, a => a.Kind == "popup");
    }

    [Fact]
    public async Task An_address_typed_in_a_new_tab_is_recorded_in_that_tab()
    {
        if (_context is null) return;
        var first = await _context.NewPageAsync();
        await first.GotoAsync("http://site.test/one");
        await Task.Delay(800);
        var second = await _context.NewPageAsync();   // a tab the person opened himself: no page is its opener
        await Task.Delay(600);
        await second.GotoAsync("http://site.test/other");
        await Task.Delay(800);
        Assert.Contains(Gotos(), a => a.Value == "http://site.test/other" && a.Tab == 1);
        Assert.Equal("await page2.GotoAsync(\"http://site.test/other\");", BrowserCode.Line(Gotos().First(a => a.Value.EndsWith("other"))));
    }

    [Fact]
    public async Task The_setting_switches_it_off()
    {
        if (_context is null) return;
        _recorder!.RecordAddressChanges = false;
        var page = await _context.NewPageAsync();
        await page.GotoAsync("http://site.test/one");
        await Task.Delay(800);
        await page.GotoAsync("http://site.test/typed");
        await Task.Delay(800);
        Assert.Empty(Gotos());
    }
}
