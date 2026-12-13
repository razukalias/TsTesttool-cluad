using System.Text;

namespace LoadTestingTool.Execution.Desktop;

/// <summary>One click of the person on a control of a program, as the recorder sees it.</summary>
public sealed record DesktopClick(string WindowTitle, string AutomationId, string Name, string ClassName, string ControlType, string Text,
    Func<string>? Reread = null, Func<string, (int Count, int Index)>? Locate = null, bool Enabled = true, bool? Checked = null, int ProcessId = 0)
{
    /// <summary>The label next to the control (its LabeledBy, or the text to its left), for label= — empty when none.</summary>
    public string Label { get; init; } = string.Empty;
    /// <summary>For a menu item or tree item: the names from the top down to it ("File", "Save as"), when the program shows them as parents; empty otherwise.</summary>
    public IReadOnlyList<string> Path { get; init; } = [];
    /// <summary>Reads the control as a grid (null when it is none); for the picker's grid checks.</summary>
    public Func<DesktopTable?>? ReadTable { get; init; }
    /// <summary>A progress bar's or slider's value and maximum (null when none).</summary>
    public Func<(double Value, double Maximum)?>? ReadRange { get; init; }
    public string FrameworkId { get; init; } = string.Empty;
    /// <summary>The text that stands at the start of the control's line (the name in a grid row, the item in a list), for row= — empty when none.</summary>
    public string RowText { get; init; } = string.Empty;
    /// <summary>Where the control is on the screen; null when unknown.</summary>
    public DesktopBounds? Bounds { get; init; }
    /// <summary>Where on the screen the person clicked (pixels); -1 when unknown.</summary>
    public int ScreenX { get; init; } = -1;
    public int ScreenY { get; init; } = -1;
}

/// <summary>Writes the Desktop script from the clicks of the person: the selector that names the control best, a Window line when the window changes, Fill for text boxes that were typed into.</summary>
public sealed class DesktopRecorder
{
    private readonly List<string> _lines = [];
    private string? _window;
    private (string Selector, string Before, Func<string>? Reread)? _pendingEdit;

    public IReadOnlyList<string> Lines => _lines;

    private int? _insertAt;

    /// <summary>Where the next recorded line goes (null: at the end).</summary>
    public int? InsertAt => _insertAt;

    /// <summary>Starts from the lines of an existing script: what is recorded next goes in at <paramref name="insertAt"/> (the end when null), one after the other.</summary>
    public void Seed(IEnumerable<string> lines, int? insertAt = null, bool keepPending = false)
    {
        _lines.Clear(); _lines.AddRange(lines);
        if (!keepPending) _pendingEdit = null;
        _insertAt = insertAt is { } at ? Math.Clamp(at, 0, _lines.Count) : null;
        // the window the person is in at that place: the last Window line before it
        _window = null;
        foreach (var line in _lines.Take(_insertAt ?? _lines.Count))
            if (line.StartsWith("await Window(", StringComparison.Ordinal) && DesktopActions.Parse(line) is [{ Kind: "window" } w]) _window = w.Value;
    }

    private void Put(string line)
    {
        if (_insertAt is { } at) { _lines.Insert(at, line); _insertAt = at + 1; }
        else _lines.Add(line);
    }

    /// <summary>The program that was started first (written as the Launch line).</summary>
    public string? Program { get; set; }

