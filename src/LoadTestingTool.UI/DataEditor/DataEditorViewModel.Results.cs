using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>One line of "what went wrong" for the selected row, with the grid column it relates to.</summary>
public sealed class FailureViewModel
{
    public FailureViewModel(FailureDetail detail, int cellIndex, string title, string text)
    {
        Detail = detail;
        CellIndex = cellIndex;
        Title = title;
        Text = text;
    }

    public FailureDetail Detail { get; }

    /// <summary>Grid position of the column to look at (0 is the data ID), or -1 when the column is not shown.</summary>
    public int CellIndex { get; }

    public string Title { get; }
    public string Text { get; }
    public string Kind => Detail.IsAssertion ? "ASSERT" : "STEP";
}

// Showing the latest run: a result per row, per testcase, a failed-only filter, and the failures behind a row.
public sealed partial class DataEditorViewModel
{
    private RunResults? _results;

    public ObservableCollection<FailureViewModel> RowFailures { get; } = [];

    /// <summary>Where the runner writes this instance's results.</summary>
    public string ResultsFolder => Path.Combine(Path.GetDirectoryName(WorkbookPath) ?? ".", "Results");

    [ObservableProperty] private bool _showFailedOnly;

    /// <summary>Keep only the rows whose status is not the same in every environment that ran them.</summary>
    [ObservableProperty] private bool _showDifferingOnly;

    partial void OnShowDifferingOnlyChanged(bool value) => ApplyFilter();

    /// <summary>The run covered more than one environment, so the table can show the Envs column.</summary>
    public bool HasEnvColumn => _results is { Environments.Count: > 1 };

    public const string AllEnvironments = "All environments";

    /// <summary>"All environments" plus every environment that has a failure in the shown run; empty when the run has no environment names.</summary>
    public ObservableCollection<string> EnvironmentOptions { get; } = [];

    /// <summary>Which environment's failures the failed rows / columns / cells views and the cell marks use; all of them mixed by default.</summary>
    [ObservableProperty] private string _environmentChoice = AllEnvironments;

    public bool HasEnvironmentChoice => EnvironmentOptions.Count > 2;

    partial void OnEnvironmentChoiceChanged(string value)
    {
        if (value is null) { EnvironmentChoice = AllEnvironments; return; }
        AssignOutcomes();   // the status, counts and cell marks follow the chosen environment
        UpdateTestcaseResults();
        ApplyFilter();   // rebuilds the rows, so the cell marks are drawn again too
        RefreshRowFailures();
        if (ShowFailedCells) RefreshFailedCells();
        if (ColumnFilterOn) RefreshFailedColumns();
        RefreshExtraColumns();
    }

    /// <summary>A row's outcome as the chosen environment saw it (the whole outcome when "All environments"); null when the row did not run there.</summary>
    private RowOutcome? Scoped(RowOutcome? outcome)
        => outcome is null || !EnvironmentPicked ? outcome : outcome.In(EnvironmentChoice);

    private bool EnvironmentPicked => EnvironmentChoice is { Length: > 0 } choice && choice != AllEnvironments;

    /// <summary>The failures of a row in the chosen environment (all of them when none is chosen).</summary>
    private IEnumerable<FailureDetail> FailuresOf(RowOutcome outcome)
        => EnvironmentPicked ? outcome.Failures.Where(f => string.Equals(f.Environment, EnvironmentChoice, StringComparison.OrdinalIgnoreCase)) : outcome.Failures;

    private bool RowFailed(DataRowViewModel row)
        => row.Outcome is { } outcome && (EnvironmentPicked ? FailuresOf(outcome).Any(f => !IsKnownBug(row, f)) : row.FailedForReal);

