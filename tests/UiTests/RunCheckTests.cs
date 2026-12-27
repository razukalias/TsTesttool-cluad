using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using ClosedXML.Excel;
using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using LoadTestingTool.UI;
using Xunit;

namespace UiTests;

[Collection("RunCheck")]
public sealed class RunCheckTests : IDisposable
{
    public RunCheckTests() { PcMeter.Override = () => new PcInfo(2, 8192, 4096, 10); RunCheck.Mode = "ask"; PcProfile.FilePath = Path.Combine(Path.GetTempPath(), "uitests-profile-" + Guid.NewGuid().ToString("N") + ".json"); }
    public void Dispose() { PcMeter.Override = null; RunCheck.AskOverride = null; RunCheck.Mode = "ask"; }

    private static readonly SafetyAdvice Both = new(40, 4, StepLoad.BrowserVisible, "Browser1", 350, 40, ["Browser1"], ["Desk1"], new PcInfo(2, 8192, 4096, 10));

    /// <summary>A workbook with one testcase: a visible Browser step and <paramref name="rows"/> data rows.</summary>
    private static InstanceInfo Instance(TempDir dir, int rows, string window = "visible")
    {
        var path = dir.Combine("DataEngine.xlsx");
        using (var book = new XLWorkbook())
        {
            string[] header = ["testcaseindex", "testcase", "stepname", "steptype", "templetsource", "targetUrl", "verb", "contenttype", "expectedstatus", "stoponfailure", "enabled", "stepconfig", "stage"];
            object[] values = [1, "Login", "Browser1", "Browser", "", "", "GET", "", "", true, true, $$"""{"Window":"{{window}}","Inline":"await page.GotoAsync(\"about:blank\");"}""", "Test"];
            var config = book.AddWorksheet("config");
            for (var c = 0; c < header.Length; c++) { config.Cell(1, c + 1).Value = header[c]; config.Cell(2, c + 1).Value = XLCellValue.FromObject(values[c]); }
            foreach (var name in new[] { "request", "response" })
            {
                var sheet = book.AddWorksheet(name);
                sheet.Cell(1, 1).Value = "testcaseindex"; sheet.Cell(1, 2).Value = "testcase"; sheet.Cell(1, 3).Value = "dataid";
                for (var r = 0; r < rows; r++) { sheet.Cell(r + 2, 1).Value = 1; sheet.Cell(r + 2, 2).Value = "Login"; sheet.Cell(r + 2, 3).Value = $"R{r + 1}"; }
            }
            book.SaveAs(path);
        }
        return new InstanceInfo { Name = "x", FolderPath = dir.Path, WorkbookPath = path, TestcaseSelection = "0", RowsExecutionMode = "parallel", MaxParallelRows = 100, Iterations = 1 };
    }

    [AvaloniaFact]
    public void The_plan_counts_the_rows_and_windows_the_runner_will_start()
    {
        using var dir = new TempDir();
        var item = Instance(dir, 12);
        var advice = RunCheck.Plan(item, [], []);
        Assert.NotNull(advice);
        Assert.Equal(12, advice!.Wanted);
        Assert.Equal(12, advice.VisibleWindows);
        Assert.Equal(2, advice.SafeRows);   // 2 cores / 0.7 core a visible browser
        Assert.True(advice.NeedsChoice(RunSafety.DefaultWindowLimit));
        var oneByOne = RunCheck.Plan(item, [("--rows-execution-mode", "sequential")], []);
        Assert.False(oneByOne!.NeedsChoice(RunSafety.DefaultWindowLimit));
    }

    [AvaloniaFact]
    public void Each_choice_becomes_command_line_values_for_this_run_only()
    {
        Assert.Equal([("--safety", "auto"), ("--safe-rows", "4")], RunCheck.Overrides(Both, new RunCheckChoice(RowsChoice.Safe, WindowsChoice.Queue, false)));
        Assert.Equal([("--safety", "auto"), ("--safe-rows", "0"), ("--browser-window", "headless")], RunCheck.Overrides(Both, new RunCheckChoice(RowsChoice.KeepAll, WindowsChoice.Headless, false)));
        Assert.Equal([("--safety", "auto"), ("--safe-rows", "4"), ("--rows-execution-mode", "sequential"), ("--scenarios-parallel", "false")], RunCheck.Overrides(Both, new RunCheckChoice(RowsChoice.Safe, WindowsChoice.OneByOne, false)));
        Assert.Equal([("--safety", "auto"), ("--safe-rows", "4"), ("--window-limit", "0")], RunCheck.Overrides(Both, new RunCheckChoice(RowsChoice.Safe, WindowsChoice.All, false)));
    }

