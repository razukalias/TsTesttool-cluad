using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LoadTestingTool.Editing;
using LoadTestingTool.Reporting;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>The mark on a cell that is not what it was in the run shown.</summary>
public sealed record ChangedCell(bool NewColumn, string Tip);

// The workbook has changed since the run that is shown: a line above the table (earlier runs), a mark on the cells, and the workbook as it was.
public sealed partial class DataEditorViewModel
{
    private const int MaxLines = 200, MaxVersionsChecked = 10;

    private readonly Dictionary<string, WorkbookComparison> _comparisons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Hash, WorkbookDocument Document)> _oldDocuments = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Hash, DateTime Now), bool> _versionDiffers = [];
    private readonly HashSet<string> _otherVersionRuns = new(StringComparer.OrdinalIgnoreCase);
    private int _changesRequest;
    private Avalonia.Threading.DispatcherTimer? _changesTimer;

    /// <summary>The latest reading of the old workbooks; tests wait for it.</summary>
    internal Task WorkbookChangesReady { get; private set; } = Task.CompletedTask;

    /// <summary>Raised when the marks of the cells and headers must be drawn again.</summary>
    public event EventHandler? WorkbookChangesChanged;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ChangesBarVisible)), NotifyPropertyChangedFor(nameof(ChangesChipVisible))] private bool _hasWorkbookChanges;
    [ObservableProperty] private string _workbookChangesText = string.Empty;
    [ObservableProperty] private string _workbookChangesChip = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ChangesBarVisible)), NotifyPropertyChangedFor(nameof(ChangesChipVisible))] private bool _changesCollapsed = EditorSettings.Load().WorkbookChangesCollapsed;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ChangesListButton))] private bool _changesListOpen;
    /// <summary>The earlier run shown kept no copy of its workbook.</summary>
    [ObservableProperty] private bool _workbookNotKept;

    public ObservableCollection<string> WorkbookChangeLines { get; } = [];
    public string ChangesListButton => ChangesListOpen ? "Hide the list" : "What changed?";
    public bool ChangesBarVisible => HasWorkbookChanges && !ChangesCollapsed;
    public bool ChangesChipVisible => HasWorkbookChanges && ChangesCollapsed;

    [RelayCommand] private void ToggleChangesList() => ChangesListOpen = !ChangesListOpen;
    [RelayCommand] private void CollapseChanges() => SetCollapsed(true);
    [RelayCommand] private void ExpandChanges() => SetCollapsed(false);

    private void SetCollapsed(bool value)
    {
        ChangesCollapsed = value;
        var settings = EditorSettings.Load();   // kept for other suites and the next start
        settings.WorkbookChangesCollapsed = value;
        settings.Save();
    }

    /// <summary>False for a suite that was not opened yet: its old workbooks are read when it is.</summary>
    internal bool IsShown
    {
        get => _isShown;
        set { if (_isShown == value) return; _isShown = value; if (value) RefreshWorkbookChanges(); }
    }
    private bool _isShown = true;

    /// <summary>The run a row's result comes from: a later run that did not run the row leaves its older result there.</summary>
    private string? RunOf(DataRowViewModel row) => _results is null || IsEmptyStart ? null : row.Outcome is { } outcome ? outcome.FromRunId ?? _results.RunId : ShowingEarlierRun ? _results.RunId : null;

    /// <summary>What is different about a cell since the run its row's result comes from; null when nothing is, or when it is not known.</summary>
    public ChangedCell? ChangeAt(DataRowViewModel row, int cellIndex)
    {
        if (cellIndex < 1 || cellIndex > Columns.Count || RunOf(row) is not { } run || !_comparisons.TryGetValue(run, out var comparison)) return null;
        var column = Columns[cellIndex - 1];
        var response = column.Group == ColumnGroup.Response;
        if ((response ? row.Response : row.Request) is not { } cells) return null;
        var now = cells.GetAt(column.SheetColumn);
        if (comparison.IsNewColumn(response, column.SheetColumn))
            return now.Trim().Length == 0 || comparison.IsNewRow(row.Request) ? null : new ChangedCell(true, $"This column was not in the workbook in the run of {RowOutcome.RunTime(run)}.");
        return comparison.Was(response, cells, column.SheetColumn) is { } was
            ? new ChangedCell(false, $"In the run of {RowOutcome.RunTime(run)}: {WorkbookComparison.Shown(column.Title, was)}\nNow: {WorkbookComparison.Shown(column.Title, now)}") : null;
    }

    /// <summary>The column was added after the earlier run that is shown.</summary>
    public bool IsNewColumn(GridColumn column) => ShowingEarlierRun && _results is { } r && _comparisons.TryGetValue(r.RunId, out var comparison) && comparison.IsNewColumn(column.Group == ColumnGroup.Response, column.SheetColumn);

    /// <summary>Reads the workbooks of the runs whose results are shown (once per version, not on the UI thread) and compares them.</summary>
    private void RefreshWorkbookChanges()
    {
        if (IsOldVersion || !IsShown) return;
        var request = ++_changesRequest;
        if (_results is not { IsEmptyStart: false } results) { _comparisons.Clear(); _otherVersionRuns.Clear(); ShowWorkbookChanges(false); return; }
        var shown = results.RunId;
        var runs = new[] { shown }.Concat(results.Rows.Values.Select(r => r.FromRunId).OfType<string>().Distinct().OrderDescending().Take(5)).ToList();
        var history = HistoryFolderPath;
        var known = _oldDocuments.ToDictionary(p => p.Key, p => p.Value.Hash);
        var listed = results.Runs.Select(r => r.RunId).Take(100).ToList();
        var checkedVersions = new Dictionary<(string, DateTime), bool>(_versionDiffers);
        WorkbookChangesReady = Work();

        async Task Work()
        {
            var read = await Task.Run(() =>
            {
                var found = new Dictionary<string, (string Hash, WorkbookDocument? Document)>();
                foreach (var run in runs)
                {
                    if (WorkbookVersions.HashOf(history, run) is not { } hash) continue;
                    if (known.TryGetValue(run, out var same) && same == hash) { found[run] = (hash, null); continue; }
                    if (Open(run) is { } document) found[run] = (hash, document);
                }
                return found;
            });
            if (request != _changesRequest) return;
            foreach (var old in _oldDocuments.Keys.Except(read.Keys).ToList()) _oldDocuments.Remove(old);
            foreach (var (run, (hash, document)) in read) if (document is not null) _oldDocuments[run] = (hash, document);
            WorkbookNotKept = results.IsEarlierRun && !read.ContainsKey(shown);
            CompareWorkbooks();

            // the list of runs: which of them used another version than the file has now
            var now = ReadWriteTimeUtc();
            var others = await Task.Run(() =>
            {
                WorkbookDocument? today = null; var differs = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var opened = 0;
                foreach (var run in listed)
                {
                    if (WorkbookVersions.HashOf(history, run) is not { } hash) continue;
                    if (!checkedVersions.TryGetValue((hash, now), out var different))
                    {
                        if (opened++ >= MaxVersionsChecked) break;
                        try { today ??= WorkbookDocument.Load(WorkbookPath); } catch (Exception ex) when (Unreadable(ex)) { break; }
                        if (Open(run) is not { } old) continue;
                        checkedVersions[(hash, now)] = different = new WorkbookComparison(today, old).Any;
                    }
                    if (different) differs.Add(run);
                }
                return differs;
            });
            foreach (var (key, value) in checkedVersions) _versionDiffers[key] = value;
            if (request != _changesRequest || _otherVersionRuns.SetEquals(others)) return;
            _otherVersionRuns.Clear(); _otherVersionRuns.UnionWith(others);
            RefreshRunOptions();
        }

        WorkbookDocument? Open(string run)
        {
            if (WorkbookVersions.ContentOf(history, run) is not { } content) return null;
            try { return WorkbookDocument.LoadOldVersion(WorkbookPath, content); } catch (Exception ex) when (Unreadable(ex)) { return null; }
        }
    }

    private static bool Unreadable(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Xml.XmlException or FormatException;

    /// <summary>After an edit: soon, not at every key.</summary>
    private void CompareWorkbooksSoon()
    {
        if (_oldDocuments.Count == 0) return;
        _changesTimer ??= new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(400), Avalonia.Threading.DispatcherPriority.Background, (_, _) => { _changesTimer!.Stop(); CompareWorkbooks(); });
        _changesTimer.Stop(); _changesTimer.Start();
    }

    private void CompareWorkbooks()
    {
        _comparisons.Clear();
        foreach (var (run, (_, document)) in _oldDocuments) _comparisons[run] = new WorkbookComparison(_document, document);
        ShowWorkbookChanges(true);
    }

    private void ShowWorkbookChanges(bool compared)
    {
        var comparison = compared && ShowingEarlierRun && _results is { } r && _comparisons.TryGetValue(r.RunId, out var found) ? found : null;
        var changed = comparison is { Any: true };
        if (changed)
        {
            var count = comparison!.Changes.Count;
            WorkbookChangesText = $"The workbook has changed since this run ({RowOutcome.RunTime(_results!.RunId)}): {comparison.Summary}";
            WorkbookChangesChip = $"⚠ {count} {(count == 1 ? "change" : "changes")} ▾";
            var lines = comparison.Changes.Take(MaxLines).Select(c => c.Text).ToList();
            if (count > MaxLines) lines.Add($"… and {count - MaxLines} more");
            if (!lines.SequenceEqual(WorkbookChangeLines)) { WorkbookChangeLines.Clear(); foreach (var line in lines) WorkbookChangeLines.Add(line); }
        }
        else ChangesListOpen = false;
        if (!compared) WorkbookNotKept = false;
        HasWorkbookChanges = changed;
        foreach (var row in _allRows) row.NotInRun = comparison?.IsNewRow(row.Request) == true;
        WorkbookChangesChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- The workbook as it was --------------------------------------------------------------

    /// <summary>Shows another editor in place of this one; set by the shell.</summary>
    internal Action<DataEditorViewModel>? ShowEditor { get; set; }

    /// <summary>The editor of today's workbook, when this one only shows how the workbook was in a run. Nothing can be saved or run from here.</summary>
    public DataEditorViewModel? OldVersionOf { get; }
    public bool IsOldVersion => OldVersionOf is not null;
    public string OldVersionText { get; } = string.Empty;

    private readonly byte[] _oldContent = [];

    private DataEditorViewModel(DataEditorViewModel today, byte[] content, RunResults results)
    {
        OldVersionOf = today;
        _oldContent = content;
        OldVersionText = $"Read-only: the workbook as it was in the run of {RowOutcome.RunTime(results.RunId)}";
        WorkbookPath = today.WorkbookPath;
        InstanceName = today.InstanceName;
        _document = WorkbookDocument.LoadOldVersion(WorkbookPath, content);
        StepRows.CollectionChanged += (_, _) => { for (var i = 0; i < StepRows.Count; i++) StepRows[i].Position = i + 1; };
        RerunContextProvider = today.RerunContextProvider;
        _otherVersionRuns.UnionWith(today._otherVersionRuns);
        ShowInstance = today.ShowInstance;
        LoadTestcases(today.SelectedTestcase?.Index);
        InitSheets();
        ColumnsChanged += (_, _) => { if (ShowRecord) BuildRecord(); };
        ApplyResults(results);
    }

    [RelayCommand]
    private void ShowAsItWas()
    {
        if (_results is not { } results || ShowEditor is null) return;
        if (WorkbookVersions.ContentOf(HistoryFolderPath, results.RunId) is not { } content) { ShowStatus("The workbook of this run was not kept.", isError: true); return; }
        try { ShowEditor(new DataEditorViewModel(this, content, results)); }
        catch (Exception ex) when (Unreadable(ex)) { ShowStatus($"The workbook of this run cannot be read: {ex.Message}", isError: true); }
    }

    [RelayCommand]
    private void BackToToday() { if (OldVersionOf is { } today) today.ShowEditor?.Invoke(today); }

    /// <summary>An edit reached the old version (a menu, a wizard): it is taken back at once, so nobody thinks it was saved.</summary>
    private void TakeBackEditOfOldVersion()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _document = WorkbookDocument.LoadOldVersion(WorkbookPath, _oldContent);
            ClearUndoHistory();
            _templates?.DiscardAll();
            LoadTestcases(SelectedTestcase?.Index);
            InitSheets();
            ShowStatus("Not changed: this is the workbook as it was in an earlier run. Press Back to today's workbook to edit.", isError: true);
        });
    }
}
