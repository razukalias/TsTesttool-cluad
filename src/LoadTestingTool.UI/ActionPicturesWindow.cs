using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using System.Text.Json;

namespace LoadTestingTool.UI;

/// <summary>The debug switch "record a picture of every Browser action", per instance name, for this session only (the Config tab and the Data editor's run settings both set it).</summary>
public static class ActionPicturesSetting
{
    private static readonly HashSet<string> On = new(StringComparer.OrdinalIgnoreCase);
    public static bool Get(string instance) { lock (On) return On.Contains(instance); }
    public static void Set(string instance, bool value) { lock (On) { if (value) On.Add(instance); else On.Remove(instance); } }
    public const string Text = "Debug: record a picture of every Browser and Desktop action";
    public const string Tip = "A hidden Browser run saves a picture before every action (red border round the element) and opens a window to browse them while it runs. Slows the run and fills the disk: use few rows. Lasts until the app is closed.";
}

/// <summary>One picture of the action recording: the window as it was before an action, with the action's element outlined in red.</summary>
internal sealed record ActionPicture(string File, string Step, int Action, string Name, string Code, string Url, string Title, bool Bordered, string At);

/// <summary>A row of the recording: its pictures and how its steps stand ("running", "passed", "failed").</summary>
internal sealed class ActionPictureRow
{
    public string Folder { get; init; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Status { get; set; } = "running";
    public string Error { get; set; } = string.Empty;
    public List<ActionPicture> Pictures { get; } = [];

    /// <summary>Reads the rows of a run's recording folder (one folder per row with an index.ndjson). A line that is half written is left for the next read.</summary>
    public static List<ActionPictureRow> Read(string runFolder)
    {
        var rows = new List<ActionPictureRow>();
        if (!Directory.Exists(runFolder)) return rows;
        foreach (var folder in Directory.GetDirectories(runFolder).OrderBy(d => Directory.GetCreationTimeUtc(d)).ThenBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var index = Path.Combine(folder, "index.ndjson");
            var row = new ActionPictureRow { Folder = folder, Label = Path.GetFileName(folder) };
            var running = 0; var failed = false; var passed = 0;
            if (File.Exists(index))
            {
                string[] lines;
                try { using var stream = new FileStream(index, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var reader = new StreamReader(stream); lines = reader.ReadToEnd().Split('\n'); }
                catch (IOException) { rows.Add(row); continue; }
                foreach (var line in lines.Where(l => l.TrimStart().StartsWith('{')))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(line); var r = doc.RootElement;
                        string Get(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
                        switch (Get("kind"))
                        {
                            case "row": row.Label = Get("label"); break;
                            case "step":
                                var status = Get("status");
                                if (status == "running") running++;
                                else { running = Math.Max(0, running - 1); if (status == "failed") { failed = true; row.Error = Get("error"); } else passed++; }
                                break;
                            case "picture":
                                row.Pictures.Add(new ActionPicture(Get("file"), Get("step"), r.TryGetProperty("action", out var a) && a.TryGetInt32(out var n) ? n : 0, Get("name"), Get("code"), Get("url"), Get("title"), r.TryGetProperty("bordered", out var b) && b.ValueKind == JsonValueKind.True, Get("at")));
                                break;
                        }
                    }
                    catch (JsonException) { }
                }
            }
            row.Status = failed ? "failed" : running > 0 || passed == 0 ? "running" : "passed";
            rows.Add(row);
        }
        return rows;
    }
}

/// <summary>
/// Opens when a run that records action pictures starts and shows them while the run goes on: one button per row, previous / next picture, and "Current" that follows the newest one.
/// The run writes the pictures as files (it is another process), this window reads the folder.
/// </summary>
public sealed class ActionPicturesWindow : Window
{
    private readonly string _folder;
    private readonly WrapPanel _rowButtons = new() { Tag = "pictures-rows" };
    private readonly Image _image = new() { Stretch = Stretch.Uniform, Tag = "pictures-image" };
    private readonly TextBlock _caption = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold, Tag = "pictures-caption" };
    private readonly TextBlock _detail = new() { TextWrapping = TextWrapping.Wrap, Opacity = .7, FontSize = 12, Tag = "pictures-detail" };
    private readonly TextBlock _counter = new() { VerticalAlignment = VerticalAlignment.Center, Tag = "pictures-counter" };
    private readonly Button _previous = new() { Content = "◀ Previous", Tag = "pictures-previous" };
    private readonly Button _next = new() { Content = "Next ▶", Tag = "pictures-next" };
    private readonly ToggleButton _follow = new() { Content = "Current (follow the run)", IsChecked = true, Tag = "pictures-follow" };
    private readonly TextBlock _message = new() { Opacity = .7, FontSize = 12, TextWrapping = TextWrapping.Wrap, Tag = "pictures-message" };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private List<ActionPictureRow> _rows = [];
    private string? _selectedFolder;
    private int _index;
    private string _shownFile = string.Empty;

