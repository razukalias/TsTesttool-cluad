using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>Templates and the one Save: edited templates are unsaved changes like edited cells, Save writes both, and templates changed on disk are reloaded or asked about.</summary>
public partial class DataEditorViewModel
{
    private TemplateDrafts? _templates;

    /// <summary>The template files open in this editor (step forms and the Template editor window share them).</summary>
    public TemplateDrafts Templates
    {
        get
        {
            if (_templates is not null) return _templates;
            _templates = new TemplateDrafts(TemplatesFolder);
            _templates.StateChanged += TemplatesStateChanged;
            _templates.ReloadedFromDisk += relative => ShowStatus($"{relative} changed on disk and was reloaded (it had no unsaved edits here).", isError: false);
            return _templates;
        }
    }

    /// <summary>The one Save (Ctrl+S anywhere in the editor and in its Template editor windows): the workbook and every edited template.</summary>
    public bool SaveAll() => SaveCore(new LoadTestingTool.Editing.WorkbookSaveOptions());

    /// <summary>Edits not written yet: in the table, or in a template.</summary>
    public bool HasUnsavedChanges => IsDirty || HasUnsavedTemplates;
    public bool HasUnsavedTemplates => _templates?.HasUnsaved == true;

    /// <summary>"Unsaved: table, 2 templates" for the status line.</summary>
    public string UnsavedSummary
    {
        get
        {
            var parts = new List<string>();
            if (IsDirty) parts.Add("table");
            var count = _templates?.Unsaved.Count ?? 0;
            if (count > 0) parts.Add(count == 1 ? $"template {_templates!.Unsaved[0].Relative}" : $"{count} templates");
            return parts.Count == 0 ? string.Empty : "Unsaved: " + string.Join(", ", parts);
        }
    }

    partial void OnIsDirtyChanged(bool value) => UnsavedStateChanged();

    private void TemplatesStateChanged()
    {
        UnsavedStateChanged();
        var changed = _templates!.ChangedOnDisk;
        TemplateConflictVisible = changed.Count > 0;
        TemplateConflictText = changed.Count == 0 ? string.Empty
            : $"{string.Join(", ", changed.Select(d => d.Relative))} changed on disk (re-recorded, edited in another program or another window) while you had unsaved edits to {(changed.Count == 1 ? "it" : "them")} here.";
        foreach (var step in StepRows) step.RefreshTemplateMark();
    }

    private void UnsavedStateChanged()
    {
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(HasUnsavedTemplates));
        OnPropertyChanged(nameof(UnsavedSummary));
        OnPropertyChanged(nameof(SaveStatusText));
        OnPropertyChanged(nameof(SaveStatusColor));
    }

    /// <summary>True when the step's template has unsaved edits (a dot in the step list).</summary>
    public bool TemplateUnsaved(string source) => source.Trim().Length > 0 && _templates?.Find(source.Trim()) is { Unsaved: true };

    // ---- a template that does not pass its check -------------------------------------------------

    [ObservableProperty] private bool _templateProblemVisible;
    [ObservableProperty] private string _templateProblemText = string.Empty;
    private string _templateProblemFile = string.Empty;

    [RelayCommand]
    private void SaveAnyway() { TemplateProblemVisible = false; SaveCore(new LoadTestingTool.Editing.WorkbookSaveOptions(), allowInvalidTemplates: true); }

    /// <summary>Shows the step that uses the template with the problem, on its Template tab.</summary>
    [RelayCommand]
    private void GoToTemplateProblem()
    {
        TemplateProblemVisible = false;
        var file = _templateProblemFile;
        var step = StepRows.FirstOrDefault(s => string.Equals(s.Row.Get("templetsource").Trim(), file, StringComparison.OrdinalIgnoreCase));
        if (step is null) { ShowStatus($"No step of this testcase uses {file}: open it from the step that does.", isError: true); return; }
        ShowSteps = true;
        SelectedStep = step;
        ShowTemplateRequested?.Invoke(step);
    }

    [RelayCommand]
    private void CancelTemplateProblem() => TemplateProblemVisible = false;

    /// <summary>The window should show this step's template tab.</summary>
    public event Action<StepRowViewModel>? ShowTemplateRequested;

    // ---- templates changed on disk ---------------------------------------------------------------

    [ObservableProperty] private bool _templateConflictVisible;
    [ObservableProperty] private string _templateConflictText = string.Empty;

    [RelayCommand]
    private void ReloadTheirTemplates() { Templates.ReloadTheirs(); ShowStatus("Took the templates as they are on disk.", isError: false); }

    [RelayCommand]
    private void KeepMyTemplates() { Templates.KeepMine(); ShowStatus("Kept your template edits: Save writes them over the files on disk.", isError: false); }

    // ---- Save and run ----------------------------------------------------------------------------

    [ObservableProperty] private bool _saveAndRunVisible;
    private Func<Task>? _pendingRun;

    [RelayCommand]
    private async Task SaveAndRun()
    {
        SaveAndRunVisible = false;
        var run = _pendingRun; _pendingRun = null;
        if (run is null || !SaveCore(new LoadTestingTool.Editing.WorkbookSaveOptions())) return;
        await run();
    }

    [RelayCommand]
    private void CancelSaveAndRun() { SaveAndRunVisible = false; _pendingRun = null; }

    /// <summary>Writes the unsaved templates for Save: null when one does not pass its check and the bar asks (Save anyway / Go to it); otherwise the files written.</summary>
    private IReadOnlyList<string>? SaveTemplates(bool allowInvalid)
    {
        if (_templates is null) return [];
        if (!allowInvalid && _templates.Problems() is { Count: > 0 } problems)
        {
            var (draft, problem) = problems[0];
            _templateProblemFile = draft.Relative;
            TemplateProblemText = $"{draft.Relative} is not valid {draft.Format}: {problem}" + (problems.Count > 1 ? $" (and {problems.Count - 1} more)" : string.Empty);
            TemplateProblemVisible = true;
            ShowStatus("Not saved yet: a template does not pass its check. Save anyway, or go to it and fix it.", isError: true);
            return null;
        }
        return _templates.SaveAll();
    }
}
