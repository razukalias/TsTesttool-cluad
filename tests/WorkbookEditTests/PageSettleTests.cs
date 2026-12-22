using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using LoadTestingTool.MockServer;
using Xunit;

namespace WorkbookEditTests;

/// <summary>Wait for the page to settle after each action: a click that loads data in the background is waited for, a fast page is not, and a page that never goes quiet waits only up to the limit.</summary>
public class PageSettleTests
{
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    private const string Page = "<button id=load onclick=\"fetch('/slow').then(r => r.text()).then(t => document.getElementById('out').textContent = t)\">Load</button><p id=out></p><button id=noop>noop</button>"
        + "<button id=tick onclick=\"setInterval(() => document.getElementById('out').textContent = Date.now(), 100)\">Tick</button>";

    private static MockServerHost Server(out int port)
    {
        port = MockServerHost.FreePort();
        var host = new MockServerHost(new MockServerConfig { Name = "settle", Port = port, Routes =
        [
            new MockRoute { Method = "GET", Path = "/page", Response = new MockResponse { ContentType = "text/html", Body = Page } },
            new MockRoute { Method = "GET", Path = "/slow", Response = new MockResponse { ContentType = "text/plain", Body = "loaded", DelayMs = 1500 } },
        ] });
        host.Start();
        return host;
    }

    private static Task<StepResult> Run(int port, string actions, string settle) => new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest
    {
        Step = new RequestStep { StepName = "Web1", StepType = StepType.Browser, StepConfig = $$"""{"Channel":"chrome","Window":"headless","Screenshot":"never"{{settle}}}""" },
        Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), CancellationToken = CancellationToken.None,
        TemplateText = $"await page.GotoAsync(\"http://127.0.0.1:{port}/page\");\n" + actions,
    });

    private const string ReadAfterLoad = "await page.ClickAsync(\"#load\");\nvar text = await page.InnerTextAsync(\"#out\");\nif (text != \"loaded\") throw new Exception($\"read '{text}' too early\");";

    [Fact]
    public async Task Data_loaded_after_a_click_is_waited_for_when_settling_is_on()
    {
        if (!HasChrome) return;
        using var host = Server(out var port);
        var off = await Run(port, ReadAfterLoad, "");
        Assert.False(off.Succeeded);
        Assert.Contains("too early", off.ErrorMessage);
        var on = await Run(port, ReadAfterLoad, ",\"SettleAfterActions\":\"on\"");
        Assert.True(on.Succeeded, on.ErrorMessage);
        Assert.True(on.Actions[1].Ms >= 1300, $"the click waited for the data: {on.Actions[1].Ms} ms");
        var own = await Run(port, "// tst-action: wait=0\n" + ReadAfterLoad, ",\"SettleAfterActions\":\"on\"");
        Assert.False(own.Succeeded);   // the action's own wait 0 replaces the settling
    }

    [Fact]
    public async Task A_quiet_page_does_not_wait_and_a_busy_one_waits_only_up_to_the_limit()
    {
        if (!HasChrome) return;
        using var host = Server(out var port);
        var quiet = await Run(port, "await page.ClickAsync(\"#noop\");\nawait page.ClickAsync(\"#noop\");", ",\"SettleAfterActions\":\"on\"");
        Assert.True(quiet.Succeeded, quiet.ErrorMessage);
        Assert.True(quiet.Actions[1].Ms < 1000, $"nothing to wait for: {quiet.Actions[1].Ms} ms");
        var busy = await Run(port, "await page.ClickAsync(\"#tick\");\nawait page.ClickAsync(\"#noop\");", ",\"SettleAfterActions\":\"on\",\"SettleMaxMs\":800");
        Assert.True(busy.Succeeded, busy.ErrorMessage);
        Assert.InRange(busy.Actions[1].Ms, 700, 2500);
        Assert.Contains("did not settle within 800 ms", busy.Outputs["notSettled"]?.ToString());
    }
}