    private readonly string? _switch;
    private readonly Button _pause = new() { Content = "Pause pictures", Tag = "pictures-pause" };
    private readonly Button _stopPictures = new() { Content = "Stop pictures", Tag = "pictures-stop" };
    private readonly TextBlock _switchState = new() { FontSize = 12, Opacity = .75, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Tag = "pictures-switch-state" };

    /// <param name="switchFile">The run's picture switch: with it the panel has Pause / Resume and Stop pictures, which take effect at the next action of every row.</param>
    public ActionPicturesWindow(string runFolder, string title, string? switchFile = null)
    {
        _folder = runFolder;
        _switch = switchFile;
        Title = title; Width = 1100; Height = 800;
        _previous.Click += (_, _) => { _follow.IsChecked = false; _index = Math.Max(0, _index - 1); Show(); };
        _next.Click += (_, _) => { _follow.IsChecked = false; _index++; Show(); };
        _follow.IsCheckedChanged += (_, _) => { if (_follow.IsChecked == true) { _index = int.MaxValue; Show(); } };
        var deleteRow = new Button { Content = "Delete this row's pictures", Tag = "pictures-delete-row" }; deleteRow.Click += (_, _) => DeleteRow();
        var deleteAll = new Button { Content = "Delete all pictures", Tag = "pictures-delete-all" }; deleteAll.Click += (_, _) => DeleteAll();
        var openFolder = new Button { Content = "Open folder", Tag = "pictures-open-folder" }; openFolder.Click += (_, _) => { try { Directory.CreateDirectory(_folder); SystemDefaultFileOpener.Open(_folder); } catch (Exception ex) { _message.Text = ex.Message; } };
        var nav = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6), Children = { _previous, _counter, _next, _follow, deleteRow, deleteAll, openFolder } };
        if (_switch is not null)
        {
            _pause.Click += (_, _) => SetSwitch(!IsOn(), stopped: false);
            _stopPictures.Click += (_, _) => SetSwitch(false, stopped: true);
            nav.Children.Insert(0, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 12, 0), Children = { _pause, _stopPictures, _switchState } });
            ShowSwitch();
        }
        var top = new StackPanel { Margin = new Thickness(12, 10, 12, 0), Spacing = 6, Children = { new TextBlock { Text = "Rows (a colour: running, passed, failed)", Opacity = .7, FontSize = 12 }, _rowButtons, _caption, _detail } };
        var bottom = new StackPanel { Margin = new Thickness(12, 0, 12, 10), Children = { nav, _message } };
        var layout = new DockPanel();
        DockPanel.SetDock(top, Dock.Top); DockPanel.SetDock(bottom, Dock.Bottom);
        layout.Children.Add(top); layout.Children.Add(bottom);
        layout.Children.Add(new Border { Margin = new Thickness(12, 6), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Child = _image });
        Content = layout;
        _timer.Tick += (_, _) => Refresh();
        Opened += (_, _) => { Refresh(); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
        _message.Text = "Waiting for the first action…";
    }

    private bool IsOn() => _switch is not null && File.Exists(_switch) && LoadTestingTool.Execution.PictureSwitch.Parse(File.ReadAllText(_switch)) is { On: true };

    /// <summary>Pause / Resume and Stop: the runner takes no pictures from the next action on (Resume starts again); the pictures taken stay.</summary>
    internal void SetSwitch(bool on, bool stopped)
    {
        if (_switch is null) return;
        try { LoadTestingTool.Execution.PictureSwitch.Write(_switch, on, _folder); }
        catch (Exception ex) { _switchState.Text = "Could not change the pictures: " + ex.Message; return; }
        _stopped = stopped;
        ShowSwitch();
    }

    private bool _stopped;

    private void ShowSwitch()
    {
        var on = IsOn();
        _pause.Content = on ? "Pause pictures" : "Resume pictures";
        _pause.IsVisible = !_stopped;
        _stopPictures.IsVisible = !_stopped;
        _switchState.Text = _stopped ? "Pictures stopped for this run; the ones taken stay here." : on ? "Taking a picture before every action." : "Paused: no pictures until you resume.";
    }

    /// <summary>Reads the folder and redraws: new rows get a button, a followed row jumps to its newest picture.</summary>
    internal void Refresh()
    {
        _rows = ActionPictureRow.Read(_folder);
        if (_selectedFolder is null || !_rows.Any(r => r.Folder == _selectedFolder)) _selectedFolder = _rows.FirstOrDefault()?.Folder;
        _rowButtons.Children.Clear();
        foreach (var row in _rows)
        {
            var color = row.Status == "failed" ? "#C0392B" : row.Status == "passed" ? "#2E8B57" : "#C98A00";
            var button = new Button { Content = $"{row.Label} ({row.Pictures.Count})", Margin = new Thickness(0, 0, 6, 6), Tag = "pictures-row-" + row.Label, Background = new SolidColorBrush(Color.Parse(color)), Foreground = Brushes.White, BorderThickness = new Thickness(row.Folder == _selectedFolder ? 3 : 0), BorderBrush = Brushes.White };
            ToolTip.SetTip(button, row.Error.Length > 0 ? row.Error : row.Status);
            var folder = row.Folder;
            button.Click += (_, _) => { _selectedFolder = folder; _index = _follow.IsChecked == true ? int.MaxValue : 0; Refresh(); };
            _rowButtons.Children.Add(button);
        }
        Show();
    }

    private void Show()
    {
        var row = _rows.FirstOrDefault(r => r.Folder == _selectedFolder);
        var count = row?.Pictures.Count ?? 0;
        if (_follow.IsChecked == true) _index = count - 1;
        _index = Math.Clamp(_index, 0, Math.Max(0, count - 1));
        _previous.IsEnabled = count > 0 && _index > 0; _next.IsEnabled = count > 0 && _index < count - 1;
        _counter.Text = count == 0 ? "no picture yet" : $"{_index + 1} / {count}";
        if (row is null || count == 0) { _image.Source = null; _shownFile = string.Empty; _caption.Text = string.Empty; _detail.Text = string.Empty; _message.Text = _rows.Count == 0 ? "Waiting for the first action…" : string.Empty; return; }
        var picture = row.Pictures[_index];
        _caption.Text = picture.Action > 0 ? $"{row.Label} · {picture.Step} · action {picture.Action}{(picture.Name.Length > 0 ? " " + picture.Name : string.Empty)}" : $"{row.Label} · {picture.Step} · {(picture.Name == "failed" ? "where the step failed" : "the end of the step")}";
        _detail.Text = $"{picture.Code}{(picture.Code.Length > 0 ? "\n" : string.Empty)}{picture.Url}  {picture.Title}  {picture.At}{(picture.Action > 0 && !picture.Bordered ? "  (no element to outline)" : string.Empty)}";
        var path = Path.Combine(row.Folder, picture.File);
        if (path == _shownFile) return;
        try
        {
            using var stream = new MemoryStream(File.ReadAllBytes(path));
            _image.Source = new Bitmap(stream);
            _shownFile = path; _message.Text = string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { _message.Text = $"The picture is not readable: {ex.Message}"; }
    }

    private void DeleteRow()
    {
        var row = _rows.FirstOrDefault(r => r.Folder == _selectedFolder);
        if (row is null) return;
        _image.Source = null; _shownFile = string.Empty;
        try { Directory.Delete(row.Folder, true); _message.Text = $"Deleted the pictures of {row.Label}."; } catch (Exception ex) { _message.Text = $"Could not delete: {ex.Message}"; }
        _selectedFolder = null; Refresh();
    }

    private void DeleteAll()
    {
        _image.Source = null; _shownFile = string.Empty;
        try { if (Directory.Exists(_folder)) foreach (var folder in Directory.GetDirectories(_folder)) Directory.Delete(folder, true); _message.Text = "Deleted all the pictures of this run."; } catch (Exception ex) { _message.Text = $"Could not delete: {ex.Message}"; }
        _selectedFolder = null; Refresh();
    }
}
