using CommunityToolkit.Mvvm.Input;

namespace LoadTestingTool.UI.DataEditor;

// Move the selected data row up or down among the rows of its testcase. The request and response sheets are rearranged when saving,
// and every <From_…_N> reference is renumbered to follow the data (the same way an inserted row does it).
public sealed partial class DataEditorViewModel
{
    public bool CanMoveRow => !IsRunning && SelectedTestcase is not null && SelectedRow is not null && !ShowSteps;

    [RelayCommand]
    private void MoveRowUp() => MoveSelectedRows(-1);

    [RelayCommand]
    private void MoveRowDown() => MoveSelectedRows(1);

    /// <summary>Moves the selected row one place; when several rows are selected in the grid they move together.</summary>
    internal bool MoveSelectedRows(int direction, IReadOnlyList<DataRowViewModel>? chosen = null)
    {
        if (SelectedTestcase is not { } testcase || SelectedRow is null || IsRunning) return false;
        var rows = (chosen is { Count: > 0 } && chosen.Contains(SelectedRow) ? chosen : [SelectedRow]).Where(_allRows.Contains).Distinct().ToList();
        // the rows closest to the edge go first so they do not step over each other
        rows = direction < 0 ? rows.OrderBy(_allRows.IndexOf).ToList() : rows.OrderByDescending(_allRows.IndexOf).ToList();
        var selected = SelectedRow;
        Record(rows.Count == 1 ? $"move row {rows[0].CurrentDataId} {(direction < 0 ? "up" : "down")}" : $"move {rows.Count} rows {(direction < 0 ? "up" : "down")}");
        var moved = 0;
        try
        {
            foreach (var row in rows)
            {
                var at = _allRows.IndexOf(row);
                var to = at + direction;
                if (to < 0 || to >= _allRows.Count) break;                      // already first or last
                if (rows.Contains(_allRows[to])) continue;                      // a neighbour in the same block that stays put
                if (!_document.MoveDataRow(testcase.Index, row.CurrentDataId, direction)) continue;
                _allRows.RemoveAt(at);
                _allRows.Insert(to, row);
                moved++;
            }
        }
        catch (InvalidOperationException ex)
        {
            DiscardLastRecord();
            ShowStatus(ex.Message, isError: true);
            return false;
        }
        if (moved == 0) { DiscardLastRecord(); ShowStatus(direction < 0 ? "Already at the top." : "Already at the bottom.", isError: false); return false; }
        ApplyFilter();
        SelectedRow = selected;
        MarkChanged();
        ShowStatus($"Moved {(moved == 1 ? $"row {selected.CurrentDataId}" : $"{moved} rows")} {(direction < 0 ? "up" : "down")}. Saving rearranges the request and response sheets and renumbers the <From_…_N> references that point at them.", isError: false);
        return true;
    }
}