    public static string Quote(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t") + "\"";

    /// <summary>The shortest selector that names exactly this control: its id, else type + name, else type + class; index= is added when several controls match.</summary>
    public static string SelectorFor(DesktopClick click)
    {
        if (click.ControlType == "ScreenText" && click.Name.Length > 0) return "ocr=" + click.Name;   // a word read on the screen
        if (click.FrameworkId == "SAPGUI" && click.AutomationId.Length > 0) return "sap=" + click.AutomationId;
        var candidates = new List<string>();
        if (click.AutomationId.Length > 0) candidates.Add("id=" + click.AutomationId);
        if (click.Name.Length > 0) candidates.Add(click.ControlType.Length > 0 ? $"type={click.ControlType}; name={click.Name}" : "name=" + click.Name);
        if (click.ClassName.Length > 0) candidates.Add(click.ControlType.Length > 0 ? $"type={click.ControlType}; class={click.ClassName}" : "class=" + click.ClassName);
        if (click.ControlType.Length > 0) candidates.Add("type=" + click.ControlType);
        if (candidates.Count == 0) return string.Empty;
        if (click.Locate is null) return candidates[0];
        foreach (var candidate in candidates) { var (count, _) = click.Locate(candidate); if (count == 1) return candidate; }
        foreach (var candidate in candidates) { var (count, index) = click.Locate(candidate); if (count > 1 && index >= 0) return candidate + "; index=" + index; }
        return candidates[0];
    }

    /// <summary>How well a pick will hold: the selector, how many controls it names now, and stable (id, SAP id), fair (name, label, class) or fragile (index, only the type, a picture or a word on the screen, or not one control).</summary>
    public static (string Selector, int Count, string Level) Quality(DesktopClick click)
    {
        var selector = SelectorFor(click);
        if (selector.Length == 0) return (selector, 0, "fragile");
        var count = 1;
        if (click.Locate is { } locate && !selector.StartsWith("ocr=", StringComparison.Ordinal) && !selector.StartsWith("sap=", StringComparison.Ordinal))
            try { var (n, _) = locate(selector.Contains("; index=") ? selector[..selector.IndexOf("; index=", StringComparison.Ordinal)] : selector); count = selector.Contains("; index=") ? n : n; } catch (Exception) { }
        var level = selector.Contains("index=") || selector.StartsWith("ocr=", StringComparison.Ordinal) || (count != 1 && !selector.Contains("index=")) || selector.StartsWith("type=", StringComparison.Ordinal) && !selector.Contains(';') ? "fragile"
            : selector.StartsWith("id=", StringComparison.Ordinal) || selector.StartsWith("sap=", StringComparison.Ordinal) ? "stable" : "fair";
        return (selector, count, level);
    }

    private static bool IsTextBox(string type) => type is "Edit" or "Document";

    /// <summary>
    /// Every way that finds this control, best first, joined with || so the step still finds it when one way stops fitting:
    /// <c>id=txtUser || type=Edit; label=User name || type=Edit; index=2</c>. Only ways that name exactly this control are kept.
    /// </summary>
    public static string WaysFor(DesktopClick click)
    {
        var first = SelectorFor(click);
        if (first.Length == 0) return first;
        var ways = new List<string> { first };
        void Try(string way)
        {
            if (way.Length == 0 || ways.Contains(way) || click.Locate is not { } locate) return;   // only ways that are known to name exactly this control
            var (count, _) = locate(way); if (count != 1) return;
            ways.Add(way);
        }
        if (click.Name.Length > 0 && click.ControlType.Length > 0) Try($"type={click.ControlType}; name={click.Name}");
        if (click.RowText.Length > 0 && !click.RowText.Contains(';') && !click.RowText.Contains("||") && click.ControlType.Length > 0)
        {
            // the same button in every row of a grid: "the Delete button in the row of Anna" names it better than index=
            var row = $"type={click.ControlType}; " + (click.Name.Length > 0 ? $"name={click.Name}; " : string.Empty) + $"row={click.RowText}";
            var before = ways.Count; Try(row);
            if (ways.Count > before && first.Contains("index=", StringComparison.Ordinal)) { ways.Remove(row); ways.Insert(0, row); }
        }
        if (click.Label.Length > 0) ways.Add((click.ControlType.Length > 0 ? $"type={click.ControlType}; " : string.Empty) + $"label={click.Label}");
        if (click.AutomationId.Length > 0) Try("id=" + click.AutomationId);
        return string.Join(" || ", ways.Distinct().Take(3));
    }

    /// <summary>A key combination the person pressed in the program (Ctrl+S, F5).</summary>
    public void AddKeys(string keys)
    {
        FlushEdit();
        Put($"await Keys({Quote(keys)});");
    }

    /// <summary>A click in a window that shows only a picture (Citrix, remote desktop): the word under the pointer (OCR) when there is one, else the saved picture around it.</summary>
    public void AddPictureClick(string windowTitle, string? word, string? pictureFile)
    {
        FlushEdit();
        if (!string.Equals(_window, windowTitle, StringComparison.Ordinal) && windowTitle.Length > 0) { _window = windowTitle; Put($"await Window({Quote(windowTitle)});"); }
        var ways = new[] { string.IsNullOrWhiteSpace(word) ? null : "ocr=" + word!.Trim(), string.IsNullOrWhiteSpace(pictureFile) ? null : "image=" + pictureFile }.Where(w => w is not null);
        var selector = string.Join(" || ", ways);
        if (selector.Length > 0) Put($"await Click({Quote(selector)});");
    }

    /// <summary>Record every way that finds a control (||), not only the shortest one.</summary>
    public bool RecordFallbacks { get; set; } = true;

    public void Add(DesktopClick click)
    {
        var selector = RecordFallbacks ? WaysFor(click) : SelectorFor(click);
        if (selector.Length == 0) return;
        FlushEdit();
        if (!string.Equals(_window, click.WindowTitle, StringComparison.Ordinal) && click.WindowTitle.Length > 0)
        {
            _window = click.WindowTitle;
            Put($"await Window({Quote(click.WindowTitle)});");
        }
        if (IsTextBox(click.ControlType)) { _pendingEdit = (selector, click.Text, click.Reread); return; }   // what is typed becomes one Fill when the person goes on
        if (click.ControlType == "TabItem" && click.Name.Length > 0) { Put($"await Tab({Quote(click.Name)});"); return; }
        if (click.ControlType is "MenuItem" or "TreeItem" && click.Name.Length > 0) { AddPathItem(click); return; }
        Put($"await Click({Quote(selector)});");
    }

    /// <summary>
    /// A click on a menu or tree item: one Menu("File > Save as") / TreeItem("A > B") line for the whole way down. The program's own parents give the path; when it shows
    /// none (Win32 pop-up menus), the menu clicks right after each other are the path. A deeper click on the same way replaces the line before.
    /// </summary>
    private void AddPathItem(DesktopClick click)
    {
        var menu = click.ControlType == "MenuItem";
        var method = menu ? "Menu" : "TreeItem";
        var path = click.Path.Count > 0 ? click.Path.ToList() : [click.Name];
        var last = (_insertAt ?? _lines.Count) - 1;
        var previous = last >= 0 && last < _lines.Count ? _lines[last] : string.Empty;
        var prefix = $"await {method}(\"";
        if (previous.StartsWith(prefix, StringComparison.Ordinal))
        {
            var before = previous[prefix.Length..^3].Replace("\\\"", "\"").Split(" > ").ToList();
            void DropPrevious() { _lines.RemoveAt(last); if (_insertAt is { } at) _insertAt = at - 1; }
            if (click.Path.Count <= 1 && menu && Clock() - _lastMenuClick < TimeSpan.FromSeconds(4)) { path = [.. before, click.Name]; DropPrevious(); }   // the next level of the same open menu
            else if (path.Count > before.Count && path.Take(before.Count).SequenceEqual(before)) DropPrevious();   // the same way, one step deeper
        }
        Put($"await {method}({Quote(string.Join(" > ", path))});");
        if (menu) _lastMenuClick = Clock();
    }

    private TimeSpan _lastMenuClick = TimeSpan.MinValue / 2;
    /// <summary>The time the recorder goes by (a test sets it).</summary>
    public Func<TimeSpan> Clock { get; set; } = () => TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>Writes the Fill of a text box that was typed into, when its text changed.</summary>
    public void FlushEdit()
    {
        if (_pendingEdit is not { } edit) return;
        _pendingEdit = null;
        string now; try { now = edit.Reread?.Invoke() ?? edit.Before; } catch (Exception) { return; }
        if (now != edit.Before) Put($"await Fill({Quote(edit.Selector)}, {Quote(now)});");
    }

    public static string Verbatim(string text) => "@\"" + text.Replace("\"", "\"\"") + "\"";

    /// <summary>The lines so far, without ending a text box that is still being typed into.</summary>
    public string Preview()
    {
        var text = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(Program)) text.AppendLine($"Launch({Verbatim(Program!)});");
        foreach (var line in _lines) text.AppendLine(line);
        return text.ToString();
    }

