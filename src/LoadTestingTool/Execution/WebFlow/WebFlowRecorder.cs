using Microsoft.Playwright;

namespace LoadTestingTool.Execution.WebFlow;

/// <summary>Opens a browser and writes down every request it sends and every answer it gets (what the browser sees, so HTTPS needs no proxy and its Windows sign-in works as usual).</summary>
public sealed class WebFlowRecorder : IAsyncDisposable
{
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private IBrowserContext? _context;
    private readonly List<WebFlowEntry> _entries = [];
    private readonly List<Task> _pending = [];
    private bool _stopping;
    private readonly List<WebFlowAction> _actions = [];
    private long _lastResponseTicks = Environment.TickCount64;
    private const string Hook = @"(() => { if (window.__wfHooked) return; window.__wfHooked = true;
        const say = e => { try { const t = (e.target && e.target.closest && e.target.closest('a,button,input,select,textarea,summary,[role=button],[role=link],label')) || e.target;
            let name = ((t.innerText || t.value || t.getAttribute('aria-label') || t.title || t.name || t.id || '') + '').trim().replace(/\s+/g, ' ').slice(0, 40);
            window.__wfAction(JSON.stringify({ type: e.type, tag: (t.tagName || '').toLowerCase(), name: name, url: location.href })); } catch (_) { } };
        addEventListener('click', say, true); addEventListener('submit', say, true); })();";

    /// <summary>What the person did, in order (a click, a form sent, a page opened), each with the page as it looked afterwards.</summary>
    public IReadOnlyList<WebFlowAction> Actions { get { lock (_actions) return [.. _actions]; } }

    private sealed class LivePage(IPage page) : IPageRef
    {
        public async Task<(string Url, string Html)> ReadAsync() => (page.Url, await page.ContentAsync());
    }

    /// <summary>A new action starts: the page as it looked after the one before is read first (the click has not changed it yet), then the action is added.</summary>
    private async Task AddActionAsync(string name, IPage? page)
    {
        WebFlowAction? previous; WebFlowAction action;
        lock (_actions)
        {
            previous = _actions.LastOrDefault();
            action = new WebFlowAction { Number = _actions.Count + 1, Name = name.Length > 70 ? name[..67] + "…" : name, Started = DateTimeOffset.Now, Page = page is null ? null : new LivePage(page) };
            _actions.Add(action);
        }
        if (previous is not null) await CaptureAsync(previous);
        _ = SettleAndCaptureAsync(action);
    }

    private async Task SettleAndCaptureAsync(WebFlowAction action)
    {
        try
        {
            var until = Environment.TickCount64 + 12000;
            while (Environment.TickCount64 < until && Environment.TickCount64 - Interlocked.Read(ref _lastResponseTicks) < 1500) await Task.Delay(250);   // the answers have stopped coming
            await Task.Delay(300);
            await CaptureAsync(action);
        }
        catch (Exception) { }
    }

    private static async Task CaptureAsync(WebFlowAction action)
    {
        lock (action) { if (action.Captured) return; action.Captured = true; }
        try { if (action.Page is { } page) (action.PageUrl, action.Html) = await page.ReadAsync(); } catch (Exception) { /* the page closed or is changing */ }
    }

    /// <summary>Raised when the person closes the browser window.</summary>
    public event Action? Closed;
    /// <summary>Raised for each request that was recorded (on a background thread).</summary>
    public event Action<int>? Counted;

    /// <summary>
    /// How a JavaScript message box of the page (alert, confirm, prompt, leave-the-page question) is answered: it gets the kind, the message and the default text and says OK (true) or Cancel (false),
    /// with the text for a prompt. Without it every box is answered OK. The browser driver would otherwise close each one at once as Cancel, and the request a "Do you want to…?" button sends would never happen.
    /// </summary>
    public Func<string, string, string?, Task<(bool Accept, string? Text)>>? AskDialog { get; set; }

    /// <summary>Raised for each message box that was answered (kind, message, true when OK).</summary>
    public event Action<string, string, bool>? DialogAnswered;

    private void HookDialogs(IPage page) => page.Dialog += async (_, dialog) =>
    {
        var accept = true; string? text = null;
        try { if (AskDialog is { } ask) (accept, text) = await ask(dialog.Type, dialog.Message, dialog.DefaultValue); } catch (Exception) { accept = true; }
        try { if (accept) await dialog.AcceptAsync(text); else await dialog.DismissAsync(); } catch (PlaywrightException) { /* the page closed meanwhile */ }
        DialogAnswered?.Invoke(dialog.Type, dialog.Message, accept);
    };

    public async Task StartAsync(string url, string browserChoice)
    {
        var (browserName, channel) = BrowserRecorder.Resolve(browserChoice);
        _playwright = await Playwright.CreateAsync();
        _browser = await BrowserLaunch.TypeFor(_playwright, browserName).LaunchAsync(BrowserLaunch.Options(browserName, false, channel, true));
        _context = await _browser.NewContextAsync(new BrowserNewContextOptions { ViewportSize = ViewportSize.NoViewport });
        _context.Page += (_, newPage) => HookDialogs(newPage);   // pop-up windows the page opens too
        _context.Response += (_, response) => { Interlocked.Exchange(ref _lastResponseTicks, Environment.TickCount64); lock (_pending) _pending.Add(Task.Run(() => RecordAsync(response))); };
        await _context.ExposeBindingAsync("__wfAction", (BindingSource source, string json) =>
        {
            try
            {
                var note = System.Text.Json.Nodes.JsonNode.Parse(json);
                var type = (string?)note?["type"] ?? "click"; var tag = (string?)note?["tag"] ?? string.Empty; var label = (string?)note?["name"] ?? string.Empty;
                lock (_actions) if (type == "submit" && _actions.Count > 0 && (DateTimeOffset.Now - _actions[^1].Started).TotalMilliseconds < 500) return;   // the click on the button that sent the form was the action
                var what = type == "submit" ? "Send form" : tag switch { "a" => "Click link", "button" => "Click button", "input" => "Click field", "select" => "Click list", _ => "Click" };
                _ = AddActionAsync(label.Length > 0 ? $"{what} “{label}”" : what, source.Page);
            }
            catch (Exception) { }
        });
        await _context.AddInitScriptAsync(Hook);
        _context.Page += (_, newPage) => newPage.FrameNavigated += (_, frame) =>
        {
            if (frame.ParentFrame is not null || _stopping) return;
            bool recent; lock (_actions) recent = _actions.Count > 0 && (DateTimeOffset.Now - _actions[^1].Started).TotalMilliseconds < 2000;
            if (!recent) _ = AddActionAsync("Open " + WebFlowHar.PathOf(frame.Url), newPage);   // typed address, back, or a redirect after a while
        };
        _browser.Disconnected += (_, _) => { if (!_stopping) Closed?.Invoke(); };
        var page = await _context.NewPageAsync();   // (its dialogs are hooked by the Page event above)
        if (!string.IsNullOrWhiteSpace(url)) { await AddActionAsync("Open " + WebFlowHar.PathOf(url), page); try { await page.GotoAsync(url, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded }); } catch (PlaywrightException) { /* the person sees the error page; what was sent is recorded anyway */ } }
    }

    private async Task RecordAsync(IResponse response)
    {
        try
        {
            var request = response.Request;
            var headers = (await request.AllHeadersAsync()).ToList();
            var responseHeaders = (await response.AllHeadersAsync()).ToList();
            var mime = responseHeaders.FirstOrDefault(h => h.Key.Equals("content-type", StringComparison.OrdinalIgnoreCase)).Value ?? string.Empty;
            string? body = null;
            if (mime.Length == 0 || mime.Contains("text") || mime.Contains("json") || mime.Contains("xml") || mime.Contains("html") || mime.Contains("javascript") || mime.Contains("form"))
            {
                try { body = await response.TextAsync(); } catch (PlaywrightException) { /* a redirect or a closed page has no body */ }
            }
            var postMime = headers.FirstOrDefault(h => h.Key.Equals("content-type", StringComparison.OrdinalIgnoreCase)).Value ?? string.Empty;
            var timing = request.Timing;
            var started = timing.StartTime > 0 ? DateTimeOffset.FromUnixTimeMilliseconds((long)timing.StartTime) : DateTimeOffset.Now;
            var entry = WebFlowHar.FromParts(request.Method, request.Url, headers, request.PostData, postMime, response.Status, responseHeaders, mime, body, timing.ResponseEnd > 0 ? (long)timing.ResponseEnd : 0, started, request.PostDataBuffer);
            int count;
            lock (_entries) { _entries.Add(entry); count = _entries.Count; }
            Counted?.Invoke(count);
        }
        catch (Exception) { /* the page went away while it was read */ }
    }

    /// <summary>Closes the browser and returns what was recorded, in the order it started, with the noise marked hidden.</summary>
    public async Task<List<WebFlowEntry>> StopAsync()
    {
        _stopping = true;
        WebFlowAction? lastAction; lock (_actions) lastAction = _actions.LastOrDefault();
        if (lastAction is not null && _browser is { IsConnected: true }) await CaptureAsync(lastAction);   // the page as it looked after the last action
        Task[] pending; lock (_pending) pending = [.. _pending];
        try { await Task.WhenAny(Task.WhenAll(pending), Task.Delay(5000)); } catch (Exception) { }
        try { if (_browser is { IsConnected: true }) await _browser.CloseAsync(); } catch (Exception) { }
        try { _playwright?.Dispose(); } catch (Exception) { }
        _playwright = null; _browser = null; _context = null;
        lock (_entries) return Assign(WebFlowHar.Finish([.. _entries]));
    }

    /// <summary>What was recorded so far (the browser stays open).</summary>
    public async Task<List<WebFlowEntry>> SnapshotAsync()
    {
        Task[] pending; lock (_pending) pending = [.. _pending];
        try { await Task.WhenAny(Task.WhenAll(pending), Task.Delay(2000)); } catch (Exception) { }
        lock (_entries) return Assign(WebFlowHar.Finish([.. _entries]));
    }

    /// <summary>Each request belongs to the last action that started before it (the first request before any action: the first action).</summary>
    private List<WebFlowEntry> Assign(List<WebFlowEntry> entries)
    {
        WebFlowAction[] actions; lock (_actions) actions = [.. _actions];
        if (actions.Length == 0) return entries;
        foreach (var e in entries) { var owner = actions.LastOrDefault(a => a.Started.AddMilliseconds(-50) <= e.Started); e.Action = (owner ?? actions[0]).Number; }
        return entries;
    }

    public async ValueTask DisposeAsync() { if (_browser is not null) await StopAsync(); }
}
