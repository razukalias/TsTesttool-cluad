using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace LoadTestingTool.Execution;

/// <summary>Colours as a person names them: a CSS colour (#2e7d32, rgb(46, 125, 50)) or a family word (green, red, grey …).</summary>
public static class ColourNames
{
    public static readonly string[] Families = ["red", "orange", "yellow", "green", "cyan", "blue", "purple", "pink", "brown", "black", "white", "grey"];

    /// <summary>The red, green and blue values (and the opacity) of a CSS colour text: #rgb, #rrggbb, rgb(…), rgba(…), or a family word (its typical colour). Null when it is none of these.</summary>
    public static (int R, int G, int B, double A)? Parse(string text)
    {
        var t = (text ?? string.Empty).Trim().ToLowerInvariant();
        var hex = Regex.Match(t, "^#([0-9a-f]{3}|[0-9a-f]{6}|[0-9a-f]{8})$");
        if (hex.Success)
        {
            var h = hex.Groups[1].Value;
            if (h.Length == 3) h = string.Concat(h.Select(c => $"{c}{c}"));
            var a = h.Length == 8 ? Convert.ToInt32(h[6..8], 16) / 255.0 : 1;
            return (Convert.ToInt32(h[..2], 16), Convert.ToInt32(h[2..4], 16), Convert.ToInt32(h[4..6], 16), a);
        }
        var rgb = Regex.Match(t, @"^rgba?\(\s*([\d.]+)[\s,]+([\d.]+)[\s,]+([\d.]+)(?:[\s,/]+([\d.]+%?))?\s*\)$");
        if (rgb.Success)
        {
            double N(int g) => double.Parse(rgb.Groups[g].Value, CultureInfo.InvariantCulture);
            var alpha = rgb.Groups[4].Success ? (rgb.Groups[4].Value.EndsWith('%') ? double.Parse(rgb.Groups[4].Value.TrimEnd('%'), CultureInfo.InvariantCulture) / 100 : N(4)) : 1;
            return ((int)Math.Round(N(1)), (int)Math.Round(N(2)), (int)Math.Round(N(3)), alpha);
        }
        return t switch
        {
            "red" => (220, 40, 40, 1), "orange" => (240, 140, 20, 1), "yellow" => (240, 210, 30, 1), "green" => (40, 160, 60, 1), "cyan" => (20, 180, 200, 1),
            "blue" => (30, 100, 220, 1), "purple" => (130, 60, 190, 1), "pink" => (230, 90, 160, 1), "brown" => (120, 70, 30, 1),
            "black" => (0, 0, 0, 1), "white" => (255, 255, 255, 1), "grey" or "gray" => (128, 128, 128, 1), "transparent" => (0, 0, 0, 0),
            _ => null,
        };
    }

    /// <summary>The family word of a colour: by its lightness and saturation (black, white, grey) else by its hue.</summary>
    public static string Family(int r, int g, int b)
    {
        double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
        double max = Math.Max(rf, Math.Max(gf, bf)), min = Math.Min(rf, Math.Min(gf, bf)), l = (max + min) / 2, d = max - min;
        var s = d == 0 ? 0 : d / (1 - Math.Abs(2 * l - 1));
        if (l < 0.12) return "black";
        if (l > 0.96) return "white";
        if (s < 0.15 || d < 0.03) return "grey";
        double h = max == rf ? 60 * (((gf - bf) / d) % 6) : max == gf ? 60 * ((bf - rf) / d + 2) : 60 * ((rf - gf) / d + 4);
        if (h < 0) h += 360;
        if (h is >= 10 and < 45 && l < 0.42 && s < 0.75) return "brown";
        return h switch
        {
            < 15 or >= 345 => "red",
            < 45 => "orange",
            < 70 => "yellow",
            < 165 => "green",
            < 195 => "cyan",
            < 255 => "blue",
            < 300 => "purple",
            _ => "pink",
        };
    }

