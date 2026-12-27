namespace LoadTestingTool.UI.DataEditor;

// Tree actions that create or copy testcases and steps.
public sealed partial class EditorShellViewModel
{
    /// <summary>The "+" on an instance: adds a testcase and selects it with its name ready to type.</summary>
    public async Task<TestcaseItem?> AddTestcaseAsync(InstanceNode instance)
    {
        if (instance.CanLoad) await LoadAsync(instance);
        if (instance.Editor is not { } editor) return null;
        instance.IsExpanded = true;
        if (editor.AddTestcaseQuick() is not { } index) return null;
        var node = instance.Testcases.FirstOrDefault(t => t.Index == index);
        if (node is not null) SelectedNode = node;
        return node;
    }

    /// <summary>New testcase (the + on an instance, from the dialog): the testcase with its steps; selects its first step. Returns the new testcase, or null.</summary>
    public async Task<TestcaseItem?> AddPlannedTestcaseAsync(InstanceNode instance, string name, IReadOnlyList<LoadTestingTool.Editing.PlannedStep> steps)
    {
        if (instance.CanLoad) await LoadAsync(instance);
        if (instance.Editor is not { } editor) return null;
        instance.IsExpanded = true;
        if (editor.AddPlannedTestcase(name, steps) is not { } added) return null;
        var node = instance.Testcases.FirstOrDefault(t => t.Index == added.Index);
        if (node is null) return null;
        node.IsExpanded = true;
        SelectedNode = (object?)node.StepNodes.FirstOrDefault() ?? node;
        return node;
    }

