using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClosedXML.Excel;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

public class SheetsHiddenTests
{
    private static string WorkbookWithNotes(TempDir dir)
    {
        var path = Samples.CreateLarge(dir, rows: 2);
        using var book = new XLWorkbook(path);
        book.AddWorksheet("Notes").Cell(1, 1).Value = "topic";
        book.Save();
        return path;
    }

    [Fact]
    public void Sheets_are_hidden_by_default_and_only_the_data_is_shown()
    {
        using var dir = new TempDir();
        var editor = new DataEditorViewModel(WorkbookWithNotes(dir), "Customers") { ShowSheetTabs = false };

        Assert.Equal([DataEditorViewModel.DataSheet], editor.OpenSheets);
        Assert.Equal(DataEditorViewModel.DataSheet, editor.ActiveSheet);

        editor.ShowSheetTabs = true;   // the setting on: the tabs come back, with the choices remembered
        Assert.Equal([DataEditorViewModel.DataSheet, "config", "Notes"], editor.OpenSheets);

        editor.ActiveSheet = "Notes";
        editor.ShowSheetTabs = false;   // switching off while on another sheet goes back to the data
        Assert.Equal(DataEditorViewModel.DataSheet, editor.ActiveSheet);
    }

    [Fact]
    public void Plus_row_adds_an_empty_row_at_the_end()
    {
        using var dir = new TempDir();
        var editor = new DataEditorViewModel(WorkbookWithNotes(dir), "Customers");
        editor.SelectedTestcase = editor.Testcases[0];
        var before = editor.VisibleRows.Count;

        editor.AddOneRowCommand.Execute(null);

        Assert.Equal(before + 1, editor.VisibleRows.Count);
    }

    [AvaloniaFact]
    public async Task The_table_actions_sit_above_the_table_and_the_sheet_bar_follows_the_setting()
    {
        using var dir = new TempDir();
        var path = WorkbookWithNotes(dir);
        var shell = new EditorShellViewModel([("Customers", path)], null, lazyLoading: true);
        var window = new DataEditorWindow(shell);
        window.Show();
        await shell.LoadAsync(shell.Instances[0]);
        shell.SelectedNode = shell.Instances[0].Testcases[0];
        Dispatcher.UIThread.RunJobs();

        var actions = window.GetVisualDescendants().OfType<StackPanel>().Single(p => Equals(p.Tag, "table-actions"));
        foreach (var tag in new[] { "add-row", "add-column", "csv-run" })
            Assert.Contains(actions.GetLogicalDescendants().OfType<Control>(), c => Equals(c.Tag, tag));
        Assert.Contains(actions.GetLogicalDescendants().OfType<Button>(), b => b.Content as string == "Find & replace");

        var bar = window.GetVisualDescendants().OfType<StackPanel>().Single(p => Equals(p.Tag, "sheet-tab-bar"));
        // the settings file is shared by the tests running at the same time, so it is only ever set on here
        var editor = shell.Instances[0].Editor!;
        editor.ShowSheetTabs = false;
        Dispatcher.UIThread.RunJobs();
        Assert.False(bar.IsVisible);

        window.SetShowSheets(true);   // the setting reaches every open workbook
        Dispatcher.UIThread.RunJobs();
        Assert.True(editor.ShowSheetTabs);
        Assert.True(bar.IsVisible);
        Assert.True(EditorSettings.Load().ShowWorkbookSheets);
        window.Close();
    }
}
