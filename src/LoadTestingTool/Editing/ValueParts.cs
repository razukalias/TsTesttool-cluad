using System.Text.RegularExpressions;

namespace LoadTestingTool.Editing;

public enum ValuePartKind { Text, RandomNumber, Guid, DateTime, Reference, File, Script, If }

/// <summary>
/// One piece of a cell value. <see cref="Raw"/> is the exact text the workbook holds for the piece, so the parts of a
/// value joined together are always the original text, whatever its case or spacing.
/// </summary>
public sealed record ValuePart(ValuePartKind Kind, string Raw)
{
    public static ValuePart Text(string text) => new(ValuePartKind.Text, text);

    /// <summary><c>&lt;randomnumber&gt;</c>, <c>&lt;randomnumber:6&gt;</c> (digits, zero padded) or <c>&lt;randomnumber:100-999&gt;</c>.</summary>
    public static ValuePart Random(string? format = null) => new(ValuePartKind.RandomNumber, string.IsNullOrWhiteSpace(format) ? "<randomnumber>" : $"<randomnumber:{format.Trim()}>");

    /// <summary><c>&lt;guid&gt;</c> or with a format letter N, D, B or P.</summary>
    public static ValuePart Guid(string? format = null) => new(ValuePartKind.Guid, string.IsNullOrWhiteSpace(format) ? "<guid>" : $"<guid:{format.Trim().ToUpperInvariant()}>");

    /// <summary>One of datum, currentdatum, currenttime, currentdatetime, currenttimestamp, optionally with a .NET format.</summary>
    public static ValuePart Date(string token, string? format = null) => new(ValuePartKind.DateTime, string.IsNullOrWhiteSpace(format) ? $"<{token}>" : $"<{token}:{format}>");

    /// <summary>A value of the same row (<c>r</c>) or of a numbered row of the request, response or config sheet.</summary>
    public static ValuePart From(string sheet, string header, string row = "r") => new(ValuePartKind.Reference, $"<From_{sheet}_{header}_{row}>");

    /// <summary>An inline script: <c>&lt;runscript(template:name, parameter:value)&gt;</c>.</summary>
    public static ValuePart Script(string template, IEnumerable<(string Name, string Value)>? parameters = null)
        => new(ValuePartKind.Script, ScriptTemplates.Token(template, parameters ?? []));

    public static ValuePart File(string path, bool base64 = false) => File(path, base64 ? LoadTestingTool.Execution.FileTokens.Mode.Base64 : LoadTestingTool.Execution.FileTokens.Mode.Text);
    public static ValuePart File(string path, LoadTestingTool.Execution.FileTokens.Mode mode) => new(ValuePartKind.File, LoadTestingTool.Execution.FileTokens.Prefix(mode) + path);

    public string Label => Kind switch
    {
        ValuePartKind.Text => Raw,
        ValuePartKind.Script => ScriptLabel(Raw),
        ValuePartKind.If => "if " + (LoadTestingTool.Execution.InlineIf.Split(Raw.Length > 5 ? Raw[4..^2] : string.Empty).FirstOrDefault() ?? string.Empty),
        ValuePartKind.File => FileLabel(Raw),
        _ => Raw.Trim('<', '>'),
    };

    private static string FileLabel(string raw)
        => LoadTestingTool.Execution.FileTokens.TryParse(raw, out var mode, out var path, out var selector)
            ? (mode switch { LoadTestingTool.Execution.FileTokens.Mode.Base64 => "file (Base64): ", LoadTestingTool.Execution.FileTokens.Mode.Binary => "file (binary): ", LoadTestingTool.Execution.FileTokens.Mode.Json => "file (JSON): ", _ => "file: " }) + path + (selector.Length > 0 ? " | " + selector : string.Empty)
            : raw;

