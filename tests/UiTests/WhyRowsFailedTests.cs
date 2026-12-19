using Avalonia.LogicalTree;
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
        Assert.Contains("not sure", texts);
        Assert.Contains("3 rows  ·  Cases  ·  request 12 GET /asp/list.asp", texts);
        Assert.Contains("the server", texts);
        Assert.Null(MainWindow.WhyRowsFailed([]));
        if (Environment.GetEnvironmentVariable("UI_SCREENSHOT_DIR") is { Length: > 0 } shots) window.CaptureRenderedFrame()!.Save(Path.Combine(shots, "why-rows-failed.png"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Explain_in_words_shows_up_with_explanations_on_and_asks_the_local_model()
    {
        using var dir = new TempDir();
        var old = LoadTestingTool.Execution.LocalAi.LocalAiSettings.FilePath;
        LoadTestingTool.Execution.LocalAi.LocalAiSettings.FilePath = Path.Combine(dir.Path, "local-ai.json");
        var listener = new System.Net.HttpListener();
        var port = FreePort();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                System.Net.HttpListenerContext c;
                try { c = await listener.GetContextAsync(); } catch { return; }
                var bytes = System.Text.Encoding.UTF8.GetBytes("{\"choices\":[{\"message\":{\"content\":\"Why: the list page fails under load.\"}}]}");
                c.Response.ContentType = "application/json";
                await c.Response.OutputStream.WriteAsync(bytes);
                c.Response.Close();
            }
        });
        try
        {
            static DashboardRequest Failed(string row) => new("Cases", "Browser", "Case", row, "staging", "FAIL", 1200, "", "Request 12 (GET /asp/list.asp): GET /asp/list.asp answered 500.");
            Assert.Empty(MainWindow.WhyRowsFailed([Failed("D1")])!.GetLogicalDescendants().OfType<Button>().Where(b => Equals(b.Tag, "explain-in-words")));   // off: no button
            new LoadTestingTool.Execution.LocalAi.LocalAiSettings { Mode = LoadTestingTool.Execution.LocalAi.LocalAiMode.LinkingAndExplanations, Source = LoadTestingTool.Execution.LocalAi.ModelSource.Server, ModelAddress = $"http://127.0.0.1:{port}/v1" }.Save();
            var panel = MainWindow.WhyRowsFailed([Failed("D1"), Failed("D2")])!;
            var window = new Window { Content = new ScrollViewer { Content = panel }, Width = 900, Height = 420 };
            window.Show();
            var button = panel.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, "explain-in-words"));
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var answer = panel.GetVisualDescendants().OfType<TextBlock>().Single(t => Equals(t.Tag, "explain-answer"));
            for (var i = 0; i < 100 && !(answer.Text ?? "").StartsWith("Local AI:"); i++) { await Task.Delay(50); Avalonia.Threading.Dispatcher.UIThread.RunJobs(); }
            Assert.Equal("Local AI: Why: the list page fails under load.", answer.Text);
            Assert.Equal("Explain again", button.Content);
            window.Close();
        }
        finally { listener.Stop(); LoadTestingTool.Execution.LocalAi.LocalAiSettings.FilePath = old; }
    }

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return port;
    }
}
