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
    public async Task ExpectImage(string name, string? selector = null, double tolerance = 0.01)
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

    /// <summary>Reads the text out of a control, the window or the screen with OCR (Tesseract; needs a tessdata folder with eng.traineddata next to the program, or TESSDATA_PREFIX).</summary>
    public async Task<string> ReadText(string? selector = null, string language = "eng")
    {
        DesktopElement? element = selector is null ? null : await Find(selector);
        return DesktopOcr.Read(Picture(selector, element), language);
    }

    /// <summary>OCR check: the text read from the control (or window) contains <paramref name="expected"/> (ignoring case and extra spaces).</summary>
    public async Task ExpectOcr(string expected, string? selector = null, string language = "eng")
        => await Check($"{(selector ?? "window")} reads '{expected}'", async () =>
        {
            var text = await ReadText(selector, language);
            string Norm(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
            if (!Norm(text).Contains(Norm(expected), StringComparison.OrdinalIgnoreCase)) throw new CheckFailed($"the text '{expected}'", $"'{Norm(text)}'");
        });
}

/// <summary>Reads text from a picture with Tesseract.</summary>
public static class DesktopOcr
{
    public static string Read(byte[] png, string language = "eng")
    {
        var folder = new[] { Environment.GetEnvironmentVariable("TESSDATA_PREFIX"), Path.Combine(AppContext.BaseDirectory, "tessdata"), Path.Combine(Directory.GetCurrentDirectory(), "tessdata") }
            .FirstOrDefault(f => !string.IsNullOrWhiteSpace(f) && File.Exists(Path.Combine(f!, language + ".traineddata")));
        if (folder is null) throw new FileNotFoundException($"OCR needs the language file {language}.traineddata in a folder named tessdata next to the program (or the folder in TESSDATA_PREFIX). Download it from https://github.com/tesseract-ocr/tessdata_fast.");
        try
        {
            using var engine = new Tesseract.TesseractEngine(folder, language, Tesseract.EngineMode.Default);
            using var pix = Tesseract.Pix.LoadFromMemory(png);
            using var page = engine.Process(pix);
            return page.GetText() ?? string.Empty;
        }
        catch (DllNotFoundException ex) { throw new InvalidOperationException("OCR could not load the Tesseract library: " + ex.Message); }
    }
}
