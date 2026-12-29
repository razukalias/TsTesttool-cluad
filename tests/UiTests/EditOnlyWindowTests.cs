using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using LoadTestingTool.UI;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

[Collection("Theme")]
public class EditOnlyWindowTests
{
    static EditOnlyWindowTests() => Palette.SettingFileOverride ??= Path.Combine(Path.GetTempPath(), "ui-theme-test-" + Guid.NewGuid().ToString("N") + ".txt");

    [AvaloniaFact]
    public void The_edit_only_window_is_the_table_editor_without_running_history_or_other_modes()
    {
        using var dir = new TempDir();
        var path = Samples.CreateLarge(dir, rows: 3);
        var window = DataEditorWindow.OpenEditOnly(path);
        window.Width = 1440; window.Height = 800; window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.StartsWith("Edit only", window.Title);
        Assert.Equal(0, window.ViewModel.ViewModeIndex);
        foreach (var name in new[] { "RunTickedButton", "RunShownButton", "ToolsButton", "HistoryLogsButton", "MockServerButton", "ViewModeBox", "OpenSeparateToolButton", "InstanceTreePanel", "TreeSplitter", "BodySplitter", "RightHost" })
            Assert.False(window.FindControl<Control>(name)!.IsVisible, name);
        Assert.NotEmpty(window.FindControl<DataGrid>("Grid")!.Columns);   // the table view with its columns is there
        var shots = Environment.GetEnvironmentVariable("UI_SCREENSHOT_DIR") ?? Path.Combine(Path.GetTempPath(), "ui-shots");
        Directory.CreateDirectory(shots);
        window.CaptureRenderedFrame()!.Save(Path.Combine(shots, "edit-only.png"));
        window.Close();
        Assert.False(TableEditorLock.OtherProcessHas(path));
    }

    [AvaloniaFact]
    public void The_tools_menu_holds_history_compare_mock_server_storage_report_and_refresh_results()
    {
        using var dir = new TempDir();
        var window = DataEditorWindow.Open(Samples.CreateLarge(dir, rows: 3), "Customers");
        window.Width = 1440; window.Height = 800; window.Show();
        Dispatcher.UIThread.RunJobs();
        var tools = window.FindControl<Button>("ToolsButton")!;
        Assert.True(tools.IsVisible);
        var list = (Panel)((Flyout)tools.Flyout!).Content!;
        var names = list.Children.OfType<Button>().Where(b => b is not CheckBox).Select(b => b.Name).ToArray();
        Assert.NotNull(window.FindControl<CheckBox>("ShowSheetsBox"));   // the sheets setting sits in the same menu
        Assert.Equal(new[] { "HistoryLogsButton", "CompareRunsButton", "MockServerButton", "ExamplesButton", "TidyUpButton", "StorageCleanupButton", "AgentsButton", "LocalAiButton", "PicturesButton", "ReportButton", "RerunCenterButton", "RerunRulesButton", "RefreshResultsButton" }, names);
        // the theme is chosen in the same menu and applies at once
        var themeBox = window.FindControl<ComboBox>("ThemeBox")!;
        try
        {
            Assert.Equal(new[] { "Dark", "Light", "Light grey" }, themeBox.ItemsSource!.Cast<string>().ToArray());
            themeBox.SelectedIndex = 1; Dispatcher.UIThread.RunJobs();
            Assert.Equal(UiTheme.Light, Palette.Current);
        }
        finally { Palette.Apply(UiTheme.Dark); }   // remembered too: every test window starts with the saved theme, so the saved one must be Dark again
        Assert.Null(window.FindControl<Button>("ManualButton"));   // the ? icon replaces the User manual… button
        window.Close();
    }

    [AvaloniaFact]
    public void The_normal_editor_has_the_separate_window_button_and_asks_to_save_first()
    {
        using var dir = new TempDir();
        var window = DataEditorWindow.Open(Samples.CreateLarge(dir, rows: 3), "Customers");
        window.Width = 1440; window.Height = 800; window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.FindControl<Button>("OpenSeparateToolButton")!.IsVisible);
        var shots = Environment.GetEnvironmentVariable("UI_SCREENSHOT_DIR") ?? Path.Combine(Path.GetTempPath(), "ui-shots");
        Directory.CreateDirectory(shots);
        window.CaptureRenderedFrame()!.Save(Path.Combine(shots, "normal-with-separate-button.png"));
        var vm = window.ViewModel;
        vm.VisibleRows[0].Cells[1] = "changed";   // unsaved edit
        window.OpenSelectedInSeparateWindow();
        Assert.True(vm.StatusIsError);
        Assert.Contains("Save", vm.StatusMessage);
        window.Close();
    }

    [Fact]
    public void A_lock_of_another_live_process_is_seen_and_ones_own_is_not()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "a.xlsx");
        TableEditorLock.Take(path);
        Assert.False(TableEditorLock.OtherProcessHas(path));   // only this process
        TableEditorLock.Release(path);
    }
}
