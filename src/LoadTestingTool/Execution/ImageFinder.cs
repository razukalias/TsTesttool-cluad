using LoadTestingTool.Execution.Desktop;

namespace LoadTestingTool.Execution;

/// <summary>A part of a picture to leave out of a comparison (in the reference picture's pixels), and why.</summary>
public sealed record ImageBox(int X, int Y, int W, int H, string Why = "");

/// <summary>Where a reference picture was found: its place and size in the searched picture, the scale, and how alike it is (shape and colour, 0..1).</summary>
public sealed record ImageHit(int X, int Y, int Width, int Height, double Scale, double Shape, double Colour)
{
    /// <summary>The lower of the two scores: both the shapes and the colours must be alike.</summary>
    public double Score => Math.Min(Shape, Colour);
}

/// <summary>
/// Finds a reference picture inside a bigger one (template matching): normalised cross-correlation on grey values for the shape, the mean colour difference for the colours,
/// at several sizes (zoom, display scaling), leaving masked parts out. Coarse first on smaller copies, then pixel by pixel round the best places.
/// </summary>
public static class ImageFinder
{
    /// <summary>The scales to try, from "0.8-1.25" (steps of about 5 %) or "1" (only the same size). 1 is always tried first.</summary>
    public static IReadOnlyList<double> Scales(string range)
    {
        var text = (range ?? string.Empty).Trim();
        if (text.Length == 0) return [1.0];
        var parts = text.Split('-', 2);
        static double Number(string s) => double.Parse(s.Trim().TrimEnd('%'), System.Globalization.CultureInfo.InvariantCulture) is var v && v > 5 ? v / 100 : v;
        var low = Number(parts[0]); var high = parts.Length > 1 ? Number(parts[1]) : low;
        if (low > high) (low, high) = (high, low);
        var list = new List<double> { 1.0 };
        for (var s = low; s <= high + 1e-9; s *= 1.05)
            if (Math.Abs(s - 1) > 0.02) list.Add(Math.Round(s, 3));
        if (high > low && Math.Abs(high - 1) > 0.02 && !list.Any(v => Math.Abs(v - high) < 0.01)) list.Add(high);
        return list.Where(s => s >= low - 1e-9 && s <= high + 1e-9 || s == 1.0).Distinct().ToList();
    }

    /// <summary>The best place of <paramref name="needle"/> in <paramref name="screen"/> over the given scales; stops early at a scale that reaches <paramref name="goodEnough"/>.</summary>
    public static ImageHit? Find(PngImage screen, PngImage needle, IReadOnlyList<ImageBox> masks, IReadOnlyList<double> scales, double goodEnough = 0.97)
    {
        ImageHit? best = null;
        var screenGray = BlurGray(screen);
        foreach (var scale in scales)
        {
            var w = (int)Math.Round(needle.Width * scale); var h = (int)Math.Round(needle.Height * scale);
            if (w < 4 || h < 4 || w > screen.Width || h > screen.Height) continue;
            var sized = Math.Abs(scale - 1) < 1e-9 ? needle : Resize(needle, w, h);
            var ignore = MaskOf(w, h, masks, scale);
            var hit = FindAtSize(screen, screenGray, sized, ignore, scale);
            if (hit is not null && (best is null || hit.Score > best.Score)) best = hit;
            if (best is not null && best.Score >= goodEnough) return best;
        }
        // the steps are about 5 % apart: try the sizes between them round the best one
        if (best is not null && scales.Count > 1)
            foreach (var scale in new[] { -0.03, -0.02, -0.01, 0.01, 0.02, 0.03 }.Select(d => Math.Round(best.Scale + d, 3)).ToList())
            {
                var w = (int)Math.Round(needle.Width * scale); var h = (int)Math.Round(needle.Height * scale);
                if (w < 4 || h < 4 || w > screen.Width || h > screen.Height) continue;
                var hit = FindAtSize(screen, screenGray, Resize(needle, w, h), MaskOf(w, h, masks, scale), scale);
                if (hit is not null && hit.Score > best.Score) best = hit;
            }
        return best;
    }

    /// <summary>True for every pixel of a <paramref name="w"/>×<paramref name="h"/> picture that a box (scaled) covers.</summary>
    public static bool[] MaskOf(int w, int h, IReadOnlyList<ImageBox> masks, double scale = 1)
    {
        var ignore = new bool[w * h];
        foreach (var m in masks)
        {
            int x0 = Math.Max(0, (int)Math.Floor(m.X * scale)), y0 = Math.Max(0, (int)Math.Floor(m.Y * scale));
            int x1 = Math.Min(w, (int)Math.Ceiling((m.X + m.W) * scale)), y1 = Math.Min(h, (int)Math.Ceiling((m.Y + m.H) * scale));
            for (var y = y0; y < y1; y++) for (var x = x0; x < x1; x++) ignore[y * w + x] = true;
        }
        return ignore;
    }

