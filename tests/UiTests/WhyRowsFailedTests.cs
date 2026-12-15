using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using LoadTestingTool.UI;
using Xunit;

namespace UiTests;

public class WhyRowsFailedTests
{
    [AvaloniaFact]
    public void The_run_summary_groups_failed_rows_by_cause()
    {
        static DashboardRequest Failed(string row, string error) => new("Cases", "Browser", "Case and sub case", row, "staging", "FAIL", 1200, "", error);
        var failed = Enumerable.Range(1, 170).Select(i => Failed("D" + (i + 1), "Request 81 (POST /FileUploadApplication/Upload): POST /FileUploadApplication/Upload answered 400."))
            .Concat(Enumerable.Range(1, 3).Select(i => Failed("D" + (i + 300), "Request 12 (GET /asp/list.asp): GET /asp/list.asp answered 500.")));
        var panel = MainWindow.WhyRowsFailed(failed)!;
        var window = new Window { Content = new ScrollViewer { Content = panel }, Width = 900, Height = 420 };
        window.Show();
        var texts = panel.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("170 rows  ·  Cases  ·  request 81 POST /FileUploadApplication/Upload", texts);
        Assert.Contains("your test", texts);
        Assert.Contains("3 rows  ·  Cases  ·  request 12 GET /asp/list.asp", texts);
        Assert.Contains("the server", texts);
        Assert.Null(MainWindow.WhyRowsFailed([]));
        if (Environment.GetEnvironmentVariable("UI_SCREENSHOT_DIR") is { Length: > 0 } shots) window.CaptureRenderedFrame()!.Save(Path.Combine(shots, "why-rows-failed.png"));
        window.Close();
    }
}
