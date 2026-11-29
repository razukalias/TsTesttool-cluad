using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace LoadTestingTool.UI.Manual;

/// <summary>
/// The user manual: the pages on the left (each with its sections), a search box above them, the page on the right. Links between
/// pages work; Back goes to the page before. <see cref="Open"/> opens it at a page, so every window's Help button can show its own page.
/// </summary>
public sealed class ManualWindow : Window
{
    private readonly ManualLibrary _library;
    private readonly ManualRenderer _renderer;
    private readonly TextBox _search = new() { Watermark = "Search the manual…", MinHeight = 30 };
    private readonly StackPanel _index = new() { Spacing = 2 };
    private readonly ScrollViewer _pageScroll = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    private readonly Button _back = DashboardStyle.Action("◀ Back", () => { });
    private readonly Stack<(string Id, string? Anchor)> _history = new();
    private ManualPage? _current;
    private string? _currentAnchor;
    private int _zoomSteps;
    private static int _rememberedZoom;
    private readonly Button _smaller = DashboardStyle.Action("A−", () => { });
    private readonly Button _larger = DashboardStyle.Action("A+", () => { });

    public string? CurrentPageId => _current?.Id;

    public ManualWindow(ManualLibrary? library = null)
    {
        _library = library ?? ManualLibrary.Shared;
        _renderer = new ManualRenderer(Navigate);
        Title = "User manual"; Width = 1100; Height = 760; MinWidth = 760; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Topmost = true;
        Background = DashboardStyle.Brush("#0B1622");
        _back.Click += (_, _) => GoBack();
        _smaller.Click += (_, _) => Zoom(-1);
        _larger.Click += (_, _) => Zoom(1);
        ToolTip.SetTip(_smaller, "Smaller text (Ctrl+−)"); ToolTip.SetTip(_larger, "Larger text (Ctrl++)");
        KeyDown += (_, e) =>
        {
            if (!e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control)) return;
            if (e.Key is Avalonia.Input.Key.OemPlus or Avalonia.Input.Key.Add) { Zoom(1); e.Handled = true; }
            else if (e.Key is Avalonia.Input.Key.OemMinus or Avalonia.Input.Key.Subtract) { Zoom(-1); e.Handled = true; }
        };
        _zoomSteps = _rememberedZoom;
        _renderer.Scale = Math.Pow(1.12, _zoomSteps);
        _back.IsEnabled = false;
        _search.TextChanged += (_, _) => Dispatcher.UIThread.Post(() => { RebuildIndex(); ApplyHighlight(); });
        var left = new DockPanel { Width = 290, LastChildFill = true };
        var top = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 8), Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _back, _smaller, _larger } }, _search } };
        DockPanel.SetDock(top, Dock.Top); left.Children.Add(top);
        left.Children.Add(new ScrollViewer { Content = _index });
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), Margin = new Thickness(16) };
        grid.Children.Add(left);
        var divider = new Border { Width = 1, Background = DashboardStyle.Line, Margin = new Thickness(12, 0) }; Grid.SetColumn(divider, 1); grid.Children.Add(divider);
        Grid.SetColumn(_pageScroll, 2); grid.Children.Add(_pageScroll);
        Content = grid;
        RebuildIndex();
        if (_library.Pages.Count > 0) ShowPage(_library.Pages[0].Id, null, remember: false);
    }

    /// <summary>Opens the manual (or brings the open one forward) at <paramref name="pageId"/>, for example <c>data-editor</c> or <c>data-editor#undo</c>.</summary>
    public static ManualWindow Open(Window? owner, string? target = null)
    {
        var window = new ManualWindow();
        if (!string.IsNullOrEmpty(target)) window.Navigate(target);
        if (owner is not null) window.Show(owner); else window.Show();
        return window;
    }

    private void RebuildIndex()
    {
        _index.Children.Clear();
        var query = _search.Text?.Trim() ?? string.Empty;
        if (query.Length == 0)
        {
            foreach (var page in _library.Pages)
            {
                _index.Children.Add(Entry(page.Title, bold: true, () => ShowPage(page.Id, null, remember: true)));
                if (_current?.Id == page.Id)
                    foreach (var section in page.Sections) _index.Children.Add(Entry("   " + section.Title, bold: false, () => ShowPage(page.Id, section.Anchor, remember: true)));
            }
            return;
        }
        var hits = _library.Search(query);
        _index.Children.Add(DashboardStyle.Text(hits.Count == 0 ? "Nothing found." : $"{hits.Count} found", 11, false, DashboardStyle.Muted));
        foreach (var hit in hits)
        {
            var stack = new StackPanel { Spacing = 1, Children =
            {
                DashboardStyle.Text(hit.Section is null ? hit.Page.Title : $"{hit.Page.Title} › {hit.Section.Title}", 12.5, true),
                new TextBlock { Text = hit.Snippet, FontSize = 11, Foreground = DashboardStyle.Muted, TextWrapping = TextWrapping.Wrap }
            } };
            var button = new Button { Content = stack, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent, Padding = new Thickness(8, 5) };
            var (id, anchor) = (hit.Page.Id, hit.Section?.Anchor);
            button.Click += (_, _) => ShowPage(id, anchor, remember: true);
            _index.Children.Add(button);
        }
    }

    private static Button Entry(string text, bool bold, Action click)
    {
        var button = new Button { Content = new TextBlock { Text = text.TrimStart(), FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, FontSize = bold ? 13 : 12, TextWrapping = TextWrapping.Wrap },
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent, Padding = new Thickness(bold ? 8 : 24, 4, 8, 4) };
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>A link: <c>page.md</c>, <c>page.md#section</c>, <c>page</c>, <c>#section</c> (this page) or an http(s) address.</summary>
    public void Navigate(string target)
    {
        if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); } catch (Exception) { }
            return;
        }
        var hash = target.IndexOf('#');
        var pageId = hash >= 0 ? target[..hash] : target;
        var anchor = hash >= 0 ? target[(hash + 1)..] : null;
        if (pageId.Length == 0 && _current is not null) pageId = _current.Id;
        ShowPage(pageId, anchor, remember: true);
    }

    private void ShowPage(string id, string? anchor, bool remember)
    {
        var page = _library.Find(id);
        if (page is null) return;
        if (remember && _current is not null) _history.Push((_current.Id, null));
        _current = page;
        _currentAnchor = anchor;
        _renderer.Highlight = Words();
        _pageScroll.Content = _renderer.Render(page);
        _back.IsEnabled = _history.Count > 0;
        Title = $"User manual · {page.Title}";
        if (string.IsNullOrEmpty(_search.Text)) RebuildIndex();
        if (anchor is not null && _renderer.Anchors.TryGetValue(anchor, out var target)) Dispatcher.UIThread.Post(() => target.BringIntoView(), DispatcherPriority.Background);
        else _pageScroll.Offset = default;
    }

    private string[] Words() => (_search.Text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Shows the page again with the found words marked (or unmarked) and the text at the same place.</summary>
    private void ApplyHighlight()
    {
        if (_current is null) return;
        var offset = _pageScroll.Offset;
        _renderer.Highlight = Words();
        _pageScroll.Content = _renderer.Render(_current);
        Dispatcher.UIThread.Post(() => _pageScroll.Offset = offset, DispatcherPriority.Background);
    }

    /// <summary>A+ / A−: every text of the manual 12% larger or smaller (seven steps each way); the choice is kept while the program runs.</summary>
    public void Zoom(int direction)
    {
        _zoomSteps = Math.Clamp(_zoomSteps + direction, -4, 7);
        _rememberedZoom = _zoomSteps;
        _renderer.Scale = Math.Pow(1.12, _zoomSteps);
        ApplyHighlight();
    }

    /// <summary>The current text size factor (1 = normal).</summary>
    public double TextScale => _renderer.Scale;

    private void GoBack()
    {
        if (_history.Count == 0) return;
        var (id, _) = _history.Pop();
        ShowPage(id, null, remember: false);
        _back.IsEnabled = _history.Count > 0;
    }
}
