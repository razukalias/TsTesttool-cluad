using System.IO.Compression;

namespace LoadTestingTool.Execution.Desktop;

/// <summary>A picture as plain RGBA pixels. Read from and written to PNG here, so comparing pictures needs no graphics library and works on every system.</summary>
public sealed class PngImage(int width, int height, byte[] rgba)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Rgba { get; } = rgba;

    public static PngImage Decode(byte[] png)
    {
        if (png.Length < 33 || png[0] != 0x89 || png[1] != 0x50) throw new InvalidDataException("Not a PNG picture.");
        int pos = 8, w = 0, h = 0, depth = 0, type = 0, interlace = 0; byte[]? palette = null; byte[]? trns = null;
        using var data = new MemoryStream();
        while (pos + 8 <= png.Length)
        {
            var length = (png[pos] << 24) | (png[pos + 1] << 16) | (png[pos + 2] << 8) | png[pos + 3];
            var name = System.Text.Encoding.ASCII.GetString(png, pos + 4, 4); pos += 8;
            switch (name)
            {
                case "IHDR": w = (png[pos] << 24) | (png[pos + 1] << 16) | (png[pos + 2] << 8) | png[pos + 3]; h = (png[pos + 4] << 24) | (png[pos + 5] << 16) | (png[pos + 6] << 8) | png[pos + 7]; depth = png[pos + 8]; type = png[pos + 9]; interlace = png[pos + 12]; break;
                case "PLTE": palette = png[pos..(pos + length)]; break;
                case "tRNS": trns = png[pos..(pos + length)]; break;
                case "IDAT": data.Write(png, pos, length); break;
            }
            pos += length + 4;
            if (name == "IEND") break;
        }
        if (w <= 0 || h <= 0) throw new InvalidDataException("The PNG has no size.");
        if (interlace != 0 || depth != 8) throw new NotSupportedException("Only 8-bit PNG pictures without interlacing can be compared (screenshots are).");
        var channels = type switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => throw new NotSupportedException($"PNG colour type {type} is not supported.") };
        data.Position = 0;
        using var inflated = new MemoryStream();
        using (var z = new ZLibStream(data, CompressionMode.Decompress)) z.CopyTo(inflated);
        var raw = inflated.ToArray();
        var stride = w * channels;
        if (raw.Length < (stride + 1) * h) throw new InvalidDataException("The PNG data is cut short.");
        var rgba = new byte[w * h * 4];
        var prev = new byte[stride]; var line = new byte[stride];
        for (var y = 0; y < h; y++)
        {
            var filter = raw[y * (stride + 1)];
            Buffer.BlockCopy(raw, y * (stride + 1) + 1, line, 0, stride);
            for (var i = 0; i < stride; i++)
            {
                int a = i >= channels ? line[i - channels] : 0, b = prev[i], c = i >= channels ? prev[i - channels] : 0;
                line[i] = (byte)(line[i] + filter switch
                {
                    0 => 0, 1 => a, 2 => b, 3 => (a + b) / 2,
                    4 => Paeth(a, b, c),
                    _ => throw new InvalidDataException("Unknown PNG filter."),
                });
            }
            for (var x = 0; x < w; x++)
            {
                var o = (y * w + x) * 4; var s = x * channels;
                switch (type)
                {
                    case 0: rgba[o] = rgba[o + 1] = rgba[o + 2] = line[s]; rgba[o + 3] = 255; break;
                    case 2: rgba[o] = line[s]; rgba[o + 1] = line[s + 1]; rgba[o + 2] = line[s + 2]; rgba[o + 3] = 255; break;
                    case 3: { var p = line[s] * 3; rgba[o] = palette![p]; rgba[o + 1] = palette[p + 1]; rgba[o + 2] = palette[p + 2]; rgba[o + 3] = trns is not null && line[s] < trns.Length ? trns[line[s]] : (byte)255; break; }
                    case 4: rgba[o] = rgba[o + 1] = rgba[o + 2] = line[s]; rgba[o + 3] = line[s + 1]; break;
                    default: rgba[o] = line[s]; rgba[o + 1] = line[s + 1]; rgba[o + 2] = line[s + 2]; rgba[o + 3] = line[s + 3]; break;
                }
            }
            (prev, line) = (line, prev);
        }
        return new PngImage(w, h, rgba);
    }

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c; int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    /// <summary>The part of the picture inside the rectangle (cut to the picture).</summary>
    public PngImage Crop(int x, int y, int width, int height)
    {
        x = Math.Clamp(x, 0, Width); y = Math.Clamp(y, 0, Height);
        width = Math.Clamp(width, 0, Width - x); height = Math.Clamp(height, 0, Height - y);
        if (width == 0 || height == 0) throw new ArgumentException("The region is outside the picture.");
        var rgba = new byte[width * height * 4];
        for (var row = 0; row < height; row++) Buffer.BlockCopy(Rgba, ((y + row) * Width + x) * 4, rgba, row * width * 4, width * 4);
        return new PngImage(width, height, rgba);
    }

    public byte[] Encode()
    {
        using var raw = new MemoryStream();
        for (var y = 0; y < Height; y++) { raw.WriteByte(0); raw.Write(Rgba, y * Width * 4, Width * 4); }
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Fastest, true)) { raw.Position = 0; raw.CopyTo(z); }
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        void Chunk(string name, byte[] body)
        {
            var type = System.Text.Encoding.ASCII.GetBytes(name);
            png.Write([(byte)(body.Length >> 24), (byte)(body.Length >> 16), (byte)(body.Length >> 8), (byte)body.Length]);
            png.Write(type); png.Write(body);
            var crc = Crc(type, body);
            png.Write([(byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc]);
        }
        Chunk("IHDR", [(byte)(Width >> 24), (byte)(Width >> 16), (byte)(Width >> 8), (byte)Width, (byte)(Height >> 24), (byte)(Height >> 16), (byte)(Height >> 8), (byte)Height, 8, 6, 0, 0, 0]);
        Chunk("IDAT", compressed.ToArray());
        Chunk("IEND", []);
        return png.ToArray();
    }

    private static uint Crc(byte[] a, byte[] b)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var part in new[] { a, b })
            foreach (var value in part)
            {
                crc ^= value;
                for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
            }
        return ~crc;
    }
}

