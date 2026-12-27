using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using LoadTestingTool.Editing;
using LoadTestingTool.UI;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

/// <summary>New instance, New testcase and Add step: a name and the steps picked from the step types, no examples.</summary>
public class NewWithStepsTests
{
    private static T Find<T>(Control root, string tag) where T : Control => root.GetLogicalDescendants().OfType<T>().First(c => Equals(c.Tag, tag));
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [AvaloniaFact]
    public void New_instance_takes_only_the_name_after_DataEngine_and_makes_the_picked_steps()
    {
        using var dir = new TempDir(); Directory.CreateDirectory(dir.Path);
        var window = new InstanceBuilderWindow(dir.Path);
        window.Show();
        Assert.DoesNotContain(window.GetLogicalDescendants().OfType<ComboBox>(), c => c.ItemsSource is IEnumerable<string> items && items.Any(i => i.StartsWith("Simple:")));   // no examples
        var name = Find<TextBox>(window, "instance-name");
        Assert.Equal(string.Empty, name.Text ?? string.Empty);
        name.Text = "browser"; Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(@"Creates Instances\DataEngine_browser", Find<TextBlock>(window, "instance-creates").Text);
        Find<TextBox>(window, "plan-testcase").Text = "Login";
        Click(Find<Button>(window, "plan-create"));
        Assert.Equal("Pick at least one step type below.", Find<TextBlock>(window, "plan-message").Text);
        Click(Find<Button>(window, "plan-type-Web"));
        Click(Find<Button>(window, "plan-type-HTTP"));
        Assert.Equal(2, window.Steps.Plan.Count);
        Assert.Equal(["Browser1", "Request1"], window.Steps.Plan.Select(p => p.Name));
        Click(Find<Button>(window, "plan-create"));
        Assert.Equal("Enter the URL of Request1.", Find<TextBlock>(window, "plan-message").Text);
        var quick = window.GetLogicalDescendants().OfType<TextBox>().Where(t => Equals(t.Tag, "plan-step-quick")).ToList();
        quick[0].Text = "https://site/start"; quick[1].Text = "https://api/users";
        Click(Find<Button>(window, "plan-create"));
        Assert.Equal(Path.Combine(dir.Path, "DataEngine_browser"), window.CreatedFolder);
        Assert.Equal("Browser1", window.RecordStep);   // "record after" is ticked for a browser step
        var workbook = WorkbookDocument.Load(Path.Combine(dir.Path, "DataEngine_browser", "DataEngine.xlsx"));
        Assert.Equal(["Browser1", "Request1"], workbook.Config.Rows.Where(r => !r.IsBlank).Select(r => r.Get("stepname")));
        Assert.True(Directory.Exists(Path.Combine(dir.Path, "DataEngine_browser", "Templates")));
    }

    [AvaloniaFact]
    public void A_name_typed_with_the_prefix_is_not_doubled_and_a_taken_name_is_refused()
    {
        using var dir = new TempDir(); Directory.CreateDirectory(Path.Combine(dir.Path, "DataEngine_api"));
        var window = new InstanceBuilderWindow(dir.Path);
        window.Show();
        var name = Find<TextBox>(window, "instance-name");
        name.Text = "DataEngine_web";
        Assert.Equal("DataEngine_web", window.InstanceName);
        name.Text = "api"; Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Contains("already exists", Find<TextBlock>(window, "plan-message").Text);
    }

    [AvaloniaFact]
    public async Task The_plus_on_an_instance_makes_a_testcase_with_the_picked_steps_and_one_row_R1()
    {
        using var a = new TempDir();
        var shell = new EditorShellViewModel([("One", Samples.CreateLarge(a, rows: 3))]);
        var instance = shell.Instances[0];
        var node = await shell.AddPlannedTestcaseAsync(instance, "Search", [new PlannedStep("SQL", "FindCase", "Data Source=cases.db"), new PlannedStep("ActionManual")]);
        Assert.NotNull(node);
        Assert.Equal("Search", node!.Name);
        Assert.Equal(["FindCase", "Manual1"], node.StepNodes.Select(s => s.Name));
        Assert.Equal(1, node.RowCount);
        Assert.Same(node.StepNodes[0], shell.SelectedNode);
        Assert.True(instance.Editor!.IsDirty);
    }

    [AvaloniaFact]
    public void The_plus_on_a_testcase_adds_the_picked_type_not_always_HTTP()
    {
        using var a = new TempDir();
        var shell = new EditorShellViewModel([("One", Samples.CreateLarge(a, rows: 3))]);
        var testcase = shell.Instances[0].Testcases[0];
        var node = shell.AddPlannedStep(testcase, new PlannedStep("Mail", "WaitForMail"));
        Assert.NotNull(node);
        Assert.Equal("WaitForMail", node!.Name);
        Assert.Same(node, shell.SelectedNode);
        Assert.Equal("Mail", shell.Instances[0].Editor!.StepRows.Single(r => r.CurrentName == "WaitForMail").Row.Get("steptype"));
    }

    [AvaloniaFact]
    public void The_add_step_dialog_keeps_one_step_and_the_new_testcase_dialog_needs_a_name()
    {
        var add = new StepPlanWindow(newTestcase: false, () => ["Browser1"]);
        add.Show();
        Click(Find<Button>(add, "plan-type-Web"));
        Click(Find<Button>(add, "plan-type-SQL"));
        Assert.Equal("Sql1", Assert.Single(add.Steps.Plan).Name);   // picking again replaces
        add.Close();
        var create = new StepPlanWindow(newTestcase: true, () => []);
        create.Show();
        Click(Find<Button>(create, "plan-type-Script"));
        Click(Find<Button>(create, "plan-create"));
        Assert.Equal("Enter a name for the testcase.", Find<TextBlock>(create, "plan-message").Text);
        Find<TextBox>(create, "plan-testcase").Text = "Calc";
        Click(Find<Button>(create, "plan-create"));
        Assert.Equal("Calc", create.Result!.Value.Testcase);
    }
}
