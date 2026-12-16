using System.Text.RegularExpressions;
using LoadTestingTool.Domain;
using LoadTestingTool.Excel;
using LoadTestingTool.Execution;
using LoadTestingTool.Execution.LocalAi;
using LoadTestingTool.Execution.WebFlow;
using LoadTestingTool.MockServer;
using Xunit;
using Xunit.Abstractions;

namespace WorkbookEditTests;

/// <summary>
/// The "Hybrid smart scenarios" instance run like a person runs it: its mock server, the runner, the seven testcases; then what the tool suggests is
/// used (formulas, leave out, a change in View requests) and the testcases run again.
/// </summary>
[Collection("Hybrid")]
public class SmartInstanceTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"smartinst-{Guid.NewGuid():N}");
    private readonly string _aiBefore = LocalAiSettings.FilePath;
    private MockServerHost? _host;

    public void Dispose()
    {
        _host?.Dispose();
        HybridLoad.Clear();
        try { File.Delete(LocalAiSettings.FilePath); } catch (IOException) { }
        LocalAiSettings.FilePath = _aiBefore;
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private static void Ai(LocalAiMode mode)
    {
        LocalAiSettings.FilePath = Path.Combine(Path.GetTempPath(), "local-ai-" + Guid.NewGuid().ToString("N") + ".json");
        new LocalAiSettings { Mode = mode, KeepExamples = true }.Save();
    }

    [Fact]
    public void The_instance_has_seven_hybrid_testcases_of_three_rows_and_a_valid_mock_server()
    {
        var workbook = SampleInstance.BuildSmartScenarios(Path.Combine(_root, "Smart"), "DataEngine.xlsx", 8150);
        var folder = Path.GetDirectoryName(workbook)!;
        var config = MockServerConfig.Load(Path.Combine(folder, SampleInstance.MockConfigFile));
        Assert.Empty(config.Validate());
        Assert.True(File.Exists(Path.Combine(folder, "Databases", "smartcases.db")));
        var model = new WorkbookReader().Read(workbook);
        Assert.Equal(["AI_ChooseValue", "Fail_SignIn", "Fail_ServerError", "Fail_Slow", "Suggestions", "Noise", "MyChange"], model.Testcases.Select(t => t.Testcase).ToArray());
        Assert.All(model.Testcases, t =>
        {
            var step = Assert.Single(t.Steps);
            Assert.Equal(StepType.Browser, step.StepType);
            Assert.Contains("\"HybridLoad\":\"yes\"", step.StepConfig);
            Assert.True(File.Exists(Path.Combine(folder, "Templates", step.TemplateSource)));
        });
        Assert.Contains("Hybrid smart scenarios", File.ReadAllText(Path.Combine(folder, "README.md")));
    }

    private async Task<Dictionary<string, List<(string Row, bool Ok, string Error)>>> RunAll(string workbook, params string[] only)
    {
        HybridLoad.Clear();
        var folder = Path.GetDirectoryName(workbook)!;
        var model = new WorkbookReader().Read(workbook);
        var runner = new TestRunner(new HttpClient(), new AssertionEngine(), Path.Combine(folder, "Templates"), 120, features: new FeatureConfig { WorkspaceRoot = folder });
        var run = new RunResult { RunId = "r" + Guid.NewGuid().ToString("N")[..6], StartedAt = DateTimeOffset.Now };
        foreach (var testcase in model.Testcases.Where(t => only.Length == 0 || only.Contains(t.Testcase)))
            await runner.RunAsync(testcase, model, run, CancellationToken.None, executionMode: "sequential");
        HybridLoad.Clear();
        var results = run.Testcases.SelectMany(t => t.Requests).GroupBy(r => r.Testcase)
            .ToDictionary(g => g.Key, g => g.OrderBy(r => r.DataId).Select(r => (Row: r.DataId, Ok: r.Result == "PASS", Error: r.ErrorMessage ?? "")).ToList());
        foreach (var (name, rows) in results) output.WriteLine($"{name}: " + string.Join(" | ", rows.Select(r => $"{r.Row} {(r.Ok ? "ok" : "FAIL " + (r.Error.Length > 140 ? r.Error[..140] : r.Error))}")));
        return results;
    }

    /// <summary>Changes the step settings of a testcase in the workbook, as the Web tab does.</summary>
    private static void SetConfig(string workbook, string testcase, Func<string, string> change)
    {
        using var book = new ClosedXML.Excel.XLWorkbook(workbook);
        var sheet = book.Worksheet("config");
        var header = sheet.Row(1).CellsUsed().ToDictionary(c => c.GetString(), c => c.Address.ColumnNumber);
        foreach (var row in sheet.RowsUsed().Skip(1))
            if (row.Cell(header["testcase"]).GetString() == testcase)
                row.Cell(header["stepconfig"]).Value = change(row.Cell(header["stepconfig"]).GetString());
        book.Save();
    }

    private static WebFlowDefinition Recording(string folder, string script) =>
        WebFlowDefinition.Parse(File.ReadAllText(Directory.EnumerateFiles(Path.Combine(folder, "Templates"), Path.GetFileNameWithoutExtension(script) + "*.hybrid.json", SearchOption.AllDirectories).Single()));

    [Fact]
    public async Task The_instance_runs_shows_each_smart_part_and_passes_after_using_what_the_tool_suggests()
    {
        if (!File.Exists("/opt/google/chrome/chrome")) return;
        var port = MockServerHost.FreePort();
        var workbook = SampleInstance.BuildSmartScenarios(Path.Combine(_root, "Smart"), "DataEngine.xlsx", port);
        var folder = Path.GetDirectoryName(workbook)!;
        _host = new MockServerHost(MockServerConfig.Load(Path.Combine(folder, SampleInstance.MockConfigFile)), folder);
        _host.Start();
        Ai(LocalAiMode.Linking);

        var first = await RunAll(workbook);
        bool AllOk(string tc) => first[tc].All(r => r.Ok);
        bool LoadUsersFail(Dictionary<string, List<(string Row, bool Ok, string Error)>> run, string tc) => run[tc][0].Ok && run[tc].Skip(1).All(r => !r.Ok);
        Assert.True(AllOk("AI_ChooseValue"), "AI_ChooseValue");
        Assert.True(AllOk("Noise"), "Noise");
        foreach (var tc in new[] { "Fail_SignIn", "Fail_ServerError", "Fail_Slow", "Suggestions", "MyChange" }) Assert.True(LoadUsersFail(first, tc), tc);

        // Why rows failed, per testcase
        foreach (var (tc, cause, whose) in new[] { ("Fail_SignIn", "sign-in page", "the server"), ("Fail_ServerError", "the server failed (500)", "the server"), ("Fail_Slow", "no answer in time", "the server") })
        {
            var group = Assert.Single(FailureExplainer.Explain(first[tc].Where(r => !r.Ok).Select(r => (r.Row, tc, r.Error))));
            output.WriteLine($"{tc}: {group.Count}× {group.Where} · {group.Cause} · {group.Whose}");
            Assert.Contains(cause, group.Cause);
            Assert.Equal(whose, group.Whose);
        }

        // Suggestions: Use (all but the Windows user), run again
        var stamps = Recording(folder, "smart-stamps.csx");
        Assert.Equal(["stamp", "token", "ts", "user"], stamps.Suggestions.Select(s => s.Field).Order().ToArray());
        var formulas = string.Join("\\n", stamps.Suggestions.Where(s => s.Field != "user").Select(s => $"{s.Field} = {s.Formula}"));
        SetConfig(workbook, "Suggestions", c => c.TrimEnd('}') + ",\"HybridFormulas\":\"" + formulas + "\"}");

        // Noise: Use all
        var noise = Recording(folder, "smart-noise.csx").Noise.Select(n => n.Path).ToList();
        output.WriteLine("noise: " + string.Join(", ", noise));
        Assert.Contains(noise, p => p.EndsWith("/keepalive.asp"));
        Assert.Contains(noise, p => p.EndsWith("/collect"));
        Assert.Contains(noise, p => p.EndsWith("/emptypage.asp"));
        SetConfig(workbook, "Noise", c => c.TrimEnd('}') + ",\"HybridLeaveOut\":\"" + string.Join("\\n", noise) + "\"}");

        // My change in View requests: check = parent × 7 + 3
        var check = Recording(folder, "smart-check.csx");
        var save = WebFlowChanges.Keys(check.Requests).Single(k => k.Request.Method == "POST" && k.Path.EndsWith("/subcase_save.asp"));
        var parent = Regex.Match(save.Request.Body ?? "", @"parentId=\{\{(\w+)\}\}").Groups[1].Value;
        Assert.NotEmpty(parent);
        var body = Regex.Replace(save.Request.Body!, @"check=\d+", "check={{= (int.Parse(" + parent + ") * 7 + 3).ToString() }}");
        var change = WebFlowChanges.ToJson([new WebFlowChange { Method = "POST", Path = save.Path, Nth = save.Nth, Body = body }]);
        SetConfig(workbook, "MyChange", c => c.TrimEnd('}') + ",\"HybridStart\":\"new recording\",\"RequestChanges\":" + System.Text.Json.JsonSerializer.Serialize(change) + "}");

        var again = await RunAll(workbook, "Suggestions", "Noise", "MyChange");
        foreach (var tc in new[] { "Suggestions", "Noise", "MyChange" }) Assert.True(again[tc].All(r => r.Ok), tc);

        // without the local AI the colleague's case is taken
        Ai(LocalAiMode.Off);
        var off = await RunAll(workbook, "AI_ChooseValue");
        Assert.True(LoadUsersFail(off, "AI_ChooseValue"), "AI_ChooseValue without the local AI");
        var group2 = Assert.Single(FailureExplainer.Explain(off["AI_ChooseValue"].Where(r => !r.Ok).Select(r => (r.Row, "AI_ChooseValue", r.Error))));
        Assert.Contains("a save the server did not take", group2.Cause);

        using var http = new HttpClient();
        output.WriteLine(await http.GetStringAsync($"http://localhost:{port}/smart/report.asp"));
    }

    /// <summary>REGENERATE_SAMPLES=1 writes the ready-made copy into the repository's Instances folder.</summary>
    [Fact]
    public void The_ready_made_smart_instance_is_written_to_the_repository_when_asked()
    {
        if (Environment.GetEnvironmentVariable("REGENERATE_SAMPLES") != "1") return;
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "LoadTestingTool.csproj"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        var folder = Path.Combine(root!, "Instances", "Hybrid_SmartScenarios");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        SampleInstance.BuildSmartScenarios(folder, "SmartScenarios.xlsx");
        foreach (var empty in new[] { "Files", "Inputs", "Artifacts", "History", "Logs", "Results" }) { var dir = Path.Combine(folder, empty); if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
    }
}
