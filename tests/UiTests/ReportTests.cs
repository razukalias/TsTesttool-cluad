using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using LoadTestingTool.UI;
using Xunit;

namespace UiTests;

public class ReportTests
{
    private const string OldRun = "20261110_090000_aaaaaaaaa";

    private static (MainWindow Window, List<InstanceInfo> Instances, string Root, string Previous) Build()
    {
        var root = Path.Combine(Path.GetTempPath(), "report_" + Guid.NewGuid().ToString("N")[..8]);
        InstanceInfo Make(string name)
        {
            var folder = Path.Combine(root, "Instances", name);
            Directory.CreateDirectory(folder);
            return new InstanceInfo { Name = name, FolderPath = folder };
        }
        var shop = Make("Shop"); var crm = Make("Crm");
        // Shop: an older run (passed) and a newer one with a failed step; Crm: one passed run.
        FakeRun.Write(FakeRun.Folder(Path.Combine(shop.FolderPath, "x.xlsx"), "passed", "Run_old"), $"events_{OldRun}.ndjson", FakeRun.Request(1, "D1", "Login"));
        FakeRun.Write(FakeRun.Folder(Path.Combine(shop.FolderPath, "x.xlsx"), "failed", "Run_new"), $"events_{FakeRun.RunId}.ndjson", FakeRun.Request(1, "D1", "Login"), FakeRun.Request(1, "D2", "Pay", "FAIL", 500, 300, "", "HttpStatus"), FakeRun.Request(2, "D1", "Search", "FAIL", 0, 50, "Timeout 60000ms exceeded", "Runtime"));
        FakeRun.Write(FakeRun.Folder(Path.Combine(crm.FolderPath, "x.xlsx"), "passed", "Run_1"), $"events_{FakeRun.RunId}.ndjson", FakeRun.Request(1, "C1", "Open"));
        File.WriteAllText(Path.Combine(root, "appsettings.json"), "{\"InstancesRoot\":\"Instances\",\"WorkbookName\":\"DataEngine.xlsx\"}");
        var previous = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(root);
        return (new MainWindow(), [shop, crm], root, previous);
    }

