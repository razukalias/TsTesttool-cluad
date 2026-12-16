using System.Text.RegularExpressions;

namespace LoadTestingTool.Execution.WebFlow;

/// <summary>
/// Finds a value "at the same place": when the pattern of a value finds nothing in a user's answer, the recorded answer and the user's answer are lined up
/// around the place where the recorded value stood (the words and signs just before and after it, with any number allowed to differ), and what stands
/// there in the user's answer is its value. Works however the page writes the value, as long as the page is built the same way for every user.
/// </summary>
public static class WebFlowPosition
{
    private readonly record struct Token(string Text, string Shape, int Start, int End);
    private const int Context = 6;
    private static readonly Regex Tokens = new(@"[\p{L}\p{N}_]+|[^\p{L}\p{N}_\s]", RegexOptions.Compiled);

    private static List<Token> Split(string text) =>
        Tokens.Matches(text).Select(m => new Token(m.Value, Regex.Replace(m.Value, @"\d+", "#"), m.Index, m.Index + m.Length)).ToList();

    /// <summary>The value at the place of <paramref name="recordedValue"/> in <paramref name="recordedBody"/>, found in <paramref name="body"/>; null when the place is not found or what stands there does not look like the recorded value.</summary>
    public static string? Find(string recordedBody, string body, string recordedValue)
    {
        if (string.IsNullOrEmpty(recordedBody) || string.IsNullOrEmpty(body) || string.IsNullOrEmpty(recordedValue)) return null;
        var at = recordedBody.IndexOf(recordedValue, StringComparison.Ordinal);
        if (at < 0) return null;
        var recorded = Split(recordedBody);
        var mine = Split(body);
        // the tokens before and after the value in the recording (the value may be several tokens: 4711-abc, a/b+c==)
        var first = recorded.FindIndex(t => t.End > at);
        var last = recorded.FindLastIndex(t => t.Start < at + recordedValue.Length);
        if (first < 0 || last < first) return null;
        var before = recorded.Skip(Math.Max(0, first - Context)).Take(first - Math.Max(0, first - Context)).Select(t => t.Shape).ToList();
        var after = recorded.Skip(last + 1).Take(Context).Select(t => t.Shape).ToList();
        if (before.Count + after.Count < 2) return null;
        var relative = recorded.Count == 0 ? 0 : (double)first / recorded.Count;
        var span = last - first + 1;
        string? best = null; var bestDistance = double.MaxValue;
        for (var i = before.Count; i <= mine.Count - after.Count; i++)
        {
            if (!Same(mine, i - before.Count, before)) continue;
            // the value: up to the place where the context after it starts (within a few times the recorded length)
            for (var end = i; end <= Math.Min(mine.Count - after.Count, i + span * 4 + 8); end++)
            {
                if (end == i) continue;
                if (after.Count > 0 && !Same(mine, end, after)) continue;
                if (after.Count == 0 && end != i + span) continue;
                var text = body[mine[i].Start..mine[end - 1].End];
                if (!LooksLike(text, recordedValue)) break;
                var distance = Math.Abs((double)i / Math.Max(1, mine.Count) - relative);
                if (distance < bestDistance) { best = text; bestDistance = distance; }
                break;
            }
        }
        return best;
    }

    private static bool Same(List<Token> tokens, int from, List<string> shapes)
    {
        if (from < 0 || from + shapes.Count > tokens.Count) return false;
        for (var k = 0; k < shapes.Count; k++) if (tokens[from + k].Shape != shapes[k]) return false;
        return true;
    }

    /// <summary>Of the same kind as the recorded value: a number for a number, about the same length, no spaces when it had none.</summary>
    internal static bool LooksLike(string text, string recorded)
    {
        if (text.Length == 0) return false;
        if (Regex.IsMatch(recorded, @"^\d+$") && !Regex.IsMatch(text, @"^\d+$")) return false;
        if (!recorded.Any(char.IsWhiteSpace) && text.Any(char.IsWhiteSpace)) return false;
        if (recorded.Length >= 8) return text.Length >= recorded.Length / 3 && text.Length <= recorded.Length * 3;
        return text.Length <= Math.Max(recorded.Length * 3, 12);
    }

