using System.Text;

namespace LoadTestingTool.Execution;

/// <summary>
/// In the Stop when and Skip a round when conditions of a loop the loop's own variable may be written plainly: <c>i gte 3</c> instead of <c>_i_ gte 3</c>
/// (also <c>item eq STOP</c>, <c>item.email empty</c>, <c>index gt 0</c>). Text in quotes or inside &lt;…&gt; is left alone, so <c>"i"</c> stays the letter i.
/// The underscore form keeps working.
/// </summary>
public static class LoopConditionText
{
    public static string WithPlainNames(string text, IEnumerable<string> names)
    {
        var list = names.Where(n => n.Length > 0).Distinct(StringComparer.Ordinal).OrderByDescending(n => n.Length).ToList();
        if (list.Count == 0 || string.IsNullOrEmpty(text) || text.TrimStart().StartsWith("cs:", StringComparison.OrdinalIgnoreCase)) return text;   // a C# script keeps its own names
        var result = new StringBuilder(text.Length + 8);
        var at = 0;
        while (at < text.Length)
        {
            var c = text[at];
            if (c is '"' or '\'')
            {
                var end = text.IndexOf(c, at + 1);
                end = end < 0 ? text.Length - 1 : end;
                result.Append(text, at, end - at + 1);
                at = end + 1;
                continue;
            }
            if (c == '<')
            {
                var end = text.IndexOf('>', at + 1);
                if (end > at) { result.Append(text, at, end - at + 1); at = end + 1; continue; }
            }
            var before = at == 0 ? ' ' : text[at - 1];
            if (!IsWordChar(before) && before != '.')
            {
                var hit = list.FirstOrDefault(n => string.CompareOrdinal(text, at, n, 0, n.Length) == 0 && (at + n.Length >= text.Length || !IsWordChar(text[at + n.Length])));
                if (hit is not null) { result.Append('_').Append(hit).Append('_'); at += hit.Length; continue; }
            }
            result.Append(c);
            at++;
        }
        return result.ToString();
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
}
