using System.Text.Json;
using System.Text.Json.Serialization;

namespace LoadTestingTool.Execution.WebFlow;

/// <summary>One of my changes to a recorded request: found again by method, path (no query) and which of the requests with that method and path it is.</summary>
public sealed class WebFlowChange
{
    public string Method { get; set; } = "GET";
    public string Path { get; set; } = string.Empty;
    /// <summary>1 = the first request with this method and path, 2 = the second …</summary>
    public int Nth { get; set; } = 1;
    /// <summary>The load users do not send it.</summary>
    public bool Off { get; set; }
    public string? Url { get; set; }
    public string? Body { get; set; }
    public string? ExpectText { get; set; }
    public int? ExpectStatus { get; set; }
    /// <summary>Values the request takes from its answer, by name: a new From and Pattern.</summary>
    public List<WebFlowExtract>? Takes { get; set; }

    [JsonIgnore] public bool IsEmpty => !Off && Url is null && Body is null && ExpectText is null && ExpectStatus is null && (Takes is null || Takes.Count == 0);
}

/// <summary>
/// My changes (made in View requests) are kept in the step settings, not in the recording: a new recording writes a new file, and the changes are put
/// on it again, matched by method and path, so they are not lost.
/// </summary>
public static class WebFlowChanges
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, WriteIndented = false };

    public static List<WebFlowChange> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<WebFlowChange>>(json, Options) ?? []; }
        catch (JsonException) { return []; }
    }

    public static string ToJson(IEnumerable<WebFlowChange> changes)
    {
        var kept = changes.Where(c => !c.IsEmpty).ToList();
        return kept.Count == 0 ? string.Empty : JsonSerializer.Serialize(kept, Options);
    }

    /// <summary>The path of a request without its query: what a change is matched by (the query holds numbers that change every recording).</summary>
    public static string PathOf(string url)
    {
        var text = url;
        var q = text.IndexOf('?');
        if (q >= 0) text = text[..q];
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri)) return uri.AbsolutePath;
        var scheme = text.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0) { var slash = text.IndexOf('/', scheme + 3); return slash < 0 ? "/" : text[slash..]; }
        return text;
    }

    /// <summary>Which of the requests with the same method and path each request is (1, 2 …), in order.</summary>
    public static List<(WebFlowRequest Request, string Path, int Nth)> Keys(IEnumerable<WebFlowRequest> requests)
    {
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var list = new List<(WebFlowRequest, string, int)>();
        foreach (var r in requests)
        {
            var path = PathOf(r.Url);
            var key = r.Method.ToUpperInvariant() + " " + path;
            seen[key] = seen.GetValueOrDefault(key) + 1;
            list.Add((r, path, seen[key]));
        }
        return list;
    }

    public static WebFlowChange? Find(IEnumerable<WebFlowChange> changes, string method, string path, int nth) =>
        changes.FirstOrDefault(c => c.Method.Equals(method, StringComparison.OrdinalIgnoreCase) && c.Path.Equals(path, StringComparison.OrdinalIgnoreCase) && c.Nth == nth);

    /// <summary>Puts my changes on the requests. Returns a line per change, and the changes whose request is no longer in the recording.</summary>
    public static (List<string> Applied, List<WebFlowChange> NotFound) Apply(WebFlowDefinition flow, string? json)
    {
        var applied = new List<string>();
        var changes = Parse(json);
        if (changes.Count == 0) return (applied, []);
        var keys = Keys(flow.Requests);
        var notFound = new List<WebFlowChange>();
        var off = new HashSet<WebFlowRequest>();
        foreach (var change in changes)
        {
            var hit = keys.FirstOrDefault(k => k.Request.Method.Equals(change.Method, StringComparison.OrdinalIgnoreCase) && k.Path.Equals(change.Path, StringComparison.OrdinalIgnoreCase) && k.Nth == change.Nth);
            if (hit.Request is null) { notFound.Add(change); continue; }
            var r = hit.Request;
            if (change.Off) { off.Add(r); applied.Add($"{r.Method} {change.Path} left out (my change)"); continue; }
            if (change.Url is not null) r.Url = change.Url;
            if (change.Body is not null) r.Body = change.Body;
            if (change.ExpectText is not null) r.ExpectText = change.ExpectText.Length == 0 ? null : change.ExpectText;
            if (change.ExpectStatus is { } status) r.ExpectStatus = status;
            foreach (var take in change.Takes ?? [])
            {
                var existing = r.Extract.FirstOrDefault(e => e.Name.Equals(take.Name, StringComparison.OrdinalIgnoreCase));
                if (existing is null) r.Extract.Add(new WebFlowExtract { Name = take.Name, From = take.From, Pattern = take.Pattern });
                else { existing.From = take.From; existing.Pattern = take.Pattern; }
            }
            applied.Add($"{r.Method} {change.Path} changed (my change)");
        }
        if (off.Count > 0) flow.Requests.RemoveAll(off.Contains);
        return (applied, notFound);
    }
}
