using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

public class BrowserStepTests
{
    [Theory]
    [InlineData("Browser")] [InlineData("playwright")] [InlineData("web")]
    public void The_browser_step_type_is_known(string name) => Assert.Equal(StepType.Browser, StepTypeParser.Parse(name));

    [Fact]
    public void Strings_in_the_script_are_escaped() => Assert.Equal("\"a\\\"b\\\\c\\n\"", BrowserCode.Literal("a\"b\\c\n"));

    [Fact]
    public void Each_action_becomes_a_playwright_line()
    {
        var actions = new[]
        {
            new RecordedAction("goto", null, "https://shop.test/login"),
            new RecordedAction("fill", new RecordedLocator("label", "User"), "ann", "user"),
            new RecordedAction("fill", new RecordedLocator("label", "Password"), "", "password"),
            new RecordedAction("click", new RecordedLocator("role", "Log in", "button")),
            new RecordedAction("check", new RecordedLocator("testid", "terms")),
            new RecordedAction("select", new RecordedLocator("css", "#country"), "SE"),
            new RecordedAction("press", new RecordedLocator("placeholder", "Search"), "Enter"),
            new RecordedAction("seetext", null, "Welcome"),
            new RecordedAction("seeurl", null, "/home"),
        };
        var lines = BrowserCode.Generate(actions).Split(Environment.NewLine);
        Assert.Equal("await page.GotoAsync(\"https://shop.test/login\");", lines[0]);
        Assert.Equal("await page.GetByLabel(\"User\", new() { Exact = true }).FillAsync(Runtime.Text(\"user\"));", lines[1]);
        Assert.Equal("await page.GetByLabel(\"Password\", new() { Exact = true }).FillAsync(Runtime.Text(\"password\"));", lines[2]);
        Assert.Equal("await page.GetByRole(AriaRole.Button, new() { Name = \"Log in\", Exact = true }).ClickAsync();", lines[3]);
        Assert.Equal("await page.GetByTestId(\"terms\").CheckAsync();", lines[4]);
        Assert.Equal("await page.Locator(\"#country\").SelectOptionAsync(\"SE\");", lines[5]);
        Assert.Equal("await page.GetByPlaceholder(\"Search\", new() { Exact = true }).PressAsync(\"Enter\");", lines[6]);
        Assert.Contains("ToBeVisibleAsync", lines[7]);
        Assert.Contains("ToHaveURLAsync", lines[8]);
    }

    [Fact]
    public void Page_events_are_read_and_a_password_value_is_never_kept()
    {
        var click = BrowserCode.Parse("{\"kind\":\"click\",\"strategy\":\"role\",\"role\":\"button\",\"value\":\"Save\"}")!;
        Assert.Equal("click", click.Kind);
        Assert.Equal("Save", click.Locator!.Value);
        var password = BrowserCode.Parse("{\"kind\":\"fill\",\"strategy\":\"label\",\"value\":\"Password\",\"text\":\"\",\"secret\":\"true\"}")!;
        Assert.Equal("password", password.Column);
        Assert.Equal(string.Empty, password.Value);
        Assert.Null(BrowserCode.Parse("not json"));
    }

    [Fact]
    public void An_empty_recording_says_so() => Assert.StartsWith("//", BrowserCode.Generate([]));

    [Fact]
    public void A_missing_browser_gets_a_friendly_message()
        => Assert.Contains("install", BrowserInstaller.Explain("Executable doesn't exist at /x/chromium. Looks like Playwright was just installed or updated. Please run playwright install"), StringComparison.OrdinalIgnoreCase);
}

public class BrowserUploadTests
{
    private static readonly RecordedLocator Field = new("label", "Attachment", "", []);

    [Fact]
    public void A_file_upload_is_a_line_that_sets_the_file_of_the_field_and_is_described_in_words()
    {
        var upload = new RecordedAction("upload", Field, @"C:\files\report.pdf");
        var line = BrowserCode.Line(upload);
        Assert.Contains(".SetInputFilesAsync(", line);
        Assert.Contains("report.pdf", line);
        Assert.StartsWith("Upload the file", upload.Describe());
        Assert.True(RecordedAction.TakesValue("upload"));   // its value (the path) can be edited and bound to a request column
    }

