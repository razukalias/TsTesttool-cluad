using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using LoadTestingTool.Execution.Desktop;

namespace LoadTestingTool.UI;

/// <summary>What the recorder window needs from the workbook it was opened from (all optional).</summary>
public sealed class DesktopRecorderWorkbook
{
    /// <summary>The request columns a value can come from (the step's own and the shared ones).</summary>
    public Func<IReadOnlyList<string>>? RequestColumns { get; init; }
    /// <summary>(name, recorded value) → true when the request column was added.</summary>
    public Func<string, string, bool>? EnsureRequestColumn { get; init; }
    /// <summary>The variables of the first data row (what Runtime.Text("column") reads while stepping).</summary>
    public Func<Dictionary<string, string?>>? Variables { get; init; }
    /// <summary>The response columns (paths) the step has.</summary>
    public Func<IReadOnlyList<string>>? ResponsePaths { get; init; }
    /// <summary>(verb, path, expected value) → true when the response column was added.</summary>
    public Func<string, string, string, bool>? EnsureAssertColumn { get; init; }
    /// <summary>The workbook's folder: pictures recorded in picture-only programs go to its Baselines folder.</summary>
    public string? Folder { get; init; }
}

/// <summary>
/// Records a Desktop script: start (optionally a program), click through it by hand, stop. Every click on a control of another program becomes an action
/// (the best selector for the control, a Window action when the window changes, Type for text typed into a text box). The Actions tab lists them (edit, reorder,
/// delete, filter, bind values to request columns, pick a control again, step through them); the Script tab is the same as text.
/// </summary>
public sealed partial class DesktopRecorderWindow : Window
{
    private readonly Func<IDesktopDriver> _driverFactory;
    private readonly DesktopRecorderWorkbook? _workbook;
    private readonly DesktopRecorder _recorder = new();
    private readonly TextBox _program = new() { Watermark = "Program to start (optional), e.g. C:\\Windows\\System32\\calc.exe", Tag = "desktop-program", MinWidth = 420 };
    private readonly Button _start = new() { Content = "● Start recording", Tag = "desktop-start" };
    private readonly Button _stop = new() { Content = "■ Stop", Tag = "desktop-stop", IsEnabled = false };
    private readonly Button _use = new() { Content = "Use script", Tag = "desktop-use", IsEnabled = false };
    private readonly TextBox _script = new() { AcceptsReturn = true, FontFamily = "Consolas,Menlo,monospace", MinHeight = 220, Tag = "desktop-script" };
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Tag = "desktop-status" };
    private static readonly (string Name, int Key)[] PickKeys = [("Right Ctrl", 0xA3), ("Right Shift", 0xA1), ("Pause", 0x13), ("Scroll Lock", 0x91), ("F9", 0x78), ("F12", 0x7B)];
    private readonly ComboBox _pickKey = new() { ItemsSource = PickKeys.Select(k => k.Name).ToList(), SelectedIndex = 0, Tag = "desktop-pick-key", MinWidth = 110 };
    private readonly Button _pickOnScreen = new() { Content = "⌖ Pick on screen", Tag = "desktop-pick-overlay" };
    private readonly Button _freezePick = new() { Content = "❄ Pick frozen (3 s)", Tag = "desktop-pick-frozen" };
    private readonly Button _pickNow = new() { Content = "◎ Pick a control (3 s)", Tag = "desktop-pick-now" };
    private readonly Button _stepThrough = new() { Content = "▶ Step through", Tag = "desktop-step-through" };
    private readonly StackPanel _pickPanel = new() { Spacing = 6, IsVisible = false, Tag = "desktop-pick" };
    private IDesktopDriver? _driver;
    private IDisposable? _watch;
    private IDisposable? _pickWatch;
    private IDisposable? _keysWatch;
    private int _pictureCount;

    /// <summary>A click in a program Windows sees no controls in (Citrix, remote desktop, a drawn program): the word under the pointer and a small picture around it; else the control.</summary>
    private void RecordClick(DesktopRecorder recorder, DesktopClick click)
    {
        if (DesktopAppInfo.Detect(click.ClassName, string.Empty).ControlsVisible || click.ScreenX < 0 || _driver?.CaptureScreen() is not { } shot) { recorder.Add(click); return; }
        string? word = null, file = null;
        try
        {
            var screen = PngImage.Decode(shot);
            int w = 140, h = 44, x = Math.Clamp(click.ScreenX - w / 2, 0, Math.Max(0, screen.Width - w)), y = Math.Clamp(click.ScreenY - h / 2, 0, Math.Max(0, screen.Height - h));
            var crop = screen.Crop(x, y, Math.Min(w, screen.Width), Math.Min(h, screen.Height));
            if (_workbook?.Folder is { } folder)
            {
                var baselines = Path.Combine(folder, "Baselines"); Directory.CreateDirectory(baselines);
                file = $"click-{DateTime.Now:yyyyMMdd-HHmmss}-{++_pictureCount}.png";
                File.WriteAllBytes(Path.Combine(baselines, file), crop.Encode());
            }
            try { word = DesktopOcr.Read(crop.Encode()).Words.FirstOrDefault(o => o.X <= w / 2 && o.X + o.Width >= w / 2 && o.Y <= h / 2 && o.Y + o.Height >= h / 2)?.Text; } catch (Exception) { }
        }
        catch (Exception) { }
        recorder.AddPictureClick(click.WindowTitle, word, file);
    }
    private bool _recording;

    public DesktopRecorderWindow(string? existingScript = null, Func<IDesktopDriver>? driverFactory = null, DesktopRecorderWorkbook? workbook = null)
    {
        _driverFactory = driverFactory ?? DesktopDrivers.Factory;
        _workbook = workbook;
        Title = "Record a Desktop step";
        Width = 1000; Height = 700;
        _script.Text = existingScript ?? string.Empty;
        _status.Text = "Press Start first (a program can be started for you), then click through the program; to check a field, tap the Pick key once with the pointer on it, or use “Pick a control”. Each click on a control is written as an action; text you type into a text box becomes one Type action when you click on.";
        ToolTip.SetTip(_pickNow, "Press, then put the pointer on the field in the program: after 3 seconds the control under the pointer is picked. No key needed.");
        ToolTip.SetTip(_pickKey, "The key that picks the control under the pointer while recording (nothing is clicked). Choose one the program you test does not use.");
        ToolTip.SetTip(_stepThrough, "Do the actions one at a time in the real program (Next, Retry, Skip), and record new actions from any point.");
        ToolTip.SetTip(_pickOnScreen, "Frames the field under the pointer over the program; a left click picks it (the program gets no click). A shows every field, Esc cancels.");
        _pickOnScreen.Click += async (_, _) => await PickOnScreenAsync();
        InitToolbar();
        _status.PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty) Dispatcher.UIThread.Post(RefreshBar); };
        _pickNow.Click += async (_, _) => await PickAfterDelayAsync(null);
        _stepThrough.Click += async (_, _) => await StartStepThroughAsync();
        _undoPick.Click += (_, _) => UndoPick();
        _freezePick.Click += async (_, _) => await PickOnScreenAsync(delaySeconds: 3);
        ToolTip.SetTip(_freezePick, "For what vanishes when you move the mouse (a tooltip, an open drop-down, a hover menu): open it, then within 3 seconds the screen is taken as it is and you pick on that frozen picture.");
        var buttons = new WrapPanel { Children = { _start, _stop, _use, _stepThrough, _pickOnScreen, _freezePick, _barToggle, _pickNow, _undoPick, new TextBlock { Text = "  Pick key:", VerticalAlignment = VerticalAlignment.Center }, _pickKey } };
        var top = new StackPanel { Spacing = 8, Margin = new Thickness(12) };
        top.Children.Add(_program); top.Children.Add(buttons); top.Children.Add(_status); top.Children.Add(_pickPanel);
        var layout = new DockPanel { Margin = new Thickness(0) };
        DockPanel.SetDock(top, Dock.Top);
        layout.Children.Add(top);
        _script.Margin = new Thickness(12, 0, 12, 12);
        layout.Children.Add(BuildTabs());
        Content = layout;
        SyncFromText();
        _start.Click += (_, _) => Start();
        _stop.Click += (_, _) => Stop();
        _use.Click += (_, _) => { Stop(); Close(Script); };
        _script.TextChanged += (_, _) => _use.IsEnabled = !string.IsNullOrWhiteSpace(_script.Text);
        _use.IsEnabled = !string.IsNullOrWhiteSpace(_script.Text);
        _pickKey.SelectionChanged += (_, _) => { if (_driver is not null && _recording) { StartPickKey(); _status.Text = $"Pick key is now {PickKeyName}."; } };
        Closed += (_, _) => { HideToolbar(); Stop(); EndReplay(closeStarted: true); try { _driver?.Dispose(); } catch (Exception) { } _driver = null; };
    }

    public string Script => _script.Text ?? string.Empty;

    private IDesktopDriver EnsureDriver() => _driver ??= _driverFactory();

    internal void Start()
    {
        try
        {
            EnsureDriver();
            var program = _program.Text?.Trim() ?? string.Empty;
            if (program.Length > 0 && !_actions.Any(a => a.Kind == "launch"))
            {
                _driver!.Launch(program, string.Empty, string.Empty);
                _actions.Insert(0, new DesktopAction("launch", Value: program));
                if (_insertAt is { } at) _insertAt = at + 1;
                Changed();
            }
            BeginWatching();
        }
        catch (Exception ex)
        {
            Stop();
            _status.Text = "Cannot record: " + ex.Message;
        }
    }

    private void BeginWatching()
    {
        _watch = _driver!.WatchClicks(click => Dispatcher.UIThread.Post(() => Record(r => RecordClick(r, click))));
        try { _keysWatch = _driver!.WatchShortcuts(keys => Dispatcher.UIThread.Post(() => Record(r => r.AddKeys(keys)))); } catch (NotSupportedException) { }
        _recording = true;
        StartPickKey();
        ShowToolbar();
        _start.IsEnabled = false; _stop.IsEnabled = true;
        _status.Text = $"Recording{(_insertAt is { } at ? $" after action {at}" : string.Empty)}. Click through the program; to check a control, hold the pointer over it and press {PickKeyName} (the program is framed; click the field to check it), or press “Pick a control” and point at it. Press Stop when you are done.";
    }

    internal void Stop()
    {
        var was = _recording;
        try { _watch?.Dispose(); } catch (Exception) { }
        _watch = null;
        try { _keysWatch?.Dispose(); } catch (Exception) { }
        _keysWatch = null;
        try { _pickWatch?.Dispose(); } catch (Exception) { }
        _pickWatch = null;
        _recording = false;
        _pickPanel.IsVisible = false;
        _start.IsEnabled = true; _stop.IsEnabled = false;
        if (!was) return;
        Record(r => r.FlushEdit());
        if (_replayActive) { _step = Math.Clamp(_insertAt ?? _step, 0, _actions.Count); _insertAt = null; ReplayRecordingStopped(); }
        else _insertAt = null;
        _status.Text = "Stopped. Edit the actions if needed, then Use script.";
    }

    private string PickKeyName => PickKeys[Math.Max(0, _pickKey.SelectedIndex)].Name;

    private DesktopPickOverlay? _overlay;
    internal string StatusText => _status.Text ?? string.Empty;

    /// <summary>The pick key: opens the pick overlay over the program (a second press closes it).</summary>
    internal async Task OnPickKey()
    {
        Diag($"pick key {PickKeyName} pressed");
        if (_overlay is { } open) { open.Finish(null); return; }
        await PickOnScreenAsync();
    }

    private static readonly string LogPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "desktop-recorder.log");

    /// <summary>One line in the recorder's log file (what was found, shown, clicked), so a pick that does nothing can be traced.</summary>
    internal void Diag(string line)
    {
        try { System.IO.File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}"); } catch (Exception) { }
    }

    private void StartPickKey()
    {
        try { _pickWatch?.Dispose(); } catch (Exception) { }
        _pickWatch = null;
        try { _pickWatch = _driver?.WatchPicks(_ => Dispatcher.UIThread.Post(async () => await OnPickKey()), PickKeys[Math.Max(0, _pickKey.SelectedIndex)].Key); } catch (NotSupportedException) { }
    }

    /// <summary>A control was picked (null: there was none under the pointer). A re-pick in progress replaces that action's selector; otherwise the checks that fit are offered.</summary>
    internal void OnPicked(DesktopClick? control) => Dispatcher.UIThread.Post(() =>
    {
        if (control is null) { _repick = null; _status.Text = $"Nothing was picked: there is no control of another program under the pointer (is the pointer over this window, or over the desktop?)."; return; }
        if (_repick is { } index && index >= 0 && index < _actions.Count)
        {
            _repick = null;
            var selector = DesktopRecorder.SelectorFor(control);
            if (selector.Length == 0) { _status.Text = "That control has no id, name or class to find it by; try another one."; return; }
            _actions[index] = _actions[index] with { Selector = selector, Raw = string.Empty };
            Changed();
            _status.Text = $"Action {index + 1} now uses {selector}.";
            return;
        }
        ShowPick(control);
    });

    internal Func<IReadOnlyList<DesktopField>, Avalonia.PixelRect, DesktopPickOverlay> OverlayFactory { get; set; } = (fields, area) => new DesktopPickOverlay(fields, area);

    /// <summary>Reads the fields of the program, then shows the overlay; the field that is clicked is picked like with the key.</summary>
    internal async Task PickOnScreenAsync(int? repick = null, int delaySeconds = 0)
    {
        try { EnsureDriver(); } catch (Exception ex) { _status.Text = "Cannot pick: " + ex.Message; return; }
        for (var s = delaySeconds; s > 0; s--) { _status.Text = $"Open what you want to pick (the drop-down, the tooltip) … the screen is taken in {s}"; await Task.Delay(1000); }
        byte[]? screenshot = null;
        try { var d = _driver!; screenshot = await Task.Run(() => d.CaptureScreen()); } catch (Exception) { }
        var hint = _actions.LastOrDefault(a => a.Kind == "window")?.Value;
        Diag($"pick on screen: target {_driver!.TargetDescription() ?? "none"}, window hint '{hint}'");
        _status.Text = "Reading the fields of the program …";
        IReadOnlyList<DesktopField> fields;
        try { var driver = _driver!; fields = await Task.Run(() => driver.ListFields(hint)); }
        catch (Exception ex) { _status.Text = "Cannot pick on screen: " + ex.Message; return; }
        Diag($"pick on screen: {fields.Count} fields found");
        if (fields.Count <= 2 && screenshot is not null) fields = [.. fields, .. WordFields(screenshot, hint)];   // a program Windows sees no controls in: the words on its screen
        if (fields.Count == 0) { _status.Text = "No program window with fields was found. Start the program first (or use the Start button with its path)."; return; }
        _repick = repick;
        var screens = Screens.All;
        var area = screens.Count == 0 ? new Avalonia.PixelRect(0, 0, 1920, 1080)
            : new Avalonia.PixelRect(screens.Min(sc => sc.Bounds.X), screens.Min(sc => sc.Bounds.Y), screens.Max(sc => sc.Bounds.Right) - screens.Min(sc => sc.Bounds.X), screens.Max(sc => sc.Bounds.Bottom) - screens.Min(sc => sc.Bounds.Y));
        var overlay = OverlayFactory(fields, area);
        overlay.OffersChecks = repick is null;
        overlay.ResponseAvailable = _workbook?.EnsureAssertColumn is not null;
        overlay.ResponsePaths = _workbook?.ResponsePaths?.Invoke() ?? [];
        overlay.RequestAvailable = _workbook?.EnsureRequestColumn is not null;
        overlay.Screenshot = screenshot;
        overlay.WindowTitle = hint;
        try { overlay.WindowOrigin = _driver!.WindowBounds(hint); } catch (Exception) { }
        overlay.ScreenName = _workbook?.Folder is null ? null : new string((hint ?? "Screen").Where(char.IsLetterOrDigit).Take(24).ToArray()) is { Length: > 0 } sn ? sn : "Screen";
        overlay.Done += (field, picked, choice) =>
        {
            _overlay = null;
            Diag(field is null ? "pick on screen: cancelled" : $"pick on screen: field at {field.X},{field.Y} {field.Width}x{field.Height}, check {(choice?.Line ?? "not yet chosen")}");
            Dispatcher.UIThread.Post(() =>
            {
                Activate();
                if (field is null) { _repick = null; _status.Text = "Picking cancelled."; return; }
                if (choice is not null && picked is not null) { Apply(picked, choice); return; }
                DesktopClick? control = picked;
                if (control is null) { try { control = field.Describe(); } catch (Exception) { } }
                OnPicked(control);
            });
        };
        if (delaySeconds > 0) overlay.Opened += (_, _) => overlay.Freeze(true);
        _status.Text = "Move over the program and click the field, then choose a check or an action (↑↓←→ Tab other fields, Shift+click several, drag an area, F2 frozen picture, / search, Esc cancel).";
        _overlay = overlay;
        Diag($"pick on screen: overlay shown over {area.X},{area.Y} {area.Width}x{area.Height}");
        try { overlay.Show(); } catch (Exception ex) { _overlay = null; _repick = null; _status.Text = "Cannot show the pick overlay: " + ex.Message; }
    }

    /// <summary>Writes the chosen check; one judged by a response column also makes the column (with the checked text as its expected value).</summary>
    internal void Apply(DesktopClick control, DesktopPickChoice choice)
    {
        if (choice.CopyText is { } copy)
        {
            _ = Clipboard?.SetTextAsync(copy);
            _status.Text = "Copied: " + copy;
            return;
        }
        var notes = new List<string>();
        if (choice.SaveScreen is { } save)
        {
            if (_workbook?.Folder is not { } folder) { _status.Text = "Saving a screen control needs the recorder opened from the step (the workbook folder)."; return; }
            try { DesktopScreens.Load(folder).Save(save.Screen, save.Control, save.Selector, control.WindowTitle); }
            catch (Exception ex) { _status.Text = "Cannot save the screen control: " + ex.Message; return; }
            notes.Add($"saved as @{save.Screen}.{save.Control} in {DesktopScreens.FileName}");
        }
        var asserts = choice.Asserts.ToList();
        if (choice.Verb is not null && choice.Path is not null) asserts.Insert(0, (choice.Verb, choice.Path, choice.Expected ?? string.Empty));
        if (_workbook?.EnsureAssertColumn is { } ensure)
            foreach (var (verb, path, expected) in asserts) notes.Add(ensure(verb, path, expected) ? $"new response column {path}" : $"response column {path}");
        if (_workbook?.EnsureRequestColumn is { } request)
            foreach (var (name, value) in choice.Requests) notes.Add(request(name, value) ? $"new request column {name}" : $"request column {name}");
        var lines = choice.Lines.ToList();
        if (lines.Count > 0)
        {
            _beforePick = Script;
            Record(r => { foreach (var line in lines) r.AddLine(control, line); });
            _undoPick.IsVisible = true;
        }
        _status.Text = (lines.Count == 0 ? string.Empty : "Added: " + (lines.Count == 1 ? lines[0] : $"{lines.Count} lines")) + (notes.Count > 0 ? $" ({string.Join(", ", notes)})" : string.Empty);
    }

    /// <summary>The words OCR reads on the screen, as fields that can be picked (ocr=word), for programs that show only a picture.</summary>
    private static IReadOnlyList<DesktopField> WordFields(byte[] screenshot, string? window)
    {
        try
        {
            var words = DesktopOcr.Read(screenshot).Words;
            return words.Where(w => w.Text.Trim().Length > 1).Take(400).Select(w =>
            {
                var click = new DesktopClick(window ?? string.Empty, string.Empty, w.Text.Trim(), string.Empty, "ScreenText", w.Text.Trim());
                return new DesktopField(w.X, w.Y, w.Width, w.Height, () => click);
            }).ToList();
        }
        catch (Exception) { return []; }   // no OCR data on this computer
    }

    private string? _beforePick;
    private readonly Button _undoPick = new() { Content = "↶ Undo the last pick", Tag = "desktop-undo-pick", IsVisible = false };

    /// <summary>Takes back what the last pick wrote (the script as it was before it).</summary>
    internal void UndoPick()
    {
        if (_beforePick is null) return;
        _script.Text = _beforePick; _beforePick = null;
        SyncFromText();
        _undoPick.IsVisible = false;
        _status.Text = "The last pick was taken back.";
    }

    private async Task PickAfterDelayAsync(int? repick)
    {
        try { EnsureDriver(); } catch (Exception ex) { _status.Text = "Cannot pick: " + ex.Message; return; }
        _repick = repick;
        for (var s = 3; s > 0; s--) { _status.Text = $"Put the pointer on the field … picking in {s}"; await Task.Delay(1000); }
        try { OnPicked(_driver?.DescribeUnderPointer()); } catch (Exception ex) { _repick = null; _status.Text = "Cannot pick: " + ex.Message; }
    }

    /// <summary>The control the person pointed at: what it is, the text to check (editable) and one button per check that can be written for it.</summary>
    internal void ShowPick(DesktopClick control)
    {
        var selector = DesktopRecorder.SelectorFor(control);
        _pickPanel.Children.Clear();
        if (selector.Length == 0) { _pickPanel.Children.Add(new TextBlock { Text = "That control has no id, name or class to find it by; try another one." }); _pickPanel.IsVisible = true; return; }
        _pickPanel.Children.Add(new TextBlock { Text = $"Picked {control.ControlType} “{(control.Name.Length > 0 ? control.Name : control.AutomationId)}” in {control.WindowTitle}   ({selector})", FontWeight = Avalonia.Media.FontWeight.SemiBold, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        var text = new TextBox { Text = control.Text, Watermark = "Text to check", Tag = "desktop-pick-text", MinWidth = 300 };
        var name = new TextBox { Text = DesktopPickChoices.DefaultName(control), Watermark = "name of the field (response column / picture)", Tag = "desktop-pick-name", MinWidth = 300 };
        var choices = new WrapPanel();
        void Build()
        {
            choices.Children.Clear();
            foreach (var (_, label, choice) in DesktopPickChoices.For(control, name.Text ?? string.Empty, text.Text, _workbook?.EnsureAssertColumn is not null))
            {
                var chosen = choice;
                var button = new Button { Content = label, Tag = "desktop-pick-option", Margin = new Thickness(0, 0, 6, 6) };
                button.Click += (_, _) => { Apply(control, chosen); _pickPanel.IsVisible = false; };
                choices.Children.Add(button);
            }
            var cancel = new Button { Content = "Cancel", Tag = "desktop-pick-cancel" };
            cancel.Click += (_, _) => _pickPanel.IsVisible = false;
            choices.Children.Add(cancel);
        }
        text.TextChanged += (_, _) => Build();
        name.TextChanged += (_, _) => Build();
        Build();
        _pickPanel.Children.Add(name);
        _pickPanel.Children.Add(text);
        _pickPanel.Children.Add(choices);
        _pickPanel.IsVisible = true;
    }
}
