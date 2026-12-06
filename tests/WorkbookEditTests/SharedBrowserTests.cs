using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

/// <summary>A Browser step can keep its browser open for the later Browser steps of the same testcase row.</summary>
public class SharedBrowserTests
{
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    private static Task<StepResult> Run(LoadTestingTool.Domain.ExecutionContext row, string name, string config, string script)
        => new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = name, StepType = StepType.Browser, StepConfig = config },
            Context = row, WorkspaceRoot = Path.GetTempPath(), TemplateText = script, CancellationToken = CancellationToken.None
        });

    [Fact]
    public async Task A_later_step_works_on_the_page_the_sharing_step_left_open_and_the_row_end_closes_it()
    {
        if (!HasChrome) return;
        var row = new LoadTestingTool.Domain.ExecutionContext();
        var first = await Run(row, "Browser1", "{\"Channel\":\"chrome\",\"ShareBrowser\":\"yes\"}",
            "await page.SetContentAsync(\"<input id='q'><p id='t'>hello</p>\");\nawait page.Locator(\"#q\").FillAsync(\"typed in step 1\");\nawait page.EvaluateAsync(\"() => { window.mark = 42; }\");");
        Assert.True(first.Succeeded, first.ErrorMessage);
        Assert.Equal(1, BrowserSessions.OpenCount(row));

        var second = await Run(row, "Browser3", "{\"UseBrowserOf\":\"Browser1\"}",
            "return (await page.Locator(\"#q\").InputValueAsync()) + \"|\" + (await page.EvaluateAsync<int>(\"() => window.mark\"));");
        Assert.True(second.Succeeded, second.ErrorMessage);
        Assert.Equal("\"typed in step 1|42\"", second.ResponseText);   // the same page: the typed text and the page's own variable are still there
        Assert.Equal("Browser1", second.Outputs["sharedBrowserOf"]);

        var shared = BrowserSessions.Find(row, "Browser1")!;
        await BrowserSessions.CloseAsync(row);
        Assert.Equal(0, BrowserSessions.OpenCount(row));
        Assert.False(shared.Browser.IsConnected);
    }

    /// <summary>Needs a screen: run it under xvfb-run (it is skipped when there is no DISPLAY).</summary>
    [Fact]
    public async Task A_visible_shared_browser_works_the_same_and_the_later_step_sees_the_window()
    {
        if (!HasChrome || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) return;
        var row = new LoadTestingTool.Domain.ExecutionContext();
        var first = await Run(row, "Browser1", "{\"Channel\":\"chrome\",\"Window\":\"visible\",\"ShareBrowser\":\"yes\"}",
            "await page.SetContentAsync(\"<input id='q'>\");\nawait page.Locator(\"#q\").FillAsync(\"visible\");");
        Assert.True(first.Succeeded, first.ErrorMessage);
        var shared = BrowserSessions.Find(row, "Browser1")!;
        Assert.True(shared.Visible);
        var second = await Run(row, "Browser3", "{\"UseBrowserOf\":\"Browser1\",\"CloseSharedBrowser\":\"yes\"}",
            "return (await page.Locator(\"#q\").InputValueAsync()) + \"|\" + (await page.EvaluateAsync<bool>(\"() => window.outerWidth > 0 && document.visibilityState === 'visible'\"));");
        Assert.True(second.Succeeded, second.ErrorMessage);
        Assert.Equal("\"visible|True\"", second.ResponseText);
        Assert.Equal(0, BrowserSessions.OpenCount(row));
        Assert.False(shared.Browser.IsConnected);
    }

    [Fact]
    public async Task A_step_can_work_in_a_shared_browser_and_share_it_on_so_the_next_step_names_that_step()
    {
        if (!HasChrome) return;
        var row = new LoadTestingTool.Domain.ExecutionContext();
        var first = await Run(row, "Browser1", "{\"Channel\":\"chrome\",\"ShareBrowser\":\"yes\"}", "await page.SetContentAsync(\"<input id='q'>\");\nawait page.Locator(\"#q\").FillAsync(\"one\");");
        Assert.True(first.Succeeded, first.ErrorMessage);
        var second = await Run(row, "Browser3", "{\"UseBrowserOf\":\"Browser1\",\"ShareBrowser\":\"yes\"}", "await page.Locator(\"#q\").FillAsync(await page.Locator(\"#q\").InputValueAsync() + \"-two\");");
        Assert.True(second.Succeeded, second.ErrorMessage);
        Assert.Equal("Browser3", second.Outputs["sharedBrowser"]);
        var third = await Run(row, "Browser4", "{\"UseBrowserOf\":\"Browser3\",\"CloseSharedBrowser\":\"yes\"}", "return await page.Locator(\"#q\").InputValueAsync();");
        Assert.True(third.Succeeded, third.ErrorMessage);
        Assert.Equal("\"one-two\"", third.ResponseText);   // the same page all the way
        Assert.Equal(0, BrowserSessions.OpenCount(row));    // closing it closed every name that reached it
    }

    [Fact]
    public async Task A_split_recording_carries_on_in_the_tab_the_step_before_opened()
    {
        if (!HasChrome) return;
        var row = new LoadTestingTool.Domain.ExecutionContext();
        var first = await Run(row, "Part1", "{\"Channel\":\"chrome\",\"ShareBrowser\":\"yes\"}",
            "await context.RouteAsync(\"http://t.test/**\", r => r.FulfillAsync(new() { ContentType = \"text/html\", Body = r.Request.Url.EndsWith(\"/p\") ? \"<title>Second tab</title><p id=t>hello</p>\" : \"<button id=o onclick=\\\"window.open('/p')\\\">open</button>\" }));\nawait page.GotoAsync(\"http://t.test/\");\n"
            + BrowserCode.GeneratePart([new RecordedAction("click", new RecordedLocator("css", "#o")), new RecordedAction("popup", null, "1")], false, false));
        Assert.True(first.Succeeded, first.ErrorMessage);
        var second = await Run(row, "Part2", "{\"UseBrowserOf\":\"Part1\",\"CloseSharedBrowser\":\"yes\"}",
            BrowserCode.GeneratePart([new RecordedAction("expecttext", new RecordedLocator("css", "#t", null, null, null, 1), "hello", Tab: 1)], false, true) + "\nreturn await page2.TitleAsync();");
        Assert.True(second.Succeeded, second.ErrorMessage + "\n" + BrowserCode.GeneratePart([new RecordedAction("expecttext", new RecordedLocator("css", "#t", null, null, null, 1), "hello", Tab: 1)], false, true));
        Assert.Equal("\"Second tab\"", second.ResponseText);
    }

    [Fact]
    public async Task The_tabs_keep_their_numbers_when_one_of_them_was_closed_in_the_step_before()
    {
        if (!HasChrome) return;
        var row = new LoadTestingTool.Domain.ExecutionContext();
        var first = await Run(row, "Part1", "{\"Channel\":\"chrome\",\"ShareBrowser\":\"yes\"}",
            "await context.RouteAsync(\"http://t.test/**\", r => r.FulfillAsync(new() { ContentType = \"text/html\", Body = r.Request.Url.EndsWith(\"/a\") ? \"<title>Tab A</title>\" : r.Request.Url.EndsWith(\"/b\") ? \"<title>Tab B</title><p id=t>b</p>\" : \"<button id=a onclick=\\\"window.open('/a')\\\">a</button><button id=b onclick=\\\"window.open('/b')\\\">b</button>\" }));\n"
            + "await page.GotoAsync(\"http://t.test/\");\n"
            + "var a = await page.RunAndWaitForPopupAsync(async () => await page.Locator(\"#a\").ClickAsync());\n"
            + "var b = await page.RunAndWaitForPopupAsync(async () => await page.Locator(\"#b\").ClickAsync());\nawait a.CloseAsync();");   // the first popup is gone: the second is the page at position 1 now, but still tab 2
        Assert.True(first.Succeeded, first.ErrorMessage);
        var action = new RecordedAction("expecttext", new RecordedLocator("css", "#t", null, null, null, 2), "b", Tab: 2);
        var second = await Run(row, "Part2", "{\"UseBrowserOf\":\"Part1\",\"CloseSharedBrowser\":\"yes\"}", BrowserCode.GeneratePart([action], false, true) + "\nreturn await page3.TitleAsync();");
        Assert.True(second.Succeeded, second.ErrorMessage);
        Assert.Equal("\"Tab B\"", second.ResponseText);
    }

    [Fact]
    public async Task A_typed_value_from_a_request_column_reaches_a_step_that_goes_on_in_the_shared_browser()
    {
        if (!HasChrome) return;
        var row = new LoadTestingTool.Domain.ExecutionContext();
        row.Set("customer", "ACME Ltd");   // the request column of the data row
        var first = await Run(row, "Part1", "{\"Channel\":\"chrome\",\"ShareBrowser\":\"yes\"}", "await page.SetContentAsync(\"<input id='q'>\");");
        Assert.True(first.Succeeded, first.ErrorMessage);
        var fill = new RecordedAction("fill", new RecordedLocator("css", "#q"), "recorded value", Column: "customer");
        var second = await Run(row, "Part2", "{\"UseBrowserOf\":\"Part1\",\"CloseSharedBrowser\":\"yes\"}", BrowserCode.GeneratePart([fill], false, true) + "\nreturn await page.Locator(\"#q\").InputValueAsync();");
        Assert.True(second.Succeeded, second.ErrorMessage);
        Assert.Equal("\"ACME Ltd\"", second.ResponseText);
    }

    [Fact]
    public async Task A_step_that_chooses_a_browser_that_is_not_open_fails_and_starts_none_of_its_own()
    {
        if (!HasChrome) return;
        var row = new LoadTestingTool.Domain.ExecutionContext();
        var result = await Run(row, "Browser3", "{\"Channel\":\"chrome\",\"UseBrowserOf\":\"Browser1\"}", "return 1;");
        Assert.False(result.Succeeded);
        Assert.Contains("The browser of step 'Browser1' is not open", result.ErrorMessage);
    }

    [Fact]
    public async Task A_sharing_step_that_fails_closes_its_browser_and_close_after_this_step_closes_a_shared_one()
    {
        if (!HasChrome) return;
        var row = new LoadTestingTool.Domain.ExecutionContext();
        var failed = await Run(row, "Browser1", "{\"Channel\":\"chrome\",\"ShareBrowser\":\"yes\",\"TimeoutSeconds\":5}", "throw new Exception(\"no\");");
        Assert.False(failed.Succeeded);
        Assert.Equal(0, BrowserSessions.OpenCount(row));

        Assert.True((await Run(row, "Browser1", "{\"Channel\":\"chrome\",\"ShareBrowser\":\"yes\"}", "return 1;")).Succeeded);
        Assert.True((await Run(row, "Browser2", "{\"UseBrowserOf\":\"Browser1\",\"CloseSharedBrowser\":\"yes\"}", "return 2;")).Succeeded);
        Assert.Equal(0, BrowserSessions.OpenCount(row));

        var other = new LoadTestingTool.Domain.ExecutionContext();   // another row never sees it
        Assert.True((await Run(other, "Browser1", "{\"Channel\":\"chrome\",\"ShareBrowser\":\"yes\"}", "return 1;")).Succeeded);
        Assert.Null(BrowserSessions.Find(row, "Browser1"));
        await BrowserSessions.CloseAsync(other);
    }
}
