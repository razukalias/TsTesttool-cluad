using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LoadTestingTool.Editing;
using LoadTestingTool.UI.DataEditor;

namespace LoadTestingTool.UI;

/// <summary>What to tidy up.</summary>
/// <param name="WorkbookName">The one workbook name for every suite.</param>
public sealed record TidyOptions(bool Workbooks = true, string WorkbookName = SuiteNames.Workbook, bool Folders = true, bool Root = true, bool EmptyFolders = true);

/// <summary>One suite in the plan: its names now and after, and why it is left alone (Blocked), when it is.</summary>
public sealed class TidySuite
{
    public required string Name { get; init; }
    public required string Folder { get; init; }
    public required string NewName { get; init; }
    /// <summary>The workbook that is renamed; another one can be chosen when the folder has several.</summary>
    public required string Workbook { get; set; }
    public required IReadOnlyList<string> Workbooks { get; init; }
    public string? Blocked { get; init; }
    /// <summary>Something to know that does not stop it (the folder keeps its name because the new one is taken).</summary>
    public string? Note { get; init; }
    /// <summary>Places in the workbook or the templates that name an old folder: they have to be changed by hand.</summary>
    public string? Mentions { get; init; }
    public bool Chosen { get; set; } = true;
}

public sealed record TidyPlan(string Root, string? NewRoot, TidyOptions Options, IReadOnlyList<TidySuite> Suites, IReadOnlyList<string> EmptyFolders);

/// <summary>What was done: how many of each, and what was left alone and why.</summary>
public sealed record TidyResult(int Workbooks, int Folders, bool Root, int EmptyFolders, IReadOnlyList<string> Skipped, string RootNow);

/// <summary>
/// Gives every suite the same workbook name, takes the old DataEngine_ off the folder names, renames the Instances folder to Suites and deletes folders of runs with no file in them.
/// The settings file, the backups and what the editor remembers per workbook follow. The renames are written down in <see cref="JournalName"/> beside the settings file, so the last
/// tidy-up can be undone.
/// </summary>
public static class SuiteTidy
{
    public const string JournalName = "tidy-up-undo.json";
    private static readonly string[] RunFolders = ["Logs", "History", "Results"];
    private static readonly StringComparison Ignore = StringComparison.OrdinalIgnoreCase;

    public sealed record Move(string From, string To);
    public sealed class Journal
    {
        public List<Move> Moves { get; set; } = [];
        /// <summary>Settings entry of a suite: new name → old name.</summary>
        public Dictionary<string, string> Names { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public string? RootSetting { get; set; }
        public string? WorkbookSetting { get; set; }
        /// <summary>The workbook a suite's own settings named (new suite name → value), which is taken out when the workbook gets the standard name.</summary>
        public Dictionary<string, string> OwnWorkbook { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public DateTime At { get; set; } = DateTime.Now;
    }

    private static string Full(string path) => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);

    // ---------------------------------------------------------------- the plan (changes nothing)

