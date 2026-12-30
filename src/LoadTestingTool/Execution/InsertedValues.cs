using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace LoadTestingTool.Execution;

/// <summary>
/// The values of a data row that were filled into its texts and look as if they hold a placeholder themselves: a token such as eyJ_a_b.x_yz has "_a_" in it.
/// Texts are filled in more than one pass, so the later passes ask here: a placeholder that is (partly) inside such a value is a piece of data, not a name to replace.
/// </summary>
internal static class InsertedValues
{
    private static readonly Regex LooksLikePlaceholder = new(TemplateRenderer.PlaceholderPattern, RegexOptions.Compiled);
    private const int MaxLength = 1_000_000;
    private static readonly AsyncLocal<ConcurrentDictionary<string, byte>?> Row = new();

    /// <summary>Starts a data row: what is filled in from here on is remembered for this row.</summary>
    public static void Begin() => Row.Value = new(StringComparer.Ordinal);

    /// <summary>Remembers a value that is about to be put into a text; gives it back.</summary>
    public static string Add(string value)
    {
        if (Row.Value is { } row && value.Length is > 2 and <= MaxLength && value.Contains('_') && LooksLikePlaceholder.IsMatch(value)) row.TryAdd(value, 0);
        return value;
    }

    /// <summary>Replaces the placeholders of a text, except those that are part of a value filled in before.</summary>
    public static string Replace(Regex pattern, string text, MatchEvaluator replacement)
    {
        var data = Ranges(text);
        if (data.Count == 0) return pattern.Replace(text, replacement);
        var output = new StringBuilder(text.Length);
        var at = 0;
        while (pattern.Match(text, at) is { Success: true } match)
        {
            if (data.Any(r => match.Index < r.End && match.Index + match.Length > r.Start))
            {
                output.Append(text, at, match.Index + 1 - at);   // step over this underscore and look again: a real placeholder may begin right after the value
                at = match.Index + 1;
                continue;
            }
            output.Append(text, at, match.Index - at).Append(replacement(match));
            at = match.Index + match.Length;
        }
        return output.Append(text, at, text.Length - at).ToString();
    }

    private static List<(int Start, int End)> Ranges(string text)
    {
        var ranges = new List<(int, int)>();
        if (Row.Value is not { IsEmpty: false } row || text.IndexOf('_') < 0) return ranges;
        foreach (var value in row.Keys)
            for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal)) ranges.Add((i, i + value.Length));
        return ranges;
    }
}
