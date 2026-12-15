using System.Text.RegularExpressions;
using LoadTestingTool.Execution.WebFlow;

namespace LoadTestingTool.Execution;

/// <summary>
/// Requests of a hybrid recording that look like noise for the load users: nothing is taken from their answers and they are a style, script, picture or
/// font file, an empty page, or a keep-alive, polling or analytics call. Rules; the person decides (Use), and "Leave out these requests" applies it.
/// </summary>
public static class HybridNoiseFinder
{
    private static readonly Regex Static = new(@"\.(css|js|png|gif|jpe?g|ico|svg|woff2?|ttf|eot|map|bmp|webp)$", RegexOptions.IgnoreCase);
    private static readonly Regex Background = new(@"keep-?alive|heart-?beat|ping\b|poll|analytics|tracking|telemetry|collect\b|beacon|/log(ging)?\b", RegexOptions.IgnoreCase);
    private static readonly Regex Empty = new(@"empty|blank", RegexOptions.IgnoreCase);

    public static List<HybridNoise> Find(WebFlowDefinition flow, IEnumerable<string>? alreadyLeftOut = null)
    {
        var skip = (alreadyLeftOut ?? []).ToList();
        var found = new Dictionary<string, HybridNoise>(StringComparer.OrdinalIgnoreCase);
        foreach (var request in flow.Requests)
        {
            if (request.Extract.Count > 0 || !request.Method.Equals("GET", StringComparison.OrdinalIgnoreCase)) continue;
            var path = PathOf(request.Url);
            if (path.Length == 0 || skip.Any(p => Matches(p, path))) continue;
            var why = Static.IsMatch(path) ? "a style, script, picture or font file: the users' pages work without fetching it again"
                : Background.IsMatch(path) ? "a background call (keep-alive, polling, analytics): not part of the case flow"
                : Empty.IsMatch(Path.GetFileName(path)) ? "an empty page (a frame placeholder)"
                : null;
            if (why is null) continue;
            if (found.TryGetValue(path, out var known)) known.Count++;
            else found[path] = new HybridNoise { Path = path, Count = 1, Why = why };
        }
        return found.Values.OrderByDescending(n => n.Count).ToList();
    }

    /// <summary>Leaves out the GET requests whose path matches a line of <paramref name="patterns"/> ("*" for any text); never one a value is taken from, never a POST or other change. Returns how many.</summary>
    public static int LeaveOut(WebFlowDefinition flow, string patterns)
    {
        var lines = (patterns ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(l => !l.StartsWith('#')).ToList();
        if (lines.Count == 0) return 0;
        // only fetches (GET): a save, upload or other change is never left out, whatever the pattern
        return flow.Requests.RemoveAll(r => r.Extract.Count == 0 && r.Method.Equals("GET", StringComparison.OrdinalIgnoreCase) && lines.Any(p => Matches(p, PathOf(r.Url))));
    }

    public static bool Matches(string pattern, string path)
    {
        var regex = "^" + Regex.Escape(pattern.Trim()).Replace(@"\*", ".*") + "$";
        return Regex.IsMatch(path, regex, RegexOptions.IgnoreCase) || (pattern.StartsWith('*') && path.EndsWith(pattern.TrimStart('*'), StringComparison.OrdinalIgnoreCase));
    }

    internal static string PathOf(string url)
    {
        var withoutQuery = url.Split('?', '#')[0];
        return Uri.TryCreate(withoutQuery.Replace("{{", "x").Replace("}}", "x"), UriKind.Absolute, out var uri) ? uri.AbsolutePath : withoutQuery;
    }
}
