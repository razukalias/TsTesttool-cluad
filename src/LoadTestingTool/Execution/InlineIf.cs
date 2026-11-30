namespace LoadTestingTool.Execution;

/// <summary>
/// <c>&lt;if(condition; then; condition; then; …; else)&gt;</c> inside any cell: the first condition that is true gives its value, otherwise the last (odd) value, otherwise nothing.
/// <c>&lt;if(&lt;From_response_A.status_r&gt; eq PAID; 200; &lt;From_response_A.status_r&gt; eq NEW; 201; 400)&gt;</c>. Conditions are the ones of the If step
/// (<c>left verb right</c>, with and / or / not and brackets). Only the chosen value is used, so references in the others are never read. Ifs can be nested.
/// A value cannot hold a bare <c>;</c> (put it in double quotes) or an unbalanced bracket.
/// </summary>
public static class InlineIf
{
    private const string Start = "<if(";

    public static bool Contains(string? text) => text?.Contains(Start, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Replaces every if in the text by its chosen value. <paramref name="resolveCondition"/> fills in references and variables of a condition before it is evaluated.</summary>
    public static string Expand(string text, Func<string, string> resolveCondition)
    {
        if (!Contains(text)) return text;
        var at = 0;
        var guard = 0;
        while (at < text.Length)
        {
            var start = text.IndexOf(Start, at, StringComparison.OrdinalIgnoreCase);
            if (start < 0) break;
            if (++guard > 10000) throw new InvalidDataException("Too many nested <if(…)> in one cell.");
            var end = FindEnd(text, start + Start.Length);
            if (end < 0) throw new InvalidDataException("Unclosed <if(…)>. Expected <if(condition; then; else)>.");
            var chosen = Choose(Split(text[(start + Start.Length)..end]), resolveCondition);
            text = text[..start] + chosen + text[(end + 2)..];
            at = start;   // the chosen value may hold another if
        }
        return text;
    }

    /// <summary>The arguments of one if, split at the semicolons that are not inside quotes, brackets or &lt;…&gt; tokens.</summary>
    public static List<string> Split(string body)
    {
        var result = new List<string>();
        var start = 0; var parens = 0; var angles = 0; var quoted = false;
        for (var i = 0; i < body.Length; i++)
        {
            var c = body[i];
            if (c == '"') quoted = !quoted;
            else if (quoted) continue;
            else if (c == '(') parens++;
            else if (c == ')' && parens > 0) parens--;
            else if (c == '<' && i + 1 < body.Length && (char.IsLetter(body[i + 1]) || body[i + 1] == '_')) angles++;
            else if (c == '>' && angles > 0) angles--;
            else if (c == ';' && parens == 0 && angles == 0) { result.Add(body[start..i].Trim()); start = i + 1; }
        }
        result.Add(body[start..].Trim());
        return result;
    }

    private static string Choose(List<string> args, Func<string, string> resolveCondition)
    {
        if (args.Count < 2) throw new InvalidDataException("<if(…)> needs a condition and a value: <if(condition; then; else)>.");
        for (var i = 0; i + 1 < args.Count; i += 2)
        {
            var condition = resolveCondition(Expand(args[i], resolveCondition));
            bool result;
            try { result = ConditionEvaluator.Evaluate(condition); }
            catch (InvalidDataException ex) { throw new InvalidDataException($"<if(…)> condition '{condition}': {ex.Message}"); }
            if (result) return Unquote(args[i + 1]);
        }
        return args.Count % 2 == 1 ? Unquote(args[^1]) : string.Empty;
    }

    /// <summary>A value written in double quotes keeps its spaces, semicolons and brackets; the quotes themselves are not part of it.</summary>
    private static string Unquote(string value)
        => value.Length >= 2 && value[0] == '"' && value[^1] == '"' && value.IndexOf('"', 1) == value.Length - 1 ? value[1..^1] : value;

    /// <summary>The index of the <c>)</c> that closes an if whose arguments start at <paramref name="from"/>, or -1.</summary>
    public static int EndOf(string text, int from) => FindEnd(text, from);

    private static int FindEnd(string text, int from)
    {
        var parens = 0; var quoted = false;
        for (var i = from; i < text.Length - 1; i++)
        {
            var c = text[i];
            if (c == '"') quoted = !quoted;
            else if (quoted) continue;
            else if (c == '(') parens++;
            else if (c == ')') { if (parens == 0 && text[i + 1] == '>') return i; if (parens > 0) parens--; }
        }
        return -1;
    }
}
