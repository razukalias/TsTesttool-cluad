using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LoadTestingTool.MockServer;

namespace LoadTestingTool.UI;

/// <summary>The routes as a tree of collapsible groups (a group is a folder of the routes folder), the group panel, and reading the routes folder again when its files change.</summary>
public sealed partial class MockServerWindow
{
    /// <summary>A line of the route list: the no-match answer, a group (folder) or a route.</summary>
    internal sealed class RouteRow
    {
        public int Kind;   // 0 the no-match answer, 1 a group, 2 a route
        public int RouteIndex = -1;
        public string GroupKey = "";
        public string Text = "";
        public override string ToString() => Text;
    }

    private sealed class TreeNode
    {
        public string Segment = "", FullPath = "";
        public readonly List<int> Own = [];
        public readonly List<TreeNode> Children = [];
        public int Count => Own.Count + Children.Sum(c => c.Count);
        public IEnumerable<int> All => Own.Concat(Children.SelectMany(c => c.All));
    }

    private List<RouteRow> _rows = [];
    private readonly HashSet<string> _collapsed = new(StringComparer.OrdinalIgnoreCase);
    private string? _selectedGroup;
    private readonly StackPanel _routeEditor = new() { Spacing = 10 };
    private readonly StackPanel _groupPanel = new() { Spacing = 10, IsVisible = false };
    private readonly TextBlock _groupTitle = DashboardStyle.Text("", 15, true);
    private readonly TextBlock _groupInfo = DashboardStyle.Text("", 12, false, DashboardStyle.Muted);
    private readonly CheckBox _groupEnabled = new() { Content = "Group enabled (every route in it)" };
    private readonly TextBlock _payloadHint = DashboardStyle.Text("", 11, false, DashboardStyle.Muted);
    private MockRoutesWatcher? _watcher;
    private string? _watched;

    internal IReadOnlyList<RouteRow> Rows => _rows;
    internal string? SelectedGroup => _selectedGroup;
    internal bool IsGroupEnabledChecked => _groupEnabled.IsChecked == true;

    // ---------------------------------------------------------------- the rows
    private static string PathOf(MockRoute route) => MockRouteFolder.Normalize(route.Path);

    private List<RouteRow> BuildRows()
    {
        var rows = new List<RouteRow> { new() { Kind = 0, Text = "◌  (no route matched)" } };
        var root = new TreeNode { FullPath = "" };
        var order = Enumerable.Range(0, _config.Routes.Count).OrderBy(i => _config.Routes[i].Path, Comparer<string>.Create(MockRouteFolder.ComparePaths)).ThenBy(i => i).ToList();
        foreach (var index in order)
        {
            var node = root;
            foreach (var segment in MockRouteFolder.Segments(_config.Routes[index].Path))
            {
                var next = node.Children.FirstOrDefault(c => c.Segment.Equals(segment, StringComparison.OrdinalIgnoreCase));
                if (next is null) { next = new TreeNode { Segment = segment, FullPath = node.FullPath + "/" + segment }; node.Children.Add(next); }
                node = next;
            }
            node.Own.Add(index);
        }
        void Routes(TreeNode node, int depth, string groupPath)
        {
            foreach (var index in node.Own) rows.Add(RouteLine(index, depth, groupPath));
            foreach (var child in node.Children) Emit(child, depth, groupPath);
        }
        void Emit(TreeNode node, int depth, string groupPath)
        {
            if (node.Count == 1) { rows.Add(RouteLine(node.All.First(), depth, groupPath)); return; }
            var label = node.Segment;
            while (node.Own.Count == 0 && node.Children.Count == 1) { node = node.Children[0]; label += "/" + node.Segment; }   // a chain of folders with nothing of its own is one group
            if (node.Count == 1) { rows.Add(RouteLine(node.All.First(), depth, groupPath)); return; }
            var open = !_collapsed.Contains(node.FullPath);
            var anyOn = node.All.Any(i => _config.Routes[i].Enabled);
            rows.Add(new RouteRow { Kind = 1, GroupKey = node.FullPath, Text = $"{new string(' ', depth * 2)}{(open ? "▾" : "▸")} {(anyOn ? "●" : "○")}  {label}  ({node.Count})" });
            if (open) Routes(node, depth + 1, node.FullPath);
        }
        Routes(root, 0, "");
        return rows;
    }

