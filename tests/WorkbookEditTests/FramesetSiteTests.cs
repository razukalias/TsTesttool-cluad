using System.Diagnostics;
using System.Text;
using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

/// <summary>An old-style site: a frameset of named frames (not iframes), a big page with nested tables and an image link that has only a class, a title and an onclick.</summary>
public class FramesetSiteTests : IAsyncLifetime
{
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IBrowserContext? _context;
    private IPage? _page;
    private readonly List<RecordedAction> _seen = [];
    private static string? ChromePath() => new[] { "/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser" }.FirstOrDefault(File.Exists);

    private static string Toolbar()
    {
        var sb = new StringBuilder("<html><head><title>Search</title><style>.img_search16,.img_new16{display:block;width:18px;height:16px;background:#c33;cursor:pointer}.img_divider{width:6px}</style></head><body class='background_top' onload='window.loaded=1'><form method='POST' name='MAIN_FORM'><input type='hidden' id='HIDDEN_COMMAND' name='HIDDEN_COMMAND' value='NO_COMMAND'><table class='tableT_Outer'><tbody><tr><td><table class='tableT_Middle'><tbody><tr><td><table class='tableT_Inner'><tbody><tr><td class='img_divider'></td><td>");
        sb.Append("<a class='img_search16' href onclick=\"javascript:return OnSearch();\" alt='Sök' title='Sök'></a>");
        sb.Append("</td><td class='img_divider'></td><td><a class='img_new16' href onclick='return OnNew();' title='Ny'></a></td></tr></tbody></table></td></tr></tbody></table></td></tr></tbody></table></form>");
        for (var i = 0; i < 300; i++) sb.Append("<a href='#" + i + "' class='row'>Item " + i + "</a> ");
        sb.Append("<table>");
        for (var r = 0; r < 600; r++) sb.Append("<tr><td>Row " + r + "</td><td><span>A" + r + "</span></td><td><input type='checkbox' name='c" + r + "'></td></tr>");
        sb.Append("</table><script>function OnSearch(){ window.searched = (window.searched||0)+1; document.title='searched'; return false; } function OnNew(){ return false; }</script></body></html>");
        return sb.ToString();
    }

    public async Task InitializeAsync()
    {
        if (ChromePath() is not { } chrome) return;
        _pw = await Playwright.CreateAsync();
        _browser = await _pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true, ExecutablePath = chrome, Args = ["--no-sandbox"] });
        _context = await _browser.NewContextAsync();
        await _context.ExposeBindingAsync("__tstRecord", (BindingSource source, string json) => { if (BrowserRecorder.ActionFromFrame(source.Frame, json) is { } a) lock (_seen) _seen.Add(a); });
        await _context.AddInitScriptAsync(BrowserRecorder.RecorderScript);
        await _context.RouteAsync("http://old.test/**", async route =>
        {
            var path = new Uri(route.Request.Url).AbsolutePath;
            var body = path switch
            {
                "/" => "<html><head><title>Monitoring</title></head><frameset id='MAIN_FRAMESET' cols='130,*,0,0' border='0'><frame noresize scrolling='YES' name='TOC_FRAME' src='/toc'><frameset id='RIGHT_FRAME_SET' rows='0,66,*'><frame noresize scrolling='NO' name='GARBAGE_FRAME' src='/empty'><frame noresize scrolling='NO' name='TOOLBAR_FRAME' src='/toolbar'><frame name='MAIN_FRAME' src='/empty'></frameset></frameset></html>",
                "/toolbar" => Toolbar(),
                _ => "<html><body>" + path + "</body></html>",
            };
            await route.FulfillAsync(new RouteFulfillOptions { ContentType = "text/html; charset=utf-8", Body = body });
        });
        _page = await _context.NewPageAsync();
        await _page.GotoAsync("http://old.test/");
        await _page.WaitForFunctionAsync("() => frames.length >= 3");
        // the floating bar of the top page would cover the toolbar frame the tests click in: it is put away
        await _page.EvaluateAsync("() => { const u = window.__tstHook.ui(); if (u && u.bar) u.bar.style.display = 'none'; }");
    }

    public async Task DisposeAsync() { if (_browser is not null) await _browser.CloseAsync(); _pw?.Dispose(); }

    private async Task<(RecordedAction Action, long Ms)> Next(Func<Task> act)
    {
        int before; lock (_seen) before = _seen.Count;
        var watch = Stopwatch.StartNew();
        await act();
        for (var i = 0; i < 400; i++) { lock (_seen) { if (_seen.Count > before) return (_seen[^1], watch.ElapsedMilliseconds); } await Task.Delay(25); }
        throw new Xunit.Sdk.XunitException("nothing was recorded");
    }

    [Fact]
    public async Task A_click_in_a_named_frame_of_a_frameset_is_recorded_quickly_and_plays_back()
    {
        if (_page is null) return;
        var (click, ms) = await Next(() => _page.FrameLocator("frame[name='TOOLBAR_FRAME']").Locator("a.img_search16").ClickAsync());
        var code = BrowserCode.Generate([click]);
        Console.WriteLine($"RECORDED in {ms} ms: {code}");
        foreach (var c in click.Choices ?? []) Console.WriteLine("  choice: " + c.Text);
        Assert.True(ms < 1500, $"recording took {ms} ms");
        // play the recorded line back in a fresh page
        var fresh = await _context!.NewPageAsync();
        await fresh.GotoAsync("http://old.test/");
        await fresh.WaitForFunctionAsync("() => frames.length >= 3");
        var options = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly).AddReferences(ScriptMetadataReferences.Create(typeof(IPage).Assembly))
            .AddImports("System", "System.Linq", "System.Collections.Generic", "System.Threading.Tasks", "System.Text.RegularExpressions", "LoadTestingTool.Domain", "Microsoft.Playwright");
        var globals = new BrowserGlobals { Runtime = new ScriptRuntime(null!, null), page = fresh, context = _context, browser = _browser! };
        await Microsoft.CodeAnalysis.CSharp.Scripting.CSharpScript.EvaluateAsync<object?>(code, options, globals, typeof(BrowserGlobals));
        Assert.Equal("searched", await fresh.Frames.First(f => f.Name == "TOOLBAR_FRAME").EvaluateAsync<string>("() => document.title"));
    }
}

public class BrowserTemplateValidationTests
{
    private const string Code = "await page.GotoAsync(\"http://x.test\");\nawait page.GetByRole(AriaRole.Link, new() { Name = \"a\" }).ClickAsync();";

    [Fact]
    public void A_browser_script_knows_page_and_AriaRole() =>
        Assert.DoesNotContain(LoadTestingTool.Editing.ScriptTemplates.Validate(Code, browser: true), e => e.IsError && e.Message.Contains("does not exist", StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void A_plain_script_does_not() =>
        Assert.NotEmpty(LoadTestingTool.Editing.ScriptTemplates.Validate(Code));
}
