using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace LoadTestingTool.Execution;

/// <summary>Every answer the page got while the step ran (all tabs): what <see cref="BrowserGlobals.ExpectResponse"/> and <see cref="BrowserGlobals.TakeFromResponse"/> look at.</summary>
public sealed class NetworkLog
{
    public sealed record Entry(string Method, string Url, int Status, IResponse Response);
    private readonly List<Entry> _entries = [];
    private readonly HashSet<IPage> _watched = [];

    public void Attach(IBrowserContext context)
    {
        foreach (var page in context.Pages) Watch(page);
        context.Page += (_, page) => Watch(page);
    }

    private void Watch(IPage page)
    {
        lock (_watched) if (!_watched.Add(page)) return;
        page.Response += (_, response) => { lock (_entries) if (_entries.Count < 5000) _entries.Add(new Entry(response.Request.Method, response.Url, response.Status, response)); };
    }

    public int Count { get { lock (_entries) return _entries.Count; } }

    /// <summary>The newest answer at or after <paramref name="from"/> whose address holds <paramref name="urlPart"/> (and of that method), or null.</summary>
    public Entry? Latest(string urlPart, string method, int from = 0)
    {
        lock (_entries)
            for (var i = _entries.Count - 1; i >= from; i--)
                if (Matches(_entries[i], urlPart, method)) return _entries[i];
        return null;
    }