    private RouteRow RouteLine(int index, int depth, string groupPath)
    {
        var route = _config.Routes[index];
        var path = PathOf(route);
        var relative = groupPath.Length > 0 && (path == groupPath || path.StartsWith(groupPath + "/", StringComparison.Ordinal)) ? (path.Length == groupPath.Length ? "/" : path[groupPath.Length..]) : path;
        return new RouteRow { Kind = 2, RouteIndex = index, Text = $"{new string(' ', depth * 2)}{(route.Enabled ? "●" : "○")}  {route.Method.ToUpperInvariant(),-7} {relative}" + (string.IsNullOrWhiteSpace(route.Name) ? "" : $"   · {route.Name}") };
    }

    /// <summary>The routes in a group: its path is the start of theirs.</summary>
    private List<MockRoute> RoutesOfGroup(string key) => _config.Routes.Where(r => PathOf(r) == key || PathOf(r).StartsWith(key + "/", StringComparison.Ordinal)).ToList();

    private int RowIndexOfSelection()
    {
        if (_selectedGroup is not null) { var g = _rows.FindIndex(r => r.Kind == 1 && r.GroupKey == _selectedGroup); if (g >= 0) return g; _selectedGroup = null; }
        if (_selected <= 0) return 0;
        var i = _rows.FindIndex(r => r.Kind == 2 && r.RouteIndex == _selected - 1);
        return i >= 0 ? i : 0;
    }

    /// <summary>Opens the groups the selected route sits in, so that it can be seen.</summary>
    private void RevealSelected()
    {
        if (CurrentRoute is not { } route) return;
        var path = "";
        foreach (var segment in MockRouteFolder.Segments(route.Path)) { path += "/" + segment; _collapsed.Remove(path); }
    }

    private void RebuildRows(bool load)
    {
        _refreshing = true;
        RevealSelected();
        _rows = BuildRows();
        _routeList.ItemsSource = _rows;
        _routeList.SelectedIndex = RowIndexOfSelection();
        _refreshing = false;
        if (load) LoadSelected();
    }

    /// <summary>A line of the list was clicked: a route is edited, a group opens or closes (and its panel shows).</summary>
    private void OnRowSelected()
    {
        if (_refreshing || _routeList.SelectedIndex < 0 || _routeList.SelectedIndex >= _rows.Count) return;
        var row = _rows[_routeList.SelectedIndex];
        _answerIndex = -1;
        if (row.Kind == 1)
        {
            _selectedGroup = row.GroupKey; _selected = 0;
            RebuildRows(true);   // the group panel; opening and closing is a click on the line (OnRowTapped), also when it is already selected
            return;
        }
        _selectedGroup = null;
        _selected = row.Kind == 0 ? 0 : row.RouteIndex + 1;
        LoadSelected();
    }

