using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

/// <summary>One Save for the table and the templates: template edits are unsaved changes, are kept while moving between steps, and changes on disk are noticed.</summary>
public class OneSaveTests
{
    private static (DataEditorWindow Window, EditorShellViewModel Shell, StepRowViewModel Step) Open(TempDir dir)
    {
        var window = DataEditorWindow.Open(Samples.CreateLarge(dir, rows: 3), null);
        window.Width = 1300; window.Height = 900;
        window.Show();
        var shell = window.Shell;
        shell.Current!.ShowSteps = true;
        shell.SelectedNode = shell.Instances[0].Testcases[0].StepNodes[0];
        Pump();
        return (window, shell, shell.Current!.FocusedStep!);
    }

    private static void Pump() => Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    private static StepFormView Form(Window window) => window.GetVisualDescendants().OfType<StepFormView>().Single();

    private static (DataEditorViewModel Editor, StepFormView Form, string File) WithTemplate(TempDir dir, out DataEditorWindow window, string text = "{\"id\": 1}")
    {
        (window, var shell, var step) = Open(dir);
        var editor = shell.Current!;
        Directory.CreateDirectory(editor.TemplatesFolder);
        File.WriteAllText(Path.Combine(editor.TemplatesFolder, "login.json"), text);
        step.Write("templetsource", "login.json");
        Assert.True(editor.SaveAll());   // start from a saved state
        Pump();
        return (editor, Form(window), Path.Combine(editor.TemplatesFolder, "login.json"));
    }

    [AvaloniaFact]
    public void A_template_edit_is_an_unsaved_change_and_one_Save_writes_it_with_the_workbook()
    {
        using var dir = new TempDir();
        var (editor, form, file) = WithTemplate(dir, out var window);
        Assert.False(editor.HasUnsavedChanges);
        form.TemplateText = "{\"id\": 2}";
        Pump();
        Assert.True(editor.HasUnsavedTemplates);
        Assert.False(editor.IsDirty);   // the table itself is unchanged
        Assert.Equal("Unsaved: template login.json", editor.SaveStatusText);
        Assert.Equal("● template", editor.FocusedStep!.TemplateMark);
        editor.FocusedStep.Write("description", "changed too");
        Assert.True(editor.IsDirty);
        Assert.Equal("Unsaved: table, template login.json", editor.UnsavedSummary);

        Assert.True(editor.SaveAll());
        Assert.Equal("{\"id\": 2}", File.ReadAllText(file));
        Assert.False(editor.HasUnsavedChanges);
        Assert.Equal("All changes saved", editor.SaveStatusText);
        Assert.Contains("and the template login.json", editor.StatusMessage);
        Assert.Equal(string.Empty, editor.FocusedStep.TemplateMark);
        window.Close();
    }

    [AvaloniaFact]
    public void Edits_are_kept_while_moving_to_another_step_and_back()
    {
        using var dir = new TempDir();
        var (editor, form, file) = WithTemplate(dir, out var window);
        var shell = window.Shell;
        editor.AddStepCommand.Execute(null);   // a second step to move to
        Pump();
        shell.SelectedNode = shell.Instances[0].Testcases[0].StepNodes[0];
        Pump();
        form = Form(window);
        form.TemplateText = "{\"kept\": true}";
        shell.SelectedNode = shell.Instances[0].Testcases[0].StepNodes[1];   // another step
        Pump();
        shell.SelectedNode = shell.Instances[0].Testcases[0].StepNodes[0];
        Pump();
        Assert.Equal("{\"kept\": true}", Form(window).TemplateText);
        Assert.Equal("{\"id\": 1}", File.ReadAllText(file));   // not written until Save
        window.Close();
    }

    [AvaloniaFact]
    public void Closing_asks_and_Discard_throws_the_template_edit_away()
    {
        using var dir = new TempDir();
        var (editor, form, file) = WithTemplate(dir, out var window);
        form.TemplateText = "{\"id\": 3}";
        Assert.False(editor.RequestClose());
        Assert.True(editor.ClosePromptVisible);
        editor.DiscardAndCloseCommand.Execute(null);
        Assert.False(editor.HasUnsavedChanges);
        Assert.Equal("{\"id\": 1}", File.ReadAllText(file));
        window.Close();
    }

