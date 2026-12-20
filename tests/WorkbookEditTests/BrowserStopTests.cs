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
}
