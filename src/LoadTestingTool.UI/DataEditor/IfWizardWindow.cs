using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using LoadTestingTool.Editing;
using LoadTestingTool.Execution;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>
/// The If wizard for a cell: "If … then … else if … then … else …". It writes <c>&lt;if(condition; then; condition; then; else)&gt;</c> (see <see cref="InlineIf"/>) and can read one back.
/// Every value box has a ＋ menu with the values a cell can use: other steps' results, request columns, the environment, shared and loop variables, secrets, generated values.
/// </summary>
public sealed class IfWizardWindow : Window
{
    private readonly DataEditorViewModel _editor;
    private readonly StackPanel _rows = new() { Spacing = 8 };
    private readonly TextBox _else = new() { Tag = "if-else", MinHeight = 32, Watermark = "empty (nothing)" };
    private readonly TextBlock _preview = new() { FontFamily = new FontFamily("Cascadia Mono,Consolas,monospace"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Tag = "if-preview" };
    private readonly TextBlock _problem = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Palette.Brush("#FF9AA8"), Tag = "if-problem" };
    private readonly List<(TextBox Condition, TextBox Value, Control Row)> _branches = [];
    private readonly StackPanel _samples = new() { Spacing = 4, Tag = "if-samples" };
    private readonly TextBlock _outcome = new() { FontSize = 13, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Tag = "if-outcome" };
    private readonly Dictionary<string, string> _sampleValues = new(StringComparer.OrdinalIgnoreCase);
    private string _sampleKey = string.Empty;

    public ValuePart? Result { get; private set; }
    /// <summary>The text the wizard would write now.</summary>
    public string CurrentText => Build();

