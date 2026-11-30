using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LoadTestingTool.UI;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

public class StepNotesStoreTests
{
    [Fact]
    public void Notes_are_kept_beside_the_workbook_and_read_back()
    {
        using var dir = new TempDir();
        var workbook = Path.Combine(dir.Path, "data.xlsx");
        var store = new StepNotesStore(workbook);
        Assert.False(store.HasNotes("Login"));
        var note = store.Add("Login", "Bug");
        note.Title = "Token too short"; note.Text = "see [c=#E5484D]log[/c]"; note.Done = true;
        var source = Path.Combine(dir.Path, "shot.png"); File.WriteAllBytes(source, [1, 2, 3]);
        Assert.Equal("shot.png", store.Attach(note, source));
        Assert.Equal("shot (2).png", store.Attach(note, source));   // a name already there gets a number
        store.Save();

        var again = new StepNotesStore(workbook);
        var read = Assert.Single(again.Notes("LOGIN"));              // the step name is not case sensitive
        Assert.Equal(("Token too short", "Bug", true), (read.Title, read.Kind, read.Done));
        Assert.Equal(["shot.png", "shot (2).png"], read.Files);
        Assert.True(File.Exists(again.PathOf(read, "shot.png")));
        Assert.StartsWith(Path.Combine(dir.Path, StepNotesStore.FolderName), again.FilesOf(read));
    }

    [Fact]
    public void Notes_follow_a_renamed_step_and_deleting_a_note_deletes_its_files()
    {
        using var dir = new TempDir();
        var workbook = Path.Combine(dir.Path, "data.xlsx");
        var store = new StepNotesStore(workbook);
        var note = store.Add("Login");
        var source = Path.Combine(dir.Path, "a.txt"); File.WriteAllText(source, "x");
        store.Attach(note, source);
        store.Rename("Login", "SignIn");
        Assert.False(store.HasNotes("Login")); Assert.True(store.HasNotes("SignIn"));
        var folder = store.FilesOf(note);
        Assert.True(Directory.Exists(folder));
        store.Remove("SignIn", note);
        Assert.False(store.HasNotes("SignIn")); Assert.False(Directory.Exists(folder));
        Assert.False(File.Exists(Path.Combine(dir.Path, StepNotesStore.FolderName, "notes.json")));   // nothing left: no file left
    }

    [Fact]
    public void A_broken_notes_file_is_treated_as_empty()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(Path.Combine(dir.Path, StepNotesStore.FolderName));
        File.WriteAllText(Path.Combine(dir.Path, StepNotesStore.FolderName, "notes.json"), "{ nope");
        Assert.False(new StepNotesStore(Path.Combine(dir.Path, "data.xlsx")).HasNotes("Login"));
    }

    [AvaloniaFact]
    public void Marks_wrap_the_selection_and_show_as_coloured_and_sized_runs()
    {
        var (text, start, end) = NoteText.Wrap("a bug here", 2, 5, "[c=#E5484D]", "[/c]");
        Assert.Equal("a [c=#E5484D]bug[/c] here", text);
        Assert.Equal("bug", text[start..end]);
        var runs = NoteText.Inlines("x [big]B[small]s[/small][/big] [c=#3FB950]g[/c] [/c] [c]plain", 13, Avalonia.Media.Brushes.White).Cast<Run>().ToList();
        Assert.Equal("x B" + "s" + " g [/c] [c]plain", string.Concat(runs.Select(r => r.Text)));   // stray marks stay as text
        Assert.Equal(15, runs.Single(r => r.Text == "B").FontSize);                                   // big = +2
        Assert.Equal(13, runs.Single(r => r.Text == "s").FontSize);                                   // big then small
        Assert.Equal("#FF3FB950", ((Avalonia.Media.ISolidColorBrush)runs.Single(r => r.Text == "g").Foreground!).Color.ToString().ToUpperInvariant());
        Assert.Equal("a bug", NoteText.Clear("a [c=#E5484D]bug[/c]", 0, 0));
        Assert.Equal("[big]a[/big] b", NoteText.Clear("[big]a[/big] [c=#E5484D]b[/c]", 13, 29));
    }
}

