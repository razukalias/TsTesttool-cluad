using LoadTestingTool.Domain;

namespace LoadTestingTool.Execution.Desktop;

/// <summary>Picture checks of the Desktop script: compare with a saved picture, find a picture on the screen and click it, read text out of a picture (OCR).</summary>
public sealed partial class DesktopGlobals
{
    /// <summary>Where the saved pictures are (Baselines in the workbook folder); the step sets it.</summary>
    public string BaselineFolder { get; set; } = "Baselines";

    private byte[] Picture(string? selector, DesktopElement? element)
        => (element ?? (selector is null ? (DesktopElement?)_window : null))?.Capture() ?? driver.CaptureScreen() ?? throw new InvalidOperationException("The picture could not be taken.");

    /// <summary>
    /// Checks that the control (or the window, or the screen) looks like the saved picture <paramref name="name"/> (a PNG in Baselines). The first time there is no saved picture:
    /// the current one is saved and the check passes. A different picture is a FAIL row; the picture that was seen and a picture of the differences are saved next to the saved one.
    /// <paramref name="tolerance"/> is the share of pixels that may differ (0.01 = 1 %).
    /// </summary>
    /// <paramref name="ignore"/>: areas that change every run and are not compared, "x,y,width,height; …" in pixels of the picture (a clock, a date).
    public async Task ExpectImage(string name, string? selector = null, double tolerance = 0.01, string? ignore = null)
        => await Check($"{(selector ?? "window")} looks like '{name}'", async () =>
        {
            var file = Path.Combine(BaselineFolder, Safe(name) + ".png");
            DesktopElement? element = selector is null ? null : await Find(selector);
            if (!File.Exists(file))
            {
                Directory.CreateDirectory(BaselineFolder);
                await File.WriteAllBytesAsync(file, Picture(selector, element), Cancel);
                Captured[Safe(name) + "_baseline"] = "created";
                return;
            }
            var baseline = PngImage.Decode(await File.ReadAllBytesAsync(file, Cancel));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            PngImage actual; double difference;
            while (true)
            {
                Cancel.ThrowIfCancellationRequested();
                actual = PngImage.Decode(Picture(selector, element));
                DesktopImages.Mask(ignore, baseline, actual);
                difference = DesktopImages.Difference(baseline, actual);
                if (difference <= tolerance || watch.ElapsedMilliseconds >= TimeoutMs) break;
                await Task.Delay(Math.Max(PollMs, 200), Cancel);   // the program may still be drawing
            }
            Captured[Safe(name) + "_difference"] = Math.Round(difference * 100, 2) + " %";
            if (difference <= tolerance) return;
            await File.WriteAllBytesAsync(Path.ChangeExtension(file, ".actual.png"), actual.Encode(), Cancel);
            await File.WriteAllBytesAsync(Path.ChangeExtension(file, ".diff.png"), DesktopImages.DiffImage(baseline, actual).Encode(), Cancel);
            throw new CheckFailed($"at most {tolerance * 100:0.##} % different", actual.Width != baseline.Width || actual.Height != baseline.Height ? $"another size ({actual.Width}x{actual.Height}, saved {baseline.Width}x{baseline.Height})" : $"{difference * 100:0.##} % different (see {Path.GetFileName(Path.ChangeExtension(file, ".diff.png"))})");
        });

    /// <summary>Waits until the picture (a PNG file, a part of the screen such as an icon or a button) is on the screen; returns where. <paramref name="threshold"/>: how alike (1 = identical).</summary>
    public async Task<DesktopImages.Match> FindImage(string picturePath, double threshold = 0.95)
    {
        var needle = PngImage.Decode(await File.ReadAllBytesAsync(ResolvePicture(picturePath), Cancel));
        DesktopImages.Match? last = null;
        return await WaitAsync(() =>
        {
            var screen = driver.CaptureScreen() ?? throw new InvalidOperationException("The screen could not be captured.");
            last = DesktopImages.Find(PngImage.Decode(screen), needle);
            return last is { } m && m.Score >= threshold ? m : null;
        }, $"the picture '{Path.GetFileName(picturePath)}' on the screen", () => last is null ? "It was not found at all." : $"The best match was {last.Score:0.00} at ({last.X}, {last.Y}), below {threshold:0.00}.");
    }

    /// <summary>Finds the picture on the screen and clicks its middle with the real mouse.</summary>
    public async Task ClickImage(string picturePath, double threshold = 0.95)
    {
        var match = await FindImage(picturePath, threshold);
        driver.MouseClickAt(match.X + match.Width / 2, match.Y + match.Height / 2);
    }

