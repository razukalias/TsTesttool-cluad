using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace LoadTestingTool.UI;

/// <summary>The icon and name of the program inside a window. The same drawing as Assets/OmniTestEngine.ico (scripts/make-icon.py makes that one); its colours are fixed in every theme.</summary>
internal static class AppBrand
{
    public static Control Icon(double size)
    {
        var canvas = new Canvas { Width = 64, Height = 64 };
        canvas.Children.Add(new Border { Width = 64, Height = 64, CornerRadius = new CornerRadius(11), Background = Palette.Fixed("#12305E") });
        for (var i = 0; i < 6; i++)
        {
            var dot = new Ellipse { Width = 12.6, Height = 12.6, Fill = Palette.Fixed("#6FB0FF") };
            Canvas.SetLeft(dot, 32 + 22.5 * Math.Sin(i * Math.PI / 3) - 6.3); Canvas.SetTop(dot, 32 - 22.5 * Math.Cos(i * Math.PI / 3) - 6.3);
            canvas.Children.Add(dot);
        }
        canvas.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M27.73,23.5 v17 l13.97,-8.5 z"), Fill = Palette.Fixed("#5FE3A9"), Stroke = Palette.Fixed("#5FE3A9"), StrokeThickness = 3, StrokeJoin = PenLineJoin.Round });
        return new Viewbox { Width = size, Height = size, Child = canvas };
    }

    /// <summary>Icon and name side by side, for the strip at the top of the editor.</summary>
    public static Control Label() => new StackPanel
    {
        Tag = "app-brand", Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left,
        Children = { Icon(20), new TextBlock { Text = ProductNames.Name, FontSize = 13, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center } },
    };
}
