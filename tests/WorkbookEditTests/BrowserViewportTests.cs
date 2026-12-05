using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

public class BrowserViewportTests
{
    [Theory]
    [InlineData("auto", true, 1280, 720, true)]     // headless: a fixed size
    [InlineData("auto", false, 1280, 720, false)]   // visible and nothing set: follows the window
    [InlineData("auto", false, 1920, 1080, true)]   // a size was set: it stays
    [InlineData("fixed size", false, 1280, 720, true)]
    [InlineData("fill the window", false, 1920, 1080, false)]
    [InlineData("fill the window", true, 1280, 720, true)]
    public void The_page_size_follows_the_setting(string viewport, bool headless, int w, int h, bool fixedSize) => Assert.Equal(fixedSize, BrowserLaunch.FixedViewport(viewport, headless, w, h));

    [Fact]
    public void A_visible_chromium_that_follows_the_window_starts_maximized()
    {
        Assert.Contains("--start-maximized", BrowserLaunch.Options("chrome", false, null, true, 0, maximized: true).Args!);
        Assert.Contains("--disable-blink-features=AutomationControlled", BrowserLaunch.Options("chrome", false, null, true, 0, maximized: true).Args!);
        Assert.Null(BrowserLaunch.Options("chrome", false, null, false, 0, maximized: false).Args);
        Assert.Null(BrowserLaunch.Options("firefox", false, null, false, 0, maximized: true).Args);
    }
}
