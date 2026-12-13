using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using LoadTestingTool.Execution.Desktop;
using Xunit;

namespace WorkbookEditTests;

/// <summary>Controls found from other controls (rightof, below, row …) and a selector that repairs itself when the program has changed.</summary>
public class DesktopAnchorTests
{
    private static (DesktopGlobals G, SmartWin W) Make(bool repair = false)
    {
        var d = new SmartDriver(); var w = new SmartWin("Customers"); d.Open.Add(w);
        var g = new DesktopGlobals(d, new ScriptRuntime(new LoadTestingTool.Domain.ExecutionContext(), null), CancellationToken.None)
        { TimeoutMs = 700, PollMs = 20, RepairAfterMs = 150, RepairSimilar = repair, ScreensFolder = Path.GetTempPath() };
        return (g, w);
    }

    [Fact]
    public void Selectors_read_the_anchor_parts()
    {
        var s = DesktopSelector.Parse("type=Button; name=Delete; row=Anna");
        Assert.Equal(("Anna", "row", "Button", "Delete"), (s.Anchor, s.AnchorSide, s.ControlType, s.Name));
        Assert.Equal("right", DesktopSelector.Parse("rightof=Name").AnchorSide);
        Assert.Equal("left", DesktopSelector.Parse("leftof=Name").AnchorSide);
        Assert.Equal("below", DesktopSelector.Parse("below=Name").AnchorSide);
        Assert.Equal("near", DesktopSelector.Parse("near=Name").AnchorSide);
    }

    [Fact]
    public async Task Row_finds_the_button_on_the_line_of_the_text_and_not_the_one_of_another_line()
    {
        var (g, w) = Make();
        w.Add(new SmartEl { N = "Anna", Kind = "Text", Place = new(10, 100, 100, 20) });
        var annas = w.Add(new SmartEl { N = "Delete", Kind = "Button", Place = new(300, 100, 60, 20) });
        w.Add(new SmartEl { N = "Bo", Kind = "Text", Place = new(10, 130, 100, 20) });
        var bos = w.Add(new SmartEl { N = "Delete", Kind = "Button", Place = new(300, 130, 60, 20) });
        await g.Window("Customers");
        await g.Click("type=Button; name=Delete; row=Bo");
        Assert.Empty(annas.Log); Assert.Equal(["click"], bos.Log);
        await g.Click("name=Delete; row=Anna");
        Assert.Equal(["click"], annas.Log);
        Assert.False(g.Exists("name=Delete; row=Nobody"));
    }

    [Fact]
    public async Task Rightof_below_leftof_and_above_choose_the_side_and_the_nearest_comes_first()
    {
        var (g, w) = Make();
        w.Add(new SmartEl { N = "Name:", Kind = "Text", Place = new(100, 100, 60, 20) });
        var right = w.Add(new SmartEl { Kind = "Edit", Place = new(170, 100, 150, 20) });
        var farRight = w.Add(new SmartEl { Kind = "Edit", Place = new(400, 100, 150, 20) });
        var below = w.Add(new SmartEl { Kind = "Edit", Place = new(100, 130, 150, 20) });
        var left = w.Add(new SmartEl { Kind = "Edit", Place = new(10, 100, 80, 20) });
        var above = w.Add(new SmartEl { Kind = "Edit", Place = new(100, 70, 150, 20) });
        await g.Window("Customers");
        await g.Fill("rightof=Name", "a"); await g.Fill("rightof=Name; index=1", "b");
        await g.Fill("below=Name", "c"); await g.Fill("leftof=Name", "d"); await g.Fill("above=Name", "e");
        Assert.Equal(("a", "b", "c", "d", "e"), (right.Value, farRight.Value, below.Value, left.Value, above.Value));
    }
}

