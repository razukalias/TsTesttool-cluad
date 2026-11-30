using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>One note on a step: a title, a text with simple colour and size marks, a kind, a status and attached files.</summary>
public sealed class StepNote
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Title { get; set; } = string.Empty;
    /// <summary>The text with marks: <c>[c=#E5484D]red[/c]</c>, <c>[big]larger[/big]</c>, <c>[small]smaller[/small]</c> (marks can be nested).</summary>
    public string Text { get; set; } = string.Empty;
    public string Kind { get; set; } = "Info";
    public bool Done { get; set; }
    public DateTime Created { get; set; } = DateTime.Now;
    public string Author { get; set; } = Environment.UserName;
    /// <summary>File names kept in this note's attachment folder.</summary>
    public List<string> Files { get; set; } = [];

    public static readonly string[] Kinds = ["Info", "Bug", "To do", "Question"];
}

/// <summary>
/// The notes of an instance's steps, kept next to its workbook in a <c>StepNotes</c> folder (<c>notes.json</c> and <c>files/&lt;note&gt;/…</c> for the attachments),
/// so the workbook and the runner are untouched and the notes move with the instance folder. Notes belong to a step by its name.
/// </summary>
public sealed class StepNotesStore
{
    public const string FolderName = "StepNotes";
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly string _folder;
    private Dictionary<string, List<StepNote>> _steps = new(StringComparer.OrdinalIgnoreCase);

    public StepNotesStore(string workbookPath)
    {
        _folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(workbookPath)) ?? ".", FolderName);
        Load();
    }

    private string JsonFile => Path.Combine(_folder, "notes.json");

    /// <summary>Raised after any change, so the tree marks can follow.</summary>
    public event Action? Changed;

    private void Load()
    {
        try
        {
            if (!File.Exists(JsonFile)) return;
            var loaded = JsonSerializer.Deserialize<Dictionary<string, List<StepNote>>>(File.ReadAllText(JsonFile), Options);
            if (loaded is not null) _steps = new Dictionary<string, List<StepNote>>(loaded, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { /* an unreadable notes file is treated as empty; it is not overwritten until a note changes */ }
    }

    public IReadOnlyList<StepNote> Notes(string step) => _steps.TryGetValue(step, out var list) ? list : [];

    public bool HasNotes(string step) => Notes(step).Count > 0;

    public StepNote Add(string step, string kind = "Info")
    {
        if (!_steps.TryGetValue(step, out var list)) _steps[step] = list = [];
        var note = new StepNote { Kind = kind, Title = "New note" };
        list.Add(note);
        Save();
        return note;
    }

    public void Remove(string step, StepNote note)
    {
        if (_steps.TryGetValue(step, out var list)) { list.Remove(note); if (list.Count == 0) _steps.Remove(step); }
        TryDelete(FilesOf(note));
        Save();
    }

    /// <summary>The step was renamed: its notes follow it.</summary>
    public void Rename(string oldName, string newName)
    {
        if (oldName.Equals(newName, StringComparison.OrdinalIgnoreCase) && oldName == newName) return;
        if (!_steps.Remove(oldName, out var list)) return;
        if (_steps.TryGetValue(newName, out var existing)) existing.AddRange(list); else _steps[newName] = list;
        Save();
    }

    public string FilesOf(StepNote note) => Path.Combine(_folder, "files", note.Id);

    public string PathOf(StepNote note, string file) => Path.Combine(FilesOf(note), file);

    /// <summary>Copies a file into the note's attachment folder (a name already there gets a number) and lists it. Returns the stored name.</summary>
    public string Attach(StepNote note, string sourceFile)
    {
        var folder = FilesOf(note);
        Directory.CreateDirectory(folder);
        var name = Path.GetFileName(sourceFile);
        var stem = Path.GetFileNameWithoutExtension(name); var extension = Path.GetExtension(name);
        for (var n = 2; File.Exists(Path.Combine(folder, name)); n++) name = $"{stem} ({n}){extension}";
        File.Copy(sourceFile, Path.Combine(folder, name));
        note.Files.Add(name);
        Save();
        return name;
    }

    public void Detach(StepNote note, string file)
    {
        note.Files.Remove(file);
        try { File.Delete(PathOf(note, file)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Save();
    }

    public void Save()
    {
        try
        {
            if (_steps.Count == 0) { if (File.Exists(JsonFile)) File.Delete(JsonFile); }
            else { Directory.CreateDirectory(_folder); File.WriteAllText(JsonFile, JsonSerializer.Serialize(_steps, Options)); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a read-only folder: the notes stay in memory until it can be written */ }
        Changed?.Invoke();
    }

    private static void TryDelete(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static bool IsImage(string file) => Path.GetExtension(file).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp";
}

/// <summary>Turns a note's marked text into coloured, sized runs for display, and applies the marks to a selection while editing.</summary>
public static class NoteText
{
    public static readonly (string Name, string Color)[] Colors = [("Red", "#E5484D"), ("Orange", "#F6A623"), ("Green", "#3FB950"), ("Blue", "#4C9AFF"), ("Grey", "#8EA4BC")];

    /// <summary>Wraps the selected part in a mark. Nothing selected: the mark is left empty at the caret.</summary>
    public static (string Text, int SelectionStart, int SelectionEnd) Wrap(string text, int start, int end, string open, string close)
    {
        start = Math.Clamp(Math.Min(start, end), 0, text.Length); end = Math.Clamp(Math.Max(start, end), start, text.Length);
        var result = text[..start] + open + text[start..end] + close + text[end..];
        return (result, start + open.Length, end + open.Length);
    }

    /// <summary>Removes every mark from the selected part (the whole text when nothing is selected).</summary>
    public static string Clear(string text, int start, int end)
    {
        if (start == end) return Strip(text);
        start = Math.Clamp(Math.Min(start, end), 0, text.Length); end = Math.Clamp(Math.Max(start, end), start, text.Length);
        return text[..start] + Strip(text[start..end]) + text[end..];
    }

    public static string Strip(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\[(/?(c|big|small))(=#[0-9A-Fa-f]{6})?\]", string.Empty, System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>The runs of a marked text. A mark without its partner is shown as plain text.</summary>
    public static List<Inline> Inlines(string text, double baseSize, IBrush defaultBrush)
    {
        var result = new List<Inline>();
        var stack = new List<(string Tag, string? Color)>();
        var position = 0;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"\[(/?)(c|big|small)(?:=(#[0-9A-Fa-f]{6}))?\]", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            var closing = m.Groups[1].Value == "/"; var tag = m.Groups[2].Value.ToLowerInvariant();
            if (closing ? !stack.Any(s => s.Tag == tag) : tag == "c" && !m.Groups[3].Success) continue;   // not a real mark: stays text
            Emit(text[position..m.Index]);
            if (closing) { var at = stack.FindLastIndex(s => s.Tag == tag); stack.RemoveAt(at); }
            else stack.Add((tag, m.Groups[3].Success ? m.Groups[3].Value : null));
            position = m.Index + m.Length;
        }
        Emit(text[position..]);
        return result;

        void Emit(string part)
        {
            if (part.Length == 0) return;
            var size = baseSize + 2 * stack.Count(s => s.Tag == "big") - 2 * stack.Count(s => s.Tag == "small");
            var color = stack.LastOrDefault(s => s.Tag == "c").Color;
            result.Add(new Run(part) { FontSize = Math.Clamp(size, 7, 40), Foreground = color is null ? defaultBrush : Palette.Fixed(color) });
        }
    }
}
