using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LoadTestingTool.Execution.Desktop;

namespace LoadTestingTool.UI;

/// <summary>
/// Inspector: what Windows shows of a program. Pick a window; its kind (WinForms, WPF, Java, Citrix …) and what works with it; its controls as a tree with their properties and
/// what they can do; a selector built from ticked parts, tested on the window ("finds 1 control"), shown on the screen, copied, or saved as a named screen control (@Screen.Control).
/// </summary>
public sealed class DesktopInspectorWindow : Window
{
    private readonly IDesktopDriver _driver;
    private readonly string _folder;
    private readonly ComboBox _windows = new() { MinWidth = 360, Tag = "inspector-windows" };
    private readonly TextBlock _app = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold, Tag = "inspector-app" };
    private readonly TextBlock _advice = new() { TextWrapping = TextWrapping.Wrap, Opacity = .75, FontSize = 12, Tag = "inspector-advice" };
    private readonly TreeView _tree = new() { Tag = "inspector-tree" };
    private readonly TextBlock _properties = new() { TextWrapping = TextWrapping.Wrap, FontFamily = "Consolas,Menlo,monospace", FontSize = 12, Tag = "inspector-properties" };
    private readonly CheckBox _useId = new() { Content = "id", Tag = "inspector-use-id" };
    private readonly CheckBox _useName = new() { Content = "name", Tag = "inspector-use-name" };
    private readonly CheckBox _useType = new() { Content = "type", Tag = "inspector-use-type" };
    private readonly CheckBox _useClass = new() { Content = "class", Tag = "inspector-use-class" };
    private readonly CheckBox _useLabel = new() { Content = "label", Tag = "inspector-use-label" };
    private readonly TextBox _selector = new() { Watermark = "Selector (several ways with ||)", Tag = "inspector-selector" };
    private readonly TextBlock _result = new() { TextWrapping = TextWrapping.Wrap, Tag = "inspector-result" };
    private readonly TextBox _screen = new() { Watermark = "Screen (e.g. Login)", Width = 150, Tag = "inspector-screen" };
    private readonly TextBox _control = new() { Watermark = "Control (e.g. User)", Width = 150, Tag = "inspector-control" };
    private List<DesktopWindow> _shown = [];
    private DesktopElement? _selected;
    private List<DesktopElement> _all = [];
    private string _label = string.Empty;

    public DesktopInspectorWindow(Func<IDesktopDriver> driverFactory, string workbookFolder)
    {
        _driver = driverFactory();
        _folder = workbookFolder;
        Title = "Desktop inspector"; Width = 1100; Height = 760;
        var refresh = new Button { Content = "↻ Refresh", Tag = "inspector-refresh" }; refresh.Click += (_, _) => LoadWindows();
        var pick = new Button { Content = "◎ Pick (3 s)", Tag = "inspector-pick" }; ToolTip.SetTip(pick, "Put the pointer on a control in the program; after 3 seconds it is found in the tree.");
        pick.Click += async (_, _) => await PickAsync();
        _windows.SelectionChanged += (_, _) => LoadTree();
        _tree.SelectionChanged += (_, _) => { if (_tree.SelectedItem is TreeViewItem { Tag: DesktopElement e }) Select(e); };
        foreach (var box in new[] { _useId, _useName, _useType, _useClass, _useLabel }) box.IsCheckedChanged += (_, _) => BuildSelector();
        var test = new Button { Content = "Test", Tag = "inspector-test" }; test.Click += (_, _) => Test();
        var show = new Button { Content = "Show on screen", Tag = "inspector-highlight" }; show.Click += (_, _) => Highlight();
        var copy = new Button { Content = "Copy", Tag = "inspector-copy" }; copy.Click += async (_, _) => { if (Clipboard is { } c) await c.SetTextAsync(_selector.Text ?? string.Empty); _result.Text = "Copied."; };
        var save = new Button { Content = "Save to screen", Tag = "inspector-save" }; save.Click += (_, _) => SaveToScreen();
        ToolTip.SetTip(save, $"Saves the selector in {DesktopScreens.FileName} next to the workbook under Screen.Control; steps then use \"@Screen.Control\". When the program changes, fix it there once.");
        var top = new StackPanel { Margin = new Thickness(12, 10), Spacing = 6, Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new TextBlock { Text = "Window", VerticalAlignment = VerticalAlignment.Center }, _windows, refresh, pick } }, _app, _advice } };
        var right = new StackPanel
        {
            Spacing = 8, Margin = new Thickness(10, 0, 0, 0),
            Children =
            {
                new TextBlock { Text = "Properties", FontWeight = FontWeight.SemiBold }, _properties,
                new TextBlock { Text = "Selector", FontWeight = FontWeight.SemiBold },
                new WrapPanel { Children = { _useId, _useName, _useType, _useClass, _useLabel } },
                _selector,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { test, show, copy } },
                _result,
                new TextBlock { Text = "Named screen", FontWeight = FontWeight.SemiBold },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _screen, _control, save } },
            },
        };
        foreach (var c in ((WrapPanel)right.Children[3]).Children) c.Margin = new Thickness(0, 0, 10, 0);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Margin = new Thickness(12, 0, 12, 12) };
        var treeHost = new Border { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Child = new ScrollViewer { Content = _tree } };
        grid.Children.Add(treeHost);
        var rightHost = new ScrollViewer { Content = right }; Grid.SetColumn(rightHost, 1); grid.Children.Add(rightHost);
        var layout = new DockPanel(); DockPanel.SetDock(top, Dock.Top); layout.Children.Add(top); layout.Children.Add(grid);
        Content = layout;
        Opened += (_, _) => LoadWindows();
        Closed += (_, _) => { try { _driver.Dispose(); } catch (Exception) { } };
    }

    internal void LoadWindows()
    {
        try { _shown = _driver.Windows().Where(w => { try { return w.Title.Length > 0; } catch (Exception) { return false; } }).ToList(); }
        catch (Exception ex) { _app.Text = "Cannot read the windows: " + ex.Message; return; }
        var before = (_windows.SelectedItem as string) ?? string.Empty;
        _windows.ItemsSource = _shown.Select(w => w.Title).ToList();
        _windows.SelectedIndex = Math.Max(0, _shown.FindIndex(w => w.Title == before));
    }

    private DesktopWindow? CurrentWindow => _windows.SelectedIndex >= 0 && _windows.SelectedIndex < _shown.Count ? _shown[_windows.SelectedIndex] : null;

    internal void LoadTree()
    {
        _tree.ItemsSource = null; _selected = null; _properties.Text = string.Empty;
        if (CurrentWindow is not { } window) return;
        try { _all = window.FindAll(DesktopSelector.Parse("name~=")).ToList(); } catch (Exception) { _all = []; }
        var modules = window.ProcessId > 0 ? _driver.Modules(window.ProcessId) : [];
        var info = DesktopAppInfo.Detect(window.ClassName, window.FrameworkId, modules, _all.Count, window.FrameworkId == "JavaAccessBridge");
        _app.Text = $"{info.Label}  ·  class {window.ClassName}{(window.FrameworkId.Length > 0 ? $"  ·  framework {window.FrameworkId}" : string.Empty)}  ·  {_all.Count} control(s)";
        _advice.Text = info.Advice;
        DesktopElement root = window;
        if (info.Kind == DesktopAppKind.SapGui && OperatingSystem.IsWindows())
        {
            // SAP GUI: the controls come from SAP GUI Scripting, with their SAP ids
            try
            {
                var sap = SapGui.Attach();
                if (sap.Find("wnd[0]") is { } main) { root = main; _all = main.FindAll(DesktopSelector.Parse("name~=")).ToList(); _app.Text += $"  ·  SAP GUI Scripting: {_all.Count} control(s)"; }
            }
            catch (Exception ex) { _advice.Text = info.Advice + "  —  " + ex.Message; }
        }
        _tree.ItemsSource = new[] { Node(root, 0) };
    }

    private TreeViewItem Node(DesktopElement element, int depth)
    {
        var item = new TreeViewItem { Header = Describe(element), Tag = element, IsExpanded = depth == 0 };
        var loaded = false;
        void Load()
        {
            if (loaded) return; loaded = true;
            try { item.ItemsSource = element.Children().Take(500).Select(c => Node(c, depth + 1)).ToList(); } catch (Exception) { }
        }
        if (depth == 0) Load(); else item.ItemsSource = new[] { new TreeViewItem { Header = "…" } };
        item.PropertyChanged += (_, e) => { if (e.Property == TreeViewItem.IsExpandedProperty && item.IsExpanded) Load(); };
        return item;
    }

    internal static string Describe(DesktopElement e)
    {
        string Safe(Func<string> read) { try { return read(); } catch (Exception) { return string.Empty; } }
        var name = Safe(() => e.Name); var id = Safe(() => e.AutomationId);
        return $"{Safe(() => e.ControlType)}{(name.Length > 0 ? $" '{(name.Length > 40 ? name[..40] + "…" : name)}'" : string.Empty)}{(id.Length > 0 ? $"  id={id}" : string.Empty)}";
    }

    internal void Select(DesktopElement element)
    {
        _selected = element;
        string Safe(Func<string> read) { try { return read(); } catch (Exception ex) { return "(" + ex.Message + ")"; } }
        var label = Safe(() => DesktopLabels.LabelFor(_all, element));
        _properties.Text = string.Join("\n", new[]
        {
            $"Type:        {Safe(() => element.ControlType)}", $"Name:        {Safe(() => element.Name)}", $"Id:          {Safe(() => element.AutomationId)}", $"Class:       {Safe(() => element.ClassName)}",
            $"Text:        {Safe(() => element.Text)}", $"Label:       {label}", $"Enabled:     {Safe(() => element.Enabled.ToString())}", $"Visible:     {Safe(() => element.Visible.ToString())}",
            $"Framework:   {Safe(() => element.FrameworkId)}", $"Can do:      {Safe(() => string.Join(", ", element.Patterns))}", $"Place:       {Safe(() => element.Bounds?.ToString() ?? "unknown")}",
        });
        _useId.IsChecked = Safe(() => element.AutomationId).Length > 0;
        _useName.IsChecked = !_useId.IsChecked.Value && Safe(() => element.Name).Length > 0;
        _useType.IsChecked = true; _useClass.IsChecked = false;
        _useLabel.IsEnabled = label.Length > 0 && !label.StartsWith('('); _useLabel.IsChecked = false;
        _label = label.StartsWith('(') ? string.Empty : label;
        BuildSelector();
        if (_screen.Text is not { Length: > 0 }) _screen.Text = new string((CurrentWindow?.Title ?? "Screen").Where(char.IsLetterOrDigit).Take(24).ToArray());
        if (Safe(() => element.Name) is { Length: > 0 } n && !n.StartsWith('(')) _control.Text = new string(n.Where(char.IsLetterOrDigit).Take(24).ToArray());
    }

    internal void BuildSelector()
    {
        if (_selected is not { } e) return;
        if (e.FrameworkId == "SAPGUI" && e.AutomationId.Length > 0) { _selector.Text = "sap=" + e.AutomationId; _result.Text = "SAP ids are unique: found by SAP GUI Scripting when the step runs."; _result.Foreground = Brushes.SeaGreen; return; }
        var parts = new List<string>();
        if (_useType.IsChecked == true && e.ControlType.Length > 0) parts.Add("type=" + e.ControlType);
        if (_useId.IsChecked == true && e.AutomationId.Length > 0) parts.Add("id=" + e.AutomationId);
        if (_useName.IsChecked == true && e.Name.Length > 0) parts.Add("name=" + e.Name);
        if (_useClass.IsChecked == true && e.ClassName.Length > 0) parts.Add("class=" + e.ClassName);
        if (_useLabel.IsChecked == true && _label.Length > 0) parts.Add("label=" + _label);
        var main = string.Join("; ", parts);
        // the index when the ticked parts name several controls
        if (main.Length > 0 && !main.Contains("label=") && CurrentWindow is { } w)
            try { var all = w.FindAll(DesktopSelector.Parse(main)); var i = all.ToList().FindIndex(x => ReferenceEquals(x, e) || Same(x, e)); if (all.Count > 1 && i >= 0) main += "; index=" + i; } catch (Exception) { }
        _selector.Text = main;
        Test();
    }

    private static bool Same(DesktopElement a, DesktopElement b)
    {
        try { return a.ControlType == b.ControlType && a.Name == b.Name && a.AutomationId == b.AutomationId && a.Bounds == b.Bounds; } catch (Exception) { return false; }
    }

    /// <summary>How many controls the selector finds in the window, way by way.</summary>
    internal void Test()
    {
        if (CurrentWindow is not { } window || string.IsNullOrWhiteSpace(_selector.Text)) { _result.Text = string.Empty; return; }
        try
        {
            var locator = DesktopLocator.Parse(_selector.Text, DesktopScreens.Load(_folder));
            var lines = new List<string>();
            foreach (var way in locator.Ways)
            {
                if (way.OnScreen) { lines.Add($"{way}: looks at the screen when the step runs"); continue; }
                int count;
                if (way.Label is { } label) count = DesktopLabels.Find(_all, label, way.ControlType) is null ? 0 : 1;
                else { count = window.FindAll(way).Count; if (way.Index is { } i) count = i < count ? 1 : 0; }
                lines.Add($"{way}: finds {count} control{(count == 1 ? string.Empty : "s")}{(count == 1 ? " ✓" : count == 0 ? " ✗" : " — add more parts or an index")}");
            }
            _result.Text = string.Join("\n", lines);
            _result.Foreground = lines.All(l => l.EndsWith('✓') || l.Contains("screen")) ? Brushes.SeaGreen : Brushes.OrangeRed;
        }
        catch (Exception ex) { _result.Text = ex.Message; _result.Foreground = Brushes.OrangeRed; }
    }

    private void Highlight()
    {
        if (_selected?.Bounds is not { } b) { _result.Text = "Windows gives no place for this control."; return; }
        var frame = new Window
        {
            SystemDecorations = SystemDecorations.None, Background = Brushes.Transparent, TransparencyLevelHint = [WindowTransparencyLevel.Transparent], Topmost = true, ShowInTaskbar = false, CanResize = false,
            Content = new Border { BorderBrush = Brushes.Red, BorderThickness = new Thickness(4) }, Position = new PixelPoint(b.X - 4, b.Y - 4),
        };
        var scale = Screens.ScreenFromPoint(new PixelPoint(b.X, b.Y))?.Scaling ?? 1;
        frame.Width = (b.Width + 8) / scale; frame.Height = (b.Height + 8) / scale;
        frame.Show();
        DispatcherTimer.RunOnce(() => frame.Close(), TimeSpan.FromSeconds(2));
    }

    private async Task PickAsync()
    {
        _result.Text = "Put the pointer on the control …";
        await Task.Delay(3000);
        DesktopClick? picked;
        try { picked = _driver.DescribeUnderPointer(); } catch (Exception ex) { _result.Text = "Cannot pick: " + ex.Message; return; }
        if (picked is null) { _result.Text = "No control under the pointer."; return; }
        LoadWindows();
        var index = _shown.FindIndex(w => w.Title == picked.WindowTitle);
        if (index >= 0) _windows.SelectedIndex = index;
        LoadTree();
        var match = _all.FirstOrDefault(e => e.AutomationId == picked.AutomationId && e.Name == picked.Name && e.ControlType == picked.ControlType);
        if (match is null) { _result.Text = $"Picked {picked.ControlType} '{picked.Name}', but it is not in the tree of '{picked.WindowTitle}'."; return; }
        Select(match);
    }

    internal void SaveToScreen()
    {
        var screen = (_screen.Text ?? string.Empty).Trim(); var control = (_control.Text ?? string.Empty).Trim();
        if (screen.Length == 0 || control.Length == 0 || string.IsNullOrWhiteSpace(_selector.Text)) { _result.Text = "Give the screen, the control and a selector."; return; }
        if (!screen.All(c => char.IsLetterOrDigit(c) || c == ' ') || !control.All(c => char.IsLetterOrDigit(c) || c == ' ')) { _result.Text = "Screen and control names: letters, digits and spaces only."; return; }
        try
        {
            DesktopScreens.Load(_folder).Save(screen, control, _selector.Text!.Trim(), CurrentWindow?.Title);
            _result.Text = $"Saved. Steps can use \"@{screen}.{control}\" and Window(\"@{screen}\").";
            _result.Foreground = Brushes.SeaGreen;
        }
        catch (Exception ex) { _result.Text = "Cannot save: " + ex.Message; }
    }
}
