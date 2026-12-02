using LoadTestingTool.Editing;
using LoadTestingTool.Excel;
using Xunit;

namespace WorkbookEditTests;

public class CircularReferenceTests
{
    private static string Build(TempDir dir, string title, string extra) => Workbooks.CreateSmall(dir, (config, request, response) =>
    {
        request.Cell(1, 6).Value = "extra";
        request.Cell(2, 5).Value = title;
        request.Cell(2, 6).Value = extra;
    });

    [Fact]
    public void Two_cells_of_one_row_that_refer_to_each_other_are_an_error_naming_both()
    {
        using var dir = new TempDir();
        var path = Build(dir, "a=<From_request_extra_r>", "b=<From_request_title_r>");
        var problems = WorkbookValidator.Validate(WorkbookDocument.Load(path));
        var problem = Assert.Single(problems, p => p.Message.Contains("refer to each other in a circle"));
        Assert.Equal(ProblemSeverity.Error, problem.Severity);
        Assert.Contains("request.title", problem.Message);
        Assert.Contains("request.extra", problem.Message);
        var ex = Assert.Throws<InvalidDataException>(() => new WorkbookReader().Read(path));
        Assert.Contains("Circular workbook reference", ex.Message);
    }

    [Fact]
    public void A_cell_that_refers_to_itself_is_a_circle_too()
    {
        using var dir = new TempDir();
        var path = Build(dir, "x<From_request_title_r>", "fine");
        Assert.Contains(WorkbookValidator.Validate(WorkbookDocument.Load(path)), p => p.Message.Contains("circle"));
    }

    [Fact]
    public void One_way_references_are_not_reported()
    {
        using var dir = new TempDir();
        var path = Build(dir, "a=<From_request_extra_r>", "plain");
        Assert.DoesNotContain(WorkbookValidator.Validate(WorkbookDocument.Load(path)), p => p.Message.Contains("circle"));
        Assert.Equal("a=plain", new WorkbookReader().Read(path).RequestData[(1, "D1")].Variables["title"]);
    }
}
