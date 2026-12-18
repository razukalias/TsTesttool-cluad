using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LoadTestingTool.Execution.WebFlow;

/// <summary>One request of a recording as the review panel shows it: the request, what came back, and why it is hidden (empty: shown).</summary>
/// <summary>Something the person did in the recorded browser: the requests it caused are listed under it, and the page as it looked afterwards can be saved.</summary>
public sealed class WebFlowAction
{
    public int Number { get; set; }
    public string Name { get; set; } = string.Empty;
    public DateTimeOffset Started { get; set; }
    /// <summary>The address of the page when the action had settled.</summary>
    public string PageUrl { get; set; } = string.Empty;
    /// <summary>The page as it looked once the action had settled (empty when it could not be read).</summary>
    public string Html { get; set; } = string.Empty;
    internal bool Captured { get; set; }
    internal IPageRef? Page { get; set; }

    /// <summary>A file name for the page: action-03-click-login.html</summary>
    public string FileName => $"action-{Number:00}-{System.Text.RegularExpressions.Regex.Replace(Name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-')}.html";

    /// <summary>The saved page: the recorded html with a base address (so its links, styles and pictures are found on the site) and a line saying where it came from.</summary>
    public string PageHtml()
    {
        var baseTag = PageUrl.Length > 0 && !Html.Contains("<base ", StringComparison.OrdinalIgnoreCase) ? $"<base href=\"{System.Net.WebUtility.HtmlEncode(PageUrl)}\">" : string.Empty;
        var note = $"<!-- action {Number}: {System.Net.WebUtility.HtmlEncode(Name)} — {PageUrl} -->";
        var head = System.Text.RegularExpressions.Regex.Match(Html, "<head[^>]*>", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return head.Success ? Html.Insert(head.Index + head.Length, baseTag) .Insert(0, note + "\n") : note + "\n" + baseTag + Html;
    }
}

/// <summary>Reads the html of a page (kept apart so the recorder window and the tests need no browser).</summary>
internal interface IPageRef { Task<(string Url, string Html)> ReadAsync(); }

public sealed class WebFlowEntry
{
    public WebFlowRequest Request { get; set; } = new();
    public int Status { get; set; }
    public long Ms { get; set; }
    public string MimeType { get; set; } = string.Empty;
    /// <summary>The answer's text (kept for finding values; never saved in the flow).</summary>
    public string ResponseBody { get; set; } = string.Empty;
    public Dictionary<string, string> ResponseHeaders { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Empty: a request the flow needs. Otherwise the reason it is hidden (picture, font, analytics, sign-in …).</summary>
    public string Hidden { get; set; } = string.Empty;
    public bool Keep { get; set; } = true;
    /// <summary>Values of this request that come from an earlier answer: recorded value → its name (the page this request gets may show them too).</summary>
    internal Dictionary<string, string> Linked { get; } = new(StringComparer.Ordinal);
    public DateTimeOffset Started { get; set; }
    /// <summary>The number (from 1) of the action of the person that caused this request (a click, a form sent, a page opened); 0: not known (a HAR file has no actions).</summary>
    public int Action { get; set; }
    /// <summary>The Cookie header the browser sent (not kept in the request: the session makes its own).</summary>
    public string RecordedCookie { get; set; } = string.Empty;
}

/// <summary>Reads a HAR recording (what a browser saw) into requests, hides the noise and finds the values that travel from one answer into a later request.</summary>
public static class WebFlowHar
{
    private static readonly string[] NoiseHosts = ["google-analytics.com", "googletagmanager.com", "doubleclick.net", "googlesyndication.com", "hotjar.com", "clarity.ms", "facebook.net", "facebook.com/tr", "segment.io", "mixpanel.com", "newrelic.com", "nr-data.net", "sentry.io", "datadoghq.com", "bat.bing.com", "fullstory.com", "optimizely.com", "adobedtm.com", "demdex.net", "omtrdc.net"];
    private static readonly string[] NoiseExtensions = [".png", ".jpg", ".jpeg", ".gif", ".svg", ".ico", ".webp", ".avif", ".bmp", ".woff", ".woff2", ".ttf", ".otf", ".eot", ".css", ".map", ".mp4", ".webm", ".mp3", ".wav"];
    private static readonly HashSet<string> DropHeaders = new(StringComparer.OrdinalIgnoreCase) { "host", "content-length", "cookie", "connection", "accept-encoding", "authorization-x", "upgrade-insecure-requests", "priority", "cache-control", "pragma", "if-none-match", "if-modified-since", "dnt" };

