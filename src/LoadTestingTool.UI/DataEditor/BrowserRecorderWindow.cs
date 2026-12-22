using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LoadTestingTool.Execution;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>
/// Records a Browser step: opens a browser, lists every click, typing, tick and choice as an action you can edit (a typed value can come from a request column), add checks to,
/// reorder or delete, and writes the Playwright C# for the step. Nothing is run here except the browser you click in.
/// </summary>
/// <summary>What the recorder needs from the workbook to let an assert be judged by a response column: the step, its columns, a way to add one, and the cell wizard.</summary>
public sealed class RecorderWorkbook
{
    public required string Step { get; init; }
    public required Func<IReadOnlyList<string>> ResponsePaths { get; init; }
    /// <summary>(verb, path, expected value) → true when the column was added.</summary>
    public required Func<string, string, string, bool> EnsureColumn { get; init; }
    /// <summary>Like <see cref="EnsureColumn"/>, and the expected value goes into every data row of the testcase that has an empty cell there (null: only the first row).</summary>
    public Func<string, string, string, bool>? EnsureColumnEveryRow { get; init; }
    /// <summary>(anchor, path): opens the cell wizard on that column's first data row.</summary>
    public required Action<Control, string> OpenWizard { get; init; }
    /// <summary>The request columns an input or an assert value can be taken from (the step's own and the shared ones), without the step prefix.</summary>
    public Func<IReadOnlyList<string>>? RequestColumns { get; init; }
    /// <summary>(name, recorded value) → true when the request column was added; the value goes into the first data row when its cell is empty.</summary>
    public Func<string, string, bool>? EnsureRequestColumn { get; init; }
}

/// <summary>One step of a recording that was cut with ✂: its name (empty for the first), its script and the actions in it.</summary>
public sealed record RecordedPart(string Name, string Code, IReadOnlyList<RecordedAction> Actions);

