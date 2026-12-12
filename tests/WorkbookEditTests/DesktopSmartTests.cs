using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using LoadTestingTool.Execution.Desktop;
using Xunit;

namespace WorkbookEditTests;

/// <summary>A made-up program for the smarter Desktop actions: controls with places, labels, children, grids, progress.</summary>
internal sealed class SmartEl : DesktopElement
{
    public string N = "", Id = "", Kind = "Text", Cls = "", Value = "", Labeled = "";
    public DesktopBounds? Place; public bool On; public bool? Tick; public bool? Open;
    public (double, double)? Progress; public DesktopTable? Grid; public int Pid;
    public List<SmartEl> Kids = []; public List<string> Log = [];
    public Action<SmartEl>? OnClick, OnExpand;
    public override string Name => N; public override string AutomationId => Id; public override string ClassName => Cls; public override string ControlType => Kind;
    public override string Text => Value.Length > 0 ? Value : N; public override bool Enabled => true; public override bool Visible => true; public override bool? Checked => Tick;
    public override DesktopBounds? Bounds => Place; public override string LabeledBy => Labeled; public override int ProcessId => Pid;
    public override (double Value, double Maximum)? Range => Progress; public override DesktopTable? Table() => Grid; public override bool? Expanded => Open;
    public override IReadOnlyList<DesktopElement> Children() => Kids;
    public override void Click() { Log.Add("click"); OnClick?.Invoke(this); } public override void MouseClick() => Click(); public override void DoubleClick() => Click(); public override void RightClick() { }
    public override void Focus() { } public override void SetText(string t) => Value = t; public override void Type(string t) => Value += t; public override void Select(string item) { } public override void SetChecked(bool on) => Tick = on;
    public override void Expand() { Log.Add("expand"); Open = true; OnExpand?.Invoke(this); }
    public override void SelectSelf() { Log.Add("select"); OnClick?.Invoke(this); }
    public override IReadOnlyList<DesktopElement> FindAll(DesktopSelector s) => All().Where(e => s.Matches(e.AutomationId, e.Name, e.ClassName, e.ControlType)).Cast<DesktopElement>().ToList();
    public IEnumerable<SmartEl> All() { foreach (var k in Kids) { yield return k; foreach (var d in k.All()) yield return d; } }
    public override byte[]? Capture() => new PngImage(4, 4, new byte[64]).Encode();
}

internal sealed class SmartWin(string title) : DesktopWindow
{
    public readonly SmartEl Root = new() { Kind = "Window" };
    public string Cls = "WindowsForms10.Window"; public int Pid;
    public override string Title => title; public override string Name => title; public override string AutomationId => ""; public override string ClassName => Cls; public override string ControlType => "Window";
    public override string Text => title; public override bool Enabled => true; public override bool Visible => true; public override bool? Checked => null; public override int ProcessId => Pid;
    public override DesktopBounds? Bounds => new DesktopBounds(0, 0, 800, 600);
    public override void Click() { } public override void MouseClick() { } public override void DoubleClick() { } public override void RightClick() { } public override void Focus() { }
    public override void SetText(string t) { } public override void Type(string t) { } public override void Select(string i) { } public override void SetChecked(bool on) { }
    public override void Close() => Closed = true; public bool Closed; public override void BringToFront() { } public override void SetBounds(int x, int y, int w, int h) { }
    public override IReadOnlyList<DesktopElement> FindAll(DesktopSelector s) => Root.FindAll(s);
    public override IReadOnlyList<DesktopElement> Children() => Root.Kids;
    public override byte[]? Capture() => new PngImage(20, 20, new byte[1600]).Encode();
    public SmartEl Add(SmartEl e) { Root.Kids.Add(e); return e; }
}

internal sealed class SmartDriver : IDesktopDriver
{
    public List<SmartWin> Open = [];
    public List<string> Keys = [];
    public DesktopProcess Launch(string path, string arguments, string workingDirectory) => throw new NotSupportedException();
    public IReadOnlyList<DesktopWindow> Windows() { lock (Open) return [.. Open]; }
    public byte[]? CaptureScreen() => new PngImage(20, 20, new byte[1600]).Encode();
    public void SendKeys(string keys) => Keys.Add(keys);
    public void Dispose() { }
}

