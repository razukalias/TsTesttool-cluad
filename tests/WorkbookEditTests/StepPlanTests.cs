using LoadTestingTool.Editing;
using LoadTestingTool.Excel;
using Xunit;

namespace WorkbookEditTests;

/// <summary>New instance without examples: the first testcase with the steps picked, their quick fields, one data row R1 and no example columns.</summary>
public class StepPlanTests
{
    [Fact]
    public void A_new_workbook_has_the_picked_steps_one_data_row_and_no_example_columns()
    {
        var folder = Directory.CreateTempSubdirectory("plan").FullName;
        PlannedStep[] plan =
        [
            new("Web", "OpenSite", "https://site/case", RecordAfter: true),
            new("HTTP", "", "https://api/users", "POST"),
            new("SQL", "CheckCase", "Server=db;Database=cases"),
            new("Desktop", "", @"C:\Apps\Case.exe"),
            new("If", "IfFound"),
        ];
        var (path, names) = StepPlan.CreateWorkbook(folder, "DataEngine.xlsx", "Login", plan);
        Assert.Equal(["OpenSite", "Request1", "CheckCase", "Desktop1", "IfFound"], names);
        Assert.Equal("Enter the URL of Request1.", StepPlan.Problem([new PlannedStep("HTTP", "Request1")]));
        Assert.Null(StepPlan.Problem(plan));

        var model = new WorkbookReader().Read(path);
        var testcase = Assert.Single(model.Testcases);
        Assert.Equal("Login", testcase.Testcase);
        Assert.Equal([LoadTestingTool.Domain.StepType.Browser, LoadTestingTool.Domain.StepType.Http, LoadTestingTool.Domain.StepType.Sql, LoadTestingTool.Domain.StepType.Desktop, LoadTestingTool.Domain.StepType.If], testcase.Steps.Select(s => s.StepType));
        var http = testcase.Steps[1];
        Assert.Equal("empty.json", http.TemplateSource);
        Assert.Equal("https://api/users", http.TargetUrl);
        Assert.Equal("POST", http.Verb.ToUpperInvariant());
        Assert.Contains("Server=db;Database=cases", testcase.Steps[2].StepConfig);
        Assert.Equal("OpenSite.csx", testcase.Steps[0].TemplateSource);
        Assert.Contains("GotoAsync(@\"https://site/case\")", File.ReadAllText(Path.Combine(folder, "Templates", "OpenSite.csx")));
        Assert.Contains(@"Launch(@""C:\Apps\Case.exe"")", File.ReadAllText(Path.Combine(folder, "Templates", "Desktop1.csx")));

        var row = Assert.Single(model.RequestData.Values);
        Assert.Equal("R1", row.DataId);
        var document = WorkbookDocument.Load(path);
        Assert.Equal(["testcaseindex", "testcase", "dataid"], document.Request.Headers.Take(3));
        Assert.DoesNotContain(document.Request.Headers, h => h is "userid");
        Assert.DoesNotContain(document.Response.Headers, h => h.Contains("statusCode", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Names_are_suggested_per_type_and_never_taken_twice()
    {
        Assert.Equal("Browser1", StepPlan.SuggestName("Web", []));
        Assert.Equal("Request3", StepPlan.SuggestName("HTTP", ["Request1", "request2"]));
        Assert.Equal("Manual1", StepPlan.SuggestName("ActionManual", []));
        Assert.Equal("URL", StepPlan.QuickLabel("GraphQL"));
        Assert.Null(StepPlan.QuickLabel("If"));
        Assert.True(StepPlan.CanRecord("Desktop"));
        Assert.False(StepPlan.CanRecord("HTTP"));
    }
}
