using System.Text.RegularExpressions;

namespace LoadTestingTool.Execution.WebFlow;

/// <summary>
/// "Record twice and compare": the same flow recorded two times. A value that is different in the two recordings (a token, an id, a time) is dynamic,
/// and a replay that sends the recorded one fails. Such a value is taken out of an earlier answer when it is in one (as Find values does), made fresh
/// when it is a kind the replay can make itself (<c>{{$guid}}</c>, <c>{{$timestamp}}</c>, <c>{{$now}}</c> …), and otherwise listed for a person to
/// decide. A page title that differs (it holds the user's name) is not used as the replay's check. Values that stayed the same are left as recorded.
/// </summary>
public static class WebFlowCompare
{
    public sealed record Difference(int Request, string Where, string Name, string First, string Second, string Fix);

    /// <summary>The address with the parts that change (numbers, ids, the query) left out, so the same request of both recordings is found.</summary>
    public static string Shape(WebFlowRequest r)
    {
        try
        {
            var uri = new Uri(r.Url);
            var path = Regex.Replace(uri.AbsolutePath, @"(?<=/)(\d+|[0-9a-fA-F]{8}-[0-9a-fA-F-]{27}|[0-9a-fA-F]{16,})(?=/|$)", "*");
            return $"{r.Method.ToUpperInvariant()} {uri.Host}{path}";
        }
        catch (UriFormatException) { return $"{r.Method} {r.Url}"; }
    }

    /// <summary>Pairs every kept request of the first recording with the same request of the second (in order; a request only one of them has is left unpaired).</summary>
    public static List<(int First, int Second)> Pair(IReadOnlyList<WebFlowEntry> first, IReadOnlyList<WebFlowEntry> second)
    {
        var pairs = new List<(int, int)>();
        var from = 0;
        for (var i = 0; i < first.Count; i++)
        {
            if (!first[i].Keep) continue;
            var shape = Shape(first[i].Request);
            for (var j = from; j < second.Count; j++)
            {
                if (!second[j].Keep || Shape(second[j].Request) != shape) continue;
                pairs.Add((i, j)); from = j + 1; break;
            }
        }
        return pairs;
    }

    private static readonly HashSet<string> VolatileHeaders = new(StringComparer.OrdinalIgnoreCase) { "x-csrf-token", "x-xsrf-token", "x-requested-with", "authorization", "x-request-id", "request-id", "traceparent", "x-correlation-id" };

    /// <summary>The values that differ between the two recordings, request by request (query, form, JSON, path numbers and the headers that carry tokens).</summary>
    public static List<Difference> Differences(IReadOnlyList<WebFlowEntry> first, IReadOnlyList<WebFlowEntry> second)
    {
        var list = new List<Difference>();
        foreach (var (i, j) in Pair(first, second))
        {
            var a = WebFlowParams.List(first[i].Request);
            var b = WebFlowParams.List(second[j].Request);
            foreach (var group in a.GroupBy(p => (p.Location, p.Name)))
            {
                var mine = group.ToList();
                var theirs = b.Where(p => p.Location == group.Key.Location && p.Name == group.Key.Name).ToList();
                for (var k = 0; k < mine.Count && k < theirs.Count; k++)
                    if (mine[k].Value != theirs[k].Value && !mine[k].Value.StartsWith("{{", StringComparison.Ordinal))
                        list.Add(new Difference(i, mine[k].Location, mine[k].Name, mine[k].Value, theirs[k].Value, string.Empty));
            }
            foreach (var header in first[i].Request.Headers.Where(h => VolatileHeaders.Contains(h.Key)))
                if (second[j].Request.Headers.TryGetValue(header.Key, out var other) && other != header.Value && !header.Value.Contains("{{", StringComparison.Ordinal))
                    list.Add(new Difference(i, "header", header.Key, header.Value, other, string.Empty));
        }
        return list;
    }