    private static ImageHit? FindAtSize(PngImage screen, float[] sg, PngImage needle, bool[] ignore, double scale)
    {
        // coarse: both pictures made smaller so the needle is about 24 pixels on its short side
        var factor = Math.Max(1, Math.Min(needle.Width, needle.Height) / 24);
        var ng = BlurGray(needle);
        var (cs, csw, csh) = Shrink(sg, screen.Width, screen.Height, factor);
        var (cn, cnw, cnh) = Shrink(ng, needle.Width, needle.Height, factor);
        var cIgnore = ShrinkMask(ignore, needle.Width, needle.Height, factor);
        var candidates = new List<(double Score, int X, int Y)>();
        if (cnw <= csw && cnh <= csh)
        {
            var template = Prepare(cn, cnw, cnh, cIgnore);
            for (var y = 0; y <= csh - cnh; y++)
                for (var x = 0; x <= csw - cnw; x++)
                {
                    var s = Ncc(cs, csw, x, y, template);
                    if (candidates.Count < 3 || s > candidates[^1].Score)
                    {
                        candidates.Add((s, x, y));
                        candidates.Sort((a, b) => b.Score.CompareTo(a.Score));
                        // keep the three best places that are not next to each other
                        var kept = new List<(double Score, int X, int Y)>();
                        foreach (var c in candidates) if (kept.All(k => Math.Abs(k.X - c.X) > 1 || Math.Abs(k.Y - c.Y) > 1)) kept.Add(c);
                        candidates = kept.Take(3).ToList();
                    }
                }
        }
        if (candidates.Count == 0) return null;
        // fine: pixel by pixel round each candidate, with the whole needle
        var full = Prepare(ng, needle.Width, needle.Height, ignore);
        var sampled = Sample(full, Math.Max(1, Math.Min(needle.Width, needle.Height) / 48));
        ImageHit? best = null;
        foreach (var c in candidates)
        {
            // every place round the candidate with a sample of the needle's pixels, then the best one and its neighbours with all of them
            double near = double.MinValue; int nx = 0, ny = 0;
            for (var y = Math.Max(0, c.Y * factor - factor); y <= Math.Min(screen.Height - needle.Height, c.Y * factor + factor); y++)
                for (var x = Math.Max(0, c.X * factor - factor); x <= Math.Min(screen.Width - needle.Width, c.X * factor + factor); x++)
                {
                    var s = Ncc(sg, screen.Width, x, y, sampled);
                    if (s > near) { near = s; nx = x; ny = y; }
                }
            if (near == double.MinValue) continue;
            double bestShape = double.MinValue; int bx = nx, by = ny;
            for (var y = Math.Max(0, ny - 1); y <= Math.Min(screen.Height - needle.Height, ny + 1); y++)
                for (var x = Math.Max(0, nx - 1); x <= Math.Min(screen.Width - needle.Width, nx + 1); x++)
                {
                    var s = Ncc(sg, screen.Width, x, y, full);
                    if (s > bestShape) { bestShape = s; bx = x; by = y; }
                }
            var colour = ColourLikeness(screen, needle, ignore, bx, by);
            var shape = full.Flat ? colour : Math.Max(0, bestShape);
            var hit = new ImageHit(bx, by, needle.Width, needle.Height, scale, shape, colour);
            if (best is null || hit.Score > best.Score) best = hit;
        }
        return best;
    }

    private sealed record Template(int W, int H, int[] Ys, int[] Xs, double[] Values, double SumSquares, bool Flat);

    /// <summary>The needle's kept pixels, minus their mean (so the correlation needs only sums of the screen's pixels).</summary>
    private static Template Prepare(float[] gray, int w, int h, bool[] ignore)
    {
        var ys = new List<int>(); var xs = new List<int>(); var values = new List<double>();
        for (var y = 0; y < h; y++) for (var x = 0; x < w; x++) if (!ignore[y * w + x]) { ys.Add(y); xs.Add(x); values.Add(gray[y * w + x]); }
        if (values.Count == 0) return new Template(w, h, [], [], [], 0, true);
        var mean = values.Average();
        var centred = values.Select(v => v - mean).ToArray();
        var ss = centred.Sum(v => v * v);
        return new Template(w, h, ys.ToArray(), xs.ToArray(), centred, ss, ss / centred.Length < 4);   // almost one colour: the shape says nothing, the colour decides
    }

