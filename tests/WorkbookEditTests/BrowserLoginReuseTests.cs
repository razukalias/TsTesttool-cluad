using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

/// <summary>A login (cookies, storage) saved by one Browser step starts the next one logged in.</summary>
public class BrowserLoginReuseTests
{
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    private static Task<StepResult> Run(string config, string script)
        => new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "Web", StepType = StepType.Browser, StepConfig = config },
            Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), TemplateText = script, CancellationToken = CancellationToken.None
        });

    [Fact]
    public async Task A_saved_login_starts_the_next_step_with_the_same_cookies_and_a_missing_one_starts_clean()
    {
        if (!HasChrome) return;
        BrowserLogins.Clear();
        var login = await Run("{\"Channel\":\"chrome\",\"SaveLogin\":\"admin\"}", "await context.AddCookiesAsync([new Cookie { Name = \"session\", Value = \"abc\", Url = \"http://shop.test\" }]);\nreturn 1;");
        Assert.True(login.Succeeded, login.ErrorMessage);
        Assert.Equal("admin", login.Outputs["loginSaved"]);

        var count = "return (await context.CookiesAsync(new[] { \"http://shop.test\" })).Count;";
        var next = await Run("{\"Channel\":\"chrome\",\"UseLogin\":\"admin\"}", count);
        Assert.True(next.Succeeded, next.ErrorMessage);
        Assert.Equal("1", Convert.ToString(next.Outputs["result"]));
        Assert.Contains("started with the login", Convert.ToString(next.Outputs["login"]));

        var clean = await Run("{\"Channel\":\"chrome\",\"UseLogin\":\"nobody\"}", count);
        Assert.Equal("0", Convert.ToString(clean.Outputs["result"]));
        Assert.Contains("started clean", Convert.ToString(clean.Outputs["login"]));
    }
}
