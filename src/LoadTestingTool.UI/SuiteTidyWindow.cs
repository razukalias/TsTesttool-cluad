using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LoadTestingTool.Editing;

namespace LoadTestingTool.UI;

/// <summary>Tools › Tidy up names and folders: shows every name before and after, renames what is ticked and can put the names back.</summary>
public sealed class SuiteTidyWindow : Window
{
    private readonly string _root, _workbookNow, _settingsFile;
    private readonly string? _backupRoot;
    private readonly Func<string?> _whyNotNow;
    private readonly Action _release;
    private readonly Action _reload;
    private readonly CheckBox _workbooks = Box("Give every workbook the same name:", "tidy-workbooks");
    private readonly TextBox _name = new() { Text = SuiteNames.Workbook, Width = 190, Tag = "tidy-workbook-name" };
    private readonly CheckBox _folders = Box($"Take {SuiteNames.OldPrefix.Replace("_", "__")} off the folder names", "tidy-folders");
    private readonly CheckBox _rootBox = Box($"Rename the folder {SuiteNames.OldRoot} to {SuiteNames.Root}", "tidy-root");
    private readonly CheckBox _empty = Box("Delete empty run folders in Logs, History and Results", "tidy-empty");
    private readonly StackPanel _list = new() { Spacing = 4 };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Tag = "tidy-summary" };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Tag = "tidy-message" };
    private readonly Button _go, _undo;
    private TidyPlan? _plan;
    private int _round;

    private static CheckBox Box(string text, string tag) => new() { Content = text, IsChecked = true, Tag = tag };

    /// <param name="whyNotNow">Says why nothing can be renamed now (a run, unsaved changes), or null.</param>
    /// <param name="release">Lets go of the files of every suite; called right before the renames.</param>
    /// <param name="reload">Shows the suites again under their names of now.</param>
    public SuiteTidyWindow(string root, string workbookName, string settingsFile, string? backupRoot, Func<string?> whyNotNow, Action release, Action reload)
    {
        _root = root; _workbookNow = workbookName; _settingsFile = settingsFile; _backupRoot = backupRoot; _whyNotNow = whyNotNow; _release = release; _reload = reload;
        Title = "Tidy up names and folders"; Width = 900; Height = 720; MinWidth = 700; MinHeight = 480; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _go = DashboardStyle.Action("Tidy up", async () => await ApplyAsync(), "primary"); _go.Tag = "tidy-go";
        _undo = DashboardStyle.Action("Undo the last tidy-up", async () => await UndoAsync()); _undo.Tag = "tidy-undo";
        foreach (var box in new[] { _workbooks, _folders, _rootBox, _empty }) box.IsCheckedChanged += async (_, _) => await RefreshAsync();
        _name.TextChanged += async (_, _) => await RefreshAsync();
        var options = new StackPanel
        {
            Spacing = 2,
            Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _workbooks, _name } }, _folders, _rootBox, _empty }
        };
        var top = new StackPanel
        {
            Spacing = 8, Margin = new Thickness(0, 0, 0, 10),
            Children =
            {
                DashboardStyle.Text("Tidy up names and folders", 20, true),
                DashboardStyle.Text("Nothing changes until you press Tidy up. Results, history, backups and settings move along with their suite. A backup of each workbook is made first.", 12.5, false, DashboardStyle.Muted),
                options, _summary
            }
        };
        ((TextBlock)top.Children[1]).TextWrapping = TextWrapping.Wrap;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _undo, DashboardStyle.Action("Close", () => Close()), _go } };
        var bottom = new StackPanel { Spacing = 8, Margin = new Thickness(0, 10, 0, 0), Children = { _message, buttons } };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Margin = new Thickness(20) };
        var middle = new Border { BorderBrush = DashboardStyle.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10), Child = new ScrollViewer { Content = _list } };
        Grid.SetRow(middle, 1); Grid.SetRow(bottom, 2);
        grid.Children.Add(top); grid.Children.Add(middle); grid.Children.Add(bottom);
        Content = grid;
        Opened += async (_, _) => await RefreshAsync();
    }

    private TidyOptions Options => new(_workbooks.IsChecked == true, WorkbookName, _folders.IsChecked == true, _rootBox.IsChecked == true, _empty.IsChecked == true);

    private string WorkbookName => (_name.Text ?? string.Empty).Trim() is { Length: > 0 } typed ? typed.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) ? typed : typed + ".xlsx" : string.Empty;

    /// <summary>Makes the plan again (in the background: it looks into every suite) and shows it.</summary>
    internal async Task RefreshAsync()
    {
        var round = ++_round;
        _undo.IsVisible = SuiteTidy.LastTidy(_settingsFile) is not null;
        _go.IsEnabled = false; _name.IsEnabled = _workbooks.IsChecked == true;
        if (_workbooks.IsChecked == true && (WorkbookName.Length == 0 || WorkbookName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || WorkbookName.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0))
        { _summary.Text = "Enter a file name for the workbooks."; return; }
        _summary.Text = "Looking at the suites…";
        var options = Options;
        // a suite that was unticked, or whose workbook was chosen, stays so
        var before = _plan?.Suites.ToDictionary(s => s.Folder, s => s, StringComparer.OrdinalIgnoreCase) ?? [];
        TidyPlan plan;
        try { plan = await Task.Run(() => SuiteTidy.Plan(CurrentRoot(), CurrentWorkbookName(), options)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _summary.Text = $"The suites could not be read: {e.Message}"; return; }
        if (round != _round) return;
        foreach (var suite in plan.Suites) if (before.TryGetValue(suite.Folder, out var was)) { suite.Chosen = was.Chosen; if (suite.Workbooks.Contains(was.Workbook)) suite.Workbook = was.Workbook; }
        _plan = plan;
        Show(plan);
    }

    // after a tidy-up the names of the settings file count, not those the window was opened with
    private string? _rootNow, _workbookNameNow;
    private string CurrentRoot() => _rootNow ?? _root;
    private string CurrentWorkbookName() => _workbookNameNow ?? _workbookNow;

    private void Show(TidyPlan plan)
    {
        _list.Children.Clear();
        foreach (var suite in plan.Suites) _list.Children.Add(Line(suite, plan.Options));
        if (plan.Suites.Count == 0) _list.Children.Add(DashboardStyle.Text("There are no suites.", 12.5, false, DashboardStyle.Muted));
        ShowSummary();
    }

    private void ShowSummary()
    {
        if (_plan is not { } plan) return;
        static string Count(int n, string one) => $"{n} {one}{(n == 1 ? "" : "s")}";
        var chosen = plan.Suites.Where(s => s.Chosen && s.Blocked is null).ToList();
        var files = plan.Options.Workbooks ? chosen.Count(s => !Path.GetFileName(s.Workbook).Equals(plan.Options.WorkbookName, StringComparison.Ordinal)) : 0;
        var folders = chosen.Count(s => s.NewName != s.Name);
        var parts = new List<string>();
        if (files > 0) parts.Add($"{Count(files, "workbook")} to rename");
        if (folders > 0) parts.Add($"{Count(folders, "suite folder")} to rename");
        if (plan.NewRoot is not null) parts.Add($"{Path.GetFileName(plan.Root)} becomes {Path.GetFileName(plan.NewRoot)}");
        if (plan.EmptyFolders.Count > 0) parts.Add($"{Count(plan.EmptyFolders.Count, "empty run folder")} to delete");
        _summary.Text = parts.Count == 0 ? "Everything is tidy: nothing to change." : string.Join(" · ", parts) + ".";
        if (plan.Suites.Any(s => s.Mentions is not null)) _summary.Text += " Some workbooks or templates name an old folder (see below): change those by hand.";
        ToolTip.SetTip(_summary, plan.EmptyFolders.Count == 0 ? null : string.Join("\n", plan.EmptyFolders.Take(25)) + (plan.EmptyFolders.Count > 25 ? $"\n… and {plan.EmptyFolders.Count - 25} more" : ""));
        _go.IsEnabled = parts.Count > 0;
    }

    private Control Line(TidySuite suite, TidyOptions options)
    {
        var tick = new CheckBox { IsChecked = suite.Chosen && suite.Blocked is null, IsEnabled = suite.Blocked is null, Tag = "tidy-suite-" + suite.Name, VerticalAlignment = VerticalAlignment.Center };
        tick.IsCheckedChanged += (_, _) => { suite.Chosen = tick.IsChecked == true; ShowSummary(); };
        TextBlock Text(string text, bool dim = false) => new() { Text = text, FontSize = 12.5, Opacity = dim ? .65 : 1, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var file = Path.GetFileName(suite.Workbook);
        var newFile = options.Workbooks ? options.WorkbookName : file;
        Control now = Text($"{suite.Name}\\{file}", dim: true);
        if (suite.Workbooks.Count > 1)
        {
            // several Excel files: which one is the workbook of the suite?
            var pick = new ComboBox { ItemsSource = suite.Workbooks.Select(w => Path.GetFileName(w)).ToList(), SelectedIndex = suite.Workbooks.ToList().IndexOf(suite.Workbook), Tag = "tidy-pick-" + suite.Name, MinHeight = 28, FontSize = 12 };
            ToolTip.SetTip(pick, "This folder has several Excel files. Choose the one that is the workbook of the suite.");
            pick.SelectionChanged += (_, _) => { if (pick.SelectedIndex >= 0) { suite.Workbook = suite.Workbooks[pick.SelectedIndex]; ShowSummary(); } };
            now = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Text(suite.Name + "\\", dim: true), pick } };
        }
        var same = suite.NewName == suite.Name && newFile == file;
        var after = Text(same ? "no change" : $"{suite.NewName}\\{newFile}", dim: same);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,28,*") };
        var arrow = Text("→", dim: true); arrow.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetColumn(now, 1); Grid.SetColumn(arrow, 2); Grid.SetColumn(after, 3);
        grid.Children.Add(tick); grid.Children.Add(now); grid.Children.Add(arrow); grid.Children.Add(after);
        var line = new StackPanel { Children = { grid } };
        foreach (var (text, warn) in new[] { (suite.Blocked is null ? null : "Left alone: " + suite.Blocked, true), (suite.Note, true), (suite.Mentions is null ? null : "Names an old folder: " + suite.Mentions, true) })
            if (text is not null) line.Children.Add(new TextBlock { Text = text, FontSize = 11.5, Margin = new Thickness(28, 0, 0, 4), TextWrapping = TextWrapping.Wrap, Foreground = warn ? DashboardStyle.Brush("#FFC46B") : DashboardStyle.Muted });
        return line;
    }

    private void Say(string text, bool problem) { _message.Text = text; _message.Foreground = problem ? DashboardStyle.Red : DashboardStyle.Green; }

    internal async Task ApplyAsync()
    {
        if (_plan is not { } plan) return;
        if (_whyNotNow() is { } why) { Say(why, true); return; }
        _go.IsEnabled = _undo.IsEnabled = false; Say("Tidying up…", false);
        try
        {
            _release();
            var result = await Task.Run(() => SuiteTidy.Apply(plan, _settingsFile, _backupRoot));
            _rootNow = result.RootNow; if (plan.Options.Workbooks) _workbookNameNow = plan.Options.WorkbookName;
            var done = new List<string>();
            if (result.Workbooks > 0) done.Add($"{result.Workbooks} workbook{(result.Workbooks == 1 ? "" : "s")} renamed");
            if (result.Folders > 0) done.Add($"{result.Folders} folder{(result.Folders == 1 ? "" : "s")} renamed");
            if (result.Root) done.Add($"the suites are now in {Path.GetFileName(result.RootNow)}");
            if (result.EmptyFolders > 0) done.Add($"{result.EmptyFolders} empty folder{(result.EmptyFolders == 1 ? "" : "s")} deleted");
            Say((done.Count == 0 ? "Nothing was changed." : "Done: " + string.Join(", ", done) + ".") + (result.Skipped.Count > 0 ? "\nLeft alone:\n" + string.Join("\n", result.Skipped) : ""), result.Skipped.Count > 0);
        }
        catch (IOException e) { Say(e.Message, true); }
        finally { _reload(); _undo.IsEnabled = true; }
        _plan = null;
        await RefreshAsync();
    }

    internal async Task UndoAsync()
    {
        if (_whyNotNow() is { } why) { Say(why, true); return; }
        _go.IsEnabled = _undo.IsEnabled = false;
        try
        {
            _release();
            var failed = await Task.Run(() => SuiteTidy.Undo(_settingsFile));
            _rootNow = Directory.Exists(_root) ? _root : _rootNow; _workbookNameNow = null;
            Say(failed.Count == 0 ? "The old names are back." : "Not everything could be put back:\n" + string.Join("\n", failed), failed.Count > 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { Say($"Could not undo: {e.Message}", true); }
        finally { _reload(); _undo.IsEnabled = true; }
        _plan = null;
        await RefreshAsync();
    }
}
