using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

public class HeadlessWinsTests
{
    private static RequestStep Step(string config) => new() { StepName = "Browser1", StepType = StepType.Browser, StepConfig = config };

    [Theory]
    [InlineData("{\"Window\":\"headless\",\"StepThrough\":\"yes\"}", true)]
    [InlineData("{\"window\":\"Headless\"}", true)]
    [InlineData("{\"Window\":\"visible\",\"StepThrough\":\"yes\"}", false)]
    [InlineData("{\"StepThrough\":\"yes\"}", false)]   // Window left out: stepping still opens its window, as before
    public void Only_a_Window_written_as_headless_counts(string config, bool expected)
        => Assert.Equal(expected, BrowserSessions.WindowWrittenAsHeadless(Step(config)));

    [Fact]
    public async Task A_headless_step_with_step_through_runs_without_opening_a_window_or_waiting()
    {
        if (!File.Exists("/opt/google/chrome/chrome")) return;
        var row = new LoadTestingTool.Domain.ExecutionContext();
        var result = await new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = Step("{\"Channel\":\"chrome\",\"Window\":\"headless\",\"StepThrough\":\"yes\",\"TimeoutSeconds\":20}"),
            Context = row, WorkspaceRoot = Path.GetTempPath(), TemplateText = "return 1;", CancellationToken = CancellationToken.None,
        });
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Contains("headless", result.Outputs["stepThrough"]?.ToString());
        Assert.StartsWith("Browser (", result.LogMethod);
        await BrowserSessions.CloseAsync(row);
    }
}
