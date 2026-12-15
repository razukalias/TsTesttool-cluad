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
}
