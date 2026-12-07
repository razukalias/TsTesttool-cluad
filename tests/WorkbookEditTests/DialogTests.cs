using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

/// <summary>A page that asks "Are you sure?" (confirm): the script must be able to press OK (default) or Cancel, and the recorder keeps the answer as an action before the click.</summary>
public class DialogTests
{
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");
    private const string Page = "<button id=b onclick=\"document.title = confirm('Sure?') ? 'yes' : 'no'\">Go</button>";

    private static async Task<string?> RunAsync(string script)
    {
        var result = await new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "D", StepType = StepType.Browser, StepConfig = "{\"Channel\":\"chrome\"}" },
            Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), CancellationToken = CancellationToken.None,
            TemplateText = "await page.GotoAsync(\"data:text/html,\" + Uri.EscapeDataString(" + BrowserCode.Literal(Page) + "));\n" + script + "\nreturn await page.TitleAsync();"
        });
        Assert.True(result.Succeeded, result.ErrorMessage);
        return result.ResponseText?.Trim('"');
    }

    [Fact]
    public async Task A_confirm_is_answered_OK_unless_the_script_says_Cancel()
    {
        if (!HasChrome) return;
        Assert.Equal("yes", await RunAsync("await page.Locator(\"#b\").ClickAsync();"));
        Assert.Equal("no", await RunAsync("AnswerDialog(false);\nawait page.Locator(\"#b\").ClickAsync();"));
    }

    [Fact]
    public async Task The_recorder_reports_the_popup_and_the_script_line_reads_plainly()
    {
        if (!HasChrome) return;
        var seen = new List<RecordedAction>();
        using var pw = await Playwright.CreateAsync();
        await using var browser = await pw.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true, Args = ["--no-sandbox"] });
        var context = await browser.NewContextAsync();
        await using var recorder = new BrowserRecorder();
        recorder.Recorded += a => { lock (seen) seen.Add(a); };
        await recorder.AttachAsync(context);
        var page = await context.NewPageAsync();
        await page.GotoAsync("data:text/html," + Uri.EscapeDataString(Page));
        await page.Locator("#b").ClickAsync();
        for (var i = 0; i < 60 && !seen.Any(a => a.Kind == "dialog"); i++) await Task.Delay(100);
        var dialog = seen.First(a => a.Kind == "dialog");
        Assert.Equal("Sure?", dialog.Value);
        Assert.Equal("yes", await page.TitleAsync());
        Assert.Equal("AnswerDialog(true);", BrowserCode.Line(dialog));
        Assert.Equal("AnswerDialog(false);", BrowserCode.Line(dialog with { Extra = "dismiss" }));
        Assert.Contains("Cancel", (dialog with { Extra = "dismiss" }).Describe());
    }
}
