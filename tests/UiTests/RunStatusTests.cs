using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using LoadTestingTool.UI;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

public class RunStatusTests
{
    private sealed class Details : IRunDetails
    {
        public RunStatusSnapshot Snapshot { get; set; } = RunStatusSnapshot.Empty;
        public List<(string Instance, RunFocus Focus)> Focused { get; } = [];
        public List<string> Stopped { get; } = [];
        public TabControl TakeTabs() => new() { ItemsSource = new[] { new TabItem { Header = "Overview" }, new TabItem { Header = "Assertions" } } };
        public List<(string Instance, RunScope? Scope)> Selected { get; } = [];
        public void Show(string instanceName) { }
        public void Select(string instanceName, RunScope? scope) => Selected.Add((instanceName, scope));
        public RunStatusSnapshot GetStatus(string instanceName) => Snapshot;
        public void Focus(string instanceName, RunFocus focus) => Focused.Add((instanceName, focus));
        public void Stop(string instanceName) => Stopped.Add(instanceName);
    }

    private static (EditorShellViewModel Shell, Details Details, InstanceNode Instance, TestcaseItem Testcase, StepNode Step) Open(TempDir dir)
    {
        var shell = new EditorShellViewModel([("Sample", Samples.CreateLarge(dir, rows: 3))]);
        var details = new Details();
        shell.RunDetails = details;
        var instance = shell.Instances[0];
        var testcase = instance.Testcases[0];
        return (shell, details, instance, testcase, testcase.StepNodes[0]);
    }

    [Theory]
    [InlineData("PASS", "", "", RunState.Passed)]
    [InlineData("FAIL", "Assertion", "", RunState.AssertionFailed)]
    [InlineData("FAIL", "HttpStatus", "", RunState.AssertionFailed)]
    [InlineData("FAIL", "", "", RunState.AssertionFailed)]
    [InlineData("FAIL", "Template", "missing", RunState.ValidationError)]
    [InlineData("FAIL", "WorkbookValidation", "", RunState.ValidationError)]
    [InlineData("FAIL", "RuntimeReference", "x", RunState.VariableError)]
    [InlineData("FAIL", "VariableResolution", "x", RunState.VariableError)]
    [InlineData("FAIL", "Timeout", "timed out", RunState.UnexpectedError)]
    [InlineData("FAIL", "Network", "refused", RunState.UnexpectedError)]
    [InlineData("FAIL", "", "boom", RunState.UnexpectedError)]
    [InlineData("FAIL", "Cancelled", "", RunState.Cancelled)]
    public void Results_are_grouped_by_where_the_fix_is(string result, string category, string error, RunState expected)
        => Assert.Equal(expected, RunClassifier.Classify(result, category, error));

    [Fact]
    public void A_loop_shows_its_round_and_an_if_shows_T_or_F_next_to_the_step()
    {
        Assert.Equal("(1)", StepOutcome.NoteOf("For", "5", "0"));        // first round (index 0), whatever the counter value is
        Assert.Equal("(10)", StepOutcome.NoteOf("ForEach", "x", "9"));
        Assert.Equal("(3)", StepOutcome.NoteOf("While", "3", "2"));
        Assert.Equal("T", StepOutcome.NoteOf("If", "true", ""));
        Assert.Equal("F", StepOutcome.NoteOf("If", "false", ""));
        Assert.Equal("", StepOutcome.NoteOf("HTTP", "", ""));
        var badge = new RunBadge();
        badge.Apply([new StepOutcome("T", "Loop", "D1", "", RunState.Passed, "", "(1)"), new StepOutcome("T", "Loop", "D1", "", RunState.Passed, "", "(2)"), new StepOutcome("T", "Loop", "D1", "", RunState.Passed, "", "(3)")], false);
        Assert.Equal("(3)", badge.Note);
        Assert.True(badge.HasNote);
        badge.Apply([new StepOutcome("T", "Check", "D1", "", RunState.Passed, "", "F")], false);
        Assert.Equal("F", badge.Note);
        badge.Apply([new StepOutcome("T", "Http", "D1", "", RunState.Passed, "")], false);
        Assert.False(badge.HasNote);
    }

    [Fact]
    public void Skipped_requests_are_not_counted()
        => Assert.Null(RunClassifier.Classify("SKIPPED", "", ""));

