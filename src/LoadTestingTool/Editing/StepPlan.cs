using System.Globalization;
using ClosedXML.Excel;

namespace LoadTestingTool.Editing;

/// <summary>
/// A step chosen in the New instance, New testcase or Add step dialog: its type (as the list shows it: HTTP, Web, SQL…), its name, and the one quick field the type has
/// (the URL of a request, the start address of a browser, the connection string of SQL, the program a desktop step starts).
/// </summary>
public sealed record PlannedStep(string Type, string Name = "", string Quick = "", string Method = "GET", bool RecordAfter = false);

/// <summary>Turns planned steps into a testcase, and makes a new instance's workbook with no example in it.</summary>
public static class StepPlan
{
    /// <summary>The label of a type's quick field, or null when the type has none.</summary>
    public static string? QuickLabel(string type) => type.Trim().ToLowerInvariant() switch
    {
        "http" or "wcf" or "graphql" or "caseql" => "URL",
        "websocket" => "Address (ws:// or https://)",
        "web" or "browser" => "Start address",
        "sql" => "Connection string",
        "program" => "Program to run",
        "fileserver" => "Server name",
        "queue" => "RabbitMQ server (name:port)",
        "desktop" => "Program to start",
        _ => null,
    };

    /// <summary>The quick field must be filled in: a request step cannot be read without its URL.</summary>
    public static bool QuickRequired(string type) => type.Trim().ToLowerInvariant() is "http" or "wcf" or "graphql" or "caseql";

    /// <summary>What is missing before the steps can be made (a request step without its URL), or null.</summary>
    public static string? Problem(IReadOnlyList<PlannedStep> steps)
    {
        foreach (var step in steps)
            if (QuickRequired(step.Type) && string.IsNullOrWhiteSpace(step.Quick))
                return $"Enter the URL of {(string.IsNullOrWhiteSpace(step.Name) ? NamePrefix(step.Type) : step.Name.Trim())}.";
        return null;
    }

    /// <summary>Types that can be recorded right after they are made.</summary>
    public static bool CanRecord(string type) => type.Trim().ToLowerInvariant() is "web" or "browser" or "desktop";

    /// <summary>The first part of a suggested name: Request1, Browser1, Sql1…</summary>
    public static string NamePrefix(string type) => type.Trim().ToLowerInvariant() switch
    {
        "http" => "Request",
        "web" or "browser" => "Browser",
        "actionmanual" => "Manual",
        "sql" => "Sql",
        "graphql" => "GraphQL",
        "caseql" => "CaseQL",
        "wcf" => "Soap",
        "websocket" => "Live",
        "fileserver" => "Files",
        var other => char.ToUpperInvariant(other[0]) + other[1..],
    };

    /// <summary>A name not used yet: by steps of the workbook (<paramref name="taken"/>) or earlier in the same plan.</summary>
    public static string SuggestName(string type, IEnumerable<string> taken)
    {
        var used = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var prefix = NamePrefix(type);
        for (var n = 1; ; n++) { var name = prefix + n.ToString(CultureInfo.InvariantCulture); if (!used.Contains(name)) return name; }
    }

    /// <summary>Adds a new testcase with these steps and one data row R1. Returns its number, its name and the names its steps got.</summary>
    public static (int Index, string Name, IReadOnlyList<string> Steps) AddTestcase(WorkbookDocument document, string? name, IReadOnlyList<PlannedStep> steps, string templatesFolder)
    {
        var (index, unique) = document.AddEmptyTestcase(name, "R1");
        return (index, unique, AddSteps(document, index, unique, steps, templatesFolder));
    }

    /// <summary>Adds the steps at the end of a testcase, with their quick fields. Returns the names they got (made unique in the workbook).</summary>
    public static IReadOnlyList<string> AddSteps(WorkbookDocument document, int index, string testcase, IReadOnlyList<PlannedStep> steps, string templatesFolder)
    {
        var names = new List<string>();
        foreach (var step in steps)
        {
            var taken = document.Config.Rows.Where(r => !r.IsBlank).Select(r => r.Get("stepname").Trim()).ToList();
            var name = Clean(step.Name);
            if (name.Length == 0 || taken.Contains(name, StringComparer.OrdinalIgnoreCase)) name = SuggestName(name.Length == 0 ? step.Type : name, taken);
            var stored = step.Type.Equals("Web", StringComparison.OrdinalIgnoreCase) ? "Browser" : step.Type.Trim();
            var row = document.AddStep(index, testcase, name, stored);
            Quick(row, step, name, templatesFolder);
            names.Add(name);
        }
        return names;
    }

    private static string Clean(string name) => string.Concat((name ?? string.Empty).Trim().Where(c => !char.IsWhiteSpace(c) && !Path.GetInvalidFileNameChars().Contains(c)));

