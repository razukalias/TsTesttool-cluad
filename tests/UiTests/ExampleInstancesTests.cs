using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using LoadTestingTool.MockServer;
using LoadTestingTool.UI;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

/// <summary>Tools › Example instances, the practice window of the Desktop example, and starting an instance's own mock server.</summary>
public class ExampleInstancesTests
{
    private static readonly string Runner = Path.Combine(AppContext.BaseDirectory, "LoadTestingTool.dll");
    private static T Find<T>(Control root, string tag) where T : Control => root.GetLogicalDescendants().OfType<T>().First(c => Equals(c.Tag, tag));
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static async Task WaitAsync(Func<bool> done)
    {
        for (var i = 0; i < 400 && !done(); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
        Assert.True(done());
    }

    [Fact]
    public void Every_step_type_has_an_example() =>
        Assert.Equal(StepOptions.StepTypes.Order(), StepExamples.All.Select(e => e.Type).Order());

    [AvaloniaFact]
    public async Task Ticked_step_types_come_together_in_one_instance()
    {
        using var dir = new TempDir(); Directory.CreateDirectory(Path.Combine(dir.Path, "DataEngine_examples"));
        var window = new ExampleInstancesWindow(dir.Path);
        window.Show(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(18, window.GetLogicalDescendants().OfType<CheckBox>().Distinct().Count(c => (c.Tag as string)?.StartsWith("example-type-") == true));
        Assert.False(Find<Button>(window, "example-add").IsEnabled);
        Find<CheckBox>(window, "example-type-SQL").IsChecked = true; Dispatcher.UIThread.RunJobs();
        Assert.Equal("example-sql", Find<TextBox>(window, "example-name").Text);
        Assert.False(Find<CheckBox>(window, "example-start-server").IsVisible);   // SQL needs no server
        Find<CheckBox>(window, "example-type-Poll").IsChecked = true; Dispatcher.UIThread.RunJobs();
        Assert.Equal("examples-2", Find<TextBox>(window, "example-name").Text);   // the name follows the choice and avoids a taken one
        Assert.Equal("2 testcases, 3 steps, 4 data rows", Find<TextBlock>(window, "example-contains").Text);
        Click(Find<Button>(window, "example-add"));
        await WaitAsync(() => window.CreatedFolder is not null);
        Assert.True(window.StartServer);
        var model = new LoadTestingTool.Excel.WorkbookReader().Read(Path.Combine(dir.Path, "DataEngine_examples-2", "DataEngine.xlsx"));
        Assert.Equal(["Sql", "Poll"], model.Testcases.Select(t => t.Testcase));
    }

    [AvaloniaFact]
    public async Task A_complete_example_says_that_rows_fail_on_purpose_and_a_typed_name_stays()
    {
        using var dir = new TempDir(); Directory.CreateDirectory(dir.Path);
        var window = new ExampleInstancesWindow(dir.Path);
        window.Show(); Dispatcher.UIThread.RunJobs();
        window.GetLogicalDescendants().OfType<TabControl>().First().SelectedIndex = 1; Dispatcher.UIThread.RunJobs();
        Assert.Equal("example-practice-site", Find<TextBox>(window, "example-name").Text);
        Find<TextBox>(window, "example-name").Text = "mine"; Dispatcher.UIThread.RunJobs();
        Find<RadioButton>(window, "example-complete-smart").IsChecked = true; Dispatcher.UIThread.RunJobs();
        Assert.Equal("mine", Find<TextBox>(window, "example-name").Text);
        Assert.Contains("fail on purpose", Find<TextBlock>(window, "example-good-to-know").Text);
        Find<RadioButton>(window, "example-complete-shared").IsChecked = true; Dispatcher.UIThread.RunJobs();
        Click(Find<Button>(window, "example-add"));
        await WaitAsync(() => window.CreatedFolder is not null);
        Assert.True(File.Exists(Path.Combine(dir.Path, "DataEngine_mine", SampleInstance.MockConfigFile)));
    }

    [AvaloniaFact]
    public async Task An_added_example_stands_in_the_tree_selected_and_without_problems()
    {
        using var dir = new TempDir();
        var root = Path.Combine(dir.Path, "Instances"); Directory.CreateDirectory(root);
        var shell = new EditorShellViewModel([("One", Samples.CreateLarge(dir, rows: 2))]) { EnvironmentSettings = new InstanceTests.Settings(root) };
        var window = new DataEditorWindow(shell);
        window.Show(); Dispatcher.UIThread.RunJobs();
        var folder = Path.Combine(root, "DataEngine_example-poll");
        StepExamples.Build(folder, ["Poll"]);
        await window.ShowExampleAsync(folder, startServer: false);
        Assert.Equal(["One", "DataEngine_example-poll"], shell.Instances.Select(i => i.Name));
        Assert.Same(shell.Instances[1].Testcases[0], shell.SelectedNode);
        Assert.Empty(shell.Instances[1].Editor!.Problems);
        Assert.StartsWith("Added DataEngine_example-poll.", shell.Instances[1].Editor!.StatusMessage);
        window.Close();
    }

    [AvaloniaFact]
    public void The_step_form_has_an_example_link_for_every_type_with_an_example_and_only_where_instances_can_be_added()
    {
        foreach (var type in StepOptions.StepTypes) Assert.NotNull(StepTypeGuide.ExampleLink(type));
        Assert.NotNull(StepTypeGuide.ExampleLink("Browser"));   // how a workbook names the type Web
        Assert.Null(StepTypeGuide.ExampleLink("WebFlow"));

        using var dir = new TempDir();
        foreach (var canAdd in new[] { true, false })
        {
            var shell = new EditorShellViewModel([("One", Samples.CreateLarge(dir, rows: 2))]) { EnvironmentSettings = canAdd ? new InstanceTests.Settings(dir.Path) : null };
            var window = new DataEditorWindow(shell);
            window.Width = 1300; window.Height = 800;
            window.Show(); Dispatcher.UIThread.RunJobs();
            shell.SelectedNode = shell.Instances[0];
            shell.Current!.ShowSteps = true;
            shell.SelectedNode = shell.Instances[0].Testcases[0];
            Dispatcher.UIThread.RunJobs();
            shell.Current!.StepRows[0].IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            var link = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<Button>().First(b => Equals(b.Tag, "open-example"));
            Assert.Equal(canAdd, link.IsVisible);
            window.Close();
        }
    }

    [AvaloniaFact]
    public void The_window_opens_with_the_type_of_the_step_ticked()
    {
        using var dir = new TempDir();
        var window = new ExampleInstancesWindow(dir.Path, type: "Mail");
        window.Show(); Dispatcher.UIThread.RunJobs();
        Assert.True(Find<CheckBox>(window, "example-type-Mail").IsChecked);
        Assert.Equal("example-mail", Find<TextBox>(window, "example-name").Text);
        window.Close();
    }

    [AvaloniaFact]
    public void The_practice_window_says_what_was_saved_and_names_its_controls()
    {
        var window = new PracticeWindow();
        window.Show();
        T Id<T>(string id) where T : Control => window.GetLogicalDescendants().OfType<T>().Single(c => AutomationProperties.GetAutomationId(c) == id);
        Id<TextBox>("txtName").Text = "Anna";
        Id<CheckBox>("chkGold").IsChecked = true;
        Click(Id<Button>("btnSave"));
        Assert.Equal("Saved: Anna (gold)", Id<TextBlock>("lblResult").Text);   // what the Desktop example expects
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_own_mock_server_is_missed_only_by_testcases_that_call_it_and_is_started_and_stopped()
    {
        using var dir = new TempDir();
        var folder = Path.Combine(dir.Path, "DataEngine_x");
        var workbook = StepExamples.Build(folder, ["HTTP", "SQL"], port: MockServerHost.FreePort());
        var port = MockServerConfig.Load(Path.Combine(folder, SampleInstance.MockConfigFile)).Port;
        Assert.Equal(port, await InstanceMockServers.MissingAsync(workbook));
        Assert.Equal(port, await InstanceMockServers.MissingAsync(workbook, "1"));
        Assert.Null(await InstanceMockServers.MissingAsync(workbook, "2"));   // the SQL testcase does not call it
        var asked = 0;
        try
        {
            InstanceMockServers.AskOverride = (_, _) => { asked++; return Task.FromResult(MockServerAnswer.Cancel); };
            Assert.True(await InstanceMockServers.BeforeLaunchAsync(new Window(), "x", workbook, "2", Runner));   // nothing to ask
            Assert.False(await InstanceMockServers.BeforeLaunchAsync(new Window(), "x", workbook, "0", Runner));   // Cancel: no run
            Assert.Equal(1, asked);
            InstanceMockServers.AskOverride = (_, _) => Task.FromResult(MockServerAnswer.Start);
            Assert.True(await InstanceMockServers.BeforeLaunchAsync(new Window(), "x", workbook, "0", Runner));
            Assert.True(await InstanceMockServers.AnswersAsync(port));
            Assert.Null(await InstanceMockServers.StartAsync(Runner, folder));
            Assert.Null(await InstanceMockServers.MissingAsync(workbook));
            Assert.Null(await InstanceMockServers.StartAsync(Runner, folder));   // already running: nothing to do
        }
        finally { InstanceMockServers.AskOverride = null; InstanceMockServers.Stop(folder); }
        Assert.False(await InstanceMockServers.AnswersAsync(port));
    }

    [AvaloniaFact]
    public async Task Before_a_run_the_question_starts_the_server_or_stays_open_with_the_reason()
    {
        var started = 0;
        string? failure = "Port 1 is taken.";
        var window = new MockServerQuestionWindow("DataEngine_x", 1, () => { started++; return Task.FromResult(failure); });
        bool closed = false; window.Closed += (_, _) => closed = true;
        window.Show();
        Click(Find<Button>(window, "mock-start"));
        await WaitAsync(() => Find<TextBlock>(window, "mock-message").IsVisible);
        Assert.False(closed);
        Assert.Equal("Port 1 is taken.", Find<TextBlock>(window, "mock-message").Text);
        failure = null;
        Click(Find<Button>(window, "mock-start"));
        await WaitAsync(() => closed);
        Assert.Equal(2, started);
    }
}
