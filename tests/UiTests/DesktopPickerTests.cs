using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LoadTestingTool.Execution.Desktop;
using LoadTestingTool.UI;
using Xunit;

namespace UiTests;

public class DesktopPickerTests
{
    private static DesktopClick C(string type, string name = "", string id = "", string text = "", Func<string, (int, int)>? locate = null) => new("Orders", id, name, "", type, text, Locate: locate);

    private static (DesktopPickOverlay Overlay, DesktopField[] Fields) Overlay()
    {
        var form = new DesktopField(0, 0, 600, 400, () => C("Pane", "form"));
        var label = new DesktopField(10, 10, 80, 20, () => C("Text", "Customer:"));
        var input = new DesktopField(100, 10, 200, 20, () => C("Edit", "", "txtCustomer", "Anna", s => (1, 0)));
        var button = new DesktopField(10, 60, 80, 25, () => C("Button", "OK", "", "", s => (3, 1)));
        var cancel = new DesktopField(100, 60, 80, 25, () => C("Button", "Cancel", "", "", s => (1, 0)));
        var fields = new[] { form, label, input, button, cancel };
        var overlay = new DesktopPickOverlay(fields, new PixelRect(0, 0, 800, 600));
        overlay.Show(); Dispatcher.UIThread.RunJobs();
        return (overlay, fields);
    }

    [AvaloniaFact]
    public void Hovering_shows_the_selector_how_many_it_names_and_how_well_it_holds()
    {
        var (o, f) = Overlay();
        o.HoverAt(150, 15);
        Assert.Contains("id=txtCustomer", o.QualityText(out var color));
        Assert.Contains("✓ unique", o.QualityText(out _));
        Assert.Equal(Avalonia.Media.Brushes.LimeGreen, color);
        o.HoverAt(20, 70);
        Assert.Contains("fragile", o.QualityText(out color));
        Assert.Equal(Avalonia.Media.Brushes.Red, color);
        o.Close();
    }

    [AvaloniaFact]
    public void Over_a_label_the_input_next_to_it_is_what_a_click_picks()
    {
        var (o, f) = Overlay();
        o.HoverAt(20, 15);
        Assert.Same(f[1], o.Current);
        Assert.Same(f[2], o.Target);
        o.Close();
    }

    [AvaloniaFact]
    public void The_arrow_keys_walk_to_the_field_around_inside_and_next_to_it_and_tab_goes_through_the_fields_under_the_pointer()
    {
        var (o, f) = Overlay();
        o.HoverAt(20, 70);
        Assert.Same(f[3], o.Current);
        o.Walk("right"); Assert.Same(f[4], o.Current);
        o.Walk("up"); Assert.Same(f[0], o.Current);
        o.Walk("down"); Assert.Same(f[1], o.Current);
        o.HoverAt(20, 70);
        o.Walk("tab"); Assert.Same(f[0], o.Current);
        o.Close();
    }

