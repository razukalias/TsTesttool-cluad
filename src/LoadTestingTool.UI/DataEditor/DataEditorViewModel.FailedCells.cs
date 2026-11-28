using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using LoadTestingTool.Editing;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>One expected-value cell that failed in the latest run, with what the run got instead.</summary>
public sealed record FailedCell(DataRowViewModel Row, int CellIndex, string Header, string DataId, string Expected, string Actual, string Verb, string Environment, bool CanAssign);

// Failed cells: a failed assertion points at one expected-value cell of a row. The table marks it, and the actual value can be assigned to it.
public sealed partial class DataEditorViewModel
{
    /// <summary>The failed cells of the rows shown, filled when "Failed cells only" is on and after a run or an assignment.</summary>
    public BulkObservableCollection<FailedCell> FailedCells { get; } = new();

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowFailedCellsList), nameof(ShowTableGrid))]
    private bool _showFailedCells;

    /// <summary>The title of the "Show" droplist: the options that are on, or "Show: default" when none is.</summary>
    public string ShowOptionsTitle
    {
        get
        {
            var on = new List<string>();
            if (!ShowAllColumns) on.Add("Testcase columns only");   // every column is the default now
            if (ShowFailedOnly) on.Add("Failed rows");
            if (ShowPassedOnly) on.Add("Passed rows");
            if (ShowDifferingOnly) on.Add("Differing rows");
            if (ShowFailedColumns) on.Add("Failed columns");
            if (ShowBugColumns) on.Add("Bug columns");
            if (ShowPassedColumns) on.Add("Passed columns");
            if (ShowMissingColumns) on.Add("Missing columns");
            if (ShowDifferingColumns) on.Add("Differing columns");
            if (ShowFailedCells) on.Add("Failed cells");
            return on.Count == 0 ? "Show: default ▾" : "Show: " + string.Join(", ", on) + " ▾";
        }
    }

    public bool ShowFailedCellsList => ShowFailedCells && ShowDataGrid && !ShowJson;
    public bool ShowTableGrid => ShowDataGrid && !ShowFailedCells && !ShowJson;

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(ShowAllColumns) or nameof(ShowFailedOnly) or nameof(ShowPassedOnly) or nameof(ShowDifferingOnly) or nameof(ShowFailedColumns) or nameof(ShowBugColumns) or nameof(ShowFailedCells))
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ShowOptionsTitle)));
        if (e.PropertyName == nameof(ShowDataGrid)) { base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ShowTableGrid))); base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ShowFailedCellsList))); base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ShowJsonView))); }
    }

    partial void OnShowFailedCellsChanged(bool value) { if (value) RefreshFailedCells(); }

    /// <summary>"Failed columns only": the table shows only the expected-value columns that have a failed cell in the rows shown (plus the Data ID and result).</summary>
    [ObservableProperty] private bool _showFailedColumns;

    /// <summary>The grid cells of the columns that hold a failed assertion in the rows shown; refreshed while "Failed columns only" is on.</summary>
    public HashSet<int> FailedColumnCells { get; private set; } = [];

    /// <summary>Raised when <see cref="FailedColumnCells"/> or the option changed, so the grid can hide or show columns.</summary>
    public event EventHandler? FailedColumnsChanged;

    private void RaiseFailedColumnsChanged() => FailedColumnsChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>"Bug columns only": the table shows only the expected-value columns that carry a known-bug tag in the rows shown. Can be combined with Failed columns only.</summary>
    [ObservableProperty] private bool _showBugColumns;

    /// <summary>The grid cells of the columns that hold a bug tag in the rows shown; refreshed while "Bug columns only" is on.</summary>
    public HashSet<int> BugColumnCells { get; private set; } = [];

    partial void OnShowFailedColumnsChanged(bool value) => RefreshFailedColumns();
    partial void OnShowBugColumnsChanged(bool value) => RefreshFailedColumns();

    /// <summary>Works out which columns the column options keep (failed columns, bug columns) and tells the grid.</summary>
    public void RefreshFailedColumns()
    {
        var cells = new HashSet<int>();
        if (ShowFailedColumns)
            foreach (var row in VisibleRows)
            {
                if (row.Outcome is not { } outcome) continue;
                foreach (var failure in outcome.Failures.Where(f => f.IsAssertion))
                    if (CellOfFailure(failure) is >= 1 and var cell && !Assigned(row, cell, failure) && !IsKnownBug(row, failure)) cells.Add(cell);
            }
        FailedColumnCells = cells;
        var bugs = new HashSet<int>();
        if (ShowBugColumns)
        {
            var expected = Columns.Where(c => c.Group == ColumnGroup.Response).Select(c => c.CellIndex).ToList();
            foreach (var row in VisibleRows)
                foreach (var cell in expected)
                    if (!bugs.Contains(cell) && cell < row.Cells.Count && row.Cells[cell] is { } text && text.IndexOf("<bug", StringComparison.OrdinalIgnoreCase) >= 0 && LoadTestingTool.Execution.BugTag.Parse(text).Tag is not null) bugs.Add(cell);
        }
        BugColumnCells = bugs;
        RefreshPassColumns();
        FailedColumnsChanged?.Invoke(this, EventArgs.Empty);
    }

    public string HeaderWithoutVerb(string title) => StripVerb(title);

    // "Step.path" (without the verb) -> grid cell of that expected column; rebuilt when the columns change. Looked up for every cell that is drawn.
    private IReadOnlyList<GridColumn>? _failureCellsFor;
    private Dictionary<string, int> _failureCells = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, int> _responseColumnOf = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _headerSpelling = new(StringComparer.OrdinalIgnoreCase);   // "step.path" in any case -> the header's own spelling, without the verb   // "Step.path" -> column of the response sheet, whatever step is shown

    /// <summary>"Step.path" the way the column header writes it (capitals as typed), for tooltips and messages.</summary>
    internal string DisplayPath(FailureDetail failure)
    {
        CellOfFailure(failure);   // makes sure the header map is current
        var key = $"{failure.StepName}.{failure.ResponsePath}";
        return _headerSpelling.TryGetValue(key, out var spelling) ? spelling : key;
    }

    private void EnsureFailureMaps()
    {
        if (ReferenceEquals(_failureCellsFor, Columns)) return;
        _responseColumnOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var headers = _document.Response.Headers;
        _headerSpelling = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < headers.Count; i++) { _responseColumnOf.TryAdd(StripVerb(headers[i]), i); _headerSpelling.TryAdd(StripVerb(headers[i]), StripVerb(headers[i])); }
        _failureCells = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        _cellKeys = new Dictionary<int, string>();
        foreach (var column in Columns.Where(c => c.Group == ColumnGroup.Response)) { var key = StripVerb(column.Title); if (_failureCells.TryAdd(key, column.CellIndex)) _cellKeys.TryAdd(column.CellIndex, key); }
        _failureCellsFor = Columns;
    }

    private Dictionary<int, string> _cellKeys = [];

    internal int CellOfFailure(FailureDetail failure)
    {
        EnsureFailureMaps();
        return _failureCells.TryGetValue($"{failure.StepName}.{failure.ResponsePath}", out var cell) ? cell : -1;
    }

    /// <summary>
    /// The failure's expected cell carries a <c>&lt;bug: …&gt;</c> tag for the failure's environment: the runner counts it as a known bug, not a failure.
    /// Read from the workbook table, so it also works while another step's columns are shown, and the moment a tag is written (no re-run needed).
    /// </summary>
    internal bool IsKnownBug(DataRowViewModel row, FailureDetail failure)
    {
        if (!failure.IsAssertion) return false;
        var cell = CellOfFailure(failure);   // also makes sure the column maps are current
        // The cell the table shows for this failure, and the workbook column with the same "Step.path" header (they can differ when a header occurs twice)
        if (cell >= 1 && cell < row.Cells.Count && Tagged(row.Cells[cell], failure)) return true;
        if (row.Response is not { } response || !_responseColumnOf.TryGetValue($"{failure.StepName}.{failure.ResponsePath}", out var column)) return false;
        return Tagged(response.GetAt(column), failure);
    }

    private static bool Tagged(string? text, FailureDetail failure)
        => text is { Length: > 0 } && text.IndexOf("<bug", StringComparison.OrdinalIgnoreCase) >= 0
           && LoadTestingTool.Execution.BugTag.Parse(text).Tag is { } tag && tag.AppliesTo(failure.Environment);

    /// <summary>The cell already holds the value the run got (after "Assign actual value"). Only an equality check can be settled that way: with notexists, ne, empty and the like the same text still fails.</summary>
    private static bool Assigned(DataRowViewModel row, int cell, FailureDetail failure)
        => (string.IsNullOrEmpty(failure.Verb) || failure.Verb.Equals("eq", StringComparison.OrdinalIgnoreCase)) && cell >= 0 && cell < row.Cells.Count && ValueParts.SplitCell(row.Cells[cell] ?? string.Empty).Expected.Trim() == (failure.Actual ?? string.Empty).Trim();

    /// <summary>The failed assertion behind this cell in the latest run, or null when the cell did not fail, or already holds the value the run got.</summary>
    public FailureDetail? FailureAt(DataRowViewModel row, int cellIndex)
    {
        // While the columns are rebuilt (another step chosen) a cell can still hold a row from the other column set: no mark, no crash
        if (row.Outcome is not { } outcome || cellIndex < 1 || cellIndex >= row.Cells.Count) return null;
        foreach (var failure in FailuresOf(outcome))
            if (failure.IsAssertion && CellOfFailure(failure) == cellIndex && !Assigned(row, cellIndex, failure) && !IsKnownBug(row, failure)) return failure;
        return null;
    }

    /// <summary>The actual value can be written unless there is none (a missing field) or the cell holds a reference or generated value that would be lost.</summary>
    public bool CanAssign(DataRowViewModel row, int cellIndex, FailureDetail failure)
    {
        if (failure.Actual is null or "<missing>" || cellIndex < 0 || cellIndex >= row.Cells.Count) return false;
        var expected = ValueParts.SplitCell(row.Cells[cellIndex] ?? string.Empty).Expected;
        return ValueParts.Parse(expected).All(p => p.Kind == ValuePartKind.Text);
    }

    /// <summary>Writes the actual value into the cell, keeping a verb written in the cell. An ordinary edit: it can be undone.</summary>
    public bool AssignActual(DataRowViewModel row, int cellIndex, FailureDetail failure)
    {
        if (cellIndex < 0 || cellIndex >= row.Cells.Count || !CanAssign(row, cellIndex, failure)) return false;
        var (verb, expected) = ValueParts.SplitCell(row.Cells[cellIndex] ?? string.Empty);
        // OR / AND checks the user wrote stay: only the cell's own value is replaced
        var tags = LoadTestingTool.Execution.AssertionAlternatives.HasAny(expected)
            ? string.Concat(System.Text.RegularExpressions.Regex.Matches(expected, @"<\s*(or|and)\s*:[^>]*>", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Select(m => " " + m.Value))
            : string.Empty;
        row.Cells[cellIndex] = (verb is null ? string.Empty : "{" + verb + "}") + failure.Actual + tags;
        RefreshFailedCells();
        return true;
    }

    public void RefreshFailedCells()
    {
        var titles = Columns.ToDictionary(c => c.CellIndex, c => c.Title);
        var found = new List<FailedCell>();
        foreach (var row in VisibleRows)
        {
            if (row.Outcome is not { } outcome) continue;
            // A cell that failed in several environments is one entry that names all of them
            var failures = new Dictionary<int, List<FailureDetail>>();
            foreach (var failure in FailuresOf(outcome).Where(f => f.IsAssertion))
            {
                var cell = CellOfFailure(failure);
                if (cell < 1 || Assigned(row, cell, failure) || IsKnownBug(row, failure)) continue;
                if (!failures.TryGetValue(cell, out var list)) failures[cell] = list = [];
                list.Add(failure);
            }
            foreach (var (cell, list) in failures.OrderBy(f => f.Key))
            {
                var first = list[0];
                var environments = string.Join(", ", list.Select(f => f.Environment).Where(e => e.Length > 0).Distinct());
                var actuals = list.Select(f => f.Actual ?? string.Empty).Distinct().ToList();
                found.Add(new FailedCell(row, cell, titles[cell], row.CurrentDataId, ValueParts.SplitCell(row.Cells[cell] ?? string.Empty).Expected,
                    actuals.Count == 1 ? actuals[0] : string.Join(" / ", actuals), first.Verb ?? string.Empty, environments, CanAssign(row, cell, first) && actuals.Count == 1));
            }
        }
        FailedCells.ReplaceAll(found);   // one notification: the list is drawn once, however many cells failed
    }
}