    public IfWizardWindow(DataEditorViewModel editor, string? existingToken)
    {
        _editor = editor;
        Title = "If wizard"; Width = 880; Height = 560; MinWidth = 640; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Palette.Brush("#0B1626");

        var args = existingToken is { Length: > 5 } && InlineIf.Contains(existingToken) && existingToken.TrimStart().StartsWith("<if(", StringComparison.OrdinalIgnoreCase)
            ? InlineIf.Split(existingToken.Trim()[4..^2]) : [];
        var pairs = args.Count / 2;
        for (var i = 0; i < pairs; i++) AddBranch(args[2 * i], args[2 * i + 1]);
        if (_branches.Count == 0) AddBranch(string.Empty, string.Empty);
        _else.Text = args.Count % 2 == 1 && args.Count >= 3 ? args[^1] : string.Empty;
        _else.TextChanged += (_, _) => Refresh();

        var addBranch = new Button { Content = "＋ Else if", Tag = "if-add", MinHeight = 30 };
        addBranch.Click += (_, _) => { AddBranch(string.Empty, string.Empty); Refresh(); };
        var ok = new Button { Content = "OK", Classes = { "primary" }, MinHeight = 34, MinWidth = 90, Tag = "if-ok", IsDefault = true };
        var cancel = new Button { Content = "Cancel", MinHeight = 34, Tag = "if-cancel", IsCancel = true };
        ok.Click += (_, _) => { if (Problem() is { } p) { _problem.Text = p; return; } Result = new ValuePart(ValuePartKind.If, Build()); Close(Result); };
        cancel.Click += (_, _) => Close((ValuePart?)null);

        var elseRow = new Grid { ColumnDefinitions = new ColumnDefinitions("70,*,Auto") };
        elseRow.Children.Add(Label("Else"));
        Grid.SetColumn(_else, 1); elseRow.Children.Add(_else);
        var elsePlus = InsertButton(_else); Grid.SetColumn(elsePlus, 2); elseRow.Children.Add(elsePlus);

        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = "If … then … else", FontSize = 18, FontWeight = FontWeight.SemiBold, Foreground = Palette.Brush("#E3EDF9") });
        panel.Children.Add(Note("The first condition that is true gives its value; if none is, the Else value is used (or nothing). Write a condition like  <From_response_Login.status_r> eq PAID  (verbs: eq, ne, gt, lt, gte, lte, contains, empty, notempty… with and / or / not and brackets), or press Build… for the condition wizard. Values and conditions can use every ＋ source: step results, request columns, the environment, shared and loop variables, secrets and generated values. Put a value in \"double quotes\" if it contains a ; character."));
        panel.Children.Add(_rows);
        panel.Children.Add(addBranch);
        panel.Children.Add(elseRow);
        panel.Children.Add(Label("Written in the cell as"));
        panel.Children.Add(new Border { Padding = new Thickness(10, 8), BorderBrush = Palette.Brush("#22364F"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Child = _preview });
        panel.Children.Add(_problem);
        panel.Children.Add(Label("Try it — type sample values for what the cell reads"));
        panel.Children.Add(_samples);
        panel.Children.Add(_outcome);
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } });
        Content = new ScrollViewer { Content = panel };
        Refresh();
    }

    public static Task<ValuePart?> AskAsync(Window owner, DataEditorViewModel editor, string? existingToken)
        => new IfWizardWindow(editor, existingToken).ShowDialog<ValuePart?>(owner);

    private static TextBlock Label(string text) => new() { Text = text, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Palette.Brush("#8EA4BC"), VerticalAlignment = VerticalAlignment.Center };
    private static TextBlock Note(string text) => new() { Text = text, FontSize = 12, Foreground = Palette.Brush("#8EA4BC"), TextWrapping = TextWrapping.Wrap };

    private void AddBranch(string condition, string value)
    {
        var first = _branches.Count == 0;
        var cond = new TextBox { Text = condition, Watermark = "condition, e.g. <From_response_Login.status_r> eq PAID", MinHeight = 32, Tag = "if-condition" };
        var val = new TextBox { Text = value, Watermark = "value", MinHeight = 32, Tag = "if-value" };
        cond.TextChanged += (_, _) => Refresh(); val.TextChanged += (_, _) => Refresh();
        var build = new Button { Content = "Build…", MinHeight = 30, Tag = "if-build" };
        build.Click += async (_, _) =>
        {
            var built = await new ConditionBuilderWindow(_editor, null, cond.Text ?? string.Empty, "Build condition").ShowDialog<string?>(this);
            if (built is not null) cond.Text = built;
        };
        var remove = new Button { Content = "✕", MinHeight = 30, Tag = "if-remove" };
        ToolTip.SetTip(remove, "Remove this branch");
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("70,*,Auto,40,*,Auto,Auto"), Tag = "if-branch" };
        var label = Label(first ? "If" : "Else if");
        var then = new TextBlock { Text = "then", Margin = new Thickness(8, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = Palette.Brush("#8EA4BC") };
        grid.Children.Add(label);
        Grid.SetColumn(cond, 1); grid.Children.Add(cond);
        Grid.SetColumn(build, 2); grid.Children.Add(build);
        Grid.SetColumn(then, 3); grid.Children.Add(then);
        Grid.SetColumn(val, 4); grid.Children.Add(val);
        var plus = InsertButton(val); Grid.SetColumn(plus, 5); grid.Children.Add(plus);
        Grid.SetColumn(remove, 6); grid.Children.Add(remove);
        var entry = (cond, val, (Control)grid);
        _branches.Add(entry);
        _rows.Children.Add(grid);
        remove.Click += (_, _) =>
        {
            if (_branches.Count == 1) { cond.Text = string.Empty; val.Text = string.Empty; return; }
            var index = _branches.IndexOf(entry);
            _branches.Remove(entry); _rows.Children.Remove(grid);
            if (index == 0 && _branches.Count > 0) ((TextBlock)((Grid)_branches[0].Row).Children[0]).Text = "If";
            Refresh();
        };
    }

    /// <summary>A ＋ button that adds a value (any source a cell can read) at the caret of the box.</summary>
    private Button InsertButton(TextBox box)
    {
        var plus = new Button { Content = "＋", Tag = "if-insert", MinHeight = 30, MinWidth = 32, Margin = new Thickness(6, 0, 0, 0) };
        ToolTip.SetTip(plus, "Insert a value: a step's result, a request column, the environment, a variable, a secret, a generated value…");
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        var menu = new DrillDownMenu(RecordMenu.Root(_editor.MenuSources()), part =>
        {
            flyout.Hide();
            var text = box.Text ?? string.Empty;
            var start = Math.Clamp(Math.Min(box.SelectionStart, box.SelectionEnd), 0, text.Length);
            var end = Math.Clamp(Math.Max(box.SelectionStart, box.SelectionEnd), start, text.Length);
            box.Text = text[..start] + part.Raw + text[end..];
            box.CaretIndex = start + part.Raw.Length;
        });
        flyout.Content = menu;
        flyout.Opened += (_, _) => menu.Reset();
        plus.Flyout = flyout;
        return plus;
    }

    private string Build()
    {
        var args = new List<string>();
        foreach (var (condition, value, _) in _branches)
        {
            var c = (condition.Text ?? string.Empty).Trim();
            if (c.Length == 0) continue;
            args.Add(c); args.Add(Quote((value.Text ?? string.Empty).Trim()));
        }
        var other = (_else.Text ?? string.Empty).Trim();
        if (other.Length > 0 || args.Count == 0) args.Add(Quote(other));
        return "<if(" + string.Join("; ", args) + ")>";
    }

    /// <summary>A value with a bare ; or ) stays together when written in double quotes.</summary>
    private static string Quote(string value)
        => value.Length > 0 && !(value.Length >= 2 && value[0] == '"' && value[^1] == '"') && InlineIf.Split(value).Count > 1 ? "\"" + value + "\"" : value;

    private string? Problem()
    {
        var any = false;
        foreach (var (condition, _, _) in _branches)
        {
            var c = (condition.Text ?? string.Empty).Trim();
            if (c.Length == 0) continue;
            any = true;
            // references are filled in at run time; only the shape of the condition (verbs, brackets, and/or) can be checked here
            if (ConditionEvaluator.Check(System.Text.RegularExpressions.Regex.Replace(c, @"<From_[^>]*>", "x")) is { } wrong) return $"Condition '{c}': {wrong}";
        }
        return any ? null : "Write at least one condition.";
    }

    private void Refresh()
    {
        _preview.Text = Build();
        _problem.Text = Problem() is { } p && _branches.Any(b => (b.Condition.Text ?? string.Empty).Trim().Length > 0) ? p : string.Empty;
        RefreshTry();
    }

    private static readonly System.Text.RegularExpressions.Regex FromToken = new(@"<From_[^<>]*>", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private static readonly System.Text.RegularExpressions.Regex VariableToken = new(@"(?<![\w$])_([A-Za-z][A-Za-z0-9.\-]*)_(?![\w])");

    /// <summary>What the cell reads: the references (&lt;From_…&gt;) and variables (_name_) used by the conditions and values, in the order written.</summary>
    public IReadOnlyList<string> SampleNames()
    {
        var text = Build();
        var names = FromToken.Matches(text).Select(m => m.Value).ToList();
        names.AddRange(VariableToken.Matches(FromToken.Replace(text, " ")).Select(m => m.Value));
        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Gives a sample value to a reference or variable for "Try it" (tests and the sample boxes use this).</summary>
    public void SetSample(string name, string value) { _sampleValues[name] = value; RefreshTry(false); }

    /// <summary>The value the cell would get with the sample values, or why not.</summary>
    public string TryIt()
    {
        string Fill(string text) => _sampleValues.Aggregate(text, (t, pair) => t.Replace(pair.Key, pair.Value, StringComparison.OrdinalIgnoreCase));
        try { return Fill(InlineIf.Expand(Build(), Fill)); }
        catch (InvalidDataException ex) { return "(" + ex.Message + ")"; }
    }

    private void RefreshTry(bool rebuild = true)
    {
        var names = SampleNames();
        var key = string.Join("\n", names);
        if (rebuild && key != _sampleKey)
        {
            _sampleKey = key;
            _samples.Children.Clear();
            foreach (var name in names)
            {
                var box = new TextBox { Text = _sampleValues.GetValueOrDefault(name, string.Empty), Watermark = "sample value", MinHeight = 28, Tag = "if-sample:" + name };
                var captured = name;
                box.TextChanged += (_, _) => { _sampleValues[captured] = box.Text ?? string.Empty; RefreshTry(false); };
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("360,*") };
                row.Children.Add(new TextBlock { Text = name, FontFamily = new FontFamily("Cascadia Mono,Consolas,monospace"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0) });
                Grid.SetColumn(box, 1); row.Children.Add(box);
                _samples.Children.Add(row);
            }
        }
        var ready = _branches.Any(b => (b.Condition.Text ?? string.Empty).Trim().Length > 0) && Problem() is null;
        var result = ready ? TryIt() : string.Empty;
        _outcome.Text = !ready ? string.Empty : result.StartsWith('(') ? result : result.Length == 0 ? "→ (empty)" : "→ " + result;
    }
}
