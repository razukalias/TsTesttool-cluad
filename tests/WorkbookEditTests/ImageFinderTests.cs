using LoadTestingTool.Execution;
using LoadTestingTool.Execution.Desktop;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

public class ImageFinderTests
{
    /// <summary>A picture with a pattern of blocks (a "form") on a light background.</summary>
    private static PngImage Scene(int w, int h, int ox, int oy, double scale = 1, (byte R, byte G, byte B)? button = null, bool changeDate = false)
    {
        var rgba = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++) { rgba[i * 4] = 245; rgba[i * 4 + 1] = 245; rgba[i * 4 + 2] = 245; rgba[i * 4 + 3] = 255; }
        void Box(int x, int y, int bw, int bh, (int, int, int) c)
        {
            for (var yy = (int)(y * scale); yy < (int)((y + bh) * scale); yy++)
                for (var xx = (int)(x * scale); xx < (int)((x + bw) * scale); xx++)
                {
                    var px = ox + xx; var py = oy + yy; if (px < 0 || py < 0 || px >= w || py >= h) continue;
                    var o = (py * w + px) * 4; rgba[o] = (byte)c.Item1; rgba[o + 1] = (byte)c.Item2; rgba[o + 2] = (byte)c.Item3;
                }
        }
        Box(0, 0, 160, 100, (255, 255, 255));        // the form
        Box(10, 10, 60, 8, (40, 40, 40));            // a label
        Box(10, 25, 140, 14, (200, 200, 200));       // a field
        Box(10, 50, 30, 8, (40, 40, 40));            // another label
        Box(90, 50, changeDate ? 40 : 55, 8, changeDate ? (90, 20, 20) : (20, 20, 90));   // a date that changes
        Box(10, 70, 60, 20, button is { } bc ? (bc.R, bc.G, bc.B) : (30, 120, 220)); // a button
        return new PngImage(w, h, rgba);
    }

    private static PngImage Reference() => Scene(400, 300, 50, 40).Crop(50, 40, 160, 100);

    [Fact]
    public void The_reference_is_found_where_it_moved_to()
    {
        var hit = ImageFinder.Find(Scene(400, 300, 170, 150), Reference(), [], ImageFinder.Scales("1"));
        Assert.NotNull(hit);
        Assert.Equal((170, 150), (hit!.X, hit.Y));
        Assert.True(hit.Score > 0.97, hit.ToString());
    }

    [Fact]
    public void The_reference_is_found_at_another_size()
    {
        var hit = ImageFinder.Find(Scene(500, 400, 60, 80, scale: 1.2), Reference(), [], ImageFinder.Scales("0.8-1.25"));
        Assert.NotNull(hit);
        Assert.InRange(hit!.Scale, 1.14, 1.26);
        Assert.InRange(hit.X, 56, 64); Assert.InRange(hit.Y, 76, 84);
        Assert.True(hit.Score > 0.85, hit.ToString());
        var same = ImageFinder.Find(Scene(500, 400, 60, 80, scale: 1.2), Reference(), [], ImageFinder.Scales("1"));
        Assert.True(same is null || same.Score < hit.Score);
    }

    [Fact]
    public void A_button_of_another_colour_does_not_pass_but_a_masked_change_does()
    {
        var red = ImageFinder.Find(Scene(400, 300, 100, 100, button: (220, 30, 30)), Reference(), [], [1.0]);
        Assert.True(red!.Score < 0.9, red.ToString());
        var date = ImageFinder.Find(Scene(400, 300, 100, 100, changeDate: true), Reference(), [], [1.0]);
        Assert.True(date!.Score < 0.97, date.ToString());
        var masked = ImageFinder.Find(Scene(400, 300, 100, 100, changeDate: true), Reference(), [new ImageBox(88, 48, 60, 12)], [1.0]);
        Assert.True(masked!.Score > 0.99, masked.ToString());
    }

    [Fact]
    public void A_part_of_another_colour_is_found_as_changed_even_when_the_shape_is_the_same()
    {
        var reference = Reference();
        var screen = Scene(400, 300, 100, 100, button: (200, 60, 60));
        var hit = ImageFinder.Find(screen, reference, [], [1.0])!;
        var none = new bool[reference.Width * reference.Height];
        var changed = Assert.Single(ImageFinder.ChangedParts(reference, ImageFinder.Seen(screen, hit, reference.Width, reference.Height), none));
        Assert.InRange(changed.X, 6, 12); Assert.InRange(changed.Y, 66, 72);
        Assert.Empty(ImageFinder.ChangedParts(reference, ImageFinder.Seen(Scene(400, 300, 100, 100), ImageFinder.Find(Scene(400, 300, 100, 100), reference, [], [1.0])!, reference.Width, reference.Height), none));
    }

    [Fact]
    public void Learning_finds_the_parts_that_changed_as_boxes()
    {
        var reference = Reference();
        var screen = Scene(400, 300, 100, 100, changeDate: true);
        var hit = ImageFinder.Find(screen, reference, [], [1.0])!;
        var boxes = ImageFinder.Differences(reference, ImageFinder.Seen(screen, hit, reference.Width, reference.Height), new bool[reference.Width * reference.Height]);
        var box = Assert.Single(boxes);
        Assert.InRange(box.X, 85, 92); Assert.InRange(box.Y, 45, 50); Assert.InRange(box.W, 55, 66); Assert.InRange(box.H, 8, 16);
    }

    [Theory]
    [InlineData("1", new[] { 1.0 })]
    [InlineData("100%", new[] { 1.0 })]
    public void Scales_are_read_from_a_range(string text, double[] expected) => Assert.Equal(expected, ImageFinder.Scales(text));

    [Fact]
    public void A_range_starts_with_the_same_size_and_covers_both_ends()
    {
        var scales = ImageFinder.Scales("0.8-1.25");
        Assert.Equal(1.0, scales[0]);
        Assert.Contains(scales, s => s <= 0.82); Assert.Contains(scales, s => s >= 1.24);
    }

    [Theory]
    [InlineData("Order 4711", "Order 98", true)]
    [InlineData("2026-12-19", "2027-01-02", true)]
    [InlineData("Order 4711", "Invoice 4711", false)]
    public void A_shape_lets_the_digits_change(string seen, string now, bool matches) =>
        Assert.Equal(matches, System.Text.RegularExpressions.Regex.IsMatch(now, BrowserGlobals.ShapeOf(seen)));
}