[Collection("Desktop driver")]
public class DesktopRepairTests : IDisposable
{
    private readonly Func<IDesktopDriver> _before = DesktopDrivers.Factory;
    private readonly SmartDriver _driver = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "repair-" + Guid.NewGuid().ToString("N"));
    public DesktopRepairTests() { DesktopDrivers.Factory = () => _driver; Directory.CreateDirectory(Path.Combine(_root, "Templates")); }
    public void Dispose() { DesktopDrivers.Factory = _before; try { Directory.Delete(_root, true); } catch (IOException) { } }

    private static (DesktopGlobals G, SmartWin W) Make(bool repair = true)
    {
        var d = new SmartDriver(); var w = new SmartWin("Login"); d.Open.Add(w);
        return (new DesktopGlobals(d, new ScriptRuntime(new LoadTestingTool.Domain.ExecutionContext(), null), CancellationToken.None)
        { TimeoutMs = 900, PollMs = 20, RepairAfterMs = 150, RepairSimilar = repair, ScreensFolder = Path.GetTempPath() }, w);
    }

    [Theory]
    [InlineData("Log in", "Login", 1.0)]
    [InlineData("btnSave", "btnSaveData", 0.8)]
    [InlineData("Name", "Names", 0.8)]
    public void Alike_texts_score_high(string a, string b, double atLeast) => Assert.True(DesktopRepairs.Similarity(a, b) >= atLeast);

    [Theory]
    [InlineData("Save", "Cancel")]
    [InlineData("OK", "Book")]
    [InlineData("", "Save")]
    public void Different_texts_score_low(string a, string b) => Assert.True(DesktopRepairs.Similarity(a, b) < DesktopRepairs.Accept);

    [Fact]
    public async Task A_renamed_control_is_found_by_the_one_that_looks_like_it_and_the_selector_to_write_is_kept()
    {
        var (g, w) = Make();
        var ok = w.Add(new SmartEl { Id = "btnLogin", N = "Login", Kind = "Button" });
        w.Add(new SmartEl { Id = "btnCancel", N = "Cancel", Kind = "Button" });
        await g.Window("Login");
        await g.Click("type=Button; name=Log in");
        await g.Click("type=Button; name=Log in");   // the second time no waiting
        Assert.Equal(["click", "click"], ok.Log);
        var heal = Assert.Single(g.Healed);
        Assert.Equal("\"type=Button; name=Log in\"", heal.From);
        Assert.StartsWith("\"id=btnLogin || type=Button; name=Log in", heal.To);
        Assert.Contains("repaired", Assert.Single(g.HealedNotes));
    }

    [Fact]
    public async Task Two_controls_that_look_alike_are_not_guessed_and_the_error_names_the_closest()
    {
        var (g, w) = Make();
        w.Add(new SmartEl { Id = "a", N = "Save All", Kind = "Button" });
        w.Add(new SmartEl { Id = "b", N = "Save Data", Kind = "Button" });
        await g.Window("Login");
        var error = await Assert.ThrowsAsync<TimeoutException>(() => g.Click("type=Button; name=Save"));
        Assert.Contains("Closest:", error.Message);
        Assert.Contains("Save All", error.Message);
        Assert.Empty(g.Healed);
    }

    [Fact]
    public async Task Repair_can_be_switched_off_and_a_control_of_another_kind_is_never_taken()
    {
        var (off, w) = Make(repair: false);
        w.Add(new SmartEl { N = "Login", Kind = "Button" });
        await off.Window("Login");
        await Assert.ThrowsAsync<TimeoutException>(() => off.Click("type=Button; name=Log in"));
        var (on, w2) = Make();
        w2.Add(new SmartEl { N = "Login", Kind = "Edit" });
        await on.Window("Login");
        await Assert.ThrowsAsync<TimeoutException>(() => on.Click("type=Button; name=Log in"));
    }

    [Fact]
    public async Task A_control_that_is_only_slow_is_not_mistaken_for_a_missing_one()
    {
        var (g, w) = Make();
        g.RepairAfterMs = 400;
        var late = new SmartEl { N = "Log in", Kind = "Button" };
        w.Add(new SmartEl { N = "Login", Kind = "Button" });
        _ = Task.Run(async () => { await Task.Delay(150); w.Add(late); });
        await g.Window("Login");
        await g.Click("type=Button; name=Log in");
        Assert.Equal(["click"], late.Log);
        Assert.Empty(g.Healed);
    }

    private async Task<StepResult> Run(string script, string template, string config = "{}")
        => await new DesktopStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "Login", StepType = StepType.Desktop, StepConfig = config },
            Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = _root, CancellationToken = CancellationToken.None,
            TemplateText = script, TemplatePath = template,
        });

    [Fact]
    public async Task A_repaired_run_suggests_a_healed_script_and_update_replaces_the_template()
    {
        var w = new SmartWin("Login"); _driver.Open.Add(w);
        var button = w.Add(new SmartEl { Id = "btnLogin", N = "Login", Kind = "Button" });
        var template = Path.Combine(_root, "Templates", "login.cs");
        var script = "await Window(\"Login\");\n// tst-choices: \"type=Button; name=Log in\"\nawait Click(\"type=Button; name=Log in\");";
        File.WriteAllText(template, script);
        var result = await Run(script, template, "{\"WaitSeconds\":2}");
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal(["click"], button.Log);
        var row = Assert.Single(result.Checks, c => c.Name.StartsWith("Locator healed", StringComparison.Ordinal));
        Assert.Contains("(healed script: ", row.Actual);
        var suggestion = BrowserHealing.SuggestionPath(template);
        var healed = File.ReadAllText(suggestion);
        Assert.Contains("await Click(\"id=btnLogin || type=Button; name=Log in\");", healed);
        Assert.Contains("// tst-choices: \"type=Button; name=Log in\"", healed);   // the comment is left as it was
        Assert.Equal(script, File.ReadAllText(template));
        BrowserHealing.Accept(suggestion);
        Assert.Contains("id=btnLogin", File.ReadAllText(template));
        // the new script finds the control by its first way: nothing to heal
        var again = await Run(File.ReadAllText(template), template, "{\"WaitSeconds\":2}");
        Assert.True(again.Succeeded, again.ErrorMessage);
        Assert.DoesNotContain(again.Checks, c => c.Name.StartsWith("Locator healed", StringComparison.Ordinal));
        // update: the template changes at once; no: nothing is written
        File.WriteAllText(template, script);
        var no = await Run(script, template, "{\"WaitSeconds\":2,\"Heal\":\"no\"}");
        Assert.True(no.Succeeded, no.ErrorMessage); Assert.False(File.Exists(suggestion));
        var update = await Run(script, template, "{\"WaitSeconds\":2,\"Heal\":\"update\"}");
        Assert.True(update.Succeeded, update.ErrorMessage);
        Assert.Contains("id=btnLogin", File.ReadAllText(template));
    }

    [Fact]
    public async Task A_selector_of_a_saved_screen_is_repaired_but_the_script_is_not_rewritten()
    {
        var w = new SmartWin("Login"); _driver.Open.Add(w);
        w.Add(new SmartEl { Id = "btnLogin", N = "Login", Kind = "Button" });
        File.WriteAllText(Path.Combine(_root, DesktopScreens.FileName), "{\"Login\":{\"Window\":\"Login\",\"Controls\":{\"Go\":\"type=Button; name=Log in\"}}}");
        var template = Path.Combine(_root, "Templates", "go.cs");
        var script = "await Window(\"Login\");\nawait Click(\"@Login.Go\");";
        File.WriteAllText(template, script);
        var result = await Run(script, template, "{\"WaitSeconds\":2}");
        Assert.True(result.Succeeded, result.ErrorMessage);
        var row = Assert.Single(result.Checks, c => c.Name.StartsWith("Locator healed", StringComparison.Ordinal));
        Assert.Contains("@Login.Go", row.Actual);
        Assert.False(File.Exists(BrowserHealing.SuggestionPath(template)));
        Assert.Contains("type=Button; name=Log in\"", File.ReadAllText(Path.Combine(_root, DesktopScreens.FileName)));   // suggest: Screens.json is left as it was
        Assert.DoesNotContain("btnLogin", File.ReadAllText(Path.Combine(_root, DesktopScreens.FileName)));
        var update = await Run(script, template, "{\"WaitSeconds\":2,\"Heal\":\"update\"}");
        Assert.True(update.Succeeded, update.ErrorMessage);
        Assert.Contains("id=btnLogin || type=Button; name=Log in", File.ReadAllText(Path.Combine(_root, DesktopScreens.FileName)));
        Assert.Equal(script, File.ReadAllText(template));
    }

    [Fact]
    public async Task A_step_run_on_an_agent_hands_the_healed_selectors_back_and_this_pc_writes_the_healed_script()
    {
        var w = new SmartWin("Login"); _driver.Open.Add(w);
        var button = w.Add(new SmartEl { Id = "btnLogin", N = "Login", Kind = "Button" });
        var port = FreePort();
        using var server = new DesktopAgentServer(port, "k", "vm1", anyHost: false); server.Start();
        File.WriteAllText(Path.Combine(_root, "agents.json"), $"[{{\"name\":\"vm1\",\"url\":\"http://127.0.0.1:{port}\",\"key\":\"k\"}}]");
        var template = Path.Combine(_root, "Templates", "remote.cs");
        var script = "await Window(\"Login\");\nawait Click(\"type=Button; name=Log in\");";
        File.WriteAllText(template, script);
        var result = await Run(script, template, "{\"WaitSeconds\":3,\"RunOn\":\"vm1\"}");
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal(["click"], button.Log);
        Assert.False(result.Outputs.ContainsKey("_healed"));
        var row = Assert.Single(result.Checks, c => c.Name.StartsWith("Locator healed", StringComparison.Ordinal));
        Assert.Contains("(healed script: ", row.Actual);
        Assert.Contains("await Click(\"id=btnLogin || type=Button; name=Log in\");", File.ReadAllText(BrowserHealing.SuggestionPath(template)));
        Assert.Equal(script, File.ReadAllText(template));
    }

    private static int FreePort()
    {
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); probe.Start();
        var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port; probe.Stop(); return port;
    }
}