    /// <summary>Writes a step's quick field where the step reads it.</summary>
    private static void Quick(TableRow row, PlannedStep step, string name, string templatesFolder)
    {
        var quick = step.Quick.Trim();
        switch (step.Type.Trim().ToLowerInvariant())
        {
            case "http" or "wcf" or "graphql" or "caseql":
                if (quick.Length > 0) row.Set("targetUrl", quick);
                if (step.Type.Equals("HTTP", StringComparison.OrdinalIgnoreCase))
                {
                    row.Set("verb", string.IsNullOrWhiteSpace(step.Method) ? "GET" : step.Method.Trim().ToUpperInvariant());
                    Template(row, templatesFolder, "empty.json", "{}\n");   // the body (empty to start with; a request step needs a template)
                }
                else if (step.Type.Equals("WCF", StringComparison.OrdinalIgnoreCase)) Template(row, templatesFolder, $"{name}.xml", string.Empty);   // the SOAP body, written in the step later
                break;
            case "websocket":
                if (quick.Length > 0) row.Set("targetUrl", quick);
                else row.Set("stepconfig", "{\"Action\":\"wait\"}");   // no address: it uses the connection of an earlier step
                break;
            case "fileserver":
                row.Set("stepconfig", System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["Kind"] = quick.StartsWith(@"\\") ? "Folder" : "SFTP", ["Action"] = "wait", ["Server"] = quick }));
                break;
            case "queue":
                row.Set("stepconfig", System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["Kind"] = "RabbitMQ", ["Action"] = "wait", ["Server"] = quick }));
                break;
            case "program":
                if (quick.Length > 0) row.Set("stepconfig", System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["Kind"] = "Program", ["File"] = quick }));
                else { row.Set("stepconfig", "{\"Kind\":\"PowerShell\"}"); Template(row, templatesFolder, $"{name}.ps1", "# PowerShell. _column_ takes a value of the data row.\nWrite-Output 'Hello'\n"); }   // no program: a script to write
                break;
            case "sql":
                if (quick.Length > 0) row.Set("stepconfig", System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["ConnectionString"] = quick }));
                break;
            case "web" or "browser":
                if (quick.Length > 0) Template(row, templatesFolder, $"{name}.csx", $"await page.GotoAsync({Literal(quick)});\n");
                break;
            case "desktop":
                if (quick.Length > 0) Template(row, templatesFolder, $"{name}.csx", $"var app = Launch({Literal(quick)});\n");
                break;
        }
    }

    private static void Template(TableRow row, string folder, string file, string text)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, file);
        if (!File.Exists(path)) File.WriteAllText(path, text);   // never over a file that is already there
        row.Set("templetsource", file);
    }

    private static string Literal(string text) => "@\"" + text.Replace("\"", "\"\"") + "\"";

    /// <summary>
    /// A new instance's workbook with no example: the config sheet with its columns, request and response sheets with only testcaseindex, testcase and dataid,
    /// a short README sheet, then the first testcase with its steps and one data row R1. The folders are made by the caller.
    /// </summary>
    public static (string Path, IReadOnlyList<string> Steps) CreateWorkbook(string folder, string workbookName, string testcase, IReadOnlyList<PlannedStep> steps)
    {
        var path = Path.Combine(folder, workbookName);
        using (var book = new XLWorkbook())
        {
            var config = book.Worksheets.Add("config");
            var headers = LoadTestingTool.MockServer.SampleInstance.ConfigHeaders;
            for (var c = 0; c < headers.Count; c++) config.Cell(1, c + 1).Value = headers[c];
            foreach (var sheetName in new[] { "request", "response" })
            {
                var sheet = book.Worksheets.Add(sheetName);
                sheet.Cell(1, 1).Value = "testcaseindex"; sheet.Cell(1, 2).Value = "testcase"; sheet.Cell(1, 3).Value = "dataid";
            }
            var readme = book.Worksheets.Add("README");
            string[][] lines =
            [
                ["config", "One row per step: the testcase it belongs to, its name, type and settings."],
                ["request", "One row per data row (Data ID). REQUEST columns hold the values the steps send or type; add them with + column, or bind a recorded field to a column."],
                ["response", "The same rows. EXPECTED columns hold what a step should get back; they are added when you add a check."],
                ["Help", "The user manual (? in the editor) explains every step type and setting."],
            ];
            for (var r = 0; r < lines.Length; r++) { readme.Cell(r + 1, 1).Value = lines[r][0]; readme.Cell(r + 1, 2).Value = lines[r][1]; }
            readme.Column(1).Width = 14; readme.Column(2).Width = 110;
            book.SaveAs(path);
        }
        var document = WorkbookDocument.Load(path);
        var added = AddTestcase(document, testcase, steps, Path.Combine(folder, "Templates"));
        document.Save(new WorkbookSaveOptions { CreateBackup = false });
        return (path, added.Steps);
    }
}