    [AvaloniaFact]
    public async Task The_setting_decides_whether_the_app_asks()
    {
        using var dir = new TempDir();
        var item = Instance(dir, 12);
        var owner = new Window();
        var asked = 0;
        RunCheck.AskOverride = _ => { asked++; return Task.FromResult<RunCheckChoice?>(new RunCheckChoice(RowsChoice.Safe, WindowsChoice.Queue, FromNowOnAutomatic: true)); };
        RunCheck.Mode = "off";
        Assert.Equal([("--safety", "off")], await RunCheck.BeforeLaunchAsync(owner, item, [], []));
        RunCheck.Mode = "ask";
        var chosen = await RunCheck.BeforeLaunchAsync(owner, item, [], []);
        Assert.Equal(1, asked);
        Assert.Equal([("--safety", "auto"), ("--safe-rows", "2")], chosen);
        Assert.Equal("auto", RunCheck.Mode);   // "from now on" ticked
        Assert.Equal([("--safety", "auto")], await RunCheck.BeforeLaunchAsync(owner, item, [], []));
        Assert.Equal(1, asked);   // automatic: not asked again
        RunCheck.Mode = "ask";
        RunCheck.AskOverride = _ => Task.FromResult<RunCheckChoice?>(null);
        Assert.Null(await RunCheck.BeforeLaunchAsync(owner, item, [], []));   // Cancel: no run
    }

    [AvaloniaFact]
    public async Task A_light_run_starts_without_a_question()
    {
        using var dir = new TempDir();
        var item = Instance(dir, 3, window: "headless");
        RunCheck.AskOverride = _ => throw new InvalidOperationException("must not ask");
        Assert.Equal([("--safety", "auto")], await RunCheck.BeforeLaunchAsync(new Window(), item, [], []));
    }

    [AvaloniaFact]
    public async Task The_window_shows_both_questions_with_the_recommended_answers_chosen()
    {
        var owner = new Window(); owner.Show();
        var dialog = new RunCheckWindow(Both);
        var shown = dialog.ShowDialog<RunCheckChoice?>(owner);
        T Find<T>(string tag) where T : Control => dialog.GetLogicalDescendants().OfType<T>().Single(c => Equals(c.Tag, tag));
        Assert.True(Find<RadioButton>("run-check-rows-safe").IsChecked);
        Assert.True(Find<RadioButton>("run-check-win-queue").IsChecked);
        Assert.True(Find<CheckBox>("run-check-auto").IsChecked);
        var texts = string.Join("\n", dialog.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text));
        Assert.Contains("40 rows at a time", texts);
        Assert.Contains("40 browser windows", texts);
        Assert.Contains("Desk1", texts);
        Find<RadioButton>("run-check-rows-keep").IsChecked = true;
        Find<RadioButton>("run-check-win-headless").IsChecked = true;
        Find<CheckBox>("run-check-auto").IsChecked = false;
        Find<Button>("run-check-start").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(new RunCheckChoice(RowsChoice.KeepAll, WindowsChoice.Headless, false), await shown);
    }

    [AvaloniaFact]
    public void Only_the_question_that_applies_is_shown()
    {
        var rowsOnly = Both with { VisibleWindows = 0, VisibleSteps = [], QueuedSteps = [] };
        var dialog = new RunCheckWindow(rowsOnly);
        var tags = dialog.GetLogicalDescendants().OfType<Control>().Select(c => c.Tag as string).Where(t => t is not null).ToList();
        Assert.Contains("run-check-rows-safe", tags);
        Assert.DoesNotContain("run-check-win-queue", tags);
    }
}
