using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LoadTestingTool.Execution.WebFlow;

/// <summary>One request of a recording as the review panel shows it: the request, what came back, and why it is hidden (empty: shown).</summary>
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
    public DateTimeOffset Started { get; set; }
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
            var request = new WebFlowRequest { Method = (string?)req["method"] ?? "GET", Url = (string?)req["url"] ?? string.Empty };
            foreach (var h in req["headers"] as JsonArray ?? [])
            {
                var name = (string?)h?["name"] ?? string.Empty;
                if (name.Length == 0 || name.StartsWith(':') || name.StartsWith("sec-", StringComparison.OrdinalIgnoreCase) || DropHeaders.Contains(name)) continue;
                request.Headers[name] = (string?)h?["value"] ?? string.Empty;
            }
            if (request.Headers.TryGetValue("Authorization", out var auth) && Regex.IsMatch(auth, @"^\s*(Negotiate|NTLM)\b", RegexOptions.IgnoreCase)) request.Headers.Remove("Authorization");
            var post = req["postData"];
            if (post is not null)
            {
                var mime = ((string?)post["mimeType"] ?? string.Empty).ToLowerInvariant();
                var text = (string?)post["text"];
                if (text is null && post["params"] is JsonArray ps) text = string.Join("&", ps.Select(p => Uri.EscapeDataString((string?)p?["name"] ?? string.Empty) + "=" + Uri.EscapeDataString((string?)p?["value"] ?? string.Empty)));
                request.Body = text;
                request.BodyType = mime.Contains("json") ? "json" : mime.Contains("x-www-form-urlencoded") ? "form" : "raw";
                if (mime.Length > 0) request.Headers["Content-Type"] = (string?)post["mimeType"] ?? mime;
            }
            var entry = new WebFlowEntry { Request = request, Status = (int?)res?["status"] ?? 0, Ms = (long)Math.Max(0, (double?)item["time"] ?? 0), MimeType = ((string?)res?["content"]?["mimeType"] ?? string.Empty).ToLowerInvariant() };
            if (DateTimeOffset.TryParse((string?)item["startedDateTime"], out var when)) entry.Started = when;
            foreach (var h in res?["headers"] as JsonArray ?? []) entry.ResponseHeaders[(string?)h?["name"] ?? string.Empty] = (string?)h?["value"] ?? string.Empty;
            var content = res?["content"];
            var bodyText = (string?)content?["text"];
            if (bodyText is not null && (string?)content?["encoding"] == "base64") { try { bodyText = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(bodyText)); } catch (FormatException) { bodyText = null; } }
            entry.ResponseBody = bodyText ?? string.Empty;
            entry.Hidden = HiddenReason(entry);
            entry.Keep = entry.Hidden.Length == 0;
            entries.Add(entry);
        }
        entries.Sort((a, b) => a.Started.CompareTo(b.Started));
        var last = DateTimeOffset.MinValue;
        foreach (var e in entries.Where(e => e.Keep)) { if (last != DateTimeOffset.MinValue) e.Request.ThinkMs = (int)Math.Clamp((e.Started - last).TotalMilliseconds, 0, 60000); last = e.Started; }
        for (var i = 0; i < entries.Count; i++) entries[i].Request.Name = $"{i + 1} {entries[i].Request.Method} {PathOf(entries[i].Request.Url)}";
        return entries;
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
    public static List<string> Correlate(IReadOnlyList<WebFlowEntry> entries)
    {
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
                if (value.Length < 4 || value.Length > 600 || value.StartsWith("{{") || IsCommon(value)) continue;
                for (var j = i - 1; j >= 0; j--)
                {
                    var source = kept[j];
                    var at = source.ResponseBody.IndexOf(value, StringComparison.Ordinal);
                    if (at < 0 || source.ResponseBody.Length > 3_000_000) continue;
                    var take = Describe(source, value, at);
                    if (take is null) continue;
                    var name = Unique(Clean(param.Name.Length > 0 ? param.Name : "value"), used);
                    take.Name = name;
                    if (WebFlowStepExecutor.Take(take, source.ResponseBody, source.ResponseHeaders, source.Request.Url) != value) continue;   // the extraction must find just this value
                    source.Request.Extract.Add(take);
                    WebFlowParams.Replace(later.Request, param, "{{" + name + "}}");
                    report.Add($"{name}: taken from request {all.IndexOf(source) + 1}, used in request {all.IndexOf(later) + 1}");
                    break;
                }
            }
        }
        return report;
    }

    private static bool IsCommon(string value) => value is "true" or "false" or "null" or "undefined" or "application/json" || Regex.IsMatch(value, @"^(en|sv|nb|da|fi|de|fr)(-[A-Za-z]+)?$");

    private static WebFlowExtract? Describe(WebFlowEntry source, string value, int at)
    {
        if (source.MimeType.Contains("json") || source.ResponseBody.TrimStart().StartsWith('{') || source.ResponseBody.TrimStart().StartsWith('['))
        {
            try
            {
                var path = FindJsonPath(JsonNode.Parse(source.ResponseBody), value, string.Empty);
                if (path is not null) return new WebFlowExtract { From = "json", Pattern = path };
            }
            catch (JsonException) { /* not JSON after all: a pattern is made below */ }
        }
        var prefix = source.ResponseBody[Math.Max(0, at - 30)..at];
        var cut = prefix.LastIndexOfAny(['\n', '\r', '>']);
        if (cut >= 0 && cut < prefix.Length - 6) prefix = prefix[(cut + 1)..];
        if (prefix.Length < 3) return null;
        return new WebFlowExtract { From = "body", Pattern = Regex.Escape(prefix) + "([^\"'&<>\\s;,)]+)" };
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
    public static WebFlowDefinition ToFlow(IEnumerable<WebFlowEntry> entries) => new() { Requests = entries.Where(e => e.Keep).Select(e => e.Request).ToList() };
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
