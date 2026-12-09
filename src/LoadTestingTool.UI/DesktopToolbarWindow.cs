using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LoadTestingTool.Execution.Desktop;

namespace LoadTestingTool.UI;

/// <summary>A thin always-on-top bar that sits above the program being recorded and follows it: record, stop, pick on screen, step through.</summary>
public sealed class DesktopToolbarWindow : Window
{
    public const int HeightDip = 40;
    private readonly Func<DesktopBounds?> _where;
    private readonly Func<string?>? _target;
    public TextBlock Target { get; } = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.LightGreen, FontSize = 12, Margin = new Thickness(8, 0), Tag = "toolbar-target" };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool _reading;
    private PixelRect _screen = new(0, 0, 1920, 1080);

    public TextBlock Status { get; } = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.White, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Tag = "toolbar-status", Margin = new Thickness(8, 0) };
    public Button Record { get; } = Make("⏺ Record", "toolbar-record", "Start recording what you do in the program");
    public Button Stop { get; } = Make("■ Stop", "toolbar-stop", "Stop recording");
    public Button Pick { get; } = Make("⌖ Pick", "toolbar-pick", "Pick a field on screen and add a check");
    public Button Next { get; } = Make("▶ Next", "toolbar-next", "Step through: do the next action");
    public Button RunAll { get; } = Make("⏩ Run all", "toolbar-run-all", "Step through: do all the remaining actions");
    public Button Actions { get; } = Make("📋 Actions", "toolbar-actions", "Show the recorder window with the list of actions");
    public Button Dismiss { get; } = Make("✕", "toolbar-hide", "Hide this bar");

    private static Button Make(string text, string tag, string tip)
    {
        var b = new Button { Content = text, Tag = tag, Margin = new Thickness(2, 0), Padding = new Thickness(8, 2), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(b, tip);
        return b;
    }

    /// <summary>Where the bar goes: right above the program, as wide as it; when there is no room above (the program is at the top of the screen) inside its top edge.</summary>
    public static PixelRect Place(DesktopBounds app, PixelRect screen, int heightPx)
    {
        var y = app.Y - heightPx;
        if (y < screen.Y) y = Math.Min(app.Y, screen.Bottom - heightPx);
        var x = Math.Clamp(app.X, screen.X - app.Width, screen.Right - 60);
        return new PixelRect(x, y, Math.Max(220, app.Width), heightPx);
    }

    public DesktopToolbarWindow(Func<DesktopBounds?> where, Func<string?>? target = null)
    {
        _where = where;
        _target = target;
        Title = "Recorder bar";
        SystemDecorations = SystemDecorations.None;
        Topmost = true; ShowInTaskbar = false; CanResize = false;
        Height = HeightDip; Width = 640;
        Background = new SolidColorBrush(Color.FromArgb(235, 28, 32, 40));
        Dismiss.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { Record, Stop, Pick, Next, RunAll, Actions } };
        var layout = new DockPanel { LastChildFill = true, Margin = new Thickness(6, 0) };
        DockPanel.SetDock(Dismiss, Dock.Right); layout.Children.Add(Dismiss);
        DockPanel.SetDock(buttons, Dock.Left); layout.Children.Add(buttons);
        DockPanel.SetDock(Target, Dock.Left); layout.Children.Add(Target);
        layout.Children.Add(Status);
        Content = layout;
        _timer.Tick += (_, _) => Follow();
        Opened += (_, _) => { _timer.Start(); Follow(); };
        Closed += (_, _) => _timer.Stop();
    }

    /// <summary>Moves the bar to the program (the program is looked up off the screen thread: asking Windows can take a moment).</summary>
    internal async void Follow()
    {
        if (_reading) return;
        _reading = true;
        try
        {
            string? following = null;
            var found = await Task.Run(() => { try { following = _target?.Invoke(); return _where(); } catch (Exception) { return null; } });
            Target.Text = following is null ? string.Empty : "Following: " + following;
            if (found is not { } app) { if (IsVisible) Hide(); return; }
            _screen = Screens.ScreenFromPoint(new PixelPoint(app.X + app.Width / 2, app.Y + 20))?.Bounds ?? _screen;
            var at = Place(app, _screen, (int)Math.Round(HeightDip * RenderScaling));
            Position = at.Position;
            Width = at.Width / RenderScaling;
            if (!IsVisible) Show();
        }
        finally { _reading = false; }
    }


}