    /// <summary>Every <paramref name="step"/>-th pixel of a needle, in both directions (its values keep their mean of zero closely enough).</summary>
    private static Template Sample(Template t, int step)
    {
        if (step <= 1 || t.Values.Length == 0) return t;
        var keep = Enumerable.Range(0, t.Values.Length).Where(k => t.Ys[k] % step == 0 && t.Xs[k] % step == 0).ToArray();
        if (keep.Length < 16) return t;
        var values = keep.Select(k => t.Values[k]).ToArray(); var mean = values.Average();
        values = values.Select(v => v - mean).ToArray();
        return new Template(t.W, t.H, keep.Select(k => t.Ys[k]).ToArray(), keep.Select(k => t.Xs[k]).ToArray(), values, values.Sum(v => v * v), t.Flat);
    }

    private static double Ncc(float[] screen, int screenWidth, int px, int py, Template t)
    {
        if (t.Values.Length == 0) return 1;
        double sumI = 0, sumI2 = 0, sumIT = 0;
        var ys = t.Ys; var xs = t.Xs; var v = t.Values;
        for (var k = 0; k < v.Length; k++)
        {
            var i = screen[(py + ys[k]) * screenWidth + px + xs[k]];
            sumI += i; sumI2 += i * i; sumIT += i * v[k];
        }
        var n = v.Length;
        var variance = sumI2 - sumI * sumI / n;
        if (t.Flat) return variance / n < 4 ? 1 : 0;
        if (variance <= 1e-6) return 0;
        return sumIT / Math.Sqrt(variance * t.SumSquares);
    }

    /// <summary>1 minus the mean colour difference of the kept pixels (1 = the same colours).</summary>
    public static double ColourLikeness(PngImage screen, PngImage needle, bool[] ignore, int px, int py)
    {
        long sum = 0; long count = 0;
        for (var y = 0; y < needle.Height; y++)
            for (var x = 0; x < needle.Width; x++)
            {
                if (ignore[y * needle.Width + x]) continue;
                var s = ((py + y) * screen.Width + px + x) * 4; var n = (y * needle.Width + x) * 4;
                sum += Math.Abs(screen.Rgba[s] - needle.Rgba[n]) + Math.Abs(screen.Rgba[s + 1] - needle.Rgba[n + 1]) + Math.Abs(screen.Rgba[s + 2] - needle.Rgba[n + 2]);
                count++;
            }
        // a mean difference of a quarter of the colour range counts as nothing alike
        return count == 0 ? 1 : Math.Max(0, 1 - (double)sum / count / (255 * 3) * 4);
    }

    /// <summary>The grey values, softened twice over 3×3 pixels: a letter drawn a pixel off (another zoom, another font size) still lines up with the reference.</summary>
    public static float[] BlurGray(PngImage p)
    {
        var g = Gray(p);
        for (var pass = 0; pass < 2; pass++) g = Box3(g, p.Width, p.Height);
        return g;
    }