public class StepNotesUiTests
{
    private static (DataEditorWindow Window, EditorShellViewModel Shell) Open(TempDir dir)
    {
        var window = DataEditorWindow.Open(Samples.CreateLarge(dir, rows: 3), null);
        window.Width = 1300; window.Height = 900; window.Show();
        var shell = window.Shell;
        shell.Current!.ShowSteps = true;
        shell.SelectedNode = shell.Instances[0].Testcases[0].StepNodes[0];
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return (window, shell);
    }

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [AvaloniaFact]
    public void A_step_has_a_notes_tab_and_a_step_with_notes_shows_the_mark_in_the_tree()
    {
        using var dir = new TempDir();
        var (window, shell) = Open(dir);
        var editor = shell.Current!;
        var step = editor.FocusedStep!;
        var node = shell.Instances[0].Testcases[0].StepNodes[0];
        Assert.False(node.HasNotes);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), t => (string?)t.Tag == "note-mark" && t.IsEffectivelyVisible);

        var tab = window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().First(b => (string?)b.Tag == "step-tab-notes");
        Click(tab);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var view = window.GetVisualDescendants().OfType<StepNotesView>().First();
        Assert.True(view.IsEffectivelyVisible);
        Click(view.GetVisualDescendants().OfType<Button>().First(b => (string?)b.Tag == "note-new"));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.True(node.HasNotes);                                        // the mark follows the first note at once
        Assert.True(editor.Notes.HasNotes(step.CurrentName));
        var body = view.GetVisualDescendants().OfType<TextBox>().First(t => (string?)t.Tag == "note-text");
        body.Text = "hello bug"; Avalonia.Threading.Dispatcher.UIThread.RunJobs(); body.SelectionStart = 6; body.SelectionEnd = 9;
        Click(view.GetVisualDescendants().OfType<Button>().First(b => (string?)b.Tag == "note-color-red"));
        Assert.Equal("hello [c=#E5484D]bug[/c]", body.Text);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        view.Flush();
        Assert.Equal("hello [c=#E5484D]bug[/c]", new StepNotesStore(editor.WorkbookPath).Notes(step.CurrentName).Single().Text);
        var preview = view.GetVisualDescendants().OfType<SelectableTextBlock>().First(t => (string?)t.Tag == "note-preview");
        Assert.Equal("hello bug", string.Concat(preview.Inlines!.Cast<Run>().Select(r => r.Text)));

        Click(view.GetVisualDescendants().OfType<Button>().First(b => (string?)b.Tag == "note-delete"));
        Assert.False(node.HasNotes);                                       // the last note is gone: the mark is too
        window.Close();
    }

    [AvaloniaFact]
    public void An_attached_file_is_listed_and_opened_from_the_note()
    {
        using var dir = new TempDir();
        var (window, shell) = Open(dir);
        var editor = shell.Current!; var step = editor.FocusedStep!;
        var note = editor.Notes.Add(step.CurrentName, "Bug");
        var source = Path.Combine(dir.Path, "proof.txt"); File.WriteAllText(source, "x");
        editor.Notes.Attach(note, source);
        Click(window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().First(b => (string?)b.Tag == "step-tab-notes"));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var view = window.GetVisualDescendants().OfType<StepNotesView>().First();
        string? opened = null;
        view.OpenHandler = path => opened = path;
        Click(view.GetVisualDescendants().OfType<Button>().First(b => (string?)b.Tag == "note-open:proof.txt"));
        Assert.Equal(editor.Notes.PathOf(note, "proof.txt"), opened);
        Click(view.GetVisualDescendants().OfType<Button>().First(b => (string?)b.Tag == "note-remove:proof.txt"));
        Assert.Empty(note.Files); Assert.False(File.Exists(editor.Notes.PathOf(note, "proof.txt")));
        window.Close();
    }
}

public class IfWizardTests
{
    private static (DataEditorWindow Window, DataEditorViewModel Editor) Open(TempDir dir)
    {
        var window = DataEditorWindow.Open(Samples.CreateLarge(dir, rows: 3), null);
        window.Width = 1300; window.Height = 900; window.Show();
        window.Shell.Current!.ShowSteps = true;
        window.Shell.SelectedNode = window.Shell.Instances[0].Testcases[0].StepNodes[0];
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return (window, window.Shell.Current!);
    }

    [AvaloniaFact]
    public void The_wizard_writes_an_if_with_else_if_and_else_and_reads_one_back()
    {
        using var dir = new TempDir();
        var (window, editor) = Open(dir);
        var wizard = new IfWizardWindow(editor, null);
        wizard.Show();
        TextBox Box(string tag, int n = 0) => wizard.GetVisualDescendants().OfType<TextBox>().Where(t => (string?)t.Tag == tag).ElementAt(n);
        Box("if-condition").Text = "<From_request_kind_r> eq A";
        Box("if-value").Text = "first";
        wizard.GetVisualDescendants().OfType<Button>().First(b => (string?)b.Tag == "if-add").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Box("if-condition", 1).Text = "1 gt 0"; Box("if-value", 1).Text = "a;b";   // a ; in a value is quoted
        Box("if-else").Text = "last";
        Assert.Equal("<if(<From_request_kind_r> eq A; first; 1 gt 0; \"a;b\"; last)>", wizard.CurrentText);
        wizard.Close();

        var again = new IfWizardWindow(editor, wizard.CurrentText);
        again.Show();
        Assert.Equal(2, again.GetVisualDescendants().OfType<TextBox>().Count(t => (string?)t.Tag == "if-condition"));
        Assert.Equal(wizard.CurrentText, again.CurrentText);
        again.Close();
        window.Close();
    }

