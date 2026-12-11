using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using LoadTestingTool.Execution.Desktop;
using Xunit;

namespace WorkbookEditTests;

/// <summary>The Desktop step against a made-up program (no Windows needed): selectors, waiting, clicks, typing, checks, failures with a screenshot.</summary>
[Collection("Desktop driver")]
public class DesktopStepTests : IDisposable
{
    private readonly Func<IDesktopDriver> _before = DesktopDrivers.Factory;
    private FakeDriver _driver = new();

    public DesktopStepTests() { DesktopDrivers.Factory = () => _driver; }
    public void Dispose() { DesktopDrivers.Factory = _before; }

    private async Task<StepResult> RunAsync(string script, string config = "{}")
        => await new DesktopStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "Calc", StepType = StepType.Desktop, StepConfig = config },
            Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.Combine(Path.GetTempPath(), "desk-" + Guid.NewGuid().ToString("N")), CancellationToken = CancellationToken.None,
            TemplateText = script,
        });

    [Fact]
    public void Selectors_read_id_name_class_type_contains_and_index()
    {
        var s = DesktopSelector.Parse("type=Button; name=OK; index=1");
        Assert.Equal(("Button", "OK", 1), (s.ControlType, s.Name, s.Index));
        Assert.Equal("btnOk", DesktopSelector.Parse("id=btnOk").AutomationId);
        Assert.Equal("Save", DesktopSelector.Parse("Save").Name);   // a bare text is a name
        Assert.Equal("Sav", DesktopSelector.Parse("name~=Sav").NameContains);
        Assert.True(DesktopSelector.Parse("name~=sav").Matches("", "Save as", "", "Button"));
        Assert.Throws<ArgumentException>(() => DesktopSelector.Parse("colour=red"));
        Assert.Throws<ArgumentException>(() => DesktopSelector.Parse(" "));
    }

    [Fact]
    public async Task A_run_lists_every_action_as_passed_failed_or_not_run()
    {
        var ok = await RunAsync("Launch(\"calc.exe\");\nawait Window(\"Calculator\");\nawait Click(\"id=num5\");");
        Assert.True(ok.Succeeded);
        Assert.Equal(["passed", "passed", "passed"], ok.Actions.Select(a => a.Status));
        var failed = await RunAsync("Launch(\"calc.exe\");\nawait Window(\"Calculator\");\nawait Click(\"id=nothingHere\");\nawait Click(\"id=num5\");", "{\"WaitSeconds\":1}");
        Assert.False(failed.Succeeded);
        Assert.Equal(["passed", "passed", "failed", "notrun"], failed.Actions.Select(a => a.Status));
        Assert.Contains("nothingHere", failed.Actions[2].Code);
        Assert.StartsWith("Action 3 of 4 (Click(\"id=nothingHere\")", failed.ErrorMessage);
        var back = ActionTrace.Parse(ActionTrace.Format(failed.Actions));   // what the log keeps and the Actions tab reads
        Assert.Equal(failed.Actions.Select(a => (a.Number, a.Status, a.Code)), back.Select(a => (a.Number, a.Status, a.Code)));
    }

    [Fact]
    public void Marks_go_before_each_action_even_when_two_actions_are_the_same_text()
    {
        var (script, actions) = ActionTrace.Prepare("await Click(\"a\");\nawait Click(\"a\");", "await Click(\"a\");\nawait Click(\"a\");");
        Assert.Equal(2, actions.Count);
        Assert.Equal(1, script.Split("Mark(0);").Length - 1);
        Assert.Equal(1, script.Split("Mark(1);").Length - 1);
    }

    [Fact]
    public async Task A_script_starts_the_program_clicks_types_and_checks()
    {
        var result = await RunAsync("""
            Launch("calc.exe");
            await Window("Calculator");
            await Click("id=num5");
            await Click("name=Plus");
            await Click("id=num3");
            await Click("id=equals");
            await ExpectText("id=result", "8");
            await Fill("id=memo", "hello");
            await Capture("Total", await Text("id=result"));
            """);
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Contains(result.Checks, c => c.Passed);
        Assert.Equal("8", result.Outputs["Total"]);
        Assert.Contains("\"Total\":\"8\"", result.ResponseText);
        Assert.Equal("hello", _driver.Window.Control("memo").Text);
        Assert.True(_driver.Process!.Killed);   // the program the script started is closed at the end
    }

    [Fact]
    public async Task A_wrong_value_is_a_FAIL_row_with_expected_and_found_and_the_script_goes_on()
    {
        var result = await RunAsync("""
            await Window("Calculator");
            await Click("id=num5");
            await ExpectText("id=result", "6");
            await ExpectEnabled("id=equals");
            return "done";
            """, "{\"WaitSeconds\":1}");
        Assert.True(result.Succeeded, result.ErrorMessage);
        var failed = Assert.Single(result.Checks, c => !c.Passed);
        Assert.Equal("6", failed.Expected); Assert.Equal("5", failed.Actual);
        Assert.Single(result.Checks, c => c.Passed);
    }

    [Fact]
    public async Task A_control_that_never_shows_up_fails_the_step_with_what_it_waited_for_and_a_screenshot()
    {
        var result = await RunAsync("await Window(\"Calculator\"); await Click(\"id=nothing\");", "{\"WaitSeconds\":1}");
        Assert.False(result.Succeeded);
        Assert.Contains("id=nothing", result.ErrorMessage);
        Assert.Contains("did not show up", result.ErrorMessage);
        Assert.True(result.Outputs.TryGetValue("screenshot", out var shot) && File.Exists((string)shot!));
    }

    [Fact]
    public async Task It_waits_for_a_window_that_opens_later_and_for_a_disabled_control_to_be_enabled()
    {
        _driver.OpenWindowLater = TimeSpan.FromMilliseconds(400);
        _driver.Window.Control("equals").EnableLater = TimeSpan.FromMilliseconds(400);
        var result = await RunAsync("await Window(\"Calculator\"); await Click(\"id=equals\"); await ExpectText(\"id=result\", \"=\");");
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Contains(result.Checks, c => c.Passed);
    }

    [Fact]
    public async Task Index_picks_the_nth_match_and_a_window_must_come_first()
    {
        var result = await RunAsync("await Window(\"Calculator\"); await Click(\"type=Button; index=1\"); return await Text(\"id=result\");");
        Assert.True(result.Succeeded, result.ErrorMessage);
        var noWindow = await RunAsync("await Click(\"id=num5\");");
        Assert.False(noWindow.Succeeded);
        Assert.Contains("Window(", noWindow.ErrorMessage);
    }

    [Fact]
    public async Task Running_on_an_agent_is_not_available_yet_and_a_missing_script_is_reported()
    {
        var agent = await RunAsync("Launch(\"x\");", "{\"RunOn\":\"Test VM 1\"}");
        Assert.False(agent.Succeeded); Assert.Contains("agent", agent.ErrorMessage);
        var empty = await RunAsync("  ");
        Assert.False(empty.Succeeded); Assert.Contains("needs a script", empty.ErrorMessage);
    }

    [Fact]
    public void The_step_type_is_known_to_the_workbook_and_the_runner()
    {
        Assert.Equal(StepType.Desktop, StepTypeParser.Parse("Desktop"));
        Assert.Equal(StepType.Desktop, StepTypeParser.Parse("windows"));
        Assert.Equal("Desktop", StepType.Desktop.WireName());
    }

    // ----- a made-up program -----
    private sealed class FakeDriver : IDesktopDriver
    {
        public FakeWindow Window { get; } = new();
        public TimeSpan OpenWindowLater { get; set; }
        public FakeProcess? Process { get; private set; }
        private DateTime _launched = DateTime.MinValue;
        public DesktopProcess Launch(string path, string arguments, string workingDirectory) { _launched = DateTime.UtcNow; return Process = new FakeProcess(); }
        public IReadOnlyList<DesktopWindow> Windows() => DateTime.UtcNow - (_launched == DateTime.MinValue ? DateTime.UtcNow - OpenWindowLater - TimeSpan.FromSeconds(1) : _launched) >= OpenWindowLater || OpenWindowLater == TimeSpan.Zero ? [Window] : [];
        public byte[]? CaptureScreen() => [137, 80, 78, 71];
        public void Dispose() { }
    }

    private sealed class FakeProcess : DesktopProcess
    {
        public bool Killed { get; private set; }
        public override int Id => 1;
        public override bool HasExited => Killed;
        public override int? ExitCode => Killed ? 0 : null;
        public override void Kill() => Killed = true;
        public override void Dispose() => Kill();
    }

    private sealed class FakeControl(string id, string name, string type, string text = "") : DesktopElement
    {
        public string TextValue = text; public TimeSpan EnableLater; private readonly DateTime _born = DateTime.UtcNow;
        public Action<FakeControl>? OnClick;
        public override string Name => name; public override string AutomationId => id; public override string ClassName => string.Empty; public override string ControlType => type;
        public override string Text => TextValue;
        public override bool Enabled => EnableLater == TimeSpan.Zero || DateTime.UtcNow - _born >= EnableLater;
        public override bool Visible => true; public override bool? Checked => null;
        public override void Click() => OnClick?.Invoke(this); public override void MouseClick() => Click(); public override void DoubleClick() => Click(); public override void RightClick() { }
        public override void Focus() { } public override void SetText(string t) => TextValue = t; public override void Type(string t) => TextValue += t; public override void Select(string item) { } public override void SetChecked(bool on) { }
        public override IReadOnlyList<DesktopElement> FindAll(DesktopSelector selector) => [];
        public override byte[]? Capture() => [1, 2, 3];
    }

    private sealed class FakeWindow : DesktopWindow
    {
        private readonly List<FakeControl> _controls = [];
        private string _pending = string.Empty; private string _op = string.Empty;
        public FakeWindow()
        {
            var result = new FakeControl("result", "Display", "Text", "0");
            _controls.Add(result);
            foreach (var d in "0123456789") _controls.Add(new FakeControl("num" + d, d.ToString(), "Button") { OnClick = c => { result.TextValue = result.TextValue == "0" || _op == "done" ? c.Name : result.TextValue + c.Name; if (_op == "done") _op = string.Empty; } });
            _controls.Add(new FakeControl("plus", "Plus", "Button") { OnClick = _ => { _pending = result.TextValue; result.TextValue = "0"; _op = "+"; } });
            _controls.Add(new FakeControl("equals", "Equals", "Button") { OnClick = _ => { if (_op == "+") { result.TextValue = (int.Parse(_pending) + int.Parse(result.TextValue)).ToString(); _op = "done"; } else result.TextValue = "="; } });
            _controls.Add(new FakeControl("memo", "Memo", "Edit"));
        }
        public FakeControl Control(string id) => _controls.First(c => c.AutomationId == id);
        public override string Title => "Calculator";
        public override string Name => Title; public override string AutomationId => string.Empty; public override string ClassName => string.Empty; public override string ControlType => "Window";
        public override string Text => Title; public override bool Enabled => true; public override bool Visible => true; public override bool? Checked => null;
        public override void Click() { } public override void MouseClick() { } public override void DoubleClick() { } public override void RightClick() { } public override void Focus() { }
        public override void SetText(string t) { } public override void Type(string t) { } public override void Select(string item) { } public override void SetChecked(bool on) { }
        public override void Close() { } public override void BringToFront() { } public override void SetBounds(int x, int y, int width, int height) { Moved = (x, y, width, height); }
        public (int, int, int, int)? Moved;
        public override IReadOnlyList<DesktopElement> FindAll(DesktopSelector selector) => _controls.Where(c => selector.Matches(c.AutomationId, c.Name, c.ClassName, c.ControlType)).Cast<DesktopElement>().ToList();
        public override byte[]? Capture() => [137, 80, 78, 71];
    }
}

