using Avalonia.Threading;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>One template file as the editor has it: the text being edited and the text on disk when it was read.</summary>
public sealed class TemplateDraft
{
    internal TemplateDraft(string path, string relative) { Path = path; Relative = relative; }

    /// <summary>The full path of the file.</summary>
    public string Path { get; }
    /// <summary>The path inside the Templates folder, with /, as the Template field has it.</summary>
    public string Relative { get; internal set; }
    public string Text { get; internal set; } = string.Empty;
    /// <summary>The text of the file when it was read or last saved (empty when there is no file yet).</summary>
    public string Loaded { get; internal set; } = string.Empty;
    /// <summary>The file was there when it was read or saved.</summary>
    public bool Exists { get; internal set; }
    internal DateTime StampUtc { get; set; }
    /// <summary>The format the text is checked as on Save (JSON, XML, SQL, GraphQL, C# script, Plain text).</summary>
    public string Format { get; set; } = "Plain text";
    /// <summary>Runs when the file is created by Save (a template written for a step that had none: the step gets its name).</summary>
    internal Action<string>? OnCreated { get; set; }
    /// <summary>The file changed on disk while it had unsaved edits here: the text on disk, until Reload theirs or Keep mine.</summary>
    public string? Theirs { get; internal set; }

    /// <summary>Save would write it: edited, or named in a step but not created yet.</summary>
    public bool Unsaved => Text != Loaded || !Exists;
}

/// <summary>
/// The template files a workbook's editor has open, shared by the step forms and the Template editor window: an edit made in one shows in the other,
/// and is kept while you move to other steps. The editor's one Save writes every unsaved template together with the workbook.
/// It also watches the Templates folder: a template changed on disk is reloaded when it has no edits here, otherwise the editor asks (Reload theirs / Keep mine).
/// </summary>
public sealed class TemplateDrafts : IDisposable
{
    private readonly Dictionary<string, TemplateDraft> _drafts = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private FileSystemWatcher? _watcher;
    private Timer? _debounce;

    public TemplateDrafts(string folder) { Folder = Path.GetFullPath(folder); }

    public string Folder { get; }

    /// <summary>A draft's text changed: (draft, who changed it: a form, the window, or null for a reload from disk).</summary>
    public event Action<TemplateDraft, object?>? Changed;
    /// <summary>The set of unsaved templates or of templates changed on disk changed.</summary>
    public event Action? StateChanged;
    /// <summary>A template without edits was reloaded because it changed on disk (its path inside Templates).</summary>
    public event Action<string>? ReloadedFromDisk;

    public IReadOnlyList<TemplateDraft> Unsaved => _drafts.Values.Where(d => d.Unsaved).OrderBy(d => d.Relative, StringComparer.OrdinalIgnoreCase).ToList();
    public IReadOnlyList<TemplateDraft> ChangedOnDisk => _drafts.Values.Where(d => d.Theirs is not null).OrderBy(d => d.Relative, StringComparer.OrdinalIgnoreCase).ToList();
    public bool HasUnsaved => _drafts.Values.Any(d => d.Unsaved);

    public string Resolve(string relative) => TemplateEditorWindow.ResolveInside(Folder, relative);
    private string RelativeOf(string path) => Path.GetRelativePath(Folder, path).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>The draft of a template (read from disk the first time). <paramref name="whenMissing"/> is the text a file that does not exist yet starts with.</summary>
    public TemplateDraft Open(string relative, string whenMissing = "")
    {
        var path = Resolve(relative);
        if (_drafts.TryGetValue(path, out var draft)) return draft;
        draft = new TemplateDraft(path, RelativeOf(path));
        if (File.Exists(path)) { draft.Loaded = draft.Text = File.ReadAllText(path); draft.Exists = true; draft.StampUtc = File.GetLastWriteTimeUtc(path); }
        else draft.Text = whenMissing;
        _drafts[path] = draft;
        StartWatching();
        if (draft.Unsaved) StateChanged?.Invoke();
        return draft;
    }

    /// <summary>The draft if it is open, else null.</summary>
    public TemplateDraft? Find(string relative)
    {
        try { return _drafts.GetValueOrDefault(Resolve(relative)); } catch (Exception) { return null; }
    }

    public void Edit(TemplateDraft draft, string text, object? by)
    {
        if (draft.Text == text) return;
        var was = draft.Unsaved;
        draft.Text = text;
        Changed?.Invoke(draft, by);
        if (was != draft.Unsaved) StateChanged?.Invoke();
    }

    /// <summary>Drops a draft that is not wanted any more (a step pointed at another file and its text moved there).</summary>
    public void Forget(TemplateDraft draft)
    {
        if (_drafts.Remove(draft.Path)) StateChanged?.Invoke();
    }

