using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

/// <summary>Name each action: with the toolbar's box ticked a click waits for a name (nothing happens on the page), Save makes the click for real and the recorded action carries the name.</summary>
public class NameModeTests : IAsyncLifetime
{
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IPage? _page;
    private BrowserRecorder? _recorder;
    private readonly List<RecordedAction> _actions = [];
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    public async Task InitializeAsync()
    {
        if (!HasChrome) return;
        _pw = await Playwright.CreateAsync();
        _browser = await _pw.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true, Args = ["--no-sandbox"] });
        var context = await _browser.NewContextAsync();
        _recorder = new BrowserRecorder();
        _recorder.Recorded += a => { lock (_actions) _actions.Add(a); };
        await _recorder.AttachAsync(context);
        _page = await context.NewPageAsync();
        await _page.GotoAsync("data:text/html;charset=utf-8," + Uri.EscapeDataString("<button id=b onclick=\"document.title = String(Number(document.title || 0) + 1)\">Create account</button><input id=n placeholder='Full name'><ul><li>a</li></ul>"));
        await _page.WaitForFunctionAsync("() => !!window.__tstHook && !!window.__tstHook.ui()");
    }

    public async Task DisposeAsync() { if (_recorder is not null) await _recorder.DisposeAsync(); if (_browser is not null) await _browser.CloseAsync(); _pw?.Dispose(); }

    private async Task NameEachAsync(bool on)
    {
        await _page!.EvaluateAsync("() => window.__tstHook.ui().nameButton.onclick()");
        for (var i = 0; i < 100 && _recorder!.NameEach != on; i++) await Task.Delay(50);
    }

    private async Task ClickAsync(string selector)
    {
        var box = await _page!.Locator(selector).BoundingBoxAsync();
        await _page.Mouse.ClickAsync(box!.X + box.Width / 2, box.Y + box.Height / 2);
    }

    private async Task<string> AnswerAsync(string? name, bool skip = false)
    {
        await _page!.WaitForFunctionAsync("() => window.__tstHook.ui().pop.style.display === 'block'");
        return await _page.EvaluateAsync<string>("""
            ([name, skip]) => {
              const rows = [...window.__tstHook.ui().pop.children].slice(1);
              const row = rows[0], input = row.querySelector('input'), shown = input.value;
              if (name !== null) input.value = name;
              if (skip) [...window.__tstHook.ui().pop.children].find(r => r.textContent.startsWith('No name')).click();
              else [...row.querySelectorAll('div')].filter(d => d.textContent === 'Save').pop().click();
              return shown;
            }
            """, new object?[] { name, skip });
    }

    private async Task<RecordedAction> WaitActionAsync(string kind)
    {
        for (var i = 0; i < 100; i++) { lock (_actions) { var found = _actions.FirstOrDefault(a => a.Kind == kind); if (found is not null) return found; } await Task.Delay(50); }
        throw new Xunit.Sdk.XunitException("no " + kind + " was recorded");
    }

    [Fact]
    public async Task A_click_waits_for_its_name_then_happens_and_is_recorded_with_the_name()
    {
        if (_page is null) return;
        await NameEachAsync(true);
        await ClickAsync("#b");
        var offered = await AnswerAsync("Create the account");
        Assert.Equal("Click Create account", offered);   // the default name
        var action = await WaitActionAsync("click");
        Assert.Equal("Create the account", action.Name);
        Assert.Equal("1", await _page.TitleAsync());   // the click really happened, once
        Assert.Contains("Create the account", action.Describe());
        lock (_actions) Assert.DoesNotContain(_actions, a => a.Kind is "performclick" or "namemode");
    }

    [Fact]
    public async Task Nothing_happens_before_the_name_is_given_and_skipping_it_still_clicks()
    {
        if (_page is null) return;
        await NameEachAsync(true);
        await ClickAsync("#b");
        await _page.WaitForFunctionAsync("() => window.__tstHook.ui().pop.style.display === 'block'");
        Assert.Equal(string.Empty, await _page.TitleAsync());
        lock (_actions) Assert.Empty(_actions);
        await AnswerAsync(null, skip: true);
        var action = await WaitActionAsync("click");
        Assert.Equal(string.Empty, action.Name);
        Assert.Equal("1", await _page.TitleAsync());
    }

    [Fact]
    public async Task A_field_is_named_by_the_click_and_the_name_goes_to_what_is_typed()
    {
        if (_page is null) return;
        await NameEachAsync(true);
        await ClickAsync("#n");
        Assert.Equal("Fill Full name", await AnswerAsync("Customer name"));
        await _page.WaitForFunctionAsync("() => document.activeElement && document.activeElement.id === 'n'");   // the click that follows Save puts the cursor in the field
        await _page.Keyboard.TypeAsync("Anna");
        await _page.Locator("#n").BlurAsync();
        var action = await WaitActionAsync("fill");
        Assert.Equal("Anna", action.Value);
        Assert.Equal("Customer name", action.Name);
    }

    [Fact]
    public async Task The_name_is_saved_above_the_line_read_back_when_editing_and_named_when_the_step_fails()
    {
        var action = new RecordedAction("click", new RecordedLocator("css", "#nope"), Name: "Login button");
        var script = BrowserCode.Generate([action]);
        Assert.Contains("// tst-name: Login button", script);
        var back = BrowserCode.ParseScript(script);
        Assert.Equal("Login button", back.Single().Name);
        Assert.DoesNotContain("tst-name", back.Single().Value);
        Assert.Contains("At(\"Login button\");", BrowserCode.WithActionNames(script));
        if (!HasChrome) return;
        var failing = script.Replace("ClickAsync()", "ClickAsync(new() { Timeout = 300 })");
        var result = await new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "Named", StepType = StepType.Browser, StepConfig = "{\"Channel\":\"chrome\",\"Screenshot\":\"never\"}" },
            Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), TemplateText = "await page.SetContentAsync(\"<p>x</p>\");\n" + failing, CancellationToken = CancellationToken.None
        });
        Assert.False(result.Succeeded);
        Assert.StartsWith("Action \"Login button\": ", result.ErrorMessage);
    }
}

