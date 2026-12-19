using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LoadTestingTool.Execution;
using LoadTestingTool.Execution.Desktop;

namespace LoadTestingTool.UI;

/// <summary>
/// "Pictures…": the smart pictures of a workbook (ExpectImage, Baselines folder). Shows a picture with the parts left out of the comparison
/// (blue: from the page, orange: learned, grey: added by hand) and the values checked as text instead.
/// Drag on the picture to leave out another part, click a part and Remove part to take it back in, remove a value check, learn again or take the picture again.
/// </summary>
public sealed class PicturePartsWindow : Window
{
    private readonly string _folder;
    private readonly ListBox _list = new() { Tag = "pictures-list", MinWidth = 200 };
    private readonly Canvas _canvas = new() { Tag = "pictures-canvas", Background = Brushes.Transparent };
    private readonly Image _image = new() { Stretch = Stretch.None };
    private readonly StackPanel _checks = new() { Spacing = 4, Tag = "pictures-checks" };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, Opacity = .85, Tag = "pictures-message" };
    private readonly TextBlock _heading = new() { FontWeight = FontWeight.SemiBold, Tag = "pictures-heading" };
    private readonly Button _remove = new() { Content = "Remove part", Tag = "pictures-remove", IsEnabled = false };
    private string? _path;
    private PngImage? _picture;
    private ImageReference? _info;
    private int _selected = -1;
    private Point? _dragFrom;
    private Rectangle? _dragBox;

    public PicturePartsWindow(string baselinesFolder)
    {
        _folder = baselinesFolder;
        Title = "Smart pictures"; Width = 1100; Height = 760;
        _list.SelectionChanged += (_, _) => { if (_list.SelectedItem is ListBoxItem { Tag: string path }) Open(path); };
        _canvas.PointerPressed += (_, e) => PointerDown(e.GetPosition(_canvas));
        _canvas.PointerMoved += (_, e) => { if (_dragFrom is not null) PointerMove(e.GetPosition(_canvas)); };
        _canvas.PointerReleased += (_, e) => PointerUp(e.GetPosition(_canvas));
        _remove.Click += (_, _) => RemoveSelected();
        var save = new Button { Content = "Save", Tag = "pictures-save" }; save.Click += (_, _) => Save();
        var learn = new Button { Content = "Learn again on the next run", Tag = "pictures-learn" }; learn.Click += (_, _) => { if (_info is null) return; _info.LearnLeft = Math.Max(1, _info.LearnLeft); _message.Text = "The next run learns what changes by itself (press Save)."; };
        var again = new Button { Content = "Take the picture again", Tag = "pictures-forget" }; again.Click += (_, _) => Forget();
        ToolTip.SetTip(again, "Deletes the picture and what was learned; the next run takes it again.");
        var image = new Grid { Children = { _image, _canvas }, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        var legend = new TextBlock { Text = "Blue: left out, from the page (fields, row values, texts with digits). Orange: learned. Grey: added by hand. Drag on the picture to leave out another part; click a part to select it.", TextWrapping = TextWrapping.Wrap, Opacity = .8, FontSize = 12 };
        var right = new DockPanel { Margin = new Thickness(10, 0, 0, 0) };
        var top = new StackPanel { Spacing = 6, Children = { _heading, legend, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _remove, learn, again, save } } } };
        DockPanel.SetDock(top, Dock.Top); right.Children.Add(top);
        var bottom = new StackPanel { Spacing = 6, Margin = new Thickness(0, 8, 0, 0), Children = { new TextBlock { Text = "Values checked as text instead", FontWeight = FontWeight.SemiBold }, new ScrollViewer { MaxHeight = 180, Content = _checks }, _message } };
        DockPanel.SetDock(bottom, Dock.Bottom); right.Children.Add(bottom);
        right.Children.Add(new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Margin = new Thickness(0, 8, 0, 0), Content = new Border { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Child = image } });
        var root = new DockPanel { Margin = new Thickness(12) };
        var left = new DockPanel { Children = { new TextBlock { Text = "Pictures (Baselines)", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 6) } } };
        DockPanel.SetDock(left.Children[0], Dock.Top); left.Children.Add(_list);
        DockPanel.SetDock(left, Dock.Left); root.Children.Add(left);
        root.Children.Add(right);
        Content = root;
        Fill();
    }

    /// <summary>The picture shown now (for tests).</summary>
    internal ImageReference? Info => _info;

    private void Fill()
    {
        _list.Items.Clear();
        foreach (var path in ImageReferenceStore.List(_folder))
            _list.Items.Add(new ListBoxItem { Content = System.IO.Path.GetFileNameWithoutExtension(path), Tag = path });
        if (_list.Items.Count == 0)
        {
            _heading.Text = "No smart pictures yet.";
            _message.Text = $"A Browser step with ExpectImage (or the picker's \"Find it anywhere\") saves its picture in {_folder} on its first run.";
        }
        else _list.SelectedIndex = 0;
    }

    internal void Open(string path)
    {
        try { (_picture, _info) = ImageReferenceStore.Load(path); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException) { _message.Text = "Could not read it: " + ex.Message; return; }
        _path = path; _selected = -1; _remove.IsEnabled = false;
        using (var stream = File.OpenRead(path)) _image.Source = new Bitmap(stream);
        _canvas.Width = _picture.Width; _canvas.Height = _picture.Height;
        _heading.Text = $"{System.IO.Path.GetFileNameWithoutExtension(path)}: {_picture.Width}×{_picture.Height}, {_info.Masks.Count} part(s) left out" + (_info.LearnLeft > 0 ? $", learns on the next {_info.LearnLeft} run(s)" : string.Empty);
        _message.Text = string.Empty;
        Draw(); ShowChecks();
    }

    private void Draw()
    {
        _canvas.Children.Clear();
        if (_info is null) return;
        for (var i = 0; i < _info.Masks.Count; i++)
        {
            var m = _info.Masks[i];
            var colour = m.Why == "learned" ? Color.FromRgb(255, 152, 0) : m.Why is "left out" or "by hand" ? Color.FromRgb(120, 120, 120) : Color.FromRgb(33, 150, 243);
            var box = new Rectangle
            {
                Width = Math.Max(1, m.W), Height = Math.Max(1, m.H), Tag = "pictures-part-" + i,
                Fill = new SolidColorBrush(colour, .35), Stroke = new SolidColorBrush(i == _selected ? Colors.Red : colour), StrokeThickness = i == _selected ? 3 : 1,
            };
            ToolTip.SetTip(box, $"{(m.Why.Length > 0 ? m.Why : "left out")}: {m.X},{m.Y} {m.W}×{m.H}");
            Canvas.SetLeft(box, m.X); Canvas.SetTop(box, m.Y);
            _canvas.Children.Add(box);
        }
    }

    private void ShowChecks()
    {
        _checks.Children.Clear();
        if (_info is null) return;
        var shown = _info.Checks.Where(c => c.Kind is "column" or "shape").ToList();
        if (shown.Count == 0) _checks.Children.Add(new TextBlock { Text = "None.", Opacity = .7 });
        foreach (var check in shown)
        {
            var what = check.Kind == "column" ? $"is the row's column {check.Expect}" : $"looks like \"{check.Expect}\" (other digits are fine)";
            var remove = new Button { Content = "Remove", Tag = "pictures-check-remove", Padding = new Thickness(8, 1) };
            remove.Click += (_, _) => { _info.Checks.Remove(check); ShowChecks(); _message.Text = "Value check removed (press Save)."; };
            var row = new DockPanel { Children = { remove, new TextBlock { Text = $"{check.Css}{(check.Frame.Length > 0 ? " (frame " + check.Frame + ")" : string.Empty)} {what}", VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 0, 0, 0) } } };
            DockPanel.SetDock(remove, Dock.Left);
            _checks.Children.Add(row);
        }
    }

    private void PointerDown(Point at)
    {
        if (_info is null) return;
        _dragFrom = at;
        _dragBox = new Rectangle { Stroke = Brushes.Red, StrokeThickness = 1, StrokeDashArray = [4, 2], Fill = new SolidColorBrush(Colors.Gray, .3) };
        Canvas.SetLeft(_dragBox, at.X); Canvas.SetTop(_dragBox, at.Y);
        _canvas.Children.Add(_dragBox);
    }

    private void PointerMove(Point at)
    {
        if (_dragFrom is not { } from || _dragBox is null) return;
        Canvas.SetLeft(_dragBox, Math.Min(from.X, at.X)); Canvas.SetTop(_dragBox, Math.Min(from.Y, at.Y));
        _dragBox.Width = Math.Abs(at.X - from.X); _dragBox.Height = Math.Abs(at.Y - from.Y);
    }

    private void PointerUp(Point at)
    {
        if (_dragFrom is not { } from) return;
        _dragFrom = null;
        if (_dragBox is not null) { _canvas.Children.Remove(_dragBox); _dragBox = null; }
        if (Math.Abs(at.X - from.X) >= 4 && Math.Abs(at.Y - from.Y) >= 4) AddPart(new Rect(from, at).Normalize());
        else Select(at);
    }

    /// <summary>Leaves another part out (in the picture's pixels).</summary>
    internal void AddPart(Rect rect)
    {
        if (_info is null || _picture is null) return;
        int x = Math.Clamp((int)Math.Floor(rect.X), 0, _picture.Width - 1), y = Math.Clamp((int)Math.Floor(rect.Y), 0, _picture.Height - 1);
        int w = Math.Clamp((int)Math.Ceiling(rect.Width), 1, _picture.Width - x), h = Math.Clamp((int)Math.Ceiling(rect.Height), 1, _picture.Height - y);
        _info.Masks.Add(new ImageBox(x, y, w, h, "by hand"));
        _selected = _info.Masks.Count - 1; _remove.IsEnabled = true;
        _message.Text = $"Part {x},{y} {w}×{h} left out (press Save).";
        Draw();
    }

    /// <summary>Selects the smallest part under a point (the last one drawn when they are the same size).</summary>
    internal void Select(Point at)
    {
        if (_info is null) return;
        _selected = _info.Masks.Select((m, i) => (m, i)).Where(p => at.X >= p.m.X && at.Y >= p.m.Y && at.X <= p.m.X + p.m.W && at.Y <= p.m.Y + p.m.H)
            .OrderBy(p => p.m.W * p.m.H).ThenByDescending(p => p.i).Select(p => p.i).DefaultIfEmpty(-1).First();
        _remove.IsEnabled = _selected >= 0;
        Draw();
    }

    internal void RemoveSelected()
    {
        if (_info is null || _selected < 0 || _selected >= _info.Masks.Count) return;
        var m = _info.Masks[_selected];
        _info.Masks.RemoveAt(_selected);
        _selected = -1; _remove.IsEnabled = false;
        _message.Text = $"Part {m.X},{m.Y} {m.W}×{m.H} is compared again (press Save).";
        Draw();
    }

    internal void Save()
    {
        if (_path is null || _picture is null || _info is null) return;
        try
        {
            ImageReferenceStore.Save(_path, _picture, _info);
            _message.Text = $"Saved: {_info.Masks.Count} part(s) left out, {_info.Checks.Count(c => c.Kind is "column" or "shape")} value check(s).";
            _heading.Text = $"{System.IO.Path.GetFileNameWithoutExtension(_path)}: {_picture.Width}×{_picture.Height}, {_info.Masks.Count} part(s) left out" + (_info.LearnLeft > 0 ? $", learns on the next {_info.LearnLeft} run(s)" : string.Empty);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _message.Text = "Could not save: " + ex.Message; }
    }

    private void Forget()
    {
        if (_path is null) return;
        try { ImageReferenceStore.Forget(_path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _message.Text = "Could not delete it: " + ex.Message; return; }
        var name = System.IO.Path.GetFileNameWithoutExtension(_path);
        _path = null; _picture = null; _info = null; _image.Source = null; _canvas.Children.Clear(); _checks.Children.Clear();
        Fill();
        _message.Text = $"'{name}' deleted: the next run takes the picture again.";
    }
}
