using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using LoadTestingTool.Editing;
using LoadTestingTool.UI;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

/// <summary>Tools › Tidy up names and folders: Instances\DataEngine_x\DataEngine.xlsx becomes Suites\x\Workbook.xlsx, everything that belongs to it follows, and it can be undone.</summary>
public class SuiteTidyTests
{
    /// <summary>A setup from an older version, with the things that hang on the old names.</summary>
    private sealed class Old : IDisposable
    {
        private readonly TempDir _dir = new();
        public string App => _dir.Path;
        public string Settings => Path.Combine(App, "appsettings.json");
        public string Backups => Path.Combine(App, "backup");
        public string P(params string[] parts) => Path.Combine([App, .. parts]);

        public Old()
        {
            Directory.CreateDirectory(App);
            Suite("DataEngine_ähs1Nytt", "DataEngine.xlsx");
            Suite("DataEngine_ähs2Nytt", "DataEngine.xlsx");
            Suite("Orders", "Orders.xlsx");
            File.WriteAllText(Settings, """
                { "InstancesRoot": "Instances", "WorkbookName": "DataEngine.xlsx", "DataEngineBackupFolder": "backup", "Threads": 3,
                  "Instances": { "DataEngine_ähs1Nytt": { "Enabled": true, "EnvironmentSelection": "T,U" }, "Orders": { "Enabled": true, "Workbook": "Orders.xlsx" }, "DataEngine_ähs2Nytt": { "Enabled": true, "Iterations": 4 } } }
                """);
            Directory.CreateDirectory(P("Instances", "DataEngine_ähs1Nytt", "Logs", "run_20261021_110440_66f9e78d8", "startup"));
            Directory.CreateDirectory(P("Instances", "DataEngine_ähs1Nytt", "Logs", "run_20261021_110512_1e69ca539"));
            Directory.CreateDirectory(P("Instances", "DataEngine_ähs2Nytt", "History", "passed", "ahs2nytt_T_20261030_090315_f6b16f74c1"));
            Directory.CreateDirectory(P("Instances", "DataEngine_ähs2Nytt", "History", "passed", "T"));
            File.WriteAllText(P("Instances", "DataEngine_ähs2Nytt", "History", "passed", "T", "kept.xlsx"), "history");
            Directory.CreateDirectory(P("Instances", "Orders", "Logs", "run_1"));
            File.WriteAllText(P("Instances", "Orders", "Logs", "run_1", "internal.log"), "why it failed");
            Directory.CreateDirectory(P("backup", "DataEngine_ähs1Nytt"));
            File.Copy(P("Instances", "DataEngine_ähs1Nytt", "DataEngine.xlsx"), P("backup", "DataEngine_ähs1Nytt", "DataEngine_20261101_101112123.backup.xlsx"));
        }

        public void Suite(string name, string workbook)
        {
            Directory.CreateDirectory(P("Instances", name, "Templates"));
            var made = StepPlan.CreateWorkbook(P("Instances", name), workbook, "Login", [new PlannedStep("HTTP", "Work", "https://site/start")]);
            Assert.True(File.Exists(made.Path));
        }

