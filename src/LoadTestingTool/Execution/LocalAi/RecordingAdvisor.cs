using System.Text;
using System.Text.RegularExpressions;

namespace LoadTestingTool.Execution.LocalAi;

/// <summary>What a page showed: its address, title and visible text (of every frame).</summary>
public sealed record RecordedPage(string Url, string Title, string Text);

/// <summary>A check the recorder suggests after a recording: the action to add, why, and whether the local AI chose it.</summary>
public sealed record CheckSuggestion(RecordedAction Action, string Text, string Why, bool ByModel = false);

/// <summary>A locator the recorder suggests replacing: the action's number, why it is weak, and the sturdier way to find the element.</summary>
public sealed record LocatorSuggestion(int Index, string Weak, LocatorChoice Better);

/// <summary>
/// Suggestions after a recording. Checks: the lines the last page shows that the first page did not, a confirmation or status first (rules; with the language
/// model on, it chooses among those lines, so it can only pick text that is really on the page). Locators: an element found by its place in the page or by an
/// id that looks made up gets the sturdiest way the recorder found to name it alone (rules: they are instant while you record, and enough to choose).
/// Everything is a suggestion: nothing changes until Use, and the script that runs needs no AI.
/// </summary>
public static class RecordingAdvisor
{
    private static readonly Regex Success = new(@"\b(sparad?e?|sparat|skapad?e?|skapat|registrerad?e?|registrerat|uppdaterad?e?|uppdaterat|klar|klart|genomförd?|godkänd?|skickad?e?|skickat|bekräftad?|saved|created|updated|registered|submitted|completed?|success(ful(ly)?)?|done|confirmed|thank you|tack)\b", RegexOptions.IgnoreCase);
    private static readonly Regex Status = new(@"^\s*(status|tillstånd|state)\s*[:\-]", RegexOptions.IgnoreCase);
    /// <summary>Help, navigation and paging texts: never what shows that something worked.</summary>
    private static readonly Regex Chrome = new(@"^(hjälp|help|läs mer|read more|mer info|more info|instruktion\w*|tillbaka|back|nästa|next|föregående|previous|logga (ut|in)|log (out|in)|sign (out|in)|meny|menu|startsida|home|sök|search|avbryt|cancel|stäng|close)\b", RegexOptions.IgnoreCase);
    private static readonly Regex Error = new(@"\b(fel|felaktig\w*|ogiltig\w*|saknas|misslyck\w*|error|failed|invalid|exception|not found|ej tillåten|nekad)\b", RegexOptions.IgnoreCase);

    /// <summary>The page's lines worth checking: shown on the last page and not on the first (menus and headers are on both), without error texts, digits cut away to the part that stays.</summary>
    public static List<string> Candidates(RecordedPage last, RecordedPage? first, IEnumerable<RecordedAction> actions)
    {
        var before = first is null ? new HashSet<string>() : Lines(first.Text).ToHashSet(StringComparer.Ordinal);
        var checkedAlready = actions.Where(a => a.Kind is "seetext" or "expecttext" or "expectcontains").Select(a => a.Value).Where(v => v.Length > 0).ToList();
        var typed = actions.Where(a => a.Kind == "fill").Select(a => a.Value).Where(v => v.Length > 2).ToList();
        var result = new List<string>();
        foreach (var line in Lines(last.Text))
        {
            if (before.Contains(line) || Error.IsMatch(line) || Chrome.IsMatch(line)) continue;
            var stable = Stable(line);
            if (stable.Length < 5 || stable.Length > 120 || (stable != line && stable.Length < 8)) continue;   // what is left of "Skapad 2026-12-19" says too little
            if (typed.Any(t => stable.Contains(t, StringComparison.OrdinalIgnoreCase))) continue;   // what the person typed shows again: a check of the input, not of the result
            if (checkedAlready.Any(c => c.Contains(stable, StringComparison.OrdinalIgnoreCase) || stable.Contains(c, StringComparison.OrdinalIgnoreCase))) continue;
            if (!result.Contains(stable)) result.Add(stable);
        }
        return result;
    }

    /// <summary>The checks the rules suggest: a confirmation or status line first, then the title and the address, at most <paramref name="max"/>.</summary>
    public static List<CheckSuggestion> SuggestChecks(RecordedPage last, RecordedPage? first, IReadOnlyList<RecordedAction> actions, int max = 5)
    {
        var lines = Candidates(last, first, actions);
        var result = lines.Select(l => (Line: l, Score: Score(l))).Where(x => x.Score >= 2).OrderByDescending(x => x.Score).Take(3)
            .Select(x => new CheckSuggestion(new RecordedAction("seetext", null, x.Line), $"The page shows \"{x.Line}\"", Success.IsMatch(x.Line) ? "a confirmation on the last page" : "a status on the last page")).ToList();
        AddPageChecks(result, last, first, actions);
        return result.Take(max).ToList();
    }

    private static void AddPageChecks(List<CheckSuggestion> result, RecordedPage last, RecordedPage? first, IReadOnlyList<RecordedAction> actions)
    {
        var title = Stable(last.Title);
        if (title.Length >= 3 && !actions.Any(a => a.Kind is "seetitle" or "expecttitleis") && (first is null || Stable(first.Title) != title))
            result.Add(new CheckSuggestion(new RecordedAction("seetitle", null, title), $"The title contains \"{title}\"", "the last page's title, not the first one's"));
        var path = PathOf(last.Url);
        if (path.Length > 1 && !actions.Any(a => a.Kind is "seeurl" or "expecturlis") && (first is null || PathOf(first.Url) != path))
            result.Add(new CheckSuggestion(new RecordedAction("seeurl", null, path), $"The address contains \"{path}\"", "the last page's address (without its numbers and query)"));
    }

