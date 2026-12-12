using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LoadTestingTool.Execution.Desktop;

namespace LoadTestingTool.UI;

/// <summary>
/// A see-through window over the whole screen to pick a field of the program. While you hover, the frame shows the selector it would write, how many controls it names and
/// how well it will hold (green id / SAP id, amber name or label, red index, type only, a word on the screen, or not one control).
/// ↑ ↓ walk to the field around / inside, ← → to the neighbours, Tab through everything under the pointer. Over a label the input next to it is framed too and a click picks it
/// (Ctrl+click: the label itself). Shift+click picks several (Enter: one choice for all). Dragging frames an area (a picture or OCR check); Alt+drag inside it marks parts to ignore.
/// F2 freezes the screen as it was when the picker opened (tooltips and drop-downs that vanish). / searches the fields by their name. A shows every field. Esc cancels.
/// </summary>
public sealed class DesktopPickOverlay : Window
{
    private readonly IReadOnlyList<DesktopField> _fields;
    private readonly Canvas _canvas = new() { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
    private readonly Image _frozen = new() { IsHitTestVisible = false, IsVisible = false, Stretch = Stretch.Fill };
    private readonly Border _frame = new() { BorderBrush = Brushes.OrangeRed, BorderThickness = new Thickness(2), Background = new SolidColorBrush(Color.FromArgb(40, 255, 69, 0)), IsHitTestVisible = false, IsVisible = false };
    private readonly Border _buddy = new() { BorderBrush = Brushes.DeepSkyBlue, BorderThickness = new Thickness(2), IsHitTestVisible = false, IsVisible = false };
    private readonly Border _hint = new() { Background = new SolidColorBrush(Color.FromArgb(225, 30, 30, 30)), Padding = new Thickness(8, 4), CornerRadius = new CornerRadius(4), IsHitTestVisible = false };
    private readonly TextBlock _hintText = new() { Foreground = Brushes.White, FontSize = 13, Tag = "pick-hint" };
    private readonly Border _area = new() { BorderBrush = Brushes.Gold, BorderThickness = new Thickness(2), Background = new SolidColorBrush(Color.FromArgb(30, 255, 215, 0)), IsHitTestVisible = false, IsVisible = false };
    private readonly TextBox _search = new() { Watermark = "search fields by name …", Width = 260, IsVisible = false, Tag = "pick-search" };
    private readonly PixelRect _screen;
    private readonly Dictionary<DesktopField, DesktopClick?> _described = new(ReferenceEqualityComparer.Instance);
    private readonly List<DesktopField> _multi = [];
    private readonly List<Control> _outlines = [];
    private bool _all;
    private DesktopField? _current;
    private DesktopField? _target;   // what a click picks: the input next to a hovered label, else the field
    private (int X, int Y) _pointer;
    private List<DesktopField> _stack = [];
    private int _stackIndex;
    private Point? _pressAt;
    private KeyModifiers _pressMods;
    private PixelRect? _areaRect;
    private readonly List<PixelRect> _ignore = [];
    private Point? _ignoreStart;

    /// <summary>The field that was picked (null when cancelled), what it is, and the choice made.</summary>
    public event Action<DesktopField?, DesktopClick?, DesktopPickChoice?>? Done;

    /// <summary>True: a click shows the checks that fit the field right there and the chosen one is written; false: the click only picks the field.</summary>
    public bool OffersChecks { get; set; } = true;
    /// <summary>Whether a check can be judged by a response column (the step is in a workbook), and the names the step's response sheet already has.</summary>
    public bool ResponseAvailable { get; set; }
    public IReadOnlyList<string> ResponsePaths { get; set; } = [];
    /// <summary>Whether a value can come from a request column.</summary>
    public bool RequestAvailable { get; set; }
    /// <summary>The screen as it was when the picker opened (F2 shows it; areas are read from it).</summary>
    public byte[]? Screenshot { get; set; }
    /// <summary>The program window's place on the screen: areas are written relative to it.</summary>
    public DesktopBounds? WindowOrigin { get; set; }
    /// <summary>The name a field is saved under in Screens.json (Save as @Screen.Control); null: no screens.</summary>
    public string? ScreenName { get; set; }

    public DesktopPickOverlay(IReadOnlyList<DesktopField> fields, PixelRect area)
    {
        _fields = fields; _screen = area;
        SystemDecorations = SystemDecorations.None;
        Topmost = true; ShowInTaskbar = false; CanResize = false;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        Position = area.Position;
        Cursor = new Cursor(StandardCursorType.Cross);
        _hint.Child = new StackPanel { Spacing = 4, Children = { _hintText, _search } };
        _hint.IsHitTestVisible = true;
        _canvas.Children.Add(_frozen); _canvas.Children.Add(_frame); _canvas.Children.Add(_buddy); _canvas.Children.Add(_area); _canvas.Children.Add(_hint);
        Content = _canvas;
        Opened += (_, _) =>
        {
            Width = area.Width / RenderScaling; Height = area.Height / RenderScaling; Position = area.Position;
            _frozen.Width = Width; _frozen.Height = Height;
            Activate(); Focus(); Refresh();
            DescribeAllInBackground();
        };
        PointerMoved += (_, e) => OnMove(e);
        PointerPressed += (_, e) =>
        {
            var props = e.GetCurrentPoint(this).Properties;
            if (!props.IsLeftButtonPressed) { if (_menu is null) Finish(null); return; }
            e.Handled = true;
            if (_menu is not null && _areaRect is null) return;   // the choice list is open: only its buttons count
            if (_areaRect is not null && e.KeyModifiers.HasFlag(KeyModifiers.Alt)) { _ignoreStart = e.GetPosition(this); return; }
            if (_menu is not null) return;
            _pressAt = e.GetPosition(this); _pressMods = e.KeyModifiers;
        };
        PointerReleased += (_, e) =>
        {
            if (_ignoreStart is { } s) { AddIgnore(s, e.GetPosition(this)); _ignoreStart = null; return; }
            if (_pressAt is not { } start) return;
            _pressAt = null;
            var end = e.GetPosition(this);
            if (Math.Abs(end.X - start.X) > 8 || Math.Abs(end.Y - start.Y) > 8) { AreaChosen(ToScreen(start, end)); return; }
            Click(_pressMods);
        };
        KeyDown += (_, e) => OnKey(e);
        _search.TextChanged += (_, _) => Refresh();
        _search.KeyDown += (_, e) => { if (e.Key is Key.Escape or Key.Enter) { _search.IsVisible = e.Key == Key.Enter && _search.Text?.Length > 0; Focus(); e.Handled = true; } };
    }

    // ------------------------------------------------------------------ hover and the frame
    private PixelPoint Screen(Point p) => this.PointToScreen(p);

    private PixelRect ToScreen(Point a, Point b)
    {
        var p1 = Screen(new Point(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y))); var p2 = Screen(new Point(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)));
        return new PixelRect(p1.X, p1.Y, Math.Max(1, p2.X - p1.X), Math.Max(1, p2.Y - p1.Y));
    }

    private void OnMove(PointerEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_pressAt is { } start && (Math.Abs(p.X - start.X) > 8 || Math.Abs(p.Y - start.Y) > 8))
        {
            var r = ToScreen(start, p); _area.IsVisible = true; Place(_area, r.X, r.Y, r.Width, r.Height); return;
        }
        if (_menu is not null) return;
        var s = Screen(p);
        HoverAt(s.X, s.Y);
    }

    /// <summary>The field under a point of the screen becomes the current one (the smallest; Tab goes through the others under it).</summary>
    internal void HoverAt(int x, int y)
    {
        _pointer = (x, y);
        _stack = DesktopFieldTree.Stack(_fields, x, y);
        _stackIndex = 0;
        SetCurrent(_stack.FirstOrDefault());
    }

    internal DesktopField? Current => _current;
    internal DesktopField? Target => _target;

    private void SetCurrent(DesktopField? field)
    {
        _current = field;
        _target = field;
        _buddy.IsVisible = false;
        if (field is not null && Describe(field) is { ControlType: "Text" or "Label" or "Static" } && DesktopFieldTree.NextTo(_fields, field) is { } next && Describe(next) is { ControlType: "Edit" or "ComboBox" or "Document" or "Spinner" or "CheckBox" })
        {
            _target = next;   // a label: the input it belongs to
            _buddy.IsVisible = true; Place(_buddy, next);
        }
        Refresh();
    }

    internal DesktopClick? Describe(DesktopField field)
    {
        lock (_described) if (_described.TryGetValue(field, out var known)) return known;
        DesktopClick? click = null;
        try { click = field.Describe(); } catch (Exception) { }
        lock (_described) _described[field] = click;
        return click;
    }

    /// <summary>Reads what every field is (a few hundred at most) while the person looks, for the search and for frozen picks.</summary>
    private void DescribeAllInBackground()
    {
        var fields = _fields.Take(800).ToList();
        _ = Task.Run(() => { foreach (var f in fields) { if (_finished) return; Describe(f); } });
    }

    /// <summary>What the hint shows for the current field: the selector, how many it names, how well it holds.</summary>
    internal string QualityText(out IBrush color)
    {
        color = Brushes.OrangeRed;
        if (_target is null) return string.Empty;
        var click = Describe(_target);
        if (click is null) return "(cannot read this field)";
        var (selector, count, level) = DesktopRecorder.Quality(click);
        color = level switch { "stable" => Brushes.LimeGreen, "fair" => Brushes.Orange, _ => Brushes.Red };
        var what = level switch { "stable" => "holds well", "fair" => "holds while the name stays", _ => "fragile" };
        return selector.Length == 0 ? "no way to find it" : $"{selector}   {(count == 1 ? "✓ unique" : $"matches {count}")}   · {what}";
    }

    private void Place(Control control, DesktopField f) => Place(control, f.X, f.Y, f.Width, f.Height);

    private void Place(Control control, int x, int y, int width, int height)
    {
        var scale = RenderScaling <= 0 ? 1 : RenderScaling;
        Canvas.SetLeft(control, (x - _screen.X) / scale); Canvas.SetTop(control, (y - _screen.Y) / scale);
        control.Width = Math.Max(1, width / scale); control.Height = Math.Max(1, height / scale);
    }

    private void Refresh()
    {
        foreach (var o in _outlines) _canvas.Children.Remove(o);
        _outlines.Clear();
        void Outline(DesktopField f, IBrush brush, double thickness)
        {
            var box = new Border { BorderBrush = brush, BorderThickness = new Thickness(thickness), IsHitTestVisible = false };
            Place(box, f); _canvas.Children.Insert(1, box); _outlines.Add(box);
        }
        if (_all) foreach (var f in _fields.Where(f => f.Width > 2 && f.Height > 2)) Outline(f, new SolidColorBrush(Color.FromArgb(150, 80, 160, 255)), 1);
        var search = _search.Text?.Trim() ?? string.Empty;
        var found = 0;
        if (search.Length > 0)
            foreach (var f in _fields)
            {
                DesktopClick? c; lock (_described) _described.TryGetValue(f, out c);
                if (c is not null && (c.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || c.AutomationId.Contains(search, StringComparison.OrdinalIgnoreCase) || c.Text.Contains(search, StringComparison.OrdinalIgnoreCase))) { Outline(f, Brushes.Magenta, 2); found++; }
            }
        foreach (var f in _multi) Outline(f, Brushes.Cyan, 3);
        _frame.IsVisible = _current is not null;
        var quality = QualityText(out var color);
        if (_current is not null) { Place(_frame, _current); _frame.BorderBrush = color; }
        var keys = "click = pick · ↑↓←→ Tab = other field · Shift+click = several · drag = area · F2 = freeze · / = search · A = all · Esc";
        _hintText.Text = (_current is null ? "Point at a field" : quality) + (_buddy.IsVisible ? "   (the input next to this label; Ctrl+click = the label)" : string.Empty)
            + (_stack.Count > 1 ? $"   [{_stackIndex + 1}/{_stack.Count} under the pointer]" : string.Empty)
            + (_multi.Count > 0 ? $"\n{_multi.Count} picked: Enter = one choice for all" : string.Empty)
            + (search.Length > 0 ? $"\n'{search}': {found} field(s)" : string.Empty)
            + (_frozen.IsVisible ? "\nFROZEN: the screen as it was when the picker opened" : string.Empty)
            + "\n" + keys;
        _hintText.Foreground = Brushes.White;
        Canvas.SetLeft(_hint, 20); Canvas.SetTop(_hint, 20);
    }

    // ------------------------------------------------------------------ keys
    private void OnKey(KeyEventArgs e)
    {
        if (_search.IsFocused) return;
        switch (e.Key)
        {
            case Key.Escape when _menu is not null && _areaRect is not null: CloseMenu(); break;
            case Key.Escape: Finish(null); break;
            case Key.A when _menu is null: _all = !_all; Refresh(); break;
            case Key.Up when _menu is null: Walk("up"); break;
            case Key.Down when _menu is null: Walk("down"); break;
            case Key.Left when _menu is null: Walk("left"); break;
            case Key.Right when _menu is null: Walk("right"); break;
            case Key.Tab when _menu is null: Walk("tab"); break;
            case Key.F2: Freeze(!_frozen.IsVisible); break;
            case Key.Enter when _menu is null && _multi.Count > 0: ShowMany(); break;
            case Key.OemQuestion or Key.Divide when _menu is null: _search.IsVisible = true; _search.Focus(); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>↑ the field around, ↓ the first field inside, ← → the neighbours, tab the next field under the pointer.</summary>
    internal void Walk(string direction)
    {
        if (_current is null) return;
        DesktopField? next = direction switch
        {
            "up" => DesktopFieldTree.Parent(_fields, _current),
            "down" => DesktopFieldTree.Children(_fields, _current).FirstOrDefault(),
            "left" => DesktopFieldTree.Sibling(_fields, _current, -1),
            "right" => DesktopFieldTree.Sibling(_fields, _current, 1),
            "tab" => _stack.Count > 1 ? _stack[_stackIndex = (_stackIndex + 1) % _stack.Count] : null,
            _ => null,
        };
        if (next is not null) SetCurrent(next);
    }

    /// <summary>Shows the screen as it was when the picker opened, so what had vanished (a tooltip, a drop-down) can still be pointed at.</summary>
    internal void Freeze(bool on)
    {
        if (on && Screenshot is { } png) { try { using var stream = new MemoryStream(png); _frozen.Source = new Bitmap(stream); } catch (Exception) { return; } }
        _frozen.IsVisible = on && _frozen.Source is not null;
        Refresh();
    }

    internal bool Frozen => _frozen.IsVisible;

    // ------------------------------------------------------------------ a click
    internal void Click(KeyModifiers mods)
    {
        if (_current is null) return;
        var field = mods.HasFlag(KeyModifiers.Control) ? _current : _target ?? _current;
        if (mods.HasFlag(KeyModifiers.Shift)) { ToggleMulti(field); return; }
        if (OffersChecks) ShowChecks(field); else Finish(field, Describe(field));
    }

    internal void ToggleMulti(DesktopField field)
    {
        var i = _multi.FindIndex(f => ReferenceEquals(f, field));
        if (i >= 0) _multi.RemoveAt(i); else _multi.Add(field);
        Refresh();
    }

    internal IReadOnlyList<DesktopField> Picked => _multi;

    private Control? _menu;

    private void ShowMenu(Control content, string hint)
    {
        if (_menu is not null) _canvas.Children.Remove(_menu);
        var maxHeight = Math.Max(200, Math.Min(620, Bounds.Height - 24));
        var scroll = new ScrollViewer { Content = content, MaxHeight = maxHeight, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Tag = "pick-scroll" };
        var box = new Border { Background = new SolidColorBrush(Color.FromArgb(242, 30, 30, 30)), Padding = new Thickness(8), CornerRadius = new CornerRadius(6), Child = scroll, Tag = "pick-checks" };
        _menu = box;
        var scale = RenderScaling <= 0 ? 1 : RenderScaling;
        var at = new Point((_pointer.X - _screen.X) / scale, (_pointer.Y - _screen.Y) / scale);
        Canvas.SetLeft(box, Math.Max(0, Math.Min(at.X + 12, Bounds.Width - 360)));
        Canvas.SetTop(box, Math.Max(8, Math.Min(at.Y + 12, Bounds.Height - maxHeight - 24)));
        _canvas.Children.Add(box);
        _hintText.Text = hint;
    }

    private void CloseMenu()
    {
        if (_menu is not null) _canvas.Children.Remove(_menu);
        _menu = null;
        if (_areaRect is not null) { _areaRect = null; _area.IsVisible = false; foreach (var o in _ignoreBoxes) _canvas.Children.Remove(o); _ignoreBoxes.Clear(); _ignore.Clear(); }
    }

    private static TextBlock Caption(string text) => new() { Text = text, Foreground = Brushes.Gray, FontSize = 11, Margin = new Thickness(0, 4, 0, 0) };

    private Button ChoiceButton(string label, Action click)
    {
        var button = new Button { Content = label, Tag = "pick-check", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        button.Click += (_, _) => click();
        return button;
    }

    internal void ShowChecks(DesktopField field)
    {
        var control = Describe(field);
        if (control is null) { Finish(field); return; }
        if (DesktopRecorder.SelectorFor(control).Length == 0) { Finish(field, control); return; }
        var panel = new StackPanel { Spacing = 3, MinWidth = 320, MaxWidth = 440 };
        var (selector, _, level) = DesktopRecorder.Quality(control);
        panel.Children.Add(new TextBlock { Text = $"{control.ControlType} “{(control.Name.Length > 0 ? control.Name : control.AutomationId)}”", Foreground = Brushes.White, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        panel.Children.Add(new TextBlock { Text = $"{selector}  ({level})", Foreground = level == "stable" ? Brushes.LimeGreen : level == "fair" ? Brushes.Orange : Brushes.Red, FontSize = 11, TextWrapping = TextWrapping.Wrap });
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
        panel.Children.Add(Caption("Name (response column / picture / screen control)"));
        panel.Children.Add(nameRow);
        if (control.Text.Length > 0 || control.Checked is null) { panel.Children.Add(Caption("Text to check")); panel.Children.Add(text); }
        var choices = new StackPanel { Spacing = 3 };
        panel.Children.Add(choices);
        void Build()
        {
            choices.Children.Clear();
            var group = string.Empty;
            foreach (var (g, label, choice) in DesktopPickChoices.For(control, name.Text ?? string.Empty, text.Text, ResponseAvailable, RequestAvailable, _pointer, ScreenName))
            {
                if (g != group) { group = g; choices.Children.Add(Caption(g)); }
                var picked = choice;
                choices.Children.Add(ChoiceButton(label, () => Finish(field, control, picked)));
            }
            if (!ResponseAvailable) choices.Children.Add(new TextBlock { Text = "No response-column checks: open this recorder from the step's Record button in the data editor.", Foreground = Brushes.Gray, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            choices.Children.Add(ChoiceButton("Cancel", () => Finish(null)));
        }
        name.TextChanged += (_, _) => Build();
        text.TextChanged += (_, _) => Build();
        Build();
        ShowMenu(panel, "Name the field and choose a check or an action  ·  Esc = cancel");
        name.Focus();
    }

    /// <summary>One choice for all the fields picked with Shift+click.</summary>
    internal void ShowMany()
    {
        var controls = _multi.Select(Describe).Where(c => c is not null).Cast<DesktopClick>().ToList();
        var panel = new StackPanel { Spacing = 3, MinWidth = 320 };
        panel.Children.Add(new TextBlock { Text = $"{controls.Count} fields", Foreground = Brushes.White, FontWeight = FontWeight.SemiBold });
        foreach (var (label, choice) in DesktopPickChoices.ForMany(controls, ResponseAvailable, RequestAvailable))
        {
            var picked = choice;
            panel.Children.Add(ChoiceButton(label, () => Finish(_multi[0], controls[0], picked)));
        }
        panel.Children.Add(ChoiceButton("Cancel", () => Finish(null)));
        ShowMenu(panel, "One choice for all the picked fields  ·  Esc = cancel");
    }

    // ------------------------------------------------------------------ an area
    private readonly List<Control> _ignoreBoxes = [];

    /// <summary>A dragged rectangle: a picture check of it (with parts to ignore) or the text in it (OCR).</summary>
    internal void AreaChosen(PixelRect rect)
    {
        _areaRect = rect;
        _area.IsVisible = true; Place(_area, rect.X, rect.Y, rect.Width, rect.Height);
        var origin = WindowOrigin ?? new DesktopBounds(0, 0, 0, 0);
        int x = rect.X - origin.X, y = rect.Y - origin.Y;
        var panel = new StackPanel { Spacing = 3, MinWidth = 320 };
        panel.Children.Add(new TextBlock { Text = $"Area {x},{y} {rect.Width}x{rect.Height}{(WindowOrigin is null ? " (of the screen)" : " (in the window)")}", Foreground = Brushes.White, FontWeight = FontWeight.SemiBold });
        var name = new TextBox { Text = "area", Watermark = "name of the picture", Tag = "pick-area-name" };
        var read = new TextBox { Text = ReadArea(rect), Watermark = "text in the area", Tag = "pick-area-text" };
        var ignored = new TextBlock { Foreground = Brushes.Gray, FontSize = 11, Text = "Alt+drag inside the gold frame: a part to ignore (a clock, a date)", TextWrapping = TextWrapping.Wrap, Tag = "pick-area-ignored" };
        panel.Children.Add(Caption("Picture name")); panel.Children.Add(name); panel.Children.Add(ignored);
        panel.Children.Add(ChoiceButton("Picture of this area equals the saved one", () =>
        {
            var ignore = _ignore.Count == 0 ? null : string.Join("; ", _ignore.Select(r => $"{r.X - rect.X},{r.Y - rect.Y},{r.Width},{r.Height}"));
            var line = $"await ExpectImageArea({DesktopRecorder.Quote(DesktopPickChoices.Clean(name.Text ?? "area"))}, {x}, {y}, {rect.Width}, {rect.Height}{(ignore is null ? string.Empty : $", ignore: {DesktopRecorder.Quote(ignore)}")});";
            Finish(null, AreaControl(), new DesktopPickChoice(line), area: true);
        }));
        panel.Children.Add(Caption("Text in the area (OCR)")); panel.Children.Add(read);
        panel.Children.Add(ChoiceButton("The area reads this text (OCR)", () =>
            Finish(null, AreaControl(), new DesktopPickChoice($"await ExpectOcr({DesktopRecorder.Quote(read.Text ?? string.Empty)}, null, new DesktopRegion({x}, {y}, {rect.Width}, {rect.Height}));"), area: true)));
        panel.Children.Add(ChoiceButton("Cancel", CloseMenu));
        _ignoreText = ignored;
        ShowMenu(panel, "A check of the area  ·  Alt+drag inside it: a part to ignore  ·  Esc = back");
    }

    private TextBlock? _ignoreText;
    internal IReadOnlyList<PixelRect> Ignored => _ignore;

    internal void AddIgnore(Point a, Point b)
    {
        if (_areaRect is not { } area) return;
        var r = ToScreen(a, b).Intersect(area);
        if (r.Width < 2 || r.Height < 2) return;
        _ignore.Add(r);
        var box = new Border { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Background = new SolidColorBrush(Color.FromArgb(120, 0, 0, 0)), IsHitTestVisible = false };
        Place(box, r.X, r.Y, r.Width, r.Height); _canvas.Children.Add(box); _ignoreBoxes.Add(box);
        if (_ignoreText is not null) _ignoreText.Text = $"{_ignore.Count} part(s) ignored (Alt+drag for more)";
    }

    private DesktopClick AreaControl() => new(WindowTitle ?? string.Empty, string.Empty, "area", string.Empty, "Area", string.Empty);

    /// <summary>The title of the program window (the area's line is written after its Window line).</summary>
    public string? WindowTitle { get; set; }

    /// <summary>The text OCR reads in the area of the picture taken when the picker opened; empty when OCR is not there.</summary>
    private string ReadArea(PixelRect rect)
    {
        if (Screenshot is null) return string.Empty;
        try
        {
            var screen = PngImage.Decode(Screenshot);
            var crop = screen.Crop(Math.Max(0, rect.X - _screen.X), Math.Max(0, rect.Y - _screen.Y), Math.Min(rect.Width, screen.Width), Math.Min(rect.Height, screen.Height));
            return System.Text.RegularExpressions.Regex.Replace(DesktopOcr.Read(crop.Encode()).Text, @"\s+", " ").Trim();
        }
        catch (Exception) { return string.Empty; }
    }

    // ------------------------------------------------------------------ the end
    private bool _finished;
    internal void Finish(DesktopField? field, DesktopClick? control = null, DesktopPickChoice? choice = null, bool area = false)
    {
        if (_finished) return;
        _finished = true;
        Close();
        Done?.Invoke(area ? new DesktopField(0, 0, 1, 1, () => control) : field, control, choice);
    }
}
