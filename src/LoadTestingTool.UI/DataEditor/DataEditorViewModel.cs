using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LoadTestingTool.Editing;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>
/// Edit a workbook's data rows testcase by testcase: each grid line pairs a request row with its response
/// row, and only the columns that matter to the selected testcase are shown.
/// </summary>
public sealed partial class DataEditorViewModel : ObservableObject
{
    private static readonly HashSet<string> ReservedColumns = new(["testcaseindex", "testcase", "dataid"], StringComparer.OrdinalIgnoreCase);

    private WorkbookDocument _document;
    private readonly List<DataRowViewModel> _allRows = [];
    private bool _loading;

    public DataEditorViewModel(string workbookPath, string? instanceName = null)
    {
        WorkbookPath = Path.GetFullPath(workbookPath);
        InstanceName = string.IsNullOrWhiteSpace(instanceName) ? Path.GetFileNameWithoutExtension(workbookPath) : instanceName;
        _document = WorkbookDocument.Load(WorkbookPath);
        RememberFileTime();
        StepRows.CollectionChanged += (_, _) => { for (var i = 0; i < StepRows.Count; i++) StepRows[i].Position = i + 1; };
        LoadTestcases(null);
        InitSheets();
        ColumnsChanged += (_, _) => { if (ShowRecord) BuildRecord(); };
        if (RecoverEarlierEdits() is { } recoveredNotice) ShowStatus(recoveredNotice, isError: true);
        StartRecovery();
    }

    /// <summary>Drops config columns that steps no longer use (see <see cref="LegacyColumns"/>). Done when saving, so opening a workbook never changes it.</summary>
    private List<string> RemoveLegacyColumns()
    {
        var removed = new List<string>();
        for (var i = _document.Config.ColumnCount - 1; i >= 0; i--)
        {
            var header = _document.Config.Headers[i];
            if (!LegacyColumns.IsLegacy(header)) continue;
            _document.Config.RemoveColumn(i);
            removed.Insert(0, header);
        }
        return removed;
    }

    public string WorkbookPath { get; }
    public string InstanceName { get; }
    public string FileName => Path.GetFileName(WorkbookPath);

    /// <summary>Backup created by the most recent save, if any; the dashboard uses it to know the file changed.</summary>
    public string? LastBackupPath { get; private set; }

    public ObservableCollection<TestcaseItem> Testcases { get; } = [];
    public BulkObservableCollection<DataRowViewModel> VisibleRows { get; } = new();
    public ObservableCollection<ProblemViewModel> Problems { get; } = [];
    public IReadOnlyList<GridColumn> Columns { get; private set; } = [];

    /// <summary>Raised after the set of grid columns changed, so the view can rebuild them.</summary>
    public event EventHandler? ColumnsChanged;

    /// <summary>Raised just before the workbook is written, so open template editors can write their files in the same click.</summary>
    public event Action? SavingWorkbook;

    /// <summary>Raised after the workbook was written to disk, with its path, so the dashboard can recheck the instance.</summary>
    public event Action<string>? WorkbookSaved;

    /// <summary>Raised when the window should close (after saving or discarding).</summary>
    public event EventHandler? CloseRequested;