    public static List<WebFlowEntry> Parse(string harJson)
    {
        var entries = new List<WebFlowEntry>();
        var root = JsonNode.Parse(harJson)?["log"]?["entries"] as JsonArray ?? [];
        foreach (var item in root)
        {
            if (item is null) continue;
            var req = item["request"]; var res = item["response"];
            if (req is null) continue;
            var headers = new List<KeyValuePair<string, string>>();
            foreach (var h in req["headers"] as JsonArray ?? []) headers.Add(new((string?)h?["name"] ?? string.Empty, (string?)h?["value"] ?? string.Empty));
            var post = req["postData"];
            string? postText = null; var postMime = (string?)post?["mimeType"] ?? string.Empty;
            if (post is not null)
            {
                postText = (string?)post["text"];
                if (postText is null && post["params"] is JsonArray ps) postText = string.Join("&", ps.Select(p => Uri.EscapeDataString((string?)p?["name"] ?? string.Empty) + "=" + Uri.EscapeDataString((string?)p?["value"] ?? string.Empty)));
            }
            var content = res?["content"];
            var bodyText = (string?)content?["text"];
            if (bodyText is not null && (string?)content?["encoding"] == "base64") { try { bodyText = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(bodyText)); } catch (FormatException) { bodyText = null; } }
            var responseHeaders = new List<KeyValuePair<string, string>>();
            foreach (var h in res?["headers"] as JsonArray ?? []) responseHeaders.Add(new((string?)h?["name"] ?? string.Empty, (string?)h?["value"] ?? string.Empty));
            DateTimeOffset.TryParse((string?)item["startedDateTime"], out var when);
            var entry = FromParts((string?)req["method"] ?? "GET", (string?)req["url"] ?? string.Empty, headers, postText, postMime, (int?)res?["status"] ?? 0, responseHeaders, (string?)content?["mimeType"] ?? string.Empty, bodyText, (long)Math.Max(0, (double?)item["time"] ?? 0), when);
            entries.Add(entry);
        }
        return Finish(entries);
    }

    /// <summary>Puts the entries in the order they started, works out the pauses between the kept ones and names the requests.</summary>
    public static List<WebFlowEntry> Finish(List<WebFlowEntry> entries)
    {
        entries.Sort((a, b) => a.Started.CompareTo(b.Started));
        var last = DateTimeOffset.MinValue;
        foreach (var e in entries.Where(e => e.Keep)) { if (last != DateTimeOffset.MinValue) e.Request.ThinkMs = (int)Math.Clamp((e.Started - last).TotalMilliseconds, 0, 60000); last = e.Started; }
        for (var i = 0; i < entries.Count; i++) entries[i].Request.Name = $"{i + 1} {entries[i].Request.Method} {PathOf(entries[i].Request.Url)}";
        return entries;
    }

    /// <summary>One request and its answer as a browser reported them (headers as name/value pairs); the noise is marked hidden, the headers a replay must not send are left out.</summary>
    public static WebFlowEntry FromParts(string method, string url, IEnumerable<KeyValuePair<string, string>> headers, string? postText, string postMime, int status, IEnumerable<KeyValuePair<string, string>> responseHeaders, string mime, string? body, long ms, DateTimeOffset started, byte[]? postBytes = null)
    {
        var request = new WebFlowRequest { Method = method, Url = url };
        var cookie = string.Empty;
        foreach (var h in headers)
        {
            if (h.Key.Equals("cookie", StringComparison.OrdinalIgnoreCase)) cookie = h.Value;
            if (h.Key.Length == 0 || h.Key.StartsWith(':') || h.Key.StartsWith("sec-", StringComparison.OrdinalIgnoreCase) || DropHeaders.Contains(h.Key)) continue;
            request.Headers[h.Key] = h.Value;
        }
        if (request.Headers.TryGetValue("Authorization", out var auth) && Regex.IsMatch(auth, @"^\s*(Negotiate|NTLM)\b", RegexOptions.IgnoreCase)) request.Headers.Remove("Authorization");
        if (postText is null && postBytes is { Length: > 0 } && MultipartBody.IsMultipart(postMime))
            request.Parts = MultipartBody.Parse(postBytes, postMime);
        else if (postText is not null)
        {
            var low = postMime.ToLowerInvariant();
            request.Body = postText;
            request.BodyType = low.Contains("json") ? "json" : low.Contains("x-www-form-urlencoded") ? "form" : "raw";
            if (low.Length > 0) request.Headers["Content-Type"] = postMime;
        }
        var entry = new WebFlowEntry { Request = request, Status = status, Ms = ms, MimeType = mime.ToLowerInvariant(), ResponseBody = body ?? string.Empty, Started = started, RecordedCookie = cookie };
        foreach (var h in responseHeaders) entry.ResponseHeaders[h.Key] = h.Value;
        entry.Hidden = HiddenReason(entry);
        entry.Keep = entry.Hidden.Length == 0;
        return entry;
    }