public class DesktopSmartTests
{
    private static (DesktopGlobals G, SmartDriver D, SmartWin W) Make(string? folder = null)
    {
        var d = new SmartDriver(); var w = new SmartWin("Customers"); d.Open.Add(w);
        var g = new DesktopGlobals(d, new ScriptRuntime(new LoadTestingTool.Domain.ExecutionContext(), null), CancellationToken.None) { TimeoutMs = 600, PollMs = 20, ScreensFolder = folder ?? Path.GetTempPath() };
        return (g, d, w);
    }

    [Fact]
    public async Task A_later_way_finds_the_control_when_the_first_does_not_and_the_step_says_so()
    {
        var (g, _, w) = Make();
        var ok = w.Add(new SmartEl { Id = "btnSave2", N = "Save", Kind = "Button" });
        await g.Window("Customers");
        await g.Click("id=btnSave || type=Button; name=Save");
        Assert.Contains("click", ok.Log);
        Assert.Single(g.FallbacksUsed);
        Assert.Contains("id=btnSave did not find", g.FallbacksUsed[0]);
    }

    [Fact]
    public async Task Label_finds_the_input_next_to_the_text_a_person_reads_and_Windows_own_link_wins()
    {
        var (g, _, w) = Make();
        w.Add(new SmartEl { N = "Customer no.:", Kind = "Text", Place = new(10, 10, 90, 20) });
        var number = w.Add(new SmartEl { Kind = "Edit", Place = new(110, 10, 200, 20) });
        w.Add(new SmartEl { N = "City", Kind = "Text", Place = new(10, 50, 60, 20) });
        var below = w.Add(new SmartEl { Kind = "Edit", Place = new(10, 75, 200, 20) });
        var linked = w.Add(new SmartEl { Kind = "Edit", Labeled = "Phone", Place = new(500, 500, 100, 20) });
        await g.Window("Customers");
        await g.Fill("label=Customer no.", "4711");
        await g.Fill("type=Edit; label=City", "Oslo");
        await g.Fill("label=Phone", "555");
        Assert.Equal("4711", number.Value); Assert.Equal("Oslo", below.Value); Assert.Equal("555", linked.Value);
        Assert.Equal("Customer no.", DesktopLabels.LabelFor(w.Root.Kids.Cast<DesktopElement>().ToList(), number));
    }