public class DesktopScriptEditorTests
{
    [Fact]
    public void A_desktop_script_is_checked_against_the_desktop_names_and_an_unknown_name_is_found()
    {
        Assert.Empty(LoadTestingTool.Editing.ScriptTemplates.Validate("Launch(\"calc.exe\"); await Window(\"Calculator\"); await Click(\"id=a\"); await ExpectText(\"id=b\", \"1\");", desktop: true).Where(d => d.IsError));
        Assert.NotEmpty(LoadTestingTool.Editing.ScriptTemplates.Validate("await page.GotoAsync(\"x\");", desktop: true).Where(d => d.IsError));
    }
}

[Collection("Desktop driver")]
public class DesktopViewportTests
{
    [Fact]
    public void Without_a_frame_window_the_program_is_still_put_at_the_same_place_and_size()
    {
        using var v = DesktopViewports.Factory("x", 800, 600) ?? new DesktopViewports.FixedViewport(800, 600);
        Assert.Equal((40, 40, 800, 600), v.Bounds);
    }
}

[Collection("Desktop driver")]
public class DesktopViewportStepTests : IDisposable
{
    private readonly Func<IDesktopDriver> _before = DesktopDrivers.Factory;
    public DesktopViewportStepTests() { }
    public void Dispose() { DesktopDrivers.Factory = _before; }

