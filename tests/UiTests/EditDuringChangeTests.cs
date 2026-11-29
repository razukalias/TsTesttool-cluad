using System.Collections.Specialized;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

/// <summary>
/// An edit that the editor answers by changing the same cells again (a rename that refreshes the parent column, a value it refuses)
/// happens inside the cells' change notice. With a second listener (the step form, the grid) .NET forbids that change; it must wait
/// for the notice to end instead of throwing and leaving the rename half done.
/// </summary>
public class EditDuringChangeTests
{
    private static string ControlFlowCopy(TempDir dir)
    {
        var source = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Instances", "ControlFlowScenarios", "ControlFlowScenarios.xlsx");
        var copy = dir.Combine("ControlFlowScenarios.xlsx");
        File.Copy(Path.GetFullPath(source), copy);
        return copy;
    }

    [AvaloniaFact]
    public void RenamingAStepWhileTheFormListensKeepsTheRenameWhole()
    {
        using var dir = new TempDir();
        var editor = new DataEditorViewModel(ControlFlowCopy(dir), "ControlFlow");
        editor.SelectedTestcase = editor.Testcases.First(t => t.Name == "IfElse");
        editor.ShowTestcaseSteps();
        var step = editor.StepRows.First();
        var old = step.CurrentName;
        var formSaw = 0;
        NotifyCollectionChangedEventHandler form = (_, _) => formSaw++;
        step.Cells.CollectionChanged += form;   // the step form follows the name cell, as it does on screen

        step.Cells[0] = old + "2";
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(old + "2", step.CurrentName);
        Assert.Equal(old + "2", step.Cells[0]);
        Assert.True(editor.IsDirty);
        Assert.Contains("rename", editor.UndoTip, StringComparison.OrdinalIgnoreCase);
        Assert.True(formSaw >= 1);
        step.Cells.CollectionChanged -= form;
    }

    [AvaloniaFact]
    public void ARefusedStepNameGoesBackEvenWhileTheFormListens()
    {
        using var dir = new TempDir();
        var editor = new DataEditorViewModel(ControlFlowCopy(dir), "ControlFlow");
        editor.SelectedTestcase = editor.Testcases.First(t => t.Name == "IfElse");
        editor.ShowTestcaseSteps();
        var step = editor.StepRows.First();
        var old = step.CurrentName;
        step.Cells.CollectionChanged += (_, _) => { };

        step.Cells[0] = "   ";
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(old, step.Cells[0]);
        Assert.Equal(old, step.CurrentName);
    }

    [AvaloniaFact]
    public void ATooLongValueGoesBackEvenWhileTheGridListens()
    {
        using var dir = new TempDir();
        var editor = new DataEditorViewModel(Samples.CreateLarge(dir, rows: 2), "Customers");
        editor.SelectedTestcase = editor.Testcases.First();
        var row = editor.VisibleRows.First();
        var before = row.Cells[1];
        row.Cells.CollectionChanged += (_, _) => { };

        row.Cells[1] = new string('x', 40_000);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(before, row.Cells[1]);
    }
}
