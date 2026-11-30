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
        Assert.Equal("await page.GetByLabel(\"User\").FillAsync(Runtime.Text(\"user\"));", lines[1]);
        Assert.Equal("await page.GetByLabel(\"Password\").FillAsync(Runtime.Text(\"password\"));", lines[2]);
        Assert.Equal("await page.GetByRole(AriaRole.Button, new() { Name = \"Log in\" }).ClickAsync();", lines[3]);
        Assert.Equal("await page.GetByTestId(\"terms\").CheckAsync();", lines[4]);
        Assert.Equal("await page.Locator(\"#country\").SelectOptionAsync(\"SE\");", lines[5]);
        Assert.Equal("await page.GetByPlaceholder(\"Search\").PressAsync(\"Enter\");", lines[6]);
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

public class BrowserFrameTests
{
    [Fact]
    public void An_element_in_a_frame_is_found_through_the_frame_chain()
    {
        var locator = new RecordedLocator("role", "Pay", "button", ["iframe[name=\"pay\"]", "iframe"]);
        Assert.Equal("await page.FrameLocator(\"iframe[name=\\\"pay\\\"]\").FrameLocator(\"iframe\").GetByRole(AriaRole.Button, new() { Name = \"Pay\" }).ClickAsync();", BrowserCode.Line(new RecordedAction("click", locator)));
    }

    [Theory]
    [InlineData("pay", "https://x.test/a", "iframe[name=\"pay\"]")]
    [InlineData("", "https://x.test/pay/form?id=1", "iframe[src*=\"x.test/pay/form\"]")]
    [InlineData("", "about:blank", "iframe")]
    public void A_frame_is_picked_by_name_or_address(string name, string url, string expected) => Assert.Equal(expected, BrowserCode.FrameSelector(name, url));
}
