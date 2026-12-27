using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using LoadTestingTool.Editing;
using LoadTestingTool.UI.DataEditor;

namespace LoadTestingTool.UI;

/// <summary>
/// New instance: a name (the DataEngine_ part is added), the first testcase and its steps picked from the step types. It makes the folders and a workbook with
/// no example in it: the testcase, its steps with their quick fields, one data row R1 and only the Data ID column.
/// </summary>
public sealed class InstanceBuilderWindow : Window
{
    public const string Prefix = "DataEngine_";
    private readonly TextBox _name = new() { Tag = "instance-name", Watermark = "for example browser" };
    private readonly TextBlock _creates = new() { FontSize = 11.5, Opacity = .65, Tag = "instance-creates" };
    private readonly TextBox _testcase = new() { Text = "Test1", Tag = "plan-testcase" };
    private readonly TextBlock _message = new() { Foreground = DashboardStyle.Red, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Tag = "plan-message" };
    private readonly string _defaultRoot;
    private readonly string _workbookName;
    public StepPlanEditor Steps { get; } = new();
    public string? CreatedFolder { get; private set; }
    /// <summary>The first step that asked to be recorded after creating (Browser or Desktop), or null.</summary>
    public string? RecordStep { get; private set; }

    /// <summary>The central settings file (kept for callers; a new instance registers nothing there).</summary>
    public string? SettingsFile { get; set; }

    public InstanceBuilderWindow(string defaultRoot, string workbookName = "DataEngine.xlsx")
    {
        _defaultRoot = Path.GetFullPath(defaultRoot);
        _workbookName = Path.GetFileName(string.IsNullOrWhiteSpace(workbookName) ? "DataEngine.xlsx" : workbookName);
        Title = "New instance";
        Width = 900; Height = 760; MinWidth = 760; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _name.TextChanged += (_, _) => Validate(quiet: true);
        _testcase.TextChanged += (_, _) => _message.Text = string.Empty;
        Steps.Changed += () => _message.Text = string.Empty;
        var create = DashboardStyle.Action("Create", Create, "primary");
        create.Tag = "plan-create";
        var form = new StackPanel { Spacing = 10 };
        form.Children.Add(DashboardStyle.Text("New instance", 22, true));
        form.Children.Add(new StackPanel { Spacing = 4, Children = { DashboardStyle.Text("Instance name", 12, false, DashboardStyle.Muted), _name, _creates } });
        form.Children.Add(new StackPanel { Spacing = 4, Children = { DashboardStyle.Text("First testcase", 12, false, DashboardStyle.Muted), _testcase } });
        form.Children.Add(Steps);
        form.Children.Add(DashboardStyle.Text("Data: one row R1 with only its Data ID. REQUEST and EXPECTED columns come when you bind a field, add a check or press + column.", 11.5, false, DashboardStyle.Muted));
        form.Children.Add(_message);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { DashboardStyle.Action("Cancel", () => Close(null)), create } };
        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Margin = new Thickness(24) };
        root.Children.Add(new ScrollViewer { Content = form }); Grid.SetRow(buttons, 1); root.Children.Add(buttons); Content = root;
        Validate(quiet: true);
    }

    /// <summary>The full instance name: what was typed with DataEngine_ in front (typed with the prefix, it is not doubled).</summary>
    public string InstanceName
    {
        get
        {
            var typed = (_name.Text ?? string.Empty).Trim();
            return typed.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) ? typed : Prefix + typed;
        }
    }

    private string? Validate(bool quiet)
    {
        var typed = (_name.Text ?? string.Empty).Trim();
        _creates.Text = typed.Length == 0 ? $"Creates Instances\\{Prefix}…" : $"Creates Instances\\{InstanceName}";
        var problem = typed.Length == 0 ? "Enter a name for the instance." : InstanceOperations.CheckName(_defaultRoot, InstanceName);
        _message.Text = quiet && typed.Length == 0 ? string.Empty : problem ?? string.Empty;
        return problem;
    }

    private void Create()
    {
        if (Validate(quiet: false) is not null) return;
        if (string.IsNullOrWhiteSpace(_testcase.Text)) { _message.Text = "Enter a name for the first testcase."; return; }
        var plan = Steps.Plan;
        if (plan.Count == 0) { _message.Text = "Pick at least one step type below."; return; }
        if (StepPlan.Problem(plan) is { } missing) { _message.Text = missing; return; }
        try
        {
            var folder = Path.GetFullPath(Path.Combine(_defaultRoot, InstanceName));
            InstanceOperations.EnsureFolders(folder);
            var (_, names) = StepPlan.CreateWorkbook(folder, _workbookName, _testcase.Text!.Trim(), plan);
            var recordAt = plan.ToList().FindIndex(p => p.RecordAfter && StepPlan.CanRecord(p.Type));
            if (recordAt >= 0 && recordAt < names.Count) RecordStep = names[recordAt];
            CreatedFolder = folder;
            Close();
        }
        catch (Exception ex) { _message.Text = $"Could not create the instance: {ex.Message}"; }
    }
}
