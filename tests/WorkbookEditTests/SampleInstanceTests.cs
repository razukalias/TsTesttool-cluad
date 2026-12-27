using LoadTestingTool.Domain;
using LoadTestingTool.Excel;
using LoadTestingTool.Execution;
using LoadTestingTool.MockServer;
using Xunit;

namespace WorkbookEditTests;

public class SampleInstanceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"sample-{Guid.NewGuid():N}");
    private MockServerHost? _host;

    public SampleInstanceTests() => Directory.CreateDirectory(_root);
    public void Dispose() { _host?.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string Build(out string settings, int port)
    {
        settings = Path.Combine(_root, "appsettings.json");
        return SampleInstance.Build(Path.Combine(_root, "Sample"), "DataEngine.xlsx", port, settings);
    }

    [Fact]
    public void BuildWritesWorkbookFilesMockConfigAndProfile()
    {
        var workbook = Build(out var settings, 8099);
        var folder = Path.GetDirectoryName(workbook)!;
        Assert.True(File.Exists(Path.Combine(folder, "Files", "sample.db")));
        Assert.True(File.Exists(Path.Combine(folder, SampleInstance.MockConfigFile)));
        Assert.DoesNotContain("Connections", File.Exists(settings) ? File.ReadAllText(settings) : string.Empty);   // the SQL step carries its own connection string: nothing is registered in appsettings
        var config = MockServerConfig.Load(Path.Combine(folder, SampleInstance.MockConfigFile));
        Assert.Empty(config.Validate());
        var model = new WorkbookReader().Read(workbook);
        var steps = model.Testcases.SelectMany(t => t.Steps).Select(r => r.StepType).Distinct().ToList();
        foreach (var type in new[] { StepType.Http, StepType.Wcf, StepType.GraphQL, StepType.Sql, StepType.File, StepType.Script, StepType.If, StepType.While, StepType.For, StepType.ForEach, StepType.ActionManual })
            Assert.Contains(type, steps);
        Assert.All(model.Testcases, t => Assert.Contains(t.Steps, r => r.Enabled));   // the runner refuses a run with a testcase that has no enabled step
        using var book = new ClosedXML.Excel.XLWorkbook(workbook);
        var sheet = book.Worksheet("config");
        var noteColumn = sheet.Row(1).CellsUsed().Single(c => c.GetString() == "note").Address.ColumnNumber;
        for (var row = 2; row <= sheet.LastRowUsed()!.RowNumber(); row++) Assert.False(string.IsNullOrWhiteSpace(sheet.Cell(row, noteColumn).GetString()), $"row {row}");
    }

    [Fact]
    public async Task EveryEnabledTestcaseRunsAndPassesAgainstTheMockServer()
    {
        var port = MockServerHost.FreePort();
        var workbook = Build(out var settings, port);
        var folder = Path.GetDirectoryName(workbook)!;
        _host = new MockServerHost(MockServerConfig.Load(Path.Combine(folder, SampleInstance.MockConfigFile))); _host.Start();
        var model = new WorkbookReader().Read(workbook);
        var features = new FeatureConfig { WorkspaceRoot = folder };
        var runner = new TestRunner(new HttpClient(), new AssertionEngine(), Path.Combine(folder, "Templates"), 30, features: features);
        var run = new RunResult { RunId = "r", StartedAt = DateTimeOffset.Now };
        var previous = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(folder);
        try
        {
            foreach (var testcase in model.Testcases)
                await runner.RunAsync(testcase, model, run, CancellationToken.None, executionMode: "sequential");
        }
        finally { Directory.SetCurrentDirectory(previous); }
        var failures = run.Testcases.SelectMany(t => t.Requests).Where(r => r.Result != "PASS" && r.Result != "SKIPPED")
            .Select(r => $"{r.Testcase}/{r.StepName}: {r.ErrorMessage} {string.Join("; ", r.Assertions.Where(a => a.Result == "FAIL").Select(a => $"{a.ResponsePath} expected '{a.ExpectedValue}' got '{a.ActualValue}'"))}").ToList();
        Assert.True(failures.Count == 0, string.Join("\n", failures));
        Assert.Equal(["Calc", "GetOrderGql", "GetOrderSoap"], run.Testcases.SelectMany(t => t.Requests).Select(r => r.StepName).Where(n => n is "Calc" or "GetOrderGql" or "GetOrderSoap").Distinct().Order().ToArray());
        Assert.True(File.Exists(Path.Combine(folder, "Artifacts", "sample-output.txt")));
        Assert.True(File.Exists(Path.Combine(folder, "Artifacts", "people.xlsx")));
        var steps = run.Testcases.SelectMany(t => t.Requests).ToList();
        Assert.Equal(3, steps.Count(r => r.StepName == "EchoPerson"));    // one call per row of people.csv
        Assert.Contains(steps, r => r.StepName == "InfoFile" && r.ResponseBody.Contains("sizeBytes"));
    }

    [Fact]
    public async Task TheSimpleInstanceRunsOneHttpStepAgainstItsOwnMockServer()
    {
        var port = MockServerHost.FreePort();
        var workbook = SampleInstance.BuildSimple(Path.Combine(_root, "Simple"), "DataEngine.xlsx", port);
        var folder = Path.GetDirectoryName(workbook)!;
        var config = MockServerConfig.Load(Path.Combine(folder, SampleInstance.MockConfigFile));
        Assert.Empty(config.Validate());
        _host = new MockServerHost(config); _host.Start();
        var model = new WorkbookReader().Read(workbook);
        Assert.Equal([StepType.Http], model.Testcases.SelectMany(t => t.Steps).Select(r => r.StepType).Distinct().ToArray());
        var runner = new TestRunner(new HttpClient(), new AssertionEngine(), Path.Combine(folder, "Templates"), 30, features: new FeatureConfig { WorkspaceRoot = folder });
        var run = new RunResult { RunId = "r", StartedAt = DateTimeOffset.Now };
        foreach (var testcase in model.Testcases) await runner.RunAsync(testcase, model, run, CancellationToken.None, executionMode: "sequential");
        var results = run.Testcases.SelectMany(t => t.Requests).ToList();
        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.True(r.Result == "PASS", $"{r.StepName}: {r.ErrorMessage}"));
    }

    [Fact]
    public async Task The_shared_browser_instance_reads_a_page_asks_the_rest_route_and_finishes_in_the_same_page()
    {
        var port = MockServerHost.FreePort();
        var workbook = SampleInstance.BuildSharedBrowser(Path.Combine(_root, "Shared"), "DataEngine.xlsx", port);
        var folder = Path.GetDirectoryName(workbook)!;
        var config = MockServerConfig.Load(Path.Combine(folder, SampleInstance.MockConfigFile));
        Assert.Empty(config.Validate());
        var model = new WorkbookReader().Read(workbook);
        Assert.Equal([StepType.Browser, StepType.Http, StepType.Browser], model.Testcases.Single().Steps.Select(r => r.StepType).ToArray());
        if (!File.Exists("/opt/google/chrome/chrome")) return;   // the rest needs Chrome
        _host = new MockServerHost(config); _host.Start();
        var runner = new TestRunner(new HttpClient(), new AssertionEngine(), Path.Combine(folder, "Templates"), 60, features: new FeatureConfig { WorkspaceRoot = folder });
        var run = new RunResult { RunId = "r", StartedAt = DateTimeOffset.Now };
        foreach (var testcase in model.Testcases) await runner.RunAsync(testcase, model, run, CancellationToken.None, executionMode: "sequential");
        var failures = run.Testcases.SelectMany(t => t.Requests).Where(r => r.Result != "PASS")
            .Select(r => $"{r.Testcase}/{r.StepName}: {r.ErrorMessage} {string.Join("; ", r.Assertions.Where(a => a.Result == "FAIL").Select(a => $"{a.ResponsePath} expected '{a.ExpectedValue}' got '{a.ActualValue}'"))}").ToList();
        Assert.True(failures.Count == 0, string.Join("\n", failures));
        Assert.Equal(6, run.Testcases.SelectMany(t => t.Requests).Count());   // 3 steps, 2 data rows
        Assert.Equal(["Approved: AP-O-100", "Approved: AP-O-200"], run.Testcases.SelectMany(t => t.Requests).Where(r => r.StepName == "UseApproval").Select(r => (System.Text.Json.Nodes.JsonNode.Parse(r.ResponseBody)!["result"]!).ToString()).ToArray());
    }

    [Theory]
    [InlineData("")]                                // headless
    [InlineData(",\"Window\":\"visible\"")]       // needs a screen (xvfb-run); skipped without
    public async Task A_chain_of_shared_browser_steps_runs_through_with_step_through_no(string options)
    {
        if (!File.Exists("/opt/google/chrome/chrome")) return;
        if (options.Length > 0 && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) return;
        var port = MockServerHost.FreePort();
        var workbook = SampleInstance.BuildSharedBrowser(Path.Combine(_root, "Chain" + (options.Length > 0 ? "V" : "H")), "DataEngine.xlsx", port, chain: true, browserOptions: options);
        var folder = Path.GetDirectoryName(workbook)!;
        var config = MockServerConfig.Load(Path.Combine(folder, SampleInstance.MockConfigFile));
        var model = new WorkbookReader().Read(workbook);
        Assert.Equal(["ReadOrder", "Approve", "UseApproval", "UseApprovalCopy"], model.Testcases.Single().Steps.Select(r => r.StepName).ToArray());
        _host = new MockServerHost(config); _host.Start();
        var runner = new TestRunner(new HttpClient(), new AssertionEngine(), Path.Combine(folder, "Templates"), 60, features: new FeatureConfig { WorkspaceRoot = folder });
        var run = new RunResult { RunId = "r", StartedAt = DateTimeOffset.Now };
        foreach (var testcase in model.Testcases) await runner.RunAsync(testcase, model, run, CancellationToken.None, executionMode: "sequential");
        var requests = run.Testcases.SelectMany(t => t.Requests).ToList();
        Assert.Equal(8, requests.Count);   // 4 steps, 2 data rows
        var failed = requests.Where(r => r.Result != "PASS").Select(r => $"{r.StepName}: {r.Result} {r.ErrorMessage} {string.Join("; ", r.Assertions.Where(x => x.Result == "FAIL").Select(x => x.ResponsePath))}").ToList();
        Assert.True(failed.Count == 0, string.Join("\n", failed));
        Assert.All(requests.Where(r => r.StepName == "UseApprovalCopy"), r => Assert.Contains("Approved: AP-", System.Text.Json.Nodes.JsonNode.Parse(r.ResponseBody)!["result"]!.ToString()));
    }

    /// <summary>REGENERATE_SAMPLES=1 writes the ready-made copy of the shared browser instance into the repository's Instances folder.</summary>
    [Fact]
    public void The_ready_made_shared_browser_instance_is_written_to_the_repository_when_asked()
    {
        if (Environment.GetEnvironmentVariable("REGENERATE_SAMPLES") != "1") return;
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "LoadTestingTool.csproj"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        var folder = Path.Combine(root!, "Instances", "DataEngine_SharedBrowser");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        SampleInstance.BuildSharedBrowser(folder, "SharedBrowser.xlsx", 8130);
        foreach (var empty in new[] { "Files", "Inputs", "Artifacts", "History", "Logs", "Results" }) { var dir = Path.Combine(folder, empty); if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
    }

    [Fact]
    public void A_password_is_saved_encrypted_and_only_decrypts_with_the_same_key()
    {
        var keyFile = Path.Combine(Path.GetTempPath(), "dekey-" + Guid.NewGuid().ToString("N"), "secret.key");
        var protector = new SecretProtector(keyFile);
        var saved = protector.Protect("S3cret;pw");
        Assert.StartsWith("enc:v1:", saved);
        Assert.DoesNotContain("S3cret", saved);
        Assert.NotEqual(saved, protector.Protect("S3cret;pw"));   // a new random nonce each time
        Assert.Equal("S3cret;pw", new SecretProtector(keyFile).Unprotect(saved));
        Assert.Equal("plain", protector.Unprotect("plain"));   // text that is not encrypted passes through
        // another key (another computer or user) cannot read it, and says what to do
        var other = new SecretProtector(Path.Combine(Path.GetTempPath(), "dekey-" + Guid.NewGuid().ToString("N"), "secret.key"));
        other.Protect("x");
        var ex = Assert.Throws<InvalidDataException>(() => other.Unprotect(saved));
        Assert.Contains("Set password", ex.Message);
        // a missing key file is not created by reading
        Assert.Throws<InvalidDataException>(() => new SecretProtector(Path.Combine(Path.GetTempPath(), "dekey-" + Guid.NewGuid().ToString("N"), "none.key")).Unprotect(saved));
    }

    [Fact]
    public void The_connection_string_gets_the_decrypted_password_at_the_marker_and_logs_hide_it()
    {
        var protector = new SecretProtector(Path.Combine(Path.GetTempPath(), "dekey-" + Guid.NewGuid().ToString("N"), "secret.key"));
        var saved = protector.Protect("p;w \"1\"");
        var built = SqlConnectionStrings.Build("Server=db1;User Id=app;Password={password};TrustServerCertificate=true", saved, protector, t => t);
        Assert.Equal("Server=db1;User Id=app;Password=\"p;w \"\"1\"\"\";TrustServerCertificate=true", built);
        Assert.Equal("Server=db1;User Id=app;Password=simple", SqlConnectionStrings.Build("Server=db1;User Id=app;", protector.Protect("simple"), protector, t => t).Replace("Password=simple", "Password=simple"));
        Assert.DoesNotContain("S3", SqlConnectionStrings.Mask("Server=db1;Password=S3cret;Pwd='a b';Database=x"));
        Assert.Equal("Server=db1;Password=***;Pwd=***;Database=x", SqlConnectionStrings.Mask("Server=db1;Password=S3cret;Pwd='a b';Database=x"));
        Assert.Equal("Data Source=Files/sample.db", SqlConnectionStrings.Build("Data Source=Files/sample.db", null, protector, t => t));
    }
}
