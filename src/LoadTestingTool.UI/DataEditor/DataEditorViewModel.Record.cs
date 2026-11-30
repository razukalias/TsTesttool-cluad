using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>Record view: the selected data row shown vertically, each column as a line of value parts.</summary>
public sealed partial class DataEditorViewModel
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowData), nameof(ShowDataGrid), nameof(ShowSheetGrid), nameof(SheetSummary), nameof(IsOtherSheet), nameof(ViewModeIndex))]
    private bool _showRecord;

    public ObservableCollection<RecordLineViewModel> RequestLines { get; } = [];
    public ObservableCollection<RecordLineViewModel> ExpectedLines { get; } = [];
    public string RecordTitle => SelectedRow is null ? "Select a row in Table view to see it here." : $"Data ID {SelectedRow.CurrentDataId}" + (SelectedTestcase is { } t ? $" · {t.Name}" : string.Empty);

    [RelayCommand]
    private void OpenRecordTab() { ShowJson = false; ShowSteps = false; ShowRecord = true; }

    partial void OnShowRecordChanged(bool value)
    {
        if (value) { ShowSteps = false; ForgetStoredResponses(); BuildRecord(); }
    }


    /// <summary>Rebuilds the lines for the selected row. Called when the row, the mode or the columns change.</summary>
    private void BuildRecord()
    {
        RequestLines.Clear();
        ExpectedLines.Clear();
        OnPropertyChanged(nameof(RecordTitle));
        if (SelectedRow is not { } row) return;
        foreach (var column in Columns)
        {
            var expected = column.Group == ColumnGroup.Response;
            var dontRun = !expected && column.Title.Equals("dontrun", StringComparison.OrdinalIgnoreCase);
            (expected ? ExpectedLines : RequestLines).Add(new RecordLineViewModel(row, column.CellIndex, column.Title, expected, WarningsFor(expected, dontRun)));
        }
    }

    /// <summary>What the [+] menu offers to refer to: the sheets' headers, and the response fields the workbook already expects.</summary>
    public RecordMenu.Sources MenuSources()
    {
        static List<string> Names(LoadTestingTool.Editing.SheetTable t) => t.Headers.Where(h => h.Length > 0 && !ReservedColumns.Contains(h)).ToList();
        return new(Names(_document.Request), ResponseFieldNames(), Names(_document.Config), ResponseSteps(), AllLoopVariables(), KnownSecrets());
    }

    /// <summary>The loop variables of every loop step of the selected testcase (i, item, index, round or the names given with <c>var=</c>).</summary>
    public IReadOnlyList<string> AllLoopVariables()
        => _document.Config.Rows.Where(r => !r.IsBlank && (SelectedTestcase is not { } t || LoadTestingTool.Editing.WorkbookDocument.EffectiveIndex(r) == t.Index))
            .SelectMany(r => LoopVariablesFor(r.Get("stepname").Trim())).Where(n => n != "env").Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The names of the <c>${NAME}</c> secrets and settings the workbook's cells already use.</summary>
    public IReadOnlyList<string> KnownSecrets()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in new[] { _document.Config, _document.Request, _document.Response })
            foreach (var row in table.Rows)
                foreach (var header in table.Headers.Where(h => h.Length > 0))
                    if (row.Get(header) is { Length: > 3 } cell && cell.Contains("${", StringComparison.Ordinal))
                        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(cell, @"\$\{([A-Za-z_][A-Za-z0-9_.\-]*)"))
                            names.Add(m.Groups[1].Value);
        return [.. names];
    }
}
