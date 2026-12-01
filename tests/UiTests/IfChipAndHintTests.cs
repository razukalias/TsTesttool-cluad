using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

public class IfChipAndHintTests
{
    private static (DataEditorWindow Window, DataGrid Grid, FormattedTextColumn Column, int Cell) OpenResponseColumn(TempDir dir)
    {
        var window = DataEditorWindow.Open(Samples.CreateLarge(dir, rows: 3), "Customers");
        window.Width = 1440; window.Height = 700; window.Show();
        Dispatcher.UIThread.RunJobs();
        var grid = window.FindControl<DataGrid>("Grid")!;
        var column = grid.Columns.OfType<FormattedTextColumn>().First(c => c.Tag is int t && t > 0 && window.ViewModel.Columns.First(x => x.CellIndex == t).Group == ColumnGroup.Response);
        return (window, grid, column, (int)column.Tag!);
    }

    private static List<Control> OpenWizard(DataEditorWindow window, DataGrid grid, FormattedTextColumn column, int cell, string text)
    {
        var row = window.ViewModel.VisibleRows[1];
        row.Cells[cell] = text;
        grid.SelectedItem = row; grid.CurrentColumn = column; grid.ScrollIntoView(row, column);
        Dispatcher.UIThread.RunJobs(); Dispatcher.UIThread.RunJobs();
        var anchor = grid.GetVisualDescendants().OfType<Button>().First(b => b.Tag as string == "cell-wizard" && b.IsVisible);
        column.OpenWizard!(anchor.FindAncestorOfType<DataGridCell>()!, anchor);
        Dispatcher.UIThread.RunJobs();
        return Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(window)!.GetVisualDescendants().OfType<Control>().ToList();
    }

    [AvaloniaFact]
    public void A_response_cell_with_a_value_check_shows_the_plus_and_one_without_a_value_says_why_not()
    {
        using var dir = new TempDir();
        var (window, grid, column, cell) = OpenResponseColumn(dir);
        var withValue = OpenWizard(window, grid, column, cell, "{contains}abc");
        Assert.Contains(withValue, c => Equals(c.Tag, "add-part"));
        Assert.DoesNotContain(withValue, c => Equals(c.Tag, "no-value-hint"));
        window.Close();

        var (window2, grid2, column2, cell2) = OpenResponseColumn(dir);
        var without = OpenWizard(window2, grid2, column2, cell2, "{exists}");
        Assert.DoesNotContain(without, c => Equals(c.Tag, "add-part"));
        Assert.Contains(without, c => Equals(c.Tag, "no-value-hint"));
        window2.Close();
    }

    [AvaloniaFact]
    public void An_if_chip_in_the_cell_wizard_is_a_button_that_opens_the_if_wizard_without_the_small_edit_box()
    {
        using var dir = new TempDir();
        var (window, grid, column, cell) = OpenResponseColumn(dir);
        var controls = OpenWizard(window, grid, column, cell, "{eq}<if(a eq b; x; y)>");
        var chip = controls.OfType<Button>().First(b => Equals(b.Tag, "chip"));
        Assert.Null(chip.Flyout);                       // no text-box popup: a click opens the wizard window
        Assert.Contains("If wizard", ToolTip.GetTip(chip)!.ToString());
        window.Close();
    }
}

public class WizardPopupOwnerTests
{
    [AvaloniaFact]
    public void The_if_wizard_opens_from_the_plus_menu_inside_the_cell_wizard_popup()
    {
        using var dir = new TempDir();
        var window = DataEditorWindow.Open(Samples.CreateLarge(dir, rows: 3), "Customers");
        window.Width = 1440; window.Height = 700; window.Show();
        Dispatcher.UIThread.RunJobs();
        var grid = window.FindControl<DataGrid>("Grid")!;
        var column = grid.Columns.OfType<FormattedTextColumn>().First(c => c.Tag is int t && t > 0);
        var cell = (int)column.Tag!;
        var row = window.ViewModel.VisibleRows[1];
        grid.SelectedItem = row; grid.CurrentColumn = column; grid.ScrollIntoView(row, column);
        Dispatcher.UIThread.RunJobs(); Dispatcher.UIThread.RunJobs();
        var anchor = grid.GetVisualDescendants().OfType<Button>().First(b => b.Tag as string == "cell-wizard" && b.IsVisible);
        column.OpenWizard!(anchor.FindAncestorOfType<DataGridCell>()!, anchor);
        Dispatcher.UIThread.RunJobs();
        var overlay = Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(window)!;
        var plus = overlay.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Tag, "add-part"));
        plus.Flyout!.ShowAt(plus); Dispatcher.UIThread.RunJobs();
        var menu = (plus.Flyout as Flyout)!.Content as DrillDownMenu;
        Assert.NotNull(menu);
        var list = menu!.GetVisualDescendants().OfType<ListBox>().First();
        list.SelectedItem = list.Items.OfType<MenuNode>().First(n => n.Title.StartsWith("If"));
        menu.Choose();
        Dispatcher.UIThread.RunJobs(); Dispatcher.UIThread.RunJobs();
        var seen = string.Join(",", window.OwnedWindows.Select(w => w.GetType().Name)) + " top=" + TopLevel.GetTopLevel(plus)?.GetType().Name + " sel=" + list.SelectedItem;
        Assert.True(window.OwnedWindows.Any(w => w is IfWizardWindow), seen);
        foreach (var w in window.OwnedWindows.ToList()) w.Close();
        window.Close();
    }
}