    /// <summary>Gives each kept request that has no body but was a multipart upload in the browser its parts (the browser's own list of raw bodies, in order).</summary>
    public static void AttachUploads(List<WebFlowEntry> entries, IEnumerable<(string Method, string Url, string ContentType, byte[] Data)>? uploads)
    {
        var left = (uploads ?? []).ToList();
        foreach (var entry in entries.Where(e => e.Keep && e.Request.Method is not ("GET" or "HEAD")))
        {
            var at = left.FindIndex(u => u.Method.Equals(entry.Request.Method, StringComparison.OrdinalIgnoreCase) && u.Url == entry.Request.Url);
            if (at < 0) continue;
            entry.Request.Parts = MultipartBody.Parse(left[at].Data, left[at].ContentType);
            entry.Request.Body = null;   // the HAR's own text of it, with the binary parts damaged
            entry.Request.BodyType = "raw";
            entry.Request.Headers.Remove("Content-Type");
            left.RemoveAt(at);
        }
    }

    public static string PathOf(string url) { try { return new Uri(url).AbsolutePath; } catch (UriFormatException) { return url; } }

    /// <summary>Why a request is left out of the flow; empty when the flow needs it.</summary>
    public static string HiddenReason(WebFlowEntry e)
    {
        var url = e.Request.Url;
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return "not a web address";
        if (e.Request.Method == "OPTIONS") return "preflight";
        if (e.Status == 0) return "no answer";
        if (e.Status == 401 && e.Request.Body is null) return "Windows sign-in";
        if (e.Status == 407) return "proxy sign-in";
        string path; try { path = new Uri(url).AbsolutePath.ToLowerInvariant(); } catch (UriFormatException) { return "not a web address"; }
        if (NoiseHosts.Any(h => url.Contains(h, StringComparison.OrdinalIgnoreCase))) return "analytics";
        if (e.MimeType.StartsWith("image/") || e.MimeType.StartsWith("font/") || e.MimeType.Contains("font") || e.MimeType.StartsWith("audio/") || e.MimeType.StartsWith("video/")) return "picture, font or media";
        if (e.MimeType.Contains("css")) return "style sheet";
        if (NoiseExtensions.Any(path.EndsWith)) return "picture, font or style";
        if (e.MimeType.Contains("javascript") && e.Request.Method == "GET") return "script file";
        return string.Empty;
    }

    private static readonly Regex Word = new(@"^[\w\-\.:@ %+/=]+$");

