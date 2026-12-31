using System.Text.Json;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>Per-user choices for the data editor, kept in a small JSON file so they survive between sessions.</summary>
public sealed class EditorSettings
{
    /// <summary>When on, an instance's workbook is read only when you first open it; when off, every workbook is read as the editor opens.</summary>
    public bool LazyLoading { get; set; }

    /// <summary>The view a testcase opens in: 0 Table, 1 Config edit mode, 2 Record, 3 JSON, 4 the view you last used.</summary>
    public int DefaultView { get; set; }

    /// <summary>Run safety before a run: ask (default), auto or off (see <see cref="LoadTestingTool.UI.RunCheck"/>).</summary>
    public string RunSafety { get; set; } = "ask";

    /// <summary>Start an instance's own mock server before a run that calls it, without asking.</summary>
    public bool StartMockServers { get; set; }

    /// <summary>The view mode last switched to, used when <see cref="DefaultView"/> is "Last used".</summary>
    public int LastView { get; set; }

    /// <summary>Show the workbook's sheets (config, README and any other) as tabs above the table, with the sheet list and + sheet.
    /// Off (default): the table shows only the testcase's data rows (request and expected values).</summary>
    public bool ShowWorkbookSheets { get; set; } = ShowSheetsWhenUnset;

    /// <summary>The value of <see cref="ShowWorkbookSheets"/> when the settings file does not have it: false (only the data).</summary>
    public static bool ShowSheetsWhenUnset { get; set; }

    /// <summary>Per workbook, the sheets whose tab is hidden in Table view (empty or missing = all sheets).</summary>
    public Dictionary<string, List<string>> HiddenSheets { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The text size of the run panels (Overview, Assertions, Bugs …): 1 = normal, set with A− / A+ or Ctrl + mouse wheel.</summary>
    public double DetailTextScale { get; set; } = 1.0;

    /// <summary>The line "The workbook has changed since this run" is collapsed to a small label beside the Run list.</summary>
    public bool WorkbookChangesCollapsed { get; set; }

    /// <summary>Rows per page of the history lists (50, 100 or 250).</summary>
    public int HistoryPageSize { get; set; } = 100;

    /// <summary>The folder each file picker (import, sample headers, response, export) was last used in, by picker name.</summary>
    public Dictionary<string, string> LastFolders { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The last choices made importing a file of this name into a testcase or sheet, so importing it again starts where the last import ended.</summary>
    public Dictionary<string, ImportChoice> ImportChoices { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static string FilePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TSLoadTestingTool", "data-editor.json");

    public static EditorSettings Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<EditorSettings>(File.ReadAllText(FilePath)) ?? new EditorSettings() : new EditorSettings();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new EditorSettings();
        }
    }

    /// <summary>Best effort: a settings file that cannot be written must never get in the way of editing.</summary>
    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>What the Import window remembers per file name: the part of the file, the mode and the hand-made column mapping (by header name, so it survives column changes).</summary>
public sealed class ImportChoice
{
    public string Sheet { get; set; } = string.Empty;
    public string Range { get; set; } = string.Empty;
    public int HeaderRow { get; set; } = 1;
    public string Mode { get; set; } = nameof(ImportMode.AppendRows);
    public string Match { get; set; } = nameof(ImportMatch.ByHeader);
    public string RowMatch { get; set; } = nameof(ImportRowMatch.DataId);
    public string Placement { get; set; } = nameof(ImportPlacement.End);
    public bool CreateUnmatched { get; set; }
    public bool ClearOnEmpty { get; set; }
    public string? Step { get; set; }
    public bool Expected { get; set; }
    public string Verb { get; set; } = "eq";
    public Dictionary<string, string> Manual { get; set; } = [];
}