    /// <summary>Checks that the picture is on the screen (a PASS or FAIL row; does not stop the script).</summary>
    public async Task ExpectImageOnScreen(string picturePath, double threshold = 0.95)
        => await Check($"'{Path.GetFileName(picturePath)}' is on the screen", async () =>
        {
            try { await FindImage(picturePath, threshold); }
            catch (TimeoutException ex) { throw new CheckFailed($"the picture on the screen (≥ {threshold:0.00} alike)", ex.Message); }
        });

    private string ResolvePicture(string path) => Path.IsPathRooted(path) || File.Exists(path) ? path : Path.Combine(BaselineFolder, path);

    /// <summary>A rectangle of a picture, in pixels from its top left corner.</summary>
    public sealed record DesktopRegion(int X, int Y, int Width, int Height);

    private static string Norm(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();

    private async Task<(PngImage Picture, int OffsetX, int OffsetY)> PictureOf(string? selector, DesktopRegion? region)
    {
        DesktopElement? element = selector is null ? null : await Find(selector);
        var picture = PngImage.Decode(Picture(selector, element));
        if (region is null) return (picture, 0, 0);
        return (picture.Crop(region.X, region.Y, region.Width, region.Height), region.X, region.Y);
    }

    /// <summary>Reads the text out of a control, the window or the screen with OCR (Tesseract; needs a tessdata folder with eng.traineddata next to the program, or TESSDATA_PREFIX). <paramref name="region"/> reads only that part of the picture.</summary>
    public async Task<string> ReadText(string? selector = null, DesktopRegion? region = null, string language = "eng")
        => DesktopOcr.Read((await PictureOf(selector, region)).Picture.Encode(), language).Text;

    /// <summary>Reads the text of a picture file (PNG), or of a part of it.</summary>
    public async Task<string> ReadImageText(string picturePath, DesktopRegion? region = null, string language = "eng")
    {
        var picture = PngImage.Decode(await File.ReadAllBytesAsync(ResolvePicture(picturePath), Cancel));
        if (region is not null) picture = picture.Crop(region.X, region.Y, region.Width, region.Height);
        return DesktopOcr.Read(picture.Encode(), language).Text;
    }

    /// <summary>OCR check: the text read from the control (or window, or a region of it) contains <paramref name="expected"/> (ignoring case and extra spaces).</summary>
    public async Task ExpectOcr(string expected, string? selector = null, DesktopRegion? region = null, string language = "eng")
        => await Check($"{(selector ?? "window")}{(region is null ? string.Empty : " region")} reads '{expected}'", async () =>
        {
            var text = await ReadText(selector, region, language);
            if (!Norm(text).Contains(Norm(expected), StringComparison.OrdinalIgnoreCase)) throw new CheckFailed($"the text '{expected}'", $"'{Norm(text)}'");
        });

    /// <summary>OCR check on a picture file: the text of the picture (or of a region of it) contains <paramref name="expected"/>.</summary>
    public async Task ExpectOcrInImage(string picturePath, string expected, DesktopRegion? region = null, string language = "eng")
        => await Check($"'{Path.GetFileName(picturePath)}' reads '{expected}'", async () =>
        {
            var text = await ReadImageText(picturePath, region, language);
            if (!Norm(text).Contains(Norm(expected), StringComparison.OrdinalIgnoreCase)) throw new CheckFailed($"the text '{expected}'", $"'{Norm(text)}'");
        });

    /// <summary>Waits until the words are on the screen (or in a region of it) and returns where (screen pixels). A text such as "Save as" is found as the words next to each other on one line.</summary>
    public async Task<DesktopImages.Match> FindText(string text, DesktopRegion? region = null, string language = "eng")
    {
        DesktopImages.Match? found = null; string read = string.Empty;
        return await WaitAsync(() =>
        {
            var screen = PngImage.Decode(driver.CaptureScreen() ?? throw new InvalidOperationException("The screen could not be captured."));
            var (x0, y0) = (0, 0);
            if (region is not null) { screen = screen.Crop(region.X, region.Y, region.Width, region.Height); x0 = region.X; y0 = region.Y; }
            var result = DesktopOcr.Read(screen.Encode(), language);
            read = Norm(result.Text);
            found = DesktopOcr.FindPhrase(result.Words, text) is { } m ? m with { X = m.X + x0, Y = m.Y + y0 } : null;
            return found;
        }, $"the text '{text}' on the screen", () => read.Length == 0 ? "No text was read from the screen." : $"The screen reads: '{(read.Length > 300 ? read[..300] + "…" : read)}'");
    }

    /// <summary>Finds the text on the screen and clicks its middle with the real mouse.</summary>
    public async Task ClickText(string text, DesktopRegion? region = null, string language = "eng")
    {
        var match = await FindText(text, region, language);
        driver.MouseClickAt(match.X + match.Width / 2, match.Y + match.Height / 2);
    }

    /// <summary>Check: the text is somewhere on the screen (or in the region).</summary>
    public async Task ExpectTextOnScreen(string text, DesktopRegion? region = null, string language = "eng")
        => await Check($"'{text}' is on the screen", async () =>
        {
            try { await FindText(text, region, language); }
            catch (TimeoutException ex) { throw new CheckFailed($"the text '{text}' on the screen", ex.Message); }
        });
}

/// <summary>One word the OCR found, with its box in the picture and how sure the OCR was (0..100).</summary>
public sealed record OcrWord(string Text, int X, int Y, int Width, int Height, int Line, float Confidence = 100);

public sealed record OcrResult(string Text, IReadOnlyList<OcrWord> Words);

/// <summary>Reads text from a picture with Tesseract.</summary>
public static class DesktopOcr
{
    /// <summary>The reader. Tesseract by default; tests put another one here.</summary>
    public static Func<byte[], string, OcrResult> Engine { get; set; } = TesseractRead;

