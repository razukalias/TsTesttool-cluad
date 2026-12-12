using System.Text;

namespace LoadTestingTool.Execution.Desktop;

/// <summary>
/// One action of a Desktop script, as the actions panel shows it. A line the panel understands (Click, Fill, ExpectText …) has a kind, a selector and a value;
/// every other line is kept as it is (<c>code</c>, <c>comment</c>) so that nothing of the script is lost when it is shown as actions and written back.
/// </summary>
public sealed record DesktopAction(string Kind, string Selector = "", string Value = "", string Column = "", bool Flag = true, string Raw = "")
{
    /// <summary>The kinds the panel can edit, with their name in the script and what they take.</summary>
    public static readonly IReadOnlyDictionary<string, string> Methods = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["click"] = "Click", ["doubleclick"] = "DoubleClick", ["rightclick"] = "RightClick", ["fill"] = "Fill", ["select"] = "Select", ["tick"] = "Tick",
        ["expecttext"] = "ExpectText", ["expectchecked"] = "ExpectChecked", ["expectenabled"] = "ExpectEnabled", ["expectgone"] = "ExpectGone", ["expectocr"] = "ExpectOcr",
        ["window"] = "Window", ["launch"] = "Launch", ["capture"] = "Capture", ["expectimage"] = "ExpectImage",
        ["keys"] = "Keys", ["menu"] = "Menu", ["tab"] = "Tab", ["treeitem"] = "TreeItem", ["waitidle"] = "WaitIdle", ["selectrow"] = "SelectRow", ["attach"] = "Attach", ["saptransaction"] = "SapTransaction", ["sapconnect"] = "SapConnect",
    };

    /// <summary>Does this action take a text value (typed, chosen, expected)?</summary>
    public bool TakesValue => Kind is "fill" or "select" or "expecttext" or "expectocr" or "window" or "launch" or "capture" or "expectimage" or "keys" or "menu" or "tab" or "treeitem" or "selectrow" or "attach" or "saptransaction";

    /// <summary>Does it need a control (a selector)?</summary>
    public bool TakesSelector => Kind is "click" or "doubleclick" or "rightclick" or "fill" or "select" or "tick" or "expecttext" or "expectchecked" or "expectenabled" or "expectgone" or "expectocr" or "capture" or "expectimage" or "selectrow";

    /// <summary>A check (the script goes on when it fails).</summary>
    public bool IsCheck => Kind.StartsWith("expect", StringComparison.Ordinal) || Kind == "capture";

    /// <summary>Its value is a name (of the response column or of the saved picture), not a text to type or compare.</summary>
    public bool ValueIsName => Kind is "capture" or "expectimage";

    /// <summary>The value can come from a request column (<c>Runtime.Text("column")</c>).</summary>
    public bool CanBindColumn => Kind is "fill" or "select" or "expecttext" or "expectocr";

    /// <summary>The line of the script for this action (the original text when it was not changed).</summary>
    public string Line()
    {
        if (Raw.Length > 0) return Raw;
        if (!Methods.TryGetValue(Kind, out var method)) return Value;
        var value = Column.Length > 0 ? $"Runtime.Text({DesktopRecorder.Quote(Column)})" : DesktopRecorder.Quote(Value);
        var selector = DesktopRecorder.Quote(Selector);
        return Kind switch
        {
            "window" => $"await Window({DesktopRecorder.Quote(Value)});",
            "launch" => $"Launch({DesktopRecorder.Verbatim(Value)});",
            "click" or "doubleclick" or "rightclick" or "expectgone" => $"await {method}({selector});",
            "fill" or "select" => $"await {method}({selector}, {value});",
            "tick" => Flag ? $"await Tick({selector});" : $"await Tick({selector}, false);",
            "expecttext" => Flag ? $"await ExpectText({selector}, {value});" : $"await ExpectText({selector}, {value}, contains: true);",
            "expectchecked" or "expectenabled" => $"await {method}({selector}, {(Flag ? "true" : "false")});",
            "expectocr" => $"await ExpectOcr({value}, {selector});",
            "capture" => $"await Capture({DesktopRecorder.Quote(Value)}, await Text({selector}));",
            "expectimage" => $"await ExpectImage({DesktopRecorder.Quote(Value)}, {selector});",
            "keys" or "menu" or "tab" or "treeitem" or "attach" or "saptransaction" => $"await {method}({DesktopRecorder.Quote(Value)});",
            "sapconnect" => Value.Length > 0 ? $"await SapConnect({DesktopRecorder.Quote(Value)});" : "await SapConnect();",
            "waitidle" => "await WaitIdle();",
            "selectrow" => $"await SelectRow({selector}, {DesktopRecorder.Quote(Value)});",
            _ => Value,
        };
    }

    /// <summary>A short name for the kind, as the panel shows it.</summary>
    public string Label => Kind switch
    {
        "click" => "Click", "doubleclick" => "Double-click", "rightclick" => "Right-click", "fill" => "Type", "select" => "Choose", "tick" => Flag ? "Tick" : "Untick",
        "expecttext" => Flag ? "Text equals" : "Text contains", "expectchecked" => Flag ? "Is ticked" : "Is not ticked", "expectenabled" => Flag ? "Is enabled" : "Is disabled",
        "expectgone" => "Is gone", "expectocr" => "Text on screen (OCR)", "window" => "Window", "launch" => "Start program", "capture" => "Keep text for response sheet", "expectimage" => "Image equals saved picture", "keys" => "Press keys", "menu" => "Menu", "tab" => "Tab", "treeitem" => "Tree item", "waitidle" => "Wait until idle", "selectrow" => "Select grid row", "attach" => "Use running program", "saptransaction" => "SAP transaction", "sapconnect" => "Connect to SAP GUI", "comment" => "Comment", _ => "Code",
    };
}