    /// <summary>
    /// Every place in <paramref name="body"/> where the linked value may be: each match of the value's pattern, and each place whose surroundings are
    /// those of the browser's value, with the features the local AI's classifier judges them by. Distinct values only.
    /// </summary>
    public static List<LocalAi.LinkCandidate> Candidates(string recordedBody, string body, string recordedValue, Regex? pattern)
    {
        var found = new List<(string Value, int At, bool Pattern, bool First)>();
        if (pattern is not null)
        {
            var first = true;
            try
            {
                foreach (Match m in pattern.Matches(body).Take(50))
                {
                    var g = m.Groups.Count > 1 ? m.Groups[1] : m.Groups[0];
                    if (g.Value.Length > 0) found.Add((g.Value, g.Index, true, first));
                    first = false;
                }
            }
            catch (RegexMatchTimeoutException) { }
        }
        var at = recordedBody.IndexOf(recordedValue, StringComparison.Ordinal);
        if (at < 0) return [];
        var recorded = Split(recordedBody);
        var mine = Split(body);
        var firstToken = recorded.FindIndex(t => t.End > at);
        var lastToken = recorded.FindLastIndex(t => t.Start < at + recordedValue.Length);
        if (firstToken < 0 || lastToken < firstToken) return [];
        var before = recorded.Skip(Math.Max(0, firstToken - Context)).Take(firstToken - Math.Max(0, firstToken - Context)).Select(t => t.Shape).ToList();
        var after = recorded.Skip(lastToken + 1).Take(Context).Select(t => t.Shape).ToList();
        var span = lastToken - firstToken + 1;
        if (before.Count + after.Count >= 2)
            for (var i = before.Count; i <= mine.Count - after.Count; i++)
            {
                if (!Same(mine, i - before.Count, before)) continue;
                for (var end = i + 1; end <= Math.Min(mine.Count - after.Count, i + span * 4 + 8); end++)
                {
                    if (after.Count > 0 && !Same(mine, end, after)) continue;
                    if (after.Count == 0 && end != i + span) continue;
                    var text = body[mine[i].Start..mine[end - 1].End];
                    if (LooksLike(text, recordedValue)) found.Add((text, mine[i].Start, false, false));
                    break;
                }
            }
        // features, one candidate per distinct value (the best-placed occurrence)
        var recordedField = LocalAi.LinkClassifier.FieldBefore(recordedBody, at);
        var recordedPlace = (double)at / Math.Max(1, recordedBody.Length);
        var byValue = new Dictionary<string, LocalAi.LinkCandidate>(StringComparer.Ordinal);
        var patternValues = found.Where(f => f.Pattern).Select(f => f.Value).ToHashSet(StringComparer.Ordinal);
        var firstValue = found.FirstOrDefault(f => f.First).Value;
        var recordedEcho = Occurrences(recordedBody, recordedValue);
        foreach (var (value, where, _, _) in found)
        {
            var place = 1 - Math.Min(1, Math.Abs((double)where / Math.Max(1, body.Length) - recordedPlace) * 4);
            var context = ContextLikeness(recorded, firstToken, lastToken, mine, where, value.Length, Context);
            var wide = ContextLikeness(recorded, firstToken, lastToken, mine, where, value.Length, WideContext);
            var echo = Occurrences(body, value);
            var field = LocalAi.LinkClassifier.FieldBefore(body, where);
            double[] f =
            [
                patternValues.Contains(value) ? 1 : 0,
                value == firstValue ? 1 : 0,
                Regex.IsMatch(recordedValue, @"^\d+$") == Regex.IsMatch(value, @"^\d+$") ? 1 : 0,
                (double)Math.Min(value.Length, recordedValue.Length) / Math.Max(value.Length, recordedValue.Length),
                context,
                place,
                recordedField.Length > 0 && field == recordedField ? 1 : 0,
                recordedEcho == 0 ? 0 : (double)Math.Min(echo, recordedEcho) / Math.Max(echo, recordedEcho),
                wide,
            ];
            if (!byValue.TryGetValue(value, out var known) || f[4] + f[5] + f[8] > known.F[4] + known.F[5] + known.F[8]) byValue[value] = new LocalAi.LinkCandidate { Value = value, F = f };
        }
        return byValue.Values.ToList();
    }

    /// <summary>How far around a value the page is compared for the wide-context feature (a page repeats the same small table, ids and all, for other cases).</summary>
    private const int WideContext = 24;

    /// <summary>How often a value stands in a text as a whole word (the user's own number shows wherever the browser's did; a colleague's only once).</summary>
    private static int Occurrences(string text, string value) =>
        value.Length == 0 ? 0 : Regex.Matches(text, @"(?<![\p{L}\p{N}])" + Regex.Escape(value) + @"(?![\p{L}\p{N}])").Count;

    /// <summary>How alike the tokens before and after a place (<paramref name="window"/> on each side) are to those around the browser's value (any number counts as the same): 0..1.</summary>
    private static double ContextLikeness(List<Token> recorded, int firstToken, int lastToken, List<Token> mine, int where, int length, int window)
    {
        var start = mine.FindIndex(t => t.End > where);
        var stop = mine.FindLastIndex(t => t.Start < where + length);
        if (start < 0 || stop < start) return 0;
        var same = 0; var total = 0;
        for (var k = 1; k <= window; k++)
        {
            if (firstToken - k >= 0) { total++; if (start - k >= 0 && mine[start - k].Shape == recorded[firstToken - k].Shape) same++; }
            if (lastToken + k < recorded.Count) { total++; if (stop + k < mine.Count && mine[stop + k].Shape == recorded[lastToken + k].Shape) same++; }
        }
        return total == 0 ? 0 : (double)same / total;
    }
}