    [Fact]
    public async Task With_viewport_frame_the_picked_window_is_moved_over_the_frame()
    {
        var driver = typeof(DesktopStepTests).GetNestedType("FakeDriver", System.Reflection.BindingFlags.NonPublic)!;
        var fake = Activator.CreateInstance(driver)!;
        DesktopDrivers.Factory = () => (IDesktopDriver)fake;
        var result = await new DesktopStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "Calc", StepType = StepType.Desktop, StepConfig = "{\"Viewport\":\"frame\",\"ViewportWidth\":800,\"ViewportHeight\":600}" },
            Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), CancellationToken = CancellationToken.None,
            TemplateText = "Launch(\"calc.exe\"); await Window(\"Calc\");",
        });
        Assert.True(result.Succeeded, result.ErrorMessage);
        var window = driver.GetProperty("Window")!.GetValue(fake)!;
        Assert.Equal(((int, int, int, int)?)(40, 40, 800, 600), (((int, int, int, int)?)window.GetType().GetField("Moved")!.GetValue(window)));
    }
}

public class DesktopRecorderTests
{
    private static DesktopClick Click(string window, string id, string name, string type, string text = "", Func<string>? reread = null, Func<string, (int, int)>? locate = null)
        => new(window, id, name, string.Empty, type, text, reread, locate);