    [Fact]
    public void Worst_result_wins_and_counts_are_shown()
    {
        var badge = new RunBadge();
        StepOutcome O(RunState s, string env = "dev") => new("T", "S", "D", env, s, s == RunState.Passed ? "" : "boom");
        badge.Apply([O(RunState.Passed), O(RunState.Passed), O(RunState.Passed), O(RunState.Passed), O(RunState.AssertionFailed, "test")], false);
        Assert.Equal(RunState.AssertionFailed, badge.State);
        Assert.Equal("✗", badge.Icon);
        Assert.Equal("4✓ 1✗", badge.Counts);
        Assert.Contains("4 passed · 1 assertion failed", badge.Tooltip);
        Assert.Contains("dev ✓ · test ✗", badge.Tooltip);
        badge.Apply([O(RunState.AssertionFailed), O(RunState.UnexpectedError), O(RunState.VariableError)], false);
        Assert.Equal(RunState.UnexpectedError, badge.State);
        Assert.Equal("‼", badge.Icon);
        badge.Apply([O(RunState.Passed)], false);
        Assert.Equal("✓", badge.Icon);
        Assert.Equal(string.Empty, badge.Counts);   // a single result needs no counts
        badge.Apply([], false);
        Assert.False(badge.HasStatus);
    }

    [Fact]
    public void Run_status_rolls_up_from_steps_to_testcase_and_instance()
    {
        using var dir = new TempDir();
        var (shell, details, instance, testcase, step) = Open(dir);
        details.Snapshot = new RunStatusSnapshot(false,
        [
            new(testcase.Name, step.Name, "D1", "", RunState.Passed, ""),
            new(testcase.Name, step.Name, "D2", "", RunState.AssertionFailed, "expected 1"),
            new(testcase.Name, "OtherStep", "D1", "", RunState.Passed, "")
        ]);
        shell.RefreshRunStatus();
        Assert.Equal(RunState.AssertionFailed, step.Run.State);
        Assert.Equal("1✓ 1✗", step.Run.Counts);
        Assert.Equal(RunState.AssertionFailed, testcase.Run.State);
        Assert.Equal(RunState.AssertionFailed, instance.Run.State);
        Assert.False(instance.Run.IsRunning);
    }

    [Fact]
    public async Task A_step_run_marks_only_that_step_busy_and_other_runs_get_a_warning_that_names_it()
    {
        using var dir = new TempDir();
        var (shell, details, instance, testcase, step) = Open(dir);
        var editor = instance.Editor!;
        editor.RunHandler = _ => Task.FromResult<string?>(null);
        await shell.RunNodeAsync(step);
        details.Snapshot = new RunStatusSnapshot(true, []);
        shell.RefreshRunStatus();
        Assert.True(step.Run.IsRunning);
        Assert.False(step.Run.NotRunning);
        Assert.All(testcase.StepNodes.Where(s => s != step), other => Assert.False(other.Run.IsRunning));
        Assert.False(testcase.Run.IsRunning);
        Assert.False(instance.Run.IsRunning);        // the instance itself is not shown as busy
        Assert.True(instance.IsBusy);                // but it is still locked against edits and a second run
        Assert.True(shell.AnyRunning);
        var refused = new List<string>();
        editor.RunRefused += (_, reason) => refused.Add(reason);
        if (testcase.StepNodes.Count > 1) await shell.RunNodeAsync(testcase.StepNodes.First(s => s != step));
        else await shell.RunNodeAsync(testcase);
        Assert.Single(refused);
        Assert.Contains("is running", refused[0]);
        Assert.Contains(step.Name, refused[0]);
        details.Snapshot = new RunStatusSnapshot(false, []);
        shell.RefreshRunStatus();
        Assert.False(step.Run.IsRunning);
        Assert.False(instance.IsBusy);
    }