    /// <summary>
    /// Finds values of a request (query, form fields, JSON fields, path numbers) that were in the answer of an earlier kept request, makes the earlier request take them out and the later one use <c>{{name}}</c>.
    /// Returns what it changed, one line each, for the review panel.
    /// </summary>
    /// <param name="ownValues">Values that are the user's own (the hybrid browser user's row: user name, owner …): never taken from a page, each user sends its own.</param>
    public static List<string> Correlate(IReadOnlyList<WebFlowEntry> entries, IEnumerable<string>? ownValues = null)
    {
        var own = new HashSet<string>(ownValues ?? [], StringComparer.Ordinal);
        var report = new List<string>();
        var all = entries.ToList();
        var kept = entries.Where(e => e.Keep).ToList();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < kept.Count; i++)
        {
            var later = kept[i];
            foreach (var param in WebFlowParams.List(later.Request))
            {
                var value = param.Value;
                var aspField = param.Name.StartsWith("__", StringComparison.Ordinal);   // ASP.NET WebForms: __VIEWSTATE, __EVENTVALIDATION … are long (several thousand characters) and must be taken from the page before
                // an id is often short (a case number 812): a field named …id may be 2 digits or more, other values 4 characters
                var idField = Regex.IsMatch(param.Name, "id$", RegexOptions.IgnoreCase) && Regex.IsMatch(value, @"^\d{2,}$");
                if (own.Contains(value)) continue;
                if ((value.Length < 4 && !idField) || value.Length > (aspField ? 400_000 : 600) || value.StartsWith("{{") || IsCommon(value)) continue;
                for (var j = i - 1; j >= 0; j--)
                {
                    var source = kept[j];
                    var at = source.ResponseBody.IndexOf(value, StringComparison.Ordinal);
                    // not in the page: a redirect after saving may name it (Location: case.asp?id=4711)
                    var take = at >= 0 && source.ResponseBody.Length <= 3_000_000 ? Describe(source, value, at) : null;
                    take ??= FromLocation(source, value);
                    if (take is null) continue;
                    var name = Unique(Clean(param.Name.Length > 0 ? param.Name : "value"), used);
                    take.Name = name;
                    take.Recorded = value.Length <= 2000 ? value : null;   // a huge value (a ViewState) is not kept twice; its pattern is reliable
                    if (WebFlowStepExecutor.Take(take, source.ResponseBody, source.ResponseHeaders, source.Request.Url) != value) continue;   // the extraction must find just this value
                    source.Request.Extract.Add(take);
                    WebFlowParams.Replace(later.Request, param, "{{" + name + "}}");
                    later.Linked[value] = name;
                    report.Add($"{name}: taken from request {all.IndexOf(source) + 1}, used in request {all.IndexOf(later) + 1}");
                    break;
                }
            }
        }
        return report;
    }

    private static bool IsCommon(string value) => value is "true" or "false" or "null" or "undefined" or "application/json" || Regex.IsMatch(value, @"^(en|sv|nb|da|fi|de|fr)(-[A-Za-z]+)?$");

    /// <summary>A pattern for <paramref name="value"/> in this answer (the same rules as when recording), or null.</summary>
    internal static WebFlowExtract? PatternFor(string body, string mime, string value)
    {
        var at = body.IndexOf(value, StringComparison.Ordinal);
        if (at < 0) return null;
        var entry = new WebFlowEntry { Request = new WebFlowRequest(), ResponseBody = body, MimeType = mime.ToLowerInvariant() };
        return Describe(entry, value, at);
    }