    [Fact]
    public void A_control_is_named_by_its_id_else_by_type_and_name_and_gets_an_index_when_several_match()
    {
        Assert.Equal("id=btnOk", DesktopRecorder.SelectorFor(Click("W", "btnOk", "OK", "Button")));
        Assert.Equal("type=Button; name=OK", DesktopRecorder.SelectorFor(Click("W", "", "OK", "Button")));
        Assert.Equal("type=Button; name=OK; index=1", DesktopRecorder.SelectorFor(Click("W", "", "OK", "Button", locate: _ => (2, 1))));
    }

    [Fact]
    public void A_picked_control_offers_the_checks_that_fit_it_and_each_check_is_valid_script()
    {
        var box = DesktopRecorder.AssertionOptions(Click("W", "txt", "Name", "Edit", "Anna"));
        Assert.Contains(box, o => o.Label == "Text equals" && o.Line == "await ExpectText(\"id=txt\", \"Anna\");");
        Assert.Contains(box, o => o.Line == "await ExpectText(\"id=txt\", \"Anna\", contains: true);");
        Assert.Contains(box, o => o.Line == "await ExpectOcr(\"Anna\", \"id=txt\");");
        Assert.DoesNotContain(box, o => o.Label.Contains("ticked"));
        var tick = DesktopRecorder.AssertionOptions(new DesktopClick("W", "chk", "Agree", "", "CheckBox", "", Checked: true, Enabled: false));
        Assert.Contains(tick, o => o.Line == "await ExpectChecked(\"id=chk\", true);");
        Assert.Contains(tick, o => o.Line == "await ExpectEnabled(\"id=chk\", false);");
        Assert.DoesNotContain(tick, o => o.Label.StartsWith("Text"));
        var r = new DesktopRecorder();
        foreach (var (_, line) in box.Concat(tick)) r.AddLine(Click("W", "x", "x", "Edit"), line);
        Assert.Empty(LoadTestingTool.Editing.ScriptTemplates.Validate(r.Script(), desktop: true).Where(d => d.IsError));
        Assert.Equal("await Window(\"W\");", r.Lines[0]);                          // one Window line, then the checks
        Assert.Single(r.Lines, l => l.StartsWith("await Window"));
    }

