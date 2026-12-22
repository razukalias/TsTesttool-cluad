using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Playwright;

namespace LoadTestingTool.Execution;

/// <summary>
/// "Wait for the page to settle after each action": after an action the step waits until the page is quiet, but only as long as it is busy (a fast page does not wait at all), up to a limit.
/// Quiet means: no request of the page has been open for a short moment (requests that never end, such as analytics, live updates and event streams, do not count),
/// the page has stopped changing (no change to its elements for a moment) and its frames have finished loading.
/// </summary>
public sealed class PageSettle
{
    private static readonly ConditionalWeakTable<IBrowserContext, PageSettle> Trackers = new();
    private readonly Dictionary<IRequest, DateTime> _open = [];
    private DateTime _lastChange = DateTime.UtcNow;

    /// <summary>A request open longer than this is a background one (long polling, a stream): it does not keep the page busy.</summary>
    public static readonly TimeSpan Background = TimeSpan.FromSeconds(5);
    /// <summary>Quiet this long counts as settled.</summary>
    public const int QuietMs = 300;

    /// <summary>Hosts of analytics, monitoring and chat services: their requests never mean the page is busy for the test.</summary>
    private static readonly string[] Noise = ["google-analytics.", "googletagmanager.", "doubleclick.", "hotjar.", "clarity.ms", "segment.", "newrelic.", "nr-data.", "datadoghq", "sentry.", "applicationinsights", "visualstudio.com/v2/track", "facebook.net", "intercom", "zendesk", "livechat", "matomo", "piwik", "mixpanel", "amplitude", "fullstory", "optimizely", "cookiebot", "onetrust"];

    /// <summary>Marks the time of every change to a page or frame's elements (the time the page last changed).</summary>
    public const string ChangeScript = "(() => { try { window.__tstChanged = performance.now(); new MutationObserver(() => { window.__tstChanged = performance.now(); }).observe(document, { subtree: true, childList: true, attributes: true, characterData: true }); } catch (e) { } })();";

    private PageSettle() { }

    /// <summary>The tracker of a context: made the first time (it follows the context's requests from then on).</summary>
    public static async Task<PageSettle> AttachAsync(IBrowserContext context)
    {
        if (Trackers.TryGetValue(context, out var known)) return known;
        var settle = new PageSettle();
        Trackers.AddOrUpdate(context, settle);
        context.Request += (_, request) => { if (Counts(request)) lock (settle._open) { settle._open[request] = DateTime.UtcNow; settle._lastChange = DateTime.UtcNow; } };
        context.RequestFinished += (_, request) => settle.Done(request);
        context.RequestFailed += (_, request) => settle.Done(request);
        try { await context.AddInitScriptAsync(ChangeScript); } catch (PlaywrightException) { }
        return settle;
    }

    private void Done(IRequest request) { lock (_open) { if (_open.Remove(request)) _lastChange = DateTime.UtcNow; } }

    /// <summary>Requests that do not end on their own, or are not the page's own work, are not waited for.</summary>
    public static bool Counts(IRequest request)
    {
        if (request.ResourceType is "eventsource" or "websocket" or "media" or "ping" or "manifest" or "beacon") return false;
        var url = request.Url;
        return !url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && !Noise.Any(n => url.Contains(n, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Requests the page is still waiting for (not the background ones).</summary>
    public int Busy
    {
        get
        {
            var now = DateTime.UtcNow;
            lock (_open) return _open.Values.Count(started => now - started < Background);
        }
    }

    /// <summary>Waits until the pages of the context are quiet, at most <paramref name="maxMs"/>. Returns null when they settled, else what was still busy.</summary>
    public async Task<string?> WaitAsync(IBrowserContext context, int maxMs, CancellationToken token)
    {
        var until = DateTime.UtcNow.AddMilliseconds(Math.Max(0, maxMs));
        var quietSince = (DateTime?)null;
        var why = string.Empty;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var (busy, reason) = await BusyAsync(context);
            var now = DateTime.UtcNow;
            if (!busy)
            {
                quietSince ??= now;
                if ((now - quietSince.Value).TotalMilliseconds >= QuietMs) return null;
            }
            else { quietSince = null; why = reason; }
            if (now >= until) return why.Length == 0 ? "the page kept changing" : why;
            await Task.Delay(50, token);
        }
    }

    private async Task<(bool Busy, string Why)> BusyAsync(IBrowserContext context)
    {
        var open = Busy;
        lock (_open) if (open == 0 && (DateTime.UtcNow - _lastChange).TotalMilliseconds < 100) return (true, "a request had just ended");
        if (open > 0) return (true, $"{open} request(s) still open");
        foreach (var page in context.Pages.ToList())
        {
            if (page.IsClosed) continue;
            foreach (var frame in page.Frames.ToList())
            {
                try
                {
                    var json = await frame.EvaluateAsync<string>("() => JSON.stringify([document.readyState, window.__tstChanged === undefined ? -1 : performance.now() - window.__tstChanged])").WaitAsync(TimeSpan.FromMilliseconds(500));
                    var state = JsonDocument.Parse(json).RootElement;
                    if (state[0].GetString() != "complete") return (true, $"a frame is still loading ({Short(frame.Url)})");
                    var since = state[1].GetDouble();
                    if (since >= 0 && since < QuietMs) return (true, "the page was still changing");
                }
                catch (Exception ex) when (ex is PlaywrightException or TimeoutException or JsonException or InvalidOperationException) { return (true, "a frame was being replaced"); }   // navigating: busy
            }
        }
        return (false, string.Empty);
    }

    private static string Short(string url) => url.Length > 80 ? url[..80] + "…" : url;
}

public sealed partial class BrowserGlobals
{
    /// <summary>The step's "Wait for the page to settle after each action": the most it waits (ms); 0 = off.</summary>
    public int SettleMaxMs { get; set; }
    internal PageSettle? Settle { get; set; }
    /// <summary>"Action 3: the page did not settle within 3000 ms (2 request(s) still open)" lines, for the step's result.</summary>
    public List<string> SettleNotes { get; } = [];

    private async Task SettleAfter(int index)
    {
        if (SettleMaxMs <= 0 || Settle is null) return;
        var busy = await Settle.WaitAsync(context, SettleMaxMs, Cancel);
        if (busy is not null) lock (SettleNotes) SettleNotes.Add($"Action {index + 1}: the page did not settle within {SettleMaxMs} ms ({busy}); went on.");
    }
}