    [Fact]
    public void Run_buttons_are_disabled_while_the_instance_runs_and_come_back_afterwards()
    {
        using var dir = new TempDir();
        var (shell, details, instance, testcase, _) = Open(dir);
        details.Snapshot = new RunStatusSnapshot(true, []);
        shell.RefreshRunStatus();
        Assert.True(instance.Run.IsRunning);
        Assert.False(instance.Run.NotRunning);
        Assert.False(testcase.InstanceRun!.NotRunning);
        Assert.False(instance.Editor!.CanRun);
        Assert.True(shell.AnyRunning);
        details.Snapshot = new RunStatusSnapshot(false, [new(testcase.Name, testcase.StepNodes[0].Name, "D", "", RunState.Passed, "")]);
        shell.RefreshRunStatus();
        Assert.False(instance.Run.IsRunning);
        Assert.True(testcase.InstanceRun!.NotRunning);
        Assert.Equal("✓", instance.Run.Icon);
    }

    [Fact]
    public async Task A_second_run_is_refused_while_running()
    {
        using var dir = new TempDir();
        var (shell, details, instance, testcase, _) = Open(dir);
        var started = 0;
        shell.RunHandler = (_, _) => { started++; return Task.FromResult<string?>(null); };
        details.Snapshot = new RunStatusSnapshot(true, []);
        shell.RefreshRunStatus();
        await shell.RunNodeAsync(testcase);
        Assert.Equal(0, started);
    }

    [Fact]
    public void Editing_a_step_greys_its_status_until_the_next_run()
    {
        using var dir = new TempDir();
        var (shell, details, instance, testcase, step) = Open(dir);
        details.Snapshot = new RunStatusSnapshot(false, [new(testcase.Name, step.Name, "D", "", RunState.Passed, "")]);
        shell.RefreshRunStatus();
        Assert.False(step.Run.Stale);
        instance.Editor!.SelectedTestcase = testcase;
        instance.Editor.StepRows[0].Write("timeout", "42");
        shell.RefreshRunStatus();
        Assert.True(step.Run.Stale);
        Assert.StartsWith("Edited since the last run", step.Run.Tooltip);
        details.Snapshot = new RunStatusSnapshot(false, [new(testcase.Name, step.Name, "D", "", RunState.AssertionFailed, "x")]);
        shell.RefreshRunStatus();
        Assert.False(step.Run.Stale);
        Assert.Equal(RunState.AssertionFailed, step.Run.State);
    }

    [Fact]
    public void Clicking_a_status_icon_opens_the_matching_tab()
    {
        using var dir = new TempDir();
        var (shell, details, instance, testcase, step) = Open(dir);
        RunStatusSnapshot Only(RunState state) => new(false, [new(testcase.Name, step.Name, "D", "", state, "x")]);
        details.Snapshot = Only(RunState.AssertionFailed);
        shell.RefreshRunStatus();
        Assert.Equal("Assertions", shell.OpenStatus(step));
        Assert.Equal(new RunFocus(testcase.Name, testcase.Index, step.Name, RunState.AssertionFailed), details.Focused[^1].Focus);
        details.Snapshot = Only(RunState.ValidationError);
        shell.RefreshRunStatus();
        Assert.Equal("Workbook", shell.OpenStatus(step));
        details.Snapshot = Only(RunState.UnexpectedError);
        shell.RefreshRunStatus();
        Assert.Equal("Overview", shell.OpenStatus(testcase));
        Assert.Equal("Overview", shell.OpenStatus(instance));
        Assert.Equal(new RunFocus(string.Empty, 0, null, RunState.UnexpectedError), details.Focused[^1].Focus);
        shell.StopInstance(instance);
        Assert.Equal(["Sample"], details.Stopped);
    }

    [AvaloniaFact]
    public void Tree_shows_status_icons_and_the_stop_button()
    {
        using var dir = new TempDir();
        var (shell, details, instance, testcase, step) = Open(dir);
        var window = new DataEditorWindow(shell);
        window.Width = 1200; window.Height = 800;
        window.Show();
        details.Snapshot = new RunStatusSnapshot(true,
        [
            new(testcase.Name, step.Name, "D1", "dev", RunState.Passed, ""),
            new(testcase.Name, step.Name, "D2", "dev", RunState.AssertionFailed, "expected 1"),
            new(testcase.Name, "OtherStep", "D1", "dev", RunState.UnexpectedError, "boom")
        ]);
        shell.RefreshRunStatus();
        var shots = Environment.GetEnvironmentVariable("UI_SCREENSHOT_DIR") ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ui-shots");
        Directory.CreateDirectory(shots);
        window.CaptureRenderedFrame()!.Save(System.IO.Path.Combine(shots, "editor-run-status.png"));
        window.Close();
    }

