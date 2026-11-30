using Avalonia.Styling;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using LoadTestingTool.Reporting;
using LoadTestingTool.UI.CentralRerun;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>
/// "Re-run from history": pick an earlier run of the testcase (by date and time), the rows (failed ones by default), the steps with old or fresh data
/// for each, and the environments. The run that starts is linked to the one it re-runs.
/// </summary>
public sealed class RerunWindow : Window
{
    private readonly TestcaseItem _testcase;
    private readonly RerunContext _context;
    private readonly ComboBox _runs = new() { MinWidth = 420 };
    private List<RunHistoryRow> _failedOfRun = [];
    private StackPanel _environmentSection = new();
    private readonly ListBox _rows = new() { Height = 300, Background = Brushes.Transparent, SelectionMode = SelectionMode.Single, Tag = "rerun-rows" };   // virtualized: only the lines in view are built
    private readonly TextBlock _count = new() { FontSize = 12, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _failedTile = new(), _tickedTile = new(), _stepsTile = new(), _environmentsTile = new();
    private readonly Button _more = new() { Content = "Load older runs", IsVisible = false, MinHeight = 30, Tag = "rerun-more" };
    private readonly List<RunHistoryRow> _scanned = [];
    private int _filesScanned;
    private List<RowChoice> _choices = [];

    /// <summary>History workbooks read per page; the newest are read first and older ones only on request.</summary>
    public const int PageSize = 40;

    /// <summary>True once the first page of the history has been read (it is read in the background so the window opens at once).</summary>
    public bool IsLoaded { get; private set; }

    private sealed class RowChoice : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
    {
        public RowChoice(RunHistoryRow row, List<RowStep> steps) { Row = row; Steps = steps; Text = $"{row.DataId}   iteration {row.Iteration}{(row.Environment.Length > 0 ? "   " + row.Environment : string.Empty)}   {row.Result}"; }
        public RunHistoryRow Row { get; }
        public string Text { get; }
        private List<RowStep> _steps = [];
        /// <summary>Which steps this row runs and with which data; set from the re-run rules and changeable by hand.</summary>
        public List<RowStep> Steps { get => _steps; set => SetProperty(ref _steps, value); }
        private bool _isChecked;
        public bool IsChecked { get => _isChecked; set => SetProperty(ref _isChecked, value); }
    }
    private readonly StackPanel _environments = new() { Spacing = 2 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.85 };
    private readonly Button _run = new() { Content = "Re-run", Classes = { "primary" }, MinHeight = 34, MinWidth = 96 };
    private IReadOnlyList<RunHistoryRow> _history = [];
    private readonly List<CheckBox> _environmentBoxes = [];

    /// <summary>What the dialog chose, or null when it was cancelled.</summary>
    public IReadOnlyList<(RunRequest Request, string Label)>? Results { get; private set; }

    public RerunWindow(TestcaseItem testcase, RerunContext context)
    {
        _testcase = testcase; _context = context;
        Title = $"Re-run from history — {testcase.Name}";
        Width = 760; Height = 700; MinWidth = 560; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Palette.Brush("#0B1626");

        var cancel = new Button { Content = "Cancel", MinHeight = 34 };
        cancel.Click += (_, _) => Close();
        _run.Click += (_, _) => Accept();
        _runs.SelectionChanged += (_, _) => ShowRows();

        Section("Earlier run", out var runsPanel, _runs, _more);
        _runs.MinHeight = 32;
        var all = new Button { Content = "Tick all", MinHeight = 28, Tag = "rerun-all" };
        var none = new Button { Content = "Tick none", MinHeight = 28, Tag = "rerun-none" };
        all.Click += (_, _) => SetAll(true);
        none.Click += (_, _) => SetAll(false);
        _more.Click += async (_, _) => { _more.IsEnabled = false; _status.Text = "Reading older history…"; await LoadPageAsync(); };
        // the list takes the room the window has (about ten lines at the opening size) instead of a fixed four lines, and its lines are compact
        Styles.Add(new Style(x => x.OfType<ListBoxItem>().Class("rerun-line")) { Setters = { new Setter(ListBoxItem.PaddingProperty, new Thickness(0)), new Setter(ListBoxItem.MarginProperty, new Thickness(0, 0, 0, CardGap)), new Setter(ListBoxItem.MinHeightProperty, 20d), new Setter(ListBoxItem.BackgroundProperty, Brushes.Transparent) } });
        Styles.Add(new Style(x => x.OfType<ListBoxItem>().Class("rerun-line").Class(":selected").Template().OfType<ContentPresenter>()) { Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent) } });
        Styles.Add(new Style(x => x.OfType<ListBoxItem>().Class("rerun-line").Class(":pointerover").Template().OfType<ContentPresenter>()) { Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent) } });
        _rows.ContainerPrepared += (_, e) => { if (e.Container is ListBoxItem item) item.Classes.Add("rerun-line"); };
        SizeChanged += (_, _) => FitRows();
        FitRows();
        _rows.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<RowChoice>((choice, _) => choice is null ? new Border() : Card(choice));
        var byRules = new Button { Content = "Steps by the rules", MinHeight = 28, Tag = "rerun-by-rules" };
        var rules = new Button { Content = "Re-run rules…", MinHeight = 28, Tag = "rerun-rules" };
        byRules.Click += (_, _) => { var current = RerunRules.Current; foreach (var c in _choices) c.Steps = DefaultSteps(c.Row, current); };
        rules.Click += (_, _) => new RerunRulesWindow().Show(this);
        ToolTip.SetTip(byRules, "Set every row's steps again from the Re-run rules.");
        Section("Failed rows", out var rowsPanel, Note("Each row has its own steps. A step cycles when clicked: not run → old data → fresh data. ✕ marks the step that failed. Old data = the values (random numbers, GUIDs, dates, extracted responses) that run used; fresh = made new."),
            new WrapPanel { Children = { all, none, byRules, rules, _count } }, _rows);
        Section("Environments (untick to hide their failed rows and leave them out)", out var envPanel, _environments);
        _environmentSection = envPanel;
        var tiles = new WrapPanel
        {
            Children =
            {
                Tile("Failed rows", _failedTile, DashboardStyle.Red), Tile("Ticked", _tickedTile, DashboardStyle.Blue),
                Tile("Steps to run", _stepsTile, null), Tile("Environments", _environmentsTile, null)
            }
        };
        Content = new Grid
        {
            Margin = new Thickness(18), RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"),
            Children =
            {
                Place(new StackPanel { Spacing = 6, Children = { DashboardStyle.Text($"Re-run {testcase.Name}", 20, true), Note("Pick an earlier run of this testcase. The new run is saved in history as a re-run of it; nothing is overwritten."), tiles } }, 0),
                Place(new ScrollViewer { Content = new StackPanel { Spacing = 14, Children = { runsPanel, envPanel, rowsPanel } } }, 1),
                Place(_status, 2),
                Place(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _run, cancel } }, 3)
            }
        };
        Load();
    }

    private static T Place<T>(T control, int row) where T : Control { Grid.SetRow(control, row); control.Margin = new Thickness(0, 0, 0, 10); return control; }

    private static void Section(string title, out StackPanel panel, params Control[] children)
    {
        panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(DashboardStyle.Section(title));
        foreach (var child in children) panel.Children.Add(child);
    }

    private static TextBlock Note(string text) { var note = DashboardStyle.Text(text, 12, false, DashboardStyle.Muted); note.TextWrapping = TextWrapping.Wrap; return note; }

    /// <summary>A small figure tile whose value is updated through <paramref name="value"/>.</summary>
    private static Border Tile(string label, TextBlock value, IBrush? color)
    {
        value.FontSize = 20; value.FontWeight = FontWeight.SemiBold; value.Foreground = color ?? DashboardStyle.Brush("#E3EDF9"); value.Text = "0";
        var caption = DashboardStyle.Text(label, 10, false, DashboardStyle.Muted);
        return new Border
        {
            Background = DashboardStyle.Panel, BorderBrush = color is SolidColorBrush solid ? new SolidColorBrush(solid.Color, 0.45) : DashboardStyle.Line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8), Width = 120, Margin = new Thickness(0, 0, 8, 8), Child = new StackPanel { Spacing = 2, Children = { caption, value } }
        };
    }

    /// <summary>One failed row as a card: the tick, the result, the data id, the iteration and the environment. Unticked rows are dimmed.</summary>
    private Control Card(RowChoice choice)
    {
        var row = choice.Row;
        var tick = new CheckBox { IsChecked = choice.IsChecked, VerticalAlignment = VerticalAlignment.Center, MinWidth = 0, Tag = "row:" + row.DataId };
        tick.IsCheckedChanged += (_, _) => { if (tick.IsChecked != choice.IsChecked) choice.IsChecked = tick.IsChecked == true; };
        var isError = row.Result.Contains("ERROR", StringComparison.OrdinalIgnoreCase);
        var colors = isError ? ("#FFB36B", "#4A3220") : ("#FF7588", "#432333");
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children =
        {
            new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2), Background = DashboardStyle.Brush(colors.Item2), VerticalAlignment = VerticalAlignment.Center, Child = DashboardStyle.Text(row.Result.ToUpperInvariant(), 10, true, DashboardStyle.Brush(colors.Item1)) },
            DashboardStyle.Text(row.DataId, 13, true, DashboardStyle.Brush("#72B7FF")),
            DashboardStyle.Text($"iteration {row.Iteration}", 11, false, DashboardStyle.Muted)
        } };
        if (row.Environment.Length > 0)
            line.Children.Add(new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2), Background = DashboardStyle.Brush("#17283B"), VerticalAlignment = VerticalAlignment.Center, Child = DashboardStyle.Text(row.Environment, 11, false, DashboardStyle.Muted) });
        var chips = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        void PaintChips()
        {
            chips.Children.Clear();
            foreach (var step in choice.Steps)
            {
                var failed = row.FailedSteps?.Contains(step.Name) == true;
                var text = step.Run ? (step.OldData ? "old data" : "fresh data") : "not run";
                var chip = new Button
                {
                    Content = (failed ? "✕ " : string.Empty) + step.Name + " · " + text, FontSize = 11, MinHeight = 24, Padding = new Thickness(8, 1), Margin = new Thickness(0, 0, 6, 4),
                    CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Tag = $"step:{row.DataId}:{step.Name}",
                    Background = step.Run ? DashboardStyle.Brush(step.OldData ? "#193B61" : "#1B4A3A") : DashboardStyle.Brush("#142235"),
                    BorderBrush = failed ? DashboardStyle.Brush("#8A3B4B") : step.Run ? DashboardStyle.Brush("#3A6EA8") : DashboardStyle.Line,
                    Opacity = step.Run ? 1 : 0.65
                };
                var name = step.Name;
                chip.Click += (_, _) => choice.Steps = [.. choice.Steps.Select(x => !x.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ? x : !x.Run ? x with { Run = true, OldData = true } : x.OldData ? x with { OldData = false } : x with { Run = false, OldData = false })];
                ToolTip.SetTip(chip, "Click to change: not run → old data → fresh data.");
                chips.Children.Add(chip);
            }
        }
        PaintChips();
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        grid.Children.Add(tick); Grid.SetColumn(line, 1); grid.Children.Add(line);
        Grid.SetRow(chips, 1); Grid.SetColumn(chips, 1); grid.Children.Add(chips);
        var card = DashboardStyle.Card(grid, new Thickness(12, 6));
        void Paint() { card.Opacity = choice.IsChecked ? 1 : 0.55; card.BorderBrush = choice.IsChecked ? DashboardStyle.Brush("#3A5F8A") : DashboardStyle.Line; if (tick.IsChecked != choice.IsChecked) tick.IsChecked = choice.IsChecked; }
        System.ComponentModel.PropertyChangedEventHandler follow = (_, e) => { if (e.PropertyName == nameof(RowChoice.IsChecked)) Paint(); else if (e.PropertyName == nameof(RowChoice.Steps)) PaintChips(); };
        card.AttachedToVisualTree += (_, _) => { choice.PropertyChanged -= follow; choice.PropertyChanged += follow; Paint(); };
        card.DetachedFromVisualTree += (_, _) => choice.PropertyChanged -= follow;
        Paint();
        return card;
    }

    private const double CardGap = 6;

    private async void Load()
    {
        _run.IsEnabled = false;
        _status.Text = "Reading the history…";
        await LoadPageAsync();
        IsLoaded = true;
    }

    /// <summary>Reads the next page of history workbooks off the UI thread and refreshes the run list.</summary>
    private async Task LoadPageAsync()
    {
        var store = HistoryStores.Reader(_context.HistoryFolder, _context.Storage); var skip = _filesScanned;
        var (rows, files) = await Task.Run(() => store.ScanPage(skip, PageSize));
        _filesScanned += files;
        _scanned.AddRange(rows);
        _history = _scanned.Where(r => r.TestcaseIndex == _testcase.Index).ToList();
        _more.IsVisible = files >= PageSize;
        _more.IsEnabled = true;
        var keep = SelectedRunId;
        var runs = RunHistoryIndex.Runs(_history);
        _runs.ItemsSource = runs.Select(r => new ComboBoxItem
        {
            Tag = r.RunId, FontFamily = new FontFamily("Consolas"),
            Content = $"{r.StartedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}  {r.Rows} rows, {r.Failed} failed{(r.RerunOf is null ? string.Empty : "  (re-run)")}"
        }).ToList();
        if (runs.Count == 0)
        {
            _status.Text = _more.IsVisible
                ? $"No run of this testcase in the {_filesScanned} newest history files. Use \"Load older runs\" to look further back."
                : "No earlier run of this testcase was found in the history. Run it first (history must be on), then come back.";
            _run.IsEnabled = false;
            return;
        }
        _run.IsEnabled = true;
        // keep the run picked before; else the newest run that has failed rows, else the newest run
        var index = keep is null ? -1 : runs.ToList().FindIndex(r => r.RunId == keep);
        if (index < 0) index = runs.ToList().FindIndex(r => r.Failed > 0);
        _runs.SelectedIndex = index >= 0 ? index : 0;
        if (_more.IsVisible) _status.Text = $"Showing runs from the {_filesScanned} newest history files; \"Load older runs\" reads {PageSize} more.";
    }

    private List<RowStep> DefaultSteps(RunHistoryRow row, RerunRules rules)
    {
        var pair = new FailedPair(string.Empty, row.TestcaseIndex, row.Testcase, row.DataId, row.Environment ?? string.Empty, "FAIL", string.Empty, [], row.FailedSteps?.ToList() ?? [], row.RunId);
        return RowStepDefaults.For(pair, _testcase.StepNodes.Select(n => n.Name).ToList(), rules);
    }

    private string? SelectedRunId => (_runs.SelectedItem as ComboBoxItem)?.Tag as string;

    /// <summary>The run changed: its failed rows are the candidates, and its environments become the filter at the top.</summary>
    private void ShowRows()
    {
        _failedOfRun = SelectedRunId is { } runId ? RerunPlanner.RowsOf(_history, runId, _testcase.Index).Where(r => r.Failed).ToList() : [];
        _environments.Children.Clear();
        _environmentBoxes.Clear();
        var names = _failedOfRun.Select(r => r.Environment).Where(e => !string.IsNullOrEmpty(e)).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(e => { var i = _context.Environments.ToList().FindIndex(x => x.Equals(e, StringComparison.OrdinalIgnoreCase)); return i < 0 ? int.MaxValue : i; }).ThenBy(e => e).ToList();
        foreach (var name in names)
        {
            var box = new CheckBox { Content = name, IsChecked = true, Tag = "rerun-env" };
            box.IsCheckedChanged += (_, _) => ApplyEnvironmentFilter();
            _environmentBoxes.Add(box);
            _environments.Children.Add(box);
        }
        _environmentSection.IsVisible = names.Count > 0;
        ApplyEnvironmentFilter();
    }

    /// <summary>Only failed rows of the ticked environments are listed (and so only they run again).</summary>
    private void ApplyEnvironmentFilter()
    {
        var hidden = _environmentBoxes.Where(b => b.IsChecked != true).Select(b => b.Content?.ToString() ?? string.Empty).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _choices = [];
        var rules = RerunRules.Current;
        foreach (var row in _failedOfRun.Where(r => !hidden.Contains(r.Environment)))
        {
            var choice = new RowChoice(row, DefaultSteps(row, rules)) { IsChecked = true };
            choice.PropertyChanged += (_, _) => UpdateCount();
            _choices.Add(choice);
        }
        _status.Text = SelectedRunId is null ? string.Empty
            : _failedOfRun.Count == 0 ? "This run has no failed rows."
            : "Each ticked row runs again only in the environment where it failed.";
        _rows.ItemsSource = _choices;
        FitRows();
        UpdateCount();
    }

    private double LineHeight => 56 + 28 * Math.Max(1, Math.Ceiling(_testcase.StepNodes.Sum(n => n.Name.Length + 18) * 6.5 / 560));   // a card, its wrapped step chips and the gap between cards
    /// <summary>Up to 400 rows are all shown at once (the window scrolls, not the list); a run with more keeps a list that scrolls and builds only the lines in view.</summary>
    private void FitRows() => _rows.Height = _choices.Count is > 0 and <= 400 ? _choices.Count * LineHeight + 4 : Math.Max(220, Height - 400);

    private void SetAll(bool on) { foreach (var choice in _choices) choice.IsChecked = on; }

    private void UpdateCount()
    {
        var ticked = _choices.Count(c => c.IsChecked);
        _count.Text = $"{ticked} of {_choices.Count} ticked";
        _failedTile.Text = _failedOfRun.Count.ToString(); _tickedTile.Text = ticked.ToString();
        _stepsTile.Text = _choices.Where(c => c.IsChecked).SelectMany(c => c.Steps.Where(x => x.Run).Select(x => x.Name)).Distinct(StringComparer.OrdinalIgnoreCase).Count().ToString();
        _environmentsTile.Text = _environmentBoxes.Count(b => b.IsChecked == true).ToString();
    }

    private void Accept()
    {
        if (SelectedRunId is not { } runId) return;
        var rows = _choices.Where(c => c.IsChecked).Select(c => c.Row).ToList();
        if (rows.Count == 0) { _status.Text = "Tick at least one row to re-run."; return; }
        if (!rows.Any()) return;
        var ticked = _choices.Where(c => c.IsChecked).ToList();
        if (ticked.All(c => !c.Steps.Any(x => x.Run))) { _status.Text = "Every ticked row has all its steps set to not run — click a step to run it."; return; }
        var catalog = new List<TestcaseOption> { new(_testcase.Index, _testcase.Name, _testcase.StepNodes.Select(n => new TestStepOption(n.Name, string.Empty, true, [])).ToList()) };
        var pairs = ticked.Select(c => (new FailedPair(string.Empty, c.Row.TestcaseIndex, c.Row.Testcase, c.Row.DataId, c.Row.Environment ?? string.Empty, "FAIL", string.Empty, [], c.Row.FailedSteps?.ToList() ?? [], runId), (IReadOnlyList<RowStep>)c.Steps)).ToList();
        var requests = CentralRerunPlanner.PlanRows(pairs, catalog).Select(r => r with { RerunOf = runId }).ToList();
        var dataIds = rows.Select(r => r.DataId).Distinct().Count();
        var label = $"a re-run of {_testcase.Name} ({dataIds} data row{(dataIds == 1 ? "" : "s")})";
        Results = [.. requests.Select((r, i) => (r, requests.Count > 1 ? $"{label}, group 1 of {requests.Count}" : label))];
        Close();
    }
}