    [AvaloniaFact]
    public void A_report_holds_the_chosen_runs_with_failed_steps_and_their_errors_and_the_filters_narrow_it()
    {
        var (window, instances, root, previous) = Build();
        try
        {
            var all = window.CollectReportRuns(instances, new ReportFilter());
            Assert.Equal(["Crm", "Shop"], all.Select(r => r.Instance).OrderBy(x => x));            // the newest run of each
            var shop = all.Single(r => r.Instance == "Shop");
            Assert.Equal("FAILED", shop.Result);
            Assert.Equal(1, shop.Failed); Assert.Equal(1, shop.Unexpected); Assert.Equal(1, shop.Passed);

            var html = ReportBuilder.ToHtml(all, new ReportOptions { Title = "Nightly" });
            Assert.Contains("<title>Nightly</title>", html);
            Assert.Contains("Pay", html);                                                         // the failed step is listed
            Assert.Contains("Timeout 60000ms exceeded", html);                                    // with its error
            Assert.DoesNotContain(">Login<", html);                                               // a passed step is left out unless every step is asked for
            Assert.Contains(">Login<", ReportBuilder.ToHtml(all, new ReportOptions { AllSteps = true }).Replace("Login <span", "Login<"));

            Assert.Equal(["Shop"], window.CollectReportRuns(instances, new ReportFilter { Instance = "sho" }).Select(r => r.Instance));
            Assert.Equal(2, window.CollectReportRuns(instances, new ReportFilter { Instance = "Shop", LatestOnly = false }).Count);   // every run
            Assert.Equal(["Crm"], window.CollectReportRuns(instances, new ReportFilter { Status = "passed" }).Select(r => r.Instance));
            Assert.Equal(["Shop"], window.CollectReportRuns(instances, new ReportFilter { Status = "failed" }).Select(r => r.Instance));
            Assert.Equal(["Shop"], window.CollectReportRuns(instances, new ReportFilter { Testcase = "", Instance = "Shop", From = new DateTime(2026, 11, 12), To = new DateTime(2026, 11, 14) }).Select(r => r.Instance));
            Assert.Empty(window.CollectReportRuns(instances, new ReportFilter { From = new DateTime(2027, 1, 1) }));
        }
        finally { Directory.SetCurrentDirectory(previous); try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    [AvaloniaFact]
    public void The_report_window_saves_a_html_file_and_a_pdf_of_the_ticked_instances()
    {
        var (window, instances, root, previous) = Build();
        try
        {
            var report = new ReportWindow(instances, window.CollectReportRuns);
            report.Show();
            Assert.Equal(0, report.Create(Path.Combine(root, "none.html")));                     // nothing ticked: nothing in it
            foreach (var box in report.GetVisualDescendants().OfType<CheckBox>().Where(b => (b.Tag as string)?.StartsWith("report-instance-") == true)) box.IsChecked = true;
            var html = Path.Combine(root, "report.html"); var pdf = Path.Combine(root, "report.pdf");
            Assert.Equal(2, report.Create(html));
            Assert.Equal(2, report.Create(pdf));
            Assert.Contains("Shop", File.ReadAllText(html));
            var bytes = File.ReadAllBytes(pdf);
            Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
            Assert.True(bytes.Length > 1500);
            if (Environment.GetEnvironmentVariable("UI_SCREENSHOT_DIR") is { } shots) File.Copy(pdf, Path.Combine(shots, "report.pdf"), true);
            report.Close();
        }
        finally { Directory.SetCurrentDirectory(previous); try { Directory.Delete(root, true); } catch (IOException) { } }
    }
}

public class ErrorFileLinkTests
{
    [Fact]
    public void Files_named_in_an_error_text_become_buttons_only_when_they_exist()
    {
        using var dir = new TempDir(); Directory.CreateDirectory(dir.Path);
        var shot = Path.Combine(dir.Path, "a.png"); File.WriteAllText(shot, "x");
        var main = Path.Combine(dir.Path, "main.png"); File.WriteAllText(main, "x");
        var folder = Path.Combine(dir.Path, "snap"); Directory.CreateDirectory(folder);
        var text = $"Action 3: boom (screenshot of the window that failed: {shot}) (main page: {main}) (diagnostic snapshot: {folder}) (screenshot: {Path.Combine(dir.Path, "gone.png")})";
        var files = MainWindow.FilesNamedIn(text);
        Assert.Equal(["Open screenshot", "Open main page screenshot", "Open snapshot folder"], files.Select(f => f.Label));
        Assert.Equal(shot, files[0].Path);
    }
}

public class ReportAgentTests
{
    [Fact]
    public void A_run_that_agents_did_gets_an_agents_table_and_each_step_names_its_agent()
    {
        var run = new ReportRun { Instance = "I", RunId = "r", When = DateTime.Now, Steps = [new("T", "1", "local", "S", "HTTP", "PASSED", 10, "", "VM1"), new("T", "2", "local", "S", "HTTP", "FAILED", 30, "boom", "VM2")] };
        Assert.Equal(["VM1", "VM2"], run.ByAgent.Select(a => a.Agent));
        var html = ReportBuilder.ToHtml([run], new ReportOptions { AllSteps = true });
        Assert.Contains("<h3>Agents</h3>", html);
        Assert.Contains("· VM2", html);
        var plain = new ReportRun { Instance = "I", RunId = "r", When = DateTime.Now, Steps = [new("T", "1", "local", "S", "HTTP", "PASSED", 10, "")] };
        Assert.DoesNotContain("<h3>Agents</h3>", ReportBuilder.ToHtml([plain], new ReportOptions()));
    }
}

public class SmartOverviewTests
{
    [Fact]
    public void A_trace_and_a_comparison_named_in_an_error_get_their_buttons()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ov-" + Guid.NewGuid().ToString("N"), "Traces");
        Directory.CreateDirectory(dir);
        var trace = Path.Combine(dir, "Web-1.zip"); File.WriteAllText(trace, "x");
        var html = Path.Combine(Path.GetDirectoryName(dir)!, "cmp.html"); File.WriteAllText(html, "x");
        var files = MainWindow.FilesNamedIn($"Request 2: the page did not show “X”. (comparison: {html}) (trace: {trace})");
        Assert.Contains(files, f => f.Label == "Open trace" && f.Path == trace);
        Assert.Contains(files, f => f.Label == "Open comparison" && f.Path == html);
    }

    [Fact]
    public void The_report_lists_the_transactions_of_a_run()
    {
        var run = new LoadTestingTool.UI.ReportRun
        {
            Instance = "Shop", RunId = "r1", When = DateTime.Now,
            Steps = [new LoadTestingTool.UI.ReportStep("Load", "D1", "default", "Shop", "WebFlow", "PASSED", 900, "")],
            Transactions = [new LoadTestingTool.Execution.WebFlow.TransactionLog.Summary("Sign in", 40, 800, 2100, 2600, 2000, 3)],
        };
        var html = LoadTestingTool.UI.ReportBuilder.ToHtml([run], new LoadTestingTool.UI.ReportOptions());
        Assert.Contains("<h3>Transactions</h3>", html);
        Assert.Contains("Sign in", html);
        Assert.Contains("<span class=\"err\">2100</span>", html);   // the p95 is over the limit
    }
}