    [Fact]
    public void Clicks_become_a_script_with_a_window_line_and_one_fill_per_typed_text_box()
    {
        var box = "";
        var r = new DesktopRecorder { Program = @"C:\app.exe" };
        r.Add(Click("Calc", "name", "Name", "Edit", "", () => box));
        box = "Ann";
        r.Add(Click("Calc", "save", "Save", "Button"));
        r.Add(Click("Other", "close", "Close", "Button"));
        var script = r.Script();
        Assert.Equal(new[] { "Launch(@\"C:\\app.exe\");", "await Window(\"Calc\");", "await Fill(\"id=name\", \"Ann\");", "await Click(\"id=save\");", "await Window(\"Other\");", "await Click(\"id=close\");" },
            script.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        Assert.Empty(LoadTestingTool.Editing.ScriptTemplates.Validate(script, desktop: true).Where(d => d.IsError));
    }

    [Fact]
    public void A_text_box_that_was_only_clicked_writes_nothing_and_quotes_are_escaped()
    {
        var r = new DesktopRecorder();
        r.Add(Click("W", "box", "", "Edit", "x", () => "x"));
        Assert.Equal("await Window(\"W\");", r.Script().Trim());
        Assert.Equal("\"a\\\"b\"", DesktopRecorder.Quote("a\"b"));
    }
}

[Collection("Desktop driver")]
public class DesktopAgentTests : IDisposable
{
    private readonly Func<IDesktopDriver> _before = DesktopDrivers.Factory;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "agent-" + Guid.NewGuid().ToString("N"));
    private readonly DesktopAgentServer _server;
    private readonly int _port;

    public DesktopAgentTests()
    {
        var fake = Activator.CreateInstance(typeof(DesktopStepTests).GetNestedType("FakeDriver", System.Reflection.BindingFlags.NonPublic)!)!;
        DesktopDrivers.Factory = () => (IDesktopDriver)fake;
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); probe.Start(); _port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
        _server = new DesktopAgentServer(_port, "secret", "vm1", anyHost: false);
        _server.Start();
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "agents.json"), $"[{{\"name\":\"vm1\",\"url\":\"http://127.0.0.1:{_port}\",\"key\":\"secret\"}},{{\"name\":\"bad\",\"url\":\"http://127.0.0.1:{_port}\",\"key\":\"wrong\"}},{{\"name\":\"gone\",\"url\":\"http://127.0.0.1:1\",\"key\":\"x\"}}]");
    }

    public void Dispose() { _server.Dispose(); DesktopDrivers.Factory = _before; try { Directory.Delete(_root, true); } catch (Exception) { } }

    private Task<StepResult> RunAsync(string runOn, string script)
        => new DesktopStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "Calc", StepType = StepType.Desktop, StepConfig = $"{{\"RunOn\":\"{runOn}\",\"WaitSeconds\":2}}" },
            Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = _root, CancellationToken = CancellationToken.None, TemplateText = script,
        });

    [Fact]
    public async Task A_step_run_on_an_agent_runs_there_and_brings_back_checks_values_and_the_picture()
    {
        var ok = await RunAsync("vm1", "Launch(\"calc.exe\"); await Window(\"Calc\"); Capture(\"n\", 5); return 1;");
        Assert.True(ok.Succeeded, ok.ErrorMessage);
        Assert.Equal("Desktop (agent vm1)", ok.LogMethod);
        Assert.Equal("5", ok.Outputs["n"]?.ToString());

        var failed = await RunAsync("vm1", "await Window(\"Calc\"); await Click(\"id=nothing\");");
        Assert.False(failed.Succeeded);
        Assert.Contains("nothing", failed.ErrorMessage);
        Assert.True(File.Exists(failed.Outputs["screenshot"]?.ToString()), "the agent's picture is saved next to the workbook");
    }

    [Fact]
    public async Task Unknown_agent_wrong_key_and_unreachable_agent_say_what_is_wrong()
    {
        Assert.Contains("no agent with that name", (await RunAsync("nope", "return 1;")).ErrorMessage);
        Assert.Contains("refused the key", (await RunAsync("bad", "return 1;")).ErrorMessage);
        Assert.Contains("cannot be reached", (await RunAsync("gone", "return 1;")).ErrorMessage);
    }

    [Fact]
    public async Task Variables_of_the_run_go_to_the_agent()
    {
        var context = new LoadTestingTool.Domain.ExecutionContext(); context.Set("who", "Ann");
        var result = await new DesktopStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "Calc", StepType = StepType.Desktop, StepConfig = "{\"RunOn\":\"vm1\"}" },
            Context = context, WorkspaceRoot = _root, CancellationToken = CancellationToken.None, TemplateText = "Capture(\"seen\", Runtime.Text(\"who\"));",
        });
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal("Ann", result.Outputs["seen"]?.ToString());
    }
}