    /// <summary>Add step (the + on a testcase, from the dialog): the step at the end of the testcase, selected.</summary>
    public StepNode? AddPlannedStep(TestcaseItem testcase, LoadTestingTool.Editing.PlannedStep step)
    {
        if (EditorOf(testcase) is not { } editor) return null;
        Current = editor;
        if (!ReferenceEquals(editor.SelectedTestcase, testcase)) editor.SelectedTestcase = testcase;
        if (editor.AddPlannedStep(step) is not { } name) return null;
        testcase.IsExpanded = true;
        var node = testcase.StepNodes.FirstOrDefault(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase));
        if (node is not null) SelectedNode = node;
        return node;
    }

    /// <summary>Reads an instance's workbook now (for the copy menus, which need its testcases).</summary>
    public void EnsureLoaded(InstanceNode instance) { if (instance.CanLoad) Load(instance); }

    /// <summary>The "+" on a testcase: adds a step under it and selects it with its name ready to type.</summary>
    public StepNode? AddStep(TestcaseItem testcase)
    {
        if (EditorOf(testcase) is not { } editor) return null;
        Current = editor;
        if (!ReferenceEquals(editor.SelectedTestcase, testcase)) editor.SelectedTestcase = testcase;
        var before = editor.StepRows.Count;
        editor.AddStepCommand.Execute(null);
        if (editor.StepRows.Count == before || editor.SelectedTestcase is not { } owner) return null;
        owner.IsExpanded = true;
        var node = owner.StepNodes.FirstOrDefault(n => string.Equals(n.Name, editor.StepRows[^1].CurrentName, StringComparison.OrdinalIgnoreCase));
        if (node is not null) SelectedNode = node;
        return node;
    }

    /// <summary>Where "Add step" puts the new step relative to the right-clicked item.</summary>
    public enum StepPlacement { End, After, Inside, InsideElse }

    /// <summary>Right-click "Add step ▸ type": at the end of a testcase, right after a step, or inside a control step (its else branch for an If). Selects the new step.</summary>
    public StepNode? AddStepOfType(object context, string type, StepPlacement placement)
    {
        TestcaseItem? owner = context as TestcaseItem ?? (context as StepNode)?.Owner;
        if (owner is null || EditorOf(owner) is not { } editor) return null;
        Current = editor;
        if (!ReferenceEquals(editor.SelectedTestcase, owner)) editor.SelectedTestcase = owner;
        var step = context as StepNode;
        var name = placement switch
        {
            StepPlacement.After when step is not null => editor.AddStepOfType(type, afterStep: step.Name),
            StepPlacement.Inside when step is not null => editor.AddStepOfType(type, parent: step.Name),
            StepPlacement.InsideElse when step is not null => editor.AddStepOfType(type, parent: step.Name, elseBranch: true),
            _ => editor.AddStepOfType(type),
        };
        if (name is null) return null;
        owner.IsExpanded = true;
        var node = owner.StepNodes.FirstOrDefault(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase));
        if (node is not null) SelectedNode = node;
        return node;
    }

    /// <summary>Right-click "Remove step and its children".</summary>
    public void RemoveStepWithChildren(StepNode step)
    {
        if (EditorOf(step) is not { } editor) return;
        Current = editor;
        var owner = step.Owner;
        if (!ReferenceEquals(editor.SelectedTestcase, owner)) editor.SelectedTestcase = owner;
        var position = owner.StepNodes.IndexOf(step);
        editor.RemoveStepWithChildrenNamed(step.Name);
        SelectedNode = owner.StepNodes.Count == 0 ? owner : owner.StepNodes[Math.Clamp(position, 0, owner.StepNodes.Count - 1)];
    }

    /// <summary>Duplicate or delete on the right-clicked testcase (not on whichever one was selected before): selects it, then opens the panel.</summary>
    public void OpenTestcasePanel(TestcaseItem testcase, bool delete)
    {
        if (EditorOf(testcase) is not { } editor) return;
        Current = editor;
        if (!ReferenceEquals(editor.SelectedTestcase, testcase)) editor.SelectedTestcase = testcase;
        SelectedNode = testcase;
        if (delete) editor.OpenDeleteTestcaseCommand.Execute(null);
        else editor.OpenCopyTestcaseCommand.Execute(null);
    }

    /// <summary>"Duplicate step…" in the tree: selects the clicked step's testcase and opens the panel for its name and template choice.</summary>
    public void OpenDuplicateStepPanel(StepNode step)
    {
        if (EditorOf(step) is not { } editor) return;
        Current = editor;
        if (!ReferenceEquals(editor.SelectedTestcase, step.Owner)) editor.SelectedTestcase = step.Owner;
        SelectedNode = step;
        editor.OpenDuplicateStep(step.Name);
    }

    public void DuplicateStep(StepNode step)
    {
        if (EditorOf(step) is not { } editor) return;
        Current = editor;
        if (!ReferenceEquals(editor.SelectedTestcase, step.Owner)) editor.SelectedTestcase = step.Owner;
        if (editor.DuplicateStepNamed(step.Name) is not { } name) return;
        var node = editor.SelectedTestcase?.StepNodes.FirstOrDefault(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase));
        if (node is not null) SelectedNode = node;
    }

    /// <summary>Removes the step that was right-clicked (not the selected one) with its data columns, then selects a neighbour.</summary>
    /// <summary>Makes the step's instance and testcase current and returns its editor (null when it cannot be opened).</summary>
    /// <summary>The editor of the workbook a testcase is in.</summary>
    public DataEditorViewModel? EditorForTestcase(TestcaseItem testcase) => EditorOf(testcase);

    public DataEditorViewModel? EditorFor(StepNode step)
    {
        if (EditorOf(step) is not { } editor) return null;
        Current = editor;
        if (!ReferenceEquals(editor.SelectedTestcase, step.Owner)) editor.SelectedTestcase = step.Owner;
        SelectedNode = step;
        return editor;
    }

    /// <summary>Tree menu: puts a step inside a control step (null = top level), or one level out.</summary>
    public void PutStepInside(StepNode step, string? parent, bool elseBranch = false, bool oneLevelOut = false)
    {
        if (EditorFor(step) is not { } editor) return;
        var name = step.Name;
        if (oneLevelOut) editor.MoveStepOutNamed(name); else editor.SetStepParentNamed(name, parent, elseBranch);
        if (step.Owner.StepNodes.FirstOrDefault(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)) is { } again) SelectedNode = again;
    }

    /// <summary>The data columns with values that removing the step would take out.</summary>
    public IReadOnlyList<string> ColumnsWithData(StepNode step) => EditorOf(step)?.ColumnsWithDataOfStep(step.Name) ?? [];

    public void RemoveStep(StepNode step)
    {
        if (EditorOf(step) is not { } editor) return;
        Current = editor;
        var owner = step.Owner;
        if (!ReferenceEquals(editor.SelectedTestcase, owner)) editor.SelectedTestcase = owner;
        var position = owner.StepNodes.IndexOf(step);
        editor.RemoveStepNamed(step.Name);
        if (owner.StepNodes.Count == 0) SelectedNode = owner;
        else SelectedNode = owner.StepNodes[Math.Clamp(position, 0, owner.StepNodes.Count - 1)];
    }

    /// <summary>Says why a copy did not happen, in the status line of the editor that is shown (a copy that did nothing without a word looks like a button that does not work).</summary>
    private void ReportCopyProblem(DataEditorViewModel? where, string message) => (where ?? Current)?.ShowErrorMessage(message);

    /// <summary>Copies a testcase into another instance; the target keeps it unsaved until saved.</summary>
    public async Task CopyTestcaseToAsync(TestcaseItem testcase, InstanceNode target)
    {
        DataEditorViewModel? source = null;
        try
        {
            if (EditorOf(testcase) is not { } from) { ReportCopyProblem(null, $"Copy not done: the instance of testcase {testcase.Title} is not open."); return; }
            source = from;
            if (target.CanLoad) await LoadAsync(target);
            if (target.Editor is not { } editor) { ReportCopyProblem(source, $"Copy not done: {target.Name} could not be opened{(string.IsNullOrWhiteSpace(target.Error) ? "." : ": " + target.Error)}"); return; }
            if (ReferenceEquals(editor, source)) { Current = source; source.OpenCopyTestcaseCommand.Execute(null); return; }
            if (editor.ImportTestcase(source, testcase.Index) is not { } index) { Current = editor; return; }
            target.IsExpanded = true;
            if (target.Testcases.FirstOrDefault(t => t.Index == index) is { } node) SelectedNode = node;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ReportCopyProblem(source, $"Copy of testcase {testcase.Title} to {target.Name} failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>Copies a step into a testcase of another instance (or another testcase of the same one).</summary>
    public async Task CopyStepToAsync(StepNode step, InstanceNode target, TestcaseItem targetTestcase, bool withValues = true)
    {
        DataEditorViewModel? source = null;
        try
        {
            if (EditorOf(step) is not { } from) { ReportCopyProblem(null, $"Copy not done: the instance of step {step.Name} is not open."); return; }
            source = from;
            if (target.CanLoad) await LoadAsync(target);
            if (target.Editor is not { } editor) { ReportCopyProblem(source, $"Copy not done: {target.Name} could not be opened{(string.IsNullOrWhiteSpace(target.Error) ? "." : ": " + target.Error)}"); return; }
            var row = source.StepRows.FirstOrDefault(r => string.Equals(r.CurrentName, step.Name, StringComparison.OrdinalIgnoreCase))
                ?? (ReferenceEquals(source.SelectedTestcase, step.Owner) ? null : SelectStepOwner(source, step));
            if (row is null) { ReportCopyProblem(source, $"Copy not done: step {step.Name} was not found in its testcase."); return; }
            var targetIndex = targetTestcase.Index;
            if (editor.ImportStep(source, row, targetIndex, withValues) is not { } name) { Current = editor; return; }
            target.IsExpanded = true;
            var owner = target.Testcases.FirstOrDefault(t => t.Index == targetIndex);
            if (owner is null) return;
            owner.IsExpanded = true;
            SelectedNode = (object?)owner.StepNodes.FirstOrDefault(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)) ?? owner;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ReportCopyProblem(source, $"Copy of step {step.Name} to {target.Name} failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static StepRowViewModel? SelectStepOwner(DataEditorViewModel editor, StepNode step)
    {
        editor.SelectedTestcase = step.Owner;
        return editor.StepRows.FirstOrDefault(r => string.Equals(r.CurrentName, step.Name, StringComparison.OrdinalIgnoreCase));
    }
}
