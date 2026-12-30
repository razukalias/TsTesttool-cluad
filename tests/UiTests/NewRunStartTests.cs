using System.Reflection;
using Avalonia.Headless.XUnit;
using LoadTestingTool.UI;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

/// <summary>"＋ New run": the results of one suite are hidden until its next run; nothing is deleted.</summary>
public class NewRunStartTests
{
    private static string RunId(int n) => $"20261124_20{n:00}00_abcde{n:0000}";
    private static async Task Until(Func<bool> done) { for (var i = 0; i < 100 && !done(); i++) await Task.Delay(50); Assert.True(done()); }

    [Fact]
    public void Runs_after_it_add_up_and_never_fill_up_with_hidden_ones()
    {
        using var dir = new TempDir();
        var results = Path.Combine(dir.Path, "Results");
        RerunMergeTests.WriteRun(results, 1, Enumerable.Range(1, 5), (n, env) => n == 2);
        ShownRunChoice.StartEmpty(results);
        Assert.True(NewRunStart.IsEmpty(results));
        var empty = RunResultsReader.ReadLatest(results)!;
        Assert.True(empty.IsEmptyStart); Assert.Empty(empty.Rows); Assert.Single(empty.Runs); Assert.False(empty.IsEarlierRun);

        RerunMergeTests.WriteRun(results, 2, [1], (n, env) => false);
        Assert.False(NewRunStart.IsEmpty(results));
        Assert.Single(RunResultsReader.ReadLatest(results)!.Rows);
        RerunMergeTests.WriteRun(results, 3, [3, 4], (n, env) => true);
        var after = RunResultsReader.ReadLatest(results)!;
        Assert.Equal(3, after.Rows.Count);                                    // rows 1, 3 and 4; not 2 and 5
        Assert.Equal(5, RunResultsReader.ReadLatest(results, RunId(1))!.Rows.Count);   // the hidden run is still there to look at
        ShownRunChoice.Choose(results, RunId(1));                             // only looking: the start stays
        ShownRunChoice.Choose(results, null);
        Assert.Equal(3, RunResultsReader.ReadLatest(results)!.Rows.Count);
    }

    [Fact]
    public void Choosing_an_earlier_run_before_running_brings_everything_back()
    {
        using var dir = new TempDir();
        var results = Path.Combine(dir.Path, "Results");
        RerunMergeTests.WriteRun(results, 1, Enumerable.Range(1, 5), (n, env) => false);
        ShownRunChoice.StartEmpty(results);
        ShownRunChoice.Choose(results, null);
        Assert.False(File.Exists(Path.Combine(results, NewRunStart.FileName)));
        Assert.Equal(5, RunResultsReader.ReadLatest(results)!.Rows.Count);
    }

    [AvaloniaFact]
    public async Task The_button_empties_one_suite_and_it_stays_empty_after_a_restart()
    {
        using var dir = new TempDir(); using var other = new TempDir();
        var path = Samples.CreateLarge(dir, 3); var otherPath = Samples.CreateLarge(other, 3);
        foreach (var p in new[] { path, otherPath }) RerunMergeTests.WriteRun(Path.Combine(Path.GetDirectoryName(p)!, "Results"), 1, [1, 2, 3], (n, env) => n == 2, ["dev"], prefix: "CUST");
        var shell = new EditorShellViewModel([("Demo", path), ("Other", otherPath)], path);
        foreach (var node in shell.Instances) await shell.LoadAsync(node);
        await shell.RefreshResultsAsync();
        var vm = shell.Instances[0].Editor!;
        Assert.True(vm.HasRunOptions && vm.CanStartEmpty);                    // also with a single run
        vm.ShowFailedOnly = true;
        vm.StartEmptyCommand.Execute(null);
        await Until(() => vm.IsEmptyStart);
        Assert.Equal(DataEditorViewModel.EmptyRunLabel, vm.RunChoice);
        Assert.Equal(2, vm.RunOptions.Count);
        Assert.False(vm.HasResults || vm.CanStartEmpty || vm.ShowFailedOnly);
        Assert.Equal(3, vm.VisibleRows.Count);
        Assert.All(vm.VisibleRows, r => Assert.Null(r.Outcome));
        Assert.True(shell.Instances[1].Editor!.HasResults);

        var again = new EditorShellViewModel([("Demo", path)], path);         // the program is closed and opened
        await again.LoadAsync(again.Instances[0]); await again.RefreshResultsAsync();
        Assert.True(again.Instances[0].Editor!.IsEmptyStart);

        vm.RunChoice = vm.RunOptions[1];
        await Until(() => vm.HasResults);
        Assert.Single(vm.RunOptions);
        Assert.NotNull(vm.VisibleRows[0].Outcome);
    }

