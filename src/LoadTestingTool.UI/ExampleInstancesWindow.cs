using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LoadTestingTool.MockServer;
using LoadTestingTool.UI.DataEditor;

namespace LoadTestingTool.UI;

/// <summary>
/// Tools › Example instances: tick step types to get one instance with a small working example of each, or take one of the complete examples.
/// Each example is an instance of its own, with its files and (when it needs one) its own mock server on a free port.
/// </summary>
public sealed class ExampleInstancesWindow : Window
{
    private readonly string _root;
    private readonly string _workbookName;
    private readonly List<(CheckBox Box, StepExample Example)> _types = [];
    private readonly List<(RadioButton Button, CompleteExample Example)> _complete = [];
    private readonly TabControl _tabs = new() { Margin = new Thickness(0, 0, 16, 0) };
    private readonly StackPanel _details = new() { Spacing = 6 };
    private readonly TextBox _name = new() { Tag = "example-name" };
    private readonly TextBlock _creates = new() { FontSize = 11.5, Opacity = .65, Tag = "example-creates" };
    private readonly CheckBox _start = new() { Content = "Start its mock server", IsChecked = true, Tag = "example-start-server" };
    private readonly TextBlock _message = new() { Foreground = DashboardStyle.Red, TextWrapping = TextWrapping.Wrap, Tag = "example-message" };
    private readonly Button _add;
    private string _suggested = string.Empty;

    public string? CreatedFolder { get; private set; }
    /// <summary>Whether the mock server of the new instance should be started now.</summary>
    public bool StartServer { get; private set; }