    /// <summary>What the replay can make itself for a value that no answer explains: a GUID, a time in milliseconds or seconds, a date and time.</summary>
    public static string? Generated(string first, string second, DateTimeOffset recordedAt)
    {
        if (Regex.IsMatch(first, @"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$")) return "{{$guid}}";
        if (Regex.IsMatch(first, @"^\d{13}$") && long.TryParse(first, out var ms) && Math.Abs(ms - recordedAt.ToUnixTimeMilliseconds()) < TimeSpan.FromDays(3).TotalMilliseconds) return "{{$timestamp}}";
        if (Regex.IsMatch(first, @"^\d{10}$") && long.TryParse(first, out var s) && Math.Abs(s - recordedAt.ToUnixTimeSeconds()) < TimeSpan.FromDays(3).TotalSeconds) return "{{$unixtime}}";
        if (Regex.IsMatch(first, @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}")) return "{{$now}}";
        if (Regex.IsMatch(first, @"^\d{6}$") && Regex.IsMatch(second, @"^\d{6}$")) return "{{$random}}";
        return null;
    }

    /// <summary>
    /// Changes the first recording so it replays: every dynamic value is taken out of an earlier answer, made fresh, or listed. Page titles that differ
    /// stop being the replay's check. Returns one line per value for the review panel (and the differences with what was done).
    /// </summary>
    public static (List<string> Report, List<Difference> Differences) Apply(List<WebFlowEntry> first, IReadOnlyList<WebFlowEntry> second)
    {
        var report = new List<string>();
        var differences = Differences(first, second);
        var done = new List<Difference>();
        // values that are in an earlier answer: Find values makes the earlier request take them out (it only does that for values that are there)
        var correlated = WebFlowHar.Correlate(first);
        foreach (var d in differences)
        {
            var request = first[d.Request].Request;
            var still = d.Where == "header" ? request.Headers.TryGetValue(d.Name, out var h) && h == d.First : WebFlowParams.List(request).Any(p => p.Location == d.Where && p.Name == d.Name && p.Value == d.First);
            if (!still) { done.Add(d with { Fix = "taken from an earlier answer" }); continue; }
            var made = Generated(d.First, d.Second, first[d.Request].Started == default ? DateTimeOffset.Now : first[d.Request].Started);
            if (made is not null)
            {
                if (d.Where == "header") request.Headers[d.Name] = request.Headers[d.Name].Replace(d.First, made, StringComparison.Ordinal);
                else WebFlowParams.Replace(request, new WebFlowParam(d.Where, d.Name, d.First), made);
                done.Add(d with { Fix = "made fresh: " + made });
                report.Add($"{d.Name} (request {d.Request + 1}): made fresh at every run as {made}");
                continue;
            }
            done.Add(d with { Fix = "needs a value" });
            report.Add($"{d.Name} (request {d.Request + 1}) changes ({Short(d.First)} / {Short(d.Second)}) and no answer gives it: the page's scripts make it. Give it a request column, or ask the developers how it is made.");
        }
        report.InsertRange(0, correlated.Select(c => c + " (it differs between the recordings)"));
        // the page's title is the replay's check; a title that differs between the recordings (it holds a name or a number) cannot be one
        foreach (var (i, j) in Pair(first, second))
        {
            var t1 = WebFlowHar.TitleOf(first[i].ResponseBody);
            var t2 = WebFlowHar.TitleOf(second[j].ResponseBody);
            if (t1 is not null && t2 is not null && t1 != t2) { first[i].Request.ExpectText = string.Empty; report.Add($"request {i + 1}: the page title differs (\"{Short(t1)}\" / \"{Short(t2)}\"), so it is not checked"); }
        }
        var unpaired = first.Count(e => e.Keep) - Pair(first, second).Count;
        if (unpaired > 0) report.Add($"{unpaired} request(s) of the first recording are not in the second one (the site did something else, or it is optional).");
        if (report.Count == 0) report.Add("The two recordings send the same values: nothing changes between runs.");
        return (report, done);
    }

    private static string Short(string value) => value.Length > 24 ? value[..21] + "…" : value;
}