    /// <summary>The checks that can be written for a control the person picked: what it shows now, whether it is ticked, enabled; with the line each one adds.</summary>
    public static IReadOnlyList<(string Label, string Line)> AssertionOptions(DesktopClick control, string? expectedText = null)
    {
        var selector = SelectorFor(control);
        if (selector.Length == 0) return [];
        var q = Quote(selector);
        var text = expectedText ?? control.Text;
        var options = new List<(string, string)>();
        if (text.Length > 0)
        {
            options.Add(("Text equals", $"await ExpectText({q}, {Quote(text)});"));
            options.Add(("Text contains", $"await ExpectText({q}, {Quote(text)}, contains: true);"));
            options.Add(("Text is drawn on screen (OCR)", $"await ExpectOcr({Quote(text)}, {q});"));
        }
        if (control.Checked is { } on) options.Add((on ? "Is ticked" : "Is not ticked", $"await ExpectChecked({q}, {(on ? "true" : "false")});"));
        options.Add((control.Enabled ? "Is enabled" : "Is disabled", $"await ExpectEnabled({q}, {(control.Enabled ? "true" : "false")});"));
        options.Add(("Is gone (not on screen)", $"await ExpectGone({q});"));
        return options;
    }

    /// <summary>Writes a check line for the control (after a Window line when its window is not the current one).</summary>
    public void AddLine(DesktopClick control, string line)
    {
        FlushEdit();
        if (!string.Equals(_window, control.WindowTitle, StringComparison.Ordinal) && control.WindowTitle.Length > 0)
        {
            _window = control.WindowTitle;
            Put($"await Window({Quote(control.WindowTitle)});");
        }
        Put(line);
    }

    public string Script() { FlushEdit(); return Preview(); }
}
