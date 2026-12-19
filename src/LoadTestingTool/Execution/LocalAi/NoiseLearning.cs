using System.Text.Json;
using System.Text.RegularExpressions;
using LoadTestingTool.Execution.WebFlow;

namespace LoadTestingTool.Execution.LocalAi;

/// <summary>One answer of the person to a noise suggestion: Use (left out) or Keep (not noise).</summary>
public sealed class NoiseChoice
{
    public string Path { get; set; } = string.Empty;
    public bool Used { get; set; }
    /// <summary>The rule's kind of the suggestion: static, background, empty or learned.</summary>
    public string Kind { get; set; } = string.Empty;
    public DateTime At { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Learns from Use and Keep on the noise suggestions of a hybrid recording, per instance (LocalAI/noise-choices.json):
/// <list type="bullet">
/// <item>a path you kept is not suggested again, and a kind of suggestion you kept three times and never used is no longer made;</item>
/// <item>a path you used teaches its shape (the same file with other numbers, e.g. <c>/asp/poll_17.asp</c> → <c>/asp/poll_*.asp</c>), and a word that is in
/// two or more paths you used (<c>refreshstatus</c>) marks other fetches with that word as noise, even when no rule knows them.</item>
/// </list>
/// Rules stay the floor: a request a value is taken from, and anything but a GET, is never suggested. Everything stays on this PC.
/// </summary>
public static class NoiseLearning
{
    public const string LearnedKind = "learned";
    private const int KeptToStop = 3;
    private static readonly Regex Words = new(@"[a-z]{4,}", RegexOptions.IgnoreCase);
    private static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
    { "aspx", "html", "page", "default", "index", "main", "form", "case", "cases", "view", "list", "show", "open", "save", "edit", "file", "files", "home", "start", "frame", "frames", "standard", "application" };

    public static string ChoicesPath(string workspaceRoot) => Path.Combine(workspaceRoot, "LocalAI", "noise-choices.json");

    public static List<NoiseChoice> Load(string workspaceRoot)
    {
        try
        {
            var file = ChoicesPath(workspaceRoot);
            return File.Exists(file) ? JsonSerializer.Deserialize<List<NoiseChoice>>(File.ReadAllText(file)) ?? [] : [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Notes Use (used) or Keep for each path; a later answer for the same path replaces the earlier one. Best effort.</summary>
    public static void Remember(string workspaceRoot, IEnumerable<HybridNoise> noise, bool used)
    {
        if (!LocalAiSettings.Current.LearnNoise) return;
        var choices = Load(workspaceRoot);
        foreach (var n in noise)
        {
            choices.RemoveAll(c => c.Path.Equals(n.Path, StringComparison.OrdinalIgnoreCase));
            choices.Add(new NoiseChoice { Path = n.Path, Used = used, Kind = KindOf(n.Why) });
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ChoicesPath(workspaceRoot))!);
            File.WriteAllText(ChoicesPath(workspaceRoot), JsonSerializer.Serialize(choices, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static void Forget(string workspaceRoot)
    {
        try { File.Delete(ChoicesPath(workspaceRoot)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The kind of a suggestion from the rule's reason (the reasons of <see cref="HybridNoiseFinder"/>).</summary>
    public static string KindOf(string why) =>
        why.StartsWith("a style", StringComparison.Ordinal) ? "static"
        : why.StartsWith("a background", StringComparison.Ordinal) ? "background"
        : why.StartsWith("an empty", StringComparison.Ordinal) ? "empty"
        : LearnedKind;

    /// <summary>The rules' suggestions with the person's choices applied: kept paths and stopped kinds removed, and fetches like the ones used added.</summary>
    public static List<HybridNoise> Apply(WebFlowDefinition flow, IReadOnlyList<HybridNoise> ruled, IReadOnlyList<NoiseChoice> choices, IEnumerable<string>? alreadyLeftOut = null)
    {
        if (choices.Count == 0) return ruled.ToList();
        var kept = choices.Where(c => !c.Used).Select(c => c.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stopped = choices.GroupBy(c => c.Kind).Where(g => g.Count(c => !c.Used) >= KeptToStop && !g.Any(c => c.Used)).Select(g => g.Key).ToHashSet();
        var result = ruled.Where(n => !kept.Contains(n.Path) && !stopped.Contains(KindOf(n.Why))).ToList();

        var used = choices.Where(c => c.Used).ToList();
        if (used.Count == 0) return result;
        var shapes = used.Select(c => (Regex: Shape(c.Path), c.Path)).ToList();
        var words = used.SelectMany(c => WordsOf(c.Path).Distinct(StringComparer.OrdinalIgnoreCase)).GroupBy(w => w, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() >= 2).Select(g => g.Key).ToList();
        var skip = (alreadyLeftOut ?? []).ToList();
        var known = result.Select(n => n.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var learned = new Dictionary<string, HybridNoise>(StringComparer.OrdinalIgnoreCase);
        foreach (var request in flow.Requests)
        {
            if (request.Extract.Count > 0 || !request.Method.Equals("GET", StringComparison.OrdinalIgnoreCase)) continue;
            var path = HybridNoiseFinder.PathOf(request.Url);
            if (path.Length == 0 || known.Contains(path) || kept.Contains(path) || skip.Any(p => HybridNoiseFinder.Matches(p, path))) continue;
            string? why = null;
            if (shapes.FirstOrDefault(s => s.Regex.IsMatch(path)) is { Path: { } like }) why = $"like {like}, which you left out before";
            else if (WordsOf(path).FirstOrDefault(w => words.Contains(w, StringComparer.OrdinalIgnoreCase)) is { } word) why = $"has \"{word}\" in it, like requests you left out before";
            if (why is null) continue;
            if (learned.TryGetValue(path, out var seen)) seen.Count++;
            else learned[path] = new HybridNoise { Path = path, Count = 1, Why = why };
        }
        return result.Concat(learned.Values.OrderByDescending(n => n.Count)).ToList();
    }

    /// <summary>The path with each run of digits as any number: /asp/poll_17.asp → ^/asp/poll_\d+\.asp$. A path without digits matches only itself.</summary>
    internal static Regex Shape(string path) => new("^" + Regex.Replace(Regex.Escape(path), @"\d+", @"\d+") + "$", RegexOptions.IgnoreCase);

    /// <summary>The words of the file name (not of the folders: a folder like /asp/ is shared by the real pages too), without common page words.</summary>
    internal static IEnumerable<string> WordsOf(string path) =>
        Words.Matches(Path.GetFileNameWithoutExtension(path)).Select(m => m.Value.ToLowerInvariant()).Where(w => !Common.Contains(w));
}