    /// <param name="workbookName">The workbook name the settings use now (which file is a suite's workbook).</param>
    public static TidyPlan Plan(string root, string workbookName, TidyOptions options)
    {
        root = Full(root);
        var rootName = Path.GetFileName(root);
        var newRoot = options.Root && rootName.Equals(SuiteNames.OldRoot, Ignore) ? Path.Combine(Path.GetDirectoryName(root)!, SuiteNames.Root) : null;
        if (newRoot is not null && (File.Exists(newRoot) || Directory.Exists(newRoot) && Directory.EnumerateFileSystemEntries(newRoot).Any())) newRoot = null;
        var folders = Directory.Exists(root) ? Directory.GetDirectories(root).Order(StringComparer.OrdinalIgnoreCase).ToList() : [];
        var taken = folders.Select(f => Path.GetFileName(f)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var suites = new List<TidySuite>();
        var empty = new List<string>();
        foreach (var folder in folders)
        {
            if (options.EmptyFolders) empty.AddRange(EmptyRunFolders(folder));
            if (SuiteNames.FindWorkbook(folder, workbookName) is not { } workbook) continue;
            var name = Path.GetFileName(folder);
            var newName = options.Folders ? SuiteNames.WithoutPrefix(name) : name;
            string? note = null;
            if (!newName.Equals(name, Ignore) && !taken.Add(newName)) { note = $"The folder keeps its name: there is already a suite called {newName}."; newName = name; }
            suites.Add(new TidySuite { Name = name, Folder = folder, NewName = newName, Workbook = workbook, Workbooks = SuiteNames.Workbooks(folder), Note = note, Blocked = WhyNot(folder, workbook, options) });
        }
        // which texts name a folder that gets another name
        var changing = suites.Where(s => s.NewName != s.Name).Select(s => s.Name).ToList();
        if (newRoot is not null) { changing.Add(rootName + "/"); changing.Add(rootName + "\\"); }
        if (changing.Count > 0)
            suites = suites.Select(s => FindMentions(s, changing) is { } found
                ? new TidySuite { Name = s.Name, Folder = s.Folder, NewName = s.NewName, Workbook = s.Workbook, Workbooks = s.Workbooks, Note = s.Note, Blocked = s.Blocked, Mentions = found } : s).ToList();
        return new TidyPlan(root, newRoot, options, suites, empty);
    }

    /// <summary>Why this workbook cannot be renamed now, or null.</summary>
    internal static string? WhyNot(string folder, string workbook, TidyOptions options)
    {
        if (File.Exists(Path.Combine(folder, "~$" + Path.GetFileName(workbook))) || InUse(workbook)) return $"{Path.GetFileName(workbook)} is open in another program (Excel?). Close it, then tidy up again.";
        var target = Path.Combine(folder, options.WorkbookName);
        return options.Workbooks && !Full(target).Equals(Full(workbook), Ignore) && File.Exists(target) ? $"The folder already has another {options.WorkbookName}." : null;
    }

    private static bool InUse(string file)
    {
        try { using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None); return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return false; }   // no reading right: the rename itself will say so
    }

