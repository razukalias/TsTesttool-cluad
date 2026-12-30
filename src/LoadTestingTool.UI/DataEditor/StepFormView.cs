using System.Collections.Specialized;
using Avalonia;
using LoadTestingTool.Execution;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>How a step appears wherever its form is shown (alone from the tree, or expanded in a testcase's list).</summary>
public static class StepFormTemplates
{
    public static readonly IDataTemplate Form = new FuncDataTemplate<StepRowViewModel>((step, _) => step is null ? null : new StepFormView(step), false);
}

/// <summary>
/// One step as a vertical form: a labelled field for each config column, and beside it the step's template file with a
/// search box that marks every match orange ("id &amp; name" marks both).
/// </summary>
public sealed class StepFormView : UserControl
{
    private static readonly IBrush Card = Palette.Brush("#13233A");
    private static readonly IBrush Line = Palette.Brush("#22364F");
    private static readonly IBrush Muted = Palette.Brush("#8EA4BC");
    private static readonly IBrush Orange = Palette.Brush("#F6A623");
    private static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["steptype"] = "Type", ["stage"] = "Stage", ["enabled"] = "Enabled", ["async"] = "Run asynchronously", ["verb"] = "Verb", ["targeturl"] = "Target URL",
        ["templetsource"] = "Template", ["stoponfailure"] = "Stop on failure", ["contenttype"] = "Content type", ["timeout"] = "Timeout (s)", ["responsetimeout"] = "Response timeout (ms)",
        ["wait"] = "Wait before (ms or message)", ["expectedstatus"] = "Expected status", ["assert"] = "Assertions", ["responsecheck"] = "Response check", ["ignoreempty"] = "Ignore empty",
        ["assertonlyresponse"] = "Only response", ["manualtimeoutminutes"] = "Manual timeout (min)", ["parent"] = "Inside (parent)", ["condition"] = "Condition", ["stepconfig"] = "Step config",
    };

    private static readonly string[] Formats = ["JSON", "XML", "SQL", "GraphQL", "C# script", "Plain text"];
    private static readonly string[] ContentTypeChoices = ["application/json", "application/xml", "text/plain", "application/graphql", "application/x-www-form-urlencoded", "multipart/form-data", "application/octet-stream"];
    private static readonly HashSet<string> Known = new(["steptype", "stage", "enabled", "async", "stoponfailure", "verb", "targeturl", "contenttype", "templetsource", "expectedstatus", "timeout", "responsetimeout", "wait", "assert", "ignoreempty", "assertonlyresponse", "manualtimeoutminutes", "stepconfig", "parent", "condition"], StringComparer.OrdinalIgnoreCase);

    /// <summary>The fields each step type uses, in the order they are shown.</summary>
    private static string[] FieldsFor(string type)
    {
        // the three check columns (assert, assertonlyresponse, ignoreempty) are one drop-list in the form
        var raw = RawFieldsFor(type);
        if (!raw.Contains("assert")) return raw;
        return raw.Where(f => f is not ("ignoreempty" or "assertonlyresponse")).Select(f => f == "assert" ? "responsecheck" : f).ToArray();
    }

    private static string[] RawFieldsFor(string type) => type.Trim().ToLowerInvariant() switch
    {
        "graphql" or "caseql" => ["steptype", "parent", "stage", "enabled", "async", "stoponfailure", "targeturl", "templetsource", "expectedstatus", "timeout", "responsetimeout", "wait", "assert", "ignoreempty", "assertonlyresponse"],
        "call" => ["steptype", "parent", "stage", "enabled", "async", "stoponfailure"],
        "mail" => ["steptype", "parent", "stage", "enabled", "async", "stoponfailure", "timeout", "wait", "assert", "ignoreempty", "assertonlyresponse"],
        "queue" => ["steptype", "parent", "stage", "enabled", "async", "stoponfailure", "templetsource", "timeout", "wait", "assert", "ignoreempty", "assertonlyresponse"],
        "fileserver" => ["steptype", "parent", "stage", "enabled", "async", "stoponfailure", "templetsource", "timeout", "wait", "assert", "ignoreempty", "assertonlyresponse"],
        "program" => ["steptype", "parent", "stage", "enabled", "async", "stoponfailure", "templetsource", "timeout", "wait", "assert", "ignoreempty", "assertonlyresponse"],
        "websocket" => ["steptype", "parent", "stage", "enabled", "async", "stoponfailure", "targeturl", "templetsource", "timeout", "wait", "assert", "ignoreempty", "assertonlyresponse"],
        "sql" => ["steptype", "parent", "stage", "enabled", "async", "stoponfailure", "templetsource", "timeout", "wait", "assert", "ignoreempty", "assertonlyresponse"],
        "file" => ["steptype", "parent", "stage", "enabled", "async", "stoponfailure", "templetsource", "timeout", "wait", "assert", "ignoreempty", "assertonlyresponse"],
        "script" => ["steptype", "parent", "stage", "enabled", "async", "stoponfailure", "templetsource", "timeout", "wait"],
        "browser" or "desktop" or "webflow" => ["steptype", "parent", "stage", "enabled", "async", "stoponfailure", "templetsource", "timeout", "wait", "assert", "ignoreempty", "assertonlyresponse"],
        "actionmanual" => ["steptype", "parent", "stage", "enabled", "async", "stoponfailure", "manualtimeoutminutes"],
        "if" => ["steptype", "parent", "stage", "enabled", "async", "condition"],
        "while" or "poll" => ["steptype", "parent", "stage", "enabled", "async", "condition"],
        "for" or "foreach" => ["steptype", "parent", "stage", "enabled", "async"],
        _ => ["steptype", "parent", "stage", "enabled", "async", "stoponfailure", "verb", "targeturl", "contenttype", "templetsource", "expectedstatus", "timeout", "responsetimeout", "wait", "assert", "ignoreempty", "assertonlyresponse"],
    };

    private static bool IsControl(string type) => type.Trim().ToLowerInvariant() is "if" or "while" or "for" or "foreach" or "transaction" or "poll";

    private static bool UsesTemplate(string type) => !type.Trim().Equals("ActionManual", StringComparison.OrdinalIgnoreCase) && !IsControl(type);
    private static bool UsesHeaders(string type) => type.Trim().ToLowerInvariant() is not ("sql" or "program" or "fileserver" or "queue" or "mail" or "call" or "file" or "script" or "browser" or "desktop" or "webflow" or "actionmanual" or "if" or "while" or "for" or "foreach");

    private readonly StepRowViewModel _step;
    private readonly List<Action> _cleanup = [];
    private readonly List<Action> _fieldCleanup = [];
    private readonly StackPanel _settings = new() { Spacing = 8 };
    private TextBox? _templateBox;
    private readonly Border _typeCard = new();
    private LoopSettingsView? _loopView;
    private bool _stepConfigText;
    private Control? _templatePanel;
    private readonly ToggleButton _configTab = new();
    private readonly ToggleButton _templateTab = new();
    private bool _onTemplateTab, _onNotesTab;
    private readonly ToggleButton _notesTab = new();
    private Control? _notesPanel;
    private readonly ToggleButton _browserTab = new();
    private readonly Border _browserPanel = new() { IsVisible = false };
    private bool _onBrowserTab;
    /// <summary>The step types whose settings have a tab of their own in the step form (Recording / settings tabs inside): Browser, WebFlow, Desktop.</summary>
    private bool IsBrowserStep => _step.TypeText.Trim().ToLowerInvariant() is "browser" or "webflow" or "desktop";
    private string OwnTabName => _step.TypeText.Trim().ToLowerInvariant() switch { "desktop" => "Desktop", _ => "Web" };
    /// <summary>A Browser step's settings have a tab of their own (when the form has tabs at all); the Config tab does not show them.</summary>
    private bool BrowserHasOwnTab => IsBrowserStep && _step.Editor is not null;

    /// <summary>The Browser tab is showing.</summary>
    public bool ShowingBrowser => _onBrowserTab && _browserTab.IsVisible;

    /// <summary>Shows the Browser tab (Recording, Browser and Debug settings of a Browser step).</summary>
    public void ShowBrowser()
    {
        _onBrowserTab = true; _onTemplateTab = false; _onNotesTab = false;
        ApplyTab();
    }

    /// <summary>The template tab is showing (false: the config fields).</summary>
    public bool ShowingTemplate => _onTemplateTab && _templateTab.IsVisible;

    /// <summary>Switches between the config fields and the template.</summary>
    public void ShowTab(bool template)
    {
        _onTemplateTab = template; _onNotesTab = false; _onBrowserTab = false;
        ApplyTab();
    }

    /// <summary>The Notes tab is showing.</summary>
    public bool ShowingNotes => _onNotesTab && _notesPanel is not null;

    /// <summary>Shows the step's notes.</summary>
    public void ShowNotes()
    {
        _onNotesTab = true; _onTemplateTab = false; _onBrowserTab = false;
        ApplyTab();
    }

    private void ApplyTab()
    {
        var usesTemplate = UsesTemplate(_step.TypeText);
        _templateTab.IsVisible = _templatePanel is not null && usesTemplate;
        var onNotes = _onNotesTab && _notesPanel is not null;
        _browserTab.IsVisible = BrowserHasOwnTab;
        _browserTab.Content = OwnTabName;
        var onBrowser = _onBrowserTab && _browserTab.IsVisible && !onNotes;
        var onTemplate = _onTemplateTab && _templateTab.IsVisible && !onNotes && !onBrowser;
        _browserTab.IsChecked = onBrowser;
        _browserPanel.IsVisible = onBrowser;
        _configTab.IsChecked = !onTemplate && !onNotes && !onBrowser;
        _templateTab.IsChecked = onTemplate;
        _notesTab.IsChecked = onNotes;
        if (_templatePanel is not null) _templatePanel.IsVisible = onTemplate;
        if (_notesPanel is not null) { if (onNotes && !_notesPanel.IsVisible && _notesPanel is StepNotesView entering) entering.Refresh(); _notesPanel.IsVisible = onNotes; if (!onNotes && _notesPanel is StepNotesView leaving) leaving.Flush(); }
        LeftSide.IsVisible = !onTemplate && !onNotes && !onBrowser;
    }

    private Control LeftSide { get; set; } = new Border();
    private readonly TextEditor _editor = new();
    private readonly TermHighlighter _highlighter = new();
    private readonly TextBox _search = new() { Watermark = "Search: term1 & term2 …", MinWidth = 90 };
    private readonly TextBlock _matches = Text("", 11, Muted);
    private readonly TextBlock _title = Text("TEMPLATE", 11, Muted, bold: true);
    private readonly TextBlock _status = Text("", 11, Muted);
    private readonly ComboBox _format = new() { ItemsSource = Formats, MinWidth = 90 };
    private TemplateDraft? _draft;   // the template file shown (shared with other forms and the Template editor window), null while the step names none
    private bool _loading;

    public StepFormView(StepRowViewModel step)
    {
        _step = step;
        var editor = step.Editor;
        BuildSettings();

        var left = new StackPanel { Spacing = 12 };
        LeftSide = left;
        left.Children.Add(CardOf(_settings));
        _typeCard.Child = null;
        left.Children.Add(_typeCard);

        // two tabs: the step's config fields, and its template (the editor and its tools); a step type without a template has only the first
        var host = new Grid();
        host.Children.Add(left);
        if (editor is not null)
        {
            _templatePanel = BuildTemplatePanel();
            host.Children.Add(_templatePanel);
            _configTab.Content = "Config"; _configTab.Tag = "step-tab-config"; _configTab.Padding = new Thickness(14, 5);
            _templateTab.Content = "Template"; _templateTab.Tag = "step-tab-template"; _templateTab.Padding = new Thickness(14, 5);
            _notesPanel = new StepNotesView(step, editor.Notes) { IsVisible = false };
            host.Children.Add(_notesPanel);
            _notesTab.Content = "Notes"; _notesTab.Tag = "step-tab-notes"; _notesTab.Padding = new Thickness(14, 5);
            _notesTab.Click += (_, _) => ShowNotes();
            host.Children.Add(_browserPanel);
            _browserTab.Content = "Browser"; _browserTab.Tag = "step-tab-browser"; _browserTab.Padding = new Thickness(14, 5); _browserTab.IsVisible = false;
            _browserTab.Click += (_, _) => ShowBrowser();
            _configTab.Click += (_, _) => ShowTab(false);
            _templateTab.Click += (_, _) => ShowTab(true);
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 0, 10), Children = { _configTab, _templateTab, _browserTab, _notesTab, LoadTestingTool.UI.Manual.ManualHelp.IconButton(() => TopLevel.GetTopLevel(this) as Window, () => ShowingTemplate ? "template-editor" : StepTypeSection.ManualTarget(_step.TypeText.Trim().ToLowerInvariant()), "Open the manual at this step type: its settings, examples and use cases") } };
            DockPanel.SetDock(bar, Dock.Top);
            Content = new DockPanel { Children = { bar, host } };
        }
        else Content = host;
        UpdateTypeParts();

        NotifyCollectionChangedEventHandler follow = (_, e) =>
        {
            if (e.Action != NotifyCollectionChangedAction.Replace) return;
            if (e.NewStartingIndex == _step.CellOf("steptype")) Avalonia.Threading.Dispatcher.UIThread.Post(() => { BuildSettings(); UpdateTypeParts(); });
            else if (e.NewStartingIndex == _step.CellOf("templetsource") && _step.Editor is not null) LoadTemplate();
        };
        _step.Cells.CollectionChanged += follow;
        _cleanup.Add(() => _step.Cells.CollectionChanged -= follow);
        if (editor is not null)
        {
            // Save takes a template name still being typed in the Template field (the editor's Save writes the template files itself)
            Action withWorkbook = () => { if (_templatePanel is not null && UsesTemplate(_step.TypeText)) CommitTypedName(); };
            editor.SavingWorkbook += withWorkbook;
            _cleanup.Add(() => editor.SavingWorkbook -= withWorkbook);
            // the same template edited in another form or in the Template editor window, saved, discarded or changed on disk
            Action<TemplateDraft, object?> draftChanged = (draft, by) =>
            {
                if (by == this || _draft is null || _templatePanel is null || !string.Equals(draft.Path, _draft.Path, StringComparison.OrdinalIgnoreCase)) return;
                if (editor.Templates.Find(_draft.Relative) != _draft) { LoadTemplate(); return; }   // discarded: read again
                if ((_editor.Text ?? string.Empty) != draft.Text)
                {
                    _loading = true;
                    try { var caret = _editor.CaretOffset; _editor.Text = draft.Text; _editor.CaretOffset = Math.Min(caret, draft.Text.Length); }
                    finally { _loading = false; }
                    UpdateSearch();
                }
                UpdateDirty();
            };
            Action stateChanged = () => { if (_templatePanel is not null) UpdateDirty(); };
            editor.Templates.Changed += draftChanged;
            editor.Templates.StateChanged += stateChanged;
            _cleanup.Add(() => { editor.Templates.Changed -= draftChanged; editor.Templates.StateChanged -= stateChanged; });
        }
        DetachedFromVisualTree += (_, _) => { foreach (var undo in _cleanup.Concat(_fieldCleanup)) undo(); _cleanup.Clear(); _fieldCleanup.Clear(); };
    }

    // ---- step settings -------------------------------------------------------------------------

    private void BuildSettings()
    {
        foreach (var undo in _fieldCleanup) undo();
        _fieldCleanup.Clear();
        _settings.Children.Clear();
        var type = _step.TypeText;

        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*") };
        var settingsTitle = new StackPanel { Orientation = Orientation.Horizontal, Children = { Text("STEP SETTINGS", 11, Muted, bold: true, vertical: VerticalAlignment.Center) } };
        if (IsControl(type) && StepTypeGuide.Icon(type, () => _step.Value("stepconfig"), example => _step.Write("stepconfig", example)) is { } controlGuide) settingsTitle.Children.Add(controlGuide);
        if (StepTypeGuide.ExampleLink(type) is { } exampleLink) settingsTitle.Children.Add(exampleLink);
        head.Children.Add(settingsTitle);
        _settings.Children.Add(head);
        _settings.Children.Add(NameField());

        foreach (var title in FieldsFor(type)) _settings.Children.Add(Field(title));
        var shown = new HashSet<string>(FieldsFor(type), StringComparer.OrdinalIgnoreCase);
        var others = (_step.Editor?.StepColumns ?? []).Where(c => !Known.Contains(c.Title) && !shown.Contains(c.Title) && !c.Title.StartsWith("header_", StringComparison.OrdinalIgnoreCase) && !LegacyColumns.IsLegacy(c.Title)).ToList();
        if (others.Count > 0)
        {
            _settings.Children.Add(Text("OTHER COLUMNS", 11, Muted, bold: true));
            foreach (var column in others) _settings.Children.Add(Field(column.Title));
        }
        if (UsesHeaders(type)) _settings.Children.Add(HeadersSection());
        if (!IsControl(type) && !type.Trim().Equals("ActionManual", StringComparison.OrdinalIgnoreCase)) _settings.Children.Add(new OutputVariablesView(_step));
        _loopView = null;
        if (type.Trim().ToLowerInvariant() is "for" or "foreach" or "while" or "transaction" or "poll") _settings.Children.Add(_loopView = new LoopSettingsView(_step, type.Trim().ToLowerInvariant() switch { "for" => "For", "foreach" => "ForEach", "transaction" => "Transaction", "poll" => "Poll", _ => "While" }, Follow));
        if (IsControl(type)) _settings.Children.Add(new ControlOutputView(_step, !type.Trim().ToLowerInvariant().Equals("if") && !type.Trim().ToLowerInvariant().Equals("transaction")));
        _settings.Children.Add(RawConfig());
        if (_step.Editor is { } owner)
        {
            var data = new Button { Content = "Data columns of this step →", Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            ToolTip.SetTip(data, "Open the Data tab narrowed to this step's request and response columns");
            data.Click += (_, _) => owner.SelectStepNamed(_step.CurrentName, showSettings: false);
            _settings.Children.Add(data);
        }
    }

    private Control NameField()
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("120,*") };
        row.Children.Add(StepFieldHelp.Labelled(Text("Name", 12, Muted, vertical: VerticalAlignment.Center), StepFieldHelp.TextFor("stepname")));
        var box = new TextBox { Text = _step.Cells[0], HorizontalAlignment = HorizontalAlignment.Stretch };
        var committing = false;
        void Commit()
        {
            if (committing) return;   // Enter and the focus loss that follows must not rename twice
            var value = (box.Text ?? string.Empty).Trim();
            if (value == _step.Cells[0]) { if (box.Text != value) box.Text = value; return; }
            committing = true;
            try { _step.Cells[0] = value; }
            finally { committing = false; }
        }
        box.LostFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } else if (e.Key == Key.Escape) { box.Text = _step.Cells[0]; e.Handled = true; } };
        NotifyCollectionChangedEventHandler follow = (_, e) => { if (e.Action == NotifyCollectionChangedAction.Replace && e.NewStartingIndex == 0 && box.Text != _step.Cells[0]) box.Text = _step.Cells[0]; };
        _step.Cells.CollectionChanged += follow;
        _fieldCleanup.Add(() => _step.Cells.CollectionChanged -= follow);
        Grid.SetColumn(box, 1);
        row.Children.Add(box);
        return row;
    }

    /// <summary>One config column by header: a check box, a drop-down, or a text box depending on what the column holds.</summary>
    private Control Field(string title)
    {
        var label = Labels.GetValueOrDefault(title, title.StartsWith("header_", StringComparison.OrdinalIgnoreCase) ? "Header " + title[7..] : title);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("120,*") };
        row.Children.Add(StepFieldHelp.Labelled(Text(label, 12, Muted, vertical: VerticalAlignment.Center), StepFieldHelp.TextFor(title), title));
        if (title == "responsecheck") { var rc = ResponseCheckBox(); Grid.SetColumn(rc, 1); row.Children.Add(rc); return row; }
        if (title == "parent") { var pb = ParentBox(); Grid.SetColumn(pb, 1); row.Children.Add(pb); return row; }
        Control input;
        var options = title.Equals("contenttype", StringComparison.OrdinalIgnoreCase) ? ContentTypeChoices : StepOptions.For(title)?.ToArray();
        var current = _step.Value(title);
        if (title.ToLowerInvariant() is "enabled" or "async" or "stoponfailure" or "assert" or "assertonlyresponse" or "ignoreempty")
        {
            var check = new CheckBox { IsChecked = !(current.Trim().ToLowerInvariant() is "false" or "0" or "no" or "off") && (current.Length > 0 || title is "enabled" or "stoponfailure" or "assert") };
            check.IsCheckedChanged += (_, _) => _step.Write(title, check.IsChecked == true ? "True" : "False");
            input = check;
        }
        else if (options is not null)
        {
            var choices = options.ToList();
            var isType = title.Equals("steptype", StringComparison.OrdinalIgnoreCase);
            // the step type list shows Web for Browser and WebFlow; choosing Web writes Browser, and a step that is already Web keeps what it is
            string Shown(string v) => isType ? StepOptions.ShownType(v) : v;
            current = Shown(current);
            if (isType && !current.Trim().Equals("ActionManual", StringComparison.OrdinalIgnoreCase)) choices.RemoveAll(c => c.Equals("ActionManual", StringComparison.OrdinalIgnoreCase));
            if (current.Length > 0 && !choices.Contains(current, StringComparer.OrdinalIgnoreCase)) choices.Add(current);
            var box = new ComboBox { ItemsSource = choices, HorizontalAlignment = HorizontalAlignment.Stretch, SelectedItem = choices.FirstOrDefault(c => string.Equals(c, current, StringComparison.OrdinalIgnoreCase)) };
            box.SelectionChanged += (_, _) => { if (box.SelectedItem is string chosen && !string.Equals(chosen, Shown(_step.Value(title)), StringComparison.OrdinalIgnoreCase)) _step.Write(title, isType ? StepOptions.StoredType(chosen) : chosen); };
            input = box;
            Follow(title, v => { v = Shown(v); if (v != (box.SelectedItem as string ?? string.Empty)) box.SelectedItem = choices.FirstOrDefault(c => string.Equals(c, v, StringComparison.OrdinalIgnoreCase)); });
        }
        else
        {
            var box = new TextBox { Text = current, HorizontalAlignment = HorizontalAlignment.Stretch };
            void Commit() { var value = box.Text ?? string.Empty; if (value != _step.Value(title)) _step.Write(title, value); }
            box.LostFocus += (_, _) => Commit();
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } else if (e.Key == Key.Escape) { box.Text = _step.Value(title); e.Handled = true; } };
            input = box;
            Follow(title, v => { if (box.Text != v) box.Text = v; });
            if (_step.Editor is { } valueSource && (title.Equals("condition", StringComparison.OrdinalIgnoreCase) || (title.Equals("stepconfig", StringComparison.OrdinalIgnoreCase) && IsControl(_step.TypeText))))
            {
                // "Insert value from a step…": puts <From_response_Step.path_r> at the cursor, so nobody has to type the reference
                var pick = new Button { Content = "Insert value from a step…", Margin = new Thickness(6, 0, 0, 0), Tag = "insert-response-value" };
                ToolTip.SetTip(pick, "Choose a status code, response field or header of another step; its reference is inserted at the cursor");
                pick.Click += async (_, _) =>
                {
                    if (TopLevel.GetTopLevel(this) is not Window owner) return;
                    var chosen = await new ResponseValuePicker(valueSource, _step.CurrentName).ShowDialog<string?>(owner);
                    if (chosen is null) return;
                    var text = box.Text ?? string.Empty;
                    var start = Math.Clamp(Math.Min(box.SelectionStart, box.SelectionEnd), 0, text.Length);
                    var end = Math.Clamp(Math.Max(box.SelectionStart, box.SelectionEnd), start, text.Length);
                    box.Text = text[..start] + chosen + text[end..];
                    box.CaretIndex = start + chosen.Length;
                    Commit();
                };
                var buttons = new StackPanel { Orientation = Orientation.Horizontal };
                void Build(string key, string label, string tag, string tip)
                {
                    var wizard = new Button { Content = label, Margin = new Thickness(6, 0, 0, 0), Tag = tag };
                    ToolTip.SetTip(wizard, tip);
                    wizard.Click += async (_, _) =>
                    {
                        if (TopLevel.GetTopLevel(this) is not Window owner) return;
                        var existing = key == "condition" ? box.Text ?? string.Empty : ControlStepSettings.Read(box.Text).GetValueOrDefault(key, string.Empty);
                        var built = await new ConditionBuilderWindow(valueSource, _step.CurrentName, existing, label.TrimEnd('…')).ShowDialog<string?>(owner);
                        if (built is null) return;
                        box.Text = key == "condition" ? built : ControlStepSettings.WithKey(box.Text, key, built);
                        Commit();
                    };
                    buttons.Children.Add(wizard);
                }
                if (title.Equals("condition", StringComparison.OrdinalIgnoreCase)) Build("condition", "Build condition…", "build-condition", "Build the condition row by row: values, verbs, and / or / xor / not and brackets");
                if (title.Equals("condition", StringComparison.OrdinalIgnoreCase))
                {
                    // a C# condition (starts with cs:) can get variables: var name = "_column_"; in front, the expression becomes a return
                    var addVariable = new Button { Content = "Add variable…", Margin = new Thickness(6, 0, 0, 0), Tag = "condition-add-variable", IsVisible = ConditionScript.IsScript(box.Text) };
                    ToolTip.SetTip(addVariable, "For a C# condition (cs:): adds  var name = \"_column_\";  in front, filled from a request column or a value of an earlier step");
                    box.TextChanged += (_, _) => addVariable.IsVisible = ConditionScript.IsScript(box.Text);
                    addVariable.Click += async (_, _) =>
                    {
                        if (TopLevel.GetTopLevel(this) is not Window owner) return;
                        var chosen = await new ScriptVariableWindow(valueSource.MenuSources().RequestHeaders, valueSource.ReferenceTargets(_step.CurrentName), box.Text ?? string.Empty).ShowDialog<(string Name, string Placeholder)?>(owner);
                        if (chosen is not { } pick) return;
                        box.Text = ConditionScript.WithVariable(box.Text ?? string.Empty, pick.Name, pick.Placeholder);
                        Commit();
                    };
                    buttons.Children.Add(addVariable);
                }
                else if (_step.TypeText is "For" or "ForEach")
                {
                    Build("stopwhen", "Stop when…", "stop-when", "A condition checked after every round; when it holds, the loop ends");
                    Build("skipwhen", "Skip when…", "skip-when", "A condition checked before every round; when it holds, that round is skipped");
                }
                buttons.Children.Add(pick);
                var withButton = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                withButton.Children.Add(box);
                Grid.SetColumn(buttons, 1);
                withButton.Children.Add(buttons);
                input = withButton;
            }
            else if (title.ToLowerInvariant() is "targeturl" or "wait" or "expectedstatus")
                input = WithValueTools(box, Commit, title.Equals("expectedstatus", StringComparison.OrdinalIgnoreCase) ? StatusChoices : title.Equals("wait", StringComparison.OrdinalIgnoreCase) ? WaitChoices : null, picker: !title.Equals("expectedstatus", StringComparison.OrdinalIgnoreCase));
        }
        if (title.Equals("templetsource", StringComparison.OrdinalIgnoreCase) && _step.Editor is not null && input is TextBox templateBox)
        {
            _templateBox = templateBox;
            var browse = new Button { Content = "Browse…", Margin = new Thickness(6, 0, 0, 0) };
            ToolTip.SetTip(browse, "Pick a template from the Templates folder");
            browse.Click += async (_, _) => await BrowseTemplateAsync(templateBox);
            var create = new Button { Content = "New…", Margin = new Thickness(6, 0, 0, 0) };
            ToolTip.SetTip(create, "Create a new template and choose its name");
            create.Click += async (_, _) => await NewTemplateAsync(templateBox);
            var pair = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            pair.Children.Add(templateBox);
            Grid.SetColumn(browse, 1);
            pair.Children.Add(browse);
            Grid.SetColumn(create, 2);
            pair.Children.Add(create);
            input = pair;
        }
        Grid.SetColumn(input, 1);
        row.Children.Add(input);
        if (LoadTestingTool.Editing.StepFieldRules.Covers(title)) AddFieldHint(row, input, title, current);
        return row;
    }

    /// <summary>Marks a numeric or status field that the runner would misread and says in a line what it will do with the value.</summary>
    private void AddFieldHint(Grid row, Control input, string title, string initial)
    {
        row.RowDefinitions = new RowDefinitions("Auto,Auto");
        var hint = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 2, 0, 0) };
        Grid.SetRow(hint, 1);
        Grid.SetColumn(hint, 1);
        row.Children.Add(hint);
        void Refresh(string value)
        {
            var check = LoadTestingTool.Editing.StepFieldRules.Check(title, value);
            hint.Text = (check.State == LoadTestingTool.Editing.FieldState.Warning ? "⚠ " : "ⓘ ") + check.Message;
            hint.IsVisible = check.State != LoadTestingTool.Editing.FieldState.Ok;
            hint.Foreground = Palette.Brush(check.State == LoadTestingTool.Editing.FieldState.Warning ? "#F6C76B" : "#8FA3BF");
            if (input is TextBox box)
            {
                if (check.State == LoadTestingTool.Editing.FieldState.Warning) box.BorderBrush = Palette.Brush("#F6C76B");
                else box.ClearValue(TextBox.BorderBrushProperty);
            }
        }
        Refresh(initial);
        if (input is TextBox typed) typed.TextChanged += (_, _) => Refresh(typed.Text ?? string.Empty);
        Follow(title, Refresh);
    }

    /// <summary>Asks for a name (a folder like requests/create.json is fine), points the step at it and opens the editor ready to write it.</summary>
    private async Task NewTemplateAsync(TextBox box)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || _step.Editor is not { } editor) return;
        var extension = NewTemplatePath()[(NewTemplatePath().LastIndexOf('.'))..];
        var suggestion = Source.Length > 0 ? Source : NewTemplatePath();
        var name = await AskNameAsync(owner, suggestion, extension);
        if (name is null) return;
        try { TemplateEditorWindow.ResolveInside(editor.TemplatesFolder, name); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { SetStatus(ex.Message, true); return; }
        box.Text = name;
        _step.Write("templetsource", name);
        SetStatus(File.Exists(Path.Combine(editor.TemplatesFolder, name)) ? $"{name} already exists and is now this step's template." : $"New template {name}: write it, then Save to create the file.", false, "#39D39B");
    }

    private static async Task<string?> AskNameAsync(Window owner, string suggestion, string extension)
    {
        var input = new TextBox { Text = suggestion, MinWidth = 340 };
        var error = new TextBlock { FontSize = 11, Foreground = Palette.Brush("#FF7A7A") };
        var ok = new Button { Content = "Create", Classes = { "accent" } };
        var cancel = new Button { Content = "Cancel", Margin = new Thickness(0, 0, 8, 0) };
        var dialog = new Window
        {
            Title = "New template", SizeToContent = SizeToContent.WidthAndHeight, WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false, Background = Palette.Brush("#0B1626"),
            Content = new StackPanel
            {
                Margin = new Thickness(20), Spacing = 8,
                Children =
                {
                    Text("Template name", 14, Palette.Brush("#E3EDF9"), bold: true),
                    Text("Relative to the Templates folder. Use a folder to organise, for example requests/create.json. A missing extension is added.", 11, Muted),
                    input, error,
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } }
                }
            }
        };
        string? result = null;
        void Accept()
        {
            var name = (input.Text ?? string.Empty).Trim().Replace('\\', '/').TrimStart('/');
            if (name.Length == 0 || name.EndsWith('/') || name.Split('/').Any(part => part is "" or "." or ".."))
            { error.Text = "Enter a file name, optionally inside folders."; return; }
            if (name.IndexOfAny(Path.GetInvalidPathChars()) >= 0) { error.Text = "That name has characters a file cannot have."; return; }
            if (!Path.HasExtension(name)) name += extension;
            result = name;
            dialog.Close();
        }
        ok.Click += (_, _) => Accept();
        cancel.Click += (_, _) => dialog.Close();
        input.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Accept(); e.Handled = true; } };
        await dialog.ShowDialog(owner);
        return result;
    }

    /// <summary>Opens the picker in the Templates folder; a file from elsewhere is copied into it so the runner can find it.</summary>
    private async Task BrowseTemplateAsync(TextBox box)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || _step.Editor is not { } editor) return;
        try
        {
            var folder = editor.TemplatesFolder;
            Directory.CreateDirectory(folder);
            var start = await top.StorageProvider.TryGetFolderFromPathAsync(folder);
            var picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose a template", SuggestedStartLocation = start, AllowMultiple = false });
            if (picked.Count == 0 || picked[0].TryGetLocalPath() is not { } path) return;
            var relative = Path.GetRelativePath(folder, path);
            var note = string.Empty;
            if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            {
                var name = Path.GetFileName(path);
                var target = Path.Combine(folder, name);
                for (var n = 2; File.Exists(target); n++) target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)}{n}{Path.GetExtension(name)}");
                File.Copy(path, target);
                relative = Path.GetFileName(target);
                note = $"Copied into the Templates folder as {relative}.";
            }
            relative = relative.Replace('\\', '/');
            box.Text = relative;
            _step.Write("templetsource", relative);
            if (note.Length > 0) SetStatus(note, false, "#39D39B");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus(ex.Message, true); }
    }

    /// <summary>The HTTP headers this step sends: those with a value in its row. Empty ones stay hidden until added.</summary>
    private static readonly string[] CommonHeaders = ["Accept", "Accept-Language", "Authorization", "Cache-Control", "Content-Language", "If-Match", "If-None-Match", "User-Agent", "X-Api-Key", "X-Correlation-Id", "X-Request-Id"];
    private static readonly (string Label, string Text)[] StatusChoices = [("200 OK", "200"), ("201 Created", "201"), ("202 Accepted", "202"), ("204 No Content", "204"), ("400 Bad Request", "400"), ("401 Unauthorized", "401"), ("403 Forbidden", "403"), ("404 Not Found", "404"), ("409 Conflict", "409"), ("500 Server Error", "500"), ("Any 2xx", "2xx"), ("200 to 299", "200-299")];
    private static readonly (string Label, string Text)[] WaitChoices = [("No wait", ""), ("500 ms", "500"), ("1 second", "1000"), ("5 seconds", "5000"), ("Ask a person to confirm", "Please confirm to continue")];

    /// <summary>
    /// A text box with a small value picker (inserts a reference to a value of an earlier step at the cursor) and, when given, a ▾ list of ready-made values.
    /// </summary>
    private Control WithValueTools(TextBox box, Action commit, (string Label, string Text)[]? presets = null, bool picker = true, string? pickerTag = "insert-response-value")
    {
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        if (picker && _step.Editor is { } source)
        {
            var pick = new Button { Content = "ƒx", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 2), Tag = pickerTag };
            ToolTip.SetTip(pick, "Insert a value from a step: a status code, response field or header of another step, a data column or a generated value");
            pick.Click += async (_, _) =>
            {
                if (TopLevel.GetTopLevel(this) is not Window owner) return;
                var chosen = await new ResponseValuePicker(source, _step.CurrentName).ShowDialog<string?>(owner);
                if (chosen is null) return;
                var text = box.Text ?? string.Empty;
                var start = Math.Clamp(Math.Min(box.SelectionStart, box.SelectionEnd), 0, text.Length);
                var end = Math.Clamp(Math.Max(box.SelectionStart, box.SelectionEnd), start, text.Length);
                box.Text = text[..start] + chosen + text[end..];
                box.CaretIndex = start + chosen.Length;
                commit();
            };
            tools.Children.Add(pick);
            var variable = new Button { Content = "𝑥", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 2), Tag = "insert-variable" };
            ToolTip.SetTip(variable, "Insert a variable: the environment, a shared or step request value, a loop variable, a secret or setting");
            var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
            var menu = new DrillDownMenu(RecordMenu.Variables(source.MenuSources()), part =>
            {
                flyout.Hide();
                var text = box.Text ?? string.Empty;
                var start = Math.Clamp(Math.Min(box.SelectionStart, box.SelectionEnd), 0, text.Length);
                var end = Math.Clamp(Math.Max(box.SelectionStart, box.SelectionEnd), start, text.Length);
                box.Text = text[..start] + part.Raw + text[end..];
                box.CaretIndex = start + part.Raw.Length;
                commit();
            });
            flyout.Content = menu;
            flyout.Opened += (_, _) => menu.Reset();
            variable.Flyout = flyout;
            tools.Children.Add(variable);
        }
        if (presets is not null)
        {
            var list = new Button { Content = "▾", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 2), Tag = "value-presets" };
            ToolTip.SetTip(list, "Choose a ready-made value");
            var menu = new MenuFlyout();
            foreach (var (label, text) in presets)
            {
                var item = new MenuItem { Header = label };
                item.Click += (_, _) => { box.Text = text; commit(); };
                menu.Items.Add(item);
            }
            list.Flyout = menu;
            tools.Children.Add(list);
        }
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(box);
        Grid.SetColumn(tools, 1);
        grid.Children.Add(tools);
        return grid;
    }

    private Control HeadersSection()
    {
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        panel.Children.Add(Text("HEADERS", 11, Muted, bold: true));
        var headers = (_step.Editor?.StepColumns ?? []).Where(c => c.Title.StartsWith("header_", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var column in headers.Where(c => _step.Value(c.Title).Trim().Length > 0))
        {
            var title = column.Title;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("100,*,Auto") };
            row.Children.Add(Text(title[7..], 12, Muted, vertical: VerticalAlignment.Center));
            var box = new TextBox { Text = _step.Value(title), HorizontalAlignment = HorizontalAlignment.Stretch };
            void Commit()
            {
                var value = box.Text ?? string.Empty;
                if (value == _step.Value(title)) return;
                _step.Write(title, value);
                if (value.Trim().Length == 0) Avalonia.Threading.Dispatcher.UIThread.Post(BuildSettings);
            }
            box.LostFocus += (_, _) => Commit();
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
            Follow(title, v => { if (box.Text != v) box.Text = v; });
            var remove = new Button { Content = "✕", Margin = new Thickness(6, 0, 0, 0) };
            ToolTip.SetTip(remove, "Remove this header from the step (the value is cleared; the column stays for other steps)");
            remove.Click += (_, _) => { _step.Write(title, string.Empty); Avalonia.Threading.Dispatcher.UIThread.Post(BuildSettings); };
            var boxWithTools = WithValueTools(box, Commit);
            Grid.SetColumn(boxWithTools, 1); row.Children.Add(boxWithTools);
            Grid.SetColumn(remove, 2); row.Children.Add(remove);
            panel.Children.Add(row);
        }
        if (!headers.Any(c => _step.Value(c.Title).Trim().Length > 0)) panel.Children.Add(Text("No headers on this step.", 11, Muted));

        var unused = headers.Where(c => _step.Value(c.Title).Trim().Length == 0).Select(c => c.Title[7..]).ToList();
        var name = new AutoCompleteBox { ItemsSource = unused.Concat(CommonHeaders.Where(h => !headers.Any(c => c.Title[7..].Equals(h, StringComparison.OrdinalIgnoreCase)))).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), MinimumPrefixLength = 0, Watermark = "Header name", HorizontalAlignment = HorizontalAlignment.Stretch };
        name.GotFocus += (_, _) => name.IsDropDownOpen = true;
        var value = new TextBox { Watermark = "Value", HorizontalAlignment = HorizontalAlignment.Stretch };
        var add = new Button { Content = "＋ Add", Margin = new Thickness(6, 0, 0, 0) };
        var message = Text("", 11, Palette.Brush("#FF7A7A"));
        message.TextWrapping = TextWrapping.Wrap;
        add.Click += (_, _) =>
        {
            var wanted = (name.Text ?? string.Empty).Trim();
            if (wanted.StartsWith("header_", StringComparison.OrdinalIgnoreCase)) wanted = wanted[7..];
            if (wanted.Length == 0 || wanted.Any(char.IsWhiteSpace) || wanted.Contains(':')) { message.Text = "Enter a header name without spaces, for example Authorization."; return; }
            if ((value.Text ?? string.Empty).Trim().Length == 0) { message.Text = "Enter a value: a header without a value is not sent."; return; }
            var existing = headers.FirstOrDefault(c => c.Title[7..].Equals(wanted, StringComparison.OrdinalIgnoreCase))?.Title;
            _step.Write(existing ?? "header_" + wanted, value.Text!);
            Avalonia.Threading.Dispatcher.UIThread.Post(BuildSettings);
        };
        var addRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,Auto") };
        value.Margin = new Thickness(6, 0, 0, 0);
        addRow.Children.Add(name); Grid.SetColumn(value, 1); addRow.Children.Add(value); Grid.SetColumn(add, 2); addRow.Children.Add(add);
        panel.Children.Add(addRow);
        panel.Children.Add(message);
        return panel;
    }

    // ---- response check: one choice sets assert, assertonlyresponse and ignoreempty ----------------

    private static readonly (string Text, string Assert, string Only, string Empty)[] ResponseChecks =
    [
        ("Strict: every response field must have an expected column", "True", "False", "False"),
        ("Strict, but unlisted empty fields are fine", "True", "False", "True"),
        ("Only the fields I list (other response fields are ignored)", "True", "True", "False"),
        ("No checks (only the status is checked)", "False", "False", "False"),
    ];

    private static bool On(string value, bool whenEmpty) => value.Trim().Length == 0 ? whenEmpty : !(value.Trim().ToLowerInvariant() is "false" or "0" or "no" or "off");

    private int CurrentResponseCheck()
    {
        if (!On(_step.Value("assert"), true)) return 3;
        if (On(_step.Value("assertonlyresponse"), false)) return 2;
        return On(_step.Value("ignoreempty"), false) ? 1 : 0;
    }

    private Control ResponseCheckBox()
    {
        var box = new ComboBox { ItemsSource = ResponseChecks.Select(c => c.Text).ToList(), HorizontalAlignment = HorizontalAlignment.Stretch, Tag = "response-check", SelectedIndex = CurrentResponseCheck() };
        var writing = false;
        box.SelectionChanged += (_, _) =>
        {
            if (writing || box.SelectedIndex < 0 || box.SelectedIndex == CurrentResponseCheck()) return;
            var choice = ResponseChecks[box.SelectedIndex];
            writing = true;
            try
            {
                foreach (var (column, value) in new[] { ("assert", choice.Assert), ("assertonlyresponse", choice.Only), ("ignoreempty", choice.Empty) })
                    if (On(_step.Value(column), column == "assert") != (value == "True") || _step.CellOf(column) < 0) _step.Write(column, value);
            }
            finally { writing = false; }
        };
        foreach (var column in new[] { "assert", "assertonlyresponse", "ignoreempty" })
            Follow(column, _ => { if (!writing && box.SelectedIndex != CurrentResponseCheck()) { writing = true; try { box.SelectedIndex = CurrentResponseCheck(); } finally { writing = false; } } });
        return box;
    }

    // ---- parent: the control steps this step can sit inside -------------------------------------

    private IEnumerable<(string Text, string Value)> ParentChoices()
    {
        yield return ("Top level (not inside another step)", string.Empty);
        var rows = _step.Editor?.StepRows.ToList() ?? [];
        string ParentOf(string name) => (rows.FirstOrDefault(r => string.Equals(r.CurrentName, name, StringComparison.OrdinalIgnoreCase))?.Value("parent") ?? string.Empty).Replace(":else", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
        bool InsideThis(string name)
        {
            for (var hops = 0; name.Length > 0 && hops < 50; hops++, name = ParentOf(name))
                if (string.Equals(name, _step.CurrentName, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
        foreach (var row in rows)
        {
            var kind = row.TypeText.Trim().ToLowerInvariant();
            if (kind is not ("if" or "for" or "foreach" or "while" or "poll") || InsideThis(row.CurrentName)) continue;
            if (kind == "if")
            {
                yield return ($"{row.CurrentName}  (If, then branch)", row.CurrentName);
                yield return ($"{row.CurrentName}  (If, else branch)", row.CurrentName + ":else");
            }
            else yield return ($"{row.CurrentName}  ({row.TypeText.Trim()})", row.CurrentName);
        }
    }

    private Control ParentBox()
    {
        var choices = ParentChoices().ToList();
        var current = _step.Value("parent").Trim();
        if (current.Length > 0 && !choices.Any(c => string.Equals(c.Value, current, StringComparison.OrdinalIgnoreCase))) choices.Add((current, current));   // a name that is not a control step here: keep it visible
        int IndexOf(string value) => choices.FindIndex(c => string.Equals(c.Value, value.Trim(), StringComparison.OrdinalIgnoreCase));
        var box = new ComboBox { ItemsSource = choices.Select(c => c.Text).ToList(), HorizontalAlignment = HorizontalAlignment.Stretch, Tag = "parent-box", SelectedIndex = IndexOf(current) };
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex < 0) return;
            var value = choices[box.SelectedIndex].Value;
            if (!string.Equals(value, _step.Value("parent").Trim(), StringComparison.OrdinalIgnoreCase)) _step.Write("parent", value);
        };
        Follow("parent", v => { var i = IndexOf(v); if (i != box.SelectedIndex) box.SelectedIndex = i; });
        return box;
    }

    private void Follow(string title, Action<string> apply)
    {
        NotifyCollectionChangedEventHandler follow = (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Replace && e.NewStartingIndex == _step.CellOf(title)) apply(_step.Value(title));
        };
        _step.Cells.CollectionChanged += follow;
        _fieldCleanup.Add(() => _step.Cells.CollectionChanged -= follow);
    }

    /// <summary>The raw StepConfig text, for anything the structured fields do not cover.</summary>
    /// <summary>
    /// The one Step config area: <b>Guided</b> shows the fields of the step type (the loop panel for For, ForEach and While, the type's settings card for the rest),
    /// <b>Text</b> shows the raw StepConfig. Both edit the same cell, so a change in one appears in the other.
    /// </summary>
    private Control RawConfig()
    {
        var type = _step.TypeText.Trim();
        var control = IsControl(type);
        var hasGuided = _loopView is not null || StepTypeSection.HasSettings(type) || type.Equals("ActionManual", StringComparison.OrdinalIgnoreCase);
        if (control && !hasGuided) return new Border();   // an If has no step config: the Condition field is its setting
        var box = new TextBox { Text = _step.Value("stepconfig"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60, FontFamily = new FontFamily("Consolas,Menlo,monospace"), FontSize = 12 };
        box.LostFocus += (_, _) => { if ((box.Text ?? string.Empty) != _step.Value("stepconfig")) _step.Write("stepconfig", box.Text ?? string.Empty); };
        Follow("stepconfig", v => { if (box.Text != v) box.Text = v; });
        if (!hasGuided) return new StackPanel { Spacing = 4, Margin = new Thickness(0, 4, 0, 0), Children = { Text("STEP CONFIG", 11, Muted, bold: true), box } };

        var guided = new ToggleButton { Content = "Guided", Tag = "stepconfig-guided", Padding = new Thickness(12, 3) };
        var text = new ToggleButton { Content = "Text", Tag = "stepconfig-text", Padding = new Thickness(12, 3) };
        ToolTip.SetTip(guided, "Fill in the settings of this step type field by field");
        ToolTip.SetTip(text, "Edit the StepConfig text itself (for experts, or text the fields cannot show)");
        // text the fields cannot show (older key=value text on a step that expects JSON) opens in Text view
        var raw = _step.Value("stepconfig").Trim();
        if (!control && raw.Length > 0 && !raw.StartsWith('{')) _stepConfigText = true;
        void Apply()
        {
            guided.IsChecked = !_stepConfigText; text.IsChecked = _stepConfigText;
            box.IsVisible = _stepConfigText;
            if (_loopView is not null) _loopView.IsVisible = !_stepConfigText;
            _typeCard.IsVisible = (StepTypeSection.HasSettings(type) || type.Equals("ActionManual", StringComparison.OrdinalIgnoreCase)) && !_stepConfigText && !BrowserHasOwnTab;
        }
        guided.Click += (_, _) => { _stepConfigText = false; Apply(); };
        text.Click += (_, _) => { _stepConfigText = true; Apply(); };
        Apply();
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Text("STEP CONFIG", 11, Muted, bold: true, vertical: VerticalAlignment.Center), guided, text } };
        return new StackPanel { Spacing = 4, Margin = new Thickness(0, 6, 0, 0), Children = { head, box } };
    }

    /// <summary>Shows the type's own settings card and hides the template editor for types that have no template.</summary>
    private void UpdateTypeParts()
    {
        var type = _step.TypeText;
        var hasSection = StepTypeSection.HasSettings(type) || type.Trim().Equals("ActionManual", StringComparison.OrdinalIgnoreCase);
        _typeCard.IsVisible = hasSection && !_stepConfigText && !BrowserHasOwnTab;
        if (BrowserHasOwnTab)
        {
            var heading = new StackPanel { Orientation = Orientation.Horizontal, Children = { Text(OwnTabName.ToUpperInvariant() + " SETTINGS", 11, Muted, bold: true) } };
            if (StepTypeGuide.Icon(type, () => _step.Value("stepconfig"), example => _step.Write("stepconfig", example)) is { } browserGuide) heading.Children.Add(browserGuide);
            _browserPanel.Child = CardOf(new StackPanel { Spacing = 8, Children = { heading, new StepTypeSection(_step, browserTabsOnly: true) } });
        }
        else _browserPanel.Child = null;
        if (hasSection && !BrowserHasOwnTab)
        {
            _typeCard.Child = null;
            var body = new StackPanel { Spacing = 8 };
            var heading = new StackPanel { Orientation = Orientation.Horizontal, Children = { Text($"{type.ToUpperInvariant()} SETTINGS", 11, Muted, bold: true) } };
            if (StepTypeGuide.Icon(type, () => _step.Value("stepconfig"), example => _step.Write("stepconfig", example)) is { } guide) heading.Children.Add(guide);
            body.Children.Add(heading);
            body.Children.Add(new StepTypeSection(_step));
            _typeCard.Child = CardOf(body);
        }
        ApplyTab();
        if (_step.Editor is not null) LoadTemplate();
    }

    // ---- template panel ------------------------------------------------------------------------

    private Control BuildTemplatePanel()
    {
        _editor.ShowLineNumbers = true;
        _editor.FontFamily = new FontFamily("Consolas,Menlo,monospace");
        _editor.FontSize = 12;
        _editor.Foreground = Palette.Brush("#E3EDF9");
        _editor.Background = Palette.Brush("#08111F");
        _editor.MinHeight = 230;
        _editor.MaxHeight = 560;   // a long template scrolls inside the editor; if it grew with the text the whole form would scroll and jump while typing
        _editor.HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        _editor.VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        _editor.TextArea.SelectionBrush = Palette.Brush("#C98A1B");
        _editor.TextArea.SelectionForeground = Brushes.Black;
        _editor.TextArea.TextView.LineTransformers.Add(_highlighter);
        _editor.TextChanged += (_, _) => { if (!_loading) { KeepEdit(); UpdateDirty(); UpdateSearch(); } };
        _editor.KeyDown += (_, e) =>
        {
            if (e.Key == Key.S && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { Save(); e.Handled = true; }
        };

        _search.TextChanged += (_, _) => UpdateSearch();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { JumpToNextMatch(); e.Handled = true; }
            else if (e.Key == Key.Escape) { _search.Text = string.Empty; e.Handled = true; }
        };
        var next = new Button { Content = "Next ↓" };
        ToolTip.SetTip(next, "Jump to the next match (Enter)");
        next.Click += (_, _) => JumpToNextMatch();

        var validate = new Button { Content = "Validate" };
        validate.Click += (_, _) => Validate();

        var searchRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        searchRow.Children.Add(_search);
        next.Margin = new Thickness(8, 0); Grid.SetColumn(next, 1); searchRow.Children.Add(next);
        Grid.SetColumn(_matches, 2); _matches.VerticalAlignment = VerticalAlignment.Center; searchRow.Children.Add(_matches);

        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
        footer.Children.Add(_format);
        _status.Margin = new Thickness(8, 0); Grid.SetColumn(_status, 1); _status.VerticalAlignment = VerticalAlignment.Center; _status.TextWrapping = TextWrapping.Wrap; footer.Children.Add(_status);
        Grid.SetColumn(validate, 2); footer.Children.Add(validate);

        var panel = new DockPanel { LastChildFill = true };
        var head = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
        head.Children.Add(_title);
        head.Children.Add(searchRow);
        DockPanel.SetDock(head, Dock.Top);
        footer.Margin = new Thickness(0, 8, 0, 0);
        DockPanel.SetDock(footer, Dock.Bottom);
        panel.Children.Add(head);
        panel.Children.Add(footer);
        panel.Children.Add(new Border { Child = _editor, BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), ClipToBounds = true });

        LoadTemplate();
        return CardOf(panel);
    }

    private string Source => _step.Value("templetsource").Trim();

    private void LoadTemplate()
    {
        _loading = true;
        try
        {
            var source = Source;
            _title.Text = source.Length == 0 ? "TEMPLATE" : $"TEMPLATE · {source}";
            _format.SelectedIndex = TemplateEditorWindow.FormatIndex(source, _step.TypeText);
            _editor.IsReadOnly = false;
            var previous = _draft;
            if (source.Length == 0 || _step.Editor is not { } editor)
            {
                _draft = null;
                _editor.Text = string.Empty;
                return;
            }
            try
            {
                var drafts = editor.Templates;
                var known = drafts.Find(source);
                var draft = drafts.Open(source, TemplateEditorWindow.DefaultContent(FormatName));
                // the Template field was pointed at a file that does not exist yet while this one had edits: the text goes with the new name (as "save as")
                if (known is null && !draft.Exists && previous is not null && previous != draft && previous.Unsaved && previous.Text.Trim().Length > 0)
                {
                    drafts.Edit(draft, previous.Text, this);
                    if (!previous.Exists) drafts.Forget(previous); else drafts.Edit(previous, previous.Loaded, this);
                }
                draft.Format = FormatName;
                _draft = draft;
                _editor.Text = draft.Text;
            }
            catch (Exception ex) { _draft = null; _editor.Text = string.Empty; SetStatus(ex.Message, true); return; }
        }
        finally { _loading = false; UpdateDirty(); }
        UpdateSearch();
    }

    private string FormatName => _format.SelectedItem?.ToString() ?? "Plain text";

    /// <summary>Keeps what was typed in the shared draft; text written for a step with no template starts a new file named after the step, created by Save.</summary>
    private void KeepEdit()
    {
        if (_step.Editor is not { } editor) return;
        var text = _editor.Text ?? string.Empty;
        if (_draft is null)
        {
            if (Source.Length > 0 || text.Trim().Length == 0) return;
            var step = _step;
            _draft = editor.Templates.Open(NewTemplatePath());
            _draft.OnCreated = relative => { if (step.Value("templetsource").Trim().Length == 0) step.Write("templetsource", relative); };
        }
        _draft.Format = FormatName;
        editor.Templates.Edit(_draft, text, this);
    }

    private void UpdateDirty()
    {
        if (_draft is null)
        {
            if (Source.Length == 0) SetStatus($"No template yet. Write one here; Save (Ctrl+S) creates Templates/{NewTemplatePath()}.", false);
            return;
        }
        if (_draft.Theirs is not null) SetStatus("This file changed on disk while you had edits here: choose Reload theirs or Keep mine in the bar at the top.", true);
        else if (!_draft.Exists) SetStatus("New file: not created yet. Save (Ctrl+S) creates it together with the workbook.", false, "#F6C76B");
        else if (_draft.Unsaved) SetStatus("● Unsaved template changes: Save (Ctrl+S) writes them together with the workbook.", false, "#F6C76B");
        else SetStatus("", false);
    }

    private void Validate()
    {
        try { TemplateEditorWindow.ValidateContent(_editor.Text ?? string.Empty, FormatName); SetStatus("Template is valid.", false, "#39D39B"); }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }

    /// <summary>The file a template with no path gets: the step's name plus an extension for the chosen format.</summary>
    private string NewTemplatePath()
    {
        var extension = FormatName switch { "JSON" => "json", "XML" => "xml", "SQL" => "sql", "GraphQL" => "graphql", "C# script" => "cs", _ => "txt" };
        var name = string.Concat(_step.CurrentName.Select(c => Path.GetInvalidFileNameChars().Contains(c) || char.IsWhiteSpace(c) ? '_' : c));
        return $"{(name.Length == 0 ? "template" : name)}.{extension}";
    }

    /// <summary>A name typed into the Template field counts even if the field has not lost focus yet.</summary>
    private void CommitTypedName()
    {
        if (_templateBox is { } typed && (typed.Text ?? string.Empty).Trim() is { Length: > 0 } pending && pending != _step.Value("templetsource").Trim())
            _step.Write("templetsource", pending);   // the form follows the new name, and the text goes with it when the file is new
    }

    /// <summary>The editor's one Save: the workbook and every edited template.</summary>
    public bool SaveTemplate() => Save();

    internal bool Save()
    {
        if (_step.Editor is not { } editor) return false;
        CommitTypedName();
        return editor.SaveAll();
    }

    public string TemplateText { get => _editor.Text ?? string.Empty; set => _editor.Text = value; }
    public string SearchText { get => _search.Text ?? string.Empty; set => _search.Text = value; }
    public string MatchSummary => _matches.Text ?? string.Empty;
    public IReadOnlyList<string> HighlightedTerms => _highlighter.Terms;
    public string StatusText => _status.Text ?? string.Empty;

    // ---- search --------------------------------------------------------------------------------

    private void UpdateSearch()
    {
        var terms = TemplateSearch.Terms(_search.Text);
        _highlighter.Terms = terms;
        _editor.TextArea.TextView.Redraw();
        var summary = TemplateSearch.Summary(_editor.Text ?? string.Empty, terms);
        _matches.Text = summary;
        _matches.Foreground = summary.Contains("not found") ? Palette.Brush("#F6C76B") : Orange;
    }

    private void JumpToNextMatch()
    {
        var matches = TemplateSearch.Matches(_editor.Text ?? string.Empty, TemplateSearch.Terms(_search.Text));
        if (matches.Count == 0) return;
        var from = _editor.SelectionLength > 0 ? _editor.SelectionStart + 1 : _editor.CaretOffset;
        var target = matches.FirstOrDefault(m => m.Start >= from);
        if (target == default) target = matches[0];
        _editor.Select(target.Start, target.Length);
        _editor.TextArea.Caret.BringCaretToView();
        _editor.ScrollTo(_editor.Document.GetLineByOffset(target.Start).LineNumber, 0);
    }

    private void SetStatus(string text, bool error, string? color = null)
    {
        _status.Text = text;
        _status.FontWeight = error ? FontWeight.SemiBold : FontWeight.Normal;
        _status.FontSize = error ? 12 : 11;
        _status.Foreground = Palette.Brush(color ?? (error ? "#FF7A7A" : "#8EA4BC"));
    }

    // ---- helpers -------------------------------------------------------------------------------

    private static Border CardOf(Control child) => new()
    {
        Background = Card,
        BorderBrush = Line,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12),
        Padding = new Thickness(16, 14),
        Child = child
    };

    private static TextBlock Text(string text, double size, IBrush color, bool bold = false, VerticalAlignment vertical = VerticalAlignment.Top)
        => new() { Text = text, FontSize = size, Foreground = color, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, VerticalAlignment = vertical };

    /// <summary>Paints every occurrence of the search terms orange.</summary>
    private sealed class TermHighlighter : DocumentColorizingTransformer
    {
        public IReadOnlyList<string> Terms { get; set; } = [];

        protected override void ColorizeLine(DocumentLine line)
        {
            if (Terms.Count == 0) return;
            var text = CurrentContext.Document.GetText(line);
            foreach (var term in Terms)
            {
                var at = 0;
                while ((at = text.IndexOf(term, at, StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    ChangeLinePart(line.Offset + at, line.Offset + at + term.Length, element =>
                    {
                        element.TextRunProperties.SetBackgroundBrush(Orange);
                        element.TextRunProperties.SetForegroundBrush(Brushes.Black);
                    });
                    at += Math.Max(1, term.Length);
                }
            }
        }
    }
}