/// <summary>ExpectImage in a real browser: the first run saves the picture and what to leave out, the next runs find it moved and with other values.</summary>
public class ExpectImageBrowserTests : IAsyncLifetime
{
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IPage? _page;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "img-" + Guid.NewGuid().ToString("N"));

    private static string? ChromePath() => new[] { "/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser", "/opt/google/chrome/chrome" }.FirstOrDefault(File.Exists);

    public async Task InitializeAsync()
    {
        if (ChromePath() is not { } chrome) return;
        _pw = await Playwright.CreateAsync();
        _browser = await _pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true, ExecutablePath = chrome, Args = ["--no-sandbox"] });
        _page = await (await _browser.NewContextAsync(new BrowserNewContextOptions { ViewportSize = new ViewportSize { Width = 900, Height = 700 } })).NewPageAsync();
    }

    public async Task DisposeAsync() { if (_browser is not null) await _browser.CloseAsync(); _pw?.Dispose(); try { Directory.Delete(_folder, true); } catch (IOException) { } }

    private static string Form(int top, string name, string date, string order, string button = "#1976d2") => "data:text/html;charset=utf-8," + Uri.EscapeDataString($"""
        <style>body{"{"}margin:0;font:14px sans-serif{"}"} #f{"{"}position:absolute;left:40px;top:{top}px;width:320px;padding:16px;border:1px solid #999;background:#fff{"}"} label{"{"}display:block;margin:8px 0 2px{"}"} input{"{"}width:280px{"}"} button{"{"}margin-top:12px;background:{button};color:#fff;border:0;padding:8px 20px{"}"}</style>
        <form id=f><b>Customer</b><label>Name</label><input id=name value="{name}"><label>Created</label><span id=date>{date}</span>
        <div>Order <span id=order>{order}</span></div><button type=button>Save</button></form>
        """);

    private BrowserGlobals Globals(string customer)
    {
        var context = new LoadTestingTool.Domain.ExecutionContext();
        context.Set("customer", customer);
        return new BrowserGlobals { Runtime = new LoadTestingTool.Domain.ScriptRuntime(context, null), page = _page!, context = _page!.Context, browser = _browser!, BaselineFolder = _folder };
    }

    [Fact]
    public async Task The_form_is_found_moved_with_other_values_and_a_wrong_value_or_colour_fails()
    {
        if (_page is null) return;
        await _page.GotoAsync(Form(40, "Anna Berg", "2026-12-19", "4711"));
        await Globals("Anna Berg").ExpectImage(_page, "customer", within: "#f", learn: 0);
        var info = File.ReadAllText(Path.Combine(_folder, "customer.json"));
        Assert.Contains("\"Kind\": \"column\"", info);            // the name field is the data row's column
        Assert.Contains("\"Expect\": \"customer\"", info);
        Assert.Contains("\"Kind\": \"shape\"", info);              // the date and the order number
        Assert.True(File.Exists(Path.Combine(_folder, "customer.preview.png")));

        // another row, another day, the form further down: found, and the values are checked as text
        await _page.GotoAsync(Form(260, "Bo Ek", "2027-01-05", "98"));
        await Globals("Bo Ek").ExpectImage(_page, "customer", timeoutMs: 500);

        // the name is not the row's
        var wrong = await Assert.ThrowsAsync<PlaywrightException>(() => Globals("Cecilia Holm").ExpectImage(_page, "customer", timeoutMs: 300));
        Assert.Contains("the column customer is 'Cecilia Holm'", wrong.Message);

        // the button has another colour: the picture is not alike
        await _page.GotoAsync(Form(260, "Bo Ek", "2027-01-05", "98", "#d32f2f"));
        var red = await Assert.ThrowsAsync<PlaywrightException>(() => Globals("Bo Ek").ExpectImage(_page, "customer", timeoutMs: 300));
        Assert.Contains("look different", red.Message);
        Assert.True(File.Exists(Path.Combine(_folder, "customer.actual.png")));
    }

    [Fact]
    public async Task The_second_run_learns_what_changed_by_itself_and_the_third_checks()
    {
        if (_page is null) return;
        string Page(string greeting) => "data:text/html;charset=utf-8," + Uri.EscapeDataString($"<style>body{{margin:0;font:16px sans-serif}}</style><div id=box style='margin:30px;width:300px;padding:10px;border:2px solid #444'><b>Welcome</b><p id=g>{greeting}</p><button>Go</button></div>");
        await _page.GotoAsync(Page("Good morning"));
        await Globals("x").ExpectImage(_page, "welcome", within: "#box");               // saved, learn = 1
        await _page.GotoAsync(Page("Good evening"));
        await Globals("x").ExpectImage(_page, "welcome", within: "#box", timeoutMs: 300); // learns the greeting
        Assert.Contains("learned", File.ReadAllText(Path.Combine(_folder, "welcome.json")));
        await _page.GotoAsync(Page("Hello there"));
        await Globals("x").ExpectImage(_page, "welcome", within: "#box", timeoutMs: 300); // the greeting is left out now
        await _page.GotoAsync(Page("Hello there").Replace("%23444", "%23e00"));         // a red border is still seen
        await Assert.ThrowsAsync<PlaywrightException>(() => Globals("x").ExpectImage(_page, "welcome", within: "#box", timeoutMs: 300));
    }

    [Fact]
    public async Task The_form_is_found_when_the_page_is_zoomed()
    {
        if (_page is null) return;
        await _page.GotoAsync(Form(40, "Anna Berg", "2026-12-19", "4711"));
        await Globals("Anna Berg").ExpectImage(_page, "zoomed", within: "#f", learn: 0);
        await _page.EvaluateAsync("() => document.body.style.zoom = '1.15'");
        await Globals("Anna Berg").ExpectImage(_page, "zoomed", timeoutMs: 500);
        await _page.EvaluateAsync("() => document.querySelector('button').style.background = '#d32f2f'");   // still seen at another size
        await Assert.ThrowsAsync<PlaywrightException>(() => Globals("Anna Berg").ExpectImage(_page, "zoomed", timeoutMs: 300));
    }

    [Fact]
    public async Task Values_in_a_frame_are_left_out_and_checked_in_that_frame()
    {
        if (_page is null) return;
        string Frames(string name, string date) => "data:text/html;charset=utf-8," + Uri.EscapeDataString(
            "<frameset cols='180,*'><frame name=menu src='data:text/html,<b>Menu</b>'><frame name=main src='" + Form(20, name, date, "77").Replace("'", "%27") + "'></frameset>");
        await _page.GotoAsync(Frames("Anna Berg", "2026-12-19"));
        await _page.FrameLocator("frame[name=main]").Locator("#f").WaitForAsync();
        await Globals("Anna Berg").ExpectImage(_page, "framed", within: "#f", frame: "main", learn: 0);
        var info = File.ReadAllText(Path.Combine(_folder, "framed.json"));
        Assert.Contains("\"Frame\": \"name:main\"", info);
        Assert.Contains("\"Expect\": \"customer\"", info);

        await _page.GotoAsync(Frames("Bo Ek", "2027-02-03"));
        await _page.FrameLocator("frame[name=main]").Locator("#f").WaitForAsync();
        await Globals("Bo Ek").ExpectImage(_page, "framed", timeoutMs: 500);                // the whole window searched, the values read in the frame
        var wrong = await Assert.ThrowsAsync<PlaywrightException>(() => Globals("Anna Berg").ExpectImage(_page, "framed", timeoutMs: 300));
        Assert.Contains("the column customer is 'Anna Berg'", wrong.Message);
    }

    [Fact]
    public async Task An_area_with_a_locator_is_counted_from_the_element_and_found_after_it_moved()
    {
        if (_page is null) return;
        await _page.GotoAsync(Form(40, "Anna Berg", "2026-12-19", "4711"));
        await Globals("Anna Berg").ExpectImage(_page, "part", "10,10,200,90", _page.Locator("#f"), learn: 0);
        var saved = LoadTestingTool.Execution.Desktop.PngImage.Decode(File.ReadAllBytes(Path.Combine(_folder, "part.png")));
        Assert.Equal((200, 90), (saved.Width, saved.Height));
        await _page.GotoAsync(Form(300, "Bo Ek", "2027-01-05", "98"));
        await Globals("Bo Ek").ExpectImage(_page, "part", "10,10,200,90", _page.Locator("#f"), timeoutMs: 500);
    }

    [Fact]
    public void The_picker_writes_an_expect_image_line()
    {
        var action = new RecordedAction("expectimage", null, "form", Extra: "20,300,100,60|10,10,20,10");
        Assert.Equal("await ExpectImage(page, \"form\", \"20,300,100,60|10,10,20,10\");", BrowserCode.Line(action));
    }
}
