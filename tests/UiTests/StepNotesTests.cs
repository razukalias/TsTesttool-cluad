using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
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