    private static WebFlowExtract? Describe(WebFlowEntry source, string value, int at)
    {
        bool Works(string pattern)
        {
            try { var m = Regex.Match(source.ResponseBody, pattern, RegexOptions.None, TimeSpan.FromSeconds(2)); return m.Success && m.Groups[1].Value == value; }
            catch (RegexMatchTimeoutException) { return false; }
        }
        if (source.MimeType.Contains("json") || source.ResponseBody.TrimStart().StartsWith('{') || source.ResponseBody.TrimStart().StartsWith('['))
        {
            try
            {
                var path = FindJsonPath(JsonNode.Parse(source.ResponseBody), value, string.Empty);
                if (path is not null) return new WebFlowExtract { From = "json", Pattern = path };
            }
            catch (JsonException) { /* not JSON after all: a pattern is made below */ }
        }
        // ASP.NET UpdatePanel answer: length|type|id|content| … : a hidden field is "|hiddenField|__VIEWSTATE|value|", and the length before it changes every time, so it must not be part of the pattern
        var around = source.ResponseBody[Math.Max(0, at - 120)..at];
        var delta = Regex.Match(around, @"\|hiddenField\|([^|]+)\|$");
        if (delta.Success) return new WebFlowExtract { From = "body", Pattern = @"\|hiddenField\|" + Regex.Escape(delta.Groups[1].Value) + @"\|([^|]*)\|" };
        const string ValuePart = "([^\"'&<>\\s;,)]+)";
        // a field in an address or a script (…&CASEREF=210428&DOCUMENTREF=890505): its own name is the pattern, so other users' values before it don't matter
        var field = Regex.Match(source.ResponseBody[Math.Max(0, at - 60)..at], @"[?&;""'\s(]([A-Za-z_][\w.\-]{1,40}[=:]\s*[""']?)$");
        if (field.Success && Works(@"[?&;""'\s(]" + Regex.Escape(field.Groups[1].Value) + ValuePart)) return new WebFlowExtract { From = "body", Pattern = @"[?&;""'\s(]" + Regex.Escape(field.Groups[1].Value) + ValuePart };
        var prefix = source.ResponseBody[Math.Max(0, at - 30)..at];
        var cut = prefix.LastIndexOfAny(['\n', '\r', '>']);
        if (cut >= 0 && cut < prefix.Length - 6) prefix = prefix[(cut + 1)..];
        if (prefix.Length >= 3)
        {
            // numbers in the text before it are often another user's (a case number): any number matches there
            var exact = Spaces(Regex.Escape(prefix));
            var loose = Regex.Replace(exact, @"\d+", @"\d+");
            return new WebFlowExtract { From = "body", Pattern = (loose != exact && Works(loose + ValuePart) ? loose : exact) + ValuePart };
        }
        // shown as text in a cell: <td id="caseNo">4711</td> or <th>Case</th><td>4711</td>: the tags before it make the pattern (spaces between them may differ)
        var before = source.ResponseBody[Math.Max(0, at - 80)..at];
        var tag = before.IndexOf('<');
        if (tag < 0 || !before.TrimEnd().EndsWith('>')) return null;
        var context = before[tag..].Trim();
        if (context.Length < 4) return null;
        var pattern = Spaces(Regex.Escape(context));
        return new WebFlowExtract { From = "body", Pattern = pattern + @"\s*([^\s<]+)" };
    }

    /// <summary>Spaces and line breaks in an escaped pattern match any spacing (another page may indent differently).</summary>
    private static string Spaces(string escaped) => Regex.Replace(escaped, @"(\\[ ntr]|\\\s|\s)+", @"\s*");

    /// <summary>The value in the address a redirect sends the browser on to (Location header), as <c>Location:pattern</c>.</summary>
    private static WebFlowExtract? FromLocation(WebFlowEntry source, string value)
    {
        if (!source.ResponseHeaders.TryGetValue("Location", out var location)) return null;
        var at = location.IndexOf(value, StringComparison.Ordinal);
        if (at < 0) { location = Uri.UnescapeDataString(location); at = location.IndexOf(value, StringComparison.Ordinal); if (at < 0) return null; }
        // the name before it (id=, /cases/): the part from the last ? & / or = sign
        var prefix = location[..at];
        var cut = prefix.LastIndexOfAny(['?', '&', '/']);
        var lead = cut >= 0 ? prefix[(cut + 1)..] : prefix;
        var pattern = lead.Length > 0 ? Regex.Escape(lead) + @"([^&#/?]+)" : (cut >= 0 ? Regex.Escape(prefix[Math.Max(0, cut - 20)..(cut + 1)]) + @"([^&#/?]+)" : null);
        return pattern is null ? null : new WebFlowExtract { From = "header", Pattern = "Location:" + pattern };
    }

