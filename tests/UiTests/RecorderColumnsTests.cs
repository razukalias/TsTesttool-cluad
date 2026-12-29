using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

/// <summary>What the Browser recorder does to the table: columns it adds go again when a check is taken back or the recording is cancelled.</summary>
public class RecorderColumnsTests
{
    [AvaloniaFact]
    public void Cancelling_puts_the_table_back_and_a_column_can_be_taken_back_alone()
    {
        using var dir = new TempDir();
        var window = DataEditorWindow.Open(Samples.CreateLarge(dir, rows: 3), null); window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var editor = window.Shell.Instances[0].Editor!;
        editor.SelectedTestcase = editor.Testcases[0];
        const string step = "CreateCustomer";
        var before = editor.ResponsePathsOf(step).ToList();
        var titles = editor.Columns.Select(c => c.Title).ToList();
        editor.UndoBackTo(editor.UndoMark(), "x");                 // nothing changed: nothing happens
        Assert.False(editor.CanUndo);

        var mark = editor.UndoMark();
        Assert.True(editor.EnsureAssertColumn(step, "contains", "REGISTRATOR_TXT", "Svc", everyRow: true));
        Assert.True(editor.EnsureAssertColumn(step, "eq", "Status", "Open"));
        Assert.Equal("Svc", editor.FirstRowResponse(step, "REGISTRATOR_TXT"));
        Assert.True(editor.RemoveResponseColumn(step, "Status"));
        Assert.Equal(before.Append("REGISTRATOR_TXT"), editor.ResponsePathsOf(step));

        editor.UndoBackTo(mark, "Cancelled.");
        Assert.Equal(before, editor.ResponsePathsOf(step));
        Assert.Equal(titles, editor.Columns.Select(c => c.Title));
        Assert.False(editor.CanUndo);
        window.Close();
    }

    [AvaloniaFact]
    public void Picture()
    {
        if (Environment.GetEnvironmentVariable("EDIT_PICTURE") is not { } picture) return;
        var F = ":is(iframe,frame)[name=\\\"FORM_FRAME\\\"]";
        var script = $$"""
            await page.GotoAsync("https://site.test/Asp/NotLoggedInForm.asp");
            // tst-choices: [{"c":"page.Locator(\"#SUBMIT\")","l":"id = SUBMIT","n":1},{"c":"page.GetByRole(AriaRole.Button, new() { Name = \"Logga in\", Exact = true })","l":"role button named \"Logga in\"","n":1}]
            var page2 = await page.RunAndWaitForPopupAsync(async () => { await page.Locator("#SUBMIT").ClickAsync(); });
            await page2.FrameLocator("{{F}}").GetByRole(AriaRole.Link, new() { Name = "Körkort", Exact = true }).ClickAsync();
            await page2.GotoAsync("https://site.test/ASP/StandardMandatoryCaseForm.asp?DIARYREF=2&CASEREF=218625");
            await Check("Check #REGISTRATOR_TXT is disabled", async () => await Assertions.Expect(page2.FrameLocator("{{F}}").Locator("#REGISTRATOR_TXT")).ToBeDisabledAsync(), page2.FrameLocator("{{F}}").Locator("#REGISTRATOR_TXT"));
            await Capture("REGISTRATOR_TXT", await page2.FrameLocator("{{F}}").Locator("#REGISTRATOR_TXT").InputValueAsync(), page2.FrameLocator("{{F}}").Locator("#REGISTRATOR_TXT"));
            """;
        var window = new BrowserRecorderWindow(null, "chrome", null, script) { Width = 1100, Height = 900, Workbook = new RecorderWorkbook { Step = "Browser1", ResponsePaths = () => ["REGISTRATOR_TXT"], RequestColumns = () => ["name"], EnsureColumn = (_, _, _) => true, OpenWizard = (_, _) => { } } };
        window.Show(); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()!.Save(picture);
        window.Close();
    }
}
