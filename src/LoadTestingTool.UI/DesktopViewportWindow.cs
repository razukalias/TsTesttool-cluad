using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LoadTestingTool.Execution.Desktop;

namespace LoadTestingTool.UI;

/// <summary>
/// The frame a Desktop step shows its program in: a window with a title and a client area of the chosen size.
/// The program's own window is moved exactly over the client area, so the picture is the same every run
/// and the frame (with its title bar) stays visible around it.
/// </summary>
public sealed class DesktopViewportWindow : Window, IDesktopViewport
{
    private readonly Border _area = new() { Background = new SolidColorBrush(Color.Parse("#1E1E1E")) };

    public DesktopViewportWindow(string step, int width, int height)
    {
        Title = $"Desktop step · {step}";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        ShowInTaskbar = false;
        _area.Width = width; _area.Height = height;
        _area.Child = new TextBlock { Text = "The program is shown here while the step runs", Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Content = _area;
    }

    /// <summary>Opens the frame; called from the runner's thread, so it waits for the UI thread.</summary>
    public static IDesktopViewport? Open(string step, int width, int height)
        => Dispatcher.UIThread.Invoke<IDesktopViewport?>(() =>
        {
            var window = new DesktopViewportWindow(step, width, height);
            window.Show();
            return window;
        });

    public (int X, int Y, int Width, int Height) Bounds => Dispatcher.UIThread.Invoke(() =>
    {
        var origin = _area.PointToScreen(new Point(0, 0));
        var scale = RenderScaling;
        return (origin.X, origin.Y, (int)Math.Round(_area.Width * scale), (int)Math.Round(_area.Height * scale));
    });

    void IDisposable.Dispose() => Dispatcher.UIThread.Post(Close);
}