public sealed class BrowserRecorderWindow : Window
{
    private readonly List<RecordedAction> _actions = [];
    private readonly StackPanel _list = new() { Spacing = 4, Tag = "rec-list" };
    private readonly TextBox _code = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinHeight = 120, FontFamily = new FontFamily("Cascadia Mono,Consolas,monospace"), FontSize = 12, Tag = "rec-code" };
    private readonly TextBox _url = new() { Watermark = "https://…  the page to start from", MinHeight = 32, Tag = "rec-url" };
    private readonly ComboBox _browser = new() { ItemsSource = Choices, SelectedIndex = 0, MinWidth = 120, MinHeight = 32, Tag = "rec-browser" };
    private readonly TextBlock _status = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Palette.Brush("#8EA4BC"), Tag = "rec-status" };
    private readonly Button _start = new() { Content = "● Start recording", Classes = { "primary" }, MinHeight = 34, Tag = "rec-start" };
    private readonly Button _stop = new() { Content = "■ Stop", MinHeight = 34, IsEnabled = false, Tag = "rec-stop" };
    private BrowserRecorder? _recorder;

    // the actions before the point recording goes on are replayed first: it stops where one does not work, so its way of finding the element can be changed
    private readonly Button _stopReplay = new() { Content = "⏸ Stop replay", MinHeight = 30, IsVisible = false, Tag = "rec-stop-replay" };
    private readonly Button _retry = new() { Content = "↻ Retry this action", MinHeight = 30, IsVisible = false, Tag = "rec-retry" };
    private readonly Button _next = new() { Content = "Next ▶", MinHeight = 30, IsVisible = false, Tag = "rec-next" };
    private readonly Button _snapshot = new() { Content = "📷 Snapshot", MinHeight = 30, Tag = "rec-snapshot" };
    private readonly CheckBox _stepByStep = new() { Content = "Step by step (stop before each action, press Next)", Tag = "rec-stepbystep", FontSize = 12 };
    private bool _paused;
    /// <summary>Where snapshots go (a Logs folder is made under it).</summary>
    public string SnapshotRoot { get; set; } = Path.Combine(Path.GetTempPath(), "TsTesttool");
    private readonly Button _skip = new() { Content = "Skip it", MinHeight = 30, IsVisible = false, Tag = "rec-skip" };
    /// <summary>The pause between the actions when the recorded ones are replayed (the step's "Pause between actions" when it has one).</summary>
    public int ReplayPauseMs { get; set; } = 300;

    /// <summary>The step's "Retry a failed action", shown in the Retry boxes of actions that have none of their own.</summary>
    public int RetryActions { get; set; }
    private int _replayCount;
    private int? _stoppedAt;
    private string _stoppedWhy = string.Empty;

    /// <summary>The Playwright browsers, and the Chrome or Edge already installed on the computer (less likely to be treated as a robot).</summary>
    public static readonly string[] Choices = ["default", "msedge", "chrome", "chromium", "firefox", "webkit"];

    /// <summary>The choice in the box, e.g. "msedge".</summary>
    public string Choice => _browser.SelectedItem as string ?? "default";

    /// <summary>The script as it stands.</summary>
    public string Code => BrowserCode.Generate(_actions, ChecksAsRows);

    /// <summary>The recording cut into steps at its split markers (✂): the first part is the step the recorder was opened for, the others become new Browser steps after it, each carrying on in the browser the one before left. Empty parts are left out.</summary>
    public IReadOnlyList<RecordedPart> Parts
    {
        get
        {
            var parts = BrowserCode.Parts(_actions);
            var result = new List<RecordedPart>();
            for (var i = 0; i < parts.Count; i++)
            {
                if (i > 0 && parts[i].Actions.Count == 0) continue;
                result.Add(new RecordedPart(parts[i].Name, BrowserCode.GeneratePart(parts[i].Actions, ChecksAsRows, result.Count > 0), parts[i].Actions));
            }
            return result;
        }
    }

    /// <summary>"Put the expected value in every data row" is ticked: the columns of the later parts are filled the same way.</summary>
    public bool FillEveryRow => _fillEveryRow.IsChecked == true;

    private string NextPartName()
    {
        var taken = new HashSet<string>(_actions.Where(a => a.Kind == "split").Select(a => a.Value), StringComparer.OrdinalIgnoreCase);
        var baseName = _workbook?.Step is { Length: > 0 } step ? step : "Browser";
        for (var n = 2; ; n++) if (!taken.Contains(baseName + n)) return baseName + n;
    }

    /// <summary>Makes the actions after <paramref name="index"/> a step of their own.</summary>
    public void SplitAfter(int index)
    {
        if (index < 0 || index >= _actions.Count - 1 || _actions[index].Kind == "split" || _actions[index + 1].Kind == "split") return;
        _selected.Clear();
        _actions.Insert(index + 1, new RecordedAction("split", Value: NextPartName()));
        if (_insertAt is { } at && at > index) _insertAt = at + 1;
        Render();
    }

    /// <summary>Recorded asserts report a pass/fail row in the response and let the script go on (else a failed assert stops the step).</summary>
    public bool ChecksAsRows { get; set; } = true;
    public IReadOnlyList<RecordedAction> Actions => _actions;
    public string? Result { get; private set; }

    public BrowserRecorderWindow(string? startUrl = null, string browser = "default", string? channel = null, string? existingCode = null)
    {
        if (!string.IsNullOrWhiteSpace(existingCode)) _actions.AddRange(BrowserCode.ParseScript(existingCode));
        Title = existingCode is null ? "Record a Browser step" : "Edit a recorded Browser step"; Width = 940; Height = 720; MinWidth = 700; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Palette.Brush("#0B1626");
        _url.Text = startUrl ?? string.Empty;
        var wanted = string.IsNullOrWhiteSpace(channel) ? browser : channel;
        _browser.SelectedItem = Choices.FirstOrDefault(b => b.Equals(wanted, StringComparison.OrdinalIgnoreCase)) ?? "default";

        _start.Click += async (_, _) => await StartAsync();
        _stop.Click += async (_, _) => await StopAsync();
        var install = new Button { Content = "Install browser…", MinHeight = 34, Tag = "rec-install" };
        ToolTip.SetTip(install, "Download the chosen browser for Playwright (once per computer, about 150 MB)");
        install.Click += async (_, _) => await InstallAsync(install);

        var checkKind = new ComboBox { ItemsSource = new[] { "Page shows text", "Address contains", "Title contains", "Wait: address contains", "Wait: network quiet (seconds)", "Pause (milliseconds)", "Check: network quiet within (milliseconds)" }, SelectedIndex = 0, MinHeight = 30, MinWidth = 160, Tag = "rec-check-kind" };
        var checkValue = new TextBox { Watermark = "text to look for", MinHeight = 30, MinWidth = 260, Tag = "rec-check-value" };
        var addCheck = new Button { Content = "＋ Add", MinHeight = 30, Tag = "rec-add-check" };
        checkKind.SelectionChanged += (_, _) => checkValue.Watermark = checkKind.SelectedIndex switch { 4 => "seconds, at most (default 5)", 6 => "milliseconds allowed (default 3000)", 5 => "milliseconds (default 1000)", 3 => "part of the address", _ => "text to look for" };
        addCheck.Click += (_, _) =>
        {
            var value = (checkValue.Text ?? string.Empty).Trim();
            if (value.Length == 0 && checkKind.SelectedIndex < 4) return;
            if (value.Length == 0) value = checkKind.SelectedIndex switch { 4 => "5", 6 => "3000", _ => "1000" };
            AddAction(new RecordedAction(checkKind.SelectedIndex switch { 1 => "seeurl", 2 => "seetitle", 3 => "waiturl", 4 => "waitidle", 5 => "pause", 6 => "withinidle", _ => "seetext" }, null, value));
            checkValue.Text = string.Empty;
        };
        var use = new Button { Content = "Use this script", Classes = { "primary" }, MinHeight = 34, MinWidth = 130, Tag = "rec-use" };
        var cancel = new Button { Content = "Cancel", MinHeight = 34, Tag = "rec-cancel", IsCancel = true };
        use.Click += async (_, _) => { await StopAsync(); if (_actions.Count == 0) { _status.Text = "Nothing is recorded yet."; return; } Result = BrowserCode.GeneratePart(BrowserCode.Parts(_actions)[0].Actions, ChecksAsRows, false); Close(Result); };
        cancel.Click += async (_, _) => { await StopAsync(); Close((string?)null); };
        Closing += (_, _) => { _ = StopAsync(); };

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto") };
        _url.Margin = new Thickness(0, 0, 8, 0); _browser.Margin = new Thickness(0, 0, 8, 0); _start.Margin = new Thickness(0, 0, 8, 0);
        top.Children.Add(_url); Grid.SetColumn(_browser, 1); top.Children.Add(_browser); Grid.SetColumn(_start, 2); top.Children.Add(_start); Grid.SetColumn(_stop, 3); top.Children.Add(_stop);

        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = "Record a Browser step", FontSize = 18, FontWeight = FontWeight.SemiBold, Foreground = Palette.Brush("#E3EDF9") });
        panel.Children.Add(Note("Enter the address, press Start recording and use the page that opens: every click, typed text, tick and choice appears below as an action. The bar at the top of the recorded page adds checks: Assert (click an element and choose a check such as its value, text, ticked or enabled), Pick locator (copies the locator here) and Page (address and title). A password is never written into the script: it is read from a request column named password. Put a column name next to a typed value to make the step data-driven. To check something on the page, select its text in the browser and press Alt+A. Press Stop (or close the browser) when you are done."));
        panel.Children.Add(top);
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _stopReplay, _next, _retry, _skip, _snapshot } });
        panel.Children.Add(_stepByStep);
        _stepByStep.IsCheckedChanged += (_, _) => { if (_recorder is not null) _recorder.StepByStep = _stepByStep.IsChecked == true; };
        _next.Click += async (_, _) => await ContinueReplayAsync(_stoppedAt ?? 0);
        _snapshot.Click += async (_, _) => await TakeSnapshotAsync();
        _stopReplay.Click += (_, _) => { _recorder?.StopReplay(); _status.Text = "Stopping…"; };
        _retry.Click += async (_, _) => await ContinueReplayAsync(_stoppedAt ?? 0);
        _skip.Click += async (_, _) => await ContinueReplayAsync((_stoppedAt ?? 0) + 1);
        panel.Children.Add(_status);
        panel.Children.Add(_advice);
        ToolTip.SetTip(_pickChoice, "Other ways to find the picked element: choose one to copy its code");
        _pickChoice.SelectionChanged += async (_, _) =>
        {
            if (_pickLoading || _picked?.Choices is not { } choices || _picked.Locator is null || _pickChoice.SelectedIndex < 0 || _pickChoice.SelectedIndex >= choices.Count) return;
            await CopyLocatorAsync(_picked.WithChoice(choices[_pickChoice.SelectedIndex]).Locator);
        };
        panel.Children.Add(_pickChoice);
        panel.Children.Add(Label("Actions"));
        _filterText.TextChanged += (_, _) => Render();
        _filterKind.SelectionChanged += (_, _) => Render();
        ToolTip.SetTip(_filterText, "Shows only the actions that contain every term; separate terms with & (e.g.  login & password). Looks in the action text, name, value and column.");
        ToolTip.SetTip(_filterKind, "Show only the actions that have an input or an assert value, only inputs, only asserts, or by whether a column supplies the value");
        _selectShown.Click += (_, _) => SelectShown();
        _selectNone.Click += (_, _) => ClearSelection();
        _deleteSelected.Click += (_, _) => DeleteSelected();
        ToolTip.SetTip(_selectShown, "Tick every action the filter shows");
        panel.Children.Add(new WrapPanel { Children = { _filterText, _filterKind, _selectShown, _selectNone, _deleteSelected, _filterInfo } });
        panel.Children.Add(new Border { BorderBrush = Palette.Brush("#22364F"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(8), MinHeight = 120, Child = _list });
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { checkKind, checkValue, addCheck } });
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _columnLimitLabel, _columnLimit, new TextBlock { Text = "fields (more: the values stay in the script)", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, FontSize = 12, Foreground = Palette.Brush("#8EA4BC") }, _fillEveryRow } });
        panel.Children.Add(_pageColumns);
        ToolTip.SetTip(_pageColumns, "\"The page shows\", \"The address contains\" and \"The title contains\" write their expected text into a response column of the step (header contains…, the page text, address or title is read into it), where the cell wizard, {or}, <from …> and per-row values work. Untick to keep them in the script.");
        ToolTip.SetTip(_fillEveryRow, "A new response column gets the recorded value in the first data row only; tick this to put it in every data row (rows that already have a value keep it)");
        panel.Children.Add(Label("The script"));
        panel.Children.Add(_code);
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { install, cancel, use } });
        Content = new ScrollViewer { Content = panel };
        Render();
    }

    private static TextBlock Label(string text) => new() { Text = text, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Palette.Brush("#8EA4BC") };
    private static TextBlock Note(string text) => new() { Text = text, FontSize = 12, Foreground = Palette.Brush("#8EA4BC"), TextWrapping = TextWrapping.Wrap };

    /// <summary>Adds an action to the end (used by the recorder and by tests).</summary>
    public void AddAction(RecordedAction action)
    {
        // a check of the page itself: its expected text lives in a column of the response sheet right away
        if (_workbook is not null && _pageColumns.IsChecked == true && action.Output.Length == 0 && action.Batch == 0 && action.Kind is "seetext" or "seeurl" or "seetitle" && BrowserCode.ColumnVerb(action.Kind) is { } pageVerb)
        {
            var path = UniquePath(action.Kind switch { "seeurl" => "address", "seetitle" => "title", _ => "page text" });
            Ensure(pageVerb, path, BrowserCode.ExpectedFor(action));
            action = action with { Output = path };
        }
        // recording goes on after the action the person chose (else at the end)
        if (_insertAt is { } at && at <= _actions.Count) { _actions.Insert(at, action); _insertAt = at + 1; } else _actions.Add(action);
        _selected.Clear();
        Render();
    }

    private int? _insertAt;

    private RecorderWorkbook? _workbook;
    private readonly CheckBox _pageColumns = new() { Content = "Page checks (text, address, title) get a response column", Tag = "rec-page-columns", IsChecked = true, IsVisible = false, FontSize = 12 };
    private readonly CheckBox _fillEveryRow = new() { Content = "Put the expected value in every data row", Tag = "rec-fill-all", IsVisible = false, FontSize = 12 };

    private bool Ensure(string verb, string path, string expected)
    {
        var added = (_fillEveryRow.IsChecked == true && _workbook?.EnsureColumnEveryRow is { } every ? every : _workbook!.EnsureColumn)(verb, path, expected);
        if (added) _createdColumns.Add(path);
        return added;
    }

    /// <summary>The response columns this recording added to the sheet (not the ones that were there before): when their action ends up in a step of its own, the column moves with it.</summary>
    private readonly HashSet<string> _createdColumns = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyCollection<string> CreatedColumns => _createdColumns;

    private readonly TextBox _columnLimit = new() { Text = "15", Width = 60, MinHeight = 28, Tag = "rec-columns-limit", IsVisible = false };

    /// <summary>The workbook the step belongs to (null in tests and when the recorder is opened without one): then a value assert can be judged by a response column.</summary>
    public RecorderWorkbook? Workbook { get => _workbook; set { _workbook = value; _columnLimit.IsVisible = value is not null; _columnLimitLabel.IsVisible = value is not null; _fillEveryRow.IsVisible = value?.EnsureColumnEveryRow is not null; _pageColumns.IsVisible = value is not null; Render(); } }
    private readonly TextBlock _columnLimitLabel = new() { Text = "Form fields get a response column each up to", IsVisible = false, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, FontSize = 12, Foreground = Palette.Brush("#8EA4BC") };

    /// <summary>How many fields "Assert all fields of this form" may turn into response columns of their own; above it the values stay in the script.</summary>
    public int NewColumnLimit => int.TryParse(_columnLimit.Text, out var n) && n >= 0 ? n : 15;

    private static string Sanitize(string wanted)
    {
        var text = System.Text.RegularExpressions.Regex.Replace(wanted ?? string.Empty, @"[.{}<>|]+", " ").Trim();
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");
        return text.Length == 0 ? "value" : text;
    }

    /// <summary>A column name that no column of the step and no other action here uses yet.</summary>
    private string UniquePath(string wanted)
    {
        var baseName = Sanitize(wanted);
        var taken = new HashSet<string>(_workbook?.ResponsePaths() ?? [], StringComparer.OrdinalIgnoreCase);
        foreach (var a in _actions) if (a.Output.Length > 0) taken.Add(a.Output);
        var name = baseName;
        for (var n = 2; taken.Contains(name); n++) name = $"{baseName} {n}";
        return name;
    }

    // ---- selecting several actions, filters ------------------------------------------------------------------------------------------------------------------

    /// <summary>The numbers (0-based) of the actions ticked for "Delete selected"; cleared whenever the list changes shape.</summary>
    private readonly HashSet<int> _selected = [];
    private readonly TextBox _filterText = new() { Watermark = "Filter actions: text & text …  (& = and)", MinHeight = 28, MinWidth = 260, Tag = "rec-filter" };
    private readonly ComboBox _filterKind = new() { ItemsSource = new[] { "All actions", "With an input or assert value", "Inputs only", "Asserts only", "Bound to a column", "Not bound to a column" }, SelectedIndex = 0, MinHeight = 28, Tag = "rec-filter-kind" };
    private readonly Button _selectShown = new() { Content = "Select shown", MinHeight = 28, Tag = "rec-select-shown" };
    private readonly Button _selectNone = new() { Content = "Clear selection", MinHeight = 28, Tag = "rec-select-none" };
    private readonly TextBlock _filterInfo = new() { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, FontSize = 12, Foreground = Palette.Brush("#8EA4BC"), Tag = "rec-filter-info" };
    private readonly Button _deleteSelected = new() { Content = "Delete selected", MinHeight = 28, Tag = "rec-delete-selected", IsEnabled = false };

    /// <summary>The action carries a typed or asserted value (recorded text, a request column or a judging response column).</summary>
    private static bool HasValue(RecordedAction a) => RecordedAction.TakesValue(a.Kind) && (a.Value.Length > 0 || a.Column.Length > 0 || a.Output.Length > 0);
    private static bool IsBound(RecordedAction a) => a.Column.Length > 0 || a.Output.Length > 0;

    /// <summary>The words the text filter looks in.</summary>
    private static string Haystack(RecordedAction a) => string.Join(' ', a.Describe(), a.Kind, a.Name, a.Value, a.Column, a.Output, a.Extra);

    /// <summary>Does this action pass the filters? Terms of the text filter are separated by &amp; and must all be found (any case).</summary>
    private bool Shown(RecordedAction a)
    {
        var kind = _filterKind.SelectedIndex;
        if (a.Kind == "split") return kind <= 0 && string.IsNullOrWhiteSpace(_filterText.Text);
        var ok = kind switch
        {
            1 => HasValue(a),
            2 => HasValue(a) && !BrowserCode.IsCheck(a.Kind),
            3 => HasValue(a) && BrowserCode.IsCheck(a.Kind),
            4 => HasValue(a) && IsBound(a),
            5 => HasValue(a) && !IsBound(a),
            _ => true,
        };
        if (!ok) return false;
        var terms = (_filterText.Text ?? string.Empty).Split('&', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0) return true;
        var text = Haystack(a);
        return terms.All(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The numbers (0-based) of the actions the filters show.</summary>
    public IReadOnlyList<int> ShownActions() => Enumerable.Range(0, _actions.Count).Where(i => Shown(_actions[i])).ToList();

    /// <summary>The actions that are ticked.</summary>
    public IReadOnlyList<int> SelectedActions => _selected.OrderBy(i => i).ToList();

    /// <summary>Ticks every action the filters show (a divider is never ticked).</summary>
    public void SelectShown() { _selected.Clear(); foreach (var i in ShownActions()) if (_actions[i].Kind != "split") _selected.Add(i); Render(); }

    public void ClearSelection() { _selected.Clear(); Render(); }

    /// <summary>Removes every ticked action; returns how many went.</summary>
    public int DeleteSelected()
    {
        var gone = _selected.Where(i => i >= 0 && i < _actions.Count).OrderByDescending(i => i).ToList();
        foreach (var i in gone) { _actions.RemoveAt(i); if (_insertAt is { } ins && i < ins) _insertAt = ins - 1; }
        _selected.Clear();
        Render();
        return gone.Count;
    }

    /// <summary>A request column name nobody uses yet, taken from what the field is called.</summary>
    private string UniqueRequestName(RecordedAction action)
    {
        var wanted = action.Name.Length > 0 ? action.Name : action.Locator is { } l && l.Value.Length > 0 ? l.Value : action.Kind;
        var baseName = Sanitize(wanted);
        var taken = new HashSet<string>(_workbook?.RequestColumns?.Invoke() ?? [], StringComparer.OrdinalIgnoreCase);
        foreach (var a in _actions) if (a.Column.Length > 0) taken.Add(a.Column);
        var name = baseName;
        for (var n = 2; taken.Contains(name); n++) name = $"{baseName} {n}";
        return name;
    }

    /// <summary>Lets the request column <paramref name="name"/> supply this action's value: the column is added to the step when it is not there, with the recorded value in the first data row.</summary>
    private void BindToRequestColumn(int index, string name)
    {
        if (index < 0 || index >= _actions.Count) return;
        name = Sanitize(name);
        var action = _actions[index];
        var recorded = action.Value.Length > 0 ? action.Value : BrowserCode.ExpectedFor(action);
        if (_workbook?.EnsureRequestColumn is { } ensure && ensure(name, recorded)) _createdRequestColumns.Add(name);
        _actions[index] = action with { Column = name };
    }

    /// <summary>Recording from an action: removes the actions that come after the point where new ones are inserted, so the recording continues from there (returns how many went).</summary>
    private int DeleteRestAfterInsertPoint()
    {
        if (_insertAt is not { } from || from >= _actions.Count) return 0;
        var gone = _actions.Count - from;
        _actions.RemoveRange(from, gone);
        _selected.Clear();
        _status.Text = $"Deleted the {gone} action{(gone == 1 ? "" : "s")} after this point; what you record now goes on from here.";
        Render();
        return gone;
    }

    /// <summary>Binds the action to a new request column with the default name (what the field is called); returns the name.</summary>
    public string BindToNewRequestColumn(int index) { var name = UniqueRequestName(_actions[index]); BindToRequestColumn(index, name); Render(); return name; }

    /// <summary>The request columns this recording added to the sheet.</summary>
    private readonly HashSet<string> _createdRequestColumns = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyCollection<string> CreatedRequestColumns => _createdRequestColumns;

    /// <summary>Lets the response column <paramref name="path"/> judge this action: the column is added to the response sheet when it is not there, with the recorded value as the expected value in the first row.</summary>
    private void BindToColumn(int index, string path)
    {
        if (_workbook is null || index < 0 || index >= _actions.Count || BrowserCode.ColumnVerb(_actions[index].Kind) is not { } verb) return;
        path = Sanitize(path);
        Ensure(verb, path, BrowserCode.ExpectedFor(_actions[index]));
        _actions[index] = _actions[index] with { Output = path };
    }
    /// <summary>The action whose column is being chosen from the ones the sheet already has (-1: none).</summary>
    private int _pickExisting = -1;
    private readonly Dictionary<RecordedAction, string> _tried = new(ReferenceEqualityComparer.Instance as IEqualityComparer<RecordedAction> ?? EqualityComparer<RecordedAction>.Default);

    /// <summary>Tries one action on the open page (look only, or do it) and shows what came of it under the action.</summary>
    private async Task TryAsync(RecordedAction action, bool run)
    {
        var answer = _recorder is null ? "Start recording first: the test needs the open browser." : await _recorder.TestAsync(action, run);
        _tried[action] = answer;
        Avalonia.Threading.Dispatcher.UIThread.Post(Render);
    }

    /// <summary>The last test result shown under an action (for tests).</summary>
    public string? TestResultOf(int index) => index >= 0 && index < _actions.Count && _tried.TryGetValue(_actions[index], out var t) ? t : null;

    /// <summary>Makes the next recording go on after this action: the browser first does the actions up to it.</summary>
    public void RecordAfter(int index) { _insertAt = Math.Clamp(index + 1, 0, _actions.Count); _status.Text = $"Recording goes on after action {_insertAt}: press Start recording."; Render(); }

    /// <summary>What the recorder reports. A picked locator is not a step: its code goes to the clipboard.</summary>
    internal async void OnRecorded(RecordedAction action)
    {
        // ✕ in the page's list of what was added: the action goes (a response column made for it stays; it can be deleted in the table)
        if (action.Kind == "remove")
        {
            var at = _actions.FindIndex(a => a.Uid != 0 && a.Uid == action.Uid);
            if (at >= 0) { _selected.Clear(); _actions.RemoveAt(at); if (_insertAt is { } ins && at < ins) _insertAt = ins - 1; Render(); }
            return;
        }
        if (action.Kind != "pick")
        {
            // a field added with "Assert all fields of this form": a response column of its own, as long as the form is not bigger than the limit
            if (action.Batch > 0 && _workbook is not null && action.Batch <= NewColumnLimit && BrowserCode.ColumnVerb(action.Kind) is { } verb)
            {
                var path = UniquePath(action.Label.Length > 0 ? action.Label : action.Kind);
                Ensure(verb, path, BrowserCode.ExpectedFor(action));
                action = action with { Output = path };
            }
            // a pop-up comes while the click that opened it is still running: its answer has to be given before that click when the script runs again
            _selected.Clear();
            if (action.Kind == "dialog" && _actions.Count > 0 && _actions[^1].Kind is "click" or "press" or "check" or "uncheck" && _insertAt is null) { _actions.Insert(_actions.Count - 1, action); Render(); return; }
            AddAction(action);
            return;
        }
        if (_pickFor is { } target && target < _actions.Count) { _pickFor = null; ApplyPick(target, action); return; }
        await CopyLocatorAsync(action.Locator);
        // the other ways to find the picked element: choosing one copies its code instead
        _picked = action;
        _pickChoice.IsVisible = action.Choices is { Count: > 1 };
        if (_pickChoice.IsVisible)
        {
            _pickLoading = true;
            _pickChoice.ItemsSource = action.Choices!.Select(c => c.Text).ToList();
            _pickChoice.SelectedIndex = action.Choices.ToList().FindIndex(c => c.Same(action.Locator));
            _pickLoading = false;
        }
    }

    private async Task CopyLocatorAsync(RecordedLocator? locator)
    {
        var code = locator?.Code ?? string.Empty;
        _status.Text = code.Length == 0 ? "Nothing to copy." : "Locator copied: " + code;
        try { if (GetTopLevel(this)?.Clipboard is { } clipboard && code.Length > 0) await clipboard.SetTextAsync(code); }
        catch (Exception) { }
    }

    private RecordedAction? _picked;
    private bool _pickLoading;
    private readonly ComboBox _pickChoice = new() { IsVisible = false, MinHeight = 30, Tag = "rec-pick-choice" };

    private async Task StartAsync()
    {
        var url = (_url.Text ?? string.Empty).Trim();
        if (url.Length > 0 && !Uri.TryCreate(url, UriKind.Absolute, out _)) { _status.Text = "The address must start with http:// or https://"; return; }
        _start.IsEnabled = false;
        _status.Text = "Opening the browser…";
        try
        {
            _recorder = new BrowserRecorder { ReplayPauseMs = ReplayPauseMs, StepByStep = _stepByStep.IsChecked == true };
            _recorder.PausedChanged += paused => Dispatcher.UIThread.Post(() => { if (_recorder is not null) _status.Text = paused ? "Recording is paused: look around in the browser, nothing is recorded. Press ● Record in its toolbar to go on." : "Recording… use the browser window."; });
            _recorder.Recorded += action => Dispatcher.UIThread.Post(() => OnRecorded(action));
            _recorder.AskFile = several => Dispatcher.UIThread.InvokeAsync<IReadOnlyList<string>?>(async () =>
            {
                Activate();
                var title = several ? "Which files should the page get? (Ctrl+click for several; recorded as one upload)" : "Which file should the page get? (it is recorded as an upload)";
                var files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions { Title = title, AllowMultiple = several });
                return files.Select(Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath).OfType<string>().ToList();
            });
            _recorder.PanelCommand += (command, arg) => Dispatcher.UIThread.Post(async () => await OnPanelCommandAsync(command, arg));
            _recorder.ReplayAt += at => Dispatcher.UIThread.Post(() => { _replayAt = at; PushPanel(); });
            _recorder.Closed += () => Dispatcher.UIThread.Post(() => { _status.Text = "The browser was closed. Press Use this script, or Start recording to add more."; _start.IsEnabled = true; _stop.IsEnabled = false; });
            var (name, channel) = BrowserRecorder.Resolve(Choice);
            // the actions already in the list before the point recording goes on are done first, so the page is where that point leaves it
            _replayCount = _insertAt ?? _actions.Count;
            _stoppedAt = null;
            _replayBusy(true);
            _status.Text = _replayCount > 0 ? "Doing the recorded actions first… press Stop replay to take over." : "Opening the page…";
            Handle(await _recorder.StartAsync(url, name, channel, ReplaySteps()));
        }
        catch (Exception ex)
        {
            _status.Text = BrowserInstaller.Explain(ex.Message);
            _start.IsEnabled = true;
            await StopAsync();
        }
    }

    private IReadOnlyList<ReplayStep> ReplaySteps() => BrowserCode.GenerateMapped(_actions.Take(_replayCount), true).Select(l => new ReplayStep(l.Code, l.Action, l.Action >= 0 && l.Action < _actions.Count ? _actions[l.Action].Wait : null)).ToList();

    private void _replayBusy(bool busy) { _stopReplay.IsVisible = busy; _retry.IsVisible = false; _skip.IsVisible = false; _start.IsEnabled = false; if (busy) _stop.IsEnabled = true; }

    /// <summary>The replay ended: it is done (recording goes on), or it waits at an action that failed or where Stop was pressed.</summary>
    private void Handle(ReplayOutcome outcome)
    {
        _stopReplay.IsVisible = false;
        if (outcome.Finished)
        {
            _stoppedAt = null; _paused = false; _retry.IsVisible = false; _skip.IsVisible = false; _next.IsVisible = false;
            _insertAt ??= _actions.Count;
            _stop.IsEnabled = true;
            _status.Text = _replayCount > 0 ? $"Recording after action {_replayCount}… use the browser window." : "Recording… use the browser window.";
            Render();
            return;
        }
        _stoppedAt = outcome.At;
        _paused = outcome.Paused;
        _stoppedWhy = outcome.Paused ? "Step by step: waiting before this action." : outcome.ByPerson ? "You stopped the replay before this action." : "This action did not work: " + outcome.Error;
        _next.IsVisible = outcome.Paused; _retry.IsVisible = !outcome.Paused; _skip.IsVisible = true; _stop.IsEnabled = true;
        if (outcome.Paused) { _status.Text = $"Waiting before action {outcome.At + 1}. Next does it and waits again; Run all does the rest."; Render(); return; }
        _status.Text = $"Action {outcome.At + 1}: {_stoppedWhy} Choose another way to find its element in the list below (or fix the line), then press Retry. Skip goes on without it.";
        Render();
    }

    internal async Task TakeSnapshotAsync()
    {
        if (_recorder is null) { _status.Text = "Start recording first: a snapshot needs the open browser."; return; }
        var folder = await _recorder.SnapshotAsync(SnapshotRoot, "Recording of " + (_actions.Count > 0 ? _actions[Math.Min(_stoppedAt ?? _actions.Count - 1, _actions.Count - 1)].Describe() : "a new step"));
        _status.Text = folder.Length > 0 ? "Snapshot saved: " + folder : "The snapshot could not be taken.";
    }

    private async Task ContinueReplayAsync(int fromAction)
    {
        if (_recorder is null) return;
        _retry.IsVisible = false; _skip.IsVisible = false; _next.IsVisible = false; _paused = false; _stopReplay.IsVisible = true;
        _stoppedAt = null;
        _status.Text = "Doing the recorded actions…";
        Render();
        try { Handle(await _recorder.ResumeReplayAsync(ReplaySteps(), fromAction)); }
        catch (Exception ex) { _status.Text = BrowserInstaller.Explain(ex.Message); }
    }

    private async Task StopAsync()
    {
        var recorder = _recorder; _recorder = null;
        LoadTestingTool.Execution.LocalAi.RecordedPage? last = null, first = null;
        if (recorder is not null)
        {
            // the last page, read before the browser closes: the checks suggested below come from it
            try { last = await recorder.ReadPageAsync().WaitAsync(TimeSpan.FromSeconds(8)); } catch (TimeoutException) { }
            first = recorder.FirstPage;
            await recorder.DisposeAsync();
            if (_actions.Count > 0) _ = ShowAdviceAsync(last, first);
        }
        _start.IsEnabled = true; _stop.IsEnabled = false; _stopReplay.IsVisible = false; _retry.IsVisible = false; _skip.IsVisible = false; _next.IsVisible = false; _paused = false; _stoppedAt = null;
        if (recorder is not null && _status.Text?.StartsWith("Recording") == true) _status.Text = "Stopped. Edit the actions if needed, then press Use this script.";
    }

    private readonly StackPanel _advice = new() { Spacing = 4, Tag = "rec-advice", IsVisible = false };
    private int _adviceRound;

    /// <summary>
    /// After a recording: checks the last page suggests (a confirmation or status line, its title and address; with the language model on it chooses the lines)
    /// and sturdier locators for elements found by their place or a made-up id. Each has Use; nothing changes without it.
    /// </summary>
    internal async Task ShowAdviceAsync(LoadTestingTool.Execution.LocalAi.RecordedPage? last, LoadTestingTool.Execution.LocalAi.RecordedPage? first)
    {
        var round = ++_adviceRound;
        var locators = LoadTestingTool.Execution.LocalAi.RecordingAdvisor.ReviewLocators(_actions);
        var checks = last is null ? [] : LoadTestingTool.Execution.LocalAi.RecordingAdvisor.SuggestChecks(last, first, _actions);
        var settings = LoadTestingTool.Execution.LocalAi.LocalAiSettings.Current;
        var asking = last is not null && settings.Explanations && (settings.Source == LoadTestingTool.Execution.LocalAi.ModelSource.Server || LoadTestingTool.Execution.LocalAi.BuiltInModel.IsInstalled);
        DrawAdvice(checks, locators, asking);
        if (!asking) return;
        var chosen = await LoadTestingTool.Execution.LocalAi.RecordingAdvisor.SuggestChecksAsync(last!, first, _actions.ToList(), settings);
        if (round != _adviceRound) return;   // a newer recording replaced these
        DrawAdvice(chosen, LoadTestingTool.Execution.LocalAi.RecordingAdvisor.ReviewLocators(_actions), false);
    }

    private void DrawAdvice(List<LoadTestingTool.Execution.LocalAi.CheckSuggestion> checks, List<LoadTestingTool.Execution.LocalAi.LocatorSuggestion> locators, bool asking)
    {
        _advice.Children.Clear();
        _advice.IsVisible = checks.Count + locators.Count > 0 || asking;
        if (!_advice.IsVisible) return;
        Control Row(string text, string why, string tag, Action use)
        {
            var button = new Button { Content = "Use", MinHeight = 28, Tag = tag, VerticalAlignment = VerticalAlignment.Center };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            grid.Children.Add(new StackPanel { Spacing = 1, Children =
            {
                new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Palette.Brush("#E3EDF9") },
                new TextBlock { Text = why, FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = Palette.Brush("#8EA4BC") },
            } });
            Grid.SetColumn(button, 1); grid.Children.Add(button);
            button.Click += (_, _) => { use(); grid.IsVisible = false; if (!_advice.Children.OfType<Grid>().Any(g => g.IsVisible)) _advice.IsVisible = false; };
            return grid;
        }
        if (checks.Count > 0 || asking)
        {
            var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            head.Children.Add(new TextBlock { Text = asking ? "Suggested checks  ·  asking the local AI which lines matter…" : $"Suggested checks ({checks.Count})" + (checks.Any(c => c.ByModel) ? "  ·  chosen by the local AI" : string.Empty), FontWeight = FontWeight.SemiBold, FontSize = 13, Foreground = Palette.Brush("#E3EDF9"), Tag = "rec-advice-checks-head" });
            if (checks.Count > 1)
            {
                var all = new Button { Content = "Use all", MinHeight = 28, Tag = "rec-advice-use-all-checks" };
                all.Click += (_, _) => { foreach (var c in checks) AddAction(c.Action); DrawAdvice([], LoadTestingTool.Execution.LocalAi.RecordingAdvisor.ReviewLocators(_actions), false); };
                Grid.SetColumn(all, 1); head.Children.Add(all);
            }
            _advice.Children.Add(head);
            foreach (var c in checks) _advice.Children.Add(Row(c.Text, c.Why, "rec-advice-check-" + c.Action.Kind + "-" + c.Action.Value, () => AddAction(c.Action)));
        }
        if (locators.Count > 0)
        {
            _advice.Children.Add(new TextBlock { Text = $"Sturdier locators ({locators.Count})", FontWeight = FontWeight.SemiBold, FontSize = 13, Margin = new Thickness(0, 6, 0, 0), Foreground = Palette.Brush("#E3EDF9") });
            foreach (var l in locators)
            {
                var action = _actions[l.Index];
                _advice.Children.Add(Row($"Action {l.Index + 1}: {action.Describe()}  →  {l.Better.Label}", $"Now {l.Weak}. The new one matches only this element.", "rec-advice-locator-" + l.Index, () =>
                {
                    if (l.Index < _actions.Count && ReferenceEquals(_actions[l.Index], action)) { _actions[l.Index] = action.WithChoice(l.Better); Render(); }
                }));
            }
        }
    }

    private async Task InstallAsync(Button button)
    {
        var name = BrowserRecorder.Resolve(Choice).Browser;
        button.IsEnabled = false;
        _status.Text = $"Installing {name}… this downloads the browser and can take a few minutes.";
        var code = await Task.Run(() => { try { return BrowserInstaller.Install(name); } catch (Exception ex) { Dispatcher.UIThread.Post(() => _status.Text = "Install failed: " + ex.Message); return -1; } });
        if (code >= 0) _status.Text = code == 0 ? $"{name} is installed." : $"The install ended with code {code}. Run  playwright install {name}  in a terminal to see why.";
        button.IsEnabled = true;
    }

    private void Render()
    {
        _list.Children.Clear();
        _selected.RemoveWhere(n => n < 0 || n >= _actions.Count);
        if (_actions.Count == 0) _list.Children.Add(Note("Nothing recorded yet."));
        var shownCount = 0;
        for (var i = 0; i < _actions.Count; i++)
        {
            var index = i; var action = _actions[i];
            if (!Shown(action)) continue;
            shownCount++;
            if (action.Kind == "split")
            {
                var divider = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4), Tag = "rec-split" };
                divider.Children.Add(new TextBlock { Text = "✂ From here a new step:", VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = Palette.Brush("#8EA4BC") });
                var partName = new TextBox { Text = action.Value, MinWidth = 180, MinHeight = 28, Tag = "rec-split-name" };
                ToolTip.SetTip(partName, "The name of the new step; it works in the browser the step before leaves open");
                partName.LostFocus += (_, _) => { var value = (partName.Text ?? string.Empty).Trim(); if (value.Length > 0 && value != action.Value) { _actions[index] = action with { Value = value }; Render(); } };
                var remove = new Button { Content = "✕", MinHeight = 26, MinWidth = 28, Tag = "rec-split-remove" };
                ToolTip.SetTip(remove, "Take the split away: the actions below stay in the step above");
                remove.Click += (_, _) => { _selected.Clear(); _actions.RemoveAt(index); Render(); };
                divider.Children.Add(partName); divider.Children.Add(remove);
                _list.Children.Add(divider);
                continue;
            }
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("48,*,230,Auto,Auto,Auto,Auto,Auto,Auto,Auto,Auto,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto") };
            var pick = new CheckBox { Content = (i + 1).ToString(), IsChecked = _selected.Contains(i), Tag = "rec-select", Foreground = Palette.Brush("#8EA4BC"), MinWidth = 30, VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(pick, "Tick to delete several actions at once (Delete selected above the list); Shift-click ticks everything from the last ticked one");
            pick.IsCheckedChanged += (_, e) =>
            {
                if (pick.IsChecked == true) _selected.Add(index); else _selected.Remove(index);
                _deleteSelected.IsEnabled = _selected.Count > 0;
                _deleteSelected.Content = _selected.Count > 0 ? $"Delete selected ({_selected.Count})" : "Delete selected";
            };
            pick.AddHandler(Avalonia.Input.InputElement.PointerPressedEvent, (_, e) =>
            {
                if (!e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift) || _selected.Count == 0) return;
                var from = _selected.Where(n => n != index).DefaultIfEmpty(index).OrderBy(n => Math.Abs(n - index)).First();
                foreach (var n in Enumerable.Range(Math.Min(from, index), Math.Abs(from - index) + 1)) if (Shown(_actions[n]) && _actions[n].Kind != "split") _selected.Add(n);
                e.Handled = true;
                Avalonia.Threading.Dispatcher.UIThread.Post(Render);
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            row.Children.Add(pick);
            var text = new TextBlock { Text = (BrowserCode.IsCheck(action.Kind) ? "✓ check · " : action.Kind is "note" or "manual" ? "note · " : string.Empty) + action.Describe(), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Palette.Brush(BrowserCode.IsCheck(action.Kind) ? "#A6E6B8" : action.Kind is "note" or "manual" ? "#F0D58A" : "#E3EDF9") };
            Grid.SetColumn(text, 1);
            if (action.Kind == "code")
            {
                // a line of an old script: it can be changed here as text
                var edit = new TextBox { Text = action.Value, AcceptsReturn = true, MinHeight = 28, Tag = "rec-line", FontFamily = new FontFamily("Consolas,Menlo,monospace"), FontSize = 12, TextWrapping = TextWrapping.Wrap };
                edit.LostFocus += (_, _) => { var value = (edit.Text ?? string.Empty).Trim(); if (value != action.Value) { _actions[index] = action with { Value = value }; Render(); } };
                Grid.SetColumn(edit, 1); Grid.SetColumnSpan(edit, 2); row.Children.Add(edit);
            }
            else row.Children.Add(text);
            if (RecordedAction.TakesValue(action.Kind) && action.Output.Length == 0)
            {
                var column = new TextBox { Text = action.Column, Watermark = "request column", MinHeight = 28, MinWidth = 110, Tag = "rec-column", Margin = new Thickness(6, 0) };
                ToolTip.SetTip(column, "Take this value from a request column of the data row (e.g. customer) instead of the recorded text. Type a name that does not exist yet and a new column is added; empty = the recorded text");
                column.LostFocus += (_, _) =>
                {
                    var value = (column.Text ?? string.Empty).Trim();
                    if (value == action.Column) return;
                    if (value.Length > 0 && _workbook?.RequestColumns is { } known && !known().Contains(value, StringComparer.OrdinalIgnoreCase)) BindToRequestColumn(index, value);
                    else _actions[index] = action with { Column = value };
                    Render();
                };
                var choose = new Button { Content = "▾", MinHeight = 28, MinWidth = 28, Padding = new Thickness(4, 0), Tag = "rec-column-menu" };
                ToolTip.SetTip(choose, "Bind this value to a request column: a new one, an existing one, or back to the recorded text");
                choose.Click += (_, _) =>
                {
                    var menu = new ContextMenu();
                    MenuItem Entry(string header, Action act, string? tag = null) { var item = new MenuItem { Header = header, Tag = tag }; item.Click += (_, _) => { act(); Render(); }; return item; }
                    var suggested = UniqueRequestName(action);
                    if (_workbook?.EnsureRequestColumn is not null) menu.Items.Add(Entry($"New column “{suggested}”", () => BindToRequestColumn(index, suggested), "rec-column-new"));
                    var existing = _workbook?.RequestColumns?.Invoke() ?? [];
                    if (existing.Count > 0) menu.Items.Add(new Separator());
                    foreach (var name in existing) menu.Items.Add(Entry((string.Equals(name, action.Column, StringComparison.OrdinalIgnoreCase) ? "✓ " : "") + name, () => _actions[index] = action with { Column = name }, "rec-column-existing"));
                    if (action.Column.Length > 0) { menu.Items.Add(new Separator()); menu.Items.Add(Entry("Use the recorded text (no column)", () => _actions[index] = action with { Column = string.Empty }, "rec-column-none")); }
                    if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "No request columns here: type a name in the box", IsEnabled = false });
                    menu.Open(choose);
                };
                var columnBox = new DockPanel { LastChildFill = true };
                DockPanel.SetDock(choose, Dock.Right); columnBox.Children.Add(choose); columnBox.Children.Add(column);
                Grid.SetColumn(columnBox, 2); row.Children.Add(columnBox);
            }
            {
                var nameBox = new TextBox { Text = action.Name, Watermark = "name", Width = 130, MinHeight = 26, Tag = "rec-name", Margin = new Thickness(4, 0, 0, 0) };
                ToolTip.SetTip(nameBox, "A name for this action: shown in the list and the progress panel, saved as a comment above the line, and named in an error message");
                nameBox.LostFocus += (_, _) => { var name = (nameBox.Text ?? string.Empty).Trim(); if (name != action.Name) { _actions[index] = action with { Name = name }; Render(); } };
                Grid.SetColumn(nameBox, 11); row.Children.Add(nameBox);
            }
            if (action.Kind is not ("pause" or "popup"))
            {
                // the action's own wait and retry: empty = the step's Pause between actions / Retry a failed action, a number replaces it for this action (0 = none)
                var wait = new TextBox { Text = action.Wait?.ToString() ?? string.Empty, Watermark = $"{ReplayPauseMs}", Width = 64, MinHeight = 26, Tag = "rec-wait", Margin = new Thickness(4, 0, 0, 0) };
                ToolTip.SetTip(wait, $"Wait after this action (ms). Empty: the step's Pause between actions ({ReplayPauseMs} ms). A number replaces it for this action only; 0 = no wait.");
                wait.LostFocus += (_, _) => { int? ms = int.TryParse((wait.Text ?? string.Empty).Trim(), out var n) && n >= 0 ? n : null; if (ms != action.Wait) { _actions[index] = _actions[index] with { Wait = ms }; Render(); } };
                var retry = new TextBox { Text = action.Retry?.ToString() ?? string.Empty, Watermark = $"↻{RetryActions}", Width = 44, MinHeight = 26, Tag = "rec-retry", Margin = new Thickness(4, 0, 0, 0) };
                ToolTip.SetTip(retry, $"Try again this many times when the action fails before it did anything (not there, covered, not ready). Empty: the step's Retry a failed action ({RetryActions}). 0 = never for this action.");
                retry.LostFocus += (_, _) => { int? times = int.TryParse((retry.Text ?? string.Empty).Trim(), out var n) && n >= 0 ? Math.Min(n, 20) : null; if (times != action.Retry) { _actions[index] = _actions[index] with { Retry = times }; Render(); } };
                var own = new StackPanel { Orientation = Orientation.Horizontal, Children = { wait, retry } };
                Grid.SetColumn(own, 10); row.Children.Add(own);
            }
            Button Tool(string content, string tag, Action act) { var b = new Button { Content = content, MinHeight = 26, MinWidth = 28, Padding = new Thickness(6, 0), Margin = new Thickness(4, 0, 0, 0), Tag = tag }; b.Click += (_, _) => act(); return b; }
            var up = Tool("↑", "rec-up", () => { if (index > 0) { _selected.Clear(); (_actions[index - 1], _actions[index]) = (_actions[index], _actions[index - 1]); Render(); } });
            var down = Tool("↓", "rec-down", () => { if (index < _actions.Count - 1) { _selected.Clear(); (_actions[index + 1], _actions[index]) = (_actions[index], _actions[index + 1]); Render(); } });
            var del = Tool("✕", "rec-delete", () => { _selected.Clear(); _actions.RemoveAt(index); Render(); });
            var cut = Tool("✂", "rec-split-here", () => SplitAfter(index));
            ToolTip.SetTip(cut, "Start a new step after this action: the actions below become a step of their own in the same browser");
            var from = Tool("●", "rec-from-here", () => RecordAfter(index));
            ToolTip.SetTip(from, "Go on recording after this action (the browser does the actions up to here first)");
            var look = Tool("🔍", "rec-test", () => _ = TryAsync(action, false));
            ToolTip.SetTip(look, "Look: how many elements does this action find on the page now (nothing is changed)");
            var play = Tool("▶", "rec-run", () => _ = TryAsync(action, true));
            ToolTip.SetTip(play, "Do this action now in the open browser (it is not recorded)");
            Grid.SetColumn(look, 3); row.Children.Add(look); Grid.SetColumn(play, 4); row.Children.Add(play);
            if (index < _actions.Count - 1 && _actions[index + 1].Kind != "split") { Grid.SetColumn(cut, 9); row.Children.Add(cut); }
            Grid.SetColumn(from, 5); row.Children.Add(from); Grid.SetColumn(up, 6); row.Children.Add(up); Grid.SetColumn(down, 7); row.Children.Add(down); Grid.SetColumn(del, 8); row.Children.Add(del);
            if (_workbook is not null && BrowserCode.ColumnVerb(action.Kind) is not null)
            {
                var judge = new ComboBox { ItemsSource = new[] { "the script judges it", "a new response column judges it", "an existing response column judges it" }, SelectedIndex = action.Output.Length > 0 ? 1 : _pickExisting == index ? 2 : 0, MinHeight = 28, Tag = "rec-judge" };
                ToolTip.SetTip(judge, "Where the expected value lives: in the script, or in a column of the response sheet (then the cell wizard, {or}, <from …> and per-row values all work)");
                judge.SelectionChanged += (_, _) =>
                {
                    if (judge.SelectedIndex == 1 && action.Output.Length == 0) { _pickExisting = -1; BindToColumn(index, UniquePath(action.Label.Length > 0 ? action.Label : action.Kind)); Render(); }
                    else if (judge.SelectedIndex == 2 && _pickExisting != index) { _pickExisting = index; if (action.Output.Length > 0) _actions[index] = action with { Output = string.Empty }; Render(); }
                    else if (judge.SelectedIndex == 0 && (action.Output.Length > 0 || _pickExisting == index)) { _pickExisting = -1; _actions[index] = action with { Output = string.Empty }; Render(); }
                };
                var judgeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 2, 0, 0) };
                judgeRow.Children.Add(judge);
                if (action.Output.Length > 0 || _pickExisting == index)
                {
                    var name = new AutoCompleteBox { Text = action.Output, Watermark = "choose a column", MinimumPrefixLength = 0, ItemsSource = _workbook.ResponsePaths(), MinWidth = 180, MinHeight = 28, Tag = "rec-output", FilterMode = AutoCompleteFilterMode.Contains };
                    ToolTip.SetTip(name, "The response column (Step.name): choose one the sheet has, or type a new name to add one");
                    name.LostFocus += (_, _) => { var value = Sanitize(name.Text ?? string.Empty); if (value.Length > 0 && value != action.Output) { _pickExisting = -1; BindToColumn(index, value); Render(); } };
                    if (_pickExisting == index && action.Output.Length == 0) Avalonia.Threading.Dispatcher.UIThread.Post(() => { name.Focus(); name.IsDropDownOpen = true; });
                    var wizard = new Button { Content = "✦", MinHeight = 28, MinWidth = 30, Tag = "rec-wizard" };
                    ToolTip.SetTip(wizard, "Edit the expected value of this column's first row in the cell wizard (verbs, {or}, <from …>)");
                    wizard.Click += (_, _) => _workbook.OpenWizard(wizard, action.Output);
                    judgeRow.Children.Add(new TextBlock { Text = $"{_workbook.Step}.", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, FontSize = 12 });
                    judgeRow.Children.Add(name); judgeRow.Children.Add(wizard);
                }
                else
                {
                    // a typed value in the script: the wizard moves the expected value into a response column and opens there ({or}, {eq}, {contains}, <from …>, per-row values)
                    var wizard = new Button { Content = "✦ expected value…", MinHeight = 28, Tag = "rec-wizard" };
                    ToolTip.SetTip(wizard, "Build the expected value with the cell wizard: a response column takes over (verbs, {or}, <from …> references, a value per data row)");
                    wizard.Click += (_, _) =>
                    {
                        var path = UniquePath(action.Label.Length > 0 ? action.Label : action.Kind);
                        BindToColumn(index, path);
                        _workbook.OpenWizard(wizard, path);
                        Render();
                    };
                    judgeRow.Children.Add(wizard);
                }
                Grid.SetRow(judgeRow, 3); Grid.SetColumn(judgeRow, 1); Grid.SetColumnSpan(judgeRow, 8); row.Children.Add(judgeRow);
            }
            if (action.Kind == "dialog")
            {
                var answer = new ComboBox { ItemsSource = new[] { "press OK", "press Cancel" }, SelectedIndex = action.Extra == "dismiss" ? 1 : 0, MinHeight = 28, Tag = "rec-dialog", Margin = new Thickness(0, 2, 0, 0) };
                ToolTip.SetTip(answer, "How the script answers this pop-up (alert, confirm or prompt) when it runs again");
                answer.SelectionChanged += (_, _) => { var now = answer.SelectedIndex == 1 ? "dismiss" : "accept"; if (now != action.Extra) { _actions[index] = action with { Extra = now }; Render(); } };
                Grid.SetRow(answer, 3); Grid.SetColumn(answer, 1); Grid.SetColumnSpan(answer, 4); row.Children.Add(answer);
            }
            if (_stoppedAt == index)
            {
                var stopped = new TextBlock { Text = "⚠ " + _stoppedWhy, Tag = "rec-replay-note", TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 2, 0, 0), Foreground = Brushes.OrangeRed };
                Grid.SetRow(stopped, 2); Grid.SetColumn(stopped, 1); Grid.SetColumnSpan(stopped, 8); row.Children.Add(stopped);
            }
            if (action.Kind == "code" && action.Choices is { Count: > 1 } saved && BrowserStepThrough.LocatorExpression(action.Value) is { } expression)
            {
                // an old recording: the ways to find the element that were saved with it
                var items = saved.Select(c => c.Text).ToList();
                var current = saved.ToList().FindIndex(c => c.Locator.Value == expression);
                if (current < 0) { items.Insert(0, "(as it is now)   ·   " + expression); current = 0; }
                var find = new ComboBox { ItemsSource = items, SelectedIndex = current, MinHeight = 28, Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch, Tag = "rec-locator" };
                ToolTip.SetTip(find, "Find this element by: the ways that were saved with the recording, and how many elements each one matched then.");
                var shift = items.Count - saved.Count;
                find.SelectionChanged += (_, _) =>
                {
                    var at = find.SelectedIndex - shift;
                    if (at < 0 || at >= saved.Count || saved[at].Locator.Value == expression) return;
                    _actions[index] = action with { Value = BrowserCode.ApplyChoice(action.Value, saved[at]) }; Render();
                };
                Grid.SetRow(find, 1); Grid.SetColumn(find, 1); Grid.SetColumnSpan(find, 8); row.Children.Add(find);
            }
            if (_tried.TryGetValue(action, out var tried))
            {
                var note = new TextBlock { Text = tried, Tag = "rec-test-result", TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 2, 0, 0), Foreground = tried.StartsWith("✓") ? Brushes.SeaGreen : tried.StartsWith("⚠") ? Brushes.DarkOrange : Brushes.Firebrick };
                Grid.SetRow(note, 2); Grid.SetColumn(note, 1); Grid.SetColumnSpan(note, 8); row.Children.Add(note);
            }
            if (action.Locator is not null && action.Choices is { Count: > 1 } choices)
            {
                // the attribute (or other way) to find the element by: the unique ones come first
                var items = choices.Select(c => c.Text).ToList();
                var current = choices.ToList().FindIndex(c => c.Same(action.Locator));
                if (current < 0) { items.Insert(0, "(as recorded)   ·   " + action.Locator.Strategy + " " + action.Locator.Value); current = 0; }
                var find = new ComboBox { ItemsSource = items, SelectedIndex = current, MinHeight = 28, Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch, Tag = "rec-locator" };
                ToolTip.SetTip(find, "Find this element by: every attribute that works, and how many elements on the page each one matches. Unique ones are listed first.");
                var offset = items.Count - choices.Count;
                find.SelectionChanged += (_, _) =>
                {
                    var at = find.SelectedIndex - offset;
                    if (at < 0 || at >= choices.Count || choices[at].Same(action.Locator)) return;
                    _actions[index] = action.WithChoice(choices[at]); Render();
                };
                Grid.SetRow(find, 1); Grid.SetColumn(find, 1); Grid.SetColumnSpan(find, 8); row.Children.Add(find);
            }
            _list.Children.Add(row);
        }
        if (_actions.Count > 0 && shownCount == 0) _list.Children.Add(Note("No action matches the filter."));
        _selectShown.IsEnabled = shownCount > 0;
        _deleteSelected.IsEnabled = _selected.Count > 0;
        _deleteSelected.Content = _selected.Count > 0 ? $"Delete selected ({_selected.Count})" : "Delete selected";
        _filterInfo.Text = _actions.Count == 0 ? string.Empty : shownCount == _actions.Count(a => a.Kind != "split") + _actions.Count(a => a.Kind == "split" && Shown(a)) && _filterKind.SelectedIndex <= 0 && string.IsNullOrWhiteSpace(_filterText.Text) ? $"{_actions.Count} actions" : $"{shownCount} of {_actions.Count} shown";
        _code.Text = Code;
        PushPanel();
    }

    // ---- the panel in the browser page: the same list and the same replay, drivable from the page
    private int _replayAt;
    private int? _pickFor;

    /// <summary>The JSON the page panel draws (mode, message, one row per action), or empty when no browser is open.</summary>
    internal string PanelJson(bool force = false)
    {
        if (_recorder is null && !force) return string.Empty;
        var mode = _stoppedAt is not null ? "stopped" : _stopReplay.IsVisible ? "running" : "recording";
        var upTo = mode switch { "stopped" => _stoppedAt!.Value, "running" => _replayAt, _ => _insertAt ?? _actions.Count };
        var rows = _actions.Select((a, i) =>
        {
            var state = i < upTo ? "done" : i == upTo ? (mode == "running" ? "current" : mode == "stopped" ? (_stoppedWhy.StartsWith("You") ? "stopped" : "failed") : "pending") : "pending";
            var text = $"{i + 1}. {(a.Kind == "split" ? "✂ " + a.Value : a.Describe())}";
            var editable = a.Kind != "split";
            var hasValue = editable && a.Kind != "code" && (RecordedAction.TakesValue(a.Kind) || a.Kind is "fill" or "select" or "goto" or "press" or "seetext");
            var canPick = editable && (a.Locator is not null || (a.Kind == "code" && BrowserStepThrough.LocatorExpression(a.Value) is not null));
            return new { i, t = text.Length > 90 ? text[..90] + "…" : text, s = state, edit = editable, pick = canPick, value = hasValue, n = a.Name, v = a.Value, k = BrowserCode.IsCheck(a.Kind) ? "check" : a.Kind is "note" or "manual" ? "note" : "action", col = a.Output, colable = _workbook is not null && BrowserCode.ColumnVerb(a.Kind) is not null };
        }).ToList();
        var message = mode switch
        {
            "running" => "Doing the recorded actions…",
            "stopped" when _paused => $"Step by step: waiting before action {_stoppedAt + 1}. Next does it and waits again.",
            "stopped" => (_stoppedAt!.Value < _actions.Count ? $"Action {_stoppedAt + 1}: {_stoppedWhy}" : _stoppedWhy) + " Fix it (✎ rename or change the value, ⌖ pick the right element on this page) and press Retry.",
            _ => _insertAt is { } at && at < _actions.Count ? $"Recording before action {at + 1}: click through the page. Replay the rest when you are done." : "Recording: click through the page."
        };
        return System.Text.Json.JsonSerializer.Serialize(new { mode, message, rows, cols = _workbook?.ResponsePaths() ?? [], canReplayRest = _insertAt is { } ins && ins < _actions.Count, restCount = _insertAt is { } cut && cut < _actions.Count ? _actions.Count - cut : 0, paused = _paused });
    }

    private void PushPanel()
    {
        if (_recorder is not { } recorder) return;
        var json = PanelJson();
        _ = Task.Run(async () => { try { await recorder.SetPanelAsync(json); } catch (Exception) { } });
    }

    internal async Task OnPanelCommandAsync(string command, string arg)
    {
        System.Text.Json.JsonElement data = default;
        try { if (arg.Length > 0) data = System.Text.Json.JsonDocument.Parse(arg).RootElement; } catch (System.Text.Json.JsonException) { }
        int? at = data.ValueKind == System.Text.Json.JsonValueKind.Object && data.TryGetProperty("i", out var i) && i.TryGetInt32(out var n) && n >= 0 && n < _actions.Count ? n : null;
        switch (command)
        {
            case "stop": _recorder?.StopReplay(); break;
            case "next" when _stoppedAt is { } k: await ContinueReplayAsync(k); break;
            case "runall" when _stoppedAt is { } k: _stepByStep.IsChecked = false; if (_recorder is not null) _recorder.StepByStep = false; await ContinueReplayAsync(k); break;
            case "snapshot": await TakeSnapshotAsync(); break;
            case "retry" when _stoppedAt is { } k: await ContinueReplayAsync(k); break;
            case "skip" when _stoppedAt is { } k: await ContinueReplayAsync(k + 1); break;
            case "recordhere" when _stoppedAt is { } k && _recorder is not null:
                _recorder.TakeOver();
                _insertAt = k; _replayCount = k; _stoppedAt = null;
                if (data.ValueKind == System.Text.Json.JsonValueKind.Object && data.TryGetProperty("drop", out var drop) && drop.ValueKind == System.Text.Json.JsonValueKind.True) DeleteRestAfterInsertPoint();
                _retry.IsVisible = false; _skip.IsVisible = false; _stopReplay.IsVisible = false; _stop.IsEnabled = true;
                _status.Text = $"Recording goes on after action {k}… use the browser window.";
                Render();
                break;
            case "deleterest" when _insertAt is not null: DeleteRestAfterInsertPoint(); break;
            case "rest" when _stoppedAt is null && _recorder is not null:
            {
                var from = _insertAt ?? _actions.Count;
                _replayCount = _actions.Count; _insertAt = null;
                await ContinueReplayAsync(from);
                break;
            }
            case "edit" when at is { } edit:
            {
                var action = _actions[edit];
                var name = data.TryGetProperty("name", out var nm) && nm.ValueKind == System.Text.Json.JsonValueKind.String ? nm.GetString()!.Trim() : action.Name;
                var value = data.TryGetProperty("value", out var vl) && vl.ValueKind == System.Text.Json.JsonValueKind.String ? vl.GetString()! : action.Value;
                _actions[edit] = action.Kind == "code" ? action with { Name = name } : action with { Name = name, Value = value };
                // who judges the expected value: the script, a new response column, or one the sheet already has
                if (_workbook is not null && BrowserCode.ColumnVerb(action.Kind) is not null && data.TryGetProperty("judge", out var jg) && jg.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    var column = data.TryGetProperty("col", out var cl) && cl.ValueKind == System.Text.Json.JsonValueKind.String ? Sanitize(cl.GetString()!) : string.Empty;
                    switch (jg.GetString())
                    {
                        case "script" when _actions[edit].Output.Length > 0: _actions[edit] = _actions[edit] with { Output = string.Empty }; break;
                        case "new" when _actions[edit].Output.Length == 0: BindToColumn(edit, UniquePath(action.Label.Length > 0 ? action.Label : action.Kind)); break;
                        case "existing" when column.Length > 0 && column != _actions[edit].Output: BindToColumn(edit, column); break;
                    }
                }
                Render();
                break;
            }
            case "delete" when at is { } del:
                _selected.Clear();
                _actions.RemoveAt(del);
                if (del < _replayCount) _replayCount--;
                if (_insertAt is { } ins && del < ins) _insertAt = ins - 1;
                if (_stoppedAt is { } st && del < st) _stoppedAt = st - 1;
                Render();
                break;
            case "pickfor" when at is { } pick: _pickFor = pick; _status.Text = $"Click the right element for action {pick + 1} in the browser."; break;
        }
    }

    /// <summary>The element the person picked in the page (⌖ in the panel) becomes how action <paramref name="index"/> finds its element; the other ways to find it come along.</summary>
    private void ApplyPick(int index, RecordedAction picked)
    {
        if (picked.Locator is null) return;
        var action = _actions[index];
        _actions[index] = action.Kind == "code"
            ? action with { Value = BrowserCode.ApplyChoice(action.Value, new LocatorChoice(new RecordedLocator("raw", picked.Locator.Code), "picked on the page", 1)), Choices = null }
            : action with { Locator = picked.Locator, Choices = picked.Choices ?? action.Choices };
        _status.Text = $"Action {index + 1} now finds its element by {picked.Locator.Strategy} {picked.Locator.Value}. Press Retry.";
        Render();
    }
}