    [Fact]
    public async Task Named_screens_are_saved_once_and_used_as_at_Screen_dot_Control()
    {
        var folder = Path.Combine(Path.GetTempPath(), "screens-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try
        {
            DesktopScreens.Load(folder).Save("Cust", "Save", "id=old || type=Button; name=Save", "Customers");
            var (g, _, w) = Make(folder);
            var save = w.Add(new SmartEl { N = "Save", Kind = "Button" });
            await g.Window("@Cust");
            await g.Click("@Cust.Save");
            Assert.Contains("click", save.Log);
            var error = await Assert.ThrowsAsync<ArgumentException>(() => g.Click("@Cust.Nope"));
            Assert.Contains("has no control 'Nope'", error.Message);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData("WindowsForms10.Window.8.app.0.141b42a_r9_ad1", "", DesktopAppKind.WinForms, true)]
    [InlineData("HwndWrapper[App;;abc]", "WPF", DesktopAppKind.Wpf, true)]
    [InlineData("SunAwtFrame", "", DesktopAppKind.Java, false)]
    [InlineData("Chrome_WidgetWin_1", "", DesktopAppKind.Electron, true)]
    [InlineData("Qt5152QWindowIcon", "", DesktopAppKind.Qt, true)]
    [InlineData("TFormMain", "", DesktopAppKind.Delphi, true)]
    [InlineData("ThunderRT6FormDC", "", DesktopAppKind.Vb6, true)]
    [InlineData("Transparent Windows Client", "", DesktopAppKind.Citrix, false)]
    [InlineData("TscShellContainerClass", "", DesktopAppKind.RemoteDesktop, false)]
    [InlineData("SAP_FRONTEND_SESSION", "", DesktopAppKind.SapGui, true)]
    public void The_kind_of_program_is_told_from_its_window(string cls, string framework, DesktopAppKind kind, bool controls)
    {
        var info = DesktopAppInfo.Detect(cls, framework);
        Assert.Equal(kind, info.Kind); Assert.Equal(controls, info.ControlsVisible);
        Assert.NotEmpty(info.Advice);
    }

    [Fact]
    public void A_Java_program_has_controls_with_the_bridge_and_a_drawn_window_without_any_is_picture_only()
    {
        Assert.True(DesktopAppInfo.Detect("SunAwtFrame", "", javaBridge: true).ControlsVisible);
        Assert.Contains("jabswitch", DesktopAppInfo.Detect("SunAwtFrame", "").Advice);
        Assert.Equal(DesktopAppKind.PictureOnly, DesktopAppInfo.Detect("GameWindow", "Win32", controlCount: 0).Kind);
        Assert.Equal(DesktopAppKind.Java, DesktopAppInfo.Detect("Something", "", ["C:\\java\\bin\\server\\jvm.dll"]).Kind);
    }

    [Fact]
    public async Task A_dialog_rule_presses_its_button_and_a_fail_rule_or_a_crash_stops_the_next_action()
    {
        var (g, d, _) = Make();
        await g.Window("Customers");
        g.AddDialogRules("Are you sure => Yes\nError => fail");
        var ask = new SmartWin("Are you sure?"); var yes = ask.Add(new SmartEl { N = "Yes", Kind = "Button" });
        d.Open.Add(ask);
        g.CheckDialogs();
        Assert.Contains("click", yes.Log);
        Assert.Contains(g.DialogsHandled, h => h.Contains("Yes"));
        var error = new SmartWin("Error"); error.Add(new SmartEl { N = "The customer is locked.", Kind = "Text" });
        d.Open.Add(error);
        g.CheckDialogs();
        var stop = await Assert.ThrowsAsync<DesktopDialogException>(() => g.Click("name=x"));
        Assert.Contains("The customer is locked.", stop.Message);
        var (g2, d2, _) = Make();
        await g2.Window("Customers");
        d2.Open.Add(new SmartWin("Customers has stopped working"));
        g2.CheckDialogs();
        Assert.Contains("crashed", g2.DialogFailure);
    }

    [Fact]
    public async Task Menu_opens_each_level_and_clicks_the_last_TreeItem_opens_the_path_and_Tab_selects()
    {
        var (g, _, w) = Make();
        var file = w.Add(new SmartEl { N = "File", Kind = "MenuItem" });
        var saveAs = new SmartEl { N = "Save as", Kind = "MenuItem" };
        file.OnExpand = f => f.Kids.Add(saveAs);
        var tree = w.Add(new SmartEl { Kind = "Tree", Id = "tree" });
        var customers = new SmartEl { N = "Customers", Kind = "TreeItem" }; tree.Kids.Add(customers);
        var anna = new SmartEl { N = "Anna", Kind = "TreeItem" }; customers.Kids.Add(anna);
        var tab = w.Add(new SmartEl { N = "Settings", Kind = "TabItem" });
        await g.Window("Customers");
        await g.Menu("File > Save as");
        Assert.Equal(["expand"], file.Log); Assert.Equal(["click"], saveAs.Log);
        await g.TreeItem("Customers > Anna", "id=tree");
        Assert.Contains("expand", customers.Log); Assert.Contains("select", anna.Log);
        await g.Tab("Settings");
        Assert.Contains("select", tab.Log);
    }

    [Fact]
    public void Keys_are_turned_into_key_codes_and_wrong_keys_are_named()
    {
        Assert.Equal([0x11, 0x10, 0x53], DesktopKeys.Parse("Ctrl+Shift+S"));
        Assert.Equal([0x12, 0x73], DesktopKeys.Parse("Alt+F4"));
        Assert.Equal([0x0D], DesktopKeys.Parse("Enter"));
        Assert.Contains("Unknown key 'Hyper'", Assert.Throws<ArgumentException>(() => DesktopKeys.Parse("Ctrl+Hyper")).Message);
        Assert.Equal("F5", DesktopKeys.Name(0x74));
    }

    private static DesktopTable Customers(SmartEl? annaRow = null) => new(["Name", "City", "Status"],
    [
        new(["Anna", "Oslo", "Paid"], annaRow), new(["Bert", "Bergen", "Open"], null), new(["Anja", "Oslo", "Open"], null),
    ]);

    [Fact]
    public async Task A_grid_is_read_as_a_table_rows_are_found_by_their_cells_and_checked()
    {
        var (g, _, w) = Make();
        var row = new SmartEl { N = "row" };
        w.Add(new SmartEl { Id = "grid", Kind = "DataGrid", Grid = Customers(row) });
        await g.Window("Customers");
        var table = await g.Table("id=grid");
        Assert.Equal("Bergen", table[1]["City"]);
        Assert.Equal("Open", await g.Cell("id=grid", "Name=Bert", "Status"));
        Assert.Equal("Open", await g.Cell("id=grid", "City=Oslo & Name~=Anj", "Status"));
        await g.SelectRow("id=grid", "Name=Anna");
        Assert.Contains("select", row.Log);
        await g.ExpectCell("id=grid", "Name=Anna", "Status", "Paid");
        await g.ExpectCell("id=grid", "#2", "Status", "Paid");
        await g.ExpectRowCount("id=grid", 3);
        await g.ExpectTable("id=grid", "Name;Status\nAnna;Paid\nBert;Open\nAnja;Open");
        await g.ExpectTable("id=grid", "Name,City\nAnna,Oslo\nBert,Oslo\nAnja,Oslo");
        Assert.Equal([true, false, true, true, false], g.Checks.Select(c => c.Passed));
        Assert.Contains("row 2, City: 'Bergen' instead of 'Oslo'", g.Checks[4].Message);
    }

    [Fact]
    public async Task Waits_follow_a_progress_bar_and_a_changing_text()
    {
        var (g, _, w) = Make();
        var bar = w.Add(new SmartEl { Id = "bar", Kind = "ProgressBar", Progress = (10, 100) });
        var status = w.Add(new SmartEl { Id = "status", Value = "Working" });
        await g.Window("Customers");
        _ = Task.Run(async () => { await Task.Delay(100); bar.Progress = (100, 100); });
        await g.WaitProgress("id=bar");
        var change = g.WaitChange("id=status");
        await Task.Delay(60); status.Value = "Done";
        Assert.Equal("Done", await change);
    }

    [Fact]
    public async Task System_changes_refuse_unless_allowed_and_never_empty_a_drive_or_Windows()
    {
        var (g, _, _) = Make();
        Assert.Contains("System changes", Assert.Throws<InvalidOperationException>(() => g.ResetFolder(Path.GetTempPath())).Message);
        g.SystemChangesAllowed = true;
        Assert.Contains("refuses", Assert.Throws<InvalidOperationException>(() => g.ResetFolder(Path.GetPathRoot(Path.GetTempPath())!)).Message);
        var folder = Path.Combine(Path.GetTempPath(), "reset-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(folder, "sub")); File.WriteAllText(Path.Combine(folder, "a.txt"), "x");
        g.ResetFolder(folder);
        Assert.Empty(Directory.GetFileSystemEntries(folder));
        var source = Path.Combine(folder, "..", Guid.NewGuid().ToString("N") + ".db"); File.WriteAllText(source, "db");
        g.CopyFile(source, Path.Combine(folder, "data", "test.db"));
        Assert.Equal("db", File.ReadAllText(Path.Combine(folder, "data", "test.db")));
        await g.ExpectFile(Path.Combine(folder, "data", "test.db"), "db");
        await g.ExpectNoFile(Path.Combine(folder, "nothing.txt"));
        Assert.All(g.Checks, c => Assert.True(c.Passed));
        Directory.Delete(folder, true); File.Delete(source);
    }

    [Fact]
    public async Task A_timer_is_checked_and_kept_for_the_response_sheet()
    {
        var (g, _, _) = Make();
        g.StartTimer("login");
        await g.ExpectTime("login", 5000);
        await Task.Delay(30);
        await g.ExpectTime("login", 1);
        Assert.True(g.Checks[0].Passed); Assert.False(g.Checks[1].Passed);
        Assert.True(g.Captured.ContainsKey("login_ms"));
    }

    [Fact]
    public void Masked_areas_are_left_out_of_a_picture_check_and_a_frame_is_drawn_red()
    {
        var a = new PngImage(10, 10, new byte[400]); var b = new PngImage(10, 10, new byte[400]);
        for (var i = 0; i < 4 * 9; i += 4) { b.Rgba[i] = 255; b.Rgba[i + 3] = 255; }   // the top row differs
        Assert.True(DesktopImages.Difference(a, b) > 0);
        DesktopImages.Mask("0,0,10,1", a, b);
        Assert.Equal(0, DesktopImages.Difference(a, b));
        var p = new PngImage(20, 20, new byte[1600]);
        DesktopImages.DrawFrame(p, 5, 5, 6, 6, 1);
        Assert.Equal(255, p.Rgba[(4 * 20 + 6) * 4]);   // the line above the rectangle
        Assert.Equal(0, p.Rgba[(8 * 20 + 8) * 4]);     // inside stays as it was
    }

    [Fact]
    public void The_new_actions_are_read_and_written_back_by_the_actions_panel()
    {
        var script = "await Keys(\"Ctrl+S\");\nawait Menu(\"File > Save as\");\nawait Tab(\"Settings\");\nawait TreeItem(\"A > B\");\nawait WaitIdle();\nawait SelectRow(\"id=grid\", \"Name=Anna\");\nawait Attach(\"notepad\");";
        var actions = DesktopActions.Parse(script);
        Assert.Equal(["keys", "menu", "tab", "treeitem", "waitidle", "selectrow", "attach"], actions.Select(a => a.Kind));
        Assert.Equal("await SelectRow(\"id=grid\", \"Name=Anna\");", (actions[5] with { Raw = "" }).Line());
        Assert.Equal("await Keys(\"Ctrl+S\");", (actions[0] with { Raw = "" }).Line());
    }

    [Fact]
    public void The_recorder_keeps_every_way_that_names_only_this_control_and_records_keys_and_picture_clicks()
    {
        var click = new DesktopClick("Customers", "txtUser", "User", "", "Edit", "", Locate: s => (s.Contains("name=User") || s == "id=txtUser" ? 1 : 3, 0)) { Label = "User name" };
        Assert.Equal("id=txtUser || type=Edit; name=User || type=Edit; label=User name", DesktopRecorder.WaysFor(click));
        Assert.Equal("id=a", DesktopRecorder.WaysFor(new DesktopClick("W", "a", "A", "", "Button", "")));   // nothing known about uniqueness: one way
        var recorder = new DesktopRecorder();
        recorder.AddKeys("Ctrl+S");
        recorder.AddPictureClick("Citrix app", "Save", "click-1.png");
        Assert.Equal(["await Keys(\"Ctrl+S\");", "await Window(\"Citrix app\");", "await Click(\"ocr=Save || image=click-1.png\");"], recorder.Lines);
    }

    [Fact]
    public void The_hidden_desktop_refuses_keys_and_screen_ways_before_the_start()
    {
        Assert.Equal(["Keys", "ocr="], HiddenDesktop.NeedsScreen("await Keys(\"Ctrl+S\"); await Click(\"ocr=Save\");"));
        Assert.Empty(HiddenDesktop.NeedsScreen("await Click(\"label=User\"); await Menu(\"File > Exit\");"));
    }

    [Fact]
    public void Rows_are_chosen_by_cells_or_number_and_a_wrong_column_lists_the_columns()
    {
        var t = Customers();
        Assert.Equal([1, 2], DesktopRows.Matching(t, "Status=Open"));
        Assert.Equal([2], DesktopRows.Matching(t, "#3"));
        Assert.Equal([0, 2], DesktopRows.Matching(t, "Name!=Bert"));
        Assert.Contains("Name, City, Status", Assert.Throws<ArgumentException>(() => DesktopRows.Matching(t, "Age=3")).Message);
        var (cols, rows) = DesktopRows.ParseCsv("A\tB\n1\t2");
        Assert.Equal(["A", "B"], cols); Assert.Equal(["1", "2"], rows[0]);
    }
}

[Collection("Desktop driver")]
public class DesktopSmartStepTests : IDisposable
{
    private readonly Func<IDesktopDriver> _before = DesktopDrivers.Factory;
    public void Dispose() => DesktopDrivers.Factory = _before;

    [Fact]
    public async Task The_step_answers_dialogs_from_its_rules_and_lists_the_fallbacks_it_needed()
    {
        var driver = new SmartDriver(); var main = new SmartWin("Orders"); driver.Open.Add(main);
        var delete = main.Add(new SmartEl { N = "Delete", Kind = "Button" });
        var confirm = new SmartWin("Delete order?"); var yes = confirm.Add(new SmartEl { N = "Yes", Kind = "Button" });
        delete.OnClick = _ => { lock (driver.Open) driver.Open.Add(confirm); };
        yes.OnClick = _ => { lock (driver.Open) driver.Open.Remove(confirm); };
        DesktopDrivers.Factory = () => driver;
        var step = new RequestStep { StepName = "D", StepType = StepType.Desktop, StepConfig = """{"WaitSeconds":2,"DialogRules":"Delete order => Yes","Inline":"await Window(\"Orders\"); await Click(\"id=del || name=Delete\"); await WaitWindowGone(\"Delete order\");"}""" };
        var result = await new DesktopStepExecutor().ExecuteAsync(new StepExecutionRequest { Step = step, Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), CancellationToken = CancellationToken.None });
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Contains("Yes", (string)result.Outputs["dialogsAnswered"]!);
        Assert.Contains("id=del did not find", (string)result.Outputs["fallbacksUsed"]!);
    }

    [Fact]
    public async Task A_fail_rule_fails_the_step_with_what_the_window_says_even_after_the_last_action()
    {
        var driver = new SmartDriver(); var main = new SmartWin("Orders"); driver.Open.Add(main);
        var save = main.Add(new SmartEl { N = "Save", Kind = "Button" });
        var error = new SmartWin("Error"); error.Add(new SmartEl { N = "Order 7 is locked.", Kind = "Text" });
        save.OnClick = _ => { lock (driver.Open) driver.Open.Add(error); };
        DesktopDrivers.Factory = () => driver;
        var step = new RequestStep { StepName = "D", StepType = StepType.Desktop, StepConfig = """{"WaitSeconds":2,"DialogRules":"Error => fail","Inline":"await Window(\"Orders\"); await Click(\"name=Save\");"}""" };
        var result = await new DesktopStepExecutor().ExecuteAsync(new StepExecutionRequest { Step = step, Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), CancellationToken = CancellationToken.None });
        Assert.False(result.Succeeded);
        Assert.Contains("Order 7 is locked.", result.ErrorMessage);
    }

    [Fact]
    public async Task An_action_picture_has_a_red_frame_round_the_control_the_action_names()
    {
        var driver = new SmartDriver(); var main = new SmartWin("Orders"); driver.Open.Add(main);
        main.Add(new SmartEl { N = "Save", Kind = "Button", Place = new(4, 4, 6, 6) });
        var g = new DesktopGlobals(driver, new ScriptRuntime(new LoadTestingTool.Domain.ExecutionContext(), null), CancellationToken.None) { TimeoutMs = 500, PollMs = 20 };
        await g.Window("Orders");
        var png = PngImage.Decode(g.PictureWithBorder("await Click(\"name=Save\");")!);
        Assert.Equal(255, png.Rgba[(3 * png.Width + 5) * 4]);   // red just above the button
    }
}

/// <summary>A made-up SAP GUI session: plain objects with the members SAP GUI Scripting has (they are called the same way, by name).</summary>
public sealed class FakeSapObject
{
    public string Type { get; set; } = "GuiTextField"; public string SubType { get; set; } = ""; public string Id { get; set; } = ""; public string Name { get; set; } = "";
    public string Text { get; set; } = ""; public string Changeable { get; set; } = "True"; public bool Selected { get; set; } public string MessageType { get; set; } = "";
    public List<string> Log { get; } = [];
    public void Press() => Log.Add("press"); public void Select() => Log.Add("select"); public void SetFocus() => Log.Add("focus"); public void SendVKey(int key) => Log.Add("vkey " + key);
}

public sealed class FakeSapSession
{
    public Dictionary<string, FakeSapObject> Controls { get; } = new(StringComparer.OrdinalIgnoreCase);
    public object? FindById(string id, bool raise) => Controls.TryGetValue(id, out var o) ? o : null;
}

public class SapAndRecorderTests
{
    [Fact]
    public async Task Sap_controls_are_found_by_their_ids_filled_pressed_and_the_status_bar_is_checked()
    {
        var session = new FakeSapSession();
        var okcd = session.Controls["wnd[0]/tbar[0]/okcd"] = new() { Type = "GuiOkCodeField", Id = "/app/con[0]/ses[0]/wnd[0]/tbar[0]/okcd" };
        var main = session.Controls["wnd[0]"] = new() { Type = "GuiMainWindow" };
        var type = session.Controls["wnd[0]/usr/ctxtVBAK-AUART"] = new() { Type = "GuiCTextField" };
        var save = session.Controls["wnd[0]/tbar[0]/btn[11]"] = new() { Type = "GuiButton" };
        session.Controls["wnd[0]/sbar"] = new() { Type = "GuiStatusbar", Text = "Standard Order 4711 has been saved", MessageType = "S" };
        var d = new SmartDriver();
        var g = new DesktopGlobals(d, new ScriptRuntime(new LoadTestingTool.Domain.ExecutionContext(), null), CancellationToken.None) { TimeoutMs = 300, PollMs = 20, SapFactory = () => new SapGui(session) };
        await g.SapTransaction("VA01");
        Assert.Equal("/nVA01", okcd.Text); Assert.Contains("vkey 0", main.Log);
        await g.Fill("sap=wnd[0]/usr/ctxtVBAK-AUART", "OR");
        Assert.Equal("OR", type.Text);
        await g.Click("sap=wnd[0]/tbar[0]/btn[11]");
        Assert.Contains("press", save.Log);
        await g.Keys("Ctrl+S");
        Assert.Contains("vkey 11", main.Log);
        await g.ExpectSapStatus("has been saved", "S");
        await g.ExpectSapStatus("saved", "E");
        Assert.Equal([true, false], g.Checks.Select(c => c.Passed));
        Assert.Equal("4711", g.Captured["sap_number"]);
        Assert.Equal("wnd[0]/tbar[0]/okcd", new SapElement(new SapGui(session), okcd).AutomationId);
    }

