using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using LoadTestingTool.UI;
using Xunit;

namespace UiTests;

[Collection("Theme")]
public class ThemeTests
{
    static ThemeTests() => Palette.SettingFileOverride = Path.Combine(Path.GetTempPath(), "ui-theme-test-" + Guid.NewGuid().ToString("N") + ".txt");

    private static double Luminance(Color c)
    {
        static double Part(byte v) { var x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        return 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
    }

    private static double Contrast(Color a, Color b)
    {
        var (hi, lo) = (Math.Max(Luminance(a), Luminance(b)), Math.Min(Luminance(a), Luminance(b)));
        return (hi + 0.05) / (lo + 0.05);
    }

    [Theory]
    [InlineData(UiTheme.Dark)] [InlineData(UiTheme.Light)] [InlineData(UiTheme.LightGrey)]
    public void Text_stays_readable_on_its_background_in_every_theme(UiTheme theme)
    {
        // the pairs the program uses most: window, button, panel, muted text, accent text, status colours
        var pairs = new[] { ("#E3EDF9", "#0A1421"), ("#D7E5F5", "#172A40"), ("#E3EDF9", "#102036"), ("#8EA4BC", "#0A1421"), ("#79BCFF", "#173F73"), ("#FF8998", "#342131"), ("#39D39B", "#0A1421"), ("#F6C76B", "#0A1421"), ("#6FA8DC", "#0A1421") };
        foreach (var (text, background) in pairs)
        {
            var ratio = Contrast(Palette.Map(Color.Parse(text), theme), Palette.Map(Color.Parse(background), theme));
            Assert.True(ratio >= 3.0, $"{theme}: {text} on {background} has contrast {ratio:0.0}");
        }
        // the main text on the window is clearly readable
        Assert.True(Contrast(Palette.Map(Color.Parse("#E3EDF9"), theme), Palette.Map(Color.Parse("#0A1421"), theme)) >= 7);
    }

    [Fact]
    public void Light_has_a_white_background_with_black_text_and_light_grey_a_grey_one()
    {
        var back = Color.Parse("#0A1421"); var text = Color.Parse("#E3EDF9");
        var lightBack = Palette.Map(back, UiTheme.Light); var lightText = Palette.Map(text, UiTheme.Light);
        Assert.True(Luminance(lightBack) > 0.8); Assert.True(Luminance(lightText) < 0.05);
        var greyBack = Palette.Map(back, UiTheme.LightGrey);
        Assert.InRange(Luminance(greyBack), 0.5, 0.8);                       // visibly grey, not white
        Assert.True(Math.Abs(greyBack.R - greyBack.B) < 12);                   // and neutral, not blue
        Assert.Equal(back, Palette.Map(back, UiTheme.Dark));                   // dark stays as it is
        Assert.Equal(0x40, Palette.Map(Color.Parse("#40FF5A6E"), UiTheme.Light).A);   // transparency is kept
    }

    [AvaloniaFact]
    public void Changing_the_theme_recolours_the_brushes_that_are_already_in_use()
    {
        var brush = (SolidColorBrush)Palette.Brush("#0A1421");
        var label = new TextBlock { Foreground = Palette.Brush("#E3EDF9") };
        try
        {
            Assert.Equal(Color.Parse("#0A1421"), brush.Color);
            Palette.Apply(UiTheme.Light, remember: false);
            Assert.True(Luminance(brush.Color) > 0.8);                          // the same brush object, now white
            Assert.True(Luminance(((SolidColorBrush)label.Foreground!).Color) < 0.05);   // text already on screen turned black
            Assert.Same(brush, Palette.Brush("#0A1421"));                      // one shared brush per colour
            Palette.Apply(UiTheme.Dark, remember: false);
            Assert.Equal(Color.Parse("#0A1421"), brush.Color);
        }
        finally { Palette.Apply(UiTheme.Dark, remember: false); }
        Assert.Equal(Colors.Transparent, ((ISolidColorBrush)Palette.Brush("Transparent")).Color);   // names are not themed
    }
}
