using System.Text.RegularExpressions;
using LoadTestingTool.Execution.Desktop;

namespace LoadTestingTool.UI;

/// <summary>
/// What the person chose for a picked field: the script line(s), and what goes with it — response columns that judge it (verb, path, expected value),
/// request columns it reads (name, value now), a named screen control to save, or a selector to copy.
/// </summary>
public sealed record DesktopPickChoice(string Line, string? Verb = null, string? Path = null, string? Expected = null)
{
    public IReadOnlyList<(string Verb, string Path, string Expected)> Asserts { get; init; } = [];
    public IReadOnlyList<(string Name, string Value)> Requests { get; init; } = [];
    /// <summary>Save to Screens.json: (screen, control, selector).</summary>
    public (string Screen, string Control, string Selector)? SaveScreen { get; init; }
    /// <summary>Only copy this text (no line is written).</summary>
    public string? CopyText { get; init; }

    /// <summary>The lines to write (a choice can write several, one per field).</summary>
    public IEnumerable<string> Lines => Line.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>The checks and actions offered for a picked field: in the script, fitting the kind of control, judged by a response column, as a picture, or as an action.</summary>
public static class DesktopPickChoices
{
    /// <summary>A name for the field: what the control is called (id, else name, else its label), cleaned up so it can be a response column.</summary>
    public static string DefaultName(DesktopClick control)
        => Clean(control.AutomationId.Length > 0 && !control.AutomationId.Contains('/') ? control.AutomationId : control.Name.Length > 0 ? control.Name : control.Label.Length > 0 ? control.Label : control.ControlType);

    public static string Clean(string name)
    {
        var text = Regex.Replace(name ?? string.Empty, @"[^\w \-]+", " ").Trim();
        text = Regex.Replace(text, @"\s+", " ");
        return text.Length == 0 ? "field" : text;
    }

    /// <summary>A pattern for a text like the one shown: digits become \d{n}, the rest stays as it is ("ORD-12345" → ^ORD-\d{5}$).</summary>
    public static string PatternFor(string text) => "^" + Regex.Replace(Regex.Escape(text.Trim()), @"\d+", m => $@"\d{{{m.Length}}}") + "$";

    private static bool LooksLikeDate(string text)
        => text.Length is >= 6 and <= 30 && Regex.IsMatch(text, @"\d") && (DateTime.TryParse(text, System.Globalization.CultureInfo.CurrentCulture, System.Globalization.DateTimeStyles.None, out _) || DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _));

