using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace LoadTestingTool.UI;

/// <summary>The small always-on-top control of the step-through: it sits beside the program while the actions are done one at a time.</summary>
public sealed class DesktopReplayWindow : Window
{
    private readonly TextBlock _info = new() { FontWeight = Avalonia.Media.FontWeight.SemiBold, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Tag = "replay-info" };
    private readonly TextBlock _message = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Foreground = Avalonia.Media.Brushes.IndianRed, Tag = "replay-message" };
    private readonly Button _next = Make("Next ▶", "replay-next", "Do this action and stop at the next one");
    private readonly Button _all = Make("Run all ⏩", "replay-all", "Do all the remaining actions; stops where one fails");
    private readonly Button _retry = Make("Retry ↻", "replay-retry", "Do the failed action again");
    private readonly Button _skip = Make("Skip ⤼", "replay-skip", "Leave this action out of this run and go to the next");
    private readonly Button _record = Make("● Record from here", "replay-record", "Record new actions before this one: click through the program yourself");
    private readonly Button _recordDrop = Make("● Record here, delete the rest", "replay-record-drop", "Record from here and remove this action and all the ones after it");
    private readonly Button _deleteRest = Make("🗑 Delete the rest", "replay-delete-rest", "Remove this action and the ones after it (press twice)");
    private readonly Button _close = Make("Close", "replay-close", "End the step-through (the program it started is closed)");
    private bool _armed;

    public event Action? NextClicked, AllClicked, RetryClicked, SkipClicked, RecordClicked, RecordDropClicked, DeleteRestClicked, CloseClicked;

    private static Button Make(string text, string tag, string tip) { var b = new Button { Content = text, Tag = tag, Margin = new Thickness(0, 0, 6, 6) }; ToolTip.SetTip(b, tip); return b; }

    public DesktopReplayWindow()
    {
        Title = "Step through";
        Width = 560; Height = 230;
        Topmost = true;
        _next.Click += (_, _) => NextClicked?.Invoke();
        _all.Click += (_, _) => AllClicked?.Invoke();
        _retry.Click += (_, _) => RetryClicked?.Invoke();
        _skip.Click += (_, _) => SkipClicked?.Invoke();
        _record.Click += (_, _) => RecordClicked?.Invoke();
        _recordDrop.Click += (_, _) => RecordDropClicked?.Invoke();
        _deleteRest.Click += (_, _) => { if (_armed) { _armed = false; DeleteRestClicked?.Invoke(); } else { _armed = true; _deleteRest.Content = "Click again: delete"; } };
        _close.Click += (_, _) => { CloseClicked?.Invoke(); Close(); };
        Closing += (_, _) => CloseClicked?.Invoke();
        var buttons = new WrapPanel { Children = { _next, _all, _retry, _skip, _record, _recordDrop, _deleteRest, _close } };
        Content = new StackPanel { Margin = new Thickness(12), Spacing = 6, Children = { _info, _message, buttons } };
    }

    /// <summary>Shows where the step-through is. <paramref name="failed"/>: the last action went wrong (Retry/Skip are offered); <paramref name="finished"/>: no action is left; <paramref name="recording"/>: the person is recording.</summary>
    public void Show(string info, string message, bool failed, bool finished, bool recording, int restCount)
    {
        _armed = false;
        _info.Text = info; _message.Text = message;
        _next.IsEnabled = !failed && !finished && !recording;
        _all.IsEnabled = !failed && !finished && !recording;
        _retry.IsEnabled = failed && !recording;
        _skip.IsEnabled = failed && !recording;
        _record.IsEnabled = !recording;
        _recordDrop.IsEnabled = !recording && restCount > 0;
        _deleteRest.IsEnabled = !recording && restCount > 0;
        _deleteRest.Content = restCount > 0 ? $"🗑 Delete the rest ({restCount})" : "🗑 Delete the rest";
    }
}
