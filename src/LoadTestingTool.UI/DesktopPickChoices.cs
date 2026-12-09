using LoadTestingTool.Execution.Desktop;

namespace LoadTestingTool.UI;

/// <summary>What the person chose for a picked field: the script line and, when the response sheet judges it, the column to make (verb, path, expected value).</summary>
public sealed record DesktopPickChoice(string Line, string? Verb = null, string? Path = null, string? Expected = null);

/// <summary>The checks offered for a picked field: in the script, judged by a response column, or as a picture.</summary>
public static class DesktopPickChoices
{
    /// <summary>A name for the field: what the control is called (id, else name), cleaned up so it can be a response column.</summary>
    public static string DefaultName(DesktopClick control)
        => Clean(control.AutomationId.Length > 0 ? control.AutomationId : control.Name.Length > 0 ? control.Name : control.ControlType);

    public static string Clean(string name)
    {
        var text = System.Text.RegularExpressions.Regex.Replace(name ?? string.Empty, @"[^\w \-]+", " ").Trim();
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");
        return text.Length == 0 ? "field" : text;
    }

    public static IReadOnlyList<(string Group, string Label, DesktopPickChoice Choice)> For(DesktopClick control, string name, string? text = null, bool response = false)
    {
        var list = new List<(string, string, DesktopPickChoice)>();
        foreach (var (label, line) in DesktopRecorder.AssertionOptions(control, text)) list.Add(("In the script", label, new DesktopPickChoice(line)));
        var selector = DesktopRecorder.SelectorFor(control);
        if (selector.Length == 0) return list;
        name = Clean(name);
        var value = text ?? control.Text;
        if (response)
        {
            var keep = $"await Capture({DesktopRecorder.Quote(name)}, await Text({DesktopRecorder.Quote(selector)}));";
            list.Add(("Judged by a response column", $"Text equals (column {name})", new DesktopPickChoice(keep, "eq", name, value)));
            list.Add(("Judged by a response column", $"Text contains (column {name})", new DesktopPickChoice(keep, "contains", name, value)));
        }
        list.Add(("Picture", $"Picture equals the saved one ({name})", new DesktopPickChoice($"await ExpectImage({DesktopRecorder.Quote(name)}, {DesktopRecorder.Quote(selector)});")));
        return list;
    }
}