[Collection("Desktop driver")]
public class DesktopPictureTests : IDisposable
{
    private readonly Func<IDesktopDriver> _before = DesktopDrivers.Factory;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pic-" + Guid.NewGuid().ToString("N"));
    private PngImage _screen = Paint(200, 120, 255, 255, 255);
    public DesktopPictureTests() { DesktopDrivers.Factory = () => new ScreenDriver(() => _screen.Encode(), (x, y) => Clicked = (x, y)); }
    public void Dispose() { DesktopDrivers.Factory = _before; try { Directory.Delete(_root, true); } catch (Exception) { } }
    private (int, int)? Clicked;

    private static PngImage Paint(int w, int h, byte r, byte g, byte b)
    {
        var rgba = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++) { rgba[i * 4] = r; rgba[i * 4 + 1] = g; rgba[i * 4 + 2] = b; rgba[i * 4 + 3] = 255; }
        return new PngImage(w, h, rgba);
    }
    private static void Fill(PngImage image, int x0, int y0, int w, int h, byte r, byte g, byte b)
    {
        for (var y = y0; y < y0 + h; y++) for (var x = x0; x < x0 + w; x++) { var o = (y * image.Width + x) * 4; image.Rgba[o] = r; image.Rgba[o + 1] = g; image.Rgba[o + 2] = b; }
    }

    private Task<StepResult> RunAsync(string script)
        => new DesktopStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "Pic", StepType = StepType.Desktop, StepConfig = "{\"WaitSeconds\":1}" },
            Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = _root, CancellationToken = CancellationToken.None, TemplateText = script,
        });

    [Fact]
    public void A_picture_survives_png_encode_and_decode_and_differences_are_counted()
    {
        var a = Paint(30, 20, 10, 20, 30); Fill(a, 5, 5, 4, 4, 200, 0, 0);
        var back = PngImage.Decode(a.Encode());
        Assert.Equal(a.Rgba, back.Rgba);
        var b = PngImage.Decode(a.Encode()); Fill(b, 0, 0, 6, 10, 255, 255, 255);
        Assert.InRange(DesktopImages.Difference(a, b), 0.09, 0.11);
        Assert.Equal(1, DesktopImages.Difference(a, Paint(10, 10, 0, 0, 0)));
    }

    [Fact]
    public void A_small_picture_is_found_in_a_bigger_one_with_its_place()
    {
        var screen = Paint(200, 120, 240, 240, 240); Fill(screen, 70, 40, 24, 16, 10, 120, 200); Fill(screen, 75, 44, 6, 6, 250, 250, 0);
        var needle = Paint(24, 16, 10, 120, 200); Fill(needle, 5, 4, 6, 6, 250, 250, 0);
        var match = DesktopImages.Find(screen, needle)!;
        Assert.Equal((70, 40), (match.X, match.Y));
        Assert.True(match.Score > 0.99);
        Assert.True(DesktopImages.Find(Paint(200, 120, 0, 0, 0), needle)!.Score < 0.8);
    }

    [Fact]
    public async Task ExpectImage_saves_a_baseline_the_first_time_passes_when_alike_and_fails_with_a_difference_picture()
    {
        var first = await RunAsync("await ExpectImage(\"home\");");
        Assert.True(first.Succeeded, first.ErrorMessage); Assert.True(first.Checks.All(c => c.Passed));
        Assert.True(File.Exists(Path.Combine(_root, "Baselines", "home.png")));

        var same = await RunAsync("await ExpectImage(\"home\");");
        Assert.True(same.Checks.Single().Passed);

        Fill(_screen, 0, 0, 100, 60, 0, 0, 0);   // a quarter of the picture changed
        var changed = await RunAsync("await ExpectImage(\"home\", tolerance: 0.01);");
        var check = Assert.Single(changed.Checks);
        Assert.False(check.Passed); Assert.Contains("% different", check.Actual);
        Assert.True(File.Exists(Path.Combine(_root, "Baselines", "home.diff.png")));
        Assert.True((await RunAsync("await ExpectImage(\"home\", tolerance: 0.5);")).Checks.Single().Passed);
    }

    [Fact]
    public async Task ClickImage_clicks_the_middle_of_the_picture_and_a_missing_picture_says_how_close_it_got()
    {
        Fill(_screen, 100, 50, 20, 10, 200, 30, 30);
        Directory.CreateDirectory(Path.Combine(_root, "Baselines"));
        File.WriteAllBytes(Path.Combine(_root, "Baselines", "btn.png"), Paint(20, 10, 200, 30, 30).Encode());
        var ok = await RunAsync("await ClickImage(\"btn.png\");");
        Assert.True(ok.Succeeded, ok.ErrorMessage);
        Assert.Equal((110, 55), Clicked);

        _screen = Paint(200, 120, 255, 255, 255);
        var missing = await RunAsync("await ClickImage(\"btn.png\");");
        Assert.False(missing.Succeeded); Assert.Contains("best match", missing.ErrorMessage);
    }

    [Fact]
    public async Task Ocr_without_language_data_says_what_to_install()
    {
        var result = await RunAsync("var t = await ReadText();");
        Assert.False(result.Succeeded);
        Assert.Contains("traineddata", result.ErrorMessage);
    }

    private static IDisposable FakeOcr(Func<byte[], OcrResult> read)
    {
        var before = DesktopOcr.Engine; DesktopOcr.Engine = (png, _) => read(png);
        return new Reset(() => DesktopOcr.Engine = before);
    }
    private sealed class Reset(Action undo) : IDisposable { public void Dispose() => undo(); }

    [Fact]
    public async Task Text_is_read_checked_found_and_clicked_on_the_screen_and_in_picture_files()
    {
        var words = new[] { new OcrWord("Total", 10, 10, 40, 12, 1), new OcrWord("42", 55, 10, 20, 12, 1), new OcrWord("Save", 100, 80, 30, 12, 2), new OcrWord("as", 134, 80, 16, 12, 2) };
        using var _ = FakeOcr(png => new OcrResult("Total 42\nSave as", words));

        var ok = await RunAsync("await ExpectOcr(\"total   42\"); await ExpectTextOnScreen(\"Save as\"); Capture(\"t\", await ReadText());");
        Assert.True(ok.Succeeded, ok.ErrorMessage); Assert.All(ok.Checks, c => Assert.True(c.Passed));

        var bad = await RunAsync("await ExpectOcr(\"Total 43\");");
        Assert.Contains("Total 42", bad.Checks.Single().Actual);

        Assert.True((await RunAsync("await ClickText(\"Save as\");")).Succeeded);
        Assert.Equal((125, 86), Clicked);   // middle of "Save as" (100..150, 80..92)

        var missing = await RunAsync("await ClickText(\"Delete\");");
        Assert.False(missing.Succeeded); Assert.Contains("The screen reads", missing.ErrorMessage);

        Directory.CreateDirectory(Path.Combine(_root, "Baselines"));
        File.WriteAllBytes(Path.Combine(_root, "Baselines", "doc.png"), Paint(80, 40, 1, 2, 3).Encode());
        var file = await RunAsync("await ExpectOcrInImage(\"doc.png\", \"Total 42\", new DesktopGlobals.DesktopRegion(0, 0, 40, 20));");
        Assert.True(file.Checks.Single().Passed);
    }

    [Fact]
    public async Task Only_the_region_is_given_to_the_reader_and_its_place_is_added_to_found_text()
    {
        var seen = new List<(int, int)>();
        using var _ = FakeOcr(png => { var p = PngImage.Decode(png); seen.Add((p.Width, p.Height)); return new OcrResult("Go", [new OcrWord("Go", 5, 6, 20, 10, 1)]); });
        Assert.True((await RunAsync("await ClickText(\"Go\", new DesktopGlobals.DesktopRegion(50, 40, 100, 60));")).Succeeded);
        Assert.Equal((100, 60), seen.Last());
        Assert.Equal((55 + 10, 46 + 5), Clicked);   // region origin + word box middle
    }

    private sealed class ScreenDriver(Func<byte[]> screen, Action<int, int> click) : IDesktopDriver
    {
        public DesktopProcess Launch(string path, string arguments, string workingDirectory) => throw new NotSupportedException();
        public IReadOnlyList<DesktopWindow> Windows() => [];
        public byte[]? CaptureScreen() => screen();
        public void MouseClickAt(int x, int y) => click(x, y);
        public void Dispose() { }
    }
}

