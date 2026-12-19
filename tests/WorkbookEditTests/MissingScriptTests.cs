using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

public class MissingScriptTests
{
    private static StepExecutionRequest Request(string step, string templates, string root) => new()
    {
        Step = new RequestStep { StepName = step }, Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = root, TemplatesFolder = templates, CancellationToken = CancellationToken.None,
    };

    [Fact]
    public void Names_a_recording_that_is_not_linked_with_its_date_and_address()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var templates = Directory.CreateDirectory(Path.Combine(dir, "Templates")).FullName;
        File.WriteAllText(Path.Combine(templates, "Browser1-recorded.csx"), "// recorded\nawait page.GotoAsync(\"http://127.0.0.1:8099/testsite\");\n");
        var text = MissingScript.Message("Browser", Request("Browser1", templates, dir));
        Assert.StartsWith("A Browser step needs a script", text);
        Assert.Contains("Browser1-recorded.csx", text);
        Assert.Contains("opens http://127.0.0.1:8099/testsite", text);
        Assert.Contains("not linked to this step", text);
    }

    [Fact]
    public void Finds_it_under_the_workspace_and_reads_a_desktop_launch()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        Directory.CreateDirectory(Path.Combine(dir, "Templates"));
        File.WriteAllText(Path.Combine(dir, "Templates", "Desk1-recorded.csx"), "Launch(@\"C:\\Windows\\notepad.exe\");\n");
        var text = MissingScript.Message("Desktop", Request("Desk1", "", dir));
        Assert.Contains("Desk1-recorded.csx", text);
        Assert.Contains(@"opens C:\Windows\notepad.exe", text);
    }

    [Fact]
    public void Says_only_the_old_text_when_there_is_no_recording()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        Assert.Equal("A Browser step needs a script (the Template, or Inline in the step settings).", MissingScript.Message("Browser", Request("Browser1", dir, dir)));
    }
}