/// <summary>Reads a Desktop script into <see cref="DesktopAction"/>s and writes them back.</summary>
public static class DesktopActions
{
    public static List<DesktopAction> Parse(string? script)
    {
        var actions = new List<DesktopAction>();
        foreach (var raw in (script ?? string.Empty).Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            actions.Add(ParseLine(line));
        }
        return actions;
    }

    public static string ToScript(IEnumerable<DesktopAction> actions) => string.Join(Environment.NewLine, actions.Select(a => a.Line())) + (actions.Any() ? Environment.NewLine : string.Empty);

    private static DesktopAction ParseLine(string line)
    {
        if (line.StartsWith("//", StringComparison.Ordinal)) return new DesktopAction("comment", Value: line, Raw: line);
        var code = new DesktopAction("code", Value: line, Raw: line);
        var keep = System.Text.RegularExpressions.Regex.Match(line, @"^await Capture\((""(?:[^""\\]|\\.)*""), await Text\((""(?:[^""\\]|\\.)*"")\)\);$");
        if (keep.Success && Args(keep.Groups[1].Value) is { Count: 1 } n && Args(keep.Groups[2].Value) is { Count: 1 } sel && n[0].Kind == ArgKind.Text && sel[0].Kind == ArgKind.Text) return new DesktopAction("capture", sel[0].Value, n[0].Value, Raw: line);
        var open = line.IndexOf('(');
        if (open < 0 || !line.EndsWith(");", StringComparison.Ordinal)) return code;
        var head = line[..open].Trim();
        if (head.StartsWith("await ", StringComparison.Ordinal)) head = head[6..].Trim();
        var kind = Methods().FirstOrDefault(m => string.Equals(m.Value, head, StringComparison.Ordinal)).Key;
        if (kind is null) return code;
        if (Args(line[(open + 1)..^2]) is not { } args) return code;
        string Text(int i) => args[i].Kind == ArgKind.Text ? args[i].Value : string.Empty;
        string Col(int i) => args[i].Kind == ArgKind.Column ? args[i].Value : string.Empty;
        bool Is(int i, ArgKind k) => args.Count > i && args[i].Kind == k && args[i].Name.Length == 0;
        bool Plain(int i) => Is(i, ArgKind.Text) || Is(i, ArgKind.Column);
        switch (kind)
        {
            case "window" when args.Count == 1 && Is(0, ArgKind.Text): return new DesktopAction(kind, Value: Text(0), Raw: line);
            case "launch" when args.Count == 1 && Is(0, ArgKind.Text): return new DesktopAction(kind, Value: Text(0), Raw: line);
            case "click" or "doubleclick" or "rightclick" or "expectgone" when args.Count == 1 && Is(0, ArgKind.Text): return new DesktopAction(kind, Selector: Text(0), Raw: line);
            case "fill" or "select" when args.Count == 2 && Is(0, ArgKind.Text) && Plain(1): return new DesktopAction(kind, Text(0), Text(1), Col(1), Raw: line);
            case "tick" when Is(0, ArgKind.Text) && (args.Count == 1 || (args.Count == 2 && args[1].Kind == ArgKind.Bool)): return new DesktopAction(kind, Text(0), Flag: args.Count == 1 || args[1].Value == "true", Raw: line);
            case "expecttext" when args.Count is 2 or 3 && Is(0, ArgKind.Text) && Plain(1):
                if (args.Count == 3 && !(args[2].Kind == ArgKind.Bool && args[2].Value == "true" && (args[2].Name is "contains" or ""))) return code;
                return new DesktopAction(kind, Text(0), Text(1), Col(1), Flag: args.Count == 2, Raw: line);
            case "expectchecked" or "expectenabled" when Is(0, ArgKind.Text) && (args.Count == 1 || (args.Count == 2 && args[1].Kind == ArgKind.Bool)): return new DesktopAction(kind, Text(0), Flag: args.Count == 1 || args[1].Value == "true", Raw: line);
            case "expectimage" when args.Count == 2 && Is(0, ArgKind.Text) && Is(1, ArgKind.Text): return new DesktopAction(kind, Text(1), Text(0), Raw: line);
            case "expectocr" when args.Count == 2 && Plain(0) && Is(1, ArgKind.Text): return new DesktopAction(kind, Text(1), Text(0), Col(0), Raw: line);
            case "keys" or "menu" or "tab" or "treeitem" or "attach" or "saptransaction" or "sapconnect" when args.Count == 1 && Is(0, ArgKind.Text): return new DesktopAction(kind, Value: Text(0), Raw: line);
            case "sapconnect" when args.Count == 0: return new DesktopAction(kind, Raw: line);
            case "waitidle" when args.Count == 0: return new DesktopAction(kind, Raw: line);
            case "selectrow" when args.Count == 2 && Is(0, ArgKind.Text) && Is(1, ArgKind.Text): return new DesktopAction(kind, Text(0), Text(1), Raw: line);
        }
        return code;
    }

