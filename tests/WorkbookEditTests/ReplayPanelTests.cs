using LoadTestingTool.Execution;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

/// <summary>The panel in the page while Edit recording replays: it shows the actions and where the replay is, and its buttons come back as commands.</summary>
public class ReplayPanelTests : IAsyncLifetime
{
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IPage? _page;
    private BrowserRecorder? _recorder;
    private readonly List<(string Command, string Arg)> _commands = [];
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    private const string Stopped = """{"mode":"stopped","message":"Action 2: it did not work","canReplayRest":false,"rows":[{"i":0,"t":"1. Open the page","s":"done","edit":true,"pick":false,"value":true,"n":"","v":"http://x"},{"i":1,"t":"2. Click button 'Go'","s":"failed","edit":true,"pick":true,"value":false,"n":"Go on","v":""},{"i":2,"t":"3. Fill 'Name'","s":"pending","edit":true,"pick":true,"value":true,"n":"","v":"Anna"}]}""";

    public async Task InitializeAsync()
    {
        if (!HasChrome) return;
        _pw = await Playwright.CreateAsync();
        _browser = await _pw.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true, Args = ["--no-sandbox"] });
        var context = await _browser.NewContextAsync();
        _recorder = new BrowserRecorder();
        _recorder.PanelCommand += (c, a) => { lock (_commands) _commands.Add((c, a)); };
        await _recorder.AttachAsync(context);
        _page = await context.NewPageAsync();
        await _page.GotoAsync("data:text/html;charset=utf-8," + Uri.EscapeDataString("<button id=b>Go</button>"));
        await _page.WaitForFunctionAsync("() => !!window.__tstHook && !!window.__tstHook.ui()");
    }

    public async Task DisposeAsync() { if (_recorder is not null) await _recorder.DisposeAsync(); if (_browser is not null) await _browser.CloseAsync(); _pw?.Dispose(); }

    private async Task<(string Command, string Arg)> NextCommandAsync(int before)
    {
        for (var i = 0; i < 100; i++) { lock (_commands) { if (_commands.Count > before) return _commands[^1]; } await Task.Delay(50); }
        throw new Xunit.Sdk.XunitException("the panel sent no command");
    }

    private Task ClickAsync(string text, int nth = 0) => _page!.EvaluateAsync("([t, n]) => [...window.__tstHook.panel().querySelectorAll('div,span')].filter(d => d.textContent === t)[n].click()", new object[] { text, nth });

    [Fact]
    public async Task The_panel_shows_the_actions_with_where_the_replay_stopped_and_its_buttons_send_commands()
    {
        if (_page is null) return;
        await _recorder!.SetPanelAsync(Stopped);
        await _page.WaitForFunctionAsync("() => window.__tstHook.panel() && window.__tstHook.panel().style.display === 'flex'");
        var text = await _page.EvaluateAsync<string>("() => window.__tstHook.panel().textContent");
        Assert.Contains("2. Click button 'Go'", text); Assert.Contains("Retry", text); Assert.Contains("Record from here", text); Assert.Contains("delete the rest", text); Assert.Contains("✗", text);
        int n;
        lock (_commands) n = _commands.Count; await ClickAsync("↻ Retry"); Assert.Equal("retry", (await NextCommandAsync(n)).Command);
        lock (_commands) n = _commands.Count; await ClickAsync("Skip"); Assert.Equal("skip", (await NextCommandAsync(n)).Command);
        lock (_commands) n = _commands.Count; await ClickAsync("● Record from here"); Assert.Equal("recordhere", (await NextCommandAsync(n)).Command);
    }

    [Fact]
    public async Task A_row_can_be_renamed_and_changed_picked_or_removed_from_the_panel()
    {
        if (_page is null) return;
        await _recorder!.SetPanelAsync(Stopped);
        await _page.WaitForFunctionAsync("() => window.__tstHook.panel() && window.__tstHook.panel().style.display === 'flex'");
        int n;
        lock (_commands) n = _commands.Count; await ClickAsync("✎", 2);   // the third row: it has a value
        await _page.EvaluateAsync("() => { const ins = window.__tstHook.panel().querySelectorAll('input'); ins[0].value = 'Customer'; ins[1].value = 'Berit'; }");
        await ClickAsync("Save");
        var edit = await NextCommandAsync(n);
        Assert.Equal("edit", edit.Command);
        Assert.Contains("\"i\":2", edit.Arg); Assert.Contains("Customer", edit.Arg); Assert.Contains("Berit", edit.Arg);
        lock (_commands) n = _commands.Count; await ClickAsync("⌖", 0);   // the second row (the first has no element to pick)
        var pick = await NextCommandAsync(n);
        Assert.Equal("pickfor", pick.Command); Assert.Contains("\"i\":1", pick.Arg);
        Assert.Equal("pick", await _page.EvaluateAsync<string>("() => window.__tstHook.mode()"));   // the page waits for the click on the right element
        lock (_commands) n = _commands.Count; await ClickAsync("✕", 1);
        var delete = await NextCommandAsync(n);
        Assert.Equal("delete", delete.Command); Assert.Contains("\"i\":1", delete.Arg);
    }

    [Fact]
    public async Task While_the_replay_runs_the_rows_cannot_be_edited_and_a_new_page_gets_the_panel_again()
    {
        if (_page is null) return;
        await _recorder!.SetPanelAsync(Stopped.Replace("\"mode\":\"stopped\"", "\"mode\":\"running\""));
        await _page.WaitForFunctionAsync("() => window.__tstHook.panel() && window.__tstHook.panel().style.display === 'flex'");
        var text = await _page.EvaluateAsync<string>("() => window.__tstHook.panel().textContent");
        Assert.Contains("Stop replay", text); Assert.DoesNotContain("✎", text); Assert.DoesNotContain("Retry", text);
        await _page.GotoAsync("data:text/html;charset=utf-8," + Uri.EscapeDataString("<p>next page</p>"));
        await _page.WaitForFunctionAsync("() => window.__tstHook && window.__tstHook.panel() && window.__tstHook.panel().textContent.includes('Stop replay')");
    }

    [Fact]
    public async Task Record_from_the_stop_point_then_replay_the_rest_in_the_same_page()
    {
        if (_page is null || _browser is null) return;
        _recorder!.UseBrowser(_browser, _page);
        var at = new List<int>(); var recorded = new List<RecordedAction>();
        _recorder.ReplayAt += a => at.Add(a);
        _recorder.Recorded += a => recorded.Add(a);
        var steps = new List<ReplayStep>
        {
            new("await page.GotoAsync(\"data:text/html;charset=utf-8,\" + Uri.EscapeDataString(\"<button id=b onclick=\\\"this.textContent='clicked'\\\">Go</button><input id=n>\"));", 0),
            new("await page.Locator(\"#missing\").ClickAsync(new() { Timeout = 300 });", 1),
            new("await page.Locator(\"#n\").FillAsync(\"Anna\");", 2),
        };
        _recorder.ReplayPauseMs = 0;
        var stopped = await _recorder.ResumeReplayAsync(steps, 0);
        Assert.False(stopped.Finished); Assert.Equal(1, stopped.At); Assert.NotNull(stopped.Error);
        Assert.Equal([0, 1], at);
        // the person takes over at the action that failed: what they click is recorded again
        _recorder.TakeOver();
        var box = await _page.Locator("#b").BoundingBoxAsync();
        await _page.Mouse.ClickAsync(box!.X + box.Width / 2, box.Y + box.Height / 2);
        for (var i = 0; i < 100 && !recorded.Any(a => a.Kind == "click"); i++) await Task.Delay(50);
        Assert.Contains(recorded, a => a.Kind == "click");
        // and the rest of the actions are replayed in that same page, after the recorded ones
        var rest = await _recorder.ResumeReplayAsync(steps.Where(x => x.Action != 1).ToList(), 2);
        Assert.True(rest.Finished, rest.Error);
        Assert.Equal("Anna", await _page.Locator("#n").InputValueAsync());
        Assert.Equal("clicked", await _page.Locator("#b").TextContentAsync());
    }

    [Fact]
    public async Task A_replay_that_goes_step_by_step_waits_before_each_action_and_a_snapshot_can_be_taken()
    {
        if (_page is null) return;
        _recorder!.UseBrowser(_browser!, _page);
        _recorder.StepByStep = true;
        var steps = new List<ReplayStep> { new("await page.EvaluateAsync(\"document.title = 'a'\");", 0), new("await page.EvaluateAsync(\"document.title += 'b'\");", 1), new("await page.EvaluateAsync(\"document.title += 'c'\");", 2) };
        var first = await _recorder.ResumeReplayAsync(steps, 0);
        Assert.False(first.Finished); Assert.True(first.Paused); Assert.Equal(1, first.At);
        Assert.Equal("a", await _page.TitleAsync());
        var second = await _recorder.ResumeReplayAsync(steps, 1);
        Assert.True(second.Paused); Assert.Equal(2, second.At); Assert.Equal("ab", await _page.TitleAsync());
        _recorder.StepByStep = false;
        var last = await _recorder.ResumeReplayAsync(steps, 2);
        Assert.True(last.Finished); Assert.Equal("abc", await _page.TitleAsync());
        var root = Path.Combine(Path.GetTempPath(), "snap-" + Guid.NewGuid().ToString("N"));
        var folder = await _recorder.SnapshotAsync(root, "after the replay");
        Assert.True(Directory.Exists(folder)); Assert.True(File.Exists(Path.Combine(folder, "snapshot.txt")));
    }

    [Fact]
    public async Task A_paused_panel_has_Next_Run_all_and_Snapshot_buttons()
    {
        if (_page is null) return;
        await _recorder!.SetPanelAsync(Stopped.Replace("\"mode\":\"stopped\"", "\"mode\":\"stopped\",\"paused\":true"));
        await _page.WaitForFunctionAsync("() => window.__tstHook.panel() && window.__tstHook.panel().style.display === 'flex'");
        int n;
        lock (_commands) n = _commands.Count; await ClickAsync("Next ▶"); Assert.Equal("next", (await NextCommandAsync(n)).Command);
        lock (_commands) n = _commands.Count; await ClickAsync("Run all"); Assert.Equal("runall", (await NextCommandAsync(n)).Command);
        lock (_commands) n = _commands.Count; await ClickAsync("📷 Snapshot"); Assert.Equal("snapshot", (await NextCommandAsync(n)).Command);
    }

    [Fact]
    public async Task The_panel_marks_checks_and_actions_and_offers_the_column_choice_for_a_check()
    {
        if (_page is null) return;
        const string state = """{"mode":"recording","message":"","cols":["Status","Title"],"canReplayRest":false,"rows":[{"i":0,"t":"1. Click button 'Go'","s":"done","edit":true,"pick":true,"value":false,"n":"","v":"","k":"action","col":"","colable":false},{"i":1,"t":"2. Check the text","s":"done","edit":true,"pick":true,"value":true,"n":"","v":"x","k":"check","col":"Title","colable":true}]}""";
        await _recorder!.SetPanelAsync(state);
        await _page.WaitForFunctionAsync("() => window.__tstHook.panel() && window.__tstHook.panel().style.display === 'flex'");
        var text = await _page.EvaluateAsync<string>("() => window.__tstHook.panel().textContent");
        Assert.Contains("✓ check", text); Assert.Contains("action", text); Assert.Contains("▦ Title", text);
        // ✎ on the check opens the choice; Save sends it
        await _page.EvaluateAsync("() => [...window.__tstHook.panel().querySelectorAll('span')].filter(d => d.textContent === '✎')[1].click()");
        var options = await _page.EvaluateAsync<string>("() => [...window.__tstHook.panel().querySelectorAll('select option')].map(o => o.value).join(',')");
        Assert.Equal("script,new,existing", options);
        int n; lock (_commands) n = _commands.Count;
        await ClickAsync("Save");
        var (command, arg) = await NextCommandAsync(n);
        Assert.Equal("edit", command); Assert.Contains("\"judge\":\"existing\"", arg); Assert.Contains("\"col\":\"Title\"", arg);
    }
}
