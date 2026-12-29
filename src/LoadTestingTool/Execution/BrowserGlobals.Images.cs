using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using LoadTestingTool.Execution.Desktop;
using Microsoft.Playwright;

namespace LoadTestingTool.Execution;

/// <summary>What is saved next to a smart picture (Baselines/name.json): its size, the parts left out and the values checked on the page instead.</summary>
public sealed class ImageReference
{
    public int Width { get; set; }
    public int Height { get; set; }
    public List<ImageBox> Masks { get; set; } = [];
    public List<ImageValueCheck> Checks { get; set; } = [];
    /// <summary>How many of the next runs still learn the parts that change by themselves (1 after a capture: the second run learns, the third one checks).</summary>
    public int LearnLeft { get; set; }
    public string Captured { get; set; } = string.Empty;
    /// <summary>Where on the page the picture was last seen, to show the empty place when it is gone.</summary>
    public PicturePlace? Place { get; set; }
}

/// <summary>A place on a page: the frame (as in <see cref="ImageValueCheck.Frame"/>) and the box in that frame's document (scrolling does not move it).</summary>
public sealed record PicturePlace(string Frame, double X, double Y, double W, double H);

/// <summary>A value that is left out of the picture and checked on the page: <c>column</c> = the data row's column <see cref="Expect"/>, <c>shape</c> = looks like <see cref="Expect"/> (digits may differ), <c>any</c> = not checked.</summary>
public sealed class ImageValueCheck
{
    public string Css { get; set; } = string.Empty;
    public string Kind { get; set; } = "any";
    public string Expect { get; set; } = string.Empty;
    public bool Field { get; set; }
    /// <summary>The frame it is in: <c>name:main</c> or <c>url:https://…/page.asp</c>; empty = the top page.</summary>
    public string Frame { get; set; } = string.Empty;
    public string Why { get; set; } = string.Empty;
}

/// <summary>The smart pictures of a Baselines folder: name.png with name.json (what is left out and checked) and name.preview.png (the picture with the left-out parts shaded).</summary>
public static class ImageReferenceStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    /// <summary>The pictures of a folder that have their .json (the smart ones), by name.</summary>
    public static IReadOnlyList<string> List(string folder) =>
        Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*.json").Select(j => Path.ChangeExtension(j, ".png")).Where(File.Exists).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList()
            : [];

    public static (PngImage Picture, ImageReference Info) Load(string pngPath)
    {
        var picture = PngImage.Decode(File.ReadAllBytes(pngPath));
        var json = Path.ChangeExtension(pngPath, ".json");
        var info = File.Exists(json) ? JsonSerializer.Deserialize<ImageReference>(File.ReadAllText(json), Json) ?? new() : new ImageReference();
        info.Width = picture.Width; info.Height = picture.Height;
        return (picture, info);
    }

    public static void Save(string pngPath, PngImage picture, ImageReference info)
    {
        File.WriteAllText(Path.ChangeExtension(pngPath, ".json"), JsonSerializer.Serialize(info, Json));
        File.WriteAllBytes(Path.ChangeExtension(pngPath, ".preview.png"), ImageFinder.Preview(picture, info.Masks).Encode());
    }

    /// <summary>Deletes the picture and everything saved with it: the next run takes it again.</summary>
    public static void Forget(string pngPath)
    {
        foreach (var ext in new[] { ".png", ".json", ".preview.png", ".actual.png", ".diff.png" })
        {
            var file = Path.ChangeExtension(pngPath, ext);
            if (File.Exists(file)) File.Delete(file);
        }
    }
}

public sealed partial class BrowserGlobals
{
    private static readonly JsonSerializerOptions ImageJson = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    /// <summary>
    /// Checks that a part of the page looks like the saved picture <paramref name="name"/> (Baselines/name.png), wherever it is now and at any size in <paramref name="scale"/>.
    /// The first run saves the picture: the <paramref name="area"/> ("x,y,width,height" in the window, the picker's dragged rectangle, then optionally "|x,y,w,h; …" parts to leave out),
    /// else the element <paramref name="within"/>. Fields and texts that change (values of the data row, dates, numbers) are left out of the picture by themselves and checked on the page instead.
    /// The next <paramref name="learn"/> run(s) also leave out what still changed. Later runs search the picture in <paramref name="within"/> (or the window) and fail below <paramref name="score"/>.
    /// </summary>
    /// <param name="frame">The frame <paramref name="within"/> is in (its name, or a part of its address); empty = the top page. Fields and texts in every frame are left out and checked anyway.</param>
    public Task ExpectImage(IPage tab, string name, string area = "", string within = "", double score = 0.9, string scale = "0.8-1.25", int learn = 1, int timeoutMs = 5000, string frame = "") =>
        ExpectImageCoreAsync(tab, name, area, () => within.Trim().Length == 0 ? null : FrameNamed(tab, frame).Locator(within).First, within, score, scale, learn, timeoutMs);