    [AvaloniaFact]
    public async Task The_dashboard_and_the_tree_are_empty_too_and_a_run_gets_an_id_of_now()
    {
        var root = Path.Combine(Path.GetTempPath(), "newrun_" + Guid.NewGuid().ToString("N")[..8]);
        var inst = Path.Combine(root, "Suites", "Demo");
        Directory.CreateDirectory(inst);
        var workbook = Path.Combine(inst, "Workbook.xlsx");
        using (var dir = new TempDir()) File.Copy(Samples.CreateLarge(dir, rows: 3), workbook);
        File.WriteAllText(Path.Combine(root, "appsettings.json"), "{\"InstancesRoot\":\"Suites\"}");
        const string old = "20261110_090000_aaaaaaaaa";
        FakeRun.Write(FakeRun.Folder(workbook, "failed", "Run_old"), $"events_{old}.ndjson",
            new { eventType = "request-completed", runId = old, testcaseIndex = 1, dataId = "CUST001", stepName = "CreateCustomer", result = "FAIL", httpStatus = 500, durationMs = 90L, errorMessage = "boom", failureCategory = "HTTP", environment = "" });
        FakeRun.Write(FakeRun.Folder(workbook, "passed", "Run_new"), $"events_{FakeRun.RunId}.ndjson", FakeRun.Request(1, "CUST001", "CreateCustomer"), FakeRun.Request(1, "CUST002", "CreateCustomer"));
        var previous = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(root);
        try
        {
            var dashboard = new MainWindow();
            var list = (System.Collections.IList)typeof(MainWindow).GetField("_instances", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dashboard)!;
            list.Clear();
            var item = new InstanceInfo { Name = "Demo", FolderPath = inst, WorkbookPath = workbook, CurrentRunId = old };
            var results = item.ResultsFolder;
            Assert.Equal(0, dashboard.StatusForTests(item).Outcomes.Count);   // the first look only finds the run
            ShownRunChoice.Choose(results, old);
            Assert.NotEmpty(dashboard.StatusForTests(item).Outcomes);

            ShownRunChoice.StartEmpty(results);
            Assert.Empty(dashboard.StatusForTests(item).Outcomes);
            Assert.Equal(string.Empty, item.CurrentRunId);

            var fresh = new MainWindow();                                     // opened again: the last run is not loaded
            var after = new InstanceInfo { Name = "Demo", FolderPath = inst, WorkbookPath = workbook, CurrentRunId = old };
            ((System.Collections.IList)typeof(MainWindow).GetField("_instances", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(fresh)!).Clear();
            Assert.Empty(fresh.StatusForTests(after).Outcomes);
            Assert.Equal(string.Empty, after.CurrentRunFolder);

            var config = (UiConfig)typeof(MainWindow).GetField("_config", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dashboard)!;
            config.SettingsFile = Path.Combine(root, "appsettings.json"); config.RunnerDll = Path.Combine(root, "no-runner.exe");   // the run is prepared, nothing is started
            // with an earlier run on the screen, a run must not take over the id (and date) of a saved run
            ShownRunChoice.Choose(results, old);
            await dashboard.RunFromEditorAsync("Demo", new RunRequest([1], []));
            Assert.StartsWith(DateTime.Now.ToString("yyyyMMdd"), item.CurrentRunId);
        }
        finally { Directory.SetCurrentDirectory(previous); }
    }
}