    public static bool Matches(Entry e, string urlPart, string method)
        => e.Url.Contains(urlPart, StringComparison.OrdinalIgnoreCase) && (string.IsNullOrWhiteSpace(method) || e.Method.Equals(method.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>Browser script functions that look behind the page: its API calls, its speed, its accessibility, and one-time codes for signing in.</summary>
public sealed partial class BrowserGlobals
{
    /// <summary>The answers the page got while the step ran (the step fills it).</summary>
    public NetworkLog Network { get; init; } = new();

    /// <summary>
    /// Check: the page called an address holding <paramref name="urlPart"/> (and of <paramref name="method"/> when given) and got <paramref name="status"/>
    /// (0: any status below 400). With <paramref name="action"/> the call must come while or after the action runs ("the click on Save sends POST /orders").
    /// A PASS or FAIL row; returns the answer's body (empty when there is none or no call came).
    /// </summary>
    public async Task<string> ExpectResponse(string urlPart, int status = 0, string method = "", Func<Task>? action = null, int timeoutMs = 10000)
    {
        var name = $"API {(method.Length > 0 ? method.ToUpperInvariant() + " " : string.Empty)}{urlPart} answers {(status > 0 ? status.ToString() : "below 400")}";
        var from = action is null ? 0 : Network.Count;
        if (action is not null) await action();
        var entry = await WaitForAsync(urlPart, method, from, timeoutMs);
        if (entry is null) { Checks.Add(new StepCheck(name, false, status > 0 ? status.ToString() : "a call", "no such call", $"The page did not call {urlPart}")); return string.Empty; }
        var ok = status > 0 ? entry.Status == status : entry.Status < 400;
        Checks.Add(new StepCheck(name, ok, status > 0 ? status.ToString() : "below 400", $"{entry.Status} {entry.Method} {entry.Url}", ok ? string.Empty : $"{entry.Method} {entry.Url} answered {entry.Status}"));
        try { return await entry.Response.TextAsync(); } catch (PlaywrightException) { return string.Empty; }
    }

    /// <summary>
    /// Takes a value out of the newest JSON answer of an address holding <paramref name="urlPart"/> (path such as <c>data.items[0].id</c>) and reports it
    /// under <paramref name="name"/> (<c>Step.name</c> in later steps and response columns). Waits up to <paramref name="timeoutMs"/> for the call.
    /// </summary>
    public async Task<string?> TakeFromResponse(string name, string urlPart, string path, string method = "", int timeoutMs = 10000)
    {
        var entry = await WaitForAsync(urlPart, method, 0, timeoutMs);
        string? value = null;
        if (entry is not null)
            try { value = WebFlow.WebFlowStepExecutor.JsonPath(JsonNode.Parse(await entry.Response.TextAsync()), path.Trim().TrimStart('$').TrimStart('.')); }
            catch (Exception ex) when (ex is JsonException or PlaywrightException) { }
        if (value is null) Checks.Add(new StepCheck($"Take {name} from {urlPart}", false, path, entry is null ? "no such call" : "not in the answer", $"No value at {path} in the answer of {urlPart}"));
        await Capture(name, value);
        return value;
    }

    private async Task<NetworkLog.Entry?> WaitForAsync(string urlPart, string method, int from, int timeoutMs)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            if (Network.Latest(urlPart, method, from) is { } found) return found;
            if (watch.ElapsedMilliseconds >= timeoutMs) return null;
            await Task.Delay(100, Cancel);
        }
    }

    /// <summary>
    /// From now on, calls to an address holding <paramref name="urlPart"/> get this answer instead of reaching the server: to see how the page shows an
    /// error (500), an empty list, a slow answer (<paramref name="delayMs"/>). For a whole fake service use the mock server.
    /// </summary>
    public async Task FakeResponse(string urlPart, int status = 200, string body = "", string contentType = "application/json", int delayMs = 0)
        => await context.RouteAsync(url => url.Contains(urlPart, StringComparison.OrdinalIgnoreCase), async route =>
        {
            if (delayMs > 0) await Task.Delay(delayMs);
            await route.FulfillAsync(new RouteFulfillOptions { Status = status, Body = body, ContentType = contentType });
        });

    /// <summary>From now on, calls to an address holding <paramref name="urlPart"/> get no answer (as when the network is down).</summary>
    public async Task FakeNoAnswer(string urlPart)
        => await context.RouteAsync(url => url.Contains(urlPart, StringComparison.OrdinalIgnoreCase), route => route.AbortAsync("failed"));

    // ------------------------------------------------------------------ speed
    private const string SpeedJs = """
        async () => {
          const nav = performance.getEntriesByType('navigation')[0];
          const watch = type => new Promise(done => {
            let found = [];
            try { new PerformanceObserver(list => { found = found.concat(list.getEntries()); }).observe({ type, buffered: true }); } catch (e) { }
            setTimeout(() => done(found), 250);
          });
          const lcp = await watch('largest-contentful-paint');
          const shifts = await watch('layout-shift');
          const paint = performance.getEntriesByName('first-contentful-paint')[0];
          return {
            ttfb: nav ? Math.round(nav.responseStart) : 0,
            fcp: paint ? Math.round(paint.startTime) : 0,
            dom: nav ? Math.round(nav.domContentLoadedEventEnd) : 0,
            load: nav ? Math.round(nav.loadEventEnd) : 0,
            lcp: lcp.length ? Math.round(lcp[lcp.length - 1].startTime) : 0,
            cls: Math.round(shifts.filter(s => !s.hadRecentInput).reduce((a, s) => a + s.value, 0) * 1000) / 1000
          };
        }
        """;

    /// <summary>
    /// How fast the page in view loaded, measured by the browser: first byte, first paint, page ready, page loaded, largest paint (the main content shows)
    /// and layout shift (how much the page jumps). Each is reported as <c>name.ttfbMs</c>, <c>name.fcpMs</c>, <c>name.domMs</c>, <c>name.loadMs</c>,
    /// <c>name.lcpMs</c> and <c>name.cls</c>; a limit above 0 makes it a PASS/FAIL row.
    /// </summary>
    public async Task<Dictionary<string, double>> PageSpeed(string name = "page", int maxLoadMs = 0, int maxLcpMs = 0, double maxCls = 0, IPage? tab = null)
    {
        var target = tab ?? page;
        var raw = await target.EvaluateAsync<JsonElement>(SpeedJs);
        var values = new Dictionary<string, double>
        {
            [name + ".ttfbMs"] = raw.GetProperty("ttfb").GetDouble(), [name + ".fcpMs"] = raw.GetProperty("fcp").GetDouble(), [name + ".domMs"] = raw.GetProperty("dom").GetDouble(),
            [name + ".loadMs"] = raw.GetProperty("load").GetDouble(), [name + ".lcpMs"] = raw.GetProperty("lcp").GetDouble(), [name + ".cls"] = raw.GetProperty("cls").GetDouble(),
        };
        foreach (var (key, value) in values) Captured[key] = value;
        void Limit(string what, double value, double limit, string unit)
        {
            if (limit <= 0) return;
            Checks.Add(new StepCheck($"{name}: {what} within {limit}{unit}", value <= limit, $"≤ {limit}{unit}", $"{value}{unit}", value <= limit ? string.Empty : $"{what} took {value}{unit}, the limit is {limit}{unit}"));
        }
        Limit("page loaded", values[name + ".loadMs"], maxLoadMs, " ms");
        Limit("main content shown (LCP)", values[name + ".lcpMs"], maxLcpMs, " ms");
        Limit("layout shift (CLS)", values[name + ".cls"], maxCls, string.Empty);
        return values;
    }

    // ------------------------------------------------------------------ accessibility
    private static readonly Lazy<string> AxeScript = new(() =>
    {
        using var stream = typeof(BrowserGlobals).Assembly.GetManifestResourceStream("axe.min.js") ?? throw new InvalidOperationException("axe.min.js is missing from the program.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    private static readonly string[] Impacts = ["minor", "moderate", "serious", "critical"];

    /// <summary>
    /// Checks the page (or the part <paramref name="within"/>, a CSS selector) for accessibility problems with axe-core, by the WCAG 2.1 A and AA rules:
    /// missing labels and alternative texts, too little contrast, headings out of order … Every problem at <paramref name="level"/> or worse
    /// (minor, moderate, serious, critical) is a FAIL row with how many elements have it and the first of them; none is one PASS row.
    /// <paramref name="skip"/>: rule ids to leave out ("color-contrast").
    /// </summary>
    public async Task<int> CheckAccessibility(string name = "page", string level = "serious", string within = "", params string[] skip)
    {
        if (!await page.EvaluateAsync<bool>("() => typeof window.axe !== 'undefined'")) await page.AddScriptTagAsync(new PageAddScriptTagOptions { Content = AxeScript.Value });
        var found = await page.EvaluateAsync<JsonElement>("""
            async ([within, skip]) => {
              const root = within ? document.querySelector(within) : document;
              const rules = {}; for (const id of skip) rules[id] = { enabled: false };
              const r = await axe.run(root || document, { runOnly: { type: 'tag', values: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'] }, rules });
              return r.violations.map(v => ({ id: v.id, impact: v.impact || 'minor', help: v.help, nodes: v.nodes.length, first: (v.nodes[0] && v.nodes[0].target || []).join(' ') }));
            }
            """, new object[] { within, skip });
        var floor = Math.Max(0, Array.IndexOf(Impacts, level.Trim().ToLowerInvariant()));
        var count = 0;
        foreach (var v in found.EnumerateArray())
        {
            var impact = v.GetProperty("impact").GetString() ?? "minor";
            if (Array.IndexOf(Impacts, impact) < floor) continue;
            count++;
            Checks.Add(new StepCheck($"{name}: accessibility · {v.GetProperty("id").GetString()} ({impact})", false, "no problem", $"{v.GetProperty("nodes").GetInt32()} element(s), first {v.GetProperty("first").GetString()}", v.GetProperty("help").GetString() ?? string.Empty));
        }
        if (count == 0) Checks.Add(new StepCheck($"{name}: accessibility ({level} or worse)", true, string.Empty, "no problems", string.Empty));
        Captured[name + ".accessibilityProblems"] = count;
        return count;
    }

    // ------------------------------------------------------------------ one-time codes
    /// <summary>
    /// The code an authenticator app shows now for <paramref name="secret"/> (the base32 text behind the QR code of a test account; keep it in a
    /// <c>${NAME}</c> setting, not in the script). RFC 6238: 6 digits, a new one every 30 seconds.
    /// </summary>
    public static string Totp(string secret, int digits = 6, int periodSeconds = 30, DateTimeOffset? at = null)
    {
        var key = Base32(secret);
        var counter = (at ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds() / periodSeconds;
        var message = BitConverter.GetBytes(counter);
        if (BitConverter.IsLittleEndian) Array.Reverse(message);
        var hash = HMACSHA1.HashData(key, message);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % (int)Math.Pow(10, digits)).ToString().PadLeft(digits, '0');
    }

    private static byte[] Base32(string text)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var clean = text.Replace(" ", string.Empty).Replace("-", string.Empty).TrimEnd('=').ToUpperInvariant();
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in clean)
        {
            var value = alphabet.IndexOf(c);
            if (value < 0) throw new FormatException($"'{c}' is not base32: an authenticator secret has only the letters A–Z and the digits 2–7.");
            buffer = (buffer << 5) | value; bits += 5;
            if (bits >= 8) { bytes.Add((byte)(buffer >> (bits - 8))); bits -= 8; }
        }
        return [.. bytes];
    }

    /// <summary>When the step started: a code from a mail is only taken from a mail that came after it.</summary>
    public DateTimeOffset Started { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Waits for a mail in a test mailbox (IMAP, port 993 with SSL) that came after the step started, from <paramref name="from"/> and with
    /// <paramref name="subject"/> in its subject when given, and returns the first text in it that matches <paramref name="pattern"/> (default: 6 digits).
    /// Put the password in a <c>${NAME}</c> setting. Fails after <paramref name="waitSeconds"/>.
    /// </summary>
    public async Task<string> CodeFromMail(string host, string user, string password, string pattern = @"\b\d{6}\b", string from = "", string subject = "", int waitSeconds = 60, int port = 993)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(waitSeconds);
        using var client = new MailKit.Net.Imap.ImapClient();
        await client.ConnectAsync(host, port, MailKit.Security.SecureSocketOptions.Auto, Cancel);
        await client.AuthenticateAsync(user, password, Cancel);
        var inbox = client.Inbox;
        await inbox.OpenAsync(MailKit.FolderAccess.ReadOnly, Cancel);
        while (true)
        {
            MailKit.Search.SearchQuery query = MailKit.Search.SearchQuery.DeliveredAfter(Started.UtcDateTime.Date.AddDays(-1));
            if (from.Length > 0) query = query.And(MailKit.Search.SearchQuery.FromContains(from));
            if (subject.Length > 0) query = query.And(MailKit.Search.SearchQuery.SubjectContains(subject));
            foreach (var id in (await inbox.SearchAsync(query, Cancel)).Reverse())
            {
                var message = await inbox.GetMessageAsync(id, Cancel);
                if (message.Date < Started.AddSeconds(-30)) continue;   // an older mail (a code of an earlier run)
                if (FindCode(message.TextBody ?? message.HtmlBody ?? string.Empty, pattern) is { } code) { await client.DisconnectAsync(true, Cancel); return code; }
            }
            if (DateTimeOffset.UtcNow >= deadline) break;
            await Task.Delay(3000, Cancel);
            await inbox.CheckAsync(Cancel);
        }
        await client.DisconnectAsync(true, Cancel);
        throw new TimeoutException($"No mail with a code ({pattern}) came to {user} within {waitSeconds} s.");
    }

    /// <summary>
    /// The same from a Mailpit or MailHog test mail server (its web address, such as http://mail.test:8025): the newest mail to <paramref name="to"/>
    /// that came after the step started.
    /// </summary>
    public async Task<string> CodeFromTestMail(string serverUrl, string to, string pattern = @"\b\d{6}\b", int waitSeconds = 60)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        var root = serverUrl.TrimEnd('/');
        var deadline = DateTimeOffset.UtcNow.AddSeconds(waitSeconds);
        while (true)
        {
            // Mailpit: /api/v1/search; MailHog: /api/v2/search
            try
            {
                var mailpit = JsonNode.Parse(await http.GetStringAsync($"{root}/api/v1/search?query={Uri.EscapeDataString("to:" + to)}", Cancel));
                foreach (var m in mailpit?["messages"]?.AsArray() ?? [])
                {
                    if (DateTimeOffset.TryParse(m?["Created"]?.ToString(), out var created) && created < Started.AddSeconds(-30)) continue;
                    var full = JsonNode.Parse(await http.GetStringAsync($"{root}/api/v1/message/{m?["ID"]}", Cancel));
                    if (FindCode(full?["Text"]?.ToString() ?? full?["HTML"]?.ToString() ?? string.Empty, pattern) is { } code) return code;
                }
            }
            catch (HttpRequestException)
            {
                var mailhog = JsonNode.Parse(await http.GetStringAsync($"{root}/api/v2/search?kind=to&query={Uri.EscapeDataString(to)}", Cancel));
                foreach (var m in mailhog?["items"]?.AsArray() ?? [])
                {
                    if (DateTimeOffset.TryParse(m?["Created"]?.ToString(), out var created) && created < Started.AddSeconds(-30)) continue;
                    if (FindCode(m?["Content"]?["Body"]?.ToString() ?? string.Empty, pattern) is { } code) return code;
                }
            }
            if (DateTimeOffset.UtcNow >= deadline) throw new TimeoutException($"No mail with a code ({pattern}) came to {to} within {waitSeconds} s.");
            await Task.Delay(2000, Cancel);
        }
    }

    /// <summary>The first text of a mail body (HTML tags left out) that matches the pattern; the first group when the pattern has one.</summary>
    public static string? FindCode(string body, string pattern)
    {
        var text = Regex.Replace(Regex.Replace(body ?? string.Empty, "<[^>]+>", " "), @"&nbsp;|\s+", " ");
        var m = Regex.Match(text, pattern);
        return !m.Success ? null : m.Groups.Count > 1 && m.Groups[1].Success ? m.Groups[1].Value : m.Value;
    }
}
