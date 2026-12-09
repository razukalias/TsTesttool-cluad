using Avalonia.Controls;
using Avalonia.Threading;
using LoadTestingTool.Execution.Desktop;

namespace LoadTestingTool.UI;

// The bar over the program: the same buttons as the recorder window, always next to what is being recorded.
public sealed partial class DesktopRecorderWindow
{
    private DesktopToolbarWindow? _toolbar;
    private readonly Button _barToggle = new() { Content = "📌 Bar over the program", Tag = "desktop-toolbar" };

    internal DesktopToolbarWindow? Toolbar => _toolbar;

    private void InitToolbar()
    {
        ToolTip.SetTip(_barToggle, "A thin bar with Record, Stop, Pick, Next and Run all that sits above the program and follows it when you move it.");
        _barToggle.Click += (_, _) => { if (_toolbar is null) ShowToolbar(); else HideToolbar(); };
    }

    private string? ProgramWindowHint() => _actions.LastOrDefault(a => a.Kind == "window")?.Value;

    internal void ShowToolbar()
    {
        if (_toolbar is not null) return;
        try { EnsureDriver(); } catch (Exception ex) { _status.Text = "Cannot show the bar: " + ex.Message; return; }
        var driver = _driver!;
        string? hint = ProgramWindowHint();
        var bar = new DesktopToolbarWindow(() => driver.WindowBounds(ProgramWindowHint()), () => driver.TargetDescription());
        _toolbar = bar;
        bar.Record.Click += (_, _) => { if (!_recording) Start(); };
        bar.Stop.Click += (_, _) => Stop();
        bar.Pick.Click += async (_, _) => await PickOnScreenAsync();
        bar.Next.Click += async (_, _) => { if (!_replayActive) await StartStepThroughAsync(); else await NextAsync(); };
        bar.RunAll.Click += async (_, _) => { if (!_replayActive) await StartStepThroughAsync(); await RunAllAsync(); };
        bar.Actions.Click += (_, _) => { WindowState = WindowState.Normal; Activate(); };
        bar.Closed += (_, _) => { if (ReferenceEquals(_toolbar, bar)) _toolbar = null; _barToggle.Content = "📌 Bar over the program"; };
        _barToggle.Content = "📌 Hide the bar";
        RefreshBar();
        try { bar.Show(); } catch (Exception) { /* no window system (headless tests) */ }
    }

    internal void HideToolbar() { var bar = _toolbar; _toolbar = null; try { bar?.Close(); } catch (Exception) { } _barToggle.Content = "📌 Bar over the program"; }

    /// <summary>Brings the bar's buttons and line in step with what the recorder is doing.</summary>
    private void RefreshBar()
    {
        if (_toolbar is not { } bar) return;
        bar.Record.IsEnabled = !_recording;
        bar.Stop.IsEnabled = _recording;
        bar.Next.IsEnabled = !_recording && _actions.Count > 0 && (!_replayActive || _step < _actions.Count) && !_failed;
        bar.RunAll.IsEnabled = bar.Next.IsEnabled;
        bar.Status.Text = _status.Text ?? string.Empty;
    }
}
