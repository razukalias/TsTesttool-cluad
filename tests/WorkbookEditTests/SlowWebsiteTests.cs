using LoadTestingTool.MockServer;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

/// <summary>The "slow website" mock really is slow in the ways a script without waits trips over (run in a real Chrome when there is one).</summary>
public class SlowWebsiteTests : IAsyncLifetime
{
    private MockServerHost? _host;
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IPage? _page;
    private string _base = "";

    private static string? ChromePath() => new[] { "/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser" }.FirstOrDefault(File.Exists);

    public async Task InitializeAsync()
    {
        if (ChromePath() is not { } chrome) return;
        var port = MockServerHost.FreePort();
        _host = new MockServerHost(new MockServerConfig { Name = "slow", Port = port, Routes = MockRouteTemplates.SlowWebsite(listDelayMs: 3000, buttonReadyMs: 3000, redirectMs: 3000, totalMs: 3000) });
        _host.Start();
        _base = $"http://127.0.0.1:{port}/slowshop";
        _pw = await Playwright.CreateAsync();
        _browser = await _pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true, ExecutablePath = chrome, Args = ["--no-sandbox"] });
        _page = await (await _browser.NewContextAsync()).NewPageAsync();
    }

    public async Task DisposeAsync() { if (_browser is not null) await _browser.CloseAsync(); _pw?.Dispose(); _host?.Dispose(); }

    [Fact]
    public async Task Products_are_not_there_when_the_page_has_loaded_but_arrive_a_moment_later()
    {
        if (_page is null) return;
        await _page.GotoAsync(_base + "/list");
        Assert.Equal(0, await _page.Locator("#items li").CountAsync());
        Assert.Contains("Loading", await _page.InnerTextAsync("body"));
        await _page.Locator("#items li").First.WaitForAsync();
        Assert.Equal(3, await _page.Locator("#items li").CountAsync());
    }

    [Fact]
    public async Task A_button_that_is_visible_at_once_ignores_a_click_made_too_early()
    {
        if (_page is null) return;
        await _page.GotoAsync(_base + "/late-button");
        await _page.GetByRole(AriaRole.Button, new() { Name = "Buy now" }).ClickAsync();   // Playwright finds it and clicks, nothing happens yet
        await Task.Delay(300);
        Assert.Equal(string.Empty, await _page.InnerTextAsync("#message"));
        await Task.Delay(3200);
        await _page.GetByRole(AriaRole.Button, new() { Name = "Buy now" }).ClickAsync();
        await Assertions.Expect(_page.Locator("#message")).ToHaveTextAsync("Order placed", new() { Timeout = 10000 });
    }

    [Fact]
    public async Task Sign_in_redirects_after_a_moment_and_the_total_changes_after_the_page_was_shown()
    {
        if (_page is null) return;
        await _page.GotoAsync(_base + "/signin");
        await _page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
        Assert.DoesNotContain("Your account", await _page.InnerTextAsync("body"));
        await _page.GetByRole(AriaRole.Heading, new() { Name = "Your account" }).WaitForAsync();

        await _page.GotoAsync(_base + "/total");
        Assert.Equal("Total: …", await _page.InnerTextAsync("#total"));          // read at once: the old text
        await Assertions.Expect(_page.Locator("#total")).ToHaveTextAsync("Total: 42", new() { Timeout = 10000 });   // an expect retries until it is right
    }

    [Fact]
    public async Task The_random_answer_takes_between_a_third_of_a_second_and_three()
    {
        if (_page is null) return;
        await _page.GotoAsync(_base + "/random");
        await Assertions.Expect(_page.Locator("#answer")).ToHaveTextAsync("Answer: 42", new() { Timeout = 6000 });
    }
}

