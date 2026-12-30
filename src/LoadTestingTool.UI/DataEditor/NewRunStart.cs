using System.Collections.Concurrent;
using System.Text.Json;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>
/// "New run": a suite looks as if it never ran until its next run. Nothing is deleted. The runs there were at that moment are remembered in a small file in the Results folder
/// (so it holds after a restart); a run after it never fills up with results of the hidden ones. The hidden runs stay in the Run drop-down.
/// </summary>
public static class NewRunStart
{
    public const string FileName = "new-run.json";
    private static readonly ConcurrentDictionary<string, HashSet<string>> InMemory = new(StringComparer.OrdinalIgnoreCase);   // only for a folder that cannot be written to
    private sealed record Saved(DateTime StartedAt, List<string> HiddenRuns);

    private static string FileOf(string resultsFolder) => Path.Combine(resultsFolder, FileName);

    /// <summary>The runs that were there when New run was pressed; empty when it was not.</summary>
    public static IReadOnlySet<string> HiddenRuns(string resultsFolder)
    {
        if (InMemory.TryGetValue(ShownRunChoice.KeyOf(resultsFolder), out var kept)) return kept;
        try
        {
            var file = FileOf(resultsFolder);
            if (File.Exists(file) && JsonSerializer.Deserialize<Saved>(File.ReadAllText(file)) is { HiddenRuns: { } hidden }) return hidden.ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new HashSet<string>();
    }

    /// <summary>True while New run was pressed and no run came after it.</summary>
    public static bool IsEmpty(string resultsFolder)
    {
        var hidden = HiddenRuns(resultsFolder);
        return hidden.Count > 0 && RunsOf(resultsFolder).All(hidden.Contains);
    }

    /// <summary>Hides every run there is now.</summary>
    internal static void Hide(string resultsFolder)
    {
        var runs = RunsOf(resultsFolder);
        InMemory.TryRemove(ShownRunChoice.KeyOf(resultsFolder), out _);
        if (runs.Count == 0) return;
        try
        {
            Directory.CreateDirectory(resultsFolder);
            File.WriteAllText(FileOf(resultsFolder), JsonSerializer.Serialize(new Saved(DateTime.Now, [.. runs.Order()]), new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { InMemory[ShownRunChoice.KeyOf(resultsFolder)] = runs; }
    }

    internal static void Clear(string resultsFolder)
    {
        InMemory.TryRemove(ShownRunChoice.KeyOf(resultsFolder), out _);
        try { File.Delete(FileOf(resultsFolder)); }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { InMemory[ShownRunChoice.KeyOf(resultsFolder)] = []; }
    }

    /// <summary>The ids of the runs in Results and, for a suite that writes no result files, in Logs next to it.</summary>
    private static HashSet<string> RunsOf(string resultsFolder)
    {
        var runs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in new[] { resultsFolder, Path.Combine(Path.GetDirectoryName(ShownRunChoice.KeyOf(resultsFolder)) ?? resultsFolder, "Logs") }.Where(Directory.Exists))
            try { runs.UnionWith(Directory.EnumerateFiles(folder, "events_*.ndjson", SearchOption.AllDirectories).Select(f => RunResultsReader.RunIdOf(Path.GetFileName(f)))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return runs;
    }
}
