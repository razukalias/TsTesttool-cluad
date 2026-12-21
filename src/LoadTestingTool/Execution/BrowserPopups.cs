using System.Text.Json;
using Microsoft.Playwright;

namespace LoadTestingTool.Execution;

/// <summary>
/// Popup windows in a visible browser. A site that opens a popup with a size (window.open(url, name, "width=420,height=300"), or window.resizeTo on load, typical of
/// older sites) gets a small window, and the page's size is the window's. Buttons outside it, often on a page with no scroll bars, cannot be clicked:
/// Playwright waits for them to be inside the page until the time limit, and the step fails, while a person would just make the window bigger.
/// Here a popup gets at least the size of the window that opened it (as if you enlarged it), and the page cannot make it small again.
/// Headless runs and a fixed Viewport do not need this: there every page of the browser has the Viewport size.
/// </summary>
public static class BrowserPopups
{
    /// <summary>The size a popup gets when the window that opened it cannot be measured.</summary>
    public const int Width = 1280, Height = 800;

    /// <summary>The page's own window.resizeTo / resizeBy do nothing (they would make the popup small again); moveTo still works.</summary>
    public const string KeepSizeScript = "(() => { try { window.resizeTo = function () {}; window.resizeBy = function () {}; } catch (e) { } })();";

    /// <summary>Should popups be enlarged: "enlarge" (default) or "as opened" (the size the site asks for).</summary>
    public static bool Enlarge(string? setting) => !(setting ?? string.Empty).Trim().Equals("as opened", StringComparison.OrdinalIgnoreCase);

    /// <summary>Watches a context of a visible browser whose pages follow their window: every popup is enlarged as it opens. <paramref name="note"/> gets one line per popup.</summary>
    public static async Task WatchAsync(IBrowserContext context, Action<string>? note = null)
    {
        try { await context.AddInitScriptAsync(KeepSizeScript); } catch (PlaywrightException) { }
        context.Page += (_, page) => _ = Task.Run(async () =>
        {
            var size = await FitAsync(page);
            if (size is { } s) note?.Invoke($"A popup window opened small; it was made {s.Width} x {s.Height} so its buttons can be clicked (Popup windows = enlarge).");
        });
    }

    /// <summary>Makes a popup at least as big as the window that opened it. Returns the new size, or null when it was big enough or could not be measured.</summary>
    public static async Task<(int Width, int Height)?> FitAsync(IPage page)
    {
        try
        {
            var opener = await page.OpenerAsync();
            if (opener is null) return null;   // a page the script opened itself (NewPageAsync) is not a popup
            if (page.Context.Browser?.BrowserType.Name == "chromium")
            {
                var (_, own, ownBounds) = await WindowOfAsync(page);
                var (_, _, openerBounds) = await WindowOfAsync(opener);
                if (own is null || ownBounds is null) return null;
                var width = Math.Max(openerBounds?.Width ?? Width, Width / 2);
                var height = Math.Max(openerBounds?.Height ?? Height, Height / 2);
                if (ownBounds.Value.Width >= width && ownBounds.Value.Height >= height) return null;
                width = Math.Max(width, ownBounds.Value.Width); height = Math.Max(height, ownBounds.Value.Height);
                var session = await page.Context.NewCDPSessionAsync(page);
                try
                {
                    await session.SendAsync("Browser.setWindowBounds", new Dictionary<string, object> { ["windowId"] = own.Value, ["bounds"] = new Dictionary<string, object> { ["windowState"] = "normal" } });
                    await session.SendAsync("Browser.setWindowBounds", new Dictionary<string, object> { ["windowId"] = own.Value, ["bounds"] = new Dictionary<string, object> { ["width"] = width, ["height"] = height } });
                }
                finally { try { await session.DetachAsync(); } catch (PlaywrightException) { } }
                return (width, height);
            }
            // Firefox and WebKit: the page gets the size even if the window stays small (the page scrolls inside it)
            var current = page.ViewportSize;
            if (current is not null && current.Width >= Width && current.Height >= Height) return null;
            await page.SetViewportSizeAsync(Width, Height);
            return (Width, Height);
        }
        catch (Exception ex) when (ex is PlaywrightException or JsonException or InvalidOperationException or KeyNotFoundException) { return null; }   // closed already, or a browser without these commands
    }

    private static async Task<(ICDPSession? Session, int? Window, (int Width, int Height)? Bounds)> WindowOfAsync(IPage page)
    {
        var session = await page.Context.NewCDPSessionAsync(page);
        try
        {
            var answer = await session.SendAsync("Browser.getWindowForTarget");
            if (answer is not { } json) return (null, null, null);
            var bounds = json.GetProperty("bounds");
            var width = bounds.TryGetProperty("width", out var w) ? w.GetInt32() : 0;
            var height = bounds.TryGetProperty("height", out var h) ? h.GetInt32() : 0;
            return (null, json.GetProperty("windowId").GetInt32(), (width, height));
        }
        finally { try { await session.DetachAsync(); } catch (PlaywrightException) { } }
    }
}
