using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

/// <summary>A site opens a small popup (window.open with a size, then resizeTo) whose Upload button only shows in a wide window, as many sites do.
/// In a visible run the popup is enlarged like a person would, so the click works; with "as opened" it fails as before.</summary>
public class PopupWindowTests
{
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    private static string Pages()
    {
        var dir = Directory.CreateTempSubdirectory("popup").FullName;
        File.WriteAllText(Path.Combine(dir, "main.html"), "<button id=open onclick=\"window.open('upload.html','up','width=420,height=300,scrollbars=no')\">Attach files</button>");
        File.WriteAllText(Path.Combine(dir, "upload.html"),
            "<style>@media (max-width: 700px) { #upload { display: none } }</style><input id=files type=file multiple><button id=upload onclick=\"document.getElementById('done').textContent='uploaded'\">Upload</button><p id=done></p>"
            + "<script>window.resizeTo(420, 300)</script>");
        return new Uri(Path.Combine(dir, "main.html")).AbsoluteUri;
    }

    private static Task<StepResult> Run(string url, string popups) => new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest
    {
        Step = new RequestStep { StepName = "Web1", StepType = StepType.Browser, StepConfig = $$"""{"Channel":"chrome","Window":"visible","TimeoutSeconds":6,"PopupWindows":"{{popups}}","Screenshot":"never"}""" },
        Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), CancellationToken = CancellationToken.None,
        TemplateText = $$"""
            await page.GotoAsync("{{url}}");
            var popup = await page.RunAndWaitForPopupAsync(async () => { await page.ClickAsync("#open"); });
            await popup.WaitForLoadStateAsync();
            await popup.ClickAsync("#upload");
            if (await popup.InnerTextAsync("#done") != "uploaded") throw new Exception("not uploaded");
            """,
    });

    [Fact]
    public async Task A_small_popup_is_enlarged_so_its_button_can_be_clicked()
    {
        if (!HasChrome) return;
        var result = await Run(Pages(), "enlarge");
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Contains("popup window opened small", result.Outputs["popupWindow"]?.ToString());
    }

    [Fact]
    public async Task As_opened_keeps_the_small_popup_and_the_click_fails_as_before()
    {
        if (!HasChrome) return;
        var result = await Run(Pages(), "as opened");
        Assert.False(result.Succeeded);
        Assert.False(result.Outputs.ContainsKey("popupWindow"));
    }
}