/// <summary>The recorder names a button that stands in every row of a grid by the row it is in.</summary>
public class DesktopRowRecordingTests
{
    private static DesktopClick Delete(Func<string, (int Count, int Index)> locate, string id = "")
        => new("Customers", id, "Delete", "Button", "Button", string.Empty, Locate: locate) { RowText = "Anna" };

    [Fact]
    public void A_button_found_only_by_its_number_is_recorded_by_its_row_first_and_the_number_stays_as_a_fallback()
    {
        var click = Delete(s => s.Contains("row=Anna") ? (1, 0) : s.StartsWith("type=Button; name=Delete", StringComparison.Ordinal) ? (3, 1) : (0, -1));
        Assert.Equal("type=Button; name=Delete; index=1", DesktopRecorder.SelectorFor(click));
        Assert.Equal("type=Button; name=Delete; row=Anna || type=Button; name=Delete; index=1", DesktopRecorder.WaysFor(click));
    }

    [Fact]
    public void A_control_with_an_id_keeps_the_id_first_and_gets_the_row_as_one_more_way()
    {
        var click = Delete(s => s.StartsWith("id=", StringComparison.Ordinal) || s.Contains("row=Anna") ? (1, 0) : (3, 1), id: "btnDelete");
        Assert.Equal("id=btnDelete || type=Button; name=Delete; row=Anna", DesktopRecorder.WaysFor(click));
    }