    private static string? FindJsonPath(JsonNode? node, string value, string path)
    {
        switch (node)
        {
            case JsonValue v: return v.ToString() == value ? path : null;
            case JsonObject o:
                foreach (var pair in o) { if (FindJsonPath(pair.Value, value, path.Length == 0 ? pair.Key : path + "." + pair.Key) is { } found) return found; }
                return null;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++) if (FindJsonPath(a[i], value, path + $"[{i}]") is { } found) return found;
                return null;
        }
        return null;
    }

    public static string Clean(string name)
    {
        var text = Regex.Replace(name ?? string.Empty, @"[^\w]+", "_").Trim('_');
        return text.Length == 0 ? "value" : text;
    }

    private static string Unique(string name, HashSet<string> used)
    {
        var candidate = name;
        for (var n = 2; !used.Add(candidate); n++) candidate = $"{name}_{n}";
        return candidate;
    }

    /// <summary>The requests of the kept entries, ready to be saved as a flow.</summary>
    public static WebFlowDefinition ToFlow(IEnumerable<WebFlowEntry> entries, IReadOnlyList<WebFlowAction>? actions = null)
    {
        var all = entries.ToList();
        foreach (var e in all.Where(e => e.Keep))
        {
            // what the recording got: a failed replay is shown next to it; the page's title is what the replay must show too
            e.Request.RecordedStatus = e.Status;
            e.Request.RecordedUrl ??= e.Request.Url;
            // a page values are taken from is kept whole (the value may be looked for at the same place); others up to 20000 characters
            var keep = e.Request.Extract.Count > 0 ? 3_000_000 : 20000;
            if (e.ResponseBody.Length > 0) e.Request.RecordedBody = e.ResponseBody.Length > keep ? e.ResponseBody[..keep] : e.ResponseBody;
            if (e.Request.ExpectText is null && e.Status is >= 200 and < 300 && (e.MimeType.Contains("html") || e.ResponseBody.TrimStart().StartsWith("<!", StringComparison.Ordinal) || e.ResponseBody.Contains("<html", StringComparison.OrdinalIgnoreCase))
                && TitleOf(e.ResponseBody) is { Length: >= 3 and <= 80 } title)
                e.Request.ExpectText = title;
            // a page that shows a connected value (title "Case 4711" after case.asp?id=4711) expects each user's own value
            foreach (var (value, name) in all.Where(x => x.Keep && all.IndexOf(x) <= all.IndexOf(e)).SelectMany(x => x.Linked))
                if (!string.IsNullOrEmpty(e.Request.ExpectText))
                    e.Request.ExpectText = Regex.Replace(e.Request.ExpectText, $"(?<![A-Za-z0-9]){Regex.Escape(value)}(?![A-Za-z0-9])", "{{" + name + "}}");
            if (actions is not null && e.Action > 0 && actions.FirstOrDefault(a => a.Number == e.Action) is { } action) e.Request.Transaction = action.Name;
        }
        return new WebFlowDefinition { Requests = all.Where(e => e.Keep).Select(e => e.Request).ToList(), Cookies = ScriptCookies(all) };
    }

    /// <summary>The text of a page's &lt;title&gt;, decoded and on one line; null when there is none.</summary>
    public static string? TitleOf(string html)
    {
        var m = Regex.Match(html ?? string.Empty, @"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (!m.Success) return null;
        var text = Regex.Replace(System.Net.WebUtility.HtmlDecode(m.Groups[1].Value), @"\s+", " ").Trim();
        return text.Length == 0 ? null : text;
    }

    private static IEnumerable<string> SetCookieNames(WebFlowEntry e)
    {
        foreach (var pair in e.ResponseHeaders)
            if (pair.Key.Equals("set-cookie", StringComparison.OrdinalIgnoreCase))
                foreach (Match m in Regex.Matches(pair.Value, @"(?:^|[\n,]\s*)([A-Za-z0-9_.\-%]+)=")) yield return m.Groups[1].Value;
    }

    /// <summary>The cookies a kept request carried that no earlier answer set: the page's scripts made them, so a replay would never have them.</summary>
    public static Dictionary<string, string> ScriptCookies(IReadOnlyList<WebFlowEntry> entries)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries.OrderBy(x => x.Started))
        {
            if (e.Keep)
                foreach (var part in e.RecordedCookie.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    var eq = part.IndexOf('=');
                    if (eq <= 0) continue;
                    var name = part[..eq];
                    if (!set.Contains(name)) result[name] = part[(eq + 1)..];
                }
            foreach (var name in SetCookieNames(e)) set.Add(name);
        }
        return result;
    }

    /// <summary>Values of kept requests that look made up (long, letters and digits mixed) and that no earlier answer explains: the page's scripts probably computed them, so a replay cannot send the same.</summary>
    public static List<(int Index, WebFlowParam Param)> Unexplained(IReadOnlyList<WebFlowEntry> entries)
    {
        var list = new List<(int, WebFlowParam)>();
        for (var i = 0; i < entries.Count; i++)
        {
            if (!entries[i].Keep) continue;
            foreach (var p in WebFlowParams.List(entries[i].Request))
                if (p.Value.Length >= 12 && !p.Value.StartsWith("{{") && Regex.IsMatch(p.Value, @"^[A-Za-z0-9+/=_\-\.%]{12,}$") && Regex.IsMatch(p.Value, @"\d") && Regex.IsMatch(p.Value, @"[A-Za-z]") && !Regex.IsMatch(p.Value, @"^\d{4}-\d\d-\d\d"))
                    list.Add((i, p));
        }
        return list;
    }
}

