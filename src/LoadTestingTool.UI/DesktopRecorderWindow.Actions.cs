using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using LoadTestingTool.Execution.Desktop;

namespace LoadTestingTool.UI;

// The Actions tab of the recorder window: one row per action with editing, reordering, deleting several, filters, request columns and picking a control again.
public sealed partial class DesktopRecorderWindow
{
    private List<DesktopAction> _actions = [];
    private readonly HashSet<int> _selected = [];
    private readonly Dictionary<int, string> _marks = [];
    private int? _insertAt;
    private int? _repick;
    private bool _writing;
    private TabControl? _tabs;
    private readonly StackPanel _list = new() { Spacing = 2, Tag = "desktop-actions" };
    private readonly TextBox _filterText = new() { Watermark = "Filter actions: text & text …  (& = and)", MinHeight = 28, MinWidth = 260, Tag = "desk-filter" };
    private readonly ComboBox _filterKind = new() { ItemsSource = new[] { "All actions", "With a value or a check", "Inputs only", "Checks only", "Bound to a column", "Not bound to a column" }, SelectedIndex = 0, MinHeight = 28, Tag = "desk-filter-kind" };
    private readonly Button _selectShown = new() { Content = "Select shown", MinHeight = 28, Tag = "desk-select-shown" };
    private readonly Button _selectNone = new() { Content = "Clear selection", MinHeight = 28, Tag = "desk-select-none" };
    private readonly Button _deleteSelected = new() { Content = "Delete selected", MinHeight = 28, Tag = "desk-delete-selected", IsEnabled = false };
    private readonly TextBlock _filterInfo = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = Avalonia.Media.Brushes.Gray, Tag = "desk-filter-info" };

    public IReadOnlyList<DesktopAction> Actions => _actions;
    public IReadOnlyList<int> SelectedActions => _selected.OrderBy(i => i).ToList();

    private Control BuildTabs()
    {
        _filterText.TextChanged += (_, _) => RenderRows();
        _filterKind.SelectionChanged += (_, _) => RenderRows();
        _selectShown.Click += (_, _) => SelectShown();
        _selectNone.Click += (_, _) => { _selected.Clear(); RenderRows(); };
        _deleteSelected.Click += (_, _) => DeleteSelected();
        ToolTip.SetTip(_filterText, "Shows only the actions that contain every term; separate terms with & (e.g.  save & id=btn). Looks in the action, selector, value and column.");
        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 6), Children = { _filterText, _filterKind, _selectShown, _selectNone, _deleteSelected, _filterInfo } };
        var actions = new DockPanel { Margin = new Thickness(12, 4, 12, 12) };
        DockPanel.SetDock(bar, Dock.Top);
        actions.Children.Add(bar);
        actions.Children.Add(new ScrollViewer { Content = _list, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto });
        _tabs = new TabControl { ItemsSource = new[] { new TabItem { Header = "Actions", Content = actions, Tag = "desk-tab-actions" }, new TabItem { Header = "Script", Content = _script, Tag = "desk-tab-script" } } };
        _tabs.SelectionChanged += (_, _) => { if (_tabs.SelectedIndex == 0) SyncFromText(); };
        return _tabs;
    }

    /// <summary>The script text was changed by hand (or loaded): read it into actions.</summary>
    private void SyncFromText()
    {
        if (_writing) return;
        _actions = DesktopActions.Parse(_script.Text);
        _selected.Clear(); _marks.Clear();
        RenderRows();
    }

    /// <summary>An action was changed: write the script text and show the rows.</summary>
    private void Changed(bool structural = true)
    {
        if (structural) { _selected.Clear(); _marks.Clear(); }
        _writing = true; _script.Text = DesktopActions.ToScript(_actions); _writing = false;
        RenderRows();
    }

    /// <summary>Lets the recorder write into the actions: it works on their lines (at the insert point) and the result is read back.</summary>
    private void Record(Action<DesktopRecorder> act)
    {
        _recorder.Seed(_actions.Select(a => a.Line()), _insertAt, keepPending: true);
        act(_recorder);
        _actions = DesktopActions.Parse(string.Join("\n", _recorder.Lines));
        _insertAt = _recorder.InsertAt;
        Changed();
    }

    // ---- filters ------------------------------------------------------------------------------------------------------------------------------------------------

    private static bool HasValue(DesktopAction a) => a.IsCheck || (a.TakesValue && (a.Value.Length > 0 || a.Column.Length > 0));
    private static bool IsInput(DesktopAction a) => a.Kind is "fill" or "select" or "tick";

    private bool Shown(DesktopAction a)
    {
        var ok = _filterKind.SelectedIndex switch
        {
            1 => HasValue(a),
            2 => IsInput(a),
            3 => a.IsCheck,
            4 => a.Column.Length > 0,
            5 => a.CanBindColumn && a.Column.Length == 0,
            _ => true,
        };
        if (!ok) return false;
        var terms = (_filterText.Text ?? string.Empty).Split('&', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0) return true;
        var text = string.Join(' ', a.Label, a.Kind, a.Selector, a.Value, a.Column);
        return terms.All(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The numbers (0-based) of the actions the filters show.</summary>
    public IReadOnlyList<int> ShownActions() => Enumerable.Range(0, _actions.Count).Where(i => Shown(_actions[i])).ToList();

    public void SelectShown() { _selected.Clear(); foreach (var i in ShownActions()) _selected.Add(i); RenderRows(); }

    /// <summary>Removes every ticked action; returns how many went.</summary>
    public int DeleteSelected()
    {
        var gone = _selected.Where(i => i >= 0 && i < _actions.Count).OrderByDescending(i => i).ToList();
        foreach (var i in gone) { _actions.RemoveAt(i); if (_insertAt is { } at && i < at) _insertAt = at - 1; if (_replayActive && i < _step) _step--; }
        Changed();
        return gone.Count;
    }

    // ---- request columns ------------------------------------------------------------------------------------------------------------------------------------

    private static string Sanitize(string wanted)
    {
        var text = System.Text.RegularExpressions.Regex.Replace(wanted ?? string.Empty, @"[.{}<>|]+", " ").Trim();
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");
        return text.Length == 0 ? "value" : text;
    }

    private string UniqueColumnName(DesktopAction action)
    {
        var match = System.Text.RegularExpressions.Regex.Match(action.Selector, @"(?:^|;)\s*(?:id|name)\s*=\s*([^;]+)");
        var baseName = Sanitize(match.Success ? match.Groups[1].Value : action.Kind);
        var taken = new HashSet<string>(_workbook?.RequestColumns?.Invoke() ?? [], StringComparer.OrdinalIgnoreCase);
        foreach (var a in _actions) if (a.Column.Length > 0) taken.Add(a.Column);
        var name = baseName;
        for (var n = 2; taken.Contains(name); n++) name = $"{baseName} {n}";
        return name;
    }

    private IReadOnlyList<string> ExistingColumns() => _workbook?.RequestColumns?.Invoke() ?? [];
    private HashSet<string> CreatedColumns { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Lets the request column <paramref name="name"/> supply this action's value: the column is added to the step when it is not there, with the recorded value in the first data row.</summary>
    private void BindToColumn(int index, string name)
    {
        if (index < 0 || index >= _actions.Count || !_actions[index].CanBindColumn) return;
        name = Sanitize(name);
        var action = _actions[index];
        if (_workbook?.EnsureRequestColumn is { } ensure && ensure(name, action.Value)) CreatedColumns.Add(name);
        _actions[index] = action with { Column = name, Raw = string.Empty };
    }

    /// <summary>Binds the action to a new request column with the default name (what the control is called); returns the name.</summary>
    public string BindToNewColumn(int index) { var name = UniqueColumnName(_actions[index]); BindToColumn(index, name); Changed(structural: false); return name; }

    // ---- rows -----------------------------------------------------------------------------------------------------------------------------------------------

    private static DesktopAction NewAction(string kind) => kind switch
    {
        "click" => new DesktopAction("click", "id="), "fill" => new DesktopAction("fill", "id=", ""), "expecttext" => new DesktopAction("expecttext", "id=", ""),
        "expectchecked" => new DesktopAction("expectchecked", "id="), "expectenabled" => new DesktopAction("expectenabled", "id="), "expectgone" => new DesktopAction("expectgone", "id="),
        "window" => new DesktopAction("window", Value: ""), "capture" => new DesktopAction("capture", "id=", "field"), "expectimage" => new DesktopAction("expectimage", "id=", "picture"), _ => new DesktopAction("code", Value: "// code line"),
    };

    private void RenderRows()
    {
        _list.Children.Clear();
        _selected.RemoveWhere(n => n < 0 || n >= _actions.Count);
        if (_actions.Count == 0) _list.Children.Add(new TextBlock { Text = "No actions yet. Record, or add one with ＋.", Foreground = Avalonia.Media.Brushes.Gray, Margin = new Thickness(0, 8) });
        var shown = 0;
        for (var i = 0; i < _actions.Count; i++)
        {
            if (!Shown(_actions[i])) continue;
            shown++;
            _list.Children.Add(Row(i));
        }
        if (_actions.Count > 0 && shown == 0) _list.Children.Add(new TextBlock { Text = "No action matches the filter.", Foreground = Avalonia.Media.Brushes.Gray, Margin = new Thickness(0, 8) });
        _selectShown.IsEnabled = shown > 0;
        _deleteSelected.IsEnabled = _selected.Count > 0;
        _deleteSelected.Content = _selected.Count > 0 ? $"Delete selected ({_selected.Count})" : "Delete selected";
        _filterInfo.Text = _actions.Count == 0 ? string.Empty : shown == _actions.Count ? $"{_actions.Count} actions" : $"{shown} of {_actions.Count} shown";
        _use.IsEnabled = !string.IsNullOrWhiteSpace(_script.Text);
    }

    private Control Row(int i)
    {
        var action = _actions[i];
        var index = i;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("66,150,*,*,230,Auto"), MinHeight = 32, Margin = new Thickness(0, 1) };
        if (_replayActive && i == _step) row.Background = Avalonia.Media.Brushes.DarkSlateBlue;
        var pick = new CheckBox { Content = (i + 1).ToString(), IsChecked = _selected.Contains(i), Tag = "desk-select", VerticalAlignment = VerticalAlignment.Center, MinWidth = 30 };
        pick.IsCheckedChanged += (_, _) =>
        {
            if (pick.IsChecked == true) _selected.Add(index); else _selected.Remove(index);
            _deleteSelected.IsEnabled = _selected.Count > 0;
            _deleteSelected.Content = _selected.Count > 0 ? $"Delete selected ({_selected.Count})" : "Delete selected";
        };
        pick.AddHandler(Avalonia.Input.InputElement.PointerPressedEvent, (_, e) =>
        {
            if (!e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift) || _selected.Count == 0) return;
            var from = _selected.Where(n => n != index).DefaultIfEmpty(index).OrderBy(n => Math.Abs(n - index)).First();
            foreach (var n in Enumerable.Range(Math.Min(from, index), Math.Abs(from - index) + 1)) if (Shown(_actions[n])) _selected.Add(n);
            e.Handled = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(RenderRows);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var mark = _marks.TryGetValue(i, out var m) ? m : _replayActive && i == _step ? "▶" : string.Empty;
        var number = new StackPanel { Orientation = Orientation.Horizontal, Children = { pick, new TextBlock { Text = mark, VerticalAlignment = VerticalAlignment.Center, Tag = "desk-mark", Foreground = mark == "✗" ? Avalonia.Media.Brushes.IndianRed : Avalonia.Media.Brushes.LightGreen } } };
        row.Children.Add(number);

        // the kind: a button that flips the choice where there is one (equals/contains, tick/untick …)
        var flips = action.Kind is "expecttext" or "expectchecked" or "expectenabled" or "tick";
        var label = new Button { Content = action.Label, Tag = "desk-kind", MinHeight = 26, Margin = new Thickness(2, 0), IsEnabled = flips };
        if (flips) { ToolTip.SetTip(label, "Click to switch (equals ⇄ contains, ticked ⇄ not ticked …)"); label.Click += (_, _) => { _actions[index] = action with { Flag = !action.Flag, Raw = string.Empty }; Changed(structural: false); }; }
        Grid.SetColumn(label, 1); row.Children.Add(label);

        TextBox Field(int index, string text, string tag, string watermark, Action<string> set)
        {
            var box = new TextBox { Text = text, Tag = tag, Watermark = watermark, MinHeight = 26, Margin = new Thickness(2, 0) };
            box.TextChanged += (_, _) => { if (index >= _actions.Count || !box.IsEffectivelyVisible) return; set(box.Text ?? string.Empty); _writing = true; _script.Text = DesktopActions.ToScript(_actions); _writing = false; _use.IsEnabled = !string.IsNullOrWhiteSpace(_script.Text); };
            return box;
        }
        if (action.Kind is "code" or "comment")
        {
            var code = Field(index, action.Value, "desk-code", "line of code", t => _actions[index] = action with { Value = t, Raw = string.Empty, Kind = t.TrimStart().StartsWith("//") ? "comment" : "code" });
            Grid.SetColumn(code, 2); Grid.SetColumnSpan(code, 3); row.Children.Add(code);
        }
        else
        {
            if (action.TakesSelector)
            {
                var selector = Field(index, action.Selector, "desk-selector", "selector, e.g. id=btnSave", t => action = _actions[index] = _actions[index] with { Selector = t, Raw = string.Empty });
                Grid.SetColumn(selector, 2); row.Children.Add(selector);
            }
            if (action.TakesValue)
            {
                var value = Field(index, action.Value, "desk-value", action.Kind is "window" ? "window title" : action.Kind is "launch" ? "program" : action.ValueIsName ? "name" : "text", t => action = _actions[index] = _actions[index] with { Value = t, Raw = string.Empty });
                value.IsEnabled = action.Column.Length == 0;
                if (action.TakesSelector) Grid.SetColumn(value, 3); else { Grid.SetColumn(value, 2); Grid.SetColumnSpan(value, 2); }
                row.Children.Add(value);
            }
            if (action.CanBindColumn) { var box = ColumnBox(index, action); Grid.SetColumn(box, 4); row.Children.Add(box); }
        }
        var tools = Tools(index, action);
        Grid.SetColumn(tools, 5); row.Children.Add(tools);
        return row;
    }

    private Control ColumnBox(int index, DesktopAction action)
    {
        var column = new TextBox { Text = action.Column, Watermark = "request column", MinHeight = 26, MinWidth = 110, Tag = "desk-column", Margin = new Thickness(2, 0) };
        ToolTip.SetTip(column, "Take this value from a request column of the data row (e.g. customer) instead of the recorded text. Type a name that does not exist yet and a new column is added; empty = the recorded text");
        column.LostFocus += (_, _) =>
        {
            var value = (column.Text ?? string.Empty).Trim();
            if (value == action.Column) return;
            if (value.Length > 0 && _workbook?.RequestColumns is { } known && !known().Contains(value, StringComparer.OrdinalIgnoreCase)) BindToColumn(index, value);
            else _actions[index] = action with { Column = value, Raw = string.Empty };
            Changed(structural: false);
        };
        var choose = new Button { Content = "▾", MinHeight = 26, MinWidth = 28, Padding = new Thickness(4, 0), Tag = "desk-column-menu" };
        ToolTip.SetTip(choose, "Bind this value to a request column: a new one, an existing one, or back to the recorded text");
        choose.Click += (_, _) =>
        {
            var menu = new ContextMenu();
            MenuItem Entry(string header, Action act, string? tag = null) { var item = new MenuItem { Header = header, Tag = tag }; item.Click += (_, _) => { act(); Changed(structural: false); }; return item; }
            var suggested = UniqueColumnName(action);
            if (_workbook?.EnsureRequestColumn is not null) menu.Items.Add(Entry($"New column “{suggested}”", () => BindToColumn(index, suggested), "desk-column-new"));
            var existing = ExistingColumns();
            if (existing.Count > 0) menu.Items.Add(new Separator());
            foreach (var name in existing) menu.Items.Add(Entry((string.Equals(name, action.Column, StringComparison.OrdinalIgnoreCase) ? "✓ " : "") + name, () => _actions[index] = action with { Column = name, Raw = string.Empty }, "desk-column-existing"));
            if (action.Column.Length > 0) { menu.Items.Add(new Separator()); menu.Items.Add(Entry("Use the recorded text (no column)", () => _actions[index] = action with { Column = string.Empty, Raw = string.Empty }, "desk-column-none")); }
            if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "No request columns here: type a name in the box", IsEnabled = false });
            menu.Open(choose);
        };
        var box = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(choose, Dock.Right); box.Children.Add(choose); box.Children.Add(column);
        return box;
    }

    private Control Tools(int index, DesktopAction action)
    {
        Button Tool(string content, string tag, string tip, Action act) { var b = new Button { Content = content, MinHeight = 26, MinWidth = 28, Padding = new Thickness(6, 0), Margin = new Thickness(2, 0), Tag = tag }; ToolTip.SetTip(b, tip); b.Click += (_, _) => act(); return b; }
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(Tool("↑", "desk-up", "Move up", () => { if (index > 0) { (_actions[index - 1], _actions[index]) = (_actions[index], _actions[index - 1]); Changed(); } }));
        panel.Children.Add(Tool("↓", "desk-down", "Move down", () => { if (index < _actions.Count - 1) { (_actions[index + 1], _actions[index]) = (_actions[index], _actions[index + 1]); Changed(); } }));
        panel.Children.Add(Tool("✕", "desk-delete", "Delete this action", () => { _actions.RemoveAt(index); if (_replayActive && index < _step) _step--; Changed(); }));
        var add = Tool("＋", "desk-add", "Add an action after this one", () => { });
        add.Click += (_, _) =>
        {
            var menu = new ContextMenu();
            foreach (var (header, kind) in new[] { ("Click", "click"), ("Type text", "fill"), ("Text equals", "expecttext"), ("Is ticked", "expectchecked"), ("Is enabled", "expectenabled"), ("Is gone", "expectgone"), ("Keep text for response sheet", "capture"), ("Picture equals saved", "expectimage"), ("Window", "window"), ("Code line", "code") })
            {
                var item = new MenuItem { Header = header, Tag = "desk-add-" + kind };
                item.Click += (_, _) => { _actions.Insert(index + 1, NewAction(kind)); Changed(); };
                menu.Items.Add(item);
            }
            menu.Open(add);
        };
        panel.Children.Add(add);
        if (action.TakesSelector) panel.Children.Add(Tool("◎", "desk-repick", "Pick the control again: click it on screen", () => _ = PickOnScreenAsync(index)));
        panel.Children.Add(Tool("●", "desk-record-here", "Record new actions after this one", () => RecordAfter(index)));
        return panel;
    }

    /// <summary>Goes on recording after action <paramref name="index"/> (0-based): what is recorded is put in right after it.</summary>
    internal void RecordAfter(int index)
    {
        try
        {
            if (_recording) Stop();
            EnsureDriver();
            _insertAt = Math.Clamp(index + 1, 0, _actions.Count);
            BeginWatching();
        }
        catch (Exception ex) { _insertAt = null; _status.Text = "Cannot record: " + ex.Message; }
    }
}