    /// <summary>The topmost folders under Logs, History and Results that hold no file at any depth. The run that is busy (.runtime, running) is left alone.</summary>
    public static List<string> EmptyRunFolders(string suiteFolder)
    {
        var found = new List<string>();
        foreach (var run in RunFolders.Select(f => Path.Combine(suiteFolder, f)).Where(Directory.Exists)) Look(run);
        return found;

        void Look(string folder)
        {
            string[] inside;
            try { inside = Directory.GetDirectories(folder); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
            foreach (var sub in inside.Order(StringComparer.OrdinalIgnoreCase))
            {
                if (Path.GetFileName(sub) is ".runtime" or "running") continue;
                if (IsEmpty(sub)) found.Add(sub); else Look(sub);
            }
        }
    }

    private static bool IsEmpty(string folder)
    {
        try { return !Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false }).Any(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Deletes folders that (still) hold no file; returns how many went.</summary>
    public static int DeleteEmpty(IEnumerable<string> folders)
    {
        var gone = 0;
        foreach (var folder in folders)
            try { if (Directory.Exists(folder) && IsEmpty(folder)) { Directory.Delete(folder, recursive: true); gone++; } }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* stays */ }
        return gone;
    }

    private static string? FindMentions(TidySuite suite, List<string> names)
    {
        bool Has(string text) => names.Any(n => text.Contains(n, Ignore));
        var places = new List<string>();
        try
        {
            using var zip = ZipFile.OpenRead(suite.Workbook);
            if (zip.Entries.Where(e => e.FullName.Equals("xl/sharedStrings.xml", Ignore) || e.FullName.StartsWith("xl/worksheets/sheet", Ignore)).Any(e => { using var reader = new StreamReader(e.Open()); return Has(reader.ReadToEnd()); }))
                places.Add(Path.GetFileName(suite.Workbook));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { }
        var templates = Path.Combine(suite.Folder, "Templates");
        if (Directory.Exists(templates))
            foreach (var file in Directory.EnumerateFiles(templates, "*", SearchOption.AllDirectories))
                try { if (new FileInfo(file).Length < 1_000_000 && Has(File.ReadAllText(file))) places.Add("Templates/" + Path.GetRelativePath(templates, file).Replace('\\', '/')); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return places.Count == 0 ? null : string.Join(", ", places.Take(4)) + (places.Count > 4 ? $" and {places.Count - 4} more" : "");
    }

    // ---------------------------------------------------------------- doing it

    /// <summary>Carries the plan out for the chosen suites. A suite that cannot be renamed is put back as it was and named in Skipped; the others go on.</summary>
    /// <param name="settingsFile">The central appsettings.json; its entries, workbook name and suites folder are changed with the folders.</param>
    public static TidyResult Apply(TidyPlan plan, string settingsFile, string? backupRoot)
    {
        var o = plan.Options;
        var journal = new Journal();
        var skipped = new List<string>();
        int workbooks = 0, folders = 0;
        var paths = new List<Move>();   // old → new, for what the editor remembers
        var emptied = o.EmptyFolders ? DeleteEmpty(plan.EmptyFolders) : 0;   // first: their paths are the old ones
        foreach (var suite in plan.Suites.Where(s => s.Chosen))
        {
            if (WhyNot(suite.Folder, suite.Workbook, o) is { } why) { skipped.Add($"{suite.Name}: {why}"); continue; }
            var done = new List<Move>();
            try
            {
                var file = Path.GetFileName(suite.Workbook);
                var newFile = o.Workbooks ? o.WorkbookName : file;
                var renamesFile = !newFile.Equals(file, StringComparison.Ordinal);
                var renamesFolder = !suite.NewName.Equals(suite.Name, StringComparison.Ordinal);
                if (!renamesFile && !renamesFolder) continue;
                if (renamesFile)
                {
                    DataEngineBackup.CreateBackup(suite.Workbook);
                    Do(done, suite.Workbook, Path.Combine(suite.Folder, newFile));
                    // older backups beside the workbook: "<name>.xlsx.backup.<stamp>.xlsx"
                    foreach (var old in Directory.EnumerateFiles(suite.Folder, file + ".backup.*").ToList()) Do(done, old, Path.Combine(suite.Folder, newFile + Path.GetFileName(old)[file.Length..]));
                }
                var folder = suite.Folder;
                if (renamesFolder) { folder = Path.Combine(plan.Root, suite.NewName); Do(done, suite.Folder, folder); }
                if (backupRoot is not null) MoveBackups(done, Path.Combine(backupRoot, suite.Name), Path.Combine(backupRoot, suite.NewName), Path.GetFileNameWithoutExtension(file), Path.GetFileNameWithoutExtension(newFile));
                paths.Add(new(suite.Workbook, Path.Combine(folder, newFile)));
                if (renamesFolder) { paths.Add(new(suite.Folder, folder)); journal.Names[suite.NewName] = suite.Name; folders++; }
                if (renamesFile) workbooks++;
                journal.Moves.AddRange(done);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                PutBack(done);
                skipped.Add($"{suite.Name}: {e.Message}");
            }
        }
        var root = plan.Root;
        if (plan.NewRoot is { } newRoot)
        {
            // a file held open anywhere below stops Windows from renaming the folder
            try
            {
                if (Directory.Exists(newRoot)) Directory.Delete(newRoot);   // an empty one, checked in the plan
                Do(journal.Moves, plan.Root, newRoot);
                paths.Add(new(plan.Root, newRoot)); root = newRoot;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { skipped.Add($"The folder {Path.GetFileName(plan.Root)} keeps its name: {e.Message}"); }
        }
        try { ChangeSettings(settingsFile, journal, root, o.Workbooks && workbooks > 0 || o.Workbooks && plan.Suites.Count > 0 ? o.WorkbookName : null, plan); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            PutBack(journal.Moves);
            throw new IOException($"Nothing was renamed, because {Path.GetFileName(settingsFile)} could not be changed: {e.Message}", e);
        }
        if (journal.Moves.Count > 0) File.WriteAllText(JournalPath(settingsFile), JsonSerializer.Serialize(journal, new JsonSerializerOptions { WriteIndented = true }));
        Remember(paths);
        return new TidyResult(workbooks, folders, root != plan.Root, emptied, skipped, root);
    }

    private static void Do(List<Move> done, string from, string to)
    {
        if (Directory.Exists(from))
        {
            if (from.Equals(to, Ignore)) { var step = from + ".tidy"; Directory.Move(from, step); Directory.Move(step, to); }   // only upper and lower case
            else Directory.Move(from, to);
        }
        else File.Move(from, to);
        done.Add(new(from, to));
    }

    private static List<string> PutBack(IReadOnlyList<Move> moves)
    {
        var failed = new List<string>();
        for (var i = moves.Count - 1; i >= 0; i--)
            try
            {
                var (from, to) = (moves[i].To, moves[i].From);
                if (Directory.Exists(from) || File.Exists(from)) Do([], from, to);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed.Add($"{Path.GetFileName(moves[i].To)}: {e.Message}"); }
        return failed;
    }

    /// <summary>The central backups are filed as &lt;suite&gt;\&lt;workbook&gt;_&lt;stamp&gt;.backup.xlsx, so they get the new names too; otherwise Backups… would not find them.</summary>
    private static void MoveBackups(List<Move> done, string from, string to, string oldWorkbook, string newWorkbook)
    {
        if (!Directory.Exists(from)) return;
        if (!oldWorkbook.Equals(newWorkbook, StringComparison.Ordinal))
            foreach (var file in Directory.EnumerateFiles(from, oldWorkbook + "_*.backup.xlsx").Where(f => Regex.IsMatch(Path.GetFileName(f), $@"^{Regex.Escape(oldWorkbook)}_\d{{8}}_\d{{6,9}}(_\d+)?\.backup\.xlsx$", RegexOptions.IgnoreCase)).ToList())
            {
                var target = Path.Combine(from, newWorkbook + Path.GetFileName(file)[oldWorkbook.Length..]);
                if (!File.Exists(target)) Do(done, file, target);
            }
        if (from.Equals(to, StringComparison.Ordinal)) return;
        if (!Directory.Exists(to)) { Do(done, from, to); return; }
        foreach (var file in Directory.EnumerateFiles(from).ToList())   // an older suite of that name has backups too: both stay
            if (!File.Exists(Path.Combine(to, Path.GetFileName(file)))) Do(done, file, Path.Combine(to, Path.GetFileName(file)));
    }

    private static JsonObject Read(string file) => (File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject : null) ?? new JsonObject();

    private static void Write(string file, JsonObject root)
    {
        var temp = file + ".tidy";
        File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + Environment.NewLine);
        File.Move(temp, file, overwrite: true);
    }

    private static void ChangeSettings(string file, Journal journal, string root, string? workbookName, TidyPlan plan)
    {
        var json = Read(file);
        if (json["Instances"] is JsonObject entries)
        {
            RenameEntries(entries, journal.Names.ToDictionary(p => p.Value, p => p.Key, StringComparer.OrdinalIgnoreCase));
            foreach (var suite in plan.Suites.Where(s => s.Chosen && journal.Moves.Any(m => m.From.Equals(s.Workbook, Ignore))))
                if (entries[suite.NewName] is JsonObject own && own["Workbook"]?.ToString() is { Length: > 0 } named) { journal.OwnWorkbook[suite.NewName] = named; own.Remove("Workbook"); }
        }
        if (workbookName is not null) { journal.WorkbookSetting = json["WorkbookName"]?.ToString() ?? string.Empty; json["WorkbookName"] = workbookName; }
        if (root != plan.Root)
        {
            var was = json["InstancesRoot"]?.ToString() ?? string.Empty;
            journal.RootSetting = was;
            json["InstancesRoot"] = was.TrimEnd('/', '\\') is { Length: > 0 } path ? path[..^SuiteNames.OldRoot.Length] + SuiteNames.Root : SuiteNames.Root;
        }
        Write(file, json);
    }

    /// <summary>Gives entries another name and keeps their order and contents.</summary>
    private static void RenameEntries(JsonObject entries, IReadOnlyDictionary<string, string> names)
    {
        var all = entries.Select(p => (Key: names.GetValueOrDefault(p.Key, p.Key), Value: p.Value?.DeepClone())).ToList();
        entries.Clear();
        foreach (var (key, value) in all) entries[key] = value;
    }

    /// <summary>What the editor remembers per workbook or folder (hidden sheets, import choices, last folders) moves to the new path.</summary>
    private static void Remember(List<Move> moves)
    {
        try
        {
            var settings = EditorSettings.Load();
            string Follow(string text)
            {
                foreach (var move in moves)
                    if (text.StartsWith(move.From, Ignore) && (text.Length == move.From.Length || !char.IsLetterOrDigit(text[move.From.Length]) && text[move.From.Length] is not ('_' or '-'))) text = move.To + text[move.From.Length..];
                return text;
            }
            Dictionary<string, T> Keys<T>(Dictionary<string, T> values)
            {
                var result = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
                foreach (var (key, value) in values) result[Follow(key)] = value;
                return result;
            }
            settings.HiddenSheets = Keys(settings.HiddenSheets);
            settings.ImportChoices = Keys(settings.ImportChoices);
            foreach (var key in settings.LastFolders.Keys.ToList()) settings.LastFolders[key] = Follow(settings.LastFolders[key]);
            settings.Save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* only conveniences */ }
    }

    // ---------------------------------------------------------------- undo

    public static string JournalPath(string settingsFile) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsFile))!, JournalName);