/// <summary>Comparing and searching pictures.</summary>
public static class DesktopImages
{
    /// <summary>Draws a red frame (4 px, inside the picture) round a rectangle, for the action pictures.</summary>
    public static void DrawFrame(PngImage picture, int x, int y, int width, int height, int thickness = 4)
    {
        void Set(int px, int py)
        {
            if (px < 0 || py < 0 || px >= picture.Width || py >= picture.Height) return;
            var i = (py * picture.Width + px) * 4;
            picture.Rgba[i] = 255; picture.Rgba[i + 1] = 0; picture.Rgba[i + 2] = 0; picture.Rgba[i + 3] = 255;
        }
        for (var t = 0; t < thickness; t++)
        {
            for (var px = x - t; px < x + width + t; px++) { Set(px, y - t - 1); Set(px, y + height + t); }
            for (var py = y - t - 1; py <= y + height + t; py++) { Set(x - t - 1, py); Set(x + width + t, py); }
        }
    }

    /// <summary>Paints rectangles black in both pictures (parts that change every run: a clock, a date) so a comparison ignores them. "x,y,w,h; x,y,w,h".</summary>
    public static void Mask(string? regions, params PngImage[] pictures)
    {
        if (string.IsNullOrWhiteSpace(regions)) return;
        foreach (var part in regions.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var n = part.Split(',', StringSplitOptions.TrimEntries).Select(v => int.TryParse(v, out var i) ? i : throw new ArgumentException($"A masked area looks like 'x,y,width,height', not '{part}'.")).ToArray();
            if (n.Length != 4) throw new ArgumentException($"A masked area looks like 'x,y,width,height', not '{part}'.");
            foreach (var p in pictures)
                for (var py = Math.Max(0, n[1]); py < Math.Min(p.Height, n[1] + n[3]); py++)
                    for (var px = Math.Max(0, n[0]); px < Math.Min(p.Width, n[0] + n[2]); px++)
                    { var i = (py * p.Width + px) * 4; p.Rgba[i] = 0; p.Rgba[i + 1] = 0; p.Rgba[i + 2] = 0; p.Rgba[i + 3] = 255; }
        }
    }

    /// <summary>The share (0..1) of pixels that differ by more than <paramref name="channelTolerance"/> in a colour. Different sizes count as 1 (everything differs).</summary>
    public static double Difference(PngImage a, PngImage b, int channelTolerance = 8)
    {
        if (a.Width != b.Width || a.Height != b.Height) return 1;
        var different = 0; var total = a.Width * a.Height;
        for (var i = 0; i < total; i++)
        {
            var o = i * 4;
            if (Math.Abs(a.Rgba[o] - b.Rgba[o]) > channelTolerance || Math.Abs(a.Rgba[o + 1] - b.Rgba[o + 1]) > channelTolerance || Math.Abs(a.Rgba[o + 2] - b.Rgba[o + 2]) > channelTolerance) different++;
        }
        return total == 0 ? 0 : (double)different / total;
    }

