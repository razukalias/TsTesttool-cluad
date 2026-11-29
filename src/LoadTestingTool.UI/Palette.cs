using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;

namespace LoadTestingTool.UI;

/// <summary>The colour themes of the whole program.</summary>
public enum UiTheme { Dark, Light, LightGrey }

/// <summary>
/// Every colour of the program is written once as the dark-theme colour and asked for here. The brush that comes back is one shared,
/// changeable brush per colour, so a theme change recolours every window that is open at once, without rebuilding anything.
/// Light themes are made from the dark colours by turning the lightness around (white background, black text, accents darker).
/// </summary>
public static class Palette
{
    private static readonly Dictionary<Color, SolidColorBrush> Brushes = new();
    private static readonly object Gate = new();

    public static UiTheme Current { get; private set; } = UiTheme.Dark;

    /// <summary>Raised on the UI thread after the theme changed.</summary>
    public static event Action? Changed;

    public static string Name(UiTheme theme) => theme switch { UiTheme.Light => "Light", UiTheme.LightGrey => "Light grey", _ => "Dark" };

    public static IReadOnlyList<UiTheme> All { get; } = [UiTheme.Dark, UiTheme.Light, UiTheme.LightGrey];

    /// <summary>The brush for a colour written as #RRGGBB or #AARRGGBB (the dark-theme colour). Other names (White, Transparent) are returned as they are.</summary>
    public static IBrush Brush(string color)
    {
        var text = (color ?? string.Empty).Trim();
        if (!text.StartsWith('#') || !Color.TryParse(text, out var original)) return Avalonia.Media.Brush.Parse(text);
        return Get(original);
    }

    public static IBrush Brush(Color color) => Get(color);

    /// <summary>A colour that belongs to the user's data (a cell fill, a chip colour): it never changes with the theme.</summary>
    public static IBrush Fixed(string color) => new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse(color));

    private static SolidColorBrush Get(Color original)
    {
        if (Dispatcher.UIThread.CheckAccess()) return Create(original);
        return Dispatcher.UIThread.Invoke(() => Create(original));
    }

    private static SolidColorBrush Create(Color original)
    {
        lock (Gate)
        {
            if (!Brushes.TryGetValue(original, out var brush)) Brushes[original] = brush = new SolidColorBrush(Map(original, Current));
            return brush;
        }
    }

    /// <summary>Choose the theme: the variant of the standard controls and every brush of the palette change, in all open windows.</summary>
    public static void Apply(UiTheme theme, bool remember = true)
    {
        void Do()
        {
            Current = theme;
            if (Application.Current is { } app) app.RequestedThemeVariant = theme == UiTheme.Dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
            lock (Gate) foreach (var (original, brush) in Brushes) brush.Color = Map(original, theme);
            Changed?.Invoke();
        }
        if (Dispatcher.UIThread.CheckAccess()) Do(); else Dispatcher.UIThread.Invoke(Do);
        if (remember) Save(theme);
    }

    /// <summary>The colour the dark-theme colour becomes in a theme.</summary>
    public static Color Map(Color original, UiTheme theme)
    {
        if (theme == UiTheme.Dark) return original;
        var (h, s, l) = ToHsl(original);
        var light = 1 - l;
        if (light > 0.8 || light < 0.2) s *= theme == UiTheme.Light ? 0.25 : 0.45;   // near-white backgrounds and near-black text are barely tinted
        if (s > 0.4 && l > 0.45) light = Math.Min(light, theme == UiTheme.LightGrey ? 0.32 : 0.36);       // vivid accents and status colours stay readable on a light background
        if (theme == UiTheme.LightGrey)
        {
            if (light > 0.75) light = 0.75 + (light - 0.75) * 0.5;    // white becomes light grey
            if (light > 0.7) s *= 0.3;
        }
        var (r, g, b) = FromHsl(h, Math.Clamp(s, 0, 1), Math.Clamp(light, 0, 1));
        return Color.FromArgb(original.A, r, g, b);
    }

    private static (double H, double S, double L) ToHsl(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b)); var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2; double h = 0, s = 0;
        if (max != min)
        {
            var d = max - min;
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            h /= 6;
        }
        return (h, s, l);
    }

    private static (byte R, byte G, byte B) FromHsl(double h, double s, double l)
    {
        double Channel(double p, double q, double t)
        {
            if (t < 0) t += 1; if (t > 1) t -= 1;
            if (t < 1.0 / 6) return p + (q - p) * 6 * t;
            if (t < 0.5) return q;
            if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
            return p;
        }
        if (s == 0) { var v = (byte)Math.Round(l * 255); return (v, v, v); }
        var q2 = l < 0.5 ? l * (1 + s) : l + s - l * s; var p2 = 2 * l - q2;
        return ((byte)Math.Round(Channel(p2, q2, h + 1.0 / 3) * 255), (byte)Math.Round(Channel(p2, q2, h) * 255), (byte)Math.Round(Channel(p2, q2, h - 1.0 / 3) * 255));
    }

    // ---- remembered per user ---------------------------------------------------------------------

    /// <summary>Where the choice is remembered (tests point it at a temporary file so the real setting is not touched).</summary>
    public static string? SettingFileOverride { get; set; }

    private static string SettingFile => SettingFileOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DataEngine", "ui-theme.txt");

    public static UiTheme Saved()
    {
        try { return File.Exists(SettingFile) && Enum.TryParse<UiTheme>(File.ReadAllText(SettingFile).Trim(), true, out var theme) ? theme : UiTheme.Dark; }
        catch (IOException) { return UiTheme.Dark; }
        catch (UnauthorizedAccessException) { return UiTheme.Dark; }
    }

    private static void Save(UiTheme theme)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(SettingFile)!); File.WriteAllText(SettingFile, theme.ToString()); }
        catch (IOException) { /* the choice is still used for this session */ }
        catch (UnauthorizedAccessException) { }
    }
}