    [ObservableProperty] private TestcaseItem? _selectedTestcase;
    [ObservableProperty] private DataRowViewModel? _selectedRow;
    [ObservableProperty] private ProblemViewModel? _selectedProblem;
    [ObservableProperty] private string _filterText = string.Empty;
    // On by default: selecting a testcase shows every step's columns like the instance view does (untick "Show every column" to narrow it to the steps of the testcase).
    [ObservableProperty] private bool _showAllColumns = true;
    [ObservableProperty] private bool _conflictVisible;
    [ObservableProperty] private bool _closePromptVisible;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(SaveStatusText), nameof(SaveStatusColor))]
    private bool _isDirty;

    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _statusIsError;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasNoProblems), nameof(ProblemSummary))]
    private int _errorCount;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasNoProblems), nameof(ProblemSummary))]
    private int _warningCount;

    public string SaveStatusText => HasUnsavedChanges ? (HasUnsavedTemplates ? UnsavedSummary : "Unsaved changes") : "All changes saved";
    public string SaveStatusColor => HasUnsavedChanges ? "#F6C76B" : "#39D39B";
    public bool HasNoProblems => ErrorCount == 0 && WarningCount == 0;
    public string ProblemSummary => HasNoProblems ? "No problems" : $"{ErrorCount} {(ErrorCount == 1 ? "error" : "errors")}, {WarningCount} {(WarningCount == 1 ? "warning" : "warnings")}";
    public string RowCountText => FilterText.Length == 0 && RowNumberFilter.Trim().Length == 0 && ColumnFilters.Count == 0 && !ShowFailedOnly && !ShowPassedOnly && !ShowDifferingOnly ? $"{VisibleRows.Count} {(VisibleRows.Count == 1 ? "row" : "rows")}" : $"{VisibleRows.Count} of {_allRows.Count} rows";

    // ---- Selection and filtering ---------------------------------------------------------

    partial void OnSelectedTestcaseChanged(TestcaseItem? value)
    {
        if (value is not null) ShowInstance = false;
        if (_loading) return;
        ResetStepFilter();   // choosing a testcase (or the instance) shows all its steps again
        BuildRows();
    }

    /// <summary>
    /// True while the instance itself is selected: the grid shows the rows of every testcase and the step list holds every
    /// step, and no testcase is selected, so actions that need one do nothing until a testcase is chosen.
    /// </summary>
    [ObservableProperty] private bool _showInstance;

    /// <summary>Shows the whole instance (all testcases) instead of one testcase.</summary>
    public void ShowWholeInstance()
    {
        ShowInstance = true;
        if (SelectedTestcase is not null) SelectedTestcase = null;   // rebuilds through OnSelectedTestcaseChanged
        else BuildRows();
    }

    partial void OnShowAllColumnsChanged(bool value)
    {
        if (!_loading) BuildRows();
    }

    // ---- Step filter: narrow the data grid to one step's columns ---------------------------

    public const string AllSteps = "All steps";
    private bool _refreshingStepOptions;

    public ObservableCollection<string> StepFilterOptions { get; } = [AllSteps];

    [ObservableProperty] private string? _stepFilter = AllSteps;

    private bool FilteringByStep => StepFilter is { } f && f != AllSteps;

    partial void OnStepFilterChanged(string? value)
    {
        if (_loading || _refreshingStepOptions) return;
        BuildRows();
        RefreshExtraColumns();
    }

    private void ResetStepFilter()
    {
        _refreshingStepOptions = true;
        try { StepFilter = AllSteps; }
        finally { _refreshingStepOptions = false; }
    }

    /// <summary>Rebuilds the dropdown from the selected testcase's steps, keeping the chosen step when it still exists.</summary>
    private void RefreshStepOptions()
    {
        var keep = StepFilter;
        var wanted = new List<string> { AllSteps };
        if (SelectedTestcase is not null || ShowInstance)
            foreach (var row in _document.Config.Rows.Where(r => !r.IsBlank && (SelectedTestcase is not { } chosen || WorkbookDocument.EffectiveIndex(r) == chosen.Index)))
            {
                var name = row.Get("stepname").Trim();
                if (name.Length > 0 && !wanted.Contains(name, StringComparer.OrdinalIgnoreCase)) wanted.Add(name);
            }
        _refreshingStepOptions = true;
        try
        {
            // Touch the list only when it really changed: when the user picks a step in the box, this runs from inside the box's own selection
            // update, and clearing the list then makes the box throw "Source collection was modified during selection update".
            if (!StepFilterOptions.SequenceEqual(wanted, StringComparer.Ordinal))
            {
                StepFilterOptions.Clear();
                foreach (var name in wanted) StepFilterOptions.Add(name);
            }
            StepFilter = StepFilterOptions.FirstOrDefault(o => string.Equals(o, keep, StringComparison.OrdinalIgnoreCase)) ?? AllSteps;
        }
        finally { _refreshingStepOptions = false; }
    }

    /// <summary>From the Steps tab: show just the selected step's request and response columns in the data grid.</summary>
    [RelayCommand]
    private void ShowStepData()
    {
        if (SelectedStep is not { } step) return;
        var name = step.CurrentName.Trim();
        if (name.Length == 0) return;
        _refreshingStepOptions = true;
        try
        {
            if (!StepFilterOptions.Contains(name, StringComparer.OrdinalIgnoreCase)) StepFilterOptions.Add(name);
            StepFilter = StepFilterOptions.First(o => string.Equals(o, name, StringComparison.OrdinalIgnoreCase));
        }
        finally { _refreshingStepOptions = false; }
        _dataStale = false;
        ShowSteps = false;
        BuildRows();
    }

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    partial void OnSelectedProblemChanged(ProblemViewModel? value)
    {
        if (value is null) return;
        GoToProblem(value);
        SelectedProblem = null;
    }

    private void LoadTestcases(int? keepIndex)
    {
        _loading = true;
        try
        {
            Testcases.Clear();
            foreach (var info in _document.GetTestcases())
                Testcases.Add(Track(new TestcaseItem(info, _document.GetDataIds(info.Index).Count)));
            SelectedTestcase = ShowInstance ? null : Testcases.FirstOrDefault(t => t.Index == keepIndex) ?? Testcases.FirstOrDefault();
        }
        finally { _loading = false; }
        UpdateTestcaseResults();
        BuildRows();
        Revalidate();
    }

    private void BuildRows()
    {
        RefreshStepOptions();
        RememberTicks();
        _allRows.Clear();
        SelectedRow = null;
        _responseLookup = BuildResponseLookup();
        try { BuildRowsCore(); }
        finally { _responseLookup = null; }
    }

    private void BuildRowsCore()
    {
        var testcase = SelectedTestcase;
        if (testcase is null && ShowInstance)
        {
            var all = _document.Request.Rows.Where(r => !r.IsBlank).Select(r => (Request: r, Response: FindResponse(r))).ToList();
            var steps = _document.Config.Rows.Where(r => !r.IsBlank).Select(r => r.Get("stepname").Trim()).Where(n => n.Length > 0).ToList();
            Columns = BuildColumns(steps, all, withTestcaseColumns: true);
            foreach (var pair in all) _allRows.Add(new DataRowViewModel(WorkbookDocument.EffectiveIndex(pair.Request), pair.Request, pair.Response, Columns, OnCellEdited, _document.Request, _document.Response));
            AssignOutcomes();
            RestoreTicks();
            RefreshFilterColumns();
            ColumnsChanged?.Invoke(this, EventArgs.Empty);
            ApplyFilter();
            SelectedRow = VisibleRows.FirstOrDefault();
            BuildSteps();
            return;
        }
        if (testcase is null)
        {
            Columns = [];
            VisibleRows.Clear();
            ColumnsChanged?.Invoke(this, EventArgs.Empty);
            OnPropertyChanged(nameof(RowCountText));
            BuildSteps();
            return;
        }

        var pairs = _document.Request.Rows
            .Where(r => !r.IsBlank && WorkbookDocument.EffectiveIndex(r) == testcase.Index)
            .Select(r => (Request: r, Response: FindResponse(r)))
            .ToList();
        Columns = BuildColumns(testcase.Steps, pairs);
        foreach (var pair in pairs) _allRows.Add(new DataRowViewModel(testcase.Index, pair.Request, pair.Response, Columns, OnCellEdited, _document.Request, _document.Response));
        AssignOutcomes();
        RestoreTicks();
        RefreshFilterColumns();
        ColumnsChanged?.Invoke(this, EventArgs.Empty);
        ApplyFilter();
        SelectedRow = VisibleRows.FirstOrDefault();
        BuildSteps();
    }

    private void ApplyFilter()
    {
        var text = FilterText.Trim();
        var keep = SelectedRow;
        var numbers = ParseRowNumbers(RowNumberFilter);
        var shown = new List<DataRowViewModel>();
        for (var n = 0; n < _allRows.Count; n++)
        {
            var row = _allRows[n];
            if (numbers.Count > 0 && !numbers.Contains(n + 1)) continue;
            if (ShowFailedOnly && !RowFailed(row)) continue;
            if (ShowPassedOnly && !RowPassed(row)) continue;
            if (ShowDifferingOnly && !row.EnvDiffers) continue;
            if (!PassesColumnFilters(row)) continue;
            if (text.Length == 0 || row.Cells.Any(c => c.Contains(text, StringComparison.OrdinalIgnoreCase)))
                shown.Add(row);
        }
        VisibleRows.ReplaceAll(shown);   // one notification, not one per row
        if (keep is not null && VisibleRows.Contains(keep)) SelectedRow = keep;
        OnPropertyChanged(nameof(RowCountText));
        if (ShowFailedCells) RefreshFailedCells();   // the shown rows changed (a filter, or Undo / Redo rebuilt them)
        if (ColumnFilterOn) RefreshFailedColumns();
    }

    /// <summary>
    /// Request and response columns relevant to the testcase: those for its own steps, columns not tied to
    /// any step, and any column that already holds a value in one of its rows. Everything else is hidden
    /// unless "show every column" is on.
    /// </summary>
    private IReadOnlyList<GridColumn> BuildColumns(IEnumerable<string> stepNames, List<(TableRow Request, TableRow? Response)> pairs, bool withTestcaseColumns = false)
    {
        var steps = new HashSet<string>(stepNames, StringComparer.OrdinalIgnoreCase);
        var columns = new List<GridColumn>();
        var cell = 1;
        if (withTestcaseColumns)   // with several testcases in the grid, say which one each row belongs to
            foreach (var name in new[] { "testcaseindex", "testcase" })
                if (_document.Request.FindColumn(name) is >= 0 and var at) columns.Add(new GridColumn(_document.Request.Headers[at], ColumnGroup.Request, cell++, at));

        var requestHeaders = _document.Request.Headers;
        for (var i = 0; i < requestHeaders.Count; i++)
        {
            var header = requestHeaders[i];
            if (ReservedColumns.Contains(header)) continue;
            var prefix = RequestStepPrefix(header);
            var relevant = FilteringByStep
                ? prefix is null || string.Equals(prefix, StepFilter, StringComparison.OrdinalIgnoreCase)   // shared variables (no step) belong to every step
                : ShowAllColumns || prefix is null || steps.Contains(prefix) || pairs.Any(p => !string.IsNullOrWhiteSpace(p.Request.GetAt(i)));
            if (relevant && KeepColumn(header, p => p.Request.GetAt(i), pairs)) columns.Add(new GridColumn(header, ColumnGroup.Request, cell++, i));
        }

        var responseHeaders = _document.Response.Headers;
        for (var i = 0; i < responseHeaders.Count; i++)
        {
            var header = responseHeaders[i];
            if (ReservedColumns.Contains(header)) continue;
            var prefix = ResponseStepPrefix(header);
            var relevant = FilteringByStep
                ? prefix is null || string.Equals(prefix, StepFilter, StringComparison.OrdinalIgnoreCase)   // shared variables (no step) belong to every step
                : ShowAllColumns || prefix is null || steps.Contains(prefix) || pairs.Any(p => p.Response is { } r && !string.IsNullOrWhiteSpace(r.GetAt(i)));
            if (relevant && KeepColumn(DisplayResponseHeader(header), p => p.Response?.GetAt(i) ?? string.Empty, pairs)) columns.Add(new GridColumn(DisplayResponseHeader(header), ColumnGroup.Response, cell++, i));
        }
        return columns;
    }

    private bool KeepColumn(string header, Func<(TableRow Request, TableRow? Response), string> cellOf, List<(TableRow Request, TableRow? Response)> pairs)
    {
        if (!HasColumnFilters) return true;
        if (!MatchesAny(header, FilterTerms(HeaderFilter))) return false;
        var values = FilterTerms(ValueFilter);
        if (values.Length == 0) return true;
        var numbers = ParseRowNumbers(RowNumberFilter);
        for (var n = 0; n < pairs.Count; n++)
            if ((numbers.Count == 0 || numbers.Contains(n + 1)) && MatchesAny(cellOf(pairs[n]), values)) return true;
        return false;
    }

    private static string? RequestStepPrefix(string header)
    {
        var dot = header.IndexOf('.');
        return dot > 0 ? header[..dot] : null;
    }

    private static string? ResponseStepPrefix(string header)
    {
        var text = header.Trim();
        if (text.StartsWith('{') && text.IndexOf('}') is var closing and > 0) text = text[(closing + 1)..];
        var dot = text.IndexOf('.');
        return dot > 0 ? text[..dot].Trim() : null;
    }

    private static string DisplayResponseHeader(string header)
        => header.StartsWith("{eq}", StringComparison.OrdinalIgnoreCase) ? header[4..] : header;

    private TableRow? FindResponse(TableRow request)
    {
        var index = WorkbookDocument.EffectiveIndex(request);
        var dataId = request.Get("dataid").Trim();
        if (_responseLookup is { } lookup) return lookup.TryGetValue((index, dataId), out var found) ? found : null;
        return _document.Response.Rows.FirstOrDefault(r => WorkbookDocument.EffectiveIndex(r) == index
            && string.Equals(r.Get("dataid").Trim(), dataId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>While the rows are being built: the response row of each (testcase, data ID), the first one when there are several.</summary>
    private Dictionary<(int Index, string DataId), TableRow>? _responseLookup;

    private sealed class ResponseKeyComparer : IEqualityComparer<(int Index, string DataId)>
    {
        public static readonly ResponseKeyComparer Instance = new();
        public bool Equals((int Index, string DataId) a, (int Index, string DataId) b) => a.Index == b.Index && string.Equals(a.DataId, b.DataId, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((int Index, string DataId) key) => HashCode.Combine(key.Index, StringComparer.OrdinalIgnoreCase.GetHashCode(key.DataId));
    }

    /// <summary>Finding each row's response by scanning all response rows made building the rows slow for big instances (rows × rows); one pass is enough.</summary>
    private Dictionary<(int Index, string DataId), TableRow> BuildResponseLookup()
    {
        var lookup = new Dictionary<(int, string), TableRow>(ResponseKeyComparer.Instance);
        foreach (var row in _document.Response.Rows) lookup.TryAdd((WorkbookDocument.EffectiveIndex(row), row.Get("dataid").Trim()), row);
        return lookup;
    }

    // ---- Editing -------------------------------------------------------------------------

    private const int MaxCellLength = 32767;

    private void OnCellEdited(DataRowViewModel row, int cellIndex, string value)
    {
        if (ShowDifferingColumns) Avalonia.Threading.Dispatcher.UIThread.Post(RefreshDifferingColumns);   // after the edit is in: the columns that differ may have changed
        if (cellIndex == 0 && value == row.CurrentDataId) return;
        if (cellIndex > 0)
        {
            var shown = Columns[cellIndex - 1];
            var existing = shown.Group == ColumnGroup.Request ? row.Request.GetAt(shown.SheetColumn) : row.Response?.GetAt(shown.SheetColumn) ?? string.Empty;
            if (existing == value) return;
            if (value.Length > MaxCellLength)
            {
                // Excel cannot hold it: keep the old value instead of an unsaveable one.
                row.SetCellSilently(cellIndex, existing);
                ShowStatus($"Not changed: the value is {value.Length:N0} characters and a cell holds at most {MaxCellLength:N0}. Save it as a text file in the suite's Files folder and put <from_filepath>file name in the cell.", isError: true);
                return;
            }
        }
        if (cellIndex == 0)
        {
            Record($"rename data ID {row.CurrentDataId}");
            try
            {
                if (!_document.RenameDataRow(row.TestcaseIndex, row.CurrentDataId, value))
                {
                    // The row was never paired by ID (for example its ID was empty): set it on the rows we hold.
                    row.Request.Set("dataid", value);
                    row.Response?.Set("dataid", value);
                }
                row.CurrentDataId = value.Trim();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                DiscardLastRecord();
                row.SetCellSilently(0, row.CurrentDataId);
                ShowStatus(ex is ArgumentException ? "A data ID cannot be empty." : ex.Message, isError: true);
                return;
            }
        }
        else
        {
            var column = Columns[cellIndex - 1];
            // Typing in a cell saves at every key; the keys of one cell are one undo step (and one copy of the workbook, not one per key).
            var previous = column.Group == ColumnGroup.Request ? row.Request.GetAt(column.SheetColumn) : row.Response?.GetAt(column.SheetColumn) ?? string.Empty;
            if (!(IsOneKey(previous, value) && ContinuesTyping(row, cellIndex))) Record($"edit {column.Title} of {row.CurrentDataId}");
            RememberTyping(row, cellIndex);
            if (column.Group == ColumnGroup.Request) row.Request.SetAt(column.SheetColumn, value);
            else EnsureResponse(row).SetAt(column.SheetColumn, value);
        }
        MarkChanged();
        if (cellIndex > 0) { row.RefreshStanding(); UpdateRunSummary(); }   // a bug tag written or removed changes whether the row failed
        if (ShowFailedCells) RefreshFailedCells();   // an edited cell may have become (or stopped being) a failed one
        if (ColumnFilterOn) RefreshFailedColumns();
    }

    private TableRow EnsureResponse(DataRowViewModel row)
    {
        if (row.Response is { } existing) return existing;
        var created = _document.Response.AddRow();
        created["testcaseindex"] = row.TestcaseIndex.ToString(CultureInfo.InvariantCulture);
        created["testcase"] = row.Request.Get("testcase");
        created["dataid"] = row.CurrentDataId;
        row.Response = created;
        return created;
    }

    [RelayCommand]
    private void AddRow()
    {
        if (SelectedTestcase is not { } testcase) return;
        AppendRow(testcase, NextDataId(testcase), copyFrom: null);
    }

    [RelayCommand]
    private void DuplicateRow()
    {
        if (SelectedTestcase is not { } testcase || SelectedRow is not { } source) return;
        AppendRow(testcase, NextDataId(testcase), source);
    }

    private void AppendRow(TestcaseItem testcase, string dataId, DataRowViewModel? copyFrom)
    {
        Record(copyFrom is null ? $"add row {dataId}" : $"duplicate row as {dataId}");
        var (request, response) = _document.AddDataRow(testcase.Index, dataId);
        if (copyFrom is not null)
        {
            CopyValues(copyFrom.Request, request, _document.Request);
            if (copyFrom.Response is { } sourceResponse) CopyValues(sourceResponse, response, _document.Response);
        }
        ClearRowFilters();
        var row = new DataRowViewModel(testcase.Index, request, response, Columns, OnCellEdited, _document.Request, _document.Response);
        _allRows.Add(row);
        ApplyFilter();
        testcase.RowCount++;
        SelectedRow = row;
        MarkChanged();
        ShowStatus($"Added row {dataId}. It is saved with the workbook.", isError: false);
    }

    private static void CopyValues(TableRow from, TableRow to, SheetTable table)
    {
        for (var i = 0; i < table.ColumnCount; i++)
            if (!ReservedColumns.Contains(table.Headers[i])) to.SetAt(i, from.GetAt(i));
    }

    [RelayCommand]
    private void RemoveRow()
    {
        if (SelectedTestcase is not { } testcase || SelectedRow is not { } row) return;
        Record($"remove row {row.CurrentDataId}");
        _document.Request.RemoveRow(row.Request);
        if (row.Response is not null) _document.Response.RemoveRow(row.Response);
        _allRows.Remove(row);
        VisibleRows.Remove(row);
        testcase.RowCount = Math.Max(0, testcase.RowCount - 1);
        MarkChanged();
        ShowStatus($"Removed row {row.CurrentDataId}. Reload to bring it back until you save.", isError: false);
    }

    /// <summary>Numbers the later rows of every Data ID a testcase holds twice or more (all testcases), on the request and response sheets. One Undo step.</summary>
    [RelayCommand]
    public void FixDuplicateDataIds()
    {
        Record("fix duplicate Data IDs");
        var renames = _document.FixDuplicateDataIds();
        if (renames.Count == 0) { DiscardLastRecord(); ShowStatus("No Data ID appears twice in a testcase.", isError: false); return; }
        var keep = SelectedTestcase?.Index;
        LoadTestcases(keep);
        MarkChanged();
        var shown = string.Join(", ", renames.Take(5).Select(r => $"{r.Old} → {r.New}"));
        ShowStatus($"Renamed {renames.Count} duplicate Data ID{(renames.Count == 1 ? "" : "s")}: {shown}{(renames.Count > 5 ? $" (+{renames.Count - 5} more)" : "")}. Undo puts them back.", isError: false);
    }

    private string NextDataId(TestcaseItem testcase)
    {
        var ids = _document.GetDataIds(testcase.Index);
        var taken = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
        var match = Regex.Match(ids.LastOrDefault() ?? string.Empty, @"^(.*?)(\d{1,9})$");
        var prefix = match.Success ? match.Groups[1].Value : "ROW";
        var width = match.Success ? match.Groups[2].Length : 3;
        var number = match.Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : ids.Count;
        string candidate;
        do
        {
            number++;
            candidate = prefix + number.ToString(CultureInfo.InvariantCulture).PadLeft(width, '0');
        }
        while (taken.Contains(candidate));
        return candidate;
    }

    private void MarkChanged()
    {
        if (IsOldVersion) { TakeBackEditOfOldVersion(); return; }
        CompareWorkbooksSoon();
        IsDirty = _document.IsDirty;
        Revalidate();
        RefreshPreview();
    }

    // ---- Problems ------------------------------------------------------------------------

    private void Revalidate()
    {
        var problems = _document.Validate();
        Problems.Clear();
        foreach (var problem in problems.OrderBy(p => p.Severity)) Problems.Add(new ProblemViewModel(problem));
        ErrorCount = problems.Count(p => p.Severity == ProblemSeverity.Error);
        WarningCount = problems.Count - ErrorCount;
    }

    private void GoToProblem(ProblemViewModel item)
    {
        var row = item.Problem.Row;
        var onDataSheet = item.Problem.Sheet == _document.Request.SheetName || item.Problem.Sheet == _document.Response.SheetName;
        var onConfig = item.Problem.Sheet == _document.Config.SheetName;
        if (row is null || (!onDataSheet && !onConfig))
        {
            ShowStatus("That problem is about a column, not a row.", isError: false);
            return;
        }
        var index = WorkbookDocument.EffectiveIndex(row);
        if (SelectedTestcase?.Index != index)
        {
            var testcase = Testcases.FirstOrDefault(t => t.Index == index);
            if (testcase is null) { ShowStatus($"Testcase {index} has no steps, so its rows are not shown here.", isError: false); return; }
            SelectedTestcase = testcase;
        }
        if (onConfig)
        {
            ShowSteps = true;
            SelectedStep = StepRows.FirstOrDefault(r => r.Row == row);
            return;
        }
        ShowSteps = false;
        ClearRowFilters();
        var target = _allRows.FirstOrDefault(r => r.Request == row || r.Response == row);
        if (target is not null) SelectedRow = target;
    }

    // ---- Saving, reloading, closing ------------------------------------------------------

    [RelayCommand]
    private void Save() => SaveCore(new WorkbookSaveOptions());

    /// <summary>True after a save failed because Excel (or another program) holds the workbook open. Cleared by the next successful save.</summary>
    [ObservableProperty] private bool _excelOpen;

    [RelayCommand]
    private void OverwriteAndSave() => SaveCore(new WorkbookSaveOptions { OverwriteExternalChanges = true });

    private bool SaveCore(WorkbookSaveOptions options, bool allowInvalidTemplates = false)
    {
        if (IsOldVersion) { ShowStatus("This is the workbook as it was in an earlier run; it is not saved.", isError: true); return false; }
        try
        {
            if (AskAboutRenamedReferences()) return false;
            if (IsDirty && !options.OverwriteExternalChanges && CheckFileChanged()) return false;   // the file has another modified time: ask first
            options = new LoadTestingTool.Editing.WorkbookSaveOptions { CreateBackup = options.CreateBackup, BackupFolder = options.BackupFolder, OverwriteExternalChanges = options.OverwriteExternalChanges, FixRenamedReferences = _fixReferencesChoice ?? true };
            var keepRow = SelectedRow?.Cells[0];
            SavingWorkbook?.Invoke(); // open step forms take a template name still being typed
            // the templates first: a template written for a step that had none gives the step its name, which the workbook then saves
            if (SaveTemplates(allowInvalidTemplates) is not { } templates) return false;
            TemplateProblemVisible = false;
            if (!IsDirty && templates.Count > 0)
            {
                ShowStatus($"Saved {TemplateList(templates)}.", isError: false);
                RefreshPreview();
                return true;
            }
            RemoveLegacyColumns();
            options.BackupFolder ??= DataEngineBackup.ConfiguredFolder(WorkbookPath);
            var result = _document.Save(options);
            ExcelOpen = false;
            if (result.Saved) { ClearUndoHistory(); _referenceScan = null; RememberFileTime(); }
            if (result.RequiresReload) ReloadAfterRowsMoved(keepRow);
            ConflictVisible = false;
            IsDirty = _document.IsDirty;
            if (result.BackupPath is not null) LastBackupPath = result.BackupPath;
            Revalidate();
            if (result.Saved) { WorkbookSaved?.Invoke(WorkbookPath); RefreshWorkbookChanges(); }
            var parts = new List<string>();
            if (result.RowsInserted > 0) parts.Add($"Inserted {result.RowsInserted / 2} {(result.RowsInserted / 2 == 1 ? "row" : "rows")} in the request and response sheets");
            if (result.RowsReordered > 0) parts.Add($"Put the rows of each testcase together in testcase order ({result.RowsReordered} {(result.RowsReordered == 1 ? "row" : "rows")} moved)");
            if (result.OtherRowsInserted > 0) parts.Add($"Inserted {result.OtherRowsInserted} {(result.OtherRowsInserted == 1 ? "row" : "rows")} in other sheets");
            var references = $"{result.ReferencesRenumbered} {(result.ReferencesRenumbered == 1 ? "reference" : "references")}";
            var moved = parts.Count > 0 ? $" {string.Join(" and ", parts)} and renumbered {references}."
                : result.ReferencesRenumbered > 0 ? $" Updated {references}." : string.Empty;
            var andTemplates = templates.Count > 0 ? $" and {TemplateList(templates)}" : string.Empty;
            ShowStatus(result.Saved
                ? $"Saved {FileName}{andTemplates}.{moved}{(result.BackupPath is null ? string.Empty : $" Backup copy: {result.BackupPath}")}"
                : "Nothing to save.", isError: false);
            if (templates.Count > 0) RefreshPreview();
            return true;
        }
        catch (WorkbookChangedException)
        {
            ConflictVisible = true;
            ShowStatus($"{FileName} changed on disk (for example in Excel) after you opened it.", isError: true);
        }
        catch (InvalidOperationException ex)
        {
            ShowStatus($"Not saved: {ex.Message}", isError: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ExcelOpen = true;   // shown only after a save really failed: probing for Excel beforehand gave false alarms (run in progress, previews, sync tools, a stale ~$ file)
            ShowStatus($"Not saved: {FileName} is open in Excel (or locked by another program). Your edits are still here. Close it there and press Save again.", isError: true);
        }
        return false;
    }

    private static string TemplateList(IReadOnlyList<string> files) => files.Count == 1 ? $"the template {files[0]}" : $"{files.Count} templates ({string.Join(", ", files)})";

    /// <summary>The workbook file was changed by another part of the app (for example an assertion fix): reloads it, unless there are unsaved edits that a reload would discard.</summary>
    public void ReloadAfterExternalChange(string reason = "by an assertion fix")
    {
        if (IsDirty) { ShowStatus($"The workbook was changed on disk ({reason}). Use Reload to see it — your unsaved edits would be lost.", isError: true); return; }
        Reload();
        ShowStatus($"Reloaded {FileName}: it was changed on disk {reason}.", isError: false);
    }

    /// <summary>Puts a backup in place of this workbook (the current one is backed up first) and reloads it. Returns the safety copy's path.</summary>
    public string? RestoreFrom(string backupPath)
    {
        if (IsOldVersion) throw new InvalidOperationException("an old version of the workbook is shown");
        if (IsRunning) throw new InvalidOperationException("the suite is running");
        if (IsDirty) throw new InvalidOperationException("the workbook has unsaved edits");
        var safety = WorkbookBackups.Restore(backupPath, WorkbookPath);
        Reload();
        ShowStatus($"Restored {FileName} from a backup." + (safety is null ? string.Empty : $" Previous version: {safety}"), isError: false);
        return safety;
    }

    [RelayCommand]
    private void Reload()
    {
        if (IsOldVersion) return;
        ClearReuseChoices();
        var keep = SelectedTestcase?.Index;
        _document = WorkbookDocument.Load(WorkbookPath);
        RememberFileTime();
        _referenceScan = null;
        ClearUndoHistory();
        ConflictVisible = false;
        ClosePromptVisible = false;
        IsDirty = false;
        _templates?.DiscardAll();   // Reload takes the templates from disk too
        ClearRowFilters();
        LoadTestcases(keep);
        InitSheets();
        RefreshWorkbookChanges();
        ShowStatus($"Reloaded {FileName} from disk.", isError: false);
    }

    /// <summary>Lets go of the files of the suite so its folder can be renamed, and takes them up again when that did not happen.</summary>
    internal void ReleaseFiles() => _templates?.Pause();
    internal void TakeFilesAgain() => _templates?.Resume();

    /// <summary>Called by the window when the user tries to close it; returns true when it may close now.</summary>
    public bool RequestClose()
    {
        if (!HasUnsavedChanges) { _templates?.Dispose(); return true; }
        ClosePromptVisible = true;
        return false;
    }

    [RelayCommand]
    private void SaveAndClose()
    {
        if (!SaveCore(new WorkbookSaveOptions())) { ClosePromptVisible = false; return; }
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void DiscardAndClose()
    {
        IsDirty = false;
        _templates?.DiscardAll(); _templates?.Dispose();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void KeepEditing() => ClosePromptVisible = false;

    /// <summary>Shows a message in the editor's status line.</summary>
    public void Notify(string message, bool isError) => ShowStatus(message, isError);

    private void ShowStatus(string message, bool isError)
    {
        StatusMessage = message;
        StatusIsError = isError;
    }
}