    /// <summary>The last tidy-up that can be undone, or null.</summary>
    public static Journal? LastTidy(string settingsFile)
    {
        try { return File.Exists(JournalPath(settingsFile)) ? JsonSerializer.Deserialize<Journal>(File.ReadAllText(JournalPath(settingsFile))) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>Puts the names of the last tidy-up back (deleted empty folders stay deleted). Returns what could not be put back.</summary>
    public static IReadOnlyList<string> Undo(string settingsFile)
    {
        if (LastTidy(settingsFile) is not { } journal) return ["There is nothing to undo."];
        var failed = PutBack(journal.Moves);
        // a folder that could not go back keeps its new name in the settings too
        bool IsBack(string oldName) => journal.Moves.Where(m => Path.GetFileName(m.From).Equals(oldName, Ignore)).All(m => !Directory.Exists(m.To) || m.To.Equals(m.From, Ignore)) && !failed.Any(f => f.StartsWith(SuiteNames.WithoutPrefix(oldName) + ":", Ignore));
        var json = Read(settingsFile);
        if (json["Instances"] is JsonObject entries)
        {
            foreach (var (name, workbook) in journal.OwnWorkbook) if (entries[name] is JsonObject own) own["Workbook"] = workbook;
            RenameEntries(entries, journal.Names.Where(p => IsBack(p.Value)).ToDictionary(StringComparer.OrdinalIgnoreCase));
        }
        void Set(string key, string? value) { if (value is null) return; if (value.Length == 0) json.Remove(key); else json[key] = value; }
        Set("WorkbookName", journal.WorkbookSetting);
        if (!failed.Any(f => f.StartsWith(SuiteNames.Root + ":", Ignore))) Set("InstancesRoot", journal.RootSetting);
        Write(settingsFile, json);
        Remember(Enumerable.Reverse(journal.Moves).Select(m => new Move(m.To, m.From)).ToList());
        File.Delete(JournalPath(settingsFile));
        return failed;
    }
}
