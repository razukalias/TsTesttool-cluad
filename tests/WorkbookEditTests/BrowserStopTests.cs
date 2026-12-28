using System.Diagnostics;
using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

/// <summary>Stop: a Browser step that is in the middle of a long action (waiting for an element, with Slow motion) ends within seconds, not when the action times out.</summary>
public class BrowserStopTests
{
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    [Theory]
    [InlineData("headless")]
    [InlineData("visible")]
    public async Task A_stopped_browser_step_ends_at_once(string window)
    {
        if (!HasChrome) return;
        const string script =
            "await page.SetContentAsync(\"<body>no button here</body>\");\n"
            + "await page.ClickAsync(\"#never\");\n"           // waits up to the step's 60 s for an element that never comes
            + "await page.ClickAsync(\"#never-either\");";
        using var stop = new CancellationTokenSource();
        var watch = Stopwatch.StartNew();
        var running = new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "Web1", StepType = StepType.Browser, StepConfig = $$"""{"Channel":"chrome","Window":"{{window}}","SlowMoMs":500,"TimeoutSeconds":60,"Screenshot":"always"}""" },
            Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), TemplateText = script, CancellationToken = stop.Token,
        });
        await Task.Delay(4000);
        Assert.False(running.IsCompleted);
        var stoppedAt = watch.Elapsed;
        stop.Cancel();
        var result = await running.WaitAsync(TimeSpan.FromSeconds(30));
        var took = watch.Elapsed - stoppedAt;
        Assert.False(result.Succeeded);
        Assert.StartsWith("Stopped by the user", result.ErrorMessage);
        Assert.False(result.Outputs.ContainsKey("screenshot"));   // no picture of a page that is being closed
        Assert.True(took < TimeSpan.FromSeconds(6), $"the step took {took.TotalSeconds:0.0} s to end after Stop");
    }

    [Fact]
    public async Task A_step_that_reaches_its_time_limit_says_so_and_keeps_its_screenshot()
    {
        if (!HasChrome) return;
        var root = Directory.CreateTempSubdirectory("limit").FullName;
        using var limit = new CancellationTokenSource();   // what the runner does with the step's Timeout
        var watch = Stopwatch.StartNew();
        limit.CancelAfter(4000);
        var context = new LoadTestingTool.Domain.ExecutionContext();
        var result = await new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "Web1", StepType = StepType.Browser, StepConfig = """{"Channel":"chrome","TimeoutSeconds":60,"Screenshot":"on failure"}""" },
            Context = context, WorkspaceRoot = root, CancellationToken = limit.Token, StopToken = CancellationToken.None,
            TemplateText = "await page.SetContentAsync(\"<body>no button here</body>\");\nawait page.ClickAsync(\"#never\");\nawait page.ClickAsync(\"#never-either\");",
        });
        Assert.False(result.Succeeded);
        Assert.DoesNotContain("Stopped by the user", result.ErrorMessage);
        Assert.Contains("longer than its time limit", result.ErrorMessage);
        Assert.Contains("#never", result.ErrorMessage);   // the action it was busy with
        Assert.True(File.Exists(Path.Combine(root, result.Outputs["screenshot"]!.ToString()!)) || File.Exists(result.Outputs["screenshot"]!.ToString()));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(25), $"{watch.Elapsed.TotalSeconds:0} s");
    }
}
