namespace LoadTestingTool.Editing;

/// <summary>The standard names of a suite (one folder with its workbook) and the names used before, which keep working: Suites\Login\Workbook.xlsx, earlier Instances\DataEngine_Login\DataEngine.xlsx.</summary>
public static class SuiteNames
{
    public const string Root = "Suites";
    public const string OldRoot = "Instances";
    public const string Workbook = "Workbook.xlsx";
    public const string OldWorkbook = "DataEngine.xlsx";
    public const string OldPrefix = "DataEngine_";

    /// <summary>Whether a folder name is the standard name of the folder that holds the suites, new or old.</summary>
    public static bool IsRoot(string? name) => Root.Equals(name, StringComparison.OrdinalIgnoreCase) || OldRoot.Equals(name, StringComparison.OrdinalIgnoreCase);

    /// <summary>The folder with the suites when the settings do not name one: Suites, or Instances where only that exists.</summary>
    public static string DefaultRoot(string baseFolder)
        => !Directory.Exists(Path.Combine(baseFolder, Root)) && Directory.Exists(Path.Combine(baseFolder, OldRoot)) ? OldRoot : Root;

    /// <summary>The name without the old DataEngine_ in front.</summary>
    public static string WithoutPrefix(string name) => name.StartsWith(OldPrefix, StringComparison.OrdinalIgnoreCase) && name.Length > OldPrefix.Length ? name[OldPrefix.Length..] : name;

    /// <summary>The Excel files of a suite folder that can be its workbook: not Excel's lock files (~$) and not backups.</summary>
    public static List<string> Workbooks(string folder)
        => !Directory.Exists(folder) ? [] : Directory.EnumerateFiles(folder, "*.xlsx")
            .Where(f => !Path.GetFileName(f).StartsWith("~$", StringComparison.Ordinal) && !Path.GetFileName(f).Contains(".xlsx.backup.", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The workbook of a suite folder: the name the settings give, else Workbook.xlsx, else DataEngine.xlsx, else the first .xlsx. Null when there is none.</summary>
    public static string? FindWorkbook(string folder, string? preferredName)
    {
        foreach (var name in new[] { preferredName, Workbook, OldWorkbook })
            if (!string.IsNullOrWhiteSpace(name) && File.Exists(Path.Combine(folder, name))) return Path.Combine(folder, name);
        return Workbooks(folder).FirstOrDefault();
    }
}
