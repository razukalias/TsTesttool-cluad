using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LoadTestingTool.Execution.WebFlow;

namespace LoadTestingTool.UI;

/// <summary>How the recorder reaches the workbook: the request columns a value can come from, and the settings and first data row a trial run uses.</summary>
public sealed class WebFlowRecorderWorkbook
{
    public Func<IReadOnlyList<string>>? RequestColumns { get; init; }
    /// <summary>(name, recorded value) → true when the request column was added.</summary>
    public Func<string, string, bool>? EnsureRequestColumn { get; init; }
    public Func<Dictionary<string, string?>>? Variables { get; init; }
    /// <summary>The step's settings (JSON), for the trial run.</summary>
    public Func<string>? Settings { get; init; }
}

/// <summary>Records a web site in a browser and lists the requests it sent: tick the ones the flow needs, bind values to request columns, let values travel from answers to later requests, and try one run.</summary>
public sealed partial class WebFlowRecorderWindow : Window
{
    private readonly WebFlowRecorderWorkbook? _workbook;
    private List<WebFlowEntry> _entries = [];
    private List<WebFlowAction> _actions = [];
    public IReadOnlyList<WebFlowAction> Actions => _actions;
    private readonly Button _savePages = new() { Content = "Save the pages…", Tag = "web-save-pages", IsVisible = false };
    private readonly Dictionary<WebFlowRequest, Dictionary<string, string>> _original = [];
    private int _current = -1;
    private WebFlowRecorder? _recorder;
    private readonly TextBox _url = new() { Watermark = "https://…  the page to start from", MinHeight = 30, Tag = "web-url" };
    private readonly ComboBox _browser = new() { ItemsSource = LoadTestingTool.UI.DataEditor.BrowserRecorderWindow.Choices, SelectedIndex = 0, MinWidth = 110, Tag = "web-browser" };
    private readonly Button _start = new() { Content = "● Record", Tag = "web-start" };
    private readonly Button _stop = new() { Content = "■ Stop", Tag = "web-stop", IsEnabled = false };
    private readonly Button _import = new() { Content = "Import HAR…", Tag = "web-import" };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Tag = "web-status", FontSize = 12 };
    private readonly TextBox _filter = new() { Watermark = "Filter: text & text", MinWidth = 220, MinHeight = 28, Tag = "web-filter" };
    private readonly CheckBox _showHidden = new() { Content = "Also show left-out requests", Tag = "web-show-hidden" };
    private readonly Button _correlate = new() { Content = "Find values", Tag = "web-correlate" };
    private readonly Button _recordAgain = new() { Content = "Record again to compare", Tag = "web-record-again" };
    private readonly Button _compareHar = new() { Content = "Compare with a HAR…", Tag = "web-compare-har" };
    private readonly TextBlock _info = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = Brushes.Gray, Tag = "web-info" };
    private readonly StackPanel _list = new() { Spacing = 1, Tag = "web-list" };
    private readonly StackPanel _detail = new() { Spacing = 6, Tag = "web-detail", IsVisible = false };
    private readonly Button _try = new() { Content = "Try one run", Tag = "web-try" };
    private readonly Button _stepThrough = new() { Content = "Step through…", Tag = "web-step" };
    private readonly Button _use = new() { Content = "Use as the step's requests", Tag = "web-use", IsEnabled = false };
    private readonly TextBox _tryResult = new() { IsReadOnly = true, AcceptsReturn = true, MinHeight = 0, IsVisible = false, FontFamily = new FontFamily("Cascadia Mono,Consolas,monospace"), FontSize = 12, Tag = "web-try-result" };

    public IReadOnlyList<WebFlowEntry> Entries => _entries;
    public int Current => _current;

    public WebFlowRecorderWindow(string? existingFlow = null, WebFlowRecorderWorkbook? workbook = null, bool startRecording = false)
    {
        _workbook = workbook;
        Title = "Record a web site";
        Width = 1100; Height = 780;
        _status.Text = "Press Record, click through the site in the browser, then press Stop here. Pictures, fonts, analytics and the Windows sign-in are hidden.";
        if (!string.IsNullOrWhiteSpace(existingFlow))
        {
            try { Load(WebFlowDefinition.Parse(existingFlow).Requests.Select(r => new WebFlowEntry { Request = r, Keep = true })); _status.Text = $"{_entries.Count} recorded requests. Record again to replace them, or edit them here."; }
            catch (Exception ex) { _status.Text = "The recorded requests could not be read: " + ex.Message; }
        }
        _filter.TextChanged += (_, _) => Render();
        _showHidden.IsCheckedChanged += (_, _) => Render();
        ToolTip.SetTip(_showHidden, "The recorder leaves out what a flow rarely needs: pictures, fonts, style files, tracking and analytics. Tick this to see them in the list (the reason is shown in brackets) and tick any you want to keep.");
        _savePages.Click += async (_, _) => await SaveAllPagesAsync();
        ToolTip.SetTip(_savePages, "Saves the page as it looked after each action, one .html file per action, in a folder you choose.");
        _correlate.Click += (_, _) => FindValues();
        _recordAgain.Click += async (_, _) => await RecordAgainAsync();
        _compareHar.Click += async (_, _) => await CompareHarAsync();
        ToolTip.SetTip(_recordAgain, "Record the same flow once more. What differs between the two recordings (tokens, ids, times) is what a replay must not send as recorded: it is taken from an earlier answer, made fresh ({{$guid}}, {{$timestamp}} …), or listed for you. A page title that differs is not checked.");
        ToolTip.SetTip(_compareHar, "The same with a second recording saved as a HAR file.");
        _start.Click += async (_, _) => await StartAsync();
        _stop.Click += async (_, _) => await StopAsync();
        _import.Click += async (_, _) => await ImportAsync();
        _try.Click += async (_, _) => await TryOnceAsync();
        _stepThrough.Click += async (_, _) => await StepThroughAsync();
        ToolTip.SetTip(_stepThrough, "Sends the ticked requests one by one: after each you see what was sent, what came back and which values were taken out.");
        _use.Click += (_, _) => Close(FlowJson());
        ToolTip.SetTip(_correlate, "Looks for values of a later request (a token, an id) that were in the answer of an earlier one, and makes the earlier request take them out.");
        ToolTip.SetTip(_try, "Sends the ticked requests once, as one user, and shows the answer of each.");
        ToolTip.SetTip(_import, "Reads a HAR file saved from a browser's developer tools (Network, Save all as HAR) instead of recording.");
        var top = new WrapPanel { Margin = new Thickness(0, 0, 0, 6), Children = { _url, _browser, _start, _stop, _import } };
        _url.Width = 360;
        var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 6), Children = { _filter, _showHidden, _correlate, _recordAgain, _compareHar, _savePages, _info } };
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _stepThrough, _try, _use } };
        var cancel = new Button { Content = "Cancel", Tag = "web-cancel" };
        cancel.Click += (_, _) => Close(null);
        bottom.Children.Add(cancel);
        var header = new StackPanel { Margin = new Thickness(12), Spacing = 4, Children = { top, _status, filters } };
        var footer = new StackPanel { Margin = new Thickness(12), Spacing = 6, Children = { _tryResult, bottom } };
        var body = new StackPanel { Margin = new Thickness(12, 0), Spacing = 8, Children = { _list, _detail } };
        var layout = new DockPanel();
        DockPanel.SetDock(header, Dock.Top); DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(header); layout.Children.Add(footer);
        layout.Children.Add(new ScrollViewer { Content = body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto });
        Content = layout;
        Closed += (_, _) => { try { _ = _recorder?.DisposeAsync(); } catch (Exception) { } };
        Render();
        if (startRecording) Opened += async (_, _) => { if (_entries.Count == 0 && !string.IsNullOrWhiteSpace(_url.Text)) await StartAsync(); };
    }

    // ---- recording --------------------------------------------------------------------------------------------------------------------------------------------

    private async Task StartAsync()
    {
        try
        {
            _recorder = new WebFlowRecorder();
            _recorder.Counted += n => Dispatcher.UIThread.Post(() => _status.Text = $"Recording: {n} requests so far. Press Stop here when you are done.");
            // the page's own message boxes (alert, "Do you want to…?") are shown to the person; the answer goes to the page, so the button does what it would do in a normal browser
            _recorder.AskDialog = (kind, message, text) => Dispatcher.UIThread.InvokeAsync(() => PageDialogWindow.AskAsync(this, kind, message, text));
            _recorder.DialogAnswered += (kind, message, accepted) => Dispatcher.UIThread.Post(() => _status.Text = $"The page showed a {kind} box (\"{(message.Length > 60 ? message[..57] + "…" : message)}\"): you answered {(accepted ? "OK" : "Cancel")}.");
            _recorder.Closed += () => Dispatcher.UIThread.Post(async () => { if (_recorder is not null) { _status.Text = "The browser was closed."; await StopAsync(); } });
            _start.IsEnabled = false; _stop.IsEnabled = true; _import.IsEnabled = false;
            _status.Text = "Opening the browser …";
            await _recorder.StartAsync(_url.Text?.Trim() ?? string.Empty, _browser.SelectedItem as string ?? "default");
            _status.Text = "Recording: click through the site in the browser, then press Stop here.";
        }
        catch (Exception ex)
        {
            _status.Text = "Cannot record: " + ex.Message;
            _recorder = null; _start.IsEnabled = true; _stop.IsEnabled = false; _import.IsEnabled = true;
        }
    }

    private async Task StopAsync()
    {
        if (_recorder is not { } recorder) return;
        _recorder = null;
        _status.Text = "Reading what the browser sent …";
        var entries = await recorder.StopAsync();
        _start.IsEnabled = true; _stop.IsEnabled = false; _import.IsEnabled = true;
        if (_comparing) { _comparing = false; CompareWith(entries); return; }   // the second recording only teaches what changes
        Load(entries);
        _actions = recorder.Actions.ToList();
        Render();
        var found = WebFlowHar.Correlate(_entries);
        Render();
        _status.Text = $"{_entries.Count(e => e.Keep)} requests kept, {_entries.Count(e => !e.Keep)} hidden." + (found.Count > 0 ? $" {found.Count} value{(found.Count == 1 ? "" : "s")} found that travel between requests: " + string.Join("; ", found.Take(4)) + (found.Count > 4 ? " …" : string.Empty) : " Press Find values to look for values that travel between requests.") + (UnexplainedCount > 0 ? $" ⚠ {UnexplainedCount} value{(UnexplainedCount == 1 ? "" : "s")} look made up by the page; a replay cannot send those." : string.Empty);
    }

    private async Task ImportAsync()
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions { Title = "Open a HAR file", AllowMultiple = false, FileTypeFilter = [new Avalonia.Platform.Storage.FilePickerFileType("HAR") { Patterns = ["*.har", "*.json"] }] });
            if (files.Count == 0) return;
            await using var stream = await files[0].OpenReadAsync();
            using var reader = new StreamReader(stream);
            ImportHar(await reader.ReadToEndAsync());
        }
        catch (Exception ex) { _status.Text = "Cannot read that file: " + ex.Message; }
    }

    public void ImportHar(string har)
    {
        Load(WebFlowHar.Parse(har));
        var found = WebFlowHar.Correlate(_entries);
        Render();
        _status.Text = $"{_entries.Count(e => e.Keep)} requests kept, {_entries.Count(e => !e.Keep)} hidden, {found.Count} value{(found.Count == 1 ? "" : "s")} found that travel between requests.";
    }

    public void Load(IEnumerable<WebFlowEntry> entries)
    {
        _entries = entries.ToList();
        _actions = [];
        for (var i = 0; i < _entries.Count; i++) if (_entries[i].Request.Name.Length == 0) _entries[i].Request.Name = $"{i + 1} {_entries[i].Request.Method} {WebFlowHar.PathOf(_entries[i].Request.Url)}";
        _current = -1; _original.Clear();
        Render();
    }

    /// <summary>Looks for values that were in an earlier answer and are sent again; returns how many were found.</summary>
    public int FindValues()
    {
        var found = WebFlowHar.Correlate(_entries);
        Render();
        _status.Text = found.Count == 0 ? "No values were found that travel between requests (the answers need to be in the recording)." : $"{found.Count} value{(found.Count == 1 ? "" : "s")} found: " + string.Join("; ", found.Take(6)) + (found.Count > 6 ? " …" : string.Empty);
        return found.Count;
    }

    /// <summary>The ticked requests as the flow file the step runs.</summary>
    public string FlowJson() => WebFlowHar.ToFlow(_entries, _actions).ToJson();

    // ---- record twice and compare ------------------------------------------------------------------------------------------------------------------------------

    private bool _comparing;

    /// <summary>Records the same flow a second time; when it stops, the two recordings are compared instead of the second replacing the first.</summary>
    private async Task RecordAgainAsync()
    {
        if (_entries.Count == 0) { _status.Text = "Record (or import) the flow first, then record it again to compare."; return; }
        _comparing = true;
        _status.Text = "Do the same as before in the browser (the same clicks, another user or the same), then press Stop: the two recordings are compared.";
        await StartAsync();
    }

    private async Task CompareHarAsync()
    {
        if (_entries.Count == 0) { _status.Text = "Record (or import) the flow first, then compare it with a second HAR of the same flow."; return; }
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions { Title = "Open the second recording (HAR)", AllowMultiple = false, FileTypeFilter = [new Avalonia.Platform.Storage.FilePickerFileType("HAR") { Patterns = ["*.har", "*.json"] }] });
            if (files.Count == 0) return;
            await using var stream = await files[0].OpenReadAsync();
            using var reader = new StreamReader(stream);
            CompareWith(WebFlowHar.Parse(await reader.ReadToEndAsync()));
        }
        catch (Exception ex) { _status.Text = "Cannot read that file: " + ex.Message; }
    }

    /// <summary>Compares the flow with a second recording of it: what changes between the two is taken from an answer, made fresh, or listed.</summary>
    public IReadOnlyList<string> CompareWith(List<WebFlowEntry> second)
    {
        var (report, _) = WebFlowCompare.Apply(_entries, second);
        Render();
        _status.Text = "Compared with the second recording: " + string.Join("  ·  ", report.Take(8)) + (report.Count > 8 ? $"  · +{report.Count - 8} more" : string.Empty);
        _tryResult.Text = "Record twice and compare\n\n" + string.Join("\n", report);
        _tryResult.IsVisible = true;
        return report;
    }
}