    public static IReadOnlyList<(string Group, string Label, DesktopPickChoice Choice)> For(DesktopClick control, string name, string? text = null, bool response = false, bool request = false, (int X, int Y)? pointer = null, string? screen = null)
    {
        var list = new List<(string, string, DesktopPickChoice)>();
        foreach (var (label, line) in DesktopRecorder.AssertionOptions(control, text)) list.Add(("In the script", label, new DesktopPickChoice(line)));
        var selector = DesktopRecorder.SelectorFor(control);
        if (selector.Length == 0) return list;
        var q = DesktopRecorder.Quote(selector);
        name = Clean(name);
        var value = text ?? control.Text;

        // ---- fitting the kind of control
        const string kind = "For this kind of control";
        DesktopTable? table = null;
        try { table = control.ReadTable?.Invoke(); } catch (Exception) { }
        if (table is { Rows.Count: > 0 })
        {
            list.Add((kind, $"Has {table.Rows.Count} row(s)", new DesktopPickChoice($"await ExpectRowCount({q}, {table.Rows.Count});")));
            var rowIndex = 0;
            if (pointer is { } p) { var hit = table.Rows.ToList().FindIndex(r => r.Element?.Bounds is { } b && p.Y >= b.Y && p.Y < b.Y + b.Height); if (hit >= 0) rowIndex = hit; }
            var row = table.Rows[rowIndex];
            var key = table.Columns.Count > 0 && row.Cells.Count > 0 ? $"{table.Columns[0]}={row.Cells[0]}" : $"#{rowIndex + 1}";
            var cells = Enumerable.Range(0, Math.Min(row.Cells.Count, table.Columns.Count)).Skip(1).Select(c => $"await ExpectCell({q}, {DesktopRecorder.Quote(key)}, {DesktopRecorder.Quote(table.Columns[c])}, {DesktopRecorder.Quote(row.Cells[c])});").ToList();
            if (cells.Count > 0) list.Add((kind, $"The row {key}: every cell as now", new DesktopPickChoice(string.Join("\n", cells))));
            var shown = table.Rows.Take(50).ToList();
            var separator = shown.Any(r => r.Cells.Any(c => c.Contains(';'))) || table.Columns.Any(c => c.Contains(';')) ? "\t" : ";";
            var csv = string.Join("\n", new[] { string.Join(separator, table.Columns) }.Concat(shown.Select(r => string.Join(separator, r.Cells.Take(table.Columns.Count)))));
            if (table.Columns.Count > 0) list.Add((kind, $"The whole table as now ({shown.Count} row(s))", new DesktopPickChoice($"await ExpectTable({q}, {DesktopRecorder.Quote(csv)});")));
        }
        (double Value, double Maximum)? range = null;
        try { range = control.ReadRange?.Invoke(); } catch (Exception) { }
        if (range is not null && control.ControlType is "ProgressBar") list.Add((kind, "Wait until it is full", new DesktopPickChoice($"await WaitProgress({q});")));
        if (control.FrameworkId == "SAPGUI" && selector.EndsWith("/sbar", StringComparison.OrdinalIgnoreCase) && value.Length > 0)
            list.Add((kind, $"SAP message contains '{Short(value)}'", new DesktopPickChoice($"await ExpectSapStatus({DesktopRecorder.Quote(value)});")));
        else if (control.ControlType is "StatusBar" && value.Length > 0) list.Add((kind, $"Message contains '{Short(value)}'", new DesktopPickChoice($"await ExpectText({q}, {DesktopRecorder.Quote(value)}, contains: true);")));
        if (control.ControlType == "Window" && control.WindowTitle.Length > 0) list.Add((kind, "The window appears within 2 s", new DesktopPickChoice($"await ExpectWindowWithin({DesktopRecorder.Quote(control.WindowTitle)}, 2000);")));
        if (value.Trim().Length > 0 && table is null)
        {
            if (DesktopGlobals.ReadNumber(value) is { } number && Regex.IsMatch(value.Trim(), @"^[\s\d.,'’\-+%€$£kr:A-Za-z]{0,6}[\d][\d\s.,'’]*[\s%€$£A-Za-z.]{0,6}$"))
            {
                var n = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
                list.Add((kind, "Is a number", new DesktopPickChoice($"await ExpectNumber({q});")));
                list.Add((kind, $"Is the number {n}", new DesktopPickChoice($"await ExpectNumber({q}, {n}, {n});")));
            }
            if (LooksLikeDate(value.Trim())) list.Add((kind, "Is a date", new DesktopPickChoice($"await ExpectDate({q});")));
            if (Regex.IsMatch(value, @"\d") && value.Trim().Length <= 60) list.Add((kind, $"Looks like it: {PatternFor(value)}", new DesktopPickChoice($"await ExpectMatch({q}, {DesktopRecorder.Quote(PatternFor(value))});")));
        }

        // ---- judged by a response column, as a picture
        if (response)
        {
            var keep = $"await Capture({DesktopRecorder.Quote(name)}, await Text({q}));";
            list.Add(("Judged by a response column", $"Text equals (column {name})", new DesktopPickChoice(keep, "eq", name, value)));
            list.Add(("Judged by a response column", $"Text contains (column {name})", new DesktopPickChoice(keep, "contains", name, value)));
        }
        list.Add(("Picture", $"Picture equals the saved one ({name})", new DesktopPickChoice($"await ExpectImage({DesktopRecorder.Quote(name)}, {q});")));

        // ---- an action instead of a check
        const string act = "Action";
        list.Add((act, "Click it", new DesktopPickChoice($"await Click({q});")));
        if (control.ControlType is "Edit" or "Document" or "ComboBox" or "Spinner")
        {
            list.Add((act, $"Type '{Short(value)}' into it", new DesktopPickChoice($"await Fill({q}, {DesktopRecorder.Quote(value)});")));
            if (request) list.Add((act, $"Fill it from the request column {name}", new DesktopPickChoice($"await Fill({q}, Runtime.Text({DesktopRecorder.Quote(name)}));") { Requests = [(name, value)] }));
        }
        list.Add((act, "Wait until it is there and enabled", new DesktopPickChoice($"await WaitEnabled({q});")));
        if (screen is { Length: > 0 }) list.Add((act, $"Save as @{screen}.{name.Replace(" ", string.Empty)}", new DesktopPickChoice(string.Empty) { SaveScreen = (screen, name.Replace(" ", string.Empty), DesktopRecorder.WaysFor(control)) }));
        list.Add((act, "Copy the selector", new DesktopPickChoice(string.Empty) { CopyText = DesktopRecorder.WaysFor(control) }));
        return list;
    }

    /// <summary>The choices for several fields picked together (Shift+click): check them all as they are, keep them all in response columns, or fill them all from request columns.</summary>
    public static IReadOnlyList<(string Label, DesktopPickChoice Choice)> ForMany(IReadOnlyList<DesktopClick> controls, bool response, bool request)
    {
        var picked = controls.Select(c => (Control: c, Selector: DesktopRecorder.SelectorFor(c), Name: DefaultName(c))).Where(x => x.Selector.Length > 0).ToList();
        // the same name twice gets a number
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < picked.Count; i++) { var n = picked[i].Name; seen[n] = seen.GetValueOrDefault(n) + 1; if (seen[n] > 1) picked[i] = picked[i] with { Name = $"{n} {seen[n]}" }; }
        var list = new List<(string, DesktopPickChoice)>();
        if (picked.Count == 0) return list;
        list.Add(($"Check what all {picked.Count} show now", new DesktopPickChoice(string.Join("\n", picked.Select(p => $"await ExpectText({DesktopRecorder.Quote(p.Selector)}, {DesktopRecorder.Quote(p.Control.Text)});")))));
        if (response)
            list.Add(($"Keep all {picked.Count} in response columns (judged there)", new DesktopPickChoice(string.Join("\n", picked.Select(p => $"await Capture({DesktopRecorder.Quote(p.Name)}, await Text({DesktopRecorder.Quote(p.Selector)}));")))
            { Asserts = picked.Select(p => ("eq", p.Name, p.Control.Text)).ToList() }));
        var inputs = picked.Where(p => p.Control.ControlType is "Edit" or "Document" or "ComboBox" or "Spinner").ToList();
        if (request && inputs.Count > 0)
            list.Add(($"Fill all {inputs.Count} input(s) from request columns", new DesktopPickChoice(string.Join("\n", inputs.Select(p => $"await Fill({DesktopRecorder.Quote(p.Selector)}, Runtime.Text({DesktopRecorder.Quote(p.Name)}));")))
            { Requests = inputs.Select(p => (p.Name, p.Control.Text)).ToList() }));
        return list;
    }

    private static string Short(string text) => text.Length > 30 ? text[..30] + "…" : text;
}