/// <summary>"default" for the browser: Edge when it is installed, else Chrome, else the Chromium Playwright installs; the name of an action shows in the step-through panel.</summary>
public class DefaultBrowserTests
{
    [Fact]
    public void Default_means_Edge_then_Chrome_then_the_bundled_Chromium_and_anything_else_is_kept()
    {
        var before = Environment.GetEnvironmentVariable("TST_DEFAULT_BROWSER");
        try
        {
            Environment.SetEnvironmentVariable("TST_DEFAULT_BROWSER", null);
            var expected = BrowserLaunch.IsInstalled("msedge") ? "msedge" : BrowserLaunch.IsInstalled("chrome") ? "chrome" : "chromium";
            Assert.Equal(expected, BrowserLaunch.ResolveDefault("default"));
            Assert.Equal(expected, BrowserLaunch.ResolveDefault(""));
            Assert.Equal(expected, BrowserLaunch.ResolveDefault(null));
            var hidden = BrowserLaunch.IsInstalled("chrome") ? "chrome" : BrowserLaunch.IsInstalled("msedge") ? "msedge" : "chromium";
            Assert.Equal(hidden, BrowserLaunch.ResolveDefault("default", headless: true));   // hidden: Chrome first (a policy can forbid headless Edge)
            Assert.Equal("firefox", BrowserLaunch.ResolveDefault("Firefox"));
            Assert.Equal("chrome", BrowserLaunch.ResolveDefault("chrome"));   // a browser that is written down is used as it is (and fails when it is missing)
            Environment.SetEnvironmentVariable("TST_DEFAULT_BROWSER", "firefox");
            Assert.Equal("firefox", BrowserLaunch.ResolveDefault("default"));
            Assert.Equal(("chromium", "chrome"), BrowserRecorder.Resolve("chrome"));
            Assert.Equal(new BrowserStepOptions().Browser, "default");
        }
        finally { Environment.SetEnvironmentVariable("TST_DEFAULT_BROWSER", before); }
    }