    [Fact]
    public void An_upload_path_can_come_from_a_request_column()
        => Assert.Contains("Runtime.Text(\"file\")", BrowserCode.Line(new RecordedAction("upload", Field, string.Empty, Column: "file")));
}

public class BrowserFrameTests
{
    [Fact]
    public void An_element_in_a_frame_is_found_through_the_frame_chain()
    {
        var locator = new RecordedLocator("role", "Pay", "button", ["iframe[name=\"pay\"]", "iframe"]);
        Assert.Equal("await page.FrameLocator(\"iframe[name=\\\"pay\\\"]\").FrameLocator(\"iframe\").GetByRole(AriaRole.Button, new() { Name = \"Pay\", Exact = true }).ClickAsync();", BrowserCode.Line(new RecordedAction("click", locator)));
    }

    [Theory]
    [InlineData("pay", "https://x.test/a", ":is(iframe,frame)[name=\"pay\"]")]
    [InlineData("", "https://x.test/pay/form?id=1", ":is(iframe,frame)[src*=\"x.test/pay/form\"]")]
    [InlineData("", "about:blank", ":is(iframe,frame)")]
    public void A_frame_is_picked_by_name_or_address(string name, string url, string expected) => Assert.Equal(expected, BrowserCode.FrameSelector(name, url));
}

public class BrowserValidatorTests
{
    private static List<string> Problems(string template, string stepConfig)
    {
        using var dir = new TempDir();
        var path = Workbooks.CreateSmall(dir, (config, request, response) =>
        {
            config.Cell(1, 9).Value = "stepconfig";
            config.Cell(3, 1).Value = 1; config.Cell(3, 2).Value = "Web"; config.Cell(3, 3).Value = "Login"; config.Cell(3, 4).Value = "Browser";
            config.Cell(3, 5).Value = template; config.Cell(3, 8).Value = true; config.Cell(3, 9).Value = stepConfig;
        });
        return LoadTestingTool.Editing.WorkbookValidator.Validate(LoadTestingTool.Editing.WorkbookDocument.Load(path)).Select(p => p.Message).ToList();
    }

    [Fact] public void A_browser_step_with_a_template_needs_no_step_config() => Assert.DoesNotContain(Problems("login.csx", ""), m => m.Contains("StepConfig") || m.Contains("Browser steps need"));
    [Fact] public void A_browser_step_with_neither_script_nor_config_says_what_is_missing() => Assert.Contains(Problems("", ""), m => m.Contains("Browser steps need a script"));
}

public class BrowserLocatorTests
{
    [Fact]
    public void An_element_that_is_not_unique_gets_its_position()
    {
        Assert.EndsWith(".Nth(2).ClickAsync();", BrowserCode.Line(new RecordedAction("click", new RecordedLocator("role", "Read more", "link", null, 2))));
        Assert.EndsWith(".First.ClickAsync();", BrowserCode.Line(new RecordedAction("click", new RecordedLocator("role", "Read more", "link", null, 0))));
    }

    [Fact]
    public void The_position_comes_from_the_page_event()
        => Assert.Equal(3, BrowserCode.Parse("{\"kind\":\"click\",\"strategy\":\"role\",\"role\":\"link\",\"value\":\"A\",\"index\":3}")!.Locator!.Index);

    [Theory]
    [InlineData("chrome", "chromium", "chrome")] [InlineData("msedge", "chromium", "msedge")] [InlineData("firefox", "firefox", null)] 
    public void Installed_browsers_are_chromium_with_a_channel(string choice, string browser, string? channel) => Assert.Equal((browser, channel), BrowserRecorder.Resolve(choice));

    [Fact]
    public void An_empty_choice_is_the_default_browser() => Assert.Equal(BrowserRecorder.Resolve("default"), BrowserRecorder.Resolve(""));

    [Fact]
    public void Automation_flags_are_dropped_for_chromium_only()
    {
        Assert.Contains("--enable-automation", BrowserLaunch.Options("chromium", true, null, true).IgnoreDefaultArgs!);
        Assert.Null(BrowserLaunch.Options("firefox", true, null, true).IgnoreDefaultArgs);
        Assert.Null(BrowserLaunch.Options("chromium", true, null, false).IgnoreDefaultArgs);
        Assert.Equal("msedge", BrowserLaunch.Options("chromium", false, "msedge", true).Channel);
    }

