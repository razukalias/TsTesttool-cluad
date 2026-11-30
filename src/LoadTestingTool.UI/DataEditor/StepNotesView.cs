using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>
/// The Notes tab of a step: any number of notes (title, text with colours and size, kind, done) and the files or images attached to each. Everything is kept
/// beside the workbook (see <see cref="StepNotesStore"/>) and saved as you type.
/// </summary>
public sealed class StepNotesView : UserControl
{
    private readonly StepRowViewModel _step;
    private readonly StepNotesStore _store;
    private readonly StackPanel _list = new() { Spacing = 10 };
    private readonly TextBlock _count = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer _saveSoon = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private static readonly IBrush Card = Palette.Brush("#13233A");
    private static readonly IBrush Line = Palette.Brush("#22364F");
    private static readonly IBrush Muted = Palette.Brush("#8EA4BC");
    private static readonly IBrush Text = Palette.Brush("#E3EDF9");

    private string StepName => _step.CurrentName;

    public StepNotesView(StepRowViewModel step, StepNotesStore store)
    {
        _step = step; _store = store;
        _count.Foreground = Muted;
        var add = new Button { Content = "＋ New note", Tag = "note-new", MinHeight = 30 };
        add.Click += (_, _) => { _store.Add(StepName); Rebuild(); };
        ToolTip.SetTip(add, "Add a note to this step. Notes are kept beside the workbook, in the StepNotes folder.");
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new TextBlock { Text = "NOTES", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center }, add, _count } };
        var hint = new TextBlock { Text = "Write what you know about this step — a bug, a reason, a to do — and attach files or screenshots. A step with notes shows 📝 in the tree.", FontSize = 12, Foreground = Muted, TextWrapping = TextWrapping.Wrap };
        Content = new ScrollViewer { Content = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 8, 0), Children = { head, hint, _list } } };
        _saveSoon.Tick += (_, _) => { _saveSoon.Stop(); _store.Save(); };
        DetachedFromVisualTree += (_, _) => { if (_saveSoon.IsEnabled) { _saveSoon.Stop(); _store.Save(); } };
        Rebuild();
    }

    /// <summary>Notes written since the last pause are saved at once (used when leaving the tab).</summary>
    public void Flush() { if (_saveSoon.IsEnabled) { _saveSoon.Stop(); _store.Save(); } }

    /// <summary>Reads the notes again (the tab was opened).</summary>
    public void Refresh() => Rebuild();

    private void Changed() { _saveSoon.Stop(); _saveSoon.Start(); }

    private void Rebuild()
    {
        _list.Children.Clear();
        var notes = _store.Notes(StepName);
        _count.Text = notes.Count == 0 ? "no notes yet" : $"{notes.Count} note{(notes.Count == 1 ? "" : "s")}, {notes.Count(n => !n.Done)} open";
        foreach (var note in notes.ToList()) _list.Children.Add(CardOf(note));
    }

    private static IBrush KindBrush(string kind) => Palette.Brush(kind switch { "Bug" => "#E5484D", "To do" => "#F6A623", "Question" => "#8EA4BC", _ => "#4C9AFF" });

    private Control CardOf(StepNote note)
    {
        var kind = new ComboBox { ItemsSource = StepNote.Kinds, SelectedItem = StepNote.Kinds.Contains(note.Kind) ? note.Kind : "Info", MinWidth = 110, MinHeight = 30, Tag = "note-kind" };
        var done = new CheckBox { Content = "Done", IsChecked = note.Done, Tag = "note-done", VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBox { Text = note.Title, Watermark = "Title", MinHeight = 30, Tag = "note-title", HorizontalAlignment = HorizontalAlignment.Stretch };
        var delete = new Button { Content = "Delete", Classes = { "danger" }, MinHeight = 30, Tag = "note-delete" };
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
        kind.Margin = new Thickness(0, 0, 8, 0); title.Margin = new Thickness(0, 0, 8, 0); done.Margin = new Thickness(0, 0, 8, 0);
        top.Children.Add(kind); Grid.SetColumn(title, 1); top.Children.Add(title); Grid.SetColumn(done, 2); top.Children.Add(done); Grid.SetColumn(delete, 3); top.Children.Add(delete);

        var body = new TextBox { Text = note.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90, Tag = "note-text", Watermark = "Write the note here. Select a part and use the colours and A+ / A− above." };
        var preview = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, Tag = "note-preview" };
        var previewBox = new Border { Padding = new Thickness(8, 6), BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Child = preview };
        void Paint()
        {
            preview.Inlines!.Clear();
            foreach (var run in NoteText.Inlines(note.Text, 13, Text)) preview.Inlines.Add(run);
            previewBox.IsVisible = note.Text.Length > 0;
        }

        void Apply(string open, string close)
        {
            var (text, start, end) = NoteText.Wrap(body.Text ?? string.Empty, body.SelectionStart, body.SelectionEnd, open, close);
            body.Text = text; body.SelectionStart = start; body.SelectionEnd = end; body.Focus();
        }
        var tools = new WrapPanel();
        foreach (var (name, color) in NoteText.Colors)
        {
            var swatch = new Button { Content = "A", FontWeight = FontWeight.Bold, Foreground = Palette.Fixed(color), MinHeight = 26, MinWidth = 30, Padding = new Thickness(6, 0), Margin = new Thickness(0, 0, 4, 4), Tag = "note-color-" + name.ToLowerInvariant() };
            ToolTip.SetTip(swatch, $"Colour the selected text {name.ToLowerInvariant()}");
            swatch.Click += (_, _) => Apply($"[c={color}]", "[/c]");
            tools.Children.Add(swatch);
        }
        var bigger = new Button { Content = "A+", MinHeight = 26, Padding = new Thickness(8, 0), Margin = new Thickness(0, 0, 4, 4), Tag = "note-bigger" };
        var smaller = new Button { Content = "A−", MinHeight = 26, Padding = new Thickness(8, 0), Margin = new Thickness(0, 0, 4, 4), Tag = "note-smaller" };
        var plain = new Button { Content = "Clear format", MinHeight = 26, Padding = new Thickness(8, 0), Margin = new Thickness(0, 0, 4, 4), Tag = "note-plain" };
        ToolTip.SetTip(bigger, "Make the selected text larger (press again for larger still)"); ToolTip.SetTip(smaller, "Make the selected text smaller");
        ToolTip.SetTip(plain, "Remove the colours and sizes from the selected text (everything when nothing is selected)");
        bigger.Click += (_, _) => Apply("[big]", "[/big]"); smaller.Click += (_, _) => Apply("[small]", "[/small]");
        plain.Click += (_, _) => { body.Text = NoteText.Clear(body.Text ?? string.Empty, body.SelectionStart, body.SelectionEnd); };
        tools.Children.Add(bigger); tools.Children.Add(smaller); tools.Children.Add(plain);

        var files = new StackPanel { Spacing = 4 };
        void PaintFiles()
        {
            files.Children.Clear();
            foreach (var file in note.Files.ToList()) files.Children.Add(FileRow(note, file, PaintFiles));
        }
        var attach = new Button { Content = "Add file or image…", MinHeight = 28, Tag = "note-attach" };
        attach.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } provider) return;
            var picked = await provider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Attach files to the note", AllowMultiple = true });
            foreach (var item in picked) if (item.TryGetLocalPath() is { } path) _store.Attach(note, path);
            PaintFiles();
        };
        PaintFiles();

        var created = new TextBlock { Text = $"Written {note.Created:yyyy-MM-dd HH:mm} by {note.Author}", FontSize = 11, Foreground = Muted };
        var panel = new StackPanel { Spacing = 6, Children = { top, tools, body, previewBox, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { attach } }, files, created } };
        var card = new Border { Background = Card, BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10), Child = panel };
        card.BorderBrush = KindBrush(note.Kind);

        void Dim() => card.Opacity = note.Done ? 0.6 : 1;
        kind.SelectionChanged += (_, _) => { if (kind.SelectedItem is string k) { note.Kind = k; card.BorderBrush = KindBrush(k); Changed(); } };
        done.IsCheckedChanged += (_, _) => { note.Done = done.IsChecked == true; Dim(); Changed(); _count.Text = Count(); };
        title.TextChanged += (_, _) => { note.Title = title.Text ?? string.Empty; Changed(); };
        body.TextChanged += (_, _) => { note.Text = body.Text ?? string.Empty; Paint(); Changed(); };
        delete.Click += (_, _) => { _store.Remove(StepName, note); Rebuild(); };
        Paint(); Dim();
        return card;
    }

    private string Count() { var notes = _store.Notes(StepName); return $"{notes.Count} note{(notes.Count == 1 ? "" : "s")}, {notes.Count(n => !n.Done)} open"; }

    private Control FileRow(StepNote note, string file, Action repaint)
    {
        var path = _store.PathOf(note, file);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
        if (StepNotesStore.IsImage(file) && File.Exists(path))
        {
            try
            {
                using var stream = File.OpenRead(path);
                var image = new Image { Source = new Bitmap(stream), Height = 64, MaxWidth = 120, Stretch = Stretch.Uniform, Tag = "note-image" };
                row.Children.Add(image);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException) { }
        }
        var name = new TextBlock { Text = file, VerticalAlignment = VerticalAlignment.Center, Foreground = Text, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 0) };
        Grid.SetColumn(name, 1); row.Children.Add(name);
        var open = new Button { Content = "Open", MinHeight = 26, Margin = new Thickness(0, 0, 6, 0), Tag = "note-open:" + file };
        var remove = new Button { Content = "Remove", MinHeight = 26, Tag = "note-remove:" + file };
        open.Click += (_, _) => OpenFile(path);
        remove.Click += (_, _) => { _store.Detach(note, file); repaint(); };
        ToolTip.SetTip(open, "Open the file with the program Windows uses for it"); ToolTip.SetTip(remove, "Remove the file from the note (its copy in StepNotes is deleted)");
        Grid.SetColumn(open, 2); row.Children.Add(open); Grid.SetColumn(remove, 3); row.Children.Add(remove);
        return row;
    }

    /// <summary>Opens a file with its default program; a file that is gone or has no program is reported in the status line of the editor.</summary>
    internal Action<string>? OpenHandler { get; set; }

    private void OpenFile(string path)
    {
        if (OpenHandler is { } handler) { handler(path); return; }
        try { if (File.Exists(path)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); else _step.Editor?.ShowProblem($"The file is gone: {path}"); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { _step.Editor?.ShowProblem($"Could not open the file: {ex.Message}"); }
    }
}
