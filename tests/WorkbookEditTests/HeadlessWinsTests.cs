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

public class HeadlessWinsEverywhereTests
{
    private static RequestStep Step(string config) => new() { StepName = "B", StepType = StepType.Browser, StepConfig = config };

    [Fact]
    public void A_headless_step_with_step_through_keeps_its_timeout_and_the_step_through_alone_does_not()
    {
        var runner = typeof(TestRunner).GetMethod("IsSteppedBrowserStep", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        bool Stepped(string config) => (bool)runner.Invoke(null, [Step(config)])!;
        Assert.False(Stepped("{\"Window\":\"headless\",\"StepThrough\":\"yes\"}"));   // runs unattended: the step timeout applies
        Assert.True(Stepped("{\"StepThrough\":\"yes\"}"));
        Assert.True(Stepped("{\"Window\":\"visible\",\"StepThrough\":\"yes\"}"));
    }

    [Fact]
    public void Headless_wins_only_for_a_browser_of_the_steps_own()
    {
        var on = new BrowserStepOptions { StepThrough = "yes" };
        Assert.True(BrowserSessions.HeadlessWins(Step("{\"Window\":\"headless\"}"), on));
        Assert.False(BrowserSessions.HeadlessWins(Step("{\"Window\":\"headless\"}"), new BrowserStepOptions { StepThrough = "yes", UseBrowserOf = "B1" }));
        Assert.False(BrowserSessions.HeadlessWins(Step("{\"Window\":\"headless\"}"), new BrowserStepOptions { StepThrough = "no" }));
    }
}
