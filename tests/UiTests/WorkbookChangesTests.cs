using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ClosedXML.Excel;
using LoadTestingTool.Editing;
using LoadTestingTool.Reporting;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

/// <summary>An earlier run is shown while the workbook has changed since.</summary>
public class WorkbookChangesTests
{
    private static string RunId(int n) => $"20261124_20{n:00}00_abcde{n:0000}";
    private static async Task Until(Func<bool> done) { for (var i = 0; i < 200 && !done(); i++) await Task.Delay(50); Assert.True(done()); }

    private static string Workbook(string folder, Action<XLWorkbook>? change = null)
    {
        var path = Path.Combine(folder, "Workbook.xlsx");
        using var book = new XLWorkbook();
        void Sheet(string name, params object?[][] rows)
        {
            var sheet = book.AddWorksheet(name);
            for (var r = 0; r < rows.Length; r++) for (var c = 0; c < rows[r].Length; c++) if (rows[r][c] is { } value) sheet.Cell(r + 1, c + 1).Value = value.ToString();
        }
        Sheet("config", ["testcaseindex", "testcase", "stepname", "steptype", "verb", "targeturl", "stepconfig"], [1, "Orders", "Order", "http", "POST", "http://a/orders", null], [1, "Orders", "Check", "http", "GET", "http://a/orders/1", null]);
        Sheet("request", ["testcaseindex", "testcase", "dataid", "Order.customer", "Order.qty", "Order.password"], [1, "Orders", "D1", "north", 2, "p1"], [1, "Orders", "D2", "west", 3, "p2"], [1, "Orders", "D3", "north", 1, "p3"], [1, "Orders", "D5", "east", 4, "p5"]);
        Sheet("response", ["testcaseindex", "testcase", "dataid", "{eq}Order.total"], [1, "Orders", "D1", 200], [1, "Orders", "D2", 350], [1, "Orders", "D3", 100], [1, "Orders", "D5", 400]);
        change?.Invoke(book);
        book.SaveAs(path);
        return path;
    }

    private static void Later(XLWorkbook book)
    {
        var request = book.Worksheet("request"); var response = book.Worksheet("response");
        response.Cell(3, 4).Value = "300";                                    // D2: 350 → 300
        request.Cell(4, 4).Value = "south"; request.Cell(4, 6).Value = "new"; // D3: customer and password
        request.Cell(1, 7).Value = "Order.discount"; request.Cell(2, 7).Value = "10";
        request.Cell(1, 8).Value = "Order.empty";                             // a column without a value is no change
        request.Row(5).Delete(); response.Row(5).Delete();                    // D5 is gone
        foreach (var sheet in new[] { request, response }) { sheet.Cell(5, 1).Value = "1"; sheet.Cell(5, 2).Value = "Orders"; sheet.Cell(5, 3).Value = "D4"; sheet.Cell(5, 4).Value = "540"; }
        request.Cell(2, 4).Style.Fill.BackgroundColor = XLColor.Yellow; request.Column(4).Width = 60;
    }

    [Fact]
    public void It_says_what_changed_and_not_what_only_looks_different()
    {
        using var dir = new TempDir();
        var then = WorkbookDocument.LoadOldVersion(Workbook(dir.Path), File.ReadAllBytes(Path.Combine(dir.Path, "Workbook.xlsx")));
        var same = new WorkbookComparison(WorkbookDocument.Load(Workbook(dir.Path, b => { b.Worksheet("request").Cell(2, 4).Style.Fill.BackgroundColor = XLColor.Red; b.Worksheet("request").Cell(1, 9).Value = "Order.blank"; })), then);
        Assert.False(same.Any, string.Join("\n", same.Changes.Select(c => c.Text)));

        var now = WorkbookDocument.Load(Workbook(dir.Path, b => { Later(b); b.Worksheet("config").Cell(2, 6).Value = "http://b/orders"; b.Worksheet("config").Cell(3, 7).Value = "{\"Password\":\"secret1\"}"; }));
        var changes = new WorkbookComparison(now, then);
        Assert.Equal(["D3 · Order.customer: north → south", "D3 · Order.password: (hidden) → (hidden)", "D2 · {eq}Order.total: 350 → 300", "New column: Order.discount", "New row: D4", "Removed row: D5",
            "Step Order · targeturl: http://a/orders → http://b/orders", "Step Check: its settings (stepconfig) changed"], changes.Changes.Select(c => c.Text));
        Assert.Equal("3 cells · 1 new or changed column · 1 new row · 1 removed row · 2 changes in the steps", changes.Summary);

        // moved testcases and rows, and another check for the same field
        var moved = new WorkbookComparison(WorkbookDocument.Load(Workbook(dir.Path, b =>
        {
            foreach (var sheet in b.Worksheets) foreach (var row in sheet.RowsUsed().Skip(1)) row.Cell(1).Value = "7";
            b.Worksheet("request").Row(2).InsertRowsAbove(1).First().Cell(1).Value = "";
            b.Worksheet("response").Cell(1, 4).Value = "{contains}Order.total";
        })), then);
        Assert.Equal(["Column {eq}Order.total is now {contains}Order.total"], moved.Changes.Select(c => c.Text));
        Assert.Throws<InvalidOperationException>(() => then.Save());
    }