    /// <param name="type">A step type to tick when the window opens.</param>
    public ExampleInstancesWindow(string instancesRoot, string workbookName = "DataEngine.xlsx", string? type = null)
    {
        _root = Path.GetFullPath(instancesRoot);
        _workbookName = Path.GetFileName(string.IsNullOrWhiteSpace(workbookName) ? "DataEngine.xlsx" : workbookName);
        Title = "Example instances"; Width = 900; Height = 680; MinWidth = 720; MinHeight = 520; WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _tabs.Items.Add(new TabItem { Header = "By step type", Content = new ScrollViewer { Content = TypeList() } });
        _tabs.Items.Add(new TabItem { Header = "Complete examples", Content = new ScrollViewer { Content = CompleteList() } });
        _tabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.Source, _tabs)) Refresh(); };

        _add = DashboardStyle.Action("Add example", async () => await AddAsync(), "primary");
        _add.Tag = "example-add";
        _name.TextChanged += (_, _) => ShowName();
        var side = new StackPanel { Spacing = 10, Children = { _details, new StackPanel { Spacing = 4, Children = { DashboardStyle.Text("Instance name", 12, false, DashboardStyle.Muted), _name, _creates } }, _start, _message } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,320"), RowDefinitions = new RowDefinitions("Auto,*,Auto"), Margin = new Thickness(20) };
        var title = DashboardStyle.Text("Example instances", 20, true); title.Margin = new Thickness(0, 0, 0, 8);
        Grid.SetColumnSpan(title, 2); grid.Children.Add(title);
        Grid.SetRow(_tabs, 1); grid.Children.Add(_tabs);
        var card = DashboardStyle.Card(new ScrollViewer { Content = side }); card.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetRow(card, 1); Grid.SetColumn(card, 1); grid.Children.Add(card);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), Children = { DashboardStyle.Action("Close", () => Close()), _add } };
        Grid.SetRow(buttons, 2); Grid.SetColumnSpan(buttons, 2); grid.Children.Add(buttons);
        Content = grid;

        if (type is not null && _types.FirstOrDefault(t => t.Example.Type.Equals(type, StringComparison.OrdinalIgnoreCase)).Box is { } wanted) wanted.IsChecked = true;
        Refresh();
    }

    private Control TypeList()
    {
        var panel = new StackPanel { Spacing = 6, Margin = new Thickness(0, 6, 12, 0) };
        var all = new Button { Content = "Tick all", Tag = "example-all", FontSize = 12 };
        var none = new Button { Content = "Untick all", Tag = "example-none", FontSize = 12 };
        all.Click += (_, _) => { foreach (var (box, _) in _types) box.IsChecked = true; };
        none.Click += (_, _) => { foreach (var (box, _) in _types) box.IsChecked = false; };
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { DashboardStyle.Text("Tick one or more: they come together in one instance.", 12.5, false, DashboardStyle.Muted), all, none } });
        foreach (var (group, types) in StepPlanEditor.Catalog)
        {
            panel.Children.Add(new TextBlock { Text = group, FontSize = 11.5, Opacity = .6, Margin = new Thickness(0, 6, 0, 0) });
            // CaseQL has no button in the step picker; its example stands next to GraphQL
            foreach (var example in types.SelectMany(t => t.Type == "GraphQL" ? new[] { "GraphQL", "CaseQL" } : [t.Type]).Select(t => StepExamples.All.First(e => e.Type == t)))
            {
                var box = new CheckBox { Tag = "example-type-" + example.Type, Content = Line(example.Label, example.Learn) };
                box.IsCheckedChanged += (_, _) => Refresh();
                _types.Add((box, example));
                panel.Children.Add(box);
            }
        }
        return panel;
    }

    private Control CompleteList()
    {
        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(0, 10, 12, 0) };
        foreach (var example in StepExamples.Complete)
        {
            var button = new RadioButton { GroupName = "complete-example", Tag = "example-complete-" + example.Key, IsChecked = _complete.Count == 0, Content = Line(example.Label, example.Learn) };
            button.IsCheckedChanged += (_, _) => { if (_complete.Count(c => c.Button.IsChecked == true) == 1) Refresh(); };   // both are checked for a moment when the choice moves
            _complete.Add((button, example));
            panel.Children.Add(button);
        }
        return panel;
    }

    private static Control Line(string label, string text) => new StackPanel
    {
        Children = { new TextBlock { Text = label, FontSize = 13, FontWeight = FontWeight.SemiBold }, new TextBlock { Text = text, FontSize = 12, Opacity = .7, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 } }
    };

    private bool ByType => _tabs.SelectedIndex <= 0;
    private List<StepExample> Ticked => _types.Where(t => t.Box.IsChecked == true).Select(t => t.Example).ToList();
    private CompleteExample Picked => _complete.First(c => c.Button.IsChecked == true).Example;

    private void Refresh()
    {
        if (_add is null) return;   // while the lists are being made
        _message.Text = string.Empty;
        _details.Children.Clear();
        void Part(string caption, string text, bool warn = false)
        {
            if (text.Length == 0) return;
            _details.Children.Add(DashboardStyle.Text(caption, 11.5, false, DashboardStyle.Muted));
            var line = DashboardStyle.Text(text, 13, false, warn ? DashboardStyle.Brush("#FFC46B") : null); line.TextWrapping = TextWrapping.Wrap; line.Tag = "example-" + caption.ToLowerInvariant().Replace(' ', '-');
            _details.Children.Add(line);
        }
        static string Count(int n, string one) => $"{n} {one}{(n == 1 ? "" : "s")}";
        string suffix;
        if (ByType)
        {
            var ticked = Ticked;
            _add.IsEnabled = ticked.Count > 0;
            if (ticked.Count == 0) { Part("Contains", "Nothing yet: tick a step type."); suffix = "example"; _start.IsVisible = false; }
            else
            {
                var size = StepExamples.Size(ticked.Select(t => t.Type));
                Part("Contains", $"{Count(size.Testcases, "testcase")}, {Count(size.Steps, "step")}, {Count(size.Rows, "data row")}");
                Part("Needs", string.Join(", ", ticked.Where(t => t.Needs.Length > 0).Select(t => $"{t.Needs} (for {t.Label})").Concat(size.MockServer ? ["a mock server (included)"] : [])) is { Length: > 0 } needs ? needs : "Nothing else");
                if (ticked.Any(t => t.Type == "ActionManual")) Part("Good to know", "Manual check waits for you: press Pass or Fail in the Action Manual tab. It runs last.", true);
                suffix = ticked.Count == 1 ? "example-" + ticked[0].Suffix : "examples";
                _start.IsVisible = size.MockServer;
            }
        }
        else
        {
            var picked = Picked;
            _add.IsEnabled = true;
            Part("Contains", picked.Contains);
            Part("Needs", picked.Needs.Length > 0 ? picked.Needs + ", a mock server (included)" : "A mock server (included)");
            Part("Good to know", picked.Warning, true);
            suffix = "example-" + picked.Suffix;
            _start.IsVisible = true;
        }
        // a name the person typed stays; a suggested one follows the choice
        if ((_name.Text ?? string.Empty) == _suggested) _name.Text = _suggested = Free(suffix);
        ShowName();
    }

    private string Free(string suffix)
    {
        var name = suffix;
        for (var n = 2; Directory.Exists(Path.Combine(_root, InstanceBuilderWindow.Prefix + name)); n++) name = $"{suffix}-{n}";
        return name;
    }

    private string InstanceName
    {
        get { var typed = (_name.Text ?? string.Empty).Trim(); return typed.StartsWith(InstanceBuilderWindow.Prefix, StringComparison.OrdinalIgnoreCase) ? typed : InstanceBuilderWindow.Prefix + typed; }
    }

    private void ShowName() { _creates.Text = $"Creates Instances\\{InstanceName}"; _message.Text = string.Empty; }

    private async Task AddAsync()
    {
        var problem = string.IsNullOrWhiteSpace(_name.Text) ? "Enter a name for the instance." : InstanceOperations.CheckName(_root, InstanceName);
        if (problem is not null) { _message.Text = problem; return; }
        var folder = Path.Combine(_root, InstanceName);
        var types = Ticked.Select(t => t.Type).ToList();
        var complete = ByType ? null : Picked;
        var practice = PracticeWindow.Program;
        _add.IsEnabled = false; _add.Content = "Adding…";
        try
        {
            await Task.Run(() =>
            {
                var port = StepExamples.NextPort(_root);
                if (complete is null) StepExamples.Build(folder, types, _workbookName, port, practice: practice);
                else complete.Build(folder, _workbookName, port);
                InstanceOperations.EnsureFolders(folder);
            });
            StartServer = _start is { IsVisible: true, IsChecked: true };
            CreatedFolder = folder;
            Close();
        }
        catch (Exception ex)
        {
            _message.Text = $"Could not add the example: {ex.Message}";
            _add.IsEnabled = true; _add.Content = "Add example";
        }
    }
}