    [AvaloniaFact]
    public void The_plus_menu_offers_if_and_every_kind_of_variable()
    {
        using var dir = new TempDir();
        var (window, editor) = Open(dir);
        var roots = RecordMenu.Root(editor.MenuSources(), ifWizard: new RecordMenu.IfHook(_ => { }));
        Assert.Contains(roots, n => n.Title.StartsWith("If"));
        var variables = Assert.Single(roots, n => n.Title == "Variable").Children!();
        Assert.Equal("_env_", variables.First(n => n.Title.StartsWith("Environment")).Result!.Raw);
        Assert.Contains(variables, n => n.Title.StartsWith("Shared request values"));
        Assert.Contains(variables, n => n.Title.StartsWith("Request values of a step"));
        Assert.Contains(variables, n => n.Title == "Loop variables");
        var other = variables.First(n => n.Title.StartsWith("Secret")).Children!().Single(n => n.FromInput is not null);
        Assert.Equal("${API_TOKEN}", other.FromInput!("API_TOKEN")!.Raw);
        Assert.Equal(["i", "item", "index", "round"], variables.First(n => n.Title == "Loop variables").Children!().Select(n => n.Title).ToArray());
        window.Close();
    }

    [AvaloniaFact]
    public void Try_it_shows_the_value_a_sample_row_would_give()
    {
        using var dir = new TempDir();
        var (window, editor) = Open(dir);
        var wizard = new IfWizardWindow(editor, "<if(<From_response_Customer.tier_r> eq gold; HIGH; _env_ eq prod; <From_request_x_r>; LOW)>");
        wizard.Show();
        Assert.Equal(["<From_response_Customer.tier_r>", "<From_request_x_r>", "_env_"], wizard.SampleNames().Order().Reverse().Order(StringComparer.Ordinal).Reverse().OrderBy(n => n.StartsWith('<') ? 0 : 1).ThenBy(n => n == "<From_request_x_r>" ? 1 : 0).ToArray());
        Assert.Equal(3, wizard.GetVisualDescendants().OfType<TextBox>().Count(t => ((string?)t.Tag)?.StartsWith("if-sample:") == true));
        wizard.SetSample("<From_response_Customer.tier_r>", "gold");
        Assert.Equal("HIGH", wizard.TryIt());
        wizard.SetSample("<From_response_Customer.tier_r>", "silver");
        wizard.SetSample("_env_", "qa");
        Assert.Equal("LOW", wizard.TryIt());
        wizard.SetSample("_env_", "prod"); wizard.SetSample("<From_request_x_r>", "R7");
        Assert.Equal("R7", wizard.TryIt());                               // the chosen value's own references are filled in too
        Assert.StartsWith("→ R7", wizard.GetVisualDescendants().OfType<TextBlock>().First(t => (string?)t.Tag == "if-outcome").Text);
        wizard.Close();
        window.Close();
    }

    [AvaloniaFact]
    public void The_variable_menu_lists_the_secrets_the_workbook_already_uses_and_the_step_form_has_a_variable_button()
    {
        using var dir = new TempDir();
        var (window, editor) = Open(dir);
        var header = editor.Document.Request.Headers.First(h => h.Length > 0 && !h.Equals("testcase", StringComparison.OrdinalIgnoreCase));
        editor.Document.Request.Rows.First(r => !r.IsBlank).Set(header, "Bearer ${API_TOKEN} and ${REGION:-eu}");
        Assert.Equal(["API_TOKEN", "REGION"], editor.KnownSecrets());
        var variables = RecordMenu.Variables(editor.MenuSources());
        var secrets = variables.First(n => n.Title.StartsWith("Secret")).Children!();
        Assert.Equal(["API_TOKEN", "REGION", "Another name…"], secrets.Select(n => n.Title).ToArray());
        Assert.Equal("${REGION}", secrets[1].Result!.Raw);
        editor.FocusedStep!.Write("steptype", "HTTP");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var form = window.GetVisualDescendants().OfType<StepFormView>().Single();
        Assert.Contains(form.GetVisualDescendants().OfType<Button>(), b => (string?)b.Tag == "insert-variable");   // next to every ƒx
        window.Close();
    }
}