    [Fact]
    public void A_row_that_does_not_name_exactly_one_control_is_left_out()
    {
        var click = Delete(s => s.Contains("row=") ? (2, 0) : (3, 1));
        Assert.DoesNotContain("row=", DesktopRecorder.WaysFor(click));
        Assert.DoesNotContain("row=", DesktopRecorder.WaysFor(Delete(_ => (1, 0)) with { RowText = "a; b" }));
    }

    [Fact]
    public void The_text_at_the_start_of_the_line_is_the_row_text_and_a_cell_of_another_line_is_not()
    {
        var w = new SmartWin("Customers");
        w.Add(new SmartEl { N = "Name", Kind = "Text", Place = new(10, 70, 100, 20) });
        w.Add(new SmartEl { N = "Anna", Kind = "Text", Place = new(10, 100, 100, 20) });
        w.Add(new SmartEl { N = "Sweden", Kind = "Text", Place = new(120, 100, 100, 20) });
        var button = w.Add(new SmartEl { N = "Delete", Kind = "Button", Place = new(300, 100, 60, 20) });
        var all = w.FindAll(DesktopSelector.Parse("name~="));
        Assert.Equal("Anna", DesktopAnchors.RowTextOf(all, all.First(e => e.Name == "Delete")));
        Assert.Equal(string.Empty, DesktopAnchors.RowTextOf(all, new SmartEl { N = "Lonely", Kind = "Button", Place = new(300, 400, 60, 20) }));
    }
}