    [AvaloniaFact]
    public void A_broken_template_stops_the_Save_until_Save_anyway()
    {
        using var dir = new TempDir();
        var (editor, form, file) = WithTemplate(dir, out var window);
        form.TemplateText = "{\"id\": ";
        Assert.False(editor.SaveAll());
        Assert.True(editor.TemplateProblemVisible);
        Assert.Contains("login.json is not valid JSON", editor.TemplateProblemText);
        Assert.Equal("{\"id\": 1}", File.ReadAllText(file));
        editor.SaveAnywayCommand.Execute(null);
        Assert.Equal("{\"id\": ", File.ReadAllText(file));
        Assert.False(editor.TemplateProblemVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_template_changed_on_disk_is_reloaded_when_it_has_no_edits_and_asked_about_when_it_has()
    {
        using var dir = new TempDir();
        var (editor, form, file) = WithTemplate(dir, out var window);
        File.WriteAllText(file, "{\"from\": \"recorder\"}");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(5));
        editor.Templates.CheckDisk();   // the folder watcher calls this a moment after a change
        Pump();
        Assert.Equal("{\"from\": \"recorder\"}", form.TemplateText);
        Assert.Contains("changed on disk and was reloaded", editor.StatusMessage);
        Assert.False(editor.HasUnsavedChanges);

        form.TemplateText = "{\"mine\": 1}";
        File.WriteAllText(file, "{\"theirs\": 1}");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(10));
        editor.Templates.CheckDisk();
        Pump();
        Assert.True(editor.TemplateConflictVisible);
        Assert.Contains("login.json changed on disk", editor.TemplateConflictText);
        Assert.True(editor.SaveAll());
        Assert.Equal("{\"theirs\": 1}", File.ReadAllText(file));   // not overwritten while undecided
        editor.KeepMyTemplatesCommand.Execute(null);
        Assert.False(editor.TemplateConflictVisible);
        Assert.True(editor.SaveAll());
        Assert.Equal("{\"mine\": 1}", File.ReadAllText(file));

        form.TemplateText = "{\"mine\": 2}";
        File.WriteAllText(file, "{\"theirs\": 2}");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(20));
        editor.Templates.CheckDisk();
        editor.ReloadTheirTemplatesCommand.Execute(null);
        Pump();
        Assert.Equal("{\"theirs\": 2}", form.TemplateText);
        Assert.False(editor.HasUnsavedChanges);
        await Task.CompletedTask;
        window.Close();
    }

    [AvaloniaFact]
    public void The_watcher_notices_a_file_written_by_another_program()
    {
        using var dir = new TempDir();
        var (editor, form, file) = WithTemplate(dir, out var window);
        File.WriteAllText(file, "{\"watched\": 1}");
        var until = DateTime.UtcNow.AddSeconds(5);
        while (form.TemplateText != "{\"watched\": 1}" && DateTime.UtcNow < until) { Thread.Sleep(50); Pump(); }
        Assert.Equal("{\"watched\": 1}", form.TemplateText);
        window.Close();
    }

    [AvaloniaFact]
    public void A_run_with_unsaved_edits_offers_Save_and_run()
    {
        using var dir = new TempDir();
        var (editor, form, _) = WithTemplate(dir, out var window);
        var started = 0;
        editor.RunHandler = _ => { started++; return Task.FromResult<string?>(null); };
        form.TemplateText = "{\"id\": 9}";
        editor.RunTestcaseCommand.Execute(null);
        Pump();
        Assert.Equal(0, started);
        Assert.True(editor.SaveAndRunVisible);
        Assert.Contains("Save your changes first", editor.StatusMessage);
        editor.SaveAndRunCommand.Execute(null);
        Pump();
        Assert.Equal(1, started);
        Assert.False(editor.HasUnsavedChanges);
        window.Close();
    }

    [AvaloniaFact]
    public void Unsaved_templates_go_to_the_recovery_store_and_come_back_beside_the_file()
    {
        using var dir = new TempDir();
        RecoveryStore.Folder = Path.Combine(dir.Path, "Recovery");
        var (editor, form, file) = WithTemplate(dir, out var window);
        form.TemplateText = "{\"crash\": 1}";
        Assert.True(editor.SaveRecoveryNow());
        var recovered = RecoveryStore.RecoverTemplates(editor.WorkbookPath, editor.TemplatesFolder);
        var name = Assert.Single(recovered);
        Assert.StartsWith("login (recovered ", name);
        Assert.Equal("{\"crash\": 1}", File.ReadAllText(Path.Combine(editor.TemplatesFolder, name)));
        Assert.Equal("{\"id\": 1}", File.ReadAllText(file));
        window.Close();
    }

    [AvaloniaFact]
    public void The_template_window_shares_the_edit_with_the_step_form_and_its_Save_is_the_one_Save()
    {
        using var dir = new TempDir();
        var (editor, form, file) = WithTemplate(dir, out var window);
        var templateWindow = new LoadTestingTool.UI.TemplateEditorWindow(editor.TemplatesFolder, "login.json", "HTTP", _ => { }, "inst", "tc", "step", null, editor.Templates, editor.SaveAll);
        templateWindow.Show();
        var content = (AvaloniaEdit.TextEditor)typeof(LoadTestingTool.UI.TemplateEditorWindow).GetField("_content", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(templateWindow)!;
        Assert.Equal("{\"id\": 1}", content.Text);
        content.Text = "{\"from\": \"window\"}";
        Pump();
        Assert.Equal("{\"from\": \"window\"}", form.TemplateText);   // the step form shows it at once
        Assert.True(editor.HasUnsavedTemplates);
        editor.FocusedStep!.Write("description", "and a cell");
        var save = templateWindow.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Save (Ctrl+S)");
        save.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump();
        Assert.Equal("{\"from\": \"window\"}", File.ReadAllText(file));
        Assert.False(editor.HasUnsavedChanges);   // the workbook was saved too
        templateWindow.Close();
        window.Close();
    }
}
