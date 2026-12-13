namespace LoadTestingTool.Execution.Desktop;

/// <summary>
/// Finds a control from another control on the screen, the way a person describes it: <c>rightof=Customer no.</c>, <c>below=Name</c>, <c>leftof=</c>, <c>above=</c>, <c>near=</c> and <c>row=Anna</c>
/// (the same line). The other parts of the selector still apply: <c>type=Button; name=Delete; row=Anna</c> is the Delete button on the line of Anna. Without other parts an input or a button is meant.
/// The nearest control comes first, so <c>index=1</c> is the second nearest.
/// </summary>
public static class DesktopAnchors
{
    public static List<DesktopElement> Find(IReadOnlyList<DesktopElement> all, DesktopSelector way)
    {
        var wanted = DesktopLabels.Clean(way.Anchor ?? string.Empty);
        if (wanted.Length == 0) return [];
        var anchors = all.Where(e => e.Bounds is not null && TextOf(e).Equals(wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        if (anchors.Count == 0) anchors = all.Where(e => e.Bounds is not null && TextOf(e).StartsWith(wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        var scored = new List<(DesktopElement Element, double Score)>();
        foreach (var anchor in anchors)
        {
            var a = anchor.Bounds!.Value;
            foreach (var e in all)
            {
                if (ReferenceEquals(e, anchor) || e.Bounds is not { } b || b.Width <= 0 || b.Height <= 0 || !Wanted(way, e)) continue;
                if (b.X <= a.X && b.Y <= a.Y && b.X + b.Width >= a.X + a.Width && b.Y + b.Height >= a.Y + a.Height) continue;   // a container that holds the anchor
                if (Score(way.AnchorSide ?? "near", a, b) is { } score) scored.Add((e, score));
            }
        }
        return scored.OrderBy(x => x.Score).Select(x => x.Element).Distinct().ToList();
    }

    /// <summary>The text at the start of the control's line: the leftmost text (or grid cell, list item) to the left of it on the same line, for the recorder's <c>row=</c> way. Empty when there is none.</summary>
    public static string RowTextOf(IReadOnlyList<DesktopElement> all, DesktopElement control)
    {
        if (control.Bounds is not { } c) return string.Empty;
        var own = TextOf(control);
        var best = all.Where(e => !ReferenceEquals(e, control) && e.ControlType is "Text" or "DataItem" or "ListItem" && e.Bounds is { Width: > 0, Height: > 0 }
                && TextOf(e).Length > 0 && !TextOf(e).Equals(own, StringComparison.OrdinalIgnoreCase)
                && e.Bounds!.Value.X + e.Bounds.Value.Width <= c.X + 4 && SameLine(e.Bounds.Value, c))
            .OrderBy(e => e.Bounds!.Value.X).ThenByDescending(e => e.Bounds!.Value.Width).FirstOrDefault();
        return best is null ? string.Empty : TextOf(best);
    }

    private static string TextOf(DesktopElement e) => DesktopLabels.Clean(e.Name.Length > 0 ? e.Name : e.Text);

    private static bool Wanted(DesktopSelector way, DesktopElement e)
        => way.AutomationId is not null || way.Name is not null || way.NameContains is not null || way.ClassName is not null || way.ControlType is not null
            ? way.Matches(e.AutomationId, e.Name, e.ClassName, e.ControlType)
            : DesktopLabels.IsInput(e.ControlType);

    private static bool SameLine(DesktopBounds a, DesktopBounds b)
    {
        var centre = b.Y + b.Height / 2.0; var other = a.Y + a.Height / 2.0;
        return (centre >= a.Y && centre < a.Y + a.Height) || (other >= b.Y && other < b.Y + b.Height);
    }

    /// <summary>How far the control is from the anchor in the asked direction (smaller is nearer); null when it is not in that direction.</summary>
    private static double? Score(string side, DesktopBounds a, DesktopBounds b)
    {
        var inside = b.X >= a.X && b.Y >= a.Y && b.X + b.Width <= a.X + a.Width && b.Y + b.Height <= a.Y + a.Height;   // a button inside the anchor's own row
        double Right() => b.X - (a.X + a.Width);
        double Left() => a.X - (b.X + b.Width);
        switch (side)
        {
            case "right": return SameLine(a, b) && Right() >= -4 && Right() < 800 ? Math.Max(0, Right()) : null;
            case "left": return SameLine(a, b) && Left() >= -4 && Left() < 800 ? Math.Max(0, Left()) : null;
            case "below":
            {
                var gap = b.Y - (a.Y + a.Height); var dx = Math.Abs(b.X + b.Width / 2.0 - (a.X + a.Width / 2.0));
                return gap >= -4 && gap < 300 && (dx < Math.Max(200, a.Width) || (b.X < a.X + a.Width && b.X + b.Width > a.X)) ? 1000 + Math.Max(0, gap) + dx : null;
            }
            case "above":
            {
                var gap = a.Y - (b.Y + b.Height); var dx = Math.Abs(b.X + b.Width / 2.0 - (a.X + a.Width / 2.0));
                return gap >= -4 && gap < 300 && (dx < Math.Max(200, a.Width) || (b.X < a.X + a.Width && b.X + b.Width > a.X)) ? 1000 + Math.Max(0, gap) + dx : null;
            }
            case "row":
                if (inside) return 0;
                return SameLine(a, b) ? Math.Max(0, Math.Max(Right(), Left())) : null;
            default:
            {
                var dx = (b.X + b.Width / 2.0) - (a.X + a.Width / 2.0); var dy = (b.Y + b.Height / 2.0) - (a.Y + a.Height / 2.0);
                var distance = Math.Sqrt(dx * dx + dy * dy);
                return inside ? 0 : distance < 400 ? distance : null;
            }
        }
    }
}

/// <summary>A control that no way of the selector finds any more, but that looks like the one meant: the same kind, a name or id that is nearly the same.</summary>
public sealed record DesktopRepair(DesktopElement Element, string Selector, double Score, string Why);

/// <summary>
/// Looks for the control a selector meant when the program has changed (a button renamed from "Log in" to "Login", an id from btnSave to btnSaveData).
/// It compares the names, ids and labels the selector holds with every control of the window and accepts one only when it is clearly the best.
/// </summary>
public static class DesktopRepairs
{
    /// <summary>How alike (0 to 1) the best control must be to be taken, and how far ahead of the next one.</summary>
    public const double Accept = 0.8, Margin = 0.1;

    /// <summary>Two texts compared without case, spaces and punctuation: 1 is the same, 0 nothing alike. One text inside the other counts high, a typo through the number of letters that differ.</summary>
    public static double Similarity(string a, string b)
    {
        var x = Normal(a); var y = Normal(b);
        if (x.Length == 0 || y.Length == 0) return 0;
        if (x == y) return 1;
        var shortest = Math.Min(x.Length, y.Length); var longest = Math.Max(x.Length, y.Length);
        if (shortest >= 3 && (x.Contains(y, StringComparison.Ordinal) || y.Contains(x, StringComparison.Ordinal))) return 0.6 + 0.4 * shortest / longest;
        return 1.0 - Distance(x, y) / (double)longest;
    }

    private static string Normal(string text) => new(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0]; row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var above = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = above;
            }
        }
        return row[b.Length];
    }

    /// <summary>The controls of the window that look most like the one the locator names, best first (each with its likeness, 0.4 and up).</summary>
    public static List<(DesktopElement Element, double Score, string Why)> Closest(IReadOnlyList<DesktopElement> all, DesktopLocator locator)
    {
        var ways = locator.Ways.Where(w => !w.OnScreen && w.Sap is null).ToList();
        var type = ways.Select(w => w.ControlType).FirstOrDefault(t => t is not null);
        var result = new List<(DesktopElement, double, string)>();
        foreach (var e in all)
        {
            if (type is not null && !e.ControlType.Equals(type, StringComparison.OrdinalIgnoreCase)) continue;
            if (type is null && !DesktopLabels.IsInput(e.ControlType)) continue;
            double best = 0; var why = string.Empty;
            void Try(string? wanted, string found, string what)
            {
                if (string.IsNullOrWhiteSpace(wanted) || string.IsNullOrWhiteSpace(found)) return;
                var s = Similarity(wanted!, found);
                if (s > best) { best = s; why = $"{what} '{found}' is like '{wanted}'"; }
            }
            foreach (var w in ways)
            {
                Try(w.Name, e.Name, "name"); Try(w.NameContains, e.Name, "name");
                Try(w.AutomationId, e.AutomationId, "id");
                if (w.Label is not null) { Try(w.Label, e.LabeledBy, "label"); Try(w.Label, DesktopLabels.LabelFor(all, e), "label"); }
            }
            if (best >= 0.4) result.Add((e, best, why));
        }
        return result.OrderByDescending(r => r.Item2).ToList();
    }

    /// <summary>The control to take instead, or null when none is clearly the one (or the window has several alike).</summary>
    public static DesktopRepair? Best(IReadOnlyList<DesktopElement> all, DesktopLocator locator)
    {
        var close = Closest(all, locator).Where(c => c.Score >= Accept).ToList();
        foreach (var (element, score, why) in close)
        {
            var next = close.Where(c => !ReferenceEquals(c.Element, element)).Select(c => c.Score).DefaultIfEmpty(0).Max();
            if (score - next < Margin) return null;
            if (SelectorFor(all, element) is not { } selector) continue;
            return new DesktopRepair(element, selector, score, why);
        }
        return null;
    }

    /// <summary>A selector that names this control and no other: its id when that is unique, else its kind and name, else its kind and label.</summary>
    public static string? SelectorFor(IReadOnlyList<DesktopElement> all, DesktopElement e)
    {
        if (e.AutomationId.Length > 0 && all.Count(x => x.AutomationId == e.AutomationId) == 1) return "id=" + e.AutomationId;
        var type = e.ControlType.Length > 0 ? $"type={e.ControlType}; " : string.Empty;
        if (e.Name.Length > 0 && !e.Name.Contains(';') && !e.Name.Contains("||") && all.Count(x => x.Name == e.Name && x.ControlType == e.ControlType) == 1) return type + "name=" + e.Name;
        var label = DesktopLabels.LabelFor(all, e);
        return label.Length > 0 && !label.Contains(';') && !label.Contains("||") ? type + "label=" + label : null;
    }
}