    /// <summary>A click on a group line opens or closes it, also when the line is already selected (a selection does not change then).</summary>
    private void OnRowReleased(Avalonia.Input.PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != Avalonia.Input.MouseButton.Left) return;
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true)?.DataContext is not RouteRow { Kind: 1 } row) return;
        ToggleGroup(row.GroupKey);
    }

    internal void ToggleGroup(string key)
    {
        if (!_collapsed.Remove(key)) _collapsed.Add(key);
        _selectedGroup = key; _selected = 0;
        RebuildRows(true);
    }

    internal void SelectGroup(string key) { _selectedGroup = key; _selected = 0; RebuildRows(true); }
    internal void SetCollapsed(string key, bool collapsed) { if (collapsed) _collapsed.Add(key); else _collapsed.Remove(key); RebuildRows(false); }

    private void CollapseAll(bool collapse)
    {
        _collapsed.Clear();
        if (collapse) foreach (var row in BuildRows().Where(r => r.Kind == 1)) _collapsed.Add(row.GroupKey);   // with everything open the list shows every group
        _selectedGroup = null;
        RebuildRows(true);
    }

    // ---------------------------------------------------------------- the group panel
    private Control BuildGroupPanel()
    {
        _groupEnabled.IsCheckedChanged += (_, _) =>
        {
            if (_loading || _selectedGroup is not { } key) return;
            var on = _groupEnabled.IsChecked == true;
            Edit(() => { foreach (var route in RoutesOfGroup(key)) route.Enabled = on; });
            RebuildRows(false);
        };
        var toggle = DashboardStyle.Action("Collapse / expand", () => { if (_selectedGroup is { } key) SetCollapsed(key, !_collapsed.Contains(key)); });
        var delete = DashboardStyle.Action("Delete the group…", async () => await DeleteGroupAsync());
        _groupPanel.Children.Add(_groupTitle);
        _groupPanel.Children.Add(_groupInfo);
        _groupPanel.Children.Add(_groupEnabled);
        _groupPanel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { toggle, delete } });
        _groupPanel.Children.Add(DashboardStyle.Text("A group is a folder of the routes folder: its sub folders are sub routes. Click a group in the list to open or close it. Add a route while a group is selected to put it inside the group.", 11, false, DashboardStyle.Muted));
        return _groupPanel;
    }

    private void LoadGroup()
    {
        var key = _selectedGroup;
        _groupPanel.IsVisible = key is not null;
        _routeEditor.IsVisible = key is null;
        if (key is null) return;
        var routes = RoutesOfGroup(key);
        _groupTitle.Text = "Group " + key;
        _groupInfo.Text = $"{routes.Count} route(s) · folder {RoutesFolderName()}{key}";
        _groupEnabled.IsChecked = routes.Any(r => r.Enabled);
    }

    private string RoutesFolderName() => (_path is null ? "routes" : Path.GetFileName(MockRouteFolder.FolderFor(_path))) + "/";

    private async Task DeleteGroupAsync()
    {
        if (_selectedGroup is not { } key) return;
        var routes = RoutesOfGroup(key);
        if (routes.Count == 0) return;
        if (!await ConfirmAsync($"Delete the group {key} with its {routes.Count} route(s)? The files are removed when you save.")) return;
        _config.Routes.RemoveAll(routes.Contains);
        _selectedGroup = null; _selected = 0;
        MarkChanged();
    }

    private async Task<bool> ConfirmAsync(string text)
    {
        var yes = false;
        var dialog = new Window { Title = "Mock server", Width = 440, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false };
        var ok = DashboardStyle.Action("Delete", () => { yes = true; dialog.Close(); }, "primary");
        var cancel = DashboardStyle.Action("Cancel", () => dialog.Close());
        dialog.Content = new StackPanel { Margin = new Thickness(18), Spacing = 14, Children =
        {
            new TextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } }
        } };
        await dialog.ShowDialog(this);
        return yes;
    }

    /// <summary>Where the selected route's body is saved, shown under the body box.</summary>
    private void ShowPayloadHint()
    {
        if (CurrentRoute is not { } route) { _payloadHint.Text = ""; return; }
        var relative = Path.GetRelativePath(".", MockRouteFolder.PayloadFile(".", route, _config.Routes)).Replace('\\', '/');
        _payloadHint.Text = string.IsNullOrWhiteSpace(route.Response.BodyFile) ? $"Saved as the file {RoutesFolderName()}{relative}" : $"The body comes from the body file {route.Response.BodyFile}";
    }

    // ---------------------------------------------------------------- the routes folder on disk
    private void StartWatching()
    {
        if (_path is null) return;
        var folder = MockRouteFolder.FolderFor(_path);
        if (_watcher is not null && string.Equals(_watched, folder, StringComparison.OrdinalIgnoreCase)) return;
        _watcher?.Dispose(); _watcher = null; _watched = null;
        if (!Directory.Exists(folder)) return;
        _watched = folder;
        _watcher = new MockRoutesWatcher(folder, () => Dispatcher.UIThread.Post(() => ReloadFromDisk(false)));
    }

    /// <summary>Reads the routes folder again (when a file in it changed, or on the button). Unsaved edits are not thrown away unless asked to.</summary>
    internal void ReloadFromDisk(bool force)
    {
        if (_path is null || !Directory.Exists(MockRouteFolder.FolderFor(_path))) { _status.Text = "There is no routes folder yet: it is made when you save."; return; }
        if (_dirty && !force) { _status.Text = "Files in the routes folder changed, but you have unsaved edits. Save writes yours over them; ⟳ reads the files and drops your edits."; return; }
        var current = CurrentRoute;
        var routes = MockRouteFolder.Read(MockRouteFolder.FolderFor(_path));
        _config.Routes = routes;
        var again = current is null ? -1 : routes.FindIndex(r => PathOf(r) == PathOf(current) && string.Equals(r.Method, current.Method, StringComparison.OrdinalIgnoreCase) && r.Name == current.Name);
        _selected = again >= 0 ? again + 1 : 0; _selectedGroup = null;
        _dirty = false; Title = "Mock server – " + Path.GetFileName(_path);
        RebuildRows(true);
        _status.Text = $"The routes folder changed: {routes.Count} route(s) read.";
    }
}