/// <summary>The values a request carries (query, form fields, JSON fields, numbers in the path) that can be taken from an earlier answer or from a request column.</summary>
public sealed record WebFlowParam(string Location, string Name, string Value);

public static class WebFlowParams
{
    public static List<WebFlowParam> List(WebFlowRequest r)
    {
        var list = new List<WebFlowParam>();
        try
        {
            var uri = new Uri(r.Url);
            foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                if (eq > 0) list.Add(new WebFlowParam("query", Uri.UnescapeDataString(pair[..eq]), Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '))));
            }
            foreach (Match m in Regex.Matches(uri.AbsolutePath, @"(?<=/)(\d{3,}|[0-9a-fA-F]{8}-[0-9a-fA-F-]{27})(?=/|$)")) list.Add(new WebFlowParam("path", "id", m.Value));
        }
        catch (UriFormatException) { }
        if (r.Body is not null && r.BodyType == "form")
            foreach (var pair in r.Body.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                if (eq > 0) list.Add(new WebFlowParam("form", Uri.UnescapeDataString(pair[..eq].Replace('+', ' ')), Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '))));
            }
        if (r.Body is not null && r.BodyType == "json")
        {
            try { Walk(JsonNode.Parse(r.Body), string.Empty, list); } catch (JsonException) { }
        }
        return list;
    }

    private static void Walk(JsonNode? node, string path, List<WebFlowParam> list)
    {
        switch (node)
        {
            case JsonValue v when v.TryGetValue<string>(out var s): list.Add(new WebFlowParam("json", path.Split('.').Last().Trim('[', ']'), s)); break;
            case JsonValue v: list.Add(new WebFlowParam("json", path.Split('.').Last(), v.ToString())); break;
            case JsonObject o: foreach (var p in o) Walk(p.Value, path.Length == 0 ? p.Key : path + "." + p.Key, list); break;
            case JsonArray a: for (var i = 0; i < a.Count; i++) Walk(a[i], path + $"[{i}]", list); break;
        }
    }

    /// <summary>Writes <paramref name="replacement"/> (a <c>{{name}}</c>) in place of the parameter's value, in the place it was found.</summary>
    public static void Replace(WebFlowRequest r, WebFlowParam p, string replacement)
    {
        switch (p.Location)
        {
            case "query":
            case "path":
                {
                    var encoded = p.Location == "path" ? p.Value : Uri.EscapeDataString(p.Value);
                    var at = r.Url.IndexOf(encoded, StringComparison.Ordinal);
                    if (at < 0) at = r.Url.IndexOf(p.Value, StringComparison.Ordinal);
                    else { r.Url = r.Url[..at] + replacement + r.Url[(at + encoded.Length)..]; break; }
                    if (at >= 0) r.Url = r.Url[..at] + replacement + r.Url[(at + p.Value.Length)..];
                    break;
                }
            case "form" when r.Body is not null:
                r.Body = string.Join("&", r.Body.Split('&').Select(pair =>
                {
                    var eq = pair.IndexOf('=');
                    return eq > 0 && Uri.UnescapeDataString(pair[..eq].Replace('+', ' ')) == p.Name && Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' ')) == p.Value ? pair[..(eq + 1)] + replacement : pair;
                }));
                break;
            case "json" when r.Body is not null:
                {
                    var quoted = System.Text.Json.JsonSerializer.Serialize(p.Value);
                    var at = r.Body.IndexOf(quoted, StringComparison.Ordinal);
                    if (at >= 0) r.Body = r.Body[..at] + "\"" + replacement + "\"" + r.Body[(at + quoted.Length)..];
                    else { at = r.Body.IndexOf(p.Value, StringComparison.Ordinal); if (at >= 0) r.Body = r.Body[..at] + "\"" + replacement + "\"" + r.Body[(at + p.Value.Length)..]; }
                    break;
                }
        }
    }
}