public class FlaUiLoaderTests
{
    [Fact]
    public void Accessibility_dll_is_looked_for_in_the_windows_desktop_runtime_first_and_then_in_the_dotnet_framework_cache()
    {
        var root = Path.Combine(Path.GetTempPath(), "acc-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "pf", "dotnet", "shared", "Microsoft.WindowsDesktop.App", "9.0.1"));
            Directory.CreateDirectory(Path.Combine(root, "pf", "dotnet", "shared", "Microsoft.WindowsDesktop.App", "10.0.0"));
            Directory.CreateDirectory(Path.Combine(root, "win", "Microsoft.NET", "assembly", "GAC_MSIL", "Accessibility", "v4.0_4.0.0.0__b03f5f7f11d50a3a"));
            var list = typeof(DesktopDrivers).Assembly.GetType("LoadTestingTool.Execution.Desktop.FlaUiLoader")!
                .GetMethod("Candidates", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .Invoke(null, [Path.Combine(root, "pf"), Path.Combine(root, "win")]) as IEnumerable<string>;
            var paths = list!.ToList();
            Assert.Contains("10.0.0", paths[0]); Assert.Contains("9.0.1", paths[1]);
            Assert.Contains("GAC_MSIL", paths[2]); Assert.EndsWith("Accessibility.dll", paths[3]);
        }
        finally { Directory.Delete(root, true); }
    }
}

public class DesktopActionsParserTests
{
    [Fact]
    public void A_script_is_read_into_actions_and_written_back_the_same()
    {
        var script = "Launch(@\"calc.exe\");\nawait Window(\"Calc\");\nawait Click(\"id=a\");\nawait Fill(\"id=b\", Runtime.Text(\"name\"));\nawait ExpectText(\"id=c\", \"x\", contains: true);\n// note\n";
        var actions = DesktopActions.Parse(script);
        Assert.Equal(6, actions.Count);
        Assert.Equal("name", actions[3].Column);
        Assert.Equal(script.Replace("\r", ""), DesktopActions.ToScript(actions).Replace("\r", ""));
    }