    /// <summary>The same with the element to search in given as a locator (the picker writes this one: the element round the dragged area, in its frame); the area is then relative to that element.</summary>
    public Task ExpectImage(IPage tab, string name, string area, ILocator within, double score = 0.9, string scale = "0.8-1.25", int learn = 1, int timeoutMs = 5000) =>
        ExpectImageCoreAsync(tab, name, area, () => within.First, within.ToString() ?? "the element", score, scale, learn, timeoutMs);

    private async Task ExpectImageCoreAsync(IPage tab, string name, string area, Func<ILocator?> Within, string within, double score, string scale, int learn, int timeoutMs)
    {
        var safe = string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        var file = Path.Combine(BaselineFolder, safe + ".png");
        var infoFile = Path.ChangeExtension(file, ".json");
        if (!File.Exists(file)) { await CaptureImageAsync(tab, name, file, infoFile, area, Within(), learn); return; }

        var reference = PngImage.Decode(await File.ReadAllBytesAsync(file));
        var info = File.Exists(infoFile) ? JsonSerializer.Deserialize<ImageReference>(await File.ReadAllTextAsync(infoFile), ImageJson) ?? new() : new ImageReference { Width = reference.Width, Height = reference.Height };
        var scales = ImageFinder.Scales(scale);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        ImageHit? hit; PngImage screen; (double X, double Y) origin; var fullPage = false;
        while (true)
        {
            // an element that is hidden or gone has no picture: say so after the time it may take to appear, and show where it was
            if (Within() is { } holder && !await holder.IsVisibleAsync())
            {
                if (watch.ElapsedMilliseconds < timeoutMs) { await Task.Delay(250, Cancel); continue; }
                var there = await holder.CountAsync() > 0;
                throw await MissingPictureAsync(tab, name, file, info.Place, holder, $"The picture '{name}' is not shown: its element ({within}) is {(there ? "hidden" : "not on the page")}.");
            }
            (screen, origin) = await SearchPictureAsync(tab, Within(), false);
            hit = ImageFinder.Find(screen, reference, info.Masks, scales, Math.Min(0.99, score + 0.05));
            if (hit?.Score >= score) break;
            if (watch.ElapsedMilliseconds >= timeoutMs)
            {
                if (within.Length == 0)
                {
                    // not in the window: maybe further down the page
                    var (page, _) = await SearchPictureAsync(tab, null, true);
                    var further = ImageFinder.Find(page, reference, info.Masks, scales, Math.Min(0.99, score + 0.05));
                    if (further is not null && (hit is null || further.Score > hit.Score)) { hit = further; screen = page; fullPage = true; }
                }
                break;
            }
            if (info.LearnLeft > 0 && hit?.Shape >= 0.6) break;   // a learning run takes what it sees now
            await Task.Delay(250, Cancel);
        }

        var ignore = ImageFinder.MaskOf(reference.Width, reference.Height, info.Masks);
        if (info.LearnLeft > 0 && hit is not null && hit.Shape >= 0.6 && hit.Score < 0.999)
        {
            var seen = ImageFinder.Seen(screen, hit, reference.Width, reference.Height);
            var learned = ImageFinder.Differences(reference, seen, ignore);
            var share = learned.Sum(b => (double)b.W * b.H) / (reference.Width * reference.Height);
            if (share > 0.3)
            {
                await SaveFailurePicturesAsync(file, screen, reference, ignore, hit);
                throw new PlaywrightException($"The picture '{name}' changed too much to learn what changes by itself ({share * 100:0} % of it; see {Path.GetFileName(Path.ChangeExtension(file, ".diff.png"))}). Delete {Path.GetFileName(file)} to take it again.{KeptPictures(file)}");
            }
            if (!fullPage) learned = await WidenToElementsAsync(tab, learned, hit, origin, reference, info.Checks);
            info.Masks.AddRange(learned);
            info.LearnLeft--;
            await SaveReferenceInfoAsync(file, infoFile, reference, info);
            Runtime.Log($"ExpectImage '{name}': learned {learned.Count} part(s) that change by themselves{(info.LearnLeft > 0 ? $"; {info.LearnLeft} learning run(s) left" : string.Empty)}.");
            ignore = ImageFinder.MaskOf(reference.Width, reference.Height, info.Masks);
            hit = hit with { Colour = ImageFinder.ColourLikeness(ImageFinder.Seen(screen, hit, reference.Width, reference.Height), reference, ignore, 0, 0) };
            hit = hit with { Shape = Math.Max(hit.Shape, hit.Colour) };
        }
        else if (info.LearnLeft > 0 && hit is not null && hit.Score >= score) { info.LearnLeft--; await SaveReferenceInfoAsync(file, infoFile, reference, info); }

        if (hit is null || hit.Score < score)
        {
            if (hit is not null) await SaveFailurePicturesAsync(file, screen, reference, ignore, hit);
            // a dragged area: the element round it is there, the picture in it is not
            if (area.Trim().Length > 0 || within.Length == 0) await ShowMissingAsync(tab, $"The picture '{name}' is not here", info.Place, null);
            throw new PlaywrightException(hit is null
                ? $"The picture '{name}' was not found: the place searched{(within.Length > 0 ? $" ({within})" : string.Empty)} is smaller than the picture."
                : $"The picture '{name}' was not found{(within.Length > 0 ? $" in {within}" : string.Empty)}: the best place ({hit.X},{hit.Y}, size {hit.Scale * 100:0} %) is {hit.Score * 100:0.#} % alike (shape {hit.Shape * 100:0.#} %, colours {hit.Colour * 100:0.#} %); it must be {score * 100:0.#} %. See {Path.GetFileName(Path.ChangeExtension(file, ".actual.png"))} and {Path.GetFileName(Path.ChangeExtension(file, ".diff.png"))}.{KeptPictures(file)}");
        }

        // found: but nothing in it may look different (a button of another colour has almost the same shape)
        var changed = ImageFinder.ChangedParts(reference, ImageFinder.Seen(screen, hit, reference.Width, reference.Height), ignore, ImageFinder.ReachFor(hit, reference));
        if (changed.Count > 0)
        {
            await SaveFailurePicturesAsync(file, screen, reference, ignore, hit);
            throw new PlaywrightException($"The picture '{name}' was found{(within.Length > 0 ? $" in {within}" : string.Empty)} at {hit.X},{hit.Y} (size {hit.Scale * 100:0} %), but {changed.Count} part(s) of it look different: {string.Join("; ", changed.Take(5).Select(c => $"{c.X},{c.Y} {c.W}×{c.H}"))} (in the saved picture's pixels; see {Path.GetFileName(Path.ChangeExtension(file, ".diff.png"))}).{KeptPictures(file)}");
        }

        // where it is now, for the day it is gone (a picture taken by an earlier version has no place yet)
        if (info.Place is null && !fullPage && File.Exists(infoFile))
        {
            info.Place = await PlaceAsync(tab, origin.X + hit.X, origin.Y + hit.Y, hit.Width, hit.Height);
            await SaveReferenceInfoAsync(file, infoFile, reference, info);
        }

        // the left-out values are checked on the page
        var problems = new List<string>();
        foreach (var check in info.Checks.Where(c => c.Kind is "column" or "shape"))
        {
            var element = FrameOf(tab, check.Frame).Locator(check.Css).First;
            if (await element.CountAsync() == 0) { problems.Add($"{check.Css}: not on the page"); continue; }
            var text = (check.Field ? await element.InputValueAsync() : await element.InnerTextAsync()).Trim();
            if (check.Kind == "column")
            {
                if (!Runtime.Values().TryGetValue(check.Expect, out var value) || value is null) continue;   // the column is not in this data row
                var expected = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim() ?? string.Empty;
                if (check.Field ? text != expected : !text.Contains(expected, StringComparison.Ordinal)) problems.Add($"{check.Css}: '{Short(text)}', the column {check.Expect} is '{Short(expected)}'");
            }
            else if (!Regex.IsMatch(text, ShapeOf(check.Expect))) problems.Add($"{check.Css}: '{Short(text)}' does not look like '{Short(check.Expect)}'");
        }
        if (problems.Count > 0)
        {
            await SaveFailurePicturesAsync(file, screen, reference, ignore, hit);
            throw new PlaywrightException($"The picture '{name}' was found, but {problems.Count} value(s) in it are wrong: {string.Join("; ", problems)}.{KeptPictures(file, difference: false)}");
        }
    }

