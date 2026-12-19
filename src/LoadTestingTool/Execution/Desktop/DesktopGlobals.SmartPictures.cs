using System.Globalization;
using System.Text.RegularExpressions;

namespace LoadTestingTool.Execution.Desktop;

/// <summary>The smart picture check of the Desktop script: the same as the Browser's ExpectImage, with the controls of the program (UI Automation) saying what to leave out.</summary>
public sealed partial class DesktopGlobals
{
    private static readonly HashSet<string> FieldTypes = new(StringComparer.OrdinalIgnoreCase) { "Edit", "ComboBox", "Document", "Spinner", "DatePicker" };

    /// <summary>
    /// Checks that the window shows the saved picture <paramref name="name"/> (Baselines/name.png), wherever it is in the window now and at a size in <paramref name="scale"/>.
    /// The first run saves the picture of the control <paramref name="selector"/> (a panel, a group; or the whole window): the program's input fields, texts that are a value of the data row and texts with digits are left out and checked as text instead.
    /// The next <paramref name="learn"/> run(s) also leave out what still changed. Later runs fail below <paramref name="score"/>, on parts that look different, or on wrong values.
    /// </summary>
    public async Task ExpectImageAnywhere(string name, string? selector = null, double score = 0.9, string scale = "0.8-1.25", int learn = 1)
        => await Check($"{(selector ?? "window")} shows '{name}'", async () =>
        {
            var file = Path.Combine(BaselineFolder, Safe(name) + ".png");
            if (!File.Exists(file))
            {
                var scope = selector is null ? (DesktopElement)(_window ?? throw new InvalidOperationException("No window yet: call Window(\"title\") first.")) : await Find(selector);
                // the control's part of the window's picture: the same pixels the later runs search in
                var whole = (DesktopElement)(_window ?? scope);
                var wholeShot = PngImage.Decode(whole.Capture() ?? throw new InvalidOperationException("The picture could not be taken."));
                var shot = wholeShot;
                if (!ReferenceEquals(whole, scope) && scope.Bounds is { Width: > 0 } part && whole.Bounds is { Width: > 0 } frame)
                {
                    var r = (double)wholeShot.Width / frame.Width;
                    int x = Math.Clamp((int)Math.Round((part.X - frame.X) * r), 0, wholeShot.Width - 1), y = Math.Clamp((int)Math.Round((part.Y - frame.Y) * r), 0, wholeShot.Height - 1);
                    shot = wholeShot.Crop(x, y, Math.Min(wholeShot.Width - x, (int)Math.Round(part.Width * r)), Math.Min(wholeShot.Height - y, (int)Math.Round(part.Height * r)));
                }
                else if (!ReferenceEquals(whole, scope)) shot = PngImage.Decode(scope.Capture() ?? throw new InvalidOperationException("The picture could not be taken."));
                var info = new ImageReference { Width = shot.Width, Height = shot.Height, LearnLeft = Math.Max(0, learn), Captured = DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture) };
                foreach (var (box, check) in ChangingParts(scope, shot))
                {
                    info.Masks.Add(box);
                    if (check is not null) info.Checks.Add(check);
                }
                Directory.CreateDirectory(BaselineFolder);
                await File.WriteAllBytesAsync(file, shot.Encode(), Cancel);
                ImageReferenceStore.Save(file, shot, info);
                Captured[Safe(name) + "_baseline"] = $"created ({info.Masks.Count} part(s) left out, {info.Checks.Count} value check(s))";
                return;
            }

            // later runs search the whole window: the part may have moved in it
            var window = (DesktopElement)(_window ?? throw new InvalidOperationException("No window yet: call Window(\"title\") first."));
            var (reference, saved) = ImageReferenceStore.Load(file);
            var scales = ImageFinder.Scales(scale);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            PngImage screen; ImageHit? hit;
            while (true)
            {
                Cancel.ThrowIfCancellationRequested();
                screen = PngImage.Decode(window.Capture() ?? throw new InvalidOperationException("The picture could not be taken."));
                hit = ImageFinder.Find(screen, reference, saved.Masks, scales, Math.Min(0.99, score + 0.05));
                if (hit?.Score >= score || watch.ElapsedMilliseconds >= TimeoutMs || (saved.LearnLeft > 0 && hit?.Shape >= 0.6)) break;
                await Task.Delay(Math.Max(PollMs, 200), Cancel);   // the program may still be drawing
            }
            var ignore = ImageFinder.MaskOf(reference.Width, reference.Height, saved.Masks);
            if (saved.LearnLeft > 0 && hit is not null && hit.Shape >= 0.6)
            {
                var learned = ImageFinder.Differences(reference, ImageFinder.Seen(screen, hit, reference.Width, reference.Height), ignore);
                var share = learned.Sum(b => (double)b.W * b.H) / (reference.Width * reference.Height);
                if (share > 0.3)
                {
                    SaveFailurePictures(file, screen, reference, ignore, hit);
                    throw new CheckFailed("what changes by itself learned", $"{share * 100:0} % of the picture changed, too much to learn (see {Path.GetFileName(Path.ChangeExtension(file, ".diff.png"))}); delete {Path.GetFileName(file)} to take it again");
                }
                learned = WidenToControls(window, screen, hit, learned, reference, saved.Checks);
                saved.Masks.AddRange(learned);
                saved.LearnLeft--;
                ImageReferenceStore.Save(file, reference, saved);
                Captured[Safe(name) + "_learned"] = learned.Count;
                ignore = ImageFinder.MaskOf(reference.Width, reference.Height, saved.Masks);
                var colour = ImageFinder.ColourLikeness(ImageFinder.Seen(screen, hit, reference.Width, reference.Height), reference, ignore, 0, 0);
                hit = hit with { Colour = colour, Shape = Math.Max(hit.Shape, colour) };
            }
            if (hit is null || hit.Score < score)
            {
                if (hit is not null) SaveFailurePictures(file, screen, reference, ignore, hit);
                throw new CheckFailed($"at least {score * 100:0.#} % alike", hit is null ? "the control is smaller than the picture" : $"best place {hit.X},{hit.Y} (size {hit.Scale * 100:0} %) is {hit.Score * 100:0.#} % alike (shape {hit.Shape * 100:0.#} %, colours {hit.Colour * 100:0.#} %)");
            }
            Captured[Safe(name) + "_score"] = Math.Round(hit.Score * 100, 1) + " %";
            var changed = ImageFinder.ChangedParts(reference, ImageFinder.Seen(screen, hit, reference.Width, reference.Height), ignore, ImageFinder.ReachFor(hit, reference));
            if (changed.Count > 0)
            {
                SaveFailurePictures(file, screen, reference, ignore, hit);
                throw new CheckFailed("nothing in it looks different", $"{changed.Count} part(s) look different: {string.Join("; ", changed.Take(5).Select(c => $"{c.X},{c.Y} {c.W}×{c.H}"))} (see {Path.GetFileName(Path.ChangeExtension(file, ".diff.png"))})");
            }
            var problems = new List<string>();
            foreach (var check in saved.Checks.Where(c => c.Kind is "column" or "shape"))
            {
                var found = ControlsOf(check.Css);
                if (found is null) { problems.Add($"{check.Css}: not in the window"); continue; }
                var text = found.Text.Trim();
                if (check.Kind == "column")
                {
                    if (!Runtime.Values().TryGetValue(check.Expect, out var value) || value is null) continue;
                    var expected = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim() ?? string.Empty;
                    if (check.Field ? text != expected : !text.Contains(expected, StringComparison.Ordinal)) problems.Add($"{check.Css}: '{text}', the column {check.Expect} is '{expected}'");
                }
                else if (!Regex.IsMatch(text, BrowserGlobals.ShapeOf(check.Expect))) problems.Add($"{check.Css}: '{text}' does not look like '{check.Expect}'");
            }
            if (problems.Count > 0) throw new CheckFailed("the values in it right", string.Join("; ", problems));
        });

    /// <summary>The control a saved check names (selector with an optional index=), or null.</summary>
    private DesktopElement? ControlsOf(string selector)
    {
        if (_window is null || selector.Length == 0) return null;
        try
        {
            var parsed = DesktopSelector.Parse(selector);
            var all = _window.FindAll(parsed with { Index = null });
            return parsed.Index is { } i ? (i < all.Count ? all[i] : null) : all.FirstOrDefault();
        }
        catch (ArgumentException) { return null; }
    }

    /// <summary>Every control inside <paramref name="scope"/> (depth first, at most 3000), with its place.</summary>
    private static IEnumerable<DesktopElement> Inside(DesktopElement scope)
    {
        var stack = new Stack<DesktopElement>(scope.Children().Reverse());
        var count = 0;
        while (stack.Count > 0 && count++ < 3000)
        {
            var e = stack.Pop();
            yield return e;
            IReadOnlyList<DesktopElement> kids;
            try { kids = e.Children(); } catch (Exception) { kids = []; }
            for (var i = kids.Count - 1; i >= 0; i--) stack.Push(kids[i]);
        }
    }

    /// <summary>
    /// The parts of the picture that change from row to row, as the program's controls tell: input fields (the text in them) and texts that are a value of the data row or have digits;
    /// each with the check of its value (column, or the shape of its digits) when it can be found again.
    /// </summary>
    private List<(ImageBox Box, ImageValueCheck? Check)> ChangingParts(DesktopElement scope, PngImage shot)
    {
        var parts = new List<(ImageBox, ImageValueCheck?)>();
        if (scope.Bounds is not { } origin || origin.Width <= 0) return parts;
        double ratio = (double)shot.Width / origin.Width;   // the picture may be in other pixels than the places (display scaling)
        var values = Runtime.Values()
            .Select(kv => (Name: kv.Key, Value: Convert.ToString(kv.Value, CultureInfo.InvariantCulture)?.Trim() ?? string.Empty))
            .Where(v => v.Value.Length >= 3 && v.Value.Length < 200).ToList();
        string Column(string text) { text = text.Trim(); return text.Length < 3 ? string.Empty : values.FirstOrDefault(v => v.Value == text).Name ?? string.Empty; }
        foreach (var e in Inside(scope))
        {
            DesktopBounds b; string text; bool visible;
            try { if (e.Bounds is not { } bb) continue; b = bb; text = e.Text ?? string.Empty; visible = e.Visible; } catch (Exception) { continue; }
            if (!visible || b.Width <= 0 || b.Height <= 0) continue;
            var field = FieldTypes.Contains(e.ControlType);
            var column = Column(text);
            if (!field && column.Length == 0 && !Regex.IsMatch(text, @"\d")) continue;
            var inset = field ? 3 : 0;
            var x0 = Math.Max(0, (int)Math.Floor((b.X - origin.X + inset) * ratio)); var y0 = Math.Max(0, (int)Math.Floor((b.Y - origin.Y + inset) * ratio));
            var x1 = Math.Min(shot.Width, (int)Math.Ceiling((b.X + b.Width - origin.X - inset) * ratio)); var y1 = Math.Min(shot.Height, (int)Math.Ceiling((b.Y + b.Height - origin.Y - inset) * ratio));
            if (x1 - x0 <= 0 || y1 - y0 <= 0) continue;
            var why = field ? "field" : column.Length > 0 ? "value" : "changing text";
            var selector = SelectorOf(e);
            ImageValueCheck? check = selector.Length == 0 ? null
                : column.Length > 0 ? new ImageValueCheck { Css = selector, Kind = "column", Expect = column, Field = field, Why = why }
                : !field ? new ImageValueCheck { Css = selector, Kind = "shape", Expect = text.Trim(), Why = why }
                : null;
            parts.Add((new ImageBox(x0, y0, x1 - x0, y1 - y0, why), check));
        }
        return parts;
    }

    /// <summary>A selector that finds this control again in the window: its id, else type and name, with index= when several match; empty when there is none.</summary>
    private string SelectorOf(DesktopElement e)
    {
        if (_window is null) return string.Empty;
        var candidates = new List<string>();
        if (e.AutomationId.Length > 0) candidates.Add("id=" + e.AutomationId);
        if (e.Name.Length > 0 && !e.Name.Contains(';')) candidates.Add($"type={e.ControlType}; name={e.Name}");
        if (e.ClassName.Length > 0) candidates.Add($"type={e.ControlType}; class={e.ClassName}");
        candidates.Add("type=" + e.ControlType);
        foreach (var candidate in candidates)
        {
            IReadOnlyList<DesktopElement> all;
            try { all = _window.FindAll(DesktopSelector.Parse(candidate)); } catch (Exception) { continue; }
            var index = all.ToList().FindIndex(x => ReferenceEquals(x, e) || (x.Bounds == e.Bounds && x.ControlType == e.ControlType && x.Name == e.Name));
            if (index < 0) continue;
            return all.Count == 1 ? candidate : candidate + "; index=" + index;
        }
        return string.Empty;
    }

    /// <summary>The learned parts grown to the whole control there (only some letters changed this time), and the check of its value when it can be made.</summary>
    private List<ImageBox> WidenToControls(DesktopElement scope, PngImage screen, ImageHit hit, List<ImageBox> learned, PngImage reference, List<ImageValueCheck> checks)
    {
        if (scope.Bounds is not { } origin || origin.Width <= 0) return learned;
        double ratio = (double)screen.Width / origin.Width;
        var controls = Inside(scope).Select(e => { try { return (e, e.Bounds); } catch (Exception) { return (e, null); } }).Where(p => p.Item2 is { Width: > 0, Height: > 0 }).ToList();
        var values = Runtime.Values().Select(kv => (Name: kv.Key, Value: Convert.ToString(kv.Value, CultureInfo.InvariantCulture)?.Trim() ?? string.Empty)).Where(v => v.Value.Length >= 3).ToList();
        var widened = new List<ImageBox>();
        foreach (var box in learned)
        {
            // the middle of the part on the screen
            var sx = origin.X + (hit.X + (box.X + box.W / 2.0) * hit.Scale) / ratio; var sy = origin.Y + (hit.Y + (box.Y + box.H / 2.0) * hit.Scale) / ratio;
            var under = controls.Where(p => sx >= p.Item2!.Value.X && sy >= p.Item2.Value.Y && sx < p.Item2.Value.X + p.Item2.Value.Width && sy < p.Item2.Value.Y + p.Item2.Value.Height)
                .OrderBy(p => (long)p.Item2!.Value.Width * p.Item2.Value.Height).FirstOrDefault();
            var grown = box;
            if (under.e is not null && under.Item2 is { } b)
            {
                var ex = ((b.X - origin.X) * ratio - hit.X) / hit.Scale; var ey = ((b.Y - origin.Y) * ratio - hit.Y) / hit.Scale;
                var ew = b.Width * ratio / hit.Scale; var eh = b.Height * ratio / hit.Scale;
                if (ew * eh < reference.Width * reference.Height / 3.0)
                {
                    int x0 = Math.Max(0, (int)Math.Floor(Math.Min(box.X, ex))), y0 = Math.Max(0, (int)Math.Floor(Math.Min(box.Y, ey)));
                    int x1 = Math.Min(reference.Width, (int)Math.Ceiling(Math.Max(box.X + box.W, ex + ew))), y1 = Math.Min(reference.Height, (int)Math.Ceiling(Math.Max(box.Y + box.H, ey + eh)));
                    grown = new ImageBox(x0, y0, x1 - x0, y1 - y0, "learned");
                }
                var text = under.e.Text?.Trim() ?? string.Empty; var selector = SelectorOf(under.e);
                var column = text.Length >= 3 ? values.FirstOrDefault(v => v.Value == text).Name : null;
                if (selector.Length > 0 && column is { Length: > 0 }) checks.Add(new ImageValueCheck { Css = selector, Kind = "column", Expect = column, Field = FieldTypes.Contains(under.e.ControlType), Why = "learned" });
                else if (selector.Length > 0 && Regex.IsMatch(text, @"\d") && text.Length < 200) checks.Add(new ImageValueCheck { Css = selector, Kind = "shape", Expect = text, Why = "learned" });
            }
            widened.Add(grown);
        }
        return widened;
    }

    private static void SaveFailurePictures(string file, PngImage screen, PngImage reference, bool[] ignore, ImageHit hit)
    {
        var framed = new PngImage(screen.Width, screen.Height, (byte[])screen.Rgba.Clone());
        DesktopImages.DrawFrame(framed, hit.X, hit.Y, hit.Width, hit.Height, 3);
        File.WriteAllBytes(Path.ChangeExtension(file, ".actual.png"), framed.Encode());
        var seen = ImageFinder.Seen(screen, hit, reference.Width, reference.Height);
        var a = new PngImage(reference.Width, reference.Height, (byte[])reference.Rgba.Clone()); var b = new PngImage(seen.Width, seen.Height, (byte[])seen.Rgba.Clone());
        for (var i = 0; i < ignore.Length; i++) if (ignore[i]) for (var c = 0; c < 3; c++) { a.Rgba[i * 4 + c] = 0; b.Rgba[i * 4 + c] = 0; }
        File.WriteAllBytes(Path.ChangeExtension(file, ".diff.png"), DesktopImages.DiffImage(a, b, 40).Encode());
    }
}