    /// <summary>The unsaved templates whose text does not pass the check of their format: (draft, why). Empty text is allowed (a file filled in later).</summary>
    public IReadOnlyList<(TemplateDraft Draft, string Problem)> Problems()
    {
        var problems = new List<(TemplateDraft, string)>();
        foreach (var draft in Unsaved.Where(d => d.Text.Trim().Length > 0))
            try { TemplateEditorWindow.ValidateContent(draft.Text, draft.Format); }
            catch (Exception ex) { problems.Add((draft, ex.Message)); }
        return problems;
    }

    /// <summary>Writes every unsaved template, except those changed on disk that are still waiting for Reload theirs / Keep mine. Returns the paths written (inside Templates).</summary>
    public IReadOnlyList<string> SaveAll()
    {
        CheckDisk();
        var written = new List<string>();
        foreach (var draft in Unsaved.Where(d => d.Theirs is null))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(draft.Path)!);
            var created = !draft.Exists;
            File.WriteAllText(draft.Path, draft.Text);
            draft.Loaded = draft.Text; draft.Exists = true; draft.StampUtc = File.GetLastWriteTimeUtc(draft.Path);
            written.Add(draft.Relative);
            if (created) { draft.OnCreated?.Invoke(draft.Relative); draft.OnCreated = null; }
        }
        if (written.Count > 0) { StartWatching(); StateChanged?.Invoke(); }   // the Templates folder may have just been made
        return written;
    }

    /// <summary>Throws away every edit (Discard and close, Reload): the drafts are read from disk again when next opened.</summary>
    public void DiscardAll()
    {
        var had = _drafts.Count > 0;
        var drafts = _drafts.Values.ToList();
        _drafts.Clear();
        foreach (var draft in drafts)
        {
            var text = File.Exists(draft.Path) ? File.ReadAllText(draft.Path) : string.Empty;
            if (text != draft.Text) Changed?.Invoke(draft, null);
        }
        if (had) StateChanged?.Invoke();
    }

    /// <summary>Takes the text on disk for templates that changed there (your edits to them are lost).</summary>
    public void ReloadTheirs()
    {
        foreach (var draft in ChangedOnDisk)
        {
            draft.Loaded = draft.Text = draft.Theirs!; draft.Theirs = null; draft.Exists = File.Exists(draft.Path);
            Changed?.Invoke(draft, null);
        }
        StateChanged?.Invoke();
    }

    /// <summary>Keeps your edits to templates that changed on disk: the next Save writes them over the file.</summary>
    public void KeepMine()
    {
        foreach (var draft in ChangedOnDisk) { draft.Loaded = draft.Theirs!; draft.Theirs = null; }
        StateChanged?.Invoke();
    }

    /// <summary>Looks at the files of the open drafts: one changed on disk is taken over when it has no edits here, or marked as changed on disk when it has.</summary>
    public void CheckDisk()
    {
        var any = false;
        foreach (var draft in _drafts.Values.ToList())
        {
            if (draft.Theirs is not null) continue;
            var exists = File.Exists(draft.Path);
            if (!exists) continue;   // removed on disk: the next Save writes it again
            DateTime stamp; string text;
            try { stamp = File.GetLastWriteTimeUtc(draft.Path); if (draft.Exists && stamp == draft.StampUtc) continue; text = File.ReadAllText(draft.Path); }
            catch (IOException) { continue; }   // still being written: the next change event looks again
            draft.StampUtc = stamp;
            if (text == draft.Loaded && draft.Exists) continue;
            if (!draft.Unsaved || draft.Text == text)
            {
                draft.Loaded = draft.Text = text; draft.Exists = true;
                Changed?.Invoke(draft, null);
                ReloadedFromDisk?.Invoke(draft.Relative);
            }
            else draft.Theirs = text;
            any = true;
        }
        if (any) StateChanged?.Invoke();
    }

    private void StartWatching()
    {
        if (_watcher is not null || !Directory.Exists(Folder)) return;
        try
        {
            _watcher = new FileSystemWatcher(Folder) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
            FileSystemEventHandler changed = (_, _) => Later();
            _watcher.Changed += changed; _watcher.Created += changed; _watcher.Renamed += (_, _) => Later();
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception) { _watcher = null; }   // a folder that cannot be watched: changes are still seen when you save
    }

    /// <summary>Waits a moment after the last change event (a program often writes a file in several steps), then checks.</summary>
    private void Later()
    {
        lock (_drafts)
        {
            _debounce ??= new Timer(_ => Dispatcher.UIThread.Post(CheckDisk));
            _debounce.Change(400, Timeout.Infinite);   // each new event moves the check later
        }
    }

    /// <summary>Lets go of the Templates folder (Windows does not rename a folder that is watched) until <see cref="Resume"/>.</summary>
    public void Pause() { _paused = _watcher is not null; _watcher?.Dispose(); _watcher = null; }
    public void Resume() { if (_paused) StartWatching(); _paused = false; }
    private bool _paused;

    public void Dispose() { _watcher?.Dispose(); _watcher = null; _debounce?.Dispose(); _debounce = null; }
}