    /// <summary>A box of the window as a place on the page: in the smallest frame that holds its middle, counted from the top of that frame's document.</summary>
    private static async Task<PicturePlace?> PlaceAsync(IPage tab, double x, double y, double w, double h)
    {
        try
        {
            var (cx, cy) = (x + w / 2, y + h / 2);
            var f = (await FramesAsync(tab)).Where(f => cx >= f.X && cy >= f.Y && cx < f.X + f.W && cy < f.Y + f.H).OrderBy(f => f.W * f.H).First();
            var scroll = await f.Frame.EvaluateAsync<double[]>("() => [window.scrollX, window.scrollY]");
            return new PicturePlace(f.Key, Math.Round(x - f.X + scroll[0]), Math.Round(y - f.Y + scroll[1]), Math.Round(w), Math.Round(h));
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException) { return null; }
    }

    /// <summary>Shows the empty place of a picture that is gone, keeps a picture of the window with it (name.actual.png), and gives the error to throw.</summary>
    private async Task<PlaywrightException> MissingPictureAsync(IPage tab, string name, string file, PicturePlace? place, ILocator element, string message)
    {
        try
        {
            await ShowMissingAsync(tab, $"The picture '{name}' is not shown here", place, element, always: true);
            await tab.ScreenshotAsync(new PageScreenshotOptions { Path = Path.ChangeExtension(file, ".actual.png"), Animations = ScreenshotAnimations.Disabled, Style = "[data-tst-panel] { display: none !important; }", Timeout = 5000 });
            message += $" See {Path.GetFileName(Path.ChangeExtension(file, ".actual.png"))}.{KeptPictures(file, difference: false)}";
            if (!Visual) await PageNotes.ClearAsync(tab);
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException or IOException) { }
        return new PlaywrightException(message);
    }

