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
    public event Action<DesktopField?, DesktopClick?, DesktopPickChoice?>? Done;

    /// <summary>True: a click shows the checks that fit the field right there and the chosen one is written; false: the click only picks the field.</summary>
    public bool OffersChecks { get; set; } = true;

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
        PointerMoved += (_, e) => { if (_menu is null) Hover(e.GetPosition(this)); };
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { Finish(null); return; }
            e.Handled = true;
            if (_menu is not null) return;   // the check list is open: only its buttons count
            var field = Best(e.GetPosition(this));
            if (field is null) return;
            if (OffersChecks) ShowChecks(field, e.GetPosition(this)); else Finish(field);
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

    private Control? _menu;

    /// <summary>Whether a check can be judged by a response column (the step is in a workbook), and the names the step's response sheet already has.</summary>
    public bool ResponseAvailable { get; set; }
    public IReadOnlyList<string> ResponsePaths { get; set; } = [];

    private void ShowChecks(DesktopField field, Point at)
    {
        DesktopClick? control = null;
        try { control = field.Describe(); } catch (Exception) { }
        if (control is null) { Finish(field); return; }
        if (DesktopRecorder.SelectorFor(control).Length == 0) { Finish(field, control); return; }
        var panel = new StackPanel { Spacing = 3, MinWidth = 300 };
        panel.Children.Add(new TextBlock { Text = $"{control.ControlType} “{(control.Name.Length > 0 ? control.Name : control.AutomationId)}”", Foreground = Brushes.White, FontWeight = FontWeight.SemiBold, MaxWidth = 420, TextTrimming = TextTrimming.CharacterEllipsis });
        var name = new TextBox { Text = DesktopPickChoices.DefaultName(control), Watermark = "name of the field", Tag = "pick-name" };
        var text = new TextBox { Text = control.Text, Watermark = "text to check", Tag = "pick-text" };
        var nameRow = new DockPanel();
        if (ResponsePaths.Count > 0)
        {
            var existing = new Button { Content = "▾", Tag = "pick-name-existing", Padding = new Thickness(6, 0) };
            existing.Click += (_, _) =>
            {
                var menu = new ContextMenu();
                foreach (var path in ResponsePaths) { var item = new MenuItem { Header = path }; var chosen = path; item.Click += (_, _) => name.Text = chosen; menu.Items.Add(item); }
                menu.Open(existing);
            };
            DockPanel.SetDock(existing, Dock.Right); nameRow.Children.Add(existing);
        }
        nameRow.Children.Add(name);
        panel.Children.Add(new TextBlock { Text = "Name (response column / picture)", Foreground = Brushes.Gray, FontSize = 11 });
        panel.Children.Add(nameRow);
        if (control.Text.Length > 0 || control.Checked is null) { panel.Children.Add(new TextBlock { Text = "Text to check", Foreground = Brushes.Gray, FontSize = 11 }); panel.Children.Add(text); }
        var choices = new StackPanel { Spacing = 3 };
        panel.Children.Add(choices);
        void Build()
        {
            choices.Children.Clear();
            var group = string.Empty;
            foreach (var (g, label, choice) in DesktopPickChoices.For(control, name.Text ?? string.Empty, text.Text, ResponseAvailable))
            {
                if (g != group) { group = g; choices.Children.Add(new TextBlock { Text = g, Foreground = Brushes.Gray, FontSize = 11, Margin = new Thickness(0, 4, 0, 0) }); }
                var picked = choice;
                var button = new Button { Content = label, Tag = "pick-check", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
                button.Click += (_, _) => Finish(field, control, picked);
                choices.Children.Add(button);
            }
            if (!ResponseAvailable) choices.Children.Add(new TextBlock { Text = "No response-column checks: open this recorder from the step's Record button in the data editor.", Foreground = Brushes.Gray, FontSize = 11, TextWrapping = TextWrapping.Wrap, MaxWidth = 300, Margin = new Thickness(0, 4, 0, 0) });
            var cancel = new Button { Content = "Cancel", Tag = "pick-cancel", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, Margin = new Thickness(0, 4, 0, 0) };
            cancel.Click += (_, _) => Finish(null);
            choices.Children.Add(cancel);
        }
        name.TextChanged += (_, _) => Build();
        text.TextChanged += (_, _) => Build();
        Build();
        var maxHeight = Math.Max(200, Math.Min(560, Bounds.Height - 24));
        var scroll = new ScrollViewer { Content = panel, MaxHeight = maxHeight, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Tag = "pick-scroll" };
        var box = new Border { Background = new SolidColorBrush(Color.FromArgb(240, 30, 30, 30)), Padding = new Thickness(8), CornerRadius = new CornerRadius(6), Child = scroll, Tag = "pick-checks" };
        _menu = box;
        Canvas.SetLeft(box, Math.Max(0, Math.Min(at.X + 12, Bounds.Width - 340)));
        Canvas.SetTop(box, Math.Max(8, Math.Min(at.Y + 12, Bounds.Height - maxHeight - 24)));
        _canvas.Children.Add(box);
        _hintText.Text = "Name the field and choose the check to add  ·  Esc = cancel";
        name.Focus();
    }

    private bool _finished;
    internal void Finish(DesktopField? field, DesktopClick? control = null, DesktopPickChoice? choice = null)
    {
        if (_finished) return;
        _finished = true;
        Close();
        Done?.Invoke(field, control, choice);
    }
}