    [AvaloniaFact]
    public void Several_fields_picked_with_shift_get_one_choice_for_all()
    {
        var (o, f) = Overlay();
        DesktopPickChoice? chosen = null;
        o.Done += (_, _, c) => chosen = c;
        o.RequestAvailable = true; o.ResponseAvailable = true;
        o.HoverAt(150, 15); o.Click(KeyModifiers.Shift);
        o.HoverAt(110, 70); o.Click(KeyModifiers.Shift);
        Assert.Equal(2, o.Picked.Count);
        o.ShowMany(); Dispatcher.UIThread.RunJobs();
        var buttons = o.GetVisualDescendants().OfType<Button>().Where(b => Equals(b.Tag, "pick-check")).ToList();
        Assert.Contains(buttons, b => (b.Content as string)!.StartsWith("Keep all 2"));
        buttons.First(b => (b.Content as string)!.StartsWith("Fill all 1")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("await Fill(\"id=txtCustomer\", Runtime.Text(\"txtCustomer\"));", chosen!.Line);
        Assert.Equal([("txtCustomer", "Anna")], chosen.Requests);
    }

    [AvaloniaFact]
    public void A_dragged_area_becomes_a_picture_check_in_the_window_with_the_parts_to_ignore()
    {
        var (o, _) = Overlay();
        DesktopPickChoice? chosen = null;
        o.Done += (_, _, c) => chosen = c;
        o.WindowOrigin = new DesktopBounds(5, 5, 600, 400);
        o.AreaChosen(new PixelRect(105, 105, 200, 100));
        o.AddIgnore(new Point(110, 110), new Point(150, 130));
        Assert.Single(o.Ignored);
        Dispatcher.UIThread.RunJobs();
        o.GetVisualDescendants().OfType<Button>().First(b => (b.Content as string)!.StartsWith("Picture of this area")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("await ExpectImageArea(\"area\", 100, 100, 200, 100, ignore: \"5,5,40,20\");", chosen!.Line);
    }

    [AvaloniaFact]
    public void Freezing_shows_the_screen_as_it_was_when_the_picker_opened()
    {
        var (o, _) = Overlay();
        o.Freeze(true); Assert.False(o.Frozen);   // nothing taken: nothing to show
        o.Screenshot = new PngImage(4, 4, new byte[64]).Encode();
        o.Freeze(true); Assert.True(o.Frozen);
        o.Freeze(false); Assert.False(o.Frozen);
        o.Close();
    }

    [AvaloniaFact]
    public void A_picked_action_writes_its_lines_makes_request_columns_saves_screens_and_can_be_taken_back()
    {
        using var dir = new TempDir(); Directory.CreateDirectory(dir.Path);
        var requests = new List<(string, string)>();
        var window = new DesktopRecorderWindow("await Window(\"Orders\");", () => throw new PlatformNotSupportedException("x"), new DesktopRecorderWorkbook { EnsureRequestColumn = (n, v) => { requests.Add((n, v)); return true; }, Folder = dir.Path });
        window.Show(); Dispatcher.UIThread.RunJobs();
        var control = C("Edit", "", "txtCustomer", "Anna");
        var before = window.Script;
        window.Apply(control, new DesktopPickChoice("await Fill(\"id=txtCustomer\", Runtime.Text(\"Customer\"));") { Requests = [("Customer", "Anna")] });
        Assert.Contains("Runtime.Text(\"Customer\")", window.Script);
        Assert.Equal([("Customer", "Anna")], requests);
        window.UndoPick();
        Assert.Equal(before.Trim(), window.Script.Trim());
        window.Apply(control, new DesktopPickChoice(string.Empty) { SaveScreen = ("Orders", "Customer", "id=txtCustomer") });
        Assert.Equal("id=txtCustomer", DesktopScreens.Load(dir.Path).Controls("Orders")["Customer"]);
        window.Close();
    }

    [Fact]
    public void A_grid_a_number_a_date_and_a_pattern_get_checks_that_fit_them()
    {
        var table = new DesktopTable(["Name", "Status"], [new(["Anna", "Paid"], null), new(["Bert", "Open"], null)]);
        var grid = new DesktopClick("Orders", "grid", "", "", "DataGrid", "") { ReadTable = () => table };
        var labels = DesktopPickChoices.For(grid, "grid").Select(c => c.Label).ToList();
        Assert.Contains("Has 2 row(s)", labels);
        Assert.Contains("The row Name=Anna: every cell as now", labels);
        Assert.Contains(DesktopPickChoices.For(grid, "grid"), c => c.Choice.Line.Contains("ExpectTable(\"id=grid\", \"Name;Status\\nAnna;Paid\\nBert;Open\")"));
        var amount = DesktopPickChoices.For(new DesktopClick("Orders", "total", "", "", "Text", "1 234,50"), "total");
        Assert.Contains(amount, c => c.Choice.Line == "await ExpectNumber(\"id=total\", 1234.5, 1234.5);");
        var date = DesktopPickChoices.For(new DesktopClick("Orders", "date", "", "", "Text", "2026-12-12"), "date");
        Assert.Contains(date, c => c.Label == "Is a date");
        Assert.Equal(@"^ORD-\d{5}$", DesktopPickChoices.PatternFor("ORD-12345"));
        var actions = DesktopPickChoices.For(new DesktopClick("Orders", "txt", "", "", "Edit", "x"), "txt", request: true, screen: "Orders").Where(c => c.Group == "Action").Select(c => c.Label).ToList();
        Assert.Contains("Fill it from the request column txt", actions);
        Assert.Contains("Save as @Orders.txt", actions);
        Assert.Contains("Copy the selector", actions);
    }
}