    [Fact]
    public void Versions_are_kept_once_and_the_oldest_go()
    {
        using var dir = new TempDir();
        var history = Path.Combine(dir.Path, "History");
        WorkbookVersions.Save(history, "r1", [1], keep: 2); WorkbookVersions.Save(history, "r2", [1], keep: 2);
        Assert.Single(Directory.GetFiles(Path.Combine(history, WorkbookVersions.FolderName), "*.workbook"));
        Assert.Equal([1], WorkbookVersions.ContentOf(history, "r2"));
        Thread.Sleep(30); WorkbookVersions.Save(history, "r3", [2], keep: 2); Thread.Sleep(30); WorkbookVersions.Save(history, "r4", [3], keep: 2);
        Assert.Null(WorkbookVersions.ContentOf(history, "r1")); Assert.NotNull(WorkbookVersions.ContentOf(history, "r3")); Assert.Null(WorkbookVersions.HashOf(history, "never"));
        new SqliteHistoryStore(history).EnsureCreated();
        new SqliteHistoryStore(history).SaveSnapshot("r9", [9, 9]);           // the history of another time was in the database
        Assert.Equal([9, 9], WorkbookVersions.ContentOf(history, "r9"));
    }

    [AvaloniaFact]
    public async Task An_earlier_run_shows_the_line_the_marks_and_the_workbook_as_it_was()
    {
        using var dir = new TempDir();
        var path = Workbook(dir.Path); var results = Path.Combine(dir.Path, "Results"); var history = Path.Combine(dir.Path, "History");
        RerunMergeTests.WriteRun(results, 1, [1, 2, 3, 5], (n, env) => n == 2, ["dev"], prefix: "D");
        foreach (var file in Directory.GetFiles(results, "*.ndjson", SearchOption.AllDirectories)) File.WriteAllText(file, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(file), "\"D0*(\\d)\"", "\"D$1\""));
        WorkbookVersions.Save(history, RunId(1), File.ReadAllBytes(path));
        Workbook(dir.Path, Later);
        RerunMergeTests.WriteRun(results, 2, [1], (n, env) => false, ["dev"], prefix: "D");
        foreach (var file in Directory.GetFiles(results, "*.ndjson", SearchOption.AllDirectories)) File.WriteAllText(file, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(file), "\"D0*(\\d)\"", "\"D$1\""));
        WorkbookVersions.Save(history, RunId(2), File.ReadAllBytes(path));

        var shell = new EditorShellViewModel([("Shop", path)], path);
        await shell.RefreshResultsAsync();
        var vm = shell.Instances[0].Editor!;
        await vm.WorkbookChangesReady;
        var window = new DataEditorWindow(shell) { Width = 2300, Height = 800 };
        window.Show();
        void Draw() { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Avalonia.Threading.Dispatcher.UIThread.RunJobs(); }
        IEnumerable<Control> Tagged(string tag) => window.GetVisualDescendants().OfType<Control>().Where(c => c.Tag is string t && t == tag && c.IsEffectivelyVisible);
        DataRowViewModel Row(string id) => vm.VisibleRows.First(r => r.CurrentDataId == id);
        int Cell(string title) => vm.Columns.First(c => c.Title.Contains(title)).CellIndex;

        // the latest run: no line; D2 and D3 keep a result of the older run, so their changed cells are marked, and D1 ran with this workbook
        Draw();
        Assert.False(vm.HasWorkbookChanges);
        Assert.Equal("In the run of " + RowOutcome.RunTime(RunId(1)) + ": 350\nNow: 300", vm.ChangeAt(Row("D2"), Cell("total"))!.Tip);
        Assert.Null(vm.ChangeAt(Row("D1"), Cell("discount")));
        Assert.EndsWith("⚠", vm.RunOptions[1]); Assert.DoesNotContain("⚠", vm.RunOptions[0]);
        Assert.Empty(Tagged("workbook-changes"));

        vm.RunChoice = vm.RunOptions[1];
        await Until(() => vm.ShowingEarlierRun && vm.HasWorkbookChanges);
        await vm.WorkbookChangesReady;
        vm.ToggleChangesListCommand.Execute(null);
        Draw();
        if (Environment.GetEnvironmentVariable("SHOT") is { } shot) window.CaptureRenderedFrame()!.Save(shot + ".changes.png");
        Assert.Contains("3 cells · 1 new or changed column · 1 new row · 1 removed row", vm.WorkbookChangesText);
        Assert.Single(Tagged("workbook-changes"));
        Assert.Equal(4, Tagged("changed-mark").Count());   // D2 total, D3 customer and password, D1 discount
        Assert.Single(Tagged("new-column"));
        Assert.Equal("— not in this run", Row("D4").ResultText); Assert.Equal("FAIL", Row("D2").ResultText);
        Assert.Contains("(hidden)", vm.ChangeAt(Row("D3"), Cell("password"))!.Tip);

        // collapsed, and remembered
        vm.CollapseChangesCommand.Execute(null); Draw();
        Assert.Empty(Tagged("workbook-changes")); Assert.Equal("⚠ 6 changes ▾", ((Button)Tagged("workbook-changes-chip").Single()).Content);
        Assert.Equal(4, Tagged("changed-mark").Count()); Assert.True(EditorSettings.Load().WorkbookChangesCollapsed);
        if (Environment.GetEnvironmentVariable("SHOT") is { } shot2) window.CaptureRenderedFrame()!.Save(shot2 + ".collapsed.png");
        vm.ExpandChangesCommand.Execute(null);

        // put back by hand: the mark goes, and the line counts one less
        Row("D2").Cells[Cell("total")] = "350"; Draw();
        Assert.Null(vm.ChangeAt(Row("D2"), Cell("total"))); Assert.Equal(3, Tagged("changed-mark").Count());
        await Until(() => vm.WorkbookChangesText.Contains("2 cells"));

        // as it was: read-only, and an edit that gets in anyway is taken back
        vm.ShowAsItWasCommand.Execute(null); Draw();
        var old = shell.Current!;
        Assert.True(old.IsOldVersion && !ReferenceEquals(old, vm)); Assert.Single(Tagged("old-version"));
        Assert.Equal(["D1", "D2", "D3", "D5"], old.VisibleRows.Select(r => r.CurrentDataId)); Assert.Equal("PASS", old.VisibleRows[3].ResultText);
        Assert.Equal(["east", "4", "p5", "400"], old.VisibleRows[3].Cells.Skip(1)); Assert.Empty(Tagged("changed-mark"));
        Assert.True(window.FindControl<DataGrid>("Grid")!.IsReadOnly);
        if (Environment.GetEnvironmentVariable("SHOT") is { } shot3) window.CaptureRenderedFrame()!.Save(shot3 + ".asitwas.png");
        var before = File.ReadAllBytes(path);
        old.VisibleRows[0].Cells[1] = "changed"; old.SaveCommand.Execute(null); Draw();
        Assert.False(old.HasUnsavedChanges); Assert.Equal("north", old.VisibleRows[0].Cells[1]); Assert.Equal(before, File.ReadAllBytes(path));

        old.BackToTodayCommand.Execute(null); Draw();
        Assert.Same(vm, shell.Current); Assert.Equal("350", Row("D2").Cells[Cell("total")]); Assert.False(window.FindControl<DataGrid>("Grid")!.IsReadOnly);

        // another run ends it too
        vm.ShowAsItWasCommand.Execute(null); Assert.True(shell.Current!.IsOldVersion);
        ShownRunChoice.Set(results, null); await Until(() => !vm.ShowingEarlierRun);
        Assert.Same(vm, shell.Current); Assert.False(vm.HasWorkbookChanges);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_run_from_before_this_says_that_its_workbook_was_not_kept()
    {
        using var dir = new TempDir();
        var path = Workbook(dir.Path); var results = Path.Combine(dir.Path, "Results");
        RerunMergeTests.WriteRun(results, 1, [1], (n, env) => false, ["dev"], prefix: "D"); RerunMergeTests.WriteRun(results, 2, [1], (n, env) => false, ["dev"], prefix: "D");
        var shell = new EditorShellViewModel([("Shop", path)], path);
        await shell.RefreshResultsAsync();
        var vm = shell.Instances[0].Editor!;
        await vm.WorkbookChangesReady;
        Assert.False(vm.WorkbookNotKept);
        vm.RunChoice = vm.RunOptions[1];
        await Until(() => vm.WorkbookNotKept);
        Assert.False(vm.HasWorkbookChanges);
        ShownRunChoice.Set(results, null); await Until(() => !vm.WorkbookNotKept);
    }
}