    /// <summary>Draws a red rectangle where something should have been: at the place it was last seen, else round what its hidden element sits in, else as a line at the top of the page.</summary>
    private async Task ShowMissingAsync(IPage tab, string text, PicturePlace? place, ILocator? element, bool always = false)
    {
        if (!Visual && !always) return;
        if (!await PageNotes.MissingAsync(place is null ? null : FrameOf(tab, place.Frame), tab, element, text, place)) return;
        _missingShown = true;
        MissingShownAt = Environment.TickCount64;
    }
    private bool _missingShown;
    /// <summary>When the last red rectangle was drawn (the window stays a moment, so it can be seen).</summary>
    internal long? MissingShownAt { get; private set; }

    /// <summary>Where the pictures of a failure are kept, one set for each row (the Screenshots folder of the suite; the ones in Baselines are replaced by the next failure). Null: only in Baselines.</summary>
    internal string? FailedPicturesFolder { get; set; }

    /// <summary>Copies the pictures of this failure and names them in the error text, so the Overview can open them.</summary>
    private string KeptPictures(string file, bool difference = true)
    {
        var text = string.Empty;
        try
        {
            var stem = $"{Path.GetFileNameWithoutExtension(file)}-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid().ToString("N")[..4]}";
            foreach (var (what, extension) in difference ? new[] { ("picture now", ".actual.png"), ("difference", ".diff.png") } : [("picture now", ".actual.png")])
            {
                var made = Path.ChangeExtension(file, extension);
                if (!File.Exists(made)) continue;
                if (FailedPicturesFolder is { } folder)
                {
                    Directory.CreateDirectory(folder);
                    var copy = Path.Combine(folder, stem + extension);
                    File.Copy(made, copy, true); made = copy;
                }
                text += $" ({what}: {Path.GetFullPath(made)})";
            }
            if (File.Exists(file)) text += $" (saved picture: {Path.GetFullPath(file)})";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return text;
    }

    private static string Short(string text) => text.Length > 60 ? text[..60] + "…" : text;

    /// <summary>A pattern for a text whose digits may change: "Order 4711" → <c>Order \d+</c>, "2026-12-19" → <c>\d+-\d+-\d+</c>.</summary>
    public static string ShapeOf(string text) => string.Concat(Regex.Split(text.Trim(), @"(\d+)").Select(part => part.Length > 0 && char.IsDigit(part[0]) ? @"\d+" : Regex.Escape(part).Replace(@"\ ", @"\s+")));

    private async Task CaptureImageAsync(IPage tab, string name, string file, string infoFile, string area, ILocator? within, int learn)
    {
        float x, y, w, h; var ignored = new List<ImageBox>();
        if (area.Trim().Length > 0)
        {
            // an area with an element: relative to the element's top left corner
            float baseX = 0, baseY = 0;
            if (within is not null)
            {
                await within.ScrollIntoViewIfNeededAsync();
                if (await within.BoundingBoxAsync() is { } holder) (baseX, baseY) = (holder.X, holder.Y);
            }
            var parts = area.Split('|', 2);
            var n = parts[0].Split(',').Select(v => float.Parse(v.Trim(), CultureInfo.InvariantCulture)).ToArray();
            if (n.Length != 4) throw new ArgumentException($"An area looks like 'x,y,width,height', not '{parts[0]}'.");
            (x, y, w, h) = (n[0] + baseX, n[1] + baseY, n[2], n[3]);
            if (parts.Length > 1)
                foreach (var part in parts[1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var m = part.Split(',').Select(v => (int)Math.Round(double.Parse(v.Trim(), CultureInfo.InvariantCulture))).ToArray();
                    if (m.Length == 4) ignored.Add(new ImageBox(m[0], m[1], m[2], m[3], "left out"));
                }
        }
        else if (within is not null)
        {
            var element = within;
            await element.ScrollIntoViewIfNeededAsync();
            var box = await element.BoundingBoxAsync() ?? throw new PlaywrightException($"ExpectImage: '{within}' is not on the page, so there is nothing to take a picture of.");
            (x, y, w, h) = (box.X, box.Y, box.Width, box.Height);
        }
        else
        {
            var size = tab.ViewportSize;
            (x, y, w, h) = (0, 0, size?.Width ?? 1280, size?.Height ?? 720);
        }
        var shot = PngImage.Decode(await tab.ScreenshotAsync(new PageScreenshotOptions { Clip = new Clip { X = x, Y = y, Width = w, Height = h }, Animations = ScreenshotAnimations.Disabled, Scale = ScreenshotScale.Css, Caret = ScreenshotCaret.Hide, Style = PageNotes.OutOfPictures }));
        var values = Runtime.Values()
            .Select(kv => (Name: kv.Key, Value: Convert.ToString(kv.Value, CultureInfo.InvariantCulture)?.Trim() ?? string.Empty))
            .Where(v => v.Value.Length >= 3 && v.Value.Length < 200 && !v.Value.StartsWith('{') && !v.Value.StartsWith('['))
            .Select(v => new { name = v.Name, value = v.Value }).ToArray();
        var found = new List<(JsonElement Item, string Frame)>();
        foreach (var f in await FramesAsync(tab))
        {
            // the area as the frame sees it (its own window starts at the frame's top left corner); what comes back is relative to the area already
            if (f.X >= x + w || f.Y >= y + h || f.X + f.W <= x || f.Y + f.H <= y) continue;
            try
            {
                using var doc = JsonDocument.Parse(await f.Frame.EvaluateAsync<string>(CaptureScript, new { r = new { x = x - f.X, y = y - f.Y, w = (double)w, h = (double)h }, values }));
                found.AddRange(doc.RootElement.EnumerateArray().Select(e => (e.Clone(), f.Key)));
            }
            catch (PlaywrightException) { /* a frame that went away or cannot be read */ }
        }
        var info = new ImageReference { Width = shot.Width, Height = shot.Height, LearnLeft = Math.Max(0, learn), Captured = DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture) };
        // the picture is in CSS pixels; a box from the page is too, so they line up
        foreach (var (item, frameKey) in found)
        {
            var box = new ImageBox(item.GetProperty("x").GetInt32(), item.GetProperty("y").GetInt32(), item.GetProperty("w").GetInt32(), item.GetProperty("h").GetInt32(), item.GetProperty("why").GetString() ?? string.Empty);
            if (box.W <= 0 || box.H <= 0) continue;
            info.Masks.Add(box);
            info.Checks.Add(new ImageValueCheck { Css = item.GetProperty("css").GetString() ?? string.Empty, Kind = item.GetProperty("kind").GetString() ?? "any", Expect = item.GetProperty("expect").GetString() ?? string.Empty, Field = item.GetProperty("field").GetBoolean(), Why = box.Why, Frame = frameKey });
        }
        info.Masks.AddRange(ignored);
        info.Place = await PlaceAsync(tab, x, y, w, h);
        Directory.CreateDirectory(BaselineFolder);
        await File.WriteAllBytesAsync(file, shot.Encode());
        await SaveReferenceInfoAsync(file, infoFile, shot, info);
        Runtime.Log($"ExpectImage '{name}': picture saved ({shot.Width}×{shot.Height}, {info.Masks.Count} part(s) left out, {info.Checks.Count(c => c.Kind != "any")} value check(s)). See {Path.GetFileName(Path.ChangeExtension(file, ".preview.png"))}.");
    }

    private static Task SaveReferenceInfoAsync(string file, string infoFile, PngImage reference, ImageReference info)
    {
        ImageReferenceStore.Save(file, reference, info);
        return Task.CompletedTask;
    }

    /// <summary>The picture to search in: the element <paramref name="within"/>, or the window (the whole page when <paramref name="fullPage"/>), with where its top left corner is in the window.</summary>
    private static async Task<(PngImage Picture, (double X, double Y) Origin)> SearchPictureAsync(IPage tab, ILocator? within, bool fullPage)
    {
        if (within is not null)
        {
            var element = within;
            var bytes = await element.ScreenshotAsync(new LocatorScreenshotOptions { Animations = ScreenshotAnimations.Disabled, Scale = ScreenshotScale.Css, Caret = ScreenshotCaret.Hide, Style = PageNotes.OutOfPictures });
            var box = await element.BoundingBoxAsync();
            return (PngImage.Decode(bytes), (box?.X ?? 0, box?.Y ?? 0));
        }
        var shot = await tab.ScreenshotAsync(new PageScreenshotOptions { FullPage = fullPage, Animations = ScreenshotAnimations.Disabled, Scale = ScreenshotScale.Css, Caret = ScreenshotCaret.Hide, Style = PageNotes.OutOfPictures });
        return (PngImage.Decode(shot), (0, 0));
    }

    /// <summary>
    /// For the parts a learning run found changing: the element on the page there. The part grows to the whole text or field (only some letters changed this time: "Good morning" → "Good evening"),
    /// and its value is still checked when it can be (its digits' shape, or the data row's column).
    /// </summary>
    private async Task<List<ImageBox>> WidenToElementsAsync(IPage tab, List<ImageBox> learned, ImageHit hit, (double X, double Y) origin, PngImage reference, List<ImageValueCheck> checks)
    {
        var points = learned.Select(b => new { x = origin.X + hit.X + (b.X + b.W / 2.0) * hit.Scale, y = origin.Y + hit.Y + (b.Y + b.H / 2.0) * hit.Scale }).ToArray();
        var values = Runtime.Values().Select(kv => new { name = kv.Key, value = Convert.ToString(kv.Value, CultureInfo.InvariantCulture)?.Trim() ?? string.Empty }).Where(v => v.value.Length >= 3 && v.value.Length < 200).ToArray();
        // each point is asked in the frame it is in (the smallest frame round it), in that frame's own window
        var frames = await FramesAsync(tab);
        var found = new JsonElement?[points.Length]; var frameOf = new string[points.Length];
        foreach (var group in points.Select((pt, i) => (pt, i, f: frames.Where(f => pt.x >= f.X && pt.y >= f.Y && pt.x < f.X + f.W && pt.y < f.Y + f.H).OrderBy(f => f.W * f.H).First())).GroupBy(g => g.f.Key))
        {
            var f = group.First().f;
            try
            {
                using var doc = JsonDocument.Parse(await f.Frame.EvaluateAsync<string>(PointScript, new { points = group.Select(g => new { x = g.pt.x - f.X, y = g.pt.y - f.Y }).ToArray(), values }));
                var answers = doc.RootElement.EnumerateArray().ToList();
                var k = 0;
                foreach (var g in group)
                {
                    // the element's box back in the window's pixels
                    var a = answers[k++];
                    var moved = JsonSerializer.SerializeToElement(new { kind = a.GetProperty("kind").GetString(), css = a.GetProperty("css").GetString(), expect = a.GetProperty("expect").GetString(), field = a.GetProperty("field").GetBoolean(), x = a.GetProperty("x").GetDouble() + f.X, y = a.GetProperty("y").GetDouble() + f.Y, w = a.GetProperty("w").GetDouble(), h = a.GetProperty("h").GetDouble() });
                    found[g.i] = moved; frameOf[g.i] = f.Key;
                }
            }
            catch (PlaywrightException) { }
        }
        var widened = new List<ImageBox>();
        for (var i = 0; i < learned.Count; i++)
        {
            var box = learned[i];
            if (found[i] is { } item && item.GetProperty("w").GetDouble() > 0)
            {
                // the element's box in the saved picture's pixels; a big container (a third of the picture or more) is not taken
                var ex = (item.GetProperty("x").GetDouble() - origin.X - hit.X) / hit.Scale; var ey = (item.GetProperty("y").GetDouble() - origin.Y - hit.Y) / hit.Scale;
                var ew = item.GetProperty("w").GetDouble() / hit.Scale; var eh = item.GetProperty("h").GetDouble() / hit.Scale;
                if (ew * eh < reference.Width * reference.Height / 3.0)
                {
                    int x0 = Math.Max(0, (int)Math.Floor(Math.Min(box.X, ex - 2))), y0 = Math.Max(0, (int)Math.Floor(Math.Min(box.Y, ey - 1)));
                    int x1 = Math.Min(reference.Width, (int)Math.Ceiling(Math.Max(box.X + box.W, ex + ew + 2))), y1 = Math.Min(reference.Height, (int)Math.Ceiling(Math.Max(box.Y + box.H, ey + eh + 1)));
                    box = new ImageBox(x0, y0, x1 - x0, y1 - y0, "learned");
                }
                var kind = item.GetProperty("kind").GetString() ?? "any";
                if (kind != "any") checks.Add(new ImageValueCheck { Css = item.GetProperty("css").GetString() ?? string.Empty, Kind = kind, Expect = item.GetProperty("expect").GetString() ?? string.Empty, Field = item.GetProperty("field").GetBoolean(), Why = "learned", Frame = frameOf[i] });
            }
            widened.Add(box);
        }
        return widened;
    }

    /// <summary>The top page and every frame in it, with where the frame's own window is in the top window (CSS pixels) and a key to find it again.</summary>
    private static async Task<List<(IFrame Frame, double X, double Y, double W, double H, string Key)>> FramesAsync(IPage tab)
    {
        var list = new List<(IFrame, double, double, double, double, string)> { (tab.MainFrame, 0, 0, 1e7, 1e7, string.Empty) };
        foreach (var frame in tab.Frames)
        {
            if (frame == tab.MainFrame || frame.IsDetached) continue;
            try
            {
                var element = await frame.FrameElementAsync();
                if (await element.BoundingBoxAsync() is not { } box) continue;
                var inset = await element.EvaluateAsync<double[]>("e => [e.clientLeft, e.clientTop, e.clientWidth || 0, e.clientHeight || 0]");
                list.Add((frame, box.X + inset[0], box.Y + inset[1], inset[2] > 0 ? inset[2] : box.Width, inset[3] > 0 ? inset[3] : box.Height, KeyOf(frame)));
            }
            catch (PlaywrightException) { }
        }
        return list;
    }

    private static string KeyOf(IFrame frame) => frame.Name.Length > 0 ? "name:" + frame.Name : "url:" + frame.Url.Split('?', '#')[0];

    /// <summary>The frame a check was made in (by name, else address), or the top page.</summary>
    private static IFrame FrameOf(IPage tab, string key)
    {
        if (key.Length == 0) return tab.MainFrame;
        var named = key.StartsWith("name:") ? tab.Frames.FirstOrDefault(f => f.Name == key[5..]) : tab.Frames.FirstOrDefault(f => KeyOf(f) == key);
        return named ?? tab.MainFrame;
    }

    /// <summary>The frame of a frame argument: its name, or a part of its address; empty = the top page.</summary>
    private static IFrame FrameNamed(IPage tab, string frame)
    {
        if (frame.Trim().Length == 0) return tab.MainFrame;
        return tab.Frames.FirstOrDefault(f => f.Name.Equals(frame.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? tab.Frames.FirstOrDefault(f => f.Url.Contains(frame.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new PlaywrightException($"ExpectImage: there is no frame '{frame}' (frames: {string.Join(", ", tab.Frames.Where(f => f != tab.MainFrame).Select(f => f.Name.Length > 0 ? f.Name : f.Url))}).");
    }

    private static async Task SaveFailurePicturesAsync(string file, PngImage screen, PngImage reference, bool[] ignore, ImageHit hit)
    {
        var framed = new PngImage(screen.Width, screen.Height, (byte[])screen.Rgba.Clone());
        DesktopImages.DrawFrame(framed, hit.X, hit.Y, hit.Width, hit.Height, 3);
        await File.WriteAllBytesAsync(Path.ChangeExtension(file, ".actual.png"), framed.Encode());
        var seen = ImageFinder.Seen(screen, hit, reference.Width, reference.Height);
        var a = new PngImage(reference.Width, reference.Height, (byte[])reference.Rgba.Clone()); var b = new PngImage(seen.Width, seen.Height, (byte[])seen.Rgba.Clone());
        for (var i = 0; i < ignore.Length; i++) if (ignore[i]) for (var c = 0; c < 3; c++) { a.Rgba[i * 4 + c] = 0; b.Rgba[i * 4 + c] = 0; }
        await File.WriteAllBytesAsync(Path.ChangeExtension(file, ".diff.png"), DesktopImages.DiffImage(a, b, 40).Encode());
    }

    private const string Helpers = """
        const css = el => {
          const parts = [];
          while (el && el.nodeType === 1 && el !== document.body && el !== document.documentElement) {
            if (el.id && document.querySelectorAll('#' + CSS.escape(el.id)).length === 1) { parts.unshift('#' + CSS.escape(el.id)); return parts.join(' > '); }
            let i = 1, s = el; while ((s = s.previousElementSibling)) if (s.tagName === el.tagName) i++;
            parts.unshift(el.tagName.toLowerCase() + ':nth-of-type(' + i + ')'); el = el.parentElement;
          }
          return ['body'].concat(parts).join(' > ');
        };
        const column = t => { t = (t || '').trim(); if (t.length < 3) return ''; const v = values.find(v => v.value === t); return v ? v.name : ''; };
        const isField = el => el.matches('input, textarea, select');
        const valueOf = el => el.matches('select') ? ((el.selectedOptions[0] || {}).text || '') : ('value' in el ? el.value : el.innerText);
        """;

    private const string CaptureScript = "({ r, values }) => {" + Helpers + """
          const out = [];
          const meets = b => !(b.right <= r.x || b.bottom <= r.y || b.left >= r.x + r.w || b.top >= r.y + r.h) && b.right > 0 && b.bottom > 0 && b.left < innerWidth && b.top < innerHeight;
          const clip = b => { const x = Math.max(b.left, r.x, 0), y = Math.max(b.top, r.y, 0); return { x: Math.round(x - r.x), y: Math.round(y - r.y), w: Math.round(Math.min(b.right, r.x + r.w, innerWidth) - x), h: Math.round(Math.min(b.bottom, r.y + r.h, innerHeight) - y) }; };
          // fields: what is typed in them is data, the field itself stays in the picture (its border)
          for (const el of document.querySelectorAll('input:not([type=hidden]):not([type=checkbox]):not([type=radio]):not([type=button]):not([type=submit]):not([type=reset]):not([type=image]), textarea, select, [contenteditable=""], [contenteditable=true]')) {
            const b = el.getBoundingClientRect(); if (!b.width || !b.height || !meets(b)) continue;
            const c = clip({ left: b.left + 3, top: b.top + 3, right: b.right - 3, bottom: b.bottom - 3 });
            if (c.w <= 0 || c.h <= 0) continue;
            const col = column(valueOf(el));
            out.push({ ...c, why: 'field', css: css(el), kind: col ? 'column' : 'any', expect: col, field: isField(el) });
          }
          // texts that are a value of the data row or have digits (dates, times, numbers, ids)
          const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
          for (let n; (n = walker.nextNode());) {
            const t = n.textContent.trim(); if (!t) continue;
            const p = n.parentElement; if (!p || p.closest('input, textarea, select, script, style, [contenteditable=""], [contenteditable=true]')) continue;
            const col = column(t);
            if (!col && !/\d/.test(t)) continue;
            const range = document.createRange(); range.selectNodeContents(n); const b = range.getBoundingClientRect();
            if (!b.width || !b.height || !meets(b)) continue;
            const c = clip({ left: b.left - 2, top: b.top - 1, right: b.right + 2, bottom: b.bottom + 1 });
            if (c.w <= 0 || c.h <= 0) continue;
            out.push({ ...c, why: col ? 'value' : 'changing text', css: css(p), kind: col ? 'column' : 'shape', expect: col || t, field: false });
          }
          return JSON.stringify(out);
        }
        """;

    private const string PointScript = "({ points, values }) => {" + Helpers + """
          return JSON.stringify(points.map(pt => {
            const el = document.elementFromPoint(pt.x, pt.y);
            if (!el) return { kind: 'any', css: '', expect: '', field: false, x: 0, y: 0, w: 0, h: 0 };
            // the box of its text (a block element is wider than its words), else of the element
            let b = el.getBoundingClientRect();
            if (!isField(el)) { const range = document.createRange(); range.selectNodeContents(el); const t = range.getBoundingClientRect(); if (t.width && t.height) b = t; }
            const at = { x: b.left, y: b.top, w: b.width, h: b.height };
            const text = (valueOf(el) || '').trim();
            const col = column(text);
            if (col) return { kind: 'column', css: css(el), expect: col, field: isField(el), ...at };
            if (/\d/.test(text) && text.length < 200) return { kind: 'shape', css: css(el), expect: text, field: isField(el), ...at };
            return { kind: 'any', css: css(el), expect: '', field: false, ...at };
          }));
        }
        """;
}
