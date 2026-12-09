using System.Text;

namespace LoadTestingTool.Execution.Desktop;

/// <summary>One click of the person on a control of a program, as the recorder sees it.</summary>
public sealed record DesktopClick(string WindowTitle, string AutomationId, string Name, string ClassName, string ControlType, string Text,
    Func<string>? Reread = null, Func<string, (int Count, int Index)>? Locate = null, bool Enabled = true, bool? Checked = null, int ProcessId = 0);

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

    public static string Quote(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    /// <summary>The shortest selector that names exactly this control: its id, else type + name, else type + class; index= is added when several controls match.</summary>
    public static string SelectorFor(DesktopClick click)
    {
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

    private static bool IsTextBox(string type) => type is "Edit" or "Document";

    public void Add(DesktopClick click)
    {
        var selector = SelectorFor(click);
        if (selector.Length == 0) return;
        FlushEdit();
        if (!string.Equals(_window, click.WindowTitle, StringComparison.Ordinal) && click.WindowTitle.Length > 0)
        {
            _window = click.WindowTitle;
            Put($"await Window({Quote(click.WindowTitle)});");
        }
        if (IsTextBox(click.ControlType)) { _pendingEdit = (selector, click.Text, click.Reread); return; }   // what is typed becomes one Fill when the person goes on
        Put($"await Click({Quote(selector)});");
    }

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