    [Fact]
    public void The_launch_options_of_default_use_the_installed_browser_as_channel()
    {
        Environment.SetEnvironmentVariable("TST_DEFAULT_BROWSER", null);
        var options = BrowserLaunch.Options("default", true, null, false);
        var installed = BrowserLaunch.ResolveDefault("default");
        Assert.Equal(installed is "msedge" or "chrome" ? installed : null, options.Channel);
    }

    [Fact]
    public void An_action_name_leads_the_title_in_the_step_through_panel()
    {
        var script = BrowserCode.Generate([new RecordedAction("click", new RecordedLocator("css", "#go"), Name: "Start the order"), new RecordedAction("click", new RecordedLocator("css", "#x"))]);
        var items = BrowserStepThrough.Split(script).Items;
        Assert.StartsWith("Start the order  ·  ", items[0].Title);
        Assert.DoesNotContain("·", items[1].Title);
    }
}

/// <summary>⏸ Pause in the toolbar: the person looks around in the page and nothing is recorded until ● Record is pressed.</summary>
public class PauseRecordingTests : IAsyncLifetime
{
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IPage? _page;
    private BrowserRecorder? _recorder;
    private readonly List<RecordedAction> _actions = [];
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    public async Task InitializeAsync()
    {
        if (!HasChrome) return;
        _pw = await Playwright.CreateAsync();
        _browser = await _pw.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true, Args = ["--no-sandbox"] });
        var context = await _browser.NewContextAsync();
        _recorder = new BrowserRecorder();
        _recorder.Recorded += a => { lock (_actions) _actions.Add(a); };
        await _recorder.AttachAsync(context);
        _page = await context.NewPageAsync();
        await _page.GotoAsync("data:text/html;charset=utf-8," + Uri.EscapeDataString("<button id=a onclick=\"document.title+='a'\">A</button><button id=b>B</button><input id=t>"));
        await _page.WaitForFunctionAsync("() => !!window.__tstHook && !!window.__tstHook.ui()");
    }

    public async Task DisposeAsync() { if (_recorder is not null) await _recorder.DisposeAsync(); if (_browser is not null) await _browser.CloseAsync(); _pw?.Dispose(); }

    [Fact]
    public async Task While_paused_clicks_and_typing_work_in_the_page_but_are_not_recorded()
    {
        if (_page is null) return;
        await _page.EvaluateAsync("() => window.__tstHook.setMode('pause')");
        for (var i = 0; i < 50 && !_recorder!.Paused; i++) await Task.Delay(50);
        Assert.True(_recorder!.Paused);
        await _page.Locator("#a").ClickAsync();
        await _page.Locator("#t").FillAsync("hello"); await _page.Keyboard.PressAsync("Enter");
        await Task.Delay(500);
        Assert.Equal("a", await _page.TitleAsync());   // the page still got the click
        lock (_actions) Assert.Empty(_actions);
        // ● Record: recording goes on
        await _page.EvaluateAsync("() => window.__tstHook.setMode('record')");
        for (var i = 0; i < 50 && _recorder.Paused; i++) await Task.Delay(50);
        await _page.Locator("#b").ClickAsync();
        for (var i = 0; i < 50; i++) { lock (_actions) if (_actions.Count > 0) break; await Task.Delay(50); }
        lock (_actions) Assert.Contains(_actions, a => a.Kind == "click");
    }

    [Fact]
    public async Task The_toolbar_has_a_Pause_button_that_pauses_and_Record_goes_on()
    {
        if (_page is null) return;
        var bar = await _page.EvaluateAsync<string>("() => Object.keys(window.__tstHook.ui().buttons).join(',')");
        Assert.Contains("pause", bar);
    }
}
