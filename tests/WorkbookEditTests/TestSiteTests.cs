using LoadTestingTool.MockServer;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

public class TestSiteRouteTests
{
    [Fact]
    public void The_site_is_made_of_ordinary_routes_that_the_mock_server_accepts()
    {
        var routes = MockTestSite.Routes();
        var config = new MockServerConfig { Name = "site", Port = 8099, Routes = routes };
        Assert.Empty(config.Validate());
        Assert.True(routes.Count > 35);
        foreach (var page in MockTestSite.Pages) Assert.Contains(routes, r => r.Path == MockTestSite.DefaultPath + page.Path);
        foreach (var r in routes.Where(r => r.Response.ContentType.StartsWith("text/html")))
        {
            Assert.DoesNotContain("{B}", r.Response.Body);   // every placeholder was replaced
            Assert.DoesNotContain("{{", r.Response.Body);    // nothing the mock server would take for a template
        }
    }

    private static string ReadyMadeFolder(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "LoadTestingTool.sln"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "samples", "mock-servers", name);
    }

    /// <summary>The ready-made server (settings + routes folder) in samples/ is what the template makes; REGENERATE_SAMPLES=1 writes it again.</summary>
    internal static void AssertReadyMade(string name, MockServerConfig config)
    {
        var expected = Path.Combine(Path.GetTempPath(), "ready-" + Guid.NewGuid().ToString("N"));
        try
        {
            config.Save(Path.Combine(expected, "mockserver.json"));
            var committed = ReadyMadeFolder(name);
            if (Environment.GetEnvironmentVariable("REGENERATE_SAMPLES") == "1")
            {
                if (Directory.Exists(committed)) Directory.Delete(committed, true);
                foreach (var file in Directory.EnumerateFiles(expected, "*", SearchOption.AllDirectories))
                {
                    var target = Path.Combine(committed, Path.GetRelativePath(expected, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(file, target, true);
                }
            }
            Assert.True(File.Exists(Path.Combine(committed, "mockserver.json")), $"samples/mock-servers/{name}/mockserver.json is missing");
            var want = Directory.EnumerateFiles(expected, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(expected, f)).OrderBy(f => f, StringComparer.Ordinal).ToList();
            var have = Directory.EnumerateFiles(committed, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(committed, f)).OrderBy(f => f, StringComparer.Ordinal).ToList();
            Assert.Equal(want, have);
            foreach (var file in want) Assert.True(File.ReadAllText(Path.Combine(expected, file)) == File.ReadAllText(Path.Combine(committed, file)), file + " differs");
            Assert.Empty(MockServerConfig.Load(Path.Combine(committed, "mockserver.json")).Validate());
        }
        finally { try { Directory.Delete(expected, true); } catch (IOException) { } }
    }

    [Fact]
    public void The_ready_made_server_folder_in_samples_is_the_same_as_the_template() =>
        AssertReadyMade("Browser test site", new MockServerConfig { Name = "Browser test site", Port = 8120, Routes = MockTestSite.Routes() });

    [Fact]
    public void The_ready_made_frameset_server_folder_in_samples_is_the_same_as_the_template() =>
        AssertReadyMade("Frameset site", new MockServerConfig { Name = "Frameset site", Port = 8121, Routes = MockFramesetSite.Routes() });

    [Fact]
    public void The_site_can_be_moved_to_another_path()
    {
        var routes = MockTestSite.Routes("/shop-test");
        Assert.All(routes, r => Assert.StartsWith("/shop-test", r.Path));
        Assert.Contains("/shop-test/elements", routes.First(r => r.Path == "/shop-test").Response.Body);
    }
}

/// <summary>Every part of the site really works in a real Chrome (run only where there is one).</summary>
public class TestSiteBrowserTests : IAsyncLifetime
{
    private MockServerHost? _host;
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IBrowserContext? _context;
    private IPage? _page;
    private string _base = "";
    private readonly List<string> _errors = [];

    private static string? ChromePath() => new[] { "/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser" }.FirstOrDefault(File.Exists);

    public async Task InitializeAsync()
    {
        if (ChromePath() is not { } chrome) return;
        var port = MockServerHost.FreePort();
        _host = new MockServerHost(new MockServerConfig { Name = "site", Port = port, Routes = MockTestSite.Routes() });
        _host.Start();
        _base = $"http://127.0.0.1:{port}{MockTestSite.DefaultPath}";
        _pw = await Playwright.CreateAsync();
        _browser = await _pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true, ExecutablePath = chrome, Args = ["--no-sandbox"] });
        _context = await _browser.NewContextAsync(new BrowserNewContextOptions { AcceptDownloads = true });
        _page = await _context.NewPageAsync();
        _page.PageError += (_, e) => _errors.Add(e);
    }

    public async Task DisposeAsync() { if (_browser is not null) await _browser.CloseAsync(); _pw?.Dispose(); _host?.Dispose(); }

    private static async Task WaitClosed(IPage page, int ms)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (!page.IsClosed && DateTime.UtcNow < end) await Task.Delay(100);
    }

    [Fact]
    public async Task Every_page_on_the_start_page_opens_without_a_script_error()
    {
        if (_page is null) return;
        await _page.GotoAsync(_base);
        var links = await _page.Locator("a").EvaluateAllAsync<string[]>("a => a.map(x => x.href)");
        Assert.Equal(MockTestSite.Pages.Length, links.Length);
        foreach (var link in links)
        {
            var response = await _page.GotoAsync(link);
            Assert.True(response!.Ok, link);
        }
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task Every_kind_of_form_control_can_be_used_and_comes_back_in_the_result()
    {
        if (_page is null) return;
        await _page.GotoAsync(_base + "/elements");
        await _page.GetByLabel("Name", new() { Exact = true }).FillAsync("Anna");
        await _page.GetByLabel("Email").FillAsync("anna@example.com");
        await _page.GetByLabel("Age").FillAsync("33");
        await _page.GetByLabel("Birthday").FillAsync("1990-05-17");
        await _page.GetByLabel("Comments").FillAsync("Hello\nthere");
        await _page.GetByLabel("I accept the terms").CheckAsync();
        await _page.GetByLabel("Newsletter").UncheckAsync();
        await _page.GetByLabel("Large").CheckAsync();
        await _page.GetByLabel("Country").SelectOptionAsync("no");
        await _page.GetByLabel("Toppings").SelectOptionAsync(["Cheese", "Mushrooms"]);
        await _page.GetByLabel("Volume").FillAsync("8");
        Assert.Equal("8", await _page.InnerTextAsync("#volume-out"));
        await _page.GetByLabel("Attachment").SetInputFilesAsync(new FilePayload { Name = "note.txt", MimeType = "text/plain", Buffer = "hi"u8.ToArray() });
        Assert.Equal("note.txt", await _page.InnerTextAsync("#file-name"));
        await _page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        var result = await _page.InnerTextAsync("#result");
        foreach (var expected in new[] { "\"name\": \"Anna\"", "\"email\": \"anna@example.com\"", "\"age\": \"33\"", "\"terms\": \"on\"", "\"size\": \"large\"", "\"country\": \"no\"", "Cheese", "Mushrooms", "\"token\": \"secret-123\"", "note.txt" })
            Assert.Contains(expected, result);
        Assert.DoesNotContain("newsletter", result);
        Assert.Equal("Saved", await _page.InnerTextAsync("#status"));

        await _page.GetByRole(AriaRole.Button, new() { Name = "Close dialog" }).ClickAsync();
        Assert.Equal("icon-button", await _page.InnerTextAsync("#clicked"));
        await _page.GetByRole(AriaRole.Button, new() { Name = "Reset" }).ClickAsync();
        Assert.Equal("Form cleared", await _page.InnerTextAsync("#status"));
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task Elements_that_arrive_or_work_late_and_mouse_and_key_actions_behave()
    {
        if (_page is null) return;
        await _page.GotoAsync(_base + "/dynamic");
        Assert.True(await _page.Locator("#late-enable").IsDisabledAsync());
        await _page.Locator("#late-text").WaitForAsync(new() { Timeout = 6000 });
        await Assertions.Expect(_page.Locator("#late-enable")).ToBeEnabledAsync(new() { Timeout = 6000 });
        await _page.Locator("#late-enable").ClickAsync();
        Assert.Contains("after it became enabled", await _page.InnerTextAsync("#late-result"));

        await _page.Locator("#menu-btn").HoverAsync();
        await _page.GetByText("Vegetables").ClickAsync();
        Assert.Equal("Chose Vegetables", await _page.InnerTextAsync("#menu-result"));
        await _page.Locator("#dbl").DblClickAsync();
        Assert.Equal("Double-clicked", await _page.InnerTextAsync("#dbl-result"));
        await _page.Locator("#ctx").ClickAsync(new() { Button = MouseButton.Right });
        Assert.Equal("Right-clicked", await _page.InnerTextAsync("#ctx-result"));
        await _page.Locator("#drag").DragToAsync(_page.Locator("#drop"));
        Assert.Equal("Dropped", await _page.InnerTextAsync("#drop-result"));
        await _page.Locator("#keys").PressAsync("Shift+A");
        Assert.Equal("A", await _page.InnerTextAsync("#key-result"));
        await _page.Locator("#add").ClickAsync(); await _page.Locator("#add").ClickAsync();
        Assert.Equal(2, await _page.Locator("#list li").CountAsync());
        await _page.Locator("#list li").First.GetByRole(AriaRole.Button).ClickAsync();
        Assert.Equal(1, await _page.Locator("#list li").CountAsync());
        await _page.Locator("#bottom").ClickAsync();   // scrolls to it first
        Assert.Equal("Bottom button clicked", await _page.InnerTextAsync("#bottom-result"));
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task Alert_confirm_and_prompt_can_be_answered()
    {
        if (_page is null) return;
        await _page.GotoAsync(_base + "/dialogs");
        var seen = new List<string>();
        _page.Dialog += async (_, d) => { seen.Add(d.Type + ":" + d.Message); if (d.Type == "prompt") await d.AcceptAsync("Bo"); else if (d.Type == "confirm") await d.DismissAsync(); else await d.AcceptAsync(); };
        await _page.GetByRole(AriaRole.Button, new() { Name = "Show alert" }).ClickAsync();
        Assert.Equal("Alert closed", await _page.InnerTextAsync("#result"));
        await _page.GetByRole(AriaRole.Button, new() { Name = "Show confirm" }).ClickAsync();
        Assert.Equal("Cancelled", await _page.InnerTextAsync("#result"));
        await _page.GetByRole(AriaRole.Button, new() { Name = "Show prompt" }).ClickAsync();
        Assert.Equal("Hello Bo", await _page.InnerTextAsync("#result"));
        Assert.Equal(["alert:Hello from the alert", "confirm:Do you want to continue?", "prompt:What is your name?"], seen);
    }

    [Fact]
    public async Task Frames_three_levels_deep_and_from_another_origin_can_be_reached()
    {
        if (_page is null) return;
        await _page.GotoAsync(_base + "/frames");
        await _page.Locator("#outer-button").ClickAsync();
        Assert.Equal("Outer clicked", await _page.InnerTextAsync("#outer-result"));
        var l1 = _page.FrameLocator("iframe[name='level1']");
        await l1.Locator("#l1-button").ClickAsync();
        Assert.Equal("Level 1 clicked", await l1.Locator("#l1-result").InnerTextAsync());
        var l2 = l1.FrameLocator("iframe[name='level2']");
        await l2.Locator("#l2-check").CheckAsync();
        Assert.True(await l2.Locator("#l2-check").IsCheckedAsync());
        var l3 = l2.FrameLocator("iframe[name='level3']");
        await l3.Locator("#l3-text").FillAsync("deep");
        await l3.Locator("#l3-colour").SelectOptionAsync("Blue");
        await l3.Locator("#l3-save").ClickAsync();
        Assert.Equal("Saved: deep", await l3.Locator("#l3-result").InnerTextAsync());

        var cross = _page.FrameLocator("iframe[name='cross']");
        await cross.Locator("#l3-text").FillAsync("from another origin");
        await cross.Locator("#l3-save").ClickAsync();
        Assert.Equal("Saved: from another origin", await cross.Locator("#l3-result").InnerTextAsync());
        Assert.Contains(_page.Frames, f => f.Url.StartsWith("http://localhost:"));   // really another origin

        await _page.FrameLocator("iframe[name='inline']").Locator("#sd-button").ClickAsync();
        Assert.Equal("srcdoc clicked", await _page.FrameLocator("iframe[name='inline']").Locator("#sd-result").InnerTextAsync());
        await _page.FrameLocator("iframe[src$='/frames/plain']").Locator("#plain-button").ClickAsync();
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task Open_shadow_roots_are_reached_and_the_closed_one_is_not()
    {
        if (_page is null) return;
        await _page.GotoAsync(_base + "/shadow");
        await _page.Locator("#sh-name").FillAsync("Cleo");
        await _page.Locator("#sh-vip").CheckAsync();
        await _page.Locator("#sh-save").ClickAsync();
        Assert.Equal("card saved", await _page.InnerTextAsync("#shadow-log"));
        await _page.Locator("#inner-button").ClickAsync();   // a shadow root inside a shadow root
        Assert.Equal("inner clicked", await _page.InnerTextAsync("#shadow-log"));
        await _page.GetByRole(AriaRole.Button, new() { Name = "Text from the page" }).ClickAsync();
        Assert.Equal("fancy clicked", await _page.InnerTextAsync("#shadow-log"));
        Assert.Equal(0, await _page.Locator("#secret-button").CountAsync());   // a closed root cannot be reached by Playwright or by the recorder's page script: the known limit
    }

    [Fact]
    public async Task New_tabs_popup_windows_and_a_popup_that_answers_the_opener_work()
    {
        if (_page is null || _context is null) return;
        await _page.GotoAsync(_base + "/windows");
        var tab = await _page.RunAndWaitForPopupAsync(() => _page.Locator("#link-blank").ClickAsync());
        await tab.WaitForLoadStateAsync();
        Assert.Contains("/popup/page", tab.Url);
        await tab.Locator("#popup-button").ClickAsync();
        Assert.Equal("Popup clicked", await tab.InnerTextAsync("#popup-result"));
        await tab.CloseAsync();

        var popup = await _page.RunAndWaitForPopupAsync(() => _page.Locator("#open-popup").ClickAsync());
        await popup.WaitForLoadStateAsync();
        Assert.Equal("Popup page", await popup.InnerTextAsync("#popup-title"));
        await popup.Locator("#popup-close").ClickAsync();
        await WaitClosed(popup, 5000);

        var closing = await _page.RunAndWaitForPopupAsync(() => _page.Locator("#open-auto-close").ClickAsync());
        await WaitClosed(closing, 8000);   // it closes itself
        Assert.True(closing.IsClosed);

        var delayed = await _page.RunAndWaitForPopupAsync(() => _page.Locator("#open-delayed").ClickAsync());   // arrives 2 seconds after the click
        await delayed.WaitForLoadStateAsync();
        Assert.Contains("/popup/page", delayed.Url);
        await delayed.CloseAsync();

        var form = await _page.RunAndWaitForPopupAsync(() => _page.Locator("#open-form").ClickAsync());
        await form.Locator("#popup-message").FillAsync("hi there");
        await form.Locator("#popup-send").ClickAsync();
        await Assertions.Expect(_page.Locator("#from-popup")).ToHaveTextAsync("Popup said: hi there");
    }

    [Fact]
    public async Task The_table_filters_sorts_and_pages_and_its_row_buttons_work()
    {
        if (_page is null) return;
        await _page.GotoAsync(_base + "/table");
        Assert.Equal(10, await _page.Locator("#grid tbody tr").CountAsync());
        Assert.Equal("Page 1 of 3", await _page.InnerTextAsync("#page-info"));
        await _page.GetByRole(AriaRole.Button, new() { Name = "Next" }).ClickAsync();
        Assert.Equal("Page 2 of 3", await _page.InnerTextAsync("#page-info"));
        await _page.Locator("#filter").FillAsync("anna");
        Assert.Equal("Page 1 of 1", await _page.InnerTextAsync("#page-info"));
        Assert.Equal(3, await _page.Locator("#grid tbody tr").CountAsync());
        await _page.GetByRole(AriaRole.Row, new() { Name = "1010" }).GetByRole(AriaRole.Button, new() { Name = "Pick" }).ClickAsync();
        Assert.Equal("Picked order 1010", await _page.InnerTextAsync("#picked"));
        await _page.Locator("#h-id").ClickAsync();   // sort descending
        Assert.Equal("1030", await _page.Locator("#grid tbody tr td").First.InnerTextAsync());
    }

    [Fact]
    public async Task Signing_in_works_with_demo_and_is_refused_with_anything_else()
    {
        if (_page is null) return;
        await _page.GotoAsync(_base + "/login");
        await _page.GetByLabel("User name").FillAsync("demo");
        await _page.GetByLabel("Password").FillAsync("wrong");
        await _page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
        await Assertions.Expect(_page.GetByRole(AriaRole.Alert)).ToHaveTextAsync("Wrong user name or password");
        await _page.GetByLabel("Password").FillAsync("demo");
        await _page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
        await _page.WaitForURLAsync("**/account");
        Assert.Equal("Signed in as demo", await _page.InnerTextAsync("#who"));
        await _page.GetByRole(AriaRole.Button, new() { Name = "Sign out" }).ClickAsync();
        await _page.WaitForURLAsync("**/login");
    }

    [Fact]
    public async Task Error_pages_redirects_and_downloads_behave_as_labelled()
    {
        if (_page is null) return;
        Assert.Equal(500, (await _page.GotoAsync(_base + "/status/500"))!.Status);
        Assert.Equal(404, (await _page.GotoAsync(_base + "/status/404"))!.Status);
        var redirected = await _page.GotoAsync(_base + "/redirect");
        Assert.Equal(200, redirected!.Status);
        Assert.EndsWith("/elements", _page.Url);

        await _page.GotoAsync(_base + "/downloads");
        var download = await _page.RunAndWaitForDownloadAsync(() => _page.Locator("#dl-text").ClickAsync());
        Assert.Equal("report.txt", download.SuggestedFilename);
        var path = await download.PathAsync();
        Assert.StartsWith("Test report", await File.ReadAllTextAsync(path!));
    }

    [Fact]
    public async Task The_slow_shop_is_part_of_the_site()
    {
        if (_page is null) return;
        await _page.GotoAsync(_base + "/slow/list");
        await _page.Locator("#items li").First.WaitForAsync(new() { Timeout = 8000 });
        Assert.Equal(3, await _page.Locator("#items li").CountAsync());
    }
}