    private static string ScriptLabel(string raw)
        => ScriptTemplates.ParseToken(raw) is { } t ? "⚙ " + t.Template + (t.Parameters.Count == 0 ? string.Empty : "(" + string.Join(", ", t.Parameters.Select(p => p.Name + "=" + p.Value)) + ")") : "⚙ " + raw.Trim('<', '>');
}

/// <summary>Reads a cell value as parts and writes parts back as the cell text. Used by the Record view; the stored text is unchanged.</summary>
public static class ValueParts
{
    private static readonly Regex Token = new(
        @"<From_(?:request_|response_|config_)?[^_>]+_(?:r|\d+)>|<From_[^_>]+_\d+>|<randomnumber(?::[^>]*|_\d+)?>|<guid(?::[NnDdBbPp])?>|<(?:datum|currentdatum|currenttime|currentdatetime|currenttimestamp)(?::[^>]*)?>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex FileCell = new(@"^\s*<from_filepath(?:_base64|_binary|_json)?>.+$", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static List<ValuePart> Parse(string? value)
    {
        var text = value ?? string.Empty;
        var parts = new List<ValuePart>();
        if (text.Length == 0) return parts;
        if (FileCell.IsMatch(text)) { parts.Add(new ValuePart(ValuePartKind.File, text)); return parts; }
        if (text.Contains("<runscript", StringComparison.OrdinalIgnoreCase) || LoadTestingTool.Execution.InlineIf.Contains(text)) return ParseWithScripts(text);
        var at = 0;
        foreach (Match m in Token.Matches(text))
        {
            if (m.Index > at) parts.Add(ValuePart.Text(text[at..m.Index]));
            parts.Add(new ValuePart(KindOf(m.Value), m.Value));
            at = m.Index + m.Length;
        }
        if (at < text.Length) parts.Add(ValuePart.Text(text[at..]));
        return parts;
    }

    private static readonly Regex ScriptStart = new(@"<runscript\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>A value with inline scripts: each <c>&lt;runscript(…)&gt;</c> is one part (its parameters may hold &lt;From_…&gt; tokens); the text around is split as usual.</summary>
    private static List<ValuePart> ParseWithScripts(string text)
    {
        var parts = new List<ValuePart>();
        var at = 0;
        while (at < text.Length)
        {
            var start = ScriptStart.Match(text, at);
            var ifAt = text.IndexOf("<if(", at, StringComparison.OrdinalIgnoreCase);
            var isIf = ifAt >= 0 && (!start.Success || ifAt < start.Index);
            var index = isIf ? ifAt : start.Success ? start.Index : -1;
            var end = index < 0 ? -1 : isIf ? LoadTestingTool.Execution.InlineIf.EndOf(text, ifAt + 4) : TokenEnd(text, start.Index + start.Length);
            if (index < 0 || end < 0) { parts.AddRange(Parse(text[at..])); break; }
            if (index > at) parts.AddRange(Parse(text[at..index]));
            parts.Add(new ValuePart(isIf ? ValuePartKind.If : ValuePartKind.Script, text[index..(end + 2)]));
            at = end + 2;
        }
        return parts;
    }

    private static int TokenEnd(string value, int from)
    {
        var depth = 1;
        for (var i = from; i < value.Length - 1; i++)
        {
            if (value[i] == '<') depth++;
            else if (value[i] == '>' && depth > 1) depth--;
            else if (value[i] == ')' && value[i + 1] == '>' && depth == 1) return i;
        }
        return -1;
    }

    public static string Format(IEnumerable<ValuePart> parts) => string.Concat(parts.Select(p => p.Raw));

    private static ValuePartKind KindOf(string token)
    {
        var t = token.ToLowerInvariant();
        if (t.StartsWith("<from_")) return ValuePartKind.Reference;
        if (t.StartsWith("<randomnumber")) return ValuePartKind.RandomNumber;
        if (t.StartsWith("<guid")) return ValuePartKind.Guid;
        return ValuePartKind.DateTime;
    }

    /// <summary>A sample of what the value turns into at run time, with generated parts shown as examples. References show their source.</summary>
    public static string Example(IEnumerable<ValuePart> parts, Func<ValuePart, string?>? resolve = null)
    {
        var text = new System.Text.StringBuilder();
        foreach (var part in parts)
        {
            var shown = resolve?.Invoke(part);
            text.Append(shown ?? part.Kind switch
            {
                ValuePartKind.Text => part.Raw,
                ValuePartKind.RandomNumber => "482913",
                ValuePartKind.Guid => "3f2504e0-4f89-11d3-9a0c-0305e82c3301",
                ValuePartKind.DateTime => DateTime.Now.ToString("yyyy-MM-dd"),
                ValuePartKind.File => "(file content)",
                ValuePartKind.Script => "(script result)",
                _ => "‹" + part.Label + "›",
            });
        }
        return text.ToString();
    }

    /// <summary>The conditions an expected-value column can use, in plain words, mapped to the verb stored in the header.</summary>
    public static IReadOnlyList<(string Verb, string Words, bool NeedsValue)> Conditions { get; } =
    [
        ("eq", "equals", true), ("ne", "does not equal", true), ("lt", "is less than", true), ("lte", "is at most", true),
        ("gt", "is greater than", true), ("gte", "is at least", true), ("contains", "contains", true), ("notcontains", "does not contain", true),
        ("startswith", "starts with", true), ("endswith", "ends with", true), ("regex", "matches pattern", true),
        ("exists", "exists", false), ("notexists", "does not exist", false), ("empty", "is empty", false), ("notempty", "is not empty", false),
        ("in", "is one of", true), ("size", "has size", true),
    ];

    /// <summary>Splits a response header into its verb and the rest: <c>{contains}Login.token</c> gives ("contains", "Login.token"); no prefix gives ("eq", header).</summary>
    public static (string Verb, string Field) SplitHeader(string header)
    {
        var text = header.Trim();
        if (text.StartsWith('{') && text.IndexOf('}') is > 1 and var close) return (text[1..close].Trim().ToLowerInvariant(), text[(close + 1)..]);
        return ("eq", text);
    }

    private static readonly HashSet<string> Verbs = new(Conditions.Select(c => c.Verb), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Splits an expected-value cell: <c>{contains}abc</c> gives ("contains", "abc"); a cell without a verb gives (null, cell).
    /// A cell verb overrides the header's for that row.
    /// </summary>
    public static (string? Verb, string Expected) SplitCell(string cell)
    {
        var text = cell ?? string.Empty;
        var trimmed = text.TrimStart();
        if (trimmed.StartsWith('{') && trimmed.IndexOf('}') is > 1 and var close && trimmed[1..close].Split('|').All(v => Verbs.Contains(v.Trim())))
            return (trimmed[1..close].Trim().ToLowerInvariant(), trimmed[(close + 1)..]);
        return (null, text);
    }

    /// <summary>Writes an expected value for a verb: nothing extra when it is the header's verb, else <c>{verb}value</c>.</summary>
    public static string JoinCell(string verb, string headerVerb, string expected)
        => verb.Equals(headerVerb, StringComparison.OrdinalIgnoreCase) ? expected : $"{{{verb.ToLowerInvariant()}}}{expected}";

    public static bool NeedsValue(string verb) => verb.Split('|').Any(v => Conditions.FirstOrDefault(c => c.Verb.Equals(v.Trim(), StringComparison.OrdinalIgnoreCase)).NeedsValue);

    /// <summary>A verb in plain words; an OR list reads "equals or contains".</summary>
    public static string WordsOf(string verb) => string.Join(" or ", verb.Split('|').Select(v => Conditions.Where(c => c.Verb.Equals(v.Trim(), StringComparison.OrdinalIgnoreCase)).Select(c => c.Words).FirstOrDefault() ?? v.Trim()));
}