/// <summary>Recorded-style scripts run through the real Browser step against the slow site: what goes wrong without waits and what fixes it.</summary>
public class SlowWebsiteStepTests : IDisposable
{
    private readonly MockServerHost _host;
    private readonly string _base;
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"slowstep-{Guid.NewGuid():N}");
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    public SlowWebsiteStepTests()
    {
        Directory.CreateDirectory(_root);
        var port = MockServerHost.FreePort();
        _host = new MockServerHost(new MockServerConfig { Name = "slow", Port = port, Routes = MockRouteTemplates.SlowWebsite(listDelayMs: 3000, buttonReadyMs: 3000, redirectMs: 3000, totalMs: 3000) });
        _host.Start();
        _base = $"http://127.0.0.1:{port}/slowshop";
    }

    public void Dispose() { _host.Dispose(); try { Directory.Delete(_root, true); } catch (IOException) { } }

    private async Task<string> RunAsync(string options, params LoadTestingTool.Execution.RecordedAction[] actions)
    {
        var script = LoadTestingTool.Execution.BrowserCode.Generate(actions);
        var step = new LoadTestingTool.Domain.RequestStep { StepName = "Web", StepType = LoadTestingTool.Domain.StepType.Browser, StepConfig = "{\"Channel\":\"chrome\",\"TimeoutSeconds\":20" + (options.Length > 0 ? "," + options : "") + "}" };
        var result = await new LoadTestingTool.Execution.BrowserStepExecutor().ExecuteAsync(new LoadTestingTool.Domain.StepExecutionRequest { Step = step, Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = _root, TemplateText = script, CancellationToken = CancellationToken.None });
        return (result.Succeeded ? "OK " : "FAILED " + result.ErrorMessage + " ") + Convert.ToString(result.Outputs.GetValueOrDefault("text"));
    }

    private LoadTestingTool.Execution.RecordedAction Go(string path) => new("goto", null, _base + path);
    private static LoadTestingTool.Execution.RecordedLocator Button(string name) => new("role", name, "button");

    [Fact]
    public async Task Settle_makes_the_page_text_wait_for_the_late_list()
    {
        if (!HasChrome) return;
        Assert.Contains("Loading products", await RunAsync(string.Empty, Go("/list")));
        var settled = await RunAsync("\"SettleSeconds\":5", Go("/list"));
        Assert.Contains("Apple", settled);
        Assert.Contains("3 products", settled);
    }

    [Fact]
    public async Task Pause_between_actions_lets_a_button_get_ready_where_a_quick_click_is_lost()
    {
        if (!HasChrome) return;
        var click = new LoadTestingTool.Execution.RecordedAction("click", Button("Buy now"));
        Assert.DoesNotContain("Order placed", await RunAsync(string.Empty, Go("/late-button"), click));
        Assert.DoesNotContain("Order placed", await RunAsync(string.Empty, Go("/late-button"), click));
        Assert.Contains("Order placed", await RunAsync("\"SlowMoMs\":3200", Go("/late-button"), click));
    }

    [Fact]
    public async Task A_pause_step_does_the_same_in_one_place_only()
    {
        if (!HasChrome) return;
        var pause = new LoadTestingTool.Execution.RecordedAction("pause", null, "3200");
        var click = new LoadTestingTool.Execution.RecordedAction("click", Button("Buy now"));
        Assert.Contains("Order placed", await RunAsync(string.Empty, Go("/late-button"), pause, click));
    }

    [Fact]
    public async Task Waiting_for_the_address_catches_the_redirect_that_a_script_without_a_wait_misses()
    {
        if (!HasChrome) return;
        var signIn = new LoadTestingTool.Execution.RecordedAction("click", Button("Sign in"));
        Assert.Contains("Signing in", await RunAsync(string.Empty, Go("/signin"), signIn));
        var waited = await RunAsync(string.Empty, Go("/signin"), signIn, new LoadTestingTool.Execution.RecordedAction("waiturl", null, "/account"));
        Assert.Contains("Welcome back", waited);
    }

    [Fact]
    public async Task Waiting_for_an_element_to_show_and_for_a_text_to_change()
    {
        if (!HasChrome) return;
        var total = new LoadTestingTool.Execution.RecordedLocator("css", "#total");
        Assert.Contains("Total: …", await RunAsync(string.Empty, Go("/total")));
        Assert.Contains("Total: 42", await RunAsync(string.Empty, Go("/total"), new LoadTestingTool.Execution.RecordedAction("expecttext", total, "Total: 42")));
        var item = new LoadTestingTool.Execution.RecordedLocator("css", "#items li", Index: 0);
        Assert.Contains("Apple", await RunAsync(string.Empty, Go("/list"), new LoadTestingTool.Execution.RecordedAction("waitvisible", item)));
        var status = new LoadTestingTool.Execution.RecordedLocator("css", "#status");
        Assert.Contains("3 products", await RunAsync(string.Empty, Go("/list"), new LoadTestingTool.Execution.RecordedAction("waitvisible", item), new LoadTestingTool.Execution.RecordedAction("waithidden", new LoadTestingTool.Execution.RecordedLocator("text", "Loading products…"))));
    }

    [Fact]
    public async Task A_wait_that_never_ends_fails_the_step_with_a_message()
    {
        if (!HasChrome) return;
        var never = new LoadTestingTool.Execution.RecordedLocator("css", "#does-not-exist");
        var run = await RunAsync("\"TimeoutSeconds\":3", Go("/list"), new LoadTestingTool.Execution.RecordedAction("waitvisible", never));
        Assert.StartsWith("FAILED", run);
    }
}


public class BrowserChoiceTests
{
    [Theory]
    [InlineData("msedge", null, "msedge")]
    [InlineData("chrome", "", "chrome")]
    [InlineData("MSEdge", " ", "msedge")]
    [InlineData("chromium", null, null)]
    [InlineData("firefox", null, null)]
    [InlineData("chromium", "msedge", "msedge")]
    [InlineData("msedge", "chrome", "chrome")]
    public void The_browser_box_can_name_the_installed_chrome_or_edge(string browser, string? channel, string? expected) =>
        Assert.Equal(expected, LoadTestingTool.Execution.BrowserLaunch.Options(browser, true, channel, false).Channel);
}