    [Theory]
    [InlineData("Enter", 0)] [InlineData("F3", 3)] [InlineData("Shift+F2", 14)] [InlineData("Ctrl+F1", 25)] [InlineData("Ctrl+Shift+F12", 48)] [InlineData("Ctrl+S", 11)] [InlineData("Esc", 12)]
    public void Keys_become_SAP_virtual_keys(string keys, int code) => Assert.Equal(code, SapGui.VKey(keys));

    [Fact]
    public void A_SAP_GUI_recording_becomes_actions()
    {
        var vbs = """
            If Not IsObject(application) Then
               Set SapGuiAuto  = GetObject("SAPGUI")
            End If
            session.findById("wnd[0]").maximize
            session.findById("wnd[0]/tbar[0]/okcd").text = "/nva01"
            session.findById("wnd[0]").sendVKey 0
            session.findById("wnd[0]/usr/ctxtVBAK-AUART").text = "OR"
            session.findById("wnd[0]/usr/ctxtVBAK-AUART").caretPosition = 2
            session.findById("wnd[0]/usr/chkX").selected = true
            session.findById("wnd[0]/usr/cmbY").key = "02"
            session.findById("wnd[0]/usr/tabsT/tabpT\02").select
            session.findById("wnd[0]/tbar[0]/btn[11]").press
            """;
        Assert.Equal(string.Join("\n",
            "await SapTransaction(\"/nva01\");", "await SapKey(0);", "await Fill(\"sap=wnd[0]/usr/ctxtVBAK-AUART\", \"OR\");", "await Tick(\"sap=wnd[0]/usr/chkX\");",
            "await Select(\"sap=wnd[0]/usr/cmbY\", \"02\");", "await Click(\"sap=wnd[0]/usr/tabsT/tabpT\\\\02\");", "await Click(\"sap=wnd[0]/tbar[0]/btn[11]\");"), SapRecording.ToActions(vbs));
        Assert.Equal("wnd[0]/usr/x", SapGui.Short("/app/con[0]/ses[1]/wnd[0]/usr/x"));
        Assert.Equal("wnd[0]/usr/ctxtA", DesktopSelector.Parse("sap=wnd[0]/usr/ctxtA").Sap);
    }

