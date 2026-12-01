using ClosedXML.Excel;
using LoadTestingTool.Editing;
using LoadTestingTool.Excel;
using Xunit;

namespace WorkbookEditTests;

public class MoveDataRowTests
{
    private static string Build(TempDir dir) => Workbooks.CreateSmall(dir, (config, request, response) =>
    {
        var notes = request.Workbook.AddWorksheet("notes");
        notes.Cell(1, 1).Value = "see <From_request_title_3> and <From_request_title_4>";   // D2 and D3
        request.Cell(2, 6).Value = "uses <From_title_4>";   // same-sheet short form on D1, points at D3
        request.Cell(1, 6).Value = "extra";
    });

    private static string Text(string path, string sheet, string address)
    {
        using var workbook = new XLWorkbook(path);
        return workbook.Worksheet(sheet).Cell(address).GetString();
    }

    [Fact]
    public void Moving_a_row_up_reorders_both_sheets_and_keeps_every_reference_on_its_data()
    {
        using var dir = new TempDir();
        var path = Build(dir);
        var doc = WorkbookDocument.Load(path);
        Assert.False(doc.IsDirty);

        Assert.True(doc.MoveDataRow(1, "D3", -1));   // D1, D3, D2
        Assert.True(doc.IsDirty);
        doc.Save();

        Assert.Equal(["D1", "D3", "D2"], Enumerable.Range(2, 3).Select(r => Text(path, "request", $"C{r}")));
        Assert.Equal(["D1", "D3", "D2"], Enumerable.Range(2, 3).Select(r => Text(path, "response", $"C{r}")));
        Assert.Equal("title 3", Text(path, "request", "E3"));
        // D2 moved from row 3 to 4 and D3 from 4 to 3: the references swap numbers with them
        Assert.Equal("see <From_request_title_4> and <From_request_title_3>", Text(path, "notes", "A1"));
        Assert.Equal("uses <From_title_3>", Text(path, "request", "F2"));
        Assert.Equal("http://host/title 3", new WorkbookReader().Read(path).Testcases[0].Steps[0].TargetUrl);
    }

    [Fact]
    public void Moving_down_then_back_up_changes_nothing_and_the_first_and_last_rows_stay_put()
    {
        using var dir = new TempDir();
        var doc = WorkbookDocument.Load(Build(dir));
        Assert.False(doc.MoveDataRow(1, "D1", -1));
        Assert.False(doc.MoveDataRow(1, "D3", 1));
        Assert.True(doc.MoveDataRow(1, "D1", 1));
        Assert.True(doc.IsDirty);
        Assert.True(doc.MoveDataRow(1, "D1", -1));
        Assert.False(doc.IsDirty);   // back where it was
    }

    [Fact]
    public void A_moved_row_can_be_undone_with_a_snapshot()
    {
        using var dir = new TempDir();
        var doc = WorkbookDocument.Load(Build(dir));
        var before = doc.Snapshot();
        doc.MoveDataRow(1, "D2", 1);
        Assert.True(doc.IsDirty);
        doc.Restore(before);
        Assert.False(doc.IsDirty);
        Assert.Equal(["D1", "D2", "D3"], doc.Request.Rows.Select(r => r.Get("dataid")));
    }

    [Fact]
    public void A_new_row_can_be_moved_before_it_is_saved()
    {
        using var dir = new TempDir();
        var path = Build(dir);
        var doc = WorkbookDocument.Load(path);
        doc.AddDataRow(1, "NEW");
        Assert.True(doc.MoveDataRow(1, "NEW", -1));   // D1, D2, NEW, D3
        doc.Save();
        Assert.Equal(["D1", "D2", "NEW", "D3"], Enumerable.Range(2, 4).Select(r => Text(path, "request", $"C{r}")));
    }
}