        public TidyPlan Plan(TidyOptions? options = null) => SuiteTidy.Plan(P("Instances"), "DataEngine.xlsx", options ?? new());
        public JsonObject Json => JsonNode.Parse(File.ReadAllText(Settings))!.AsObject();
        /// <summary>Every file with its contents, by path.</summary>
        public Dictionary<string, string> Files() => Directory.EnumerateFiles(App, "*", SearchOption.AllDirectories).Where(f => !f.Contains("appsettings") && !f.Contains(SuiteTidy.JournalName))
            .ToDictionary(f => Path.GetRelativePath(App, f), f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))));
        public void Dispose() => _dir.Dispose();
    }

    [Fact]
    public void Everything_gets_the_new_names_and_what_belongs_to_a_suite_follows()
    {
        using var old = new Old();
        var plan = old.Plan();
        Assert.Equal(["ähs1Nytt", "ähs2Nytt", "Orders"], plan.Suites.Select(s => s.NewName));
        Assert.Equal(old.P("Suites"), plan.NewRoot);
        Assert.Equal(3, plan.EmptyFolders.Count);
        Assert.True(Directory.Exists(old.P("Instances", "DataEngine_ähs1Nytt")));   // a plan changes nothing

        var result = SuiteTidy.Apply(plan, old.Settings, old.Backups);

        Assert.Empty(result.Skipped);
        Assert.Equal((3, 2, true, 3), (result.Workbooks, result.Folders, result.Root, result.EmptyFolders));
        Assert.False(Directory.Exists(old.P("Instances")));
        foreach (var name in new[] { "ähs1Nytt", "ähs2Nytt", "Orders" }) Assert.Equal([old.P("Suites", name, "Workbook.xlsx")], Directory.GetFiles(old.P("Suites", name), "*.xlsx"));
        Assert.Empty(Directory.GetDirectories(old.P("Suites", "ähs1Nytt", "Logs")));
        Assert.True(File.Exists(old.P("Suites", "ähs2Nytt", "History", "passed", "T", "kept.xlsx")));   // folders with a file stay
        Assert.True(File.Exists(old.P("Suites", "Orders", "Logs", "run_1", "internal.log")));

        var json = old.Json;
        Assert.Equal(("Suites", "Workbook.xlsx", 3), ((string)json["InstancesRoot"]!, (string)json["WorkbookName"]!, (int)json["Threads"]!));
        Assert.Equal(["ähs1Nytt", "Orders", "ähs2Nytt"], json["Instances"]!.AsObject().Select(p => p.Key));
        Assert.Equal("T,U", (string)json["Instances"]!["ähs1Nytt"]!["EnvironmentSelection"]!);
        Assert.Contains("ähs1Nytt", File.ReadAllText(old.Settings));   // written as text, not as \u00E4
        Assert.Null(json["Instances"]!["Orders"]!["Workbook"]);        // the old file name would point nowhere

        // Backups… finds the backups from before and the one made now
        Assert.Equal(2, WorkbookBackups.List(old.P("Suites", "ähs1Nytt", "Workbook.xlsx")).Count);
        // the workbooks still open
        Assert.Equal("Login", Assert.Single(new LoadTestingTool.Excel.WorkbookReader().Read(old.P("Suites", "ähs2Nytt", "Workbook.xlsx")).Testcases).Testcase);
        // a second time there is nothing left to do
        var again = SuiteTidy.Plan(result.RootNow, "Workbook.xlsx", new());
        Assert.Null(again.NewRoot); Assert.Empty(again.EmptyFolders); Assert.All(again.Suites, s => Assert.Equal((s.Name, "Workbook.xlsx"), (s.NewName, Path.GetFileName(s.Workbook))));
    }

    [Fact]
    public void Undo_puts_every_name_back()
    {
        using var old = new Old();
        var files = old.Files();
        var settings = JsonNode.Parse(File.ReadAllText(old.Settings))!;
        SuiteTidy.Apply(old.Plan(), old.Settings, old.Backups);
        Assert.NotNull(SuiteTidy.LastTidy(old.Settings));

        Assert.Empty(SuiteTidy.Undo(old.Settings));

        var back = old.Files();
        foreach (var (path, hash) in files) Assert.Equal(hash, back[path]);
        Assert.Equal(3, back.Count - files.Count);   // the backups made before the renames stay
        Assert.True(JsonNode.DeepEquals(settings, old.Json));
        Assert.False(Directory.Exists(old.P("Suites")));
        Assert.Null(SuiteTidy.LastTidy(old.Settings));
    }

    [Fact]
    public void A_suite_that_cannot_be_renamed_is_left_as_it_was_and_the_others_go_on()
    {
        using var old = new Old();
        old.Suite("ähs2Nytt", "DataEngine.xlsx");                                                  // the new name is taken
        File.WriteAllText(old.P("Instances", "Orders", "~$Orders.xlsx"), "lock");                 // open in Excel
        File.Copy(old.P("Instances", "ähs2Nytt", "DataEngine.xlsx"), old.P("Instances", "ähs2Nytt", "Workbook.xlsx"));
        var plan = old.Plan(new TidyOptions(Root: false));
        Assert.Contains("open in another program", plan.Suites.Single(s => s.Name == "Orders").Blocked);
        Assert.Contains("already a suite", plan.Suites.Single(s => s.Name == "DataEngine_ähs2Nytt").Note);
        plan.Suites.Single(s => s.Name == "ähs2Nytt").Chosen = false;

        var result = SuiteTidy.Apply(plan, old.Settings, old.Backups);

        Assert.StartsWith("Orders:", Assert.Single(result.Skipped));
        Assert.True(File.Exists(old.P("Instances", "Orders", "Orders.xlsx")));
        Assert.True(File.Exists(old.P("Instances", "DataEngine_ähs2Nytt", "Workbook.xlsx")));     // the file, not the folder
        Assert.True(File.Exists(old.P("Instances", "ähs1Nytt", "Workbook.xlsx")));
        Assert.True(File.Exists(old.P("Instances", "ähs2Nytt", "DataEngine.xlsx")));              // unticked
        Assert.Equal("Orders.xlsx", (string)old.Json["Instances"]!["Orders"]!["Workbook"]!);
    }

    [Fact]
    public void Texts_that_name_an_old_folder_are_listed_and_a_failed_settings_write_puts_everything_back()
    {
        using var old = new Old();
        File.WriteAllText(old.P("Instances", "Orders", "Templates", "copy.csx"), "File.Copy(@\"..\\DataEngine_ähs1Nytt\\Files\\a.csv\", \"a.csv\");");
        var plan = old.Plan();
        Assert.Equal("Templates/copy.csx", plan.Suites.Single(s => s.Name == "Orders").Mentions);
        Assert.Null(plan.Suites.Single(s => s.Name == "DataEngine_ähs1Nytt").Mentions);

        File.WriteAllText(old.Settings, "{ broken");
        Assert.Throws<IOException>(() => SuiteTidy.Apply(plan, old.Settings, old.Backups));
        Assert.True(File.Exists(old.P("Instances", "DataEngine_ähs1Nytt", "DataEngine.xlsx")));
        Assert.True(File.Exists(old.P("Instances", "Orders", "Orders.xlsx")));
        Assert.Null(SuiteTidy.LastTidy(old.Settings));
    }

    [Fact]
    public void Old_and_new_names_are_both_found()
    {
        using var old = new Old();
        Assert.Equal("Instances", SuiteNames.DefaultRoot(old.App));
        Assert.Equal("DataEngine.xlsx", Path.GetFileName(SuiteNames.FindWorkbook(old.P("Instances", "DataEngine_ähs1Nytt"), "Workbook.xlsx")));
        File.Copy(old.P("Instances", "Orders", "Orders.xlsx"), old.P("Instances", "Orders", "AData.xlsx"));
        File.Move(old.P("Instances", "Orders", "Orders.xlsx"), old.P("Instances", "Orders", "Workbook.xlsx"));
        Assert.Equal("Workbook.xlsx", Path.GetFileName(SuiteNames.FindWorkbook(old.P("Instances", "Orders"), "Other.xlsx")));   // not the first in the alphabet
        Directory.CreateDirectory(old.P("Suites"));
        Assert.Equal("Suites", SuiteNames.DefaultRoot(old.App));
    }

    private static T Find<T>(Control root, string tag) where T : Control => root.GetLogicalDescendants().OfType<T>().First(c => Equals(c.Tag, tag));

    [AvaloniaFact]
    public async Task The_window_shows_the_names_refuses_while_changes_are_open_and_the_tree_follows()
    {
        using var old = new Old();
        var shell = new EditorShellViewModel(new[] { "DataEngine_ähs1Nytt", "DataEngine_ähs2Nytt" }.Select(n => (n, old.P("Instances", n, "DataEngine.xlsx"))).Append(("Orders", old.P("Instances", "Orders", "Orders.xlsx"))));
        var why = (string?)"ähs1Nytt: save the changes first";
        var reloaded = 0;
        var window = new SuiteTidyWindow(old.P("Instances"), "DataEngine.xlsx", old.Settings, old.Backups, () => why, shell.ReleaseAllFiles, () =>
        {
            reloaded++;
            var root = Directory.Exists(old.P("Suites")) ? "Suites" : "Instances";
            shell.ReplaceAll(Directory.GetDirectories(old.P(root)).Order().Select(d => (Path.GetFileName(d), SuiteNames.FindWorkbook(d, null)!)).ToList(), "ähs2Nytt");
        });
        window.Show();
        await window.RefreshAsync(); Dispatcher.UIThread.RunJobs();
        Assert.Contains("3 workbooks to rename · 2 suite folders to rename · Instances becomes Suites · 3 empty run folders to delete", Find<TextBlock>(window, "tidy-summary").Text);
        Assert.False(Find<Button>(window, "tidy-undo").IsVisible);

        await window.ApplyAsync();
        Assert.Contains("save the changes first", Find<TextBlock>(window, "tidy-message").Text);
        Assert.Equal(0, reloaded);

        why = null;
        await window.ApplyAsync(); Dispatcher.UIThread.RunJobs();
        Assert.StartsWith("Done: 3 workbooks renamed, 2 folders renamed, the suites are now in Suites, 3 empty folders deleted.", Find<TextBlock>(window, "tidy-message").Text);
        Assert.Equal(3, shell.Instances.Count);
        Assert.All(shell.Instances, i => { Assert.True(File.Exists(i.Path)); Assert.NotNull(i.Editor); });
        Assert.Equal("ähs2Nytt", shell.InstanceFor(shell.SelectedNode)!.Name);
        Assert.StartsWith("Everything is tidy", Find<TextBlock>(window, "tidy-summary").Text);

        Assert.True(Find<Button>(window, "tidy-undo").IsVisible);
        await window.UndoAsync(); Dispatcher.UIThread.RunJobs();
        Assert.Equal("The old names are back.", Find<TextBlock>(window, "tidy-message").Text);
        Assert.Contains(shell.Instances, i => i.Name == "DataEngine_ähs1Nytt");
        Assert.Contains("3 workbooks to rename", Find<TextBlock>(window, "tidy-summary").Text);
        if (Environment.GetEnvironmentVariable("TIDY_PICTURE") is { } picture) { using var bmp = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(900, 720)); bmp.Render(window); bmp.Save(picture); }
        window.Close();
    }
}
