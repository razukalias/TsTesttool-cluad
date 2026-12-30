namespace LoadTestingTool;

/// <summary>
/// What the program is called on screen and on disk. The names inside the code (namespaces, projects) and the folders with the user's settings, saved password key and models
/// keep the names from before, so that nothing already saved is lost.
/// </summary>
public static class ProductNames
{
    public const string Name = "OmniTestEngine";
    /// <summary>The editor: OmniTestEngine.exe (earlier LoadTestingTool.UI.exe).</summary>
    public const string Editor = Name;
    /// <summary>The runner: OmniTestEngine.Runner.exe (earlier LoadTestingTool.exe).</summary>
    public const string Runner = Name + ".Runner";
    public const string OldEditor = "LoadTestingTool.UI";
    public const string OldRunner = "LoadTestingTool";

    /// <summary>
    /// A path to one of this program's own files under its earlier name (in settings or a saved script) becomes the path with the name of today, when the old file is gone.
    /// Any other path comes back as it is.
    /// </summary>
    public static string Current(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return path;
        var cut = path.LastIndexOfAny(['/', '\\']) + 1;
        var file = path[cut..];
        var dot = file.LastIndexOf('.');
        if (dot < 0 || file[dot..].ToLowerInvariant() is not (".exe" or ".dll")) return path;
        var stem = file[..dot];
        var today = stem.Equals(OldRunner, StringComparison.OrdinalIgnoreCase) ? Runner : stem.Equals(OldEditor, StringComparison.OrdinalIgnoreCase) ? Editor : null;
        return today is null || File.Exists(path) ? path : path[..cut] + today + file[dot..];
    }
}
