using LoadTestingTool.Domain;
using LoadTestingTool.Editing;
using LoadTestingTool.Excel;
using LoadTestingTool.Execution;
using LoadTestingTool.MockServer;
using Xunit;

namespace WorkbookEditTests;

/// <summary>Every example per step type runs and passes, so a change elsewhere cannot break one unnoticed. Desktop (Windows) and the manual check (a person) are only built.</summary>
public class StepExamplesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"examples-{Guid.NewGuid():N}");
    public StepExamplesTests() => Directory.CreateDirectory(_root);
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(_root, true); } catch (IOException) { } }

    public static TheoryData<string> Runnable() => new(StepExamples.All.Select(e => e.Type).Where(t => t is not ("Desktop" or "ActionManual")));

    private static async Task<List<RequestResult>> RunAsync(string workbook)
    {
        var folder = Path.GetDirectoryName(workbook)!;
        var mock = Path.Combine(folder, SampleInstance.MockConfigFile);
        using var host = File.Exists(mock) ? new MockServerHost(MockServerConfig.Load(mock), folder) : null;
        host?.Start();
        var model = new WorkbookReader().Read(workbook);
        var runner = new TestRunner(new HttpClient(), new AssertionEngine(), Path.Combine(folder, "Templates"), 60, features: new FeatureConfig { WorkspaceRoot = folder });
        var run = new RunResult { RunId = "r", StartedAt = DateTimeOffset.Now };
        foreach (var testcase in model.Testcases) await runner.RunAsync(testcase, model, run, CancellationToken.None, executionMode: "parallel");   // as a new instance runs
        return run.Testcases.SelectMany(t => t.Requests).ToList();
    }

    private static string Failures(IEnumerable<RequestResult> results) => string.Join("\n", results.Where(r => r.Result != "PASS" && r.Result != "SKIPPED")
        .Select(r => $"{r.Testcase}/{r.DataId}/{r.StepName}: {r.Result} {r.ErrorMessage} {string.Join("; ", r.Assertions.Where(a => a.Result == "FAIL").Select(a => $"{a.ResponsePath} expected '{a.ExpectedValue}' got '{a.ActualValue}'"))} | {r.ResponseBody}"));

    [Theory]
    [MemberData(nameof(Runnable))]
    public async Task The_example_of_a_step_type_runs_and_passes(string type)
    {
        if (type == "Web" && !File.Exists("/opt/google/chrome/chrome")) return;
        var workbook = StepExamples.Build(Path.Combine(_root, type), [type], port: MockServerHost.FreePort(), smtpPort: MockServerHost.FreePort());
        var results = await RunAsync(workbook);
        Assert.True(Failures(results).Length == 0, Failures(results));
        Assert.Contains(results, r => r.Result == "PASS");
        int Count(string step) => results.Count(r => r.StepName == step && r.Result == "PASS");
        switch (type)
        {
            case "Poll": Assert.Equal(6, Count("GetJob")); break;          // 3 tries, 2 rows
            case "While": Assert.Equal(6, Count("TakeItem")); break;
            case "For": Assert.Equal(6, Count("OpenPage")); Assert.Equal(4, Count("OpenPart")); break;
            case "ForEach": Assert.Equal(6, Count("ShowItem")); Assert.Equal(6, Count("ShowPerson")); break;
            case "If": Assert.Equal(1, Count("GiveDiscount")); Assert.Equal(1, Count("NormalPrice")); break;
            case "Call": Assert.Equal(3, Count("NewCustomer")); break;
        }
    }

    [Fact]
    public async Task The_practice_website_has_finished_recordings_that_pass_and_open_in_the_recorder()
    {
        if (!File.Exists("/opt/google/chrome/chrome")) return;
        var workbook = StepExamples.BuildPractice(Path.Combine(_root, "Practice"), port: MockServerHost.FreePort());
        Assert.Empty(WorkbookValidator.Validate(WorkbookDocument.Load(workbook)).Select(p => p.Message));
        var results = await RunAsync(workbook);
        Assert.True(Failures(results).Length == 0, Failures(results));
        Assert.Equal(5, results.Count(r => r.Result == "PASS"));
        // Edit recording reads the script back as the actions it was recorded as: the popup is a line of its own
        var actions = BrowserCode.ParseScript(File.ReadAllText(Path.Combine(_root, "Practice", "Templates", "practice-attach.csx")));
        Assert.Equal(13, actions.Count);
        Assert.Contains(actions, a => a.Name == "The case number is locked");
        Assert.Contains(actions, a => a.Kind == "popup");
        Assert.DoesNotContain(actions, a => a.Kind == "code");
    }

    [Fact]
    public async Task The_small_upload_window_also_works_in_a_visible_run()
    {
        if (!File.Exists("/opt/google/chrome/chrome") || Environment.GetEnvironmentVariable("DISPLAY") is null) return;
        var workbook = StepExamples.BuildPractice(Path.Combine(_root, "Visible"), port: MockServerHost.FreePort());
        var folder = Path.GetDirectoryName(workbook)!;
        using (var book = new ClosedXML.Excel.XLWorkbook(workbook))
        {
            var config = book.Worksheet("config");
            var column = config.Row(1).CellsUsed().First(c => c.GetString().Equals("stepconfig", StringComparison.OrdinalIgnoreCase)).Address.ColumnNumber;
            foreach (var row in config.RowsUsed().Skip(1)) row.Cell(column).Value = "{\"Channel\":\"chrome\",\"Window\":\"visible\"}";
            book.Save();
        }
        using var host = new MockServerHost(MockServerConfig.Load(Path.Combine(folder, SampleInstance.MockConfigFile)), folder); host.Start();
        var model = new WorkbookReader().Read(workbook);
        var runner = new TestRunner(new HttpClient(), new AssertionEngine(), Path.Combine(folder, "Templates"), 60, features: new FeatureConfig { WorkspaceRoot = folder });
        var run = new RunResult { RunId = "v", StartedAt = DateTimeOffset.Now };
        await runner.RunAsync(model.Testcases[1], model, run, CancellationToken.None, executionMode: "sequential");
        var results = run.Testcases.SelectMany(t => t.Requests).ToList();
        Assert.True(Failures(results).Length == 0, Failures(results));
    }

    [Fact]
    public void All_the_examples_fit_in_one_instance()
    {
        var all = StepExamples.All.Select(e => e.Type).ToList();   // that the list has every step type is checked in the app's tests
        var workbook = StepExamples.Build(Path.Combine(_root, "All"), all, practice: new(@"C:\Tools\LoadTestingTool.UI.exe", "--practice-window"));
        var folder = Path.GetDirectoryName(workbook)!;
        var model = new WorkbookReader().Read(workbook);
        Assert.Equal("Manual", model.Testcases[^1].Testcase);   // waits for a person, so it comes last
        var size = StepExamples.Size(all);
        Assert.Equal(size.Testcases, model.Testcases.Count);
        Assert.Equal(size.Steps, model.Testcases.Sum(t => t.Steps.Count));
        var names = model.Testcases.SelectMany(t => t.Steps).Select(s => s.StepName).ToList();
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());   // an EXPECTED column belongs to one step
        Assert.Empty(MockServerConfig.Load(Path.Combine(folder, SampleInstance.MockConfigFile)).Validate());
        Assert.Empty(WorkbookValidator.Validate(WorkbookDocument.Load(workbook)).Select(p => p.Message));   // a new user sees "No problems"
        Assert.Contains(@"Launch(@""C:\Tools\LoadTestingTool.UI.exe"", @""--practice-window"")", File.ReadAllText(Path.Combine(folder, "Templates", "practice.csx")));
    }

    [Fact]
    public async Task Several_examples_run_together_in_one_instance_twice()
    {
        var types = StepExamples.All.Select(e => e.Type).Where(t => t is not ("Desktop" or "ActionManual" or "Web")).ToList();
        var workbook = StepExamples.Build(Path.Combine(_root, "Many"), types, port: MockServerHost.FreePort(), smtpPort: MockServerHost.FreePort());
        for (var i = 0; i < 2; i++) { var results = await RunAsync(workbook); Assert.True(Failures(results).Length == 0, Failures(results)); }
    }

    [Fact]
    public void An_example_without_calls_has_no_mock_server_and_each_new_one_gets_its_own_port()
    {
        StepExamples.Build(Path.Combine(_root, "DataEngine_sql"), ["SQL"]);
        Assert.False(File.Exists(Path.Combine(_root, "DataEngine_sql", SampleInstance.MockConfigFile)));
        Assert.False(StepExamples.Size(["SQL"]).MockServer);
        var first = StepExamples.NextPort(_root);
        StepExamples.Build(Path.Combine(_root, "DataEngine_a"), ["HTTP"], port: first);
        Assert.NotEqual(first, StepExamples.NextPort(_root));
        Assert.Throws<ArgumentException>(() => StepExamples.Build(Path.Combine(_root, "none"), []));
    }
}
