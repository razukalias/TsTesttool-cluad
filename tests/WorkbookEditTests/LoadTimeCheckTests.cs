using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

/// <summary>"Must be there within N ms": a slow payload or frame shows up as a measured time, not only as a timeout.</summary>
public class LoadTimeCheckTests
{
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    [Fact]
    public void The_within_checks_are_timed_lines_and_say_which_frame()
    {
        var inFrame = new RecordedLocator("css", "#pay", Frames: [":is(iframe,frame)[name=\"pay\"]"]);
        var line = BrowserCode.Line(new RecordedAction("withinvisible", inFrame, "1500"));
        Assert.StartsWith("await Timed(\"", line);
        Assert.Contains("within 1500 ms", line);
        Assert.Contains("(in frame pay)", line);
        Assert.Contains(", 1500, async () => await page.FrameLocator(", line);
        Assert.Contains("NetworkIdle", BrowserCode.Line(new RecordedAction("withinidle", null, "3000")));
        Assert.Contains("Hidden", BrowserCode.Line(new RecordedAction("withingone", new RecordedLocator("css", "#spin"), "800")));
        Assert.Contains("Timed(", BrowserCode.Generate([new RecordedAction("withinvisible", new RecordedLocator("css", "#a"), "500")], checks: true));
    }

    [Fact]
    public async Task A_slow_element_passes_a_long_limit_and_fails_a_short_one_with_the_time()
    {
        if (!HasChrome) return;
        var script = "await page.SetContentAsync(\"<div id='box'></div><script>setTimeout(()=>{document.getElementById('box').innerHTML='<b id=late>x</b>'},700)</script>\");\n"
            + BrowserCode.Generate([new RecordedAction("withinvisible", new RecordedLocator("css", "#late"), "5000")], checks: true)
            + "\nawait page.SetContentAsync(\"<div id='box'></div><script>setTimeout(()=>{document.getElementById('box').innerHTML='<b id=late>x</b>'},700)</script>\");\n"
            + BrowserCode.Generate([new RecordedAction("withinvisible", new RecordedLocator("css", "#late"), "100")], checks: true);
        var step = new RequestStep { StepName = "Web", StepType = StepType.Browser, StepConfig = "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30}" };
        var result = await new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest { Step = step, Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), TemplateText = script, CancellationToken = CancellationToken.None });
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal(2, result.Checks.Count);
        Assert.True(result.Checks[0].Passed, result.Checks[0].Message);
        Assert.StartsWith("took ", result.Checks[0].Actual);
        Assert.False(result.Checks[1].Passed);
        Assert.Contains("more than the 100 ms", result.Checks[1].Message);
    }
}
