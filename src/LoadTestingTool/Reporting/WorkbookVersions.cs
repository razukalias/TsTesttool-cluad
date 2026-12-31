using System.Security.Cryptography;

namespace LoadTestingTool.Reporting;

/// <summary>
/// The workbook as each run read it. With the history in the database the copy is there; with history workbooks it is kept in <c>History/_workbooks</c>: one file per version
/// (<c>&lt;hash&gt;.workbook</c>, so that nothing takes it for a history workbook) and one small text file per run that names its version.
/// </summary>
public static class WorkbookVersions
{
    public const string FolderName = "_workbooks";
    /// <summary>How many different versions are kept; the oldest go first, with their runs.</summary>
    public const int MaxVersions = 100;

    private static string Folder(string historyFolder) => Path.Combine(historyFolder, FolderName);
    private static string RunFile(string historyFolder, string runId) => Path.Combine(Folder(historyFolder), "runs", InternalLogger.SafeFolderName(runId) + ".txt");
    private static string VersionFile(string historyFolder, string hash) => Path.Combine(Folder(historyFolder), hash + ".workbook");

    public static void Save(string historyFolder, string runId, byte[] content, int keep = MaxVersions)
    {
        var hash = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
        Directory.CreateDirectory(Path.Combine(Folder(historyFolder), "runs"));
        var file = VersionFile(historyFolder, hash);
        if (File.Exists(file)) File.SetLastWriteTimeUtc(file, DateTime.UtcNow);   // used again: it is not an old one
        else { var part = file + "." + Guid.NewGuid().ToString("N"); File.WriteAllBytes(part, content); File.Move(part, file, overwrite: true); }
        File.WriteAllText(RunFile(historyFolder, runId), hash);

        var versions = new DirectoryInfo(Folder(historyFolder)).GetFiles("*.workbook");
        if (versions.Length <= keep) return;
        foreach (var old in versions.OrderByDescending(v => v.LastWriteTimeUtc).Skip(keep)) try { old.Delete(); } catch (IOException) { }
        foreach (var run in Directory.GetFiles(Path.Combine(Folder(historyFolder), "runs"), "*.txt"))
            try { if (!File.Exists(VersionFile(historyFolder, File.ReadAllText(run).Trim()))) File.Delete(run); } catch (IOException) { }
    }

    /// <summary>The version a run used, or null when it was not kept.</summary>
    public static string? HashOf(string historyFolder, string runId)
    {
        try
        {
            var file = RunFile(historyFolder, runId);
            if (File.Exists(file) && File.ReadAllText(file).Trim() is { Length: 64 } hash && File.Exists(VersionFile(historyFolder, hash))) return hash;
            return new SqliteHistoryStore(historyFolder).SnapshotOf(runId)?.Hash;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) { return null; }
    }

    /// <summary>The workbook as the run read it, or null when it was not kept.</summary>
    public static byte[]? ContentOf(string historyFolder, string runId)
    {
        if (HashOf(historyFolder, runId) is not { } hash) return null;
        try
        {
            var file = VersionFile(historyFolder, hash);
            return File.Exists(file) ? File.ReadAllBytes(file) : new SqliteHistoryStore(historyFolder).SnapshotContent(runId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) { return null; }
    }
}
