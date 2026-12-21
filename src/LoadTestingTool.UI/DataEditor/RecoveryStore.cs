using System.Security.Cryptography;
using System.Text;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>
/// Recovery copies of unsaved edits: while a workbook has unsaved changes the editor writes them to a copy in the Recovery folder every
/// half minute. If the app dies, the next time the workbook is opened that copy (when newer than the workbook) is placed beside it as
/// "name (recovered yyyyMMdd-HHmm).xlsx"; the workbook itself is never touched.
/// </summary>
public static class RecoveryStore
{
    public static string Folder { get; set; } = Path.Combine(AppContext.BaseDirectory, "Recovery");

    public static string PathFor(string workbookPath)
    {
        var full = Path.GetFullPath(workbookPath);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full.ToLowerInvariant())))[..8];
        return Path.Combine(Folder, $"{Path.GetFileNameWithoutExtension(full)}-{hash}.recovery.xlsx");
    }

    public static void Delete(string workbookPath)
    {
        try { var path = PathFor(workbookPath); if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>The recovered copy placed beside the workbook, or null when there is nothing newer than the workbook.</summary>
    public static string? Recover(string workbookPath)
    {
        try
        {
            var recovery = PathFor(workbookPath);
            if (!File.Exists(recovery) || !File.Exists(workbookPath)) return null;
            if (File.GetLastWriteTimeUtc(recovery) <= File.GetLastWriteTimeUtc(workbookPath)) { File.Delete(recovery); return null; }   // saved after the copy was made
            var stamp = File.GetLastWriteTime(recovery).ToString("yyyyMMdd-HHmm");
            var folder = Path.GetDirectoryName(Path.GetFullPath(workbookPath))!;
            var target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(workbookPath)} (recovered {stamp}).xlsx");
            for (var n = 2; File.Exists(target); n++) target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(workbookPath)} (recovered {stamp} {n}).xlsx");
            File.Move(recovery, target);
            return target;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>Where the unsaved template texts of a workbook's editor are kept (path inside Templates → text).</summary>
    public static string TemplatesPathFor(string workbookPath) => Path.ChangeExtension(PathFor(workbookPath), ".templates.json");

    public static void SaveTemplates(string workbookPath, IReadOnlyDictionary<string, string> texts)
    {
        var path = TemplatesPathFor(workbookPath);
        try
        {
            if (texts.Count == 0) { if (File.Exists(path)) File.Delete(path); return; }
            Directory.CreateDirectory(Folder);
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(texts));
        }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public static void DeleteTemplates(string workbookPath)
    {
        try { var path = TemplatesPathFor(workbookPath); if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>Unsaved templates of a session that ended badly: each one is written beside its file as "name (recovered yyyyMMdd-HHmm).ext" in the Templates folder
    /// (the template itself is not changed). Returns the files written, inside Templates.</summary>
    public static IReadOnlyList<string> RecoverTemplates(string workbookPath, string templatesFolder)
    {
        var written = new List<string>();
        try
        {
            var path = TemplatesPathFor(workbookPath);
            if (!File.Exists(path)) return written;
            var stamp = File.GetLastWriteTime(path).ToString("yyyyMMdd-HHmm");
            var texts = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? [];
            var root = Path.GetFullPath(templatesFolder);
            foreach (var (relative, text) in texts)
            {
                var file = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
                if (!file.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                if (File.Exists(file) && File.ReadAllText(file) == text) continue;   // saved after all
                var target = Path.Combine(Path.GetDirectoryName(file)!, $"{Path.GetFileNameWithoutExtension(file)} (recovered {stamp}){Path.GetExtension(file)}");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllText(target, text);
                written.Add(Path.GetRelativePath(root, target).Replace(Path.DirectorySeparatorChar, '/'));
            }
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        return written;
    }
}