    internal static int Score(string line)
    {
        var score = 0;
        if (Success.IsMatch(line)) score += 3;
        if (Status.IsMatch(line)) score += 2;
        if (line.Length is >= 6 and <= 60) score += 1;
        return score;
    }

    /// <summary>
    /// The language model chooses among the page's lines (it is given them numbered and answers with numbers, so it cannot make up a text). Falls back to the rules
    /// when the model is off, not installed or answers nothing usable.
    /// </summary>
    public static async Task<List<CheckSuggestion>> SuggestChecksAsync(RecordedPage last, RecordedPage? first, IReadOnlyList<RecordedAction> actions, LocalAiSettings? settings = null, CancellationToken cancel = default)
    {
        settings ??= LocalAiSettings.Current;
        var rules = SuggestChecks(last, first, actions);
        var lines = Candidates(last, first, actions).Take(40).ToList();
        if (!settings.Explanations || lines.Count == 0) return rules;
        var question = new StringBuilder();
        question.AppendLine($"The last page: {last.Title} ({PathOf(last.Url)})");
        if (actions.LastOrDefault(a => a.Kind is "click" or "press") is { } done) question.AppendLine("The last thing the person did: " + done.Describe());
        question.AppendLine("Lines that appeared on the last page:");
        for (var i = 0; i < lines.Count; i++) question.AppendLine($"{i + 1}. {lines[i]}");
        var answer = await LocalLanguageModel.AskAsync(
            "You help a tester add checks to a recorded browser test. The pages are often in Swedish. Pick the 1 or 2 lines that best show that what the person did worked: " +
            "a confirmation, a saved item's state or status. Not menus, help texts, field labels or dates. Reply with the line numbers only, separated by commas, e.g. 2, 5.",
            question.ToString(), 20, settings, cancel).ConfigureAwait(false);
        if (!answer.Ok) return rules;
        var picked = Regex.Matches(answer.Text, @"\d+").Select(m => int.Parse(m.Value)).Where(n => n >= 1 && n <= lines.Count).Distinct().Take(2).ToList();
        if (picked.Count == 0) return rules;
        var result = picked.Select(n => new CheckSuggestion(new RecordedAction("seetext", null, lines[n - 1]), $"The page shows \"{lines[n - 1]}\"", "chosen by the local AI among the new lines of the last page", ByModel: true)).ToList();
        AddPageChecks(result, last, first, actions);
        return result.Take(5).ToList();
    }

    /// <summary>Locators found by their place in the page or by a made-up id, each with the sturdiest choice the recorder found that matches only that element.</summary>
    public static List<LocatorSuggestion> ReviewLocators(IReadOnlyList<RecordedAction> actions)
    {
        var result = new List<LocatorSuggestion>();
        for (var i = 0; i < actions.Count; i++)
        {
            var a = actions[i];
            if (a.Locator is not { } locator || a.Choices is not { Count: > 0 } choices) continue;
            var weak = Weakness(locator);
            if (weak is null) continue;
            var best = choices.Where(c => c.Unique && Weakness(c.Locator) is null && !c.Same(locator)).OrderByDescending(c => Sturdiness(c.Locator)).FirstOrDefault();
            if (best is not null) result.Add(new LocatorSuggestion(i, weak, best));
        }
        return result;
    }

    /// <summary>Why a locator breaks easily (null: it does not): a position among several, a path through the page, an id or name that looks made up.</summary>
    public static string? Weakness(RecordedLocator locator)
    {
        if (locator.Index is { } at) return $"found as number {at + 1} of several alike: another row or button before it moves it";
        if (locator.Strategy is "css" or "raw")
        {
            var v = locator.Value;
            if (v.Contains(":nth-of-type(", StringComparison.Ordinal) || v.Contains(":nth-child(", StringComparison.Ordinal)) return "found by its place in the page: a change of the layout moves it";
            if (Regex.IsMatch(v, @"#[\w\\-]*\d{3,}") || Regex.IsMatch(v, @"\[(id|name)=""[^""]*\d{3,}[^""]*""\]")) return "found by an id that looks made up by the page: it changes with the next version or the next row";
        }
        return null;
    }

    internal static int Sturdiness(RecordedLocator l) => l.Strategy switch
    {
        "testid" => 9,
        "label" => 8,
        "role" => 7,
        "placeholder" => 6,
        "css" when Regex.IsMatch(l.Value, @"\[name=") => 5,
        "css" when l.Value.StartsWith('#') => 4,
        "text" => 3,
        "css" when l.Value.Contains('[') => 2,
        _ => 1,
    } - (l.Value.Contains(' ') && l.Strategy == "css" ? 1 : 0);

    private static IEnumerable<string> Lines(string text) =>
        text.Split('\n').Select(l => Regex.Replace(l, @"\s+", " ").Trim()).Where(l => l.Length > 0);

    /// <summary>A line without the parts that change from row to row (numbers, dates): the longest piece between them, when the line has any.</summary>
    internal static string Stable(string line)
    {
        line = Regex.Replace(line, @"\s+", " ").Trim();
        if (!Regex.IsMatch(line, @"\d")) return line;
        return Regex.Split(line, @"[\d][\d\-/:.,]*").Select(p => p.Trim(' ', ':', '-', ',', '.', '/', '(', ')', '#')).OrderByDescending(p => p.Length).FirstOrDefault() ?? string.Empty;
    }

    internal static string PathOf(string url)
    {
        var path = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.AbsolutePath : url.Split('?', '#')[0];
        var stable = string.Join('/', path.Split('/').Where(p => !Regex.IsMatch(p, @"^\d+$|^[0-9a-f-]{20,}$", RegexOptions.IgnoreCase)));
        return stable.Length == 0 ? "/" : stable;
    }
}