    [Fact]
    public void The_recorder_script_checks_that_a_locator_finds_one_element_and_offers_alt_A()
    {
        Assert.Contains("list.length === 1", BrowserRecorder.RecorderScript);
        Assert.Contains("e.altKey", BrowserRecorder.RecorderScript);
    }
}

public class FailedWindowTests
{
    private static List<StepAction> Actions() =>
    [
        new(1, "", "await page.GotoAsync(\"/\");", "passed", 0, string.Empty),
        new(2, "", "var page2 = await page.RunAndWaitForPopupAsync(async () => { await page.Locator(\"#o\").ClickAsync(); });", "passed", 0, string.Empty),
        new(3, "", "await page2.Locator(\"#save\").ClickAsync();", "failed", 0, "x"),
    ];

    [Fact]
    public void The_failed_action_that_works_in_a_second_window_names_that_tab()
    {
        var marks = new ActionMarks(); marks.Add(0); marks.Add(1); marks.Add(2);
        Assert.Equal(1, ActionTrace.LastActionTab(Actions(), marks));
    }

    [Fact]
    public void A_failed_action_on_the_main_page_names_tab_zero_and_no_marks_too()
    {
        var marks = new ActionMarks(); marks.Add(0);
        Assert.Equal(0, ActionTrace.LastActionTab(Actions(), marks));
        Assert.Equal(0, ActionTrace.LastActionTab(Actions(), new ActionMarks()));
    }
}

public class FailedElementTests
{
    [Theory]
    [InlineData("await page.Locator(\"#save\").ClickAsync();", "page.Locator(\"#save\")")]
    [InlineData("await page2.GetByRole(AriaRole.Button, new() { Name = \"Save (all)\" }).First.FillAsync(\"a)b\");", "page2.GetByRole(AriaRole.Button, new() { Name = \"Save (all)\" }).First")]
    [InlineData("await Assertions.Expect(page.Locator(\"#s\")).ToHaveTextAsync(\"x\");", "page.Locator(\"#s\")")]
    [InlineData("// note\nawait page.Locator(\"#a\").Nth(2).ClickAsync(new() { Timeout = 500 });", "page.Locator(\"#a\").Nth(2)")]
    public void The_element_part_of_an_action_is_found(string code, string expected) => Assert.Equal(expected, FailedElement.LocatorExpression(code));

    [Theory]
    [InlineData("await page.GotoAsync(\"https://x\");")]
    [InlineData("await Task.Delay(100);")]
    [InlineData("")]
    public void An_action_without_an_element_gives_nothing(string code) => Assert.Null(FailedElement.LocatorExpression(code));
}

public class ActionPicturesTests
{
    [Fact]
    public void A_recording_script_takes_a_picture_after_each_mark_and_a_normal_one_does_not()
    {
        var code = "await page.GotoAsync(\"http://x\");\nawait page.Locator(\"#a\").ClickAsync();";
        var recorded = ActionTrace.Prepare(code, code, pictures: true).Script;
        Assert.Contains("Mark(0);\nawait Picture(0);".Replace("\n", Environment.NewLine), recorded);
        Assert.Contains("await Picture(1);", recorded);
        Assert.DoesNotContain("Picture(", ActionTrace.Prepare(code, code).Script);
    }

    [Fact]
    public void Without_the_run_folder_nothing_is_recorded_and_with_it_each_row_gets_its_folder_and_index()
    {
        if (Environment.GetEnvironmentVariable(ActionPictures.EnvironmentVariable) is null) Assert.Null(ActionPictures.Open("Login · 1", "Open"));
        var root = Path.Combine(Path.GetTempPath(), "pics-" + Guid.NewGuid().ToString("N"));
        try
        {
            var one = ActionPictures.Open("Login · 1", "Open", root)!;
            one.StepStarted(); one.StepEnded(false, "boom");
            Assert.True(File.Exists(Path.Combine(root, "Login_1", "index.ndjson")) || Directory.GetDirectories(root).Length == 1);
            var index = File.ReadAllText(Directory.GetFiles(root, "index.ndjson", SearchOption.AllDirectories).Single());
            Assert.Contains("\"kind\":\"row\"", index); Assert.Contains("\"status\":\"failed\"", index); Assert.Contains("boom", index);
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }
}