    private void RefreshEnvironmentOptions()
    {
        var names = _results?.Rows.Values.SelectMany(r => r.Failures).Select(f => f.Environment).Concat(_results.Environments).Where(e => e.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList() ?? [];
        var options = names.Count == 0 ? [] : new[] { AllEnvironments }.Concat(names).ToList();
        if (!options.SequenceEqual(EnvironmentOptions)) { EnvironmentOptions.Clear(); foreach (var o in options) EnvironmentOptions.Add(o); }
        if (!options.Contains(EnvironmentChoice)) EnvironmentChoice = AllEnvironments;
        OnPropertyChanged(nameof(HasEnvironmentChoice));
    }
    [ObservableProperty] private string _runSummaryText = "No results yet";
    [ObservableProperty] private FailureViewModel? _selectedFailure;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasRowResult))]
    private string _rowResultHeadline = string.Empty;

    [ObservableProperty] private string _rowResultColor = "#8EA4BC";

    public bool HasRowResult => RowResultHeadline.Length > 0;
    public bool HasResults => _results is { IsEmptyStart: false };

    /// <summary>Asks the view to scroll a grid column into view (cell index as in <see cref="DataRowViewModel.Cells"/>).</summary>
    public event EventHandler<int>? RevealColumnRequested;

    // ---- The shared run choice: the same earlier run as the dashboard's Run drop-down (see ShownRunChoice) ----
    private bool _refreshingRunOptions;
    private IReadOnlyList<RunChoice> _runChoices = [];

    /// <summary>Every run of the instance, newest first, as the Run drop-down above the table lists them.</summary>
    public ObservableCollection<string> RunOptions { get; } = [];

    [ObservableProperty] private string? _runChoice;

    public bool HasRunOptions => RunOptions.Count > 0;

    /// <summary>The line of the Run drop-down while the suite was started empty and has not run since.</summary>
    public const string EmptyRunLabel = "New run (empty)";

    /// <summary>New run was pressed and nothing ran since.</summary>
    public bool IsEmptyStart => _results is { IsEmptyStart: true };

    public bool CanStartEmpty => HasResults && !IsRunning;

    /// <summary>"＋ New run": hides the results of this suite until its next run. Nothing is deleted.</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void StartEmpty()
    {
        if (!CanStartEmpty) return;
        ShownRunChoice.StartEmpty(ResultsFolder);
        ShowStatus("The earlier results are hidden, not deleted. Run to start fresh, or choose an earlier run in the Run list.", isError: false);
    }

    /// <summary>The table shows an earlier run, not the newest one.</summary>
    public bool ShowingEarlierRun => _results?.IsEarlierRun == true;

    public string EarlierRunText => _results is { IsEarlierRun: true } r ? $"Showing run from {r.WhenLocal:yyyy-MM-dd HH:mm:ss}, not the latest." : string.Empty;

    partial void OnRunChoiceChanged(string? value)
    {
        if (_refreshingRunOptions || value is null) return;
        var run = _runChoices.FirstOrDefault(c => ListLabel(c) == value);
        if (run is null) return;
        if (!IsEmptyStart && run.RunId.Equals(_results?.RunId, StringComparison.OrdinalIgnoreCase)) return;   // the box is filled again (another editor in the window): nobody chose this
        ShownRunChoice.Choose(ResultsFolder, _runChoices.Count > 0 && _runChoices[0].RunId == run.RunId ? null : run.RunId);
    }

    /// <summary>Back to the newest run, in the table and the dashboard.</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ShowLatestRun() => ShownRunChoice.Set(ResultsFolder, null);

    /// <summary>A ⚠ behind a run whose workbook was another version than the one of today.</summary>
    private string ListLabel(RunChoice run) => _otherVersionRuns.Contains(run.RunId) ? run.Label + "  ⚠" : run.Label;

    private void RefreshRunOptions()
    {
        _refreshingRunOptions = true;
        try
        {
            var runs = _results?.Runs ?? [];
            var labels = runs.Select(ListLabel).ToList();
            if (IsEmptyStart) labels.Insert(0, EmptyRunLabel);
            if (!labels.SequenceEqual(RunOptions)) { RunOptions.Clear(); foreach (var label in labels) RunOptions.Add(label); }
            _runChoices = runs;
            RunChoice = IsEmptyStart ? EmptyRunLabel : runs.FirstOrDefault(r => r.RunId.Equals(_results?.RunId, StringComparison.OrdinalIgnoreCase)) is { } shown ? ListLabel(shown) : null;
        }
        finally { _refreshingRunOptions = false; }
        OnPropertyChanged(nameof(HasRunOptions));
        OnPropertyChanged(nameof(CanStartEmpty));
        OnPropertyChanged(nameof(ShowingEarlierRun));
        OnPropertyChanged(nameof(EarlierRunText));
    }

    /// <summary>Shows the outcome of a run (or clears it with null).</summary>
    public void ApplyResults(RunResults? results)
    {
        _results = results;
        if (IsEmptyStart)   // these filters look at results: with none they would hide every row, and their boxes are off
        {
            ShowFailedOnly = false; ShowPassedOnly = false; ShowFailedColumns = false; ShowBugColumns = false; ShowPassedColumns = false; ShowMissingColumns = false; ShowFailedCells = false; ShowDifferingOnly = false;
        }
        RefreshRunOptions();
        OnPropertyChanged(nameof(HasResults));
        OnPropertyChanged(nameof(HasEnvColumn));
        if (!HasEnvColumn && ShowDifferingOnly) ShowDifferingOnly = false;
        RefreshEnvironmentOptions();
        AssignOutcomes();
        UpdateTestcaseResults();
        if (ShowFailedOnly || ShowPassedOnly || ShowDifferingOnly || EnvironmentPicked) ApplyFilter(); // otherwise the rows stay as they are, so selection and scroll position survive a refresh
        RefreshRowFailures();
        if (ShowFailedCells) RefreshFailedCells();
        if (ColumnFilterOn) RefreshFailedColumns();
        RefreshExtraColumns();
        RefreshWorkbookChanges();
    }

    private void AssignOutcomes()
    {
        foreach (var row in _allRows)
        {
            row.KnownBugCheck = IsKnownBug;
            row.PathText = DisplayPath;
            var whole = _results?.Find(row.TestcaseIndex, row.CurrentDataId);
            row.RunEnvironments = _results?.Environments ?? [];
            row.AllOutcome = whole;
            row.Outcome = Scoped(whole);
        }
        if (_oldDocuments.Count > 0) CompareWorkbooks();   // the rows and columns are other ones now
        UpdateRunSummary();   // also after Undo / Redo, which rebuild the rows
    }

    /// <summary>"Last run …: N passed, M failed, K known bugs": a row whose only failures are tagged known bugs counts as a known bug, not a failure.</summary>
    private void UpdateRunSummary()
    {
        if (_results is null) { RunSummaryText = "No results yet"; return; }
        if (IsEmptyStart) { RunSummaryText = "New run: no results yet"; return; }
        var passed = 0; var failed = 0; var bugs = 0; var errors = 0; var failedCells = 0; var bugCells = 0;
        var rows = new Dictionary<(int, string), DataRowViewModel>();
        foreach (var r in _allRows) rows[(r.TestcaseIndex, r.CurrentDataId.Trim().ToUpperInvariant())] = r;
        foreach (var (key, whole) in _results.Rows)
        {
            if (Scoped(whole) is not { } outcome) continue;
            if (outcome.Passed) { passed++; continue; }
            if (!rows.TryGetValue(key, out var row)) { failed++; continue; }
            if (row.OnlyKnownBugs) bugs++; else if (row.ResultText == "ERROR") errors++; else failed++;
            failedCells += row.FailedCount; bugCells += row.BugCount;
        }
        var scope = EnvironmentPicked ? $" in {EnvironmentChoice}" : string.Empty;
        RunSummaryText = $"{(_results.IsEarlierRun ? "Earlier run" : "Last run")}{scope} {_results.WhenLocal.ToString("d MMM HH:mm", CultureInfo.CurrentCulture)}: {passed} passed, {failed} failed" + (errors > 0 ? $", {errors} {(errors == 1 ? "error" : "errors")}" : string.Empty) + (bugs > 0 ? $", {bugs} known {(bugs == 1 ? "bug" : "bugs")}" : string.Empty)
            + (failedCells + bugCells > 0 ? $" ({failedCells} failed {(failedCells == 1 ? "cell" : "cells")}, {bugCells} bug {(bugCells == 1 ? "cell" : "cells")})" : string.Empty)
            + (_results.RowsFromEarlierRuns > 0 ? $" · {_results.RowsFromEarlierRuns} {(_results.RowsFromEarlierRuns == 1 ? "row keeps its" : "rows keep their")} result from an earlier run" : string.Empty);
    }

    private void UpdateTestcaseResults()
    {
        foreach (var testcase in Testcases)
        {
            var rows = _results?.Rows.Where(r => r.Key.Testcase == testcase.Index).Select(r => Scoped(r.Value)).OfType<RowOutcome>().ToList() ?? [];
            testcase.SetResults(rows.Count(r => r.Passed), rows.Count(r => !r.Passed), rows.Count(r => r.Errors > 0));
        }
    }

    partial void OnShowFailedOnlyChanged(bool value) { if (value && ShowPassedOnly) ShowPassedOnly = false; ApplyFilter(); }

    /// <summary>"Passed rows only": the table keeps the rows that ran and passed in the latest run (known bugs count as passed); the opposite of Failed rows only, so the two switch each other off.</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private bool _showPassedOnly;

    partial void OnShowPassedOnlyChanged(bool value) { if (value && ShowFailedOnly) ShowFailedOnly = false; ApplyFilter(); }

    private bool RowPassed(DataRowViewModel row) => row.Outcome is { Requests: > 0 } && !RowFailed(row);

    partial void OnSelectedRowChanged(DataRowViewModel? value) { OnPropertyChanged(nameof(CanMoveRow)); RefreshRowFailures(); RefreshPreview(); if (ShowRecord) BuildRecord(); if (FindVisible && FindScope == ScopeCurrentRow) UpdateMatches(); }

    partial void OnSelectedFailureChanged(FailureViewModel? value)
    {
        if (value is null) return;
        // Show the request that was sent for the failing step, so the cause can be read next to the failure.
        if (PreviewStepNames.FirstOrDefault(n => string.Equals(n, value.Detail.StepName, StringComparison.OrdinalIgnoreCase)) is { } step)
        {
            PreviewStepName = step;
            PreviewVisible = true;
        }
        if (value.CellIndex < 1) return;
        CurrentCellIndex = value.CellIndex;
        RevealColumnRequested?.Invoke(this, value.CellIndex);
    }

    private void RefreshRowFailures()
    {
        RowFailures.Clear();
        SelectedFailure = null;
        var outcome = SelectedRow?.Outcome;
        if (outcome is null) { RowResultHeadline = string.Empty; return; }

        foreach (var failure in FailuresOf(outcome).Where(f => !IsKnownBug(SelectedRow!, f))) RowFailures.Add(DescribeFailure(failure));
        var problems = outcome.Problems;
        if (SelectedRow!.OnlyKnownBugs)
        {
            RowResultHeadline = $"Known {(problems == 1 ? "bug" : "bugs")} · {problems} tagged, nothing else failed · {outcome.Requests} {(outcome.Requests == 1 ? "request" : "requests")}";
            RowResultColor = "#F6A623";
            return;
        }
        var isError = SelectedRow.ResultText == "ERROR";
        RowResultHeadline = outcome.Passed
            ? $"Passed · {outcome.Requests} {(outcome.Requests == 1 ? "request" : "requests")} · slowest {outcome.MaxDurationMs} ms"
            : $"{(isError ? "Error (a step broke before its assertions could be checked)" : "Failed")} · {problems} {(problems == 1 ? "problem" : "problems")} in {outcome.Requests} {(outcome.Requests == 1 ? "request" : "requests")}";
        RowResultColor = outcome.Passed ? "#39D39B" : isError ? "#C792EA" : "#FF7588";
    }

    private FailureViewModel DescribeFailure(FailureDetail failure)
    {
        var environment = failure.Environment.Length > 0 ? $" [{failure.Environment}]" : string.Empty;
        if (!failure.IsAssertion)
            return new FailureViewModel(failure, FindStepColumn(failure.StepName), failure.StepName + environment, failure.Message);

        var text = $"{failure.Verb}: expected \"{failure.Expected}\", got \"{failure.Actual}\"";
        if (failure.Message.Length > 0 && !text.Contains(failure.Message, StringComparison.OrdinalIgnoreCase)) text += $" — {failure.Message}";
        var wanted = $"{failure.StepName}.{failure.ResponsePath}";
        var column = Columns.FirstOrDefault(c => c.Group == ColumnGroup.Response && string.Equals(StripVerb(c.Title), wanted, StringComparison.OrdinalIgnoreCase));
        return new FailureViewModel(failure, column?.CellIndex ?? -1, wanted + environment, text);
    }

    private int FindStepColumn(string step)
        => Columns.FirstOrDefault(c => c.Group == ColumnGroup.Request && string.Equals(RequestStepPrefix(c.Title), step, StringComparison.OrdinalIgnoreCase))?.CellIndex ?? -1;
}
