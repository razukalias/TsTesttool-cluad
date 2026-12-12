using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace LoadTestingTool.Execution.WebFlow;

/// <summary>
/// A failed request next to what the recording got: status, address and the answer, line by line with the lines that differ marked, as one HTML file
/// (Logs/WebFlow). The overview offers "Open comparison".
/// </summary>
public static class WebFlowDiff
{
    public static string? Write(string workspaceRoot, string step, int number, WebFlowRequest recorded, int status, string url, string body)
    {
        if (recorded.RecordedStatus == 0 && recorded.RecordedBody is null) return null;   // a flow saved before the recordings were kept
        try
        {
            var folder = Path.Combine(workspaceRoot, "Logs", "WebFlow");
            Directory.CreateDirectory(folder);
            var safe = string.Concat(step.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
            var path = Path.Combine(folder, $"{safe}-request{number}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.html");
            File.WriteAllText(path, Html(recorded, status, url, body), Encoding.UTF8);
            return path;
        }
        catch (Exception) { return null; }
    }

    /// <summary>The lines of both answers paired by a longest common subsequence (at most 1500 lines each), the different ones marked.</summary>
    public static List<(string Left, string Right, bool Same)> Lines(string recorded, string replayed)
    {
        static string[] Split(string text) => Regex.Replace(text ?? string.Empty, @">\s*<", ">\n<").Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd()).Where(l => l.Trim().Length > 0).Take(1500).ToArray();
        var a = Split(recorded); var b = Split(replayed);
        var lcs = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
            for (var j = b.Length - 1; j >= 0; j--)
                lcs[i, j] = a[i].Trim() == b[j].Trim() ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
        var rows = new List<(string, string, bool)>();
        int x = 0, y = 0;
        while (x < a.Length || y < b.Length)
        {
            if (x < a.Length && y < b.Length && a[x].Trim() == b[y].Trim()) { rows.Add((a[x], b[y], true)); x++; y++; }
            else if (y < b.Length && (x >= a.Length || lcs[x, y + 1] >= lcs[x + 1, y])) { rows.Add((string.Empty, b[y], false)); y++; }
            else { rows.Add((a[x], string.Empty, false)); x++; }
        }
        return rows;
    }

    private static string Html(WebFlowRequest recorded, int status, string url, string body)
    {
        var e = (Func<string, string>)WebUtility.HtmlEncode;
        var html = new StringBuilder("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>Recorded and replayed</title><style>body{font:13px system-ui;margin:16px;background:#0f1722;color:#e3edf9}table{border-collapse:collapse;width:100%;table-layout:fixed}td,th{padding:2px 8px;vertical-align:top;font:12px Consolas,monospace;white-space:pre-wrap;word-break:break-all;border-bottom:1px solid #1d2b3c}th{font:600 13px system-ui;text-align:left}tr.d td{background:#3a1a22}tr.d td:empty{background:#1a2230}.h{margin:0 0 12px}.b{color:#8ea4bc}</style></head><body>");
        html.Append($"<h2 class=h>{e(recorded.Name)}</h2><p class=b>{e(recorded.Method)} {e(recorded.Url)}</p>");
        html.Append($"<table><tr><th>Recorded: {recorded.RecordedStatus} {e(recorded.RecordedUrl ?? recorded.Url)}</th><th>Replayed: {status} {e(url)}</th></tr>");
        var lines = Lines(recorded.RecordedBody ?? string.Empty, body);
        var shown = 0;
        foreach (var (left, right, same) in lines)
        {
            if (++shown > 3000) break;
            html.Append(same ? "<tr>" : "<tr class=d>").Append($"<td>{e(left)}</td><td>{e(right)}</td></tr>");
        }
        html.Append("</table>");
        if (recorded.RecordedBody is { Length: 20000 }) html.Append("<p class=b>The recorded answer was cut at 20000 characters.</p>");
        return html.Append("</body></html>").ToString();
    }
}

/// <summary>
/// The times of the transactions (the requests one action of the person caused, "Sign in") of all WebFlow steps of a run, for the averages and the
/// 95th percentile at the end, and the limits (SLA) they must keep.
/// </summary>
public static class TransactionLog
{
    private static readonly ConcurrentDictionary<string, ConcurrentBag<long>> Times = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, long> Limits = new(StringComparer.OrdinalIgnoreCase);

    public static void Add(string name, long ms, long limitMs)
    {
        Times.GetOrAdd(name, _ => []).Add(ms);
        if (limitMs > 0) Limits[name] = limitMs;
    }

    public static void Clear() { Times.Clear(); Limits.Clear(); }

    public sealed record Summary(string Name, int Count, long AverageMs, long P95Ms, long MaxMs, long LimitMs, int OverLimit);

    public static List<Summary> Summaries()
        => Times.Select(t =>
        {
            var sorted = t.Value.OrderBy(x => x).ToList();
            var limit = Limits.GetValueOrDefault(t.Key);
            return new Summary(t.Key, sorted.Count, (long)sorted.Average(), sorted[Math.Clamp((int)Math.Ceiling(sorted.Count * 0.95) - 1, 0, sorted.Count - 1)], sorted[^1], limit, limit > 0 ? sorted.Count(x => x > limit) : 0);
        }).OrderBy(s => s.Name).ToList();

