using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using LoadTestingTool.Execution.Desktop;
using LoadTestingTool.UI;
using Xunit;

namespace UiTests;

public class DesktopActionsPanelTests
{
    private const string Script = "Launch(@\"calc.exe\");\nawait Window(\"Calc\");\nawait Click(\"id=btnSave\");\nawait Fill(\"id=txtName\", \"Anna\");\nawait ExpectText(\"id=lblResult\", \"Saved\");\n";

    private static DesktopRecorderWindow Open(DesktopRecorderWorkbook? workbook = null, Func<IDesktopDriver>? driver = null)
    {
        var window = new DesktopRecorderWindow(Script, driver ?? (() => throw new PlatformNotSupportedException("x")), workbook);
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return window;
    }

    [AvaloniaFact]
    public void The_script_shows_as_one_row_per_action_and_is_written_back_unchanged()
    {
        var window = Open();
        Assert.Equal(5, window.Actions.Count);
        Assert.Equal(5, window.GetVisualDescendants().OfType<CheckBox>().Count(c => (c.Tag as string) == "desk-select"));
        Assert.Equal(Script.Replace("\r", ""), window.Script.Replace("\r", ""));
        window.Close();
    }

    [AvaloniaFact]
    public void Editing_a_row_changes_the_script()
    {
        var window = Open();
        window.GetVisualDescendants().OfType<TextBox>().First(t => (t.Tag as string) == "desk-value" && t.Text == "Anna").Text = "Berta";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Contains("await Fill(\"id=txtName\", \"Berta\");", window.Script);
        window.Close();
    }

    [AvaloniaFact]
    public void Filters_show_only_what_matches_and_ticked_actions_are_deleted_together()
    {
        var window = Open();
        window.GetVisualDescendants().OfType<TextBox>().First(t => (t.Tag as string) == "desk-filter").Text = "lblResult & equals";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal([4], window.ShownActions().ToArray());   // only the check "Text equals id=lblResult"
        window.GetVisualDescendants().OfType<TextBox>().First(t => (t.Tag as string) == "desk-filter").Text = "";
        window.GetVisualDescendants().OfType<ComboBox>().First(c => (c.Tag as string) == "desk-filter-kind").SelectedIndex = 3;   // checks only
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Single(window.ShownActions());
        window.SelectShown();
        Assert.Equal(1, window.DeleteSelected());
        Assert.Equal(4, window.Actions.Count);
        Assert.DoesNotContain("ExpectText", window.Script);
        window.Close();
    }