    /// <summary>A picture that shows where the two differ (red) on the first one, dimmed.</summary>
    public static PngImage DiffImage(PngImage a, PngImage b, int channelTolerance = 8)
    {
        var w = Math.Max(a.Width, b.Width); var h = Math.Max(a.Height, b.Height);
        var rgba = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var o = (y * w + x) * 4;
                var inA = x < a.Width && y < a.Height; var inB = x < b.Width && y < b.Height;
                if (inA && inB)
                {
                    var p = (y * a.Width + x) * 4; var q = (y * b.Width + x) * 4;
                    var diff = Math.Abs(a.Rgba[p] - b.Rgba[q]) > channelTolerance || Math.Abs(a.Rgba[p + 1] - b.Rgba[q + 1]) > channelTolerance || Math.Abs(a.Rgba[p + 2] - b.Rgba[q + 2]) > channelTolerance;
                    if (diff) { rgba[o] = 255; rgba[o + 3] = 255; }
                    else { rgba[o] = (byte)(a.Rgba[p] / 3 + 100); rgba[o + 1] = (byte)(a.Rgba[p + 1] / 3 + 100); rgba[o + 2] = (byte)(a.Rgba[p + 2] / 3 + 100); rgba[o + 3] = 255; }
                }
                else { rgba[o] = 255; rgba[o + 1] = 0; rgba[o + 2] = 255; rgba[o + 3] = 255; }
            }
        return new PngImage(w, h, rgba);
    }

    public sealed record Match(int X, int Y, int Width, int Height, double Score);

    /// <summary>Finds the place in <paramref name="screen"/> that looks most like <paramref name="needle"/>. The score is 1 minus the mean colour difference (1 = identical).</summary>
    public static Match? Find(PngImage screen, PngImage needle)
    {
        if (needle.Width > screen.Width || needle.Height > screen.Height || needle.Width == 0) return null;
        var coarse = Math.Max(1, Math.Min(needle.Width, needle.Height) / 8);
        Match? best = null;
        double Score(int px, int py, int sample, double worstAllowed)
        {
            long sum = 0; var count = 0; var limit = worstAllowed * 255 * 3;
            for (var y = 0; y < needle.Height; y += sample)
            {
                for (var x = 0; x < needle.Width; x += sample)
                {
                    var s = ((py + y) * screen.Width + px + x) * 4; var n = (y * needle.Width + x) * 4;
                    sum += Math.Abs(screen.Rgba[s] - needle.Rgba[n]) + Math.Abs(screen.Rgba[s + 1] - needle.Rgba[n + 1]) + Math.Abs(screen.Rgba[s + 2] - needle.Rgba[n + 2]);
                    count++;
                }
                if (count > 0 && (double)sum / count > limit + 1) return 0;   // already worse than the best: stop early
            }
            return count == 0 ? 0 : 1 - (double)sum / count / (255 * 3);
        }
        var sampleStep = Math.Max(1, Math.Min(needle.Width, needle.Height) / 16);
        var bestScore = 0.0;
        for (var y = 0; y <= screen.Height - needle.Height; y += coarse)
            for (var x = 0; x <= screen.Width - needle.Width; x += coarse)
            {
                var s = Score(x, y, sampleStep, 1 - bestScore);
                if (s > bestScore) { bestScore = s; best = new Match(x, y, needle.Width, needle.Height, s); }
            }
        if (best is null) return null;
        // look at the neighbourhood of the best place pixel by pixel, with every pixel of the needle
        var rx = best.X; var ry = best.Y; var rs = 0.0;
        for (var y = Math.Max(0, best.Y - coarse); y <= Math.Min(screen.Height - needle.Height, best.Y + coarse); y++)
            for (var x = Math.Max(0, best.X - coarse); x <= Math.Min(screen.Width - needle.Width, best.X + coarse); x++)
            {
                var s = Score(x, y, 1, 1 - rs);
                if (s > rs) { rs = s; rx = x; ry = y; }
            }
        return new Match(rx, ry, needle.Width, needle.Height, rs);
    }
}