    [Fact]
    public void The_recorder_writes_one_Menu_TreeItem_and_Tab_line_for_clicks_on_their_items()
    {
        var now = TimeSpan.Zero;
        var r = new DesktopRecorder { Clock = () => now };
        r.Add(new DesktopClick("Editor", "", "File", "", "MenuItem", "") { Path = ["File"] });
        now += TimeSpan.FromSeconds(1);
        r.Add(new DesktopClick("Editor", "", "Save as", "", "MenuItem", "") { Path = ["File", "Save as"] });
        r.Add(new DesktopClick("Editor", "", "Settings", "", "TabItem", ""));
        r.Add(new DesktopClick("Editor", "", "2024", "", "TreeItem", "") { Path = ["Customers", "2024"] });
        r.Add(new DesktopClick("Editor", "", "Anna", "", "TreeItem", "") { Path = ["Customers", "2024", "Anna"] });
        // a Win32 pop-up menu shows no parents: clicks right after each other are one way down; later ones start again
        r.Add(new DesktopClick("Editor", "", "Edit", "", "MenuItem", ""));
        now += TimeSpan.FromSeconds(1);
        r.Add(new DesktopClick("Editor", "", "Copy", "", "MenuItem", ""));
        now += TimeSpan.FromSeconds(30);
        r.Add(new DesktopClick("Editor", "", "Help", "", "MenuItem", ""));
        Assert.Equal(["await Window(\"Editor\");", "await Menu(\"File > Save as\");", "await Tab(\"Settings\");", "await TreeItem(\"Customers > 2024 > Anna\");", "await Menu(\"Edit > Copy\");", "await Menu(\"Help\");"], r.Lines);
    }

    [Fact]
    public void The_Java_bridge_is_looked_for_in_the_program_s_own_runtime_and_in_JAVA_HOME()
    {
        var places = JavaAccessBridge.Candidates(Path.Combine(Path.GetTempPath(), "app")).ToList();
        Assert.Contains(places, p => p.EndsWith(Path.Combine("app", "runtime\\bin").Replace('\\', Path.DirectorySeparatorChar)) || p.Contains("runtime"));
        Assert.Contains(places, p => p.Contains("jre"));
    }
}