    [Fact]
    public void Keeping_a_text_for_the_response_sheet_and_comparing_a_picture_are_actions_too()
    {
        var script = "await Capture(\"Total\", await Text(\"id=result\"));\nawait ExpectImage(\"Logo\", \"id=logo\");\n";
        var actions = DesktopActions.Parse(script);
        Assert.Equal(("capture", "id=result", "Total"), (actions[0].Kind, actions[0].Selector, actions[0].Value));
        Assert.Equal(("expectimage", "id=logo", "Logo"), (actions[1].Kind, actions[1].Selector, actions[1].Value));
        Assert.True(actions[0].IsCheck && actions[0].ValueIsName);
        Assert.Equal("await Capture(\"Sum\", await Text(\"id=result\"));", (actions[0] with { Value = "Sum", Raw = "" }).Line());
        Assert.Equal(script.Replace("\r", ""), DesktopActions.ToScript(actions).Replace("\r", ""));
    }
}

public class HiddenDesktopTests
{
    [Fact]
    public void The_calls_that_need_the_real_mouse_keyboard_or_screen_are_listed_once()
    {
        var script = "await Click(\"id=ok\");\nawait MouseClick(\"id=a\");\nawait Type(\"id=b\", \"x\");\nawait MouseClick(\"id=c\");\nawait Fill(\"id=d\", \"y\");\nawait ClickImage(\"p.png\");";
        Assert.Equal(["MouseClick", "Type", "ClickImage"], LoadTestingTool.Execution.Desktop.HiddenDesktop.NeedsScreen(script));
        Assert.Empty(LoadTestingTool.Execution.Desktop.HiddenDesktop.NeedsScreen("await Click(\"id=ok\"); await Fill(\"id=d\", \"y\"); await Tick(\"id=e\"); await ExpectText(\"id=f\", \"z\");"));
    }

    [Fact]
    public void A_hidden_desktop_step_that_needs_the_mouse_stops_before_it_starts_and_says_why()
    {
        var step = new LoadTestingTool.Domain.RequestStep { StepName = "D", StepType = LoadTestingTool.Domain.StepType.Desktop, StepConfig = "{\"Window\":\"hidden desktop\",\"Inline\":\"await MouseClick(\\\"id=a\\\");\"}" };
        var result = new LoadTestingTool.Execution.Desktop.DesktopStepExecutor().ExecuteAsync(new LoadTestingTool.Domain.StepExecutionRequest { Step = step, Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), CancellationToken = CancellationToken.None }).GetAwaiter().GetResult();
        Assert.False(result.Succeeded);
        Assert.Contains("cannot run on the hidden desktop", result.ErrorMessage);
        Assert.Contains("MouseClick", result.ErrorMessage);
    }
}
