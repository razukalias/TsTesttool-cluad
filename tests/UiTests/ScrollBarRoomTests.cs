using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

public class ScrollBarRoomTests
{
    [AvaloniaFact]
    public void The_scroll_bar_never_covers_the_last_column()
    {
        using var dir = new TempDir();
        var window = DataEditorWindow.Open(Samples.CreateLarge(dir), null);
        window.Width = 1100; window.Height = 700; window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var grid = window.FindControl<DataGrid>("Grid")!;
        var bar = grid.GetVisualDescendants().OfType<ScrollBar>().First(b => b.Orientation == Avalonia.Layout.Orientation.Vertical);
        Assert.True(bar.IsVisible);
        var row = grid.ItemsSource!.Cast<object>().First();
        grid.ScrollIntoView(row, grid.Columns.Last(c => c.IsVisible));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs(); window.CaptureRenderedFrame();
        var left = bar.TranslatePoint(new Point(0, 0), window)!.Value.X;
        var cells = grid.GetVisualDescendants().OfType<DataGridCell>().Where(c => c.IsEffectivelyVisible).Select(c => c.TranslatePoint(new Point(c.Bounds.Width, 0), window)!.Value.X).ToList();
        Assert.True(cells.Max() <= left + 1, $"cells end at {cells.Max()}, the bar starts at {left}");
        // the same at the bottom: the last row stays free of the horizontal bar
        grid.ScrollIntoView(grid.ItemsSource!.Cast<object>().Last(), null);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs(); window.CaptureRenderedFrame();
        var across = grid.GetVisualDescendants().OfType<ScrollBar>().First(b => b.Orientation == Avalonia.Layout.Orientation.Horizontal);
        var last = grid.GetVisualDescendants().OfType<DataGridRow>().Single(r => r.IsVisible && ReferenceEquals(r.DataContext, grid.ItemsSource!.Cast<object>().Last()));
        Assert.True(!across.IsVisible || last.TranslatePoint(new Point(0, last.Bounds.Height), window)!.Value.Y <= across.TranslatePoint(new Point(0, 0), window)!.Value.Y + 1);
        window.Close();
    }
}
