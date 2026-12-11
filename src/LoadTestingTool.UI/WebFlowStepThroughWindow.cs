using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LoadTestingTool.Execution.WebFlow;

namespace LoadTestingTool.UI;

/// <summary>"Step through": sends the ticked requests one by one. After each one it shows what was sent, what came back and which values were taken out, and waits for "Next request".</summary>
public sealed class WebFlowStepThroughWindow : Window
{
    private readonly WebFlowStepper _stepper;
    private readonly TextBlock _title = new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Tag = "step-title" };
    private readonly TextBlock _verdict = new() { TextWrapping = TextWrapping.Wrap, Tag = "step-verdict" };
    private readonly TextBox _sent = Box("step-sent");
    private readonly TextBox _answer = Box("step-answer");
    private readonly TextBlock _taken = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Tag = "step-taken" };
    private readonly Button _next = new() { Content = "Send next request", Tag = "step-next" };
    private readonly Button _all = new() { Content = "Send all the rest", Tag = "step-all" };
    private readonly Button _close = new() { Content = "Close", Tag = "step-close" };
    private bool _busy;

    public WebFlowStepThroughWindow(WebFlowStepper stepper)
    {
        _stepper = stepper;
        Title = "Step through the requests";
        Width = 960; Height = 760;
        _next.Click += async (_, _) => await SendAsync(false);
        _all.Click += async (_, _) => await SendAsync(true);
        _close.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12), Children = { _next, _all, _close } };
        var body = new StackPanel
        {
            Margin = new Thickness(12), Spacing = 6,
            Children = { _title, _verdict, new TextBlock { Text = "Sent", FontWeight = FontWeight.SemiBold }, _sent, new TextBlock { Text = "Answer (status, headers, then the body)", FontWeight = FontWeight.SemiBold }, _answer, _taken },
        };
        var layout = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons);
        layout.Children.Add(new ScrollViewer { Content = body });
        Content = layout;
        Show1();
    }

    /// <summary>Sends the next request, or all the rest; shows the last one that was sent.</summary>
    public async Task SendAsync(bool toTheEnd)
    {
        if (_busy || _stepper.Done) return;
        _busy = true; _next.IsEnabled = false; _all.IsEnabled = false;
        try
        {
            do
            {
                var number = _stepper.Next + 1;
                _title.Text = $"Request {number} of {_stepper.Count}: sending …";
                var (request, o) = await _stepper.SendNextAsync();
                Show(number, request, o);
                if (!o.Good || o.Error is not null) break;
            } while (toTheEnd && !_stepper.Done);
        }
        finally { _busy = false; Show1(); }
    }

    private void Show1()
    {
        var more = !_stepper.Done;
        _next.IsEnabled = more; _all.IsEnabled = more;
        if (more && string.IsNullOrEmpty(_sent.Text)) { _title.Text = $"{_stepper.Count} requests. Next: {_stepper.Peek.Method} {_stepper.Peek.Url}"; _verdict.Text = "Press “Send next request” to send it and see what happens."; _verdict.Foreground = Brushes.Gray; }
        else if (!more) _next.Content = "All requests sent";
    }

    private void Show(int number, WebFlowRequest request, WebFlowStepExecutor.Outcome o)
    {
        _title.Text = $"Request {number} of {_stepper.Count}: {(string.IsNullOrWhiteSpace(request.Name) ? $"{request.Method} {request.Url}" : request.Name)}";
        _sent.Text = o.Sent;
        if (o.Error is not null)
        {
            _verdict.Text = "✗ No answer: " + o.Error; _verdict.Foreground = Brushes.IndianRed;
            _answer.Text = string.Empty; _taken.Text = string.Empty;
            return;
        }
        var tries = o.Tries > 1 ? $" (sent {o.Tries} times)" : string.Empty;
        _verdict.Text = (o.Good ? $"✓ {o.Status} in {o.Ms} ms{tries}" : $"✗ {o.Problem}{tries}"); _verdict.Foreground = o.Good ? Brushes.SeaGreen : Brushes.IndianRed;
        _answer.Text = $"HTTP {o.Status}   {o.Url}{Environment.NewLine}" + string.Join(Environment.NewLine, o.Headers.Select(h => $"{h.Key}: {h.Value}")) + Environment.NewLine + Environment.NewLine + (o.Body.Length > 20000 ? o.Body[..20000] + $"{Environment.NewLine}… ({o.Body.Length} characters in all)" : o.Body);
        _taken.Text = o.Taken.Count == 0 ? "No values are taken out of this answer."
            : "Taken out of this answer:" + Environment.NewLine + string.Join(Environment.NewLine, o.Taken.Select(t => t.Value is null ? $"  ✗ {t.Name}: not found in the answer" : $"  ✓ {t.Name} = {(t.Value.Length > 120 ? t.Value[..120] + "…" : t.Value)}"));
    }

    private static TextBox Box(string tag) => new()
    {
        IsReadOnly = true, AcceptsReturn = true, MinHeight = 160, MaxHeight = 280, TextWrapping = TextWrapping.NoWrap,
        FontFamily = new FontFamily("Cascadia Mono,Consolas,monospace"), FontSize = 12, Tag = tag,
    };
}