    private static IEnumerable<KeyValuePair<string, string>> Methods() => DesktopAction.Methods;

    private enum ArgKind { Text, Column, Bool }
    private readonly record struct Arg(ArgKind Kind, string Value, string Name = "");

    /// <summary>The arguments of a call when they are all strings, <c>Runtime.Text("column")</c> or true/false (optionally named); null when anything else is in them.</summary>
    private static List<Arg>? Args(string text)
    {
        var args = new List<Arg>();
        var i = 0;
        while (true)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length) return args.Count == 0 ? args : null;
            var name = string.Empty;
            var named = System.Text.RegularExpressions.Regex.Match(text[i..], @"^([A-Za-z_]\w*)\s*:\s*");
            if (named.Success && !text[i..].StartsWith("Runtime", StringComparison.Ordinal)) { name = named.Groups[1].Value; i += named.Length; }
            Arg arg;
            if (text[i] == '"' || (text[i] == '@' && i + 1 < text.Length && text[i + 1] == '"'))
            {
                var verbatim = text[i] == '@'; if (verbatim) i++;
                i++;
                var value = new StringBuilder();
                while (true)
                {
                    if (i >= text.Length) return null;
                    var c = text[i++];
                    if (verbatim) { if (c == '"') { if (i < text.Length && text[i] == '"') { value.Append('"'); i++; continue; } break; } value.Append(c); continue; }
                    if (c == '"') break;
                    if (c == '\\')
                    {
                        if (i >= text.Length) return null;
                        var e = text[i++];
                        switch (e) { case '\\': value.Append('\\'); break; case '"': value.Append('"'); break; case 'n': value.Append('\n'); break; case 't': value.Append('\t'); break; case 'r': value.Append('\r'); break; default: return null; }
                        continue;
                    }
                    value.Append(c);
                }
                arg = new Arg(ArgKind.Text, value.ToString(), name);
            }
            else
            {
                var m = System.Text.RegularExpressions.Regex.Match(text[i..], @"^(Runtime\.Text\(\s*""((?:[^""\\]|\\.)*)""\s*\)|true|false)(?=\s*(,|$))");
                if (!m.Success) return null;
                arg = m.Groups[2].Success ? new Arg(ArgKind.Column, m.Groups[2].Value.Replace("\\\"", "\"").Replace("\\\\", "\\"), name) : new Arg(ArgKind.Bool, m.Groups[1].Value, name);
                i += m.Groups[1].Length;
            }
            args.Add(arg);
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length) return args;
            if (text[i] != ',') return null;
            i++;
        }
    }
}