    [AvaloniaFact]
    public void A_value_can_be_bound_to_a_new_request_column_with_a_default_name()
    {
        var created = new List<(string, string)>();
        var columns = new List<string> { "customer" };
        var window = Open(new DesktopRecorderWorkbook { RequestColumns = () => columns, EnsureRequestColumn = (n, v) => { created.Add((n, v)); columns.Add(n); return true; } });
        var index = window.Actions.ToList().FindIndex(a => a.Kind == "fill");
        Assert.Equal("txtName", window.BindToNewColumn(index));
        Assert.Equal([("txtName", "Anna")], created);
        Assert.Contains("Runtime.Text(\"txtName\")", window.Script);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Step_through_does_one_action_at_a_time_stops_at_a_failure_and_deletes_the_rest()
    {
        var driver = new StepDriver();
        var window = Open(driver: () => driver);
        window.ActionTimeoutMs = 300;
        await window.StartStepThroughAsync();
        Assert.Equal(0, window.StepIndex);
        var first = await window.NextAsync();   // Launch
        Assert.True(first!.Ok);
        Assert.Equal(1, window.StepIndex);
        await window.RunAllAsync();   // the window does not exist in the fake program: it stops there
        Assert.Equal(1, window.StepIndex);
        window.DeleteRest();
        Assert.Single(window.Actions);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Picking_on_screen_frames_fields_and_a_click_picks_the_smallest_one()
    {
        var info = new DesktopClick("Calc", "txtName", "Name", string.Empty, "Edit", "Anna", Checked: null, Enabled: true);
        var window = Open(driver: () => new FieldDriver(info));
        DesktopPickOverlay? overlay = null;
        window.OverlayFactory = (fields, area) => overlay = new DesktopPickOverlay(fields, area);
        await window.PickOnScreenAsync();
        Assert.NotNull(overlay);
        var fields = new[] { new DesktopField(0, 0, 500, 400, () => null), new DesktopField(10, 10, 100, 20, () => info) };
        Assert.Same(fields[1], DesktopField.Best(fields, 20, 15));
        Assert.Same(fields[0], DesktopField.Best(fields, 300, 300));
        Assert.Null(DesktopField.Best(fields, 600, 10));
        overlay!.Finish(fields[1], info, new DesktopPickChoice("await ExpectText(\"id=txtName\", \"Anna\");"));   // what a click on a check of the overlay does
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Contains(window.Actions, a => a.Kind == "expecttext" && a.Value == "Anna");
        Assert.Contains("await ExpectText(\"id=txtName\", \"Anna\");", window.Script);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_pick_key_opens_the_overlay_and_a_second_press_closes_it()
    {
        var info = new DesktopClick("Calc", "txtName", "Name", string.Empty, "Edit", "Anna", Checked: null, Enabled: true);
        var window = Open(driver: () => new FieldDriver(info));
        var shown = 0;
        window.OverlayFactory = (fields, area) => { shown++; return new DesktopPickOverlay(fields, area); };
        await window.OnPickKey();
        Assert.Equal(1, shown);
        await window.OnPickKey();   // closes it (cancelled), nothing new is shown
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, shown);
        Assert.Contains("cancelled", window.StatusText);
        window.Close();
    }

    [AvaloniaFact]
    public void A_picked_field_can_be_named_and_judged_by_a_response_column_or_a_picture()
    {
        var made = new List<(string, string, string)>();
        var window = Open(new DesktopRecorderWorkbook { ResponsePaths = () => ["Total"], EnsureAssertColumn = (v, p, e) => { made.Add((v, p, e)); return true; } });
        var control = new DesktopClick("Calc", "txtName", "Name", string.Empty, "Edit", "Anna", Checked: null, Enabled: true);
        window.ShowPick(control);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.GetVisualDescendants().OfType<TextBox>().First(t => (t.Tag as string) == "desktop-pick-name").Text = "Customer name";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var options = window.GetVisualDescendants().OfType<Button>().Where(b => (b.Tag as string) == "desktop-pick-option").ToList();
        Assert.Contains(options, b => Equals(b.Content, "Picture equals the saved one (Customer name)"));
        options.First(b => Equals(b.Content, "Text equals (column Customer name)")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal([("eq", "Customer name", "Anna")], made);
        Assert.Contains("await Capture(\"Customer name\", await Text(\"id=txtName\"));", window.Script);
        var kept = window.Actions.Last(a => a.Kind == "capture");
        Assert.Equal(("id=txtName", "Customer name"), (kept.Selector, kept.Value));
        window.Close();
    }

    [Fact]
    public void The_bar_sits_right_above_the_program_and_inside_its_top_edge_when_there_is_no_room()
    {
        var screen = new Avalonia.PixelRect(0, 0, 1920, 1080);
        var above = DesktopToolbarWindow.Place(new DesktopBounds(300, 200, 800, 600), screen, 40);
        Assert.Equal((300, 160, 800, 40), (above.X, above.Y, above.Width, above.Height));
        var top = DesktopToolbarWindow.Place(new DesktopBounds(0, 0, 1920, 1040), screen, 40);
        Assert.Equal(0, top.Y);   // no room above: inside the top edge
    }

    [AvaloniaFact]
    public void The_bar_over_the_program_can_be_shown_and_hidden_and_has_the_recorder_buttons()
    {
        var window = Open(driver: () => new FieldDriver(new DesktopClick("Calc", "a", "A", string.Empty, "Edit", "x", Checked: null, Enabled: true)));
        window.ShowToolbar();
        Assert.NotNull(window.Toolbar);
        Assert.Equal("⏺ Record", window.Toolbar!.Record.Content);
        Assert.False(window.Toolbar.Stop.IsEnabled);
        window.HideToolbar();
        Assert.Null(window.Toolbar);
        window.Close();
    }

    private sealed class FieldDriver(DesktopClick info) : IDesktopDriver
    {
        public DesktopProcess Launch(string path, string arguments, string workingDirectory) => throw new NotSupportedException();
        public IReadOnlyList<DesktopWindow> Windows() => [];
        public byte[]? CaptureScreen() => null;
        public IReadOnlyList<DesktopField> ListFields(string? windowHint) => [new DesktopField(10, 10, 100, 20, () => info)];
        public void Dispose() { }
    }

    private sealed class StepDriver : IDesktopDriver
    {
        public DesktopProcess Launch(string path, string arguments, string workingDirectory) => new Proc();
        public IReadOnlyList<DesktopWindow> Windows() => [];
        public byte[]? CaptureScreen() => null;
        public void Dispose() { }
        private sealed class Proc : DesktopProcess
        {
            private bool _killed;
            public override int Id => 1; public override bool HasExited => _killed; public override int? ExitCode => null;
            public override void Kill() => _killed = true; public override void Dispose() => Kill();
        }
    }
}