    /// <summary>The limit for a transaction from the step's SLA lines ("Sign in &lt; 2000", "* 5000" for every other one); 0: none.</summary>
    public static long LimitFor(string transaction, string? slaLines)
    {
        long any = 0;
        foreach (var line in (slaLines ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var m = Regex.Match(line, @"^(.*?)\s*[<:=]?\s*(\d+)\s*(ms|s)?\s*$", RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            var ms = long.Parse(m.Groups[2].Value) * (m.Groups[3].Value.Equals("s", StringComparison.OrdinalIgnoreCase) ? 1000 : 1);
            var name = m.Groups[1].Value.Trim().Trim('"', '“', '”');
            if (name is "*" or "") { any = ms; continue; }
            if (transaction.Contains(name, StringComparison.OrdinalIgnoreCase)) return ms;
        }
        return any;
    }

    /// <summary>Writes the summary next to the run's other files (transactions_*.json) and returns the lines for the log.</summary>
    public static IReadOnlyList<string> Save(string folder, string stem)
    {
        var list = Summaries();
        if (list.Count == 0) return [];
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, $"transactions_{stem}.json"), System.Text.Json.JsonSerializer.Serialize(list, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception) { }
        return list.Select(s => $"TRANSACTION | {s.Name} | count={s.Count} | avg={s.AverageMs} ms | p95={s.P95Ms} ms | max={s.MaxMs} ms" + (s.LimitMs > 0 ? $" | limit={s.LimitMs} ms | over={s.OverLimit}" : string.Empty)).ToList();
    }
}

/// <summary>
/// The load profile's "requests per second": every HTTP request of the run (HTTP, WCF, GraphQL and WebFlow steps) waits for its turn, so together they
/// send no more than the target. 0: no limit. The limit is per runner (one testcase in one environment).
/// </summary>
public static class RequestPacer
{
    private static double _perSecond;
    private static long _nextTicks;
    private static readonly object Gate = new();

    public static double PerSecond { get => _perSecond; set { _perSecond = Math.Max(0, value); lock (Gate) _nextTicks = 0; } }

    public static async Task WaitAsync(CancellationToken cancel)
    {
        var rate = _perSecond;
        if (rate <= 0) return;
        long wait;
        lock (Gate)
        {
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            var step = (long)(System.Diagnostics.Stopwatch.Frequency / rate);
            if (_nextTicks < now) _nextTicks = now;
            wait = _nextTicks - now;
            _nextTicks += step;
        }
        if (wait > 0) await Task.Delay(TimeSpan.FromSeconds((double)wait / System.Diagnostics.Stopwatch.Frequency), cancel);
    }
}

/// <summary>The pictures, scripts and style files a page names, as a browser would fetch them after the page (addresses made absolute; data: and javascript: left out).</summary>
public static class PageResources
{
    public static List<string> Of(string html, string pageUrl)
    {
        var list = new List<string>();
        if (!Uri.TryCreate(pageUrl, UriKind.Absolute, out var baseUri)) return list;
        var baseTag = Regex.Match(html, @"<base\s[^>]*href\s*=\s*[""']([^""']+)", RegexOptions.IgnoreCase);
        if (baseTag.Success && Uri.TryCreate(baseUri, baseTag.Groups[1].Value, out var declared)) baseUri = declared;
        foreach (Match m in Regex.Matches(html, @"<(?:img|script|source)\b[^>]*?\ssrc\s*=\s*[""']([^""']+)[""']|<link\b(?=[^>]*rel\s*=\s*[""']?(?:stylesheet|preload|modulepreload))[^>]*?\shref\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase))
        {
            var raw = WebUtility.HtmlDecode(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Trim();
            if (raw.Length == 0 || raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) || raw.Contains("{{", StringComparison.Ordinal)) continue;
            if (Uri.TryCreate(baseUri, raw, out var absolute) && absolute.Scheme is "http" or "https" && !list.Contains(absolute.AbsoluteUri)) list.Add(absolute.AbsoluteUri);
        }
        return list;
    }

    /// <summary>Fetches the ones the session has not fetched yet, six at a time (as a browser does); returns how many, how many failed and how long it took.</summary>
    public static async Task<(int Fetched, List<string> Failed, long Ms)> FetchAsync(WebFlowSession session, IReadOnlyList<string> urls, CancellationToken cancel)
    {
        var todo = new List<string>();
        lock (session.Cached) foreach (var url in urls) if (session.Cached.Add(url)) todo.Add(url);
        var failed = new ConcurrentBag<string>();
        var clock = System.Diagnostics.Stopwatch.GetTimestamp();
        await Parallel.ForEachAsync(todo, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = cancel }, async (url, token) =>
        {
            try
            {
                await RequestPacer.WaitAsync(token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                using var response = await session.Client.GetAsync(url, HttpCompletionOption.ResponseContentRead, timeout.Token);
                if ((int)response.StatusCode >= 400) failed.Add($"{(int)response.StatusCode} {url}");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { failed.Add($"no answer {url}"); }
        });
        return (todo.Count, failed.ToList(), (long)System.Diagnostics.Stopwatch.GetElapsedTime(clock).TotalMilliseconds);
    }
}
