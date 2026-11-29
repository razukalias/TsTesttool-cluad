using Avalonia.Markup.Xaml;

namespace LoadTestingTool.UI;

/// <summary>XAML: <c>Background="{local:Pal #0A1421}"</c> is the palette brush of that (dark-theme) colour, so it follows the chosen theme.</summary>
public sealed class PalExtension : MarkupExtension
{
    public PalExtension() { }
    public PalExtension(string color) => Color = color;
    public string Color { get; set; } = "#000000";
    public override object ProvideValue(IServiceProvider serviceProvider) => Palette.Brush(Color);
}
