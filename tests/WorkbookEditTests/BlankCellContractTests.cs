using System.Reflection;
using ClosedXML.Excel;
using LoadTestingTool.Domain;
using LoadTestingTool.Excel;
using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

// A column that exists with a blank cell in a row checks nothing there and is not reported as "Unexpected response path" (any verb);
// a field that has no column still is.
public class BlankCellContractTests
{
    private static IReadOnlyList<AssertionResult> Run(string verb, string? cell, string body)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Response");
        ws.Cell(1, 1).Value = "testcaseindex"; ws.Cell(1, 2).Value = "testcase"; ws.Cell(1, 3).Value = "dataid"; ws.Cell(1, 4).Value = "{" + verb + "}S.a"; ws.Cell(1, 5).Value = "{eq}S.b";
        ws.Cell(2, 1).Value = 1; ws.Cell(2, 2).Value = "T"; ws.Cell(2, 3).Value = "d"; ws.Cell(2, 5).Value = "x";
        if (cell is not null) ws.Cell(2, 4).Value = cell;
        var read = typeof(WorkbookReader).GetMethod("ReadAssertions", BindingFlags.NonPublic | BindingFlags.Static)!;
        var found = (System.Collections.IDictionary)read.Invoke(null, [wb, new Dictionary<string, string>()])!;
        var definitions = found.Values.Cast<IReadOnlyList<AssertionDefinition>>().SelectMany(x => x).ToList();
        return new AssertionEngine().Evaluate(body, "json", definitions, "r", "q");
    }

    [Theory]
    [InlineData("eq")] [InlineData("ne")] [InlineData("contains")] [InlineData("regex")] [InlineData("gt")] [InlineData("startswith")] [InlineData("in")]
    public void A_blank_cell_of_an_existing_column_is_not_an_unexpected_field(string verb)
    {
        var results = Run(verb, null, "{\"a\":\"hello\",\"b\":\"x\"}");
        Assert.DoesNotContain(results, r => r.Result == "FAIL");
        Assert.DoesNotContain(results, r => r.FailureMessage.StartsWith("Unexpected"));
    }

    [Fact]
    public void A_field_without_any_column_is_still_unexpected()
    {
        var results = Run("contains", null, "{\"a\":\"hello\",\"b\":\"x\",\"c\":\"new\"}");
        var failed = Assert.Single(results, r => r.Result == "FAIL");
        Assert.Contains("'c'", failed.FailureMessage);
    }

    [Fact]
    public void A_filled_cell_is_still_checked_and_a_blank_column_of_an_object_covers_its_fields()
    {
        Assert.Contains(Run("contains", "zzz", "{\"a\":\"hello\",\"b\":\"x\"}"), r => r.Result == "FAIL" && r.ResponsePath == "a");
        Assert.DoesNotContain(Run("contains", null, "{\"a\":{\"x\":1,\"y\":2},\"b\":\"x\"}"), r => r.Result == "FAIL");
    }
}
