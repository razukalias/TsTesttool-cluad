using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

/// <summary>A visible (or stepped) Browser run gives the step's Actions list too, like a hidden run.</summary>
public class VisibleRunActionsTests
{
    private static bool CanShow => File.Exists("/opt/google/chrome/chrome") && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"));

    private static Task<StepResult> Run(string config, string script)
        => new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "Browser1", StepType = StepType.Browser, StepConfig = config },
            Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), TemplateText = script, CancellationToken = CancellationToken.None,
        });

    [Fact]
    public async Task A_visible_run_lists_its_actions_with_a_failed_check_and_a_failed_action()
    {
        if (!CanShow) return;
        var passed = await Run("{\"Channel\":\"chrome\",\"Window\":\"visible\"}",
            "await page.SetContentAsync(\"<input id='q'><p id='p'>price 12</p>\");\n"
            + "await page.Locator(\"#q\").FillAsync(\"x\");\n"
            + "await Check(\"has text 99\", async () => await Assertions.Expect(page.Locator(\"#p\")).ToHaveTextAsync(\"price 99\", new() { Timeout = 500 }), page.Locator(\"#p\"));\n"
            + "return 1;");
        Assert.Equal(["passed", "passed", "failed", "passed"], passed.Actions.Select(a => a.Status));
        Assert.Contains("has text 99", passed.Actions[2].Error);
        Assert.Contains("FillAsync", passed.Actions[1].Code);

        var failed = await Run("{\"Channel\":\"chrome\",\"Window\":\"visible\",\"TimeoutSeconds\":3}",
            "await page.SetContentAsync(\"<p>x</p>\");\nawait page.Locator(\"#nope\").ClickAsync(new() { Timeout = 500 });\nreturn 1;");
        Assert.False(failed.Succeeded);
        Assert.Equal(["passed", "failed", "notrun"], failed.Actions.Select(a => a.Status));
        Assert.Contains("nope", failed.Actions[1].Error);
        Assert.True(failed.Actions[1].Ms > 0);
    }

    [Fact]
    public void A_stepped_run_lists_skipped_changed_and_not_run_actions()
    {
        var stepping = new BrowserStepThrough("Browser1");
        stepping.LoadItems("await page.GotoAsync(\"https://a\");\nawait page.Locator(\"#a\").ClickAsync();\nawait page.Locator(\"#b\").ClickAsync();\nawait page.Locator(\"#c\").ClickAsync();");
        var items = stepping.Items;
        items[0].Status = "done"; items[0].Ms = 120;
        items[1].Status = "done"; items[1].Ms = 40; items[1].Code = "await page.GetByRole(AriaRole.Button, new() { Name = \"A\" }).ClickAsync();";   // fixed with Edit / Pick
        items[2].Status = "skipped";
        var actions = stepping.ToActions();
        Assert.Equal(["passed", "passed", "skipped", "notrun"], actions.Select(a => a.Status));
        Assert.Equal(120, actions[0].Ms);
        Assert.EndsWith("// changed while stepping", actions[1].Code);
        Assert.Equal(0, actions[2].Ms);
        var round = ActionTrace.Parse(ActionTrace.Format(actions));   // the log keeps it as the Actions tab reads it
        Assert.Equal(actions, round);
    }
}