    public static OcrResult Read(byte[] png, string language = "eng") => Engine(png, language);

    /// <summary>The box around a phrase made of consecutive words on one line (case and spacing ignored), or null.</summary>
    public static DesktopImages.Match? FindPhrase(IReadOnlyList<OcrWord> words, string phrase)
    {
        var wanted = phrase.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (wanted.Length == 0) return null;
        for (var i = 0; i + wanted.Length <= words.Count; i++)
        {
            var ok = true;
            for (var k = 0; k < wanted.Length && ok; k++)
                ok = words[i + k].Line == words[i].Line && string.Equals(words[i + k].Text.Trim(), wanted[k], StringComparison.OrdinalIgnoreCase);
            if (!ok) continue;
            var span = words.Skip(i).Take(wanted.Length).ToList();
            int x = span.Min(w => w.X), y = span.Min(w => w.Y);
            return new DesktopImages.Match(x, y, span.Max(w => w.X + w.Width) - x, span.Max(w => w.Y + w.Height) - y, span.Average(w => w.Confidence) / 100);
        }
        return null;
    }

    private static OcrResult TesseractRead(byte[] png, string language)
    {
        var folder = new[] { Environment.GetEnvironmentVariable("TESSDATA_PREFIX"), Path.Combine(AppContext.BaseDirectory, "tessdata"), Path.Combine(Directory.GetCurrentDirectory(), "tessdata") }
            .FirstOrDefault(f => !string.IsNullOrWhiteSpace(f) && File.Exists(Path.Combine(f!, language + ".traineddata")));
        if (folder is null) throw new FileNotFoundException($"OCR needs the language file {language}.traineddata in a folder named tessdata next to the program (or the folder in TESSDATA_PREFIX). Download it from https://github.com/tesseract-ocr/tessdata_fast.");
        try
        {
            using var engine = new Tesseract.TesseractEngine(folder, language, Tesseract.EngineMode.Default);
            using var pix = Tesseract.Pix.LoadFromMemory(png);
            using var page = engine.Process(pix);
            var words = new List<OcrWord>(); var line = 0;
            using var iterator = page.GetIterator();
            iterator.Begin();
            do
            {
                if (iterator.IsAtBeginningOf(Tesseract.PageIteratorLevel.TextLine)) line++;
                var word = iterator.GetText(Tesseract.PageIteratorLevel.Word);
                if (!string.IsNullOrWhiteSpace(word) && iterator.TryGetBoundingBox(Tesseract.PageIteratorLevel.Word, out var box))
                    words.Add(new OcrWord(word.Trim(), box.X1, box.Y1, box.Width, box.Height, line, iterator.GetConfidence(Tesseract.PageIteratorLevel.Word)));
            } while (iterator.Next(Tesseract.PageIteratorLevel.Word));
            return new OcrResult(page.GetText() ?? string.Empty, words);
        }
        catch (DllNotFoundException ex) { throw new InvalidOperationException("OCR could not load the Tesseract library: " + ex.Message); }
    }
}