    private static float[] Box3(float[] g, int w, int h)
    {
        var r = new float[g.Length];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                float sum = 0; var n = 0;
                for (var yy = Math.Max(0, y - 1); yy <= Math.Min(h - 1, y + 1); yy++) for (var xx = Math.Max(0, x - 1); xx <= Math.Min(w - 1, x + 1); xx++) { sum += g[yy * w + xx]; n++; }
                r[y * w + x] = sum / n;
            }
        return r;
    }

    public static float[] Gray(PngImage p)
    {
        var g = new float[p.Width * p.Height];
        for (var i = 0; i < g.Length; i++) g[i] = 0.299f * p.Rgba[i * 4] + 0.587f * p.Rgba[i * 4 + 1] + 0.114f * p.Rgba[i * 4 + 2];
        return g;
    }

    private static (float[], int, int) Shrink(float[] g, int w, int h, int f)
    {
        if (f == 1) return (g, w, h);
        int sw = w / f, sh = h / f; var r = new float[sw * sh];
        for (var y = 0; y < sh; y++)
            for (var x = 0; x < sw; x++)
            {
                float sum = 0;
                for (var dy = 0; dy < f; dy++) for (var dx = 0; dx < f; dx++) sum += g[(y * f + dy) * w + x * f + dx];
                r[y * sw + x] = sum / (f * f);
            }
        return (r, sw, sh);
    }

    private static bool[] ShrinkMask(bool[] m, int w, int h, int f)
    {
        if (f == 1) return m;
        int sw = w / f, sh = h / f; var r = new bool[sw * sh];
        for (var y = 0; y < sh; y++)
            for (var x = 0; x < sw; x++)
                for (var dy = 0; dy < f && !r[y * sw + x]; dy++) for (var dx = 0; dx < f; dx++) if (m[(y * f + dy) * w + x * f + dx]) { r[y * sw + x] = true; break; }
        return r;
    }

    /// <summary>A copy of a picture at another size (each new pixel the mean of the old pixels it covers, or the nearest one when it grows).</summary>
    public static PngImage Resize(PngImage p, int w, int h)
    {
        var r = new byte[w * h * 4];
        double sx = (double)p.Width / w, sy = (double)p.Height / h;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                int x0 = (int)(x * sx), y0 = (int)(y * sy);
                int x1 = Math.Min(p.Width, Math.Max(x0 + 1, (int)Math.Ceiling((x + 1) * sx))), y1 = Math.Min(p.Height, Math.Max(y0 + 1, (int)Math.Ceiling((y + 1) * sy)));
                int r0 = 0, g0 = 0, b0 = 0, a0 = 0, n = 0;
                for (var yy = y0; yy < y1; yy++) for (var xx = x0; xx < x1; xx++) { var o = (yy * p.Width + xx) * 4; r0 += p.Rgba[o]; g0 += p.Rgba[o + 1]; b0 += p.Rgba[o + 2]; a0 += p.Rgba[o + 3]; n++; }
                var d = (y * w + x) * 4;
                r[d] = (byte)(r0 / n); r[d + 1] = (byte)(g0 / n); r[d + 2] = (byte)(b0 / n); r[d + 3] = (byte)(a0 / n);
            }
        return new PngImage(w, h, r);
    }

    /// <summary>The part of the searched picture where the reference was found, brought back to the reference's size (to compare pixel by pixel).</summary>
    public static PngImage Seen(PngImage screen, ImageHit hit, int width, int height)
    {
        var part = screen.Crop(hit.X, hit.Y, hit.Width, hit.Height);
        return part.Width == width && part.Height == height ? part : Resize(part, width, height);
    }

    /// <summary>
    /// The parts that differ between the reference and what was seen (not already masked), as boxes in the reference's pixels: the pixels that differ, grown by a few pixels
    /// so the letters of one value make one box, then the boxes round each group. Tiny specks (anti-aliasing) are left out.
    /// </summary>
    public static List<ImageBox> Differences(PngImage reference, PngImage seen, bool[] ignore, int channelTolerance = 40, int grow = 3)
    {
        int w = reference.Width, h = reference.Height;
        var diff = new bool[w * h];
        for (var i = 0; i < w * h; i++) diff[i] = !ignore[i] && Differs(reference, i * 4, seen, i * 4, channelTolerance);
        return Groups(diff, w, h, grow, 6, "learned");
    }

    private static bool Differs(PngImage a, int o, PngImage b, int q, int tolerance) =>
        Math.Abs(a.Rgba[o] - b.Rgba[q]) > tolerance || Math.Abs(a.Rgba[o + 1] - b.Rgba[q + 1]) > tolerance || Math.Abs(a.Rgba[o + 2] - b.Rgba[q + 2]) > tolerance;

    /// <summary>The marked pixels grown by <paramref name="grow"/> pixels, then the box round each group that has at least <paramref name="least"/> marked pixels.</summary>
    private static List<ImageBox> Groups(bool[] diff, int w, int h, int grow, int least, string why)
    {
        var grown = new bool[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                if (diff[y * w + x])
                    for (var yy = Math.Max(0, y - grow); yy <= Math.Min(h - 1, y + grow); yy++) for (var xx = Math.Max(0, x - grow); xx <= Math.Min(w - 1, x + grow); xx++) grown[yy * w + xx] = true;
        var seenGroup = new bool[w * h]; var boxes = new List<ImageBox>(); var stack = new Stack<int>();
        for (var start = 0; start < w * h; start++)
        {
            if (!grown[start] || seenGroup[start]) continue;
            int minX = w, minY = h, maxX = -1, maxY = -1, real = 0;
            stack.Push(start); seenGroup[start] = true;
            while (stack.Count > 0)
            {
                var i = stack.Pop(); int x = i % w, y = i / w;
                if (diff[i]) real++;
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                foreach (var n in new[] { x > 0 ? i - 1 : -1, x < w - 1 ? i + 1 : -1, y > 0 ? i - w : -1, y < h - 1 ? i + w : -1 })
                    if (n >= 0 && grown[n] && !seenGroup[n]) { seenGroup[n] = true; stack.Push(n); }
            }
            if (real >= least) boxes.Add(new ImageBox(minX, minY, maxX - minX + 1, maxY - minY + 1, why));
        }
        return boxes;
    }

    /// <summary>
    /// Parts that look different even though the picture was found (a button of another colour, a border, a changed word), as boxes in the reference's pixels.
    /// Both pictures are softened first, and a pixel only counts when no pixel near it (<paramref name="reach"/>: 1, more for another size, where a line can be a few pixels off)
    /// has its colour, so anti-aliasing and a slightly other size do not count. A part must be at least <paramref name="minPixels"/> pixels (or 0.2 % of the picture).
    /// </summary>
    public static List<ImageBox> ChangedParts(PngImage reference, PngImage seen, bool[] ignore, int reach = 1, int channelTolerance = 48, int minPixels = 25)
    {
        var a = Soften(reference); var b = Soften(seen);
        int w = reference.Width, h = reference.Height;
        var diff = new bool[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                if (ignore[i] || !Differs(a, i * 4, b, i * 4, channelTolerance)) continue;
                var near = false;
                for (var yy = Math.Max(0, y - reach); yy <= Math.Min(h - 1, y + reach) && !near; yy++)
                    for (var xx = Math.Max(0, x - reach); xx <= Math.Min(w - 1, x + reach); xx++)
                        if (!Differs(a, i * 4, b, (yy * w + xx) * 4, channelTolerance)) { near = true; break; }
                diff[i] = !near;
            }
        return Groups(diff, w, h, 2, Math.Max(minPixels, (int)(w * h * 0.002)), "changed");
    }

    /// <summary>How far a line may be off when the picture was found at another size: 2.5 % of its longer side, at least 3 pixels (1 at the same size).</summary>
    public static int ReachFor(ImageHit hit, PngImage reference) => Math.Abs(hit.Scale - 1) < 1e-9 ? 1 : Math.Max(3, (int)Math.Ceiling(0.025 * Math.Max(reference.Width, reference.Height)));

    /// <summary>Each pixel the mean of the 3×3 pixels round it.</summary>
    private static PngImage Soften(PngImage p)
    {
        var r = new byte[p.Rgba.Length];
        for (var y = 0; y < p.Height; y++)
            for (var x = 0; x < p.Width; x++)
            {
                int s0 = 0, s1 = 0, s2 = 0, n = 0;
                for (var yy = Math.Max(0, y - 1); yy <= Math.Min(p.Height - 1, y + 1); yy++)
                    for (var xx = Math.Max(0, x - 1); xx <= Math.Min(p.Width - 1, x + 1); xx++) { var o = (yy * p.Width + xx) * 4; s0 += p.Rgba[o]; s1 += p.Rgba[o + 1]; s2 += p.Rgba[o + 2]; n++; }
                var d = (y * p.Width + x) * 4; r[d] = (byte)(s0 / n); r[d + 1] = (byte)(s1 / n); r[d + 2] = (byte)(s2 / n); r[d + 3] = 255;
            }
        return new PngImage(p.Width, p.Height, r);
    }

    /// <summary>The reference with its left-out parts shaded and numbered by colour (blue: from the page, orange: learned), for the person to look at.</summary>
    public static PngImage Preview(PngImage reference, IReadOnlyList<ImageBox> masks)
    {
        var copy = new PngImage(reference.Width, reference.Height, (byte[])reference.Rgba.Clone());
        foreach (var m in masks)
        {
            var (r, g, b) = m.Why == "learned" ? (255, 152, 0) : (33, 150, 243);
            for (var y = Math.Max(0, m.Y); y < Math.Min(copy.Height, m.Y + m.H); y++)
                for (var x = Math.Max(0, m.X); x < Math.Min(copy.Width, m.X + m.W); x++)
                {
                    var o = (y * copy.Width + x) * 4;
                    copy.Rgba[o] = (byte)((copy.Rgba[o] + r) / 2); copy.Rgba[o + 1] = (byte)((copy.Rgba[o + 1] + g) / 2); copy.Rgba[o + 2] = (byte)((copy.Rgba[o + 2] + b) / 2);
                }
        }
        return copy;
    }
}