    public static bool IsFamily(string text) => Families.Contains(text.Trim().ToLowerInvariant()) || text.Trim().Equals("gray", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Does the colour fit what is expected? A family word: the colour is of that family (any green is green). A CSS colour: the distance of the red, green and blue values is at most <paramref name="tolerance"/>.
    /// Several choices separated by | ("green|cyan").
    /// </summary>
    public static bool Fits(int r, int g, int b, string expected, double tolerance = 24)
    {
        foreach (var choice in expected.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (IsFamily(choice)) { if (Family(r, g, b) == (choice.Equals("gray", StringComparison.OrdinalIgnoreCase) ? "grey" : choice.ToLowerInvariant())) return true; continue; }
            if (Parse(choice) is { } want && Math.Sqrt(Math.Pow(want.R - r, 2) + Math.Pow(want.G - g, 2) + Math.Pow(want.B - b, 2)) <= tolerance) return true;
        }
        return false;
    }

    public static string Hex(int r, int g, int b) => $"#{r:x2}{g:x2}{b:x2}";
}

public sealed partial class BrowserGlobals
{
    /// <summary>
    /// Reads the colour every match of the locator shows, as the page draws it: for the background the first one that is not see-through (from the element up), for <c>border-color</c> the top border.
    /// </summary>
    private static async Task<List<(string Text, int R, int G, int B)>> ColoursAsync(ILocator element, string property)
    {
        var json = await element.EvaluateAllAsync<string>("""
            (els, prop) => JSON.stringify(els.map(el => {
              const read = (e, p) => getComputedStyle(e).getPropertyValue(p === 'border-color' ? 'border-top-color' : p);
              let value = read(el, prop);
              if (prop === 'background-color') {
                // see-through: the colour behind it shows (a parent's, else the page's white)
                let e = el;
                while (e && /rgba\([^)]*,\s*0\)|transparent/.test(value)) { e = e.parentElement; value = e ? read(e, prop) : 'rgb(255, 255, 255)'; }
              }
              return { text: (el.innerText || el.value || el.getAttribute('aria-label') || el.tagName).trim().slice(0, 40), value };
            }))
            """, property);
        var list = new List<(string, int, int, int)>();
        foreach (var item in JsonDocument.Parse(json).RootElement.EnumerateArray())
        {
            var value = item.GetProperty("value").GetString() ?? string.Empty;
            if (ColourNames.Parse(value) is { } c) list.Add((item.GetProperty("text").GetString() ?? string.Empty, c.R, c.G, c.B));
        }
        return list;
    }

    /// <summary>The colour of the element as its family word and its value: "green #2e7d32". <paramref name="property"/>: background-color (default), color (the text), border-color, fill, stroke, outline-color.</summary>
    public async Task<string> Colour(ILocator element, string property = "background-color")
    {
        var found = await ColoursAsync(element.First, property);
        return found.Count == 0 ? string.Empty : $"{ColourNames.Family(found[0].R, found[0].G, found[0].B)} {ColourNames.Hex(found[0].R, found[0].G, found[0].B)}";
    }

    /// <summary>The same as <see cref="Colour"/> (American spelling).</summary>
    public Task<string> Color(ILocator element, string property = "background-color") => Colour(element, property);

    /// <summary>
    /// Checks that the element has the colour <paramref name="expected"/>: a family word (green, red, …; any shade of it), a CSS colour (#2e7d32, rgb(46,125,50); within <paramref name="tolerance"/>),
    /// or several separated by | . When the locator finds several elements, every one must have it (all status lights green); the failure names the ones that do not.
    /// </summary>
    public async Task ExpectColour(ILocator element, string expected, string property = "background-color", double tolerance = 24, int timeoutMs = 5000)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        List<(string Text, int R, int G, int B)> found;
        List<(string Text, int R, int G, int B)> wrong;
        while (true)
        {
            found = await ColoursAsync(element, property);
            wrong = found.Where(c => !ColourNames.Fits(c.R, c.G, c.B, expected, tolerance)).ToList();
            if (found.Count > 0 && wrong.Count == 0) return;
            if (watch.ElapsedMilliseconds >= timeoutMs) break;
            await Task.Delay(150, Cancel);
        }
        var what = property == "background-color" ? "background" : property == "color" ? "text colour" : property;
        if (found.Count == 0) throw new PlaywrightException($"Expected the {what} to be {expected}, but the element is not on the page.");
        string Describe((string Text, int R, int G, int B) c) => $"'{c.Text}' is {ColourNames.Family(c.R, c.G, c.B)} ({ColourNames.Hex(c.R, c.G, c.B)})";
        throw new PlaywrightException(found.Count == 1
            ? $"Expected the {what} to be {expected}, but {Describe(wrong[0])}."
            : $"Expected the {what} of all {found.Count} to be {expected}, but {wrong.Count} are not: {string.Join("; ", wrong.Take(8).Select(Describe))}{(wrong.Count > 8 ? " …" : string.Empty)}.");
    }

    /// <summary>The same as <see cref="ExpectColour"/> (American spelling).</summary>
    public Task ExpectColor(ILocator element, string expected, string property = "background-color", double tolerance = 24, int timeoutMs = 5000) =>
        ExpectColour(element, expected, property, tolerance, timeoutMs);
}
