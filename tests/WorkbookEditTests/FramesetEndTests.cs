using System.Diagnostics;
using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

/// <summary>A step whose first page is a frameset (no body) must not wait 60 s for "body" after its last action and fail with all its response columns missing.</summary>
public class FramesetEndTests
{
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    [Fact]
    public async Task A_step_ending_on_a_frameset_page_passes_at_once_and_keeps_its_captured_values()
    {
        if (!HasChrome) return;
        const string script =
            "await page.RouteAsync(\"http://fs.test/**\", r => r.FulfillAsync(new() { ContentType = \"text/html\", Body = r.Request.Url.EndsWith(\"/\")\n"
            + "    ? \"<html><head><title>Frames</title></head><frameset cols='30%,70%'><frame name='menu' src='menu'><frame name='main' src='main'></frameset></html>\"\n"
            + "    : r.Request.Url.EndsWith(\"menu\") ? \"<body>Menu</body>\" : \"<body><input id='s' value='Application EDI'></body>\" }));\n"
            + "await page.GotoAsync(\"http://fs.test/\");\n"
            + "await Capture(\"Subject\", await page.FrameLocator(\"frame[name=main]\").Locator(\"#s\").InputValueAsync());\n"
            + "await Check(\"subject\", async () => await Assertions.Expect(page.FrameLocator(\"frame[name=main]\").Locator(\"#s\")).ToHaveValueAsync(\"Application EDI\"));";
        var watch = Stopwatch.StartNew();
        var result = await new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "Step1", StepType = StepType.Browser, StepConfig = "{\"Channel\":\"chrome\"}" },
            Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), TemplateText = script, CancellationToken = CancellationToken.None,
        });
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"took {watch.Elapsed}");
        Assert.Contains("\"Subject\":\"Application EDI\"", result.ResponseText);   // what a response column Step1.Subject reads
        Assert.Contains("Menu", (string)result.Outputs["text"]!);                 // the frames' text
        Assert.All(result.Actions, a => Assert.Equal("passed", a.Status));
    }
}
