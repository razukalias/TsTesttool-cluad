using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using LoadTestingTool.Execution.Desktop;

namespace LoadTestingTool.UI;

/// <summary>A see-through window over the whole screen: the field under the pointer is framed, a left click picks it (the program gets no click), A shows every field, Esc cancels.</summary>
public sealed class DesktopPickOverlay : Window
{
    private readonly IReadOnlyList<DesktopField> _fields;
    private readonly Canvas _canvas = new() { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
    private readonly Border _frame = new() { BorderBrush = Brushes.OrangeRed, BorderThickness = new Thickness(2), Background = new SolidColorBrush(Color.FromArgb(40, 255, 69, 0)), IsHitTestVisible = false, IsVisible = false };
    private readonly Border _hint = new() { Background = new SolidColorBrush(Color.FromArgb(220, 30, 30, 30)), Padding = new Thickness(8, 4), CornerRadius = new CornerRadius(4), IsHitTestVisible = false };
    private readonly TextBlock _hintText = new() { Foreground = Brushes.White, FontSize = 13 };
    private readonly PixelRect _area;
    private bool _all;
    private DesktopField? _current;

    /// <summary>The field that was clicked (null when cancelled).</summary>
    public event Action<DesktopField?>? Done;

    public DesktopPickOverlay(IReadOnlyList<DesktopField> fields, PixelRect area)
    {
        _fields = fields; _area = area;
        SystemDecorations = SystemDecorations.None;
        Topmost = true; ShowInTaskbar = false; CanResize = false;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        Position = area.Position;
        Cursor = new Cursor(StandardCursorType.Cross);
        _hint.Child = _hintText;
        _canvas.Children.Add(_frame); _canvas.Children.Add(_hint);
        Content = _canvas;
        Opened += (_, _) => { Width = area.Width / RenderScaling; Height = area.Height / RenderScaling; Position = area.Position; Activate(); Focus(); Refresh(); };
        PointerMoved += (_, e) => Hover(e.GetPosition(this));
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { Finish(null); return; }
            var field = Best(e.GetPosition(this));
            e.Handled = true;
            Finish(field);
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Finish(null);
            else if (e.Key == Key.A) { _all = !_all; Refresh(); }
        };
    }

    private DesktopField? Best(Point p) { var s = this.PointToScreen(p); return DesktopField.Best(_fields, s.X, s.Y); }

    private void Hover(Point p) { _current = Best(p); Refresh(p); }

    private void Place(Control control, DesktopField f)
    {
        Canvas.SetLeft(control, (f.X - _area.X) / RenderScaling); Canvas.SetTop(control, (f.Y - _area.Y) / RenderScaling);
        control.Width = Math.Max(1, f.Width / RenderScaling); control.Height = Math.Max(1, f.Height / RenderScaling);
    }

    private readonly List<Control> _outlines = [];

    private void Refresh(Point? pointer = null)
    {
        foreach (var o in _outlines) _canvas.Children.Remove(o);
        _outlines.Clear();
        if (_all)
            foreach (var f in _fields.Where(f => f.Width > 2 && f.Height > 2))
            {
                var box = new Border { BorderBrush = new SolidColorBrush(Color.FromArgb(150, 80, 160, 255)), BorderThickness = new Thickness(1), IsHitTestVisible = false };
                Place(box, f); _canvas.Children.Insert(0, box); _outlines.Add(box);
            }
        _frame.IsVisible = _current is not null;
        if (_current is not null) Place(_frame, _current);
        _hintText.Text = _current is null ? "Click a field to pick it  ·  A = show all fields  ·  Esc = cancel" : $"Click to pick this field  ·  A = show all  ·  Esc = cancel   ({_fields.Count} fields)";
        Canvas.SetLeft(_hint, 20); Canvas.SetTop(_hint, 20);
    }

    private bool _finished;
    internal void Finish(DesktopField? field)
    {
        if (_finished) return;
        _finished = true;
        Close();
        Done?.Invoke(field);
    }
}