    [Fact]
    public void Selecting_a_node_narrows_the_run_views_to_it()
    {
        using var dir = new TempDir();
        var (shell, details, instance, testcase, step) = Open(dir);
        shell.SelectedNode = step;
        Assert.Equal(("Sample", new RunScope(testcase.Name, testcase.Index, step.Name)), details.Selected[^1]);
        shell.SelectedNode = testcase;
        Assert.Equal(("Sample", new RunScope(testcase.Name, testcase.Index, null)), details.Selected[^1]);
        shell.SelectedNode = instance;
        Assert.Equal(("Sample", (RunScope?)null), details.Selected[^1]);
    }
}

public class EarlierRunsInTheTreeTests
{
    private static object Req(string runId, string dataId, string env, string result = "PASS")
        => new { eventType = "request-completed", runId, testcaseIndex = 1, dataId, stepName = "CreateCustomer", result, httpStatus = result == "PASS" ? 201 : 500, durationMs = 5, errorMessage = result == "PASS" ? "" : "boom", failureCategory = result == "PASS" ? "" : "HttpStatus", environment = env };

    [AvaloniaFact]
    public void A_partial_rerun_keeps_the_results_of_the_rows_and_environments_it_did_not_run()
    {
        using var dir = new TempDir();
        var workbook = Path.Combine(dir.Path, "w.xlsx");
        Directory.CreateDirectory(dir.Path);
        const string first = "20261113_201500_abcdef123", second = "20261114_090000_abcdef124";
        // first run: three rows in two environments, all passed
        var oldFolder = FakeRun.Folder(workbook, "passed", "Run_1");
        foreach (var env in new[] { "qa", "staging" })
            FakeRun.Write(oldFolder, $"events_{first}_{env}.ndjson", new[] { "D1", "D2", "D3" }.Select(id => Req(first, id, env)).ToArray());
        File.SetLastWriteTimeUtc(Path.Combine(oldFolder, $"events_{first}_qa.ndjson"), new DateTime(2026, 11, 13, 20, 20, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(Path.Combine(oldFolder, $"events_{first}_staging.ndjson"), new DateTime(2026, 11, 13, 20, 20, 0, DateTimeKind.Utc));
        // second run: only row D2 in qa, and it failed
        var newFolder = FakeRun.Folder(workbook, "failed", "Run_2");
        FakeRun.Write(newFolder, $"events_{second}_qa.ndjson", Req(second, "D2", "qa", "FAIL"));

        var window = new MainWindow();
        var item = new InstanceInfo { Name = "x", FolderPath = dir.Path, WorkbookPath = workbook };
        Assert.True(window.LoadSavedRun(item, MainWindow.SavedRuns(item).First()));
        var snapshot = window.StatusForTests(item);
        Assert.Equal(6, snapshot.Outcomes.Count);   // 1 from the rerun + 5 rows/environments kept from the first run
        var badge = new RunBadge();
        badge.Apply(snapshot.Outcomes, false);
        Assert.Equal("✗", badge.Icon);
        Assert.Equal("5✓ 1✗", badge.Counts);
        // the failed row is the rerun's, the others are the earlier results
        Assert.Single(snapshot.Outcomes, o => o.State == RunState.AssertionFailed || o.State == RunState.UnexpectedError || o.Message == "boom");
    }

    [AvaloniaFact]
    public void A_full_run_alone_shows_only_its_own_results()
    {
        using var dir = new TempDir();
        var workbook = Path.Combine(dir.Path, "w.xlsx");
        const string only = "20261114_090000_abcdef124";
        FakeRun.Write(FakeRun.Folder(workbook, "passed", "Run_1"), $"events_{only}_qa.ndjson", new[] { "D1", "D2" }.Select(id => Req(only, id, "qa")).ToArray());
        var window = new MainWindow();
        var item = new InstanceInfo { Name = "y", FolderPath = dir.Path, WorkbookPath = workbook };
        Assert.True(window.LoadSavedRun(item, MainWindow.SavedRuns(item).First()));
        Assert.Equal(2, window.StatusForTests(item).Outcomes.Count);
    }
}
