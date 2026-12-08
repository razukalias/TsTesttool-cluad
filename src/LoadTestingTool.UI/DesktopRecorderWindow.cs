using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using LoadTestingTool.Execution.Desktop;

namespace LoadTestingTool.UI;

/// <summary>
/// Records a Desktop script: start (optionally a program), click through it by hand, stop. Every click on a control of another program becomes a line of the script
/// (the best selector for the control, a Window line when the window changes, Fill for text typed into a text box). The lines can be edited before the script is used.
/// </summary>
public sealed class DesktopRecorderWindow : Window
{
    private readonly Func<IDesktopDriver> _driverFactory;
    private readonly DesktopRecorder _recorder = new();
    private readonly TextBox _program = new() { Watermark = "Program to start (optional), e.g. C:\\Windows\\System32\\calc.exe", Tag = "desktop-program", MinWidth = 420 };
    private readonly Button _start = new() { Content = "● Start recording", Tag = "desktop-start" };
    private readonly Button _stop = new() { Content = "■ Stop", Tag = "desktop-stop", IsEnabled = false };
    private readonly Button _use = new() { Content = "Use script", Tag = "desktop-use", IsEnabled = false };
    private readonly TextBox _script = new() { AcceptsReturn = true, FontFamily = "Consolas,Menlo,monospace", MinHeight = 220, Tag = "desktop-script" };
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Tag = "desktop-status" };
    private IDesktopDriver? _driver;
    private IDisposable? _watch;
    private IDisposable? _pickWatch;
    private static readonly (string Name, int Key)[] PickKeys = [("Pause", 0x13), ("Scroll Lock", 0x91), ("F9", 0x78), ("F8", 0x77), ("F12", 0x7B)];
    private readonly ComboBox _pickKey = new() { ItemsSource = PickKeys.Select(k => k.Name).ToList(), SelectedIndex = 0, Tag = "desktop-pick-key", MinWidth = 110 };
    private readonly Button _pickNow = new() { Content = "◎ Pick a control (3 s)", Tag = "desktop-pick-now", IsEnabled = false };
    private readonly StackPanel _pickPanel = new() { Spacing = 6, IsVisible = false, Tag = "desktop-pick" };

    public DesktopRecorderWindow(string? existingScript = null, Func<IDesktopDriver>? driverFactory = null)
    {
        _driverFactory = driverFactory ?? DesktopDrivers.Factory;
        Title = "Record a Desktop step";
        Width = 720; Height = 520;
        _script.Text = existingScript ?? string.Empty;
        _status.Text = "Start (a program can be started for you), then click through the program. Each click on a control is written as a line; text you type into a text box becomes one Fill line when you click on.";
        ToolTip.SetTip(_pickNow, "Press, then put the pointer on the field in the program: after 3 seconds the control under the pointer is picked. No key needed.");
        ToolTip.SetTip(_pickKey, "The key that picks the control under the pointer while recording (nothing is clicked). Choose one the program you test does not use.");
        _pickNow.Click += async (_, _) => await PickAfterDelayAsync();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _start, _stop, _use, _pickNow, new TextBlock { Text = "Pick key:", VerticalAlignment = VerticalAlignment.Center }, _pickKey } };
        var top = new StackPanel { Spacing = 8, Margin = new Thickness(12) };
        top.Children.Add(_program); top.Children.Add(buttons); top.Children.Add(_status); top.Children.Add(_pickPanel);
        var layout = new DockPanel { Margin = new Thickness(0) };
        DockPanel.SetDock(top, Dock.Top);
        layout.Children.Add(top);
        _script.Margin = new Thickness(12, 0, 12, 12);
        layout.Children.Add(_script);
        Content = layout;
        _start.Click += (_, _) => Start();
        _stop.Click += (_, _) => Stop();
        _use.Click += (_, _) => { Stop(); Close(_script.Text); };
        _script.TextChanged += (_, _) => _use.IsEnabled = !string.IsNullOrWhiteSpace(_script.Text);
        _use.IsEnabled = !string.IsNullOrWhiteSpace(_script.Text);
        _pickKey.SelectionChanged += (_, _) => { if (_driver is not null) { StartPickKey(); _status.Text = $"Pick key is now {PickKeyName}."; } };
        Closed += (_, _) => Stop();
    }

    public string Script => _script.Text ?? string.Empty;

    internal void Start()
    {
        try
        {
            _driver = _driverFactory();
            var program = _program.Text?.Trim() ?? string.Empty;
            if (program.Length > 0) { _driver.Launch(program, string.Empty, string.Empty); _recorder.Program = program; }
            _watch = _driver.WatchClicks(click => Dispatcher.UIThread.Post(() => { _recorder.Add(click); ShowLines(); }));
            StartPickKey();
            _start.IsEnabled = false; _stop.IsEnabled = true; _pickNow.IsEnabled = true;
            _status.Text = $"Recording. Click through the program; to check a control, hold the pointer over it and press {PickKeyName} (nothing is clicked), or press “Pick a control” and point at it. Press Stop when you are done.";
        }
        catch (Exception ex)
        {
            Stop();
            _status.Text = "Cannot record: " + ex.Message;
        }
    }

    internal void Stop()
    {
        try { _watch?.Dispose(); } catch (Exception) { }
        _watch = null;
        try { _pickWatch?.Dispose(); } catch (Exception) { }
        _pickWatch = null;
        _pickPanel.IsVisible = false;
        try { _driver?.Dispose(); } catch (Exception) { }
        _driver = null;
        _start.IsEnabled = true; _stop.IsEnabled = false; _pickNow.IsEnabled = false;
        if (_recorder.Lines.Count > 0 || !string.IsNullOrEmpty(_recorder.Program)) { _script.Text = _recorder.Script(); _status.Text = "Stopped. Edit the lines if needed, then Use script."; }
    }

    private string PickKeyName => PickKeys[Math.Max(0, _pickKey.SelectedIndex)].Name;

    private void StartPickKey()
    {
        try { _pickWatch?.Dispose(); } catch (Exception) { }
        _pickWatch = null;
        try { _pickWatch = _driver?.WatchPicks(OnPicked, PickKeys[Math.Max(0, _pickKey.SelectedIndex)].Key); } catch (NotSupportedException) { }
    }

    internal void OnPicked(DesktopClick? control) => Dispatcher.UIThread.Post(() =>
    {
        if (control is null) { _status.Text = $"{PickKeyName} was pressed but there is no control of another program under the pointer (is the pointer over this window, or over the desktop?)."; return; }
        ShowPick(control);
    });

    private async Task PickAfterDelayAsync()
    {
        if (_driver is null) return;
        for (var s = 3; s > 0; s--) { _status.Text = $"Put the pointer on the field … picking in {s}"; await Task.Delay(1000); }
        try { OnPicked(_driver?.DescribeUnderPointer()); } catch (Exception ex) { _status.Text = "Cannot pick: " + ex.Message; }
    }

    /// <summary>The control the person pointed at: what it is, the text to check (editable) and one button per check that can be written for it.</summary>
    internal void ShowPick(DesktopClick control)
    {
        var selector = DesktopRecorder.SelectorFor(control);
        _pickPanel.Children.Clear();
        if (selector.Length == 0) { _pickPanel.Children.Add(new TextBlock { Text = "That control has no id, name or class to find it by; try another one." }); _pickPanel.IsVisible = true; return; }
        _pickPanel.Children.Add(new TextBlock { Text = $"Picked {control.ControlType} “{(control.Name.Length > 0 ? control.Name : control.AutomationId)}” in {control.WindowTitle}   ({selector})", FontWeight = Avalonia.Media.FontWeight.SemiBold, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        var text = new TextBox { Text = control.Text, Watermark = "Text to check", Tag = "desktop-pick-text", MinWidth = 300 };
        var choices = new WrapPanel();
        void Build()
        {
            choices.Children.Clear();
            foreach (var (label, line) in DesktopRecorder.AssertionOptions(control, text.Text ?? string.Empty))
            {
                var chosen = line;
                var button = new Button { Content = label, Tag = "desktop-pick-option", Margin = new Thickness(0, 0, 6, 6) };
                button.Click += (_, _) => { _recorder.AddLine(control, chosen); ShowLines(); _pickPanel.IsVisible = false; _status.Text = "Added: " + chosen; };
                choices.Children.Add(button);
            }
            var cancel = new Button { Content = "Cancel", Tag = "desktop-pick-cancel" };
            cancel.Click += (_, _) => _pickPanel.IsVisible = false;
            choices.Children.Add(cancel);
        }
        text.TextChanged += (_, _) => Build();
        Build();
        _pickPanel.Children.Add(text);
        _pickPanel.Children.Add(choices);
        _pickPanel.IsVisible = true;
    }

    private void ShowLines() => _script.Text = _recorder.Preview();
}
