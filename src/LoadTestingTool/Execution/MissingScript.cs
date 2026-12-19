using System.Text.RegularExpressions;
using LoadTestingTool.Domain;

namespace LoadTestingTool.Execution;

/// <summary>The error of a Browser or Desktop step with no script. When a recording made for the step (<c>&lt;step&gt;-recorded.csx</c>) sits in the Templates folder
/// but is not set as the step's Template, the error names it, says when it was saved and which address it opens, so the user can tell whether it is the right one.</summary>
public static partial class MissingScript
{
    public static string Message(string kind, StepExecutionRequest request)
    {
        var text = $"A {kind} step needs a script (the Template, or Inline in the step settings).";
        var found = Find(request.Step.StepName, request.TemplatesFolder, request.WorkspaceRoot);
        if (found is null) return text;
        var name = Path.GetFileName(found);
        var saved = File.GetLastWriteTime(found).ToString("d MMM yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        var address = FirstAddress(found);
        var opens = address is null ? string.Empty : $", opens {address}";
        return $"{text} There is {name} in the Templates folder (saved {saved}{opens}). It is not linked to this step: set it as the step's Template if it is the right recording, or press Record to make a new one.";
    }

    /// <summary>The recording made for this step, or null. Looks in the Templates folder, then in &lt;workspace&gt;\Templates and the workspace itself.</summary>
    public static string? Find(string stepName, string templatesFolder, string workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(stepName)) return null;
        var file = $"{stepName.Trim()}-recorded.csx";
        foreach (var folder in new[] { templatesFolder, string.IsNullOrWhiteSpace(workspaceRoot) ? "" : Path.Combine(workspaceRoot, "Templates"), workspaceRoot })
        {
            if (string.IsNullOrWhiteSpace(folder)) continue;
            try { var path = Path.Combine(folder, file); if (File.Exists(path)) return path; } catch { }
        }
        return null;
    }

    /// <summary>The first address the script goes to (GotoAsync("…")), so the user sees which site it was recorded on.</summary>
    public static string? FirstAddress(string path)
    {
        try
        {
            using var reader = new StreamReader(path);
            for (var i = 0; i < 200 && reader.ReadLine() is { } line; i++)
                if (Goto().Match(line) is { Success: true } m) return m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
        }
        catch { }
        return null;
    }

    [GeneratedRegex(""""(?:Goto|Navigate)\w*\(\s*@?"([^"]+)"|\bLaunch\w*\(\s*@?"([^"]+)"""")]
    private static partial Regex Goto();
}
