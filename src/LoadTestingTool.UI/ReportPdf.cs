using System.Globalization;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace LoadTestingTool.UI;

/// <summary>Writes the report as a PDF (text and tables, A4, page numbers).</summary>
public static class ReportPdf
{
    /// <summary>Finds the fonts of the computer: Windows fonts under Windows, a few common font files elsewhere.</summary>
    private sealed class Fonts : IFontResolver
    {
        private static readonly string[] Regular = ["/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", "/usr/share/fonts/dejavu/DejaVuSans.ttf", "/Library/Fonts/Arial.ttf", "/System/Library/Fonts/Supplemental/Arial.ttf", "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf"];
        private static readonly string[] Bold = ["/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf", "/usr/share/fonts/dejavu/DejaVuSans-Bold.ttf", "/Library/Fonts/Arial Bold.ttf", "/System/Library/Fonts/Supplemental/Arial Bold.ttf", "/usr/share/fonts/truetype/liberation/LiberationSans-Bold.ttf"];
        public FontResolverInfo? ResolveTypeface(string familyName, bool isBold, bool isItalic) => new(isBold ? "report-bold" : "report-regular");
        public byte[]? GetFont(string faceName) => File.ReadAllBytes((faceName == "report-bold" ? Bold : Regular).First(File.Exists));
    }

    private static bool _ready;
    private static void Prepare()
    {
        if (_ready) return;
        _ready = true;
        if (OperatingSystem.IsWindows()) GlobalFontSettings.UseWindowsFontsUnderWindows = true;
        else GlobalFontSettings.FontResolver = new Fonts();
    }

    private const double Left = 40, Right = 40, Top = 46, Bottom = 46;

    public static void Write(IReadOnlyList<ReportRun> runs, ReportOptions options, string file)
    {
        Prepare();
        var document = new PdfDocument();
        document.Info.Title = options.Title;
        var normal = new XFont("Arial", 9); var bold = new XFont("Arial", 9, XFontStyleEx.Bold); var small = new XFont("Arial", 8); var h1 = new XFont("Arial", 20, XFontStyleEx.Bold); var h2 = new XFont("Arial", 13, XFontStyleEx.Bold); var h3 = new XFont("Arial", 10.5, XFontStyleEx.Bold);
        PdfPage? page = null; XGraphics? g = null; double y = 0; double width = 0;
        void NewPage()
        {
            g?.Dispose();
            page = document.AddPage(); page.Size = PdfSharp.PageSize.A4;
            g = XGraphics.FromPdfPage(page); width = page.Width.Point - Left - Right; y = Top;
        }
        void Need(double height) { if (page is null || y + height > page.Height.Point - Bottom) NewPage(); }
        List<string> Wrap(string text, XFont font, double max)
        {
            var lines = new List<string>();
            foreach (var paragraph in (text ?? string.Empty).Replace("\r", "").Split('\n'))
            {
                var line = string.Empty;
                foreach (var word in paragraph.Split(' '))
                {
                    var piece = word;
                    while (g!.MeasureString(piece, font).Width > max && piece.Length > 1)   // a very long word (a path, a token) is cut
                    {
                        var cut = piece.Length; while (cut > 1 && g.MeasureString(piece[..cut], font).Width > max) cut--;
                        if (line.Length > 0) { lines.Add(line); line = string.Empty; }
                        lines.Add(piece[..cut]); piece = piece[cut..];
                    }
                    var trial = line.Length == 0 ? piece : line + " " + piece;
                    if (g!.MeasureString(trial, font).Width > max && line.Length > 0) { lines.Add(line); line = piece; } else line = trial;
                }
                lines.Add(line);
            }
            return lines;
        }
        void Text(string text, XFont font, XBrush? brush = null, double indent = 0, double gap = 2)
        {
            NewPageIfNone();
            foreach (var line in Wrap(text, font, width - indent)) { Need(font.Height); g!.DrawString(line, font, brush ?? XBrushes.Black, new XPoint(Left + indent, y), XStringFormats.TopLeft); y += font.Height + 1; }
            y += gap;
        }
        void NewPageIfNone() { if (page is null) NewPage(); }
        void Row(string[] cells, double[] widths, XFont font, XBrush? brush = null, bool header = false)
        {
            NewPageIfNone();
            var wrapped = cells.Select((c, i) => Wrap(c, font, widths[i] - 6)).ToArray();
            var lines = wrapped.Max(w => w.Count); var height = lines * (font.Height + 1) + 4;
            Need(height);
            if (header) g!.DrawRectangle(new XSolidBrush(XColor.FromArgb(242, 244, 249)), Left, y, width, height);
            var x = Left;
            for (var i = 0; i < cells.Length; i++)
            {
                var ly = y + 2;
                foreach (var line in wrapped[i]) { g!.DrawString(line, font, brush ?? XBrushes.Black, new XPoint(x + 3, ly), XStringFormats.TopLeft); ly += font.Height + 1; }
                x += widths[i];
            }
            g!.DrawLine(new XPen(XColor.FromArgb(215, 220, 230), 0.5), Left, y + height, Left + width, y + height);
            y += height;
        }
        double[] Widths(params double[] parts) { NewPageIfNone(); var sum = parts.Sum(); return parts.Select(p => p / sum * width).ToArray(); }
        var red = new XSolidBrush(XColor.FromArgb(163, 29, 29)); var green = new XSolidBrush(XColor.FromArgb(23, 105, 47)); var grey = new XSolidBrush(XColor.FromArgb(100, 108, 120));

        Text(options.Title, h1, gap: 2);
        Text("Created " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + (options.FilterText.Length > 0 ? "  ·  " + options.FilterText : string.Empty), small, grey, gap: 8);
        var steps = runs.Sum(r => r.Steps.Count); var failed = runs.Sum(r => r.Failed + r.Unexpected); var passed = runs.Sum(r => r.Passed);
        Text($"{runs.Count} run{(runs.Count == 1 ? "" : "s")}   ·   {steps} steps   ·   {passed} passed   ·   {failed} failed   ·   pass rate {(steps == 0 ? "–" : Math.Round(100.0 * passed / steps).ToString(CultureInfo.InvariantCulture) + " %")}", bold, gap: 10);

        Text("Runs", h2, gap: 4);
        var rw = options.Timings ? Widths(22, 24, 10, 7, 8, 8, 10, 8, 8) : Widths(30, 30, 12, 9, 9, 9);
        Row(options.Timings ? ["Instance", "Run", "Result", "Steps", "Passed", "Failed", "Duration", "Avg ms", "p95 ms"] : ["Instance", "Run", "Result", "Steps", "Passed", "Failed"], rw, small, grey, true);
        foreach (var run in runs)
        {
            var brush = run.Result == "PASSED" ? green : run.Result == "FAILED" ? red : grey;
            Row(options.Timings ? [run.Instance, run.Label, run.Result.ToLowerInvariant(), run.Steps.Count.ToString(), run.Passed.ToString(), (run.Failed + run.Unexpected).ToString(), run.Duration, run.AverageMs.ToString(), run.P95Ms.ToString()] : [run.Instance, run.Label, run.Result.ToLowerInvariant(), run.Steps.Count.ToString(), run.Passed.ToString(), (run.Failed + run.Unexpected).ToString()], rw, normal, brush);
        }
        y += 8;

        foreach (var run in runs)
        {
            Need(60); Text($"{run.Instance}  ·  {run.Label}  ·  {run.Result.ToLowerInvariant()}", h2, run.Result == "FAILED" ? red : null, gap: 4);
            foreach (var issue in run.Issues.Where(i => i.Severity.Equals("Error", StringComparison.OrdinalIgnoreCase) && !i.FromRequest))
                Text("Run issue (" + string.Join(" › ", new[] { issue.Testcase, issue.DataId, issue.StepName }.Where(x => x.Length > 0)) + "): " + issue.Message, normal, red, 8);
            if (run.Steps.Count == 0) { Text("This run recorded no finished step.", normal, grey); continue; }
            if (run.ByAgent is { Count: > 0 } agents)
            {
                var aw = Widths(40, 15, 15, 15, 15);
                Row(["Agent", "Steps", "Passed", "Failed", "Avg ms"], aw, small, grey, true);
                foreach (var a in agents) Row([a.Agent, a.Steps.ToString(), a.Passed.ToString(), a.Failed.ToString(), a.AverageMs.ToString()], aw, normal, a.Failed > 0 ? red : null);
                y += 6;
            }
            foreach (var testcase in run.Steps.GroupBy(s => s.Testcase))
            {
                var tcRows = testcase.Select(s => $"{s.Environment}|{s.DataId}").Distinct().Count();
                Need(40); Text($"{testcase.Key}   ({tcRows} data row{(tcRows == 1 ? "" : "s")}, {testcase.Count()} steps, {testcase.Count(s => s.Failed)} failed)", h3, gap: 3);
                var shown = options.AllSteps ? testcase.ToList() : testcase.Where(s => s.Failed).ToList();
                if (shown.Count == 0) { Text("All steps passed.", normal, grey, 8); continue; }
                var w = options.Timings ? Widths(9, 9, 20, 14, 7, 41) : Widths(9, 9, 22, 15, 45);
                Row(options.Timings ? ["Env", "Data", "Step", "Result", "ms", "Error"] : ["Env", "Data", "Step", "Result", "Error"], w, small, grey, true);
                foreach (var s in shown)
                    Row(options.Timings ? [s.Environment, s.Agent.Length > 0 ? $"{s.DataId} · {s.Agent}" : s.DataId, s.Step, s.Result.ToLowerInvariant(), s.DurationMs.ToString(), s.Error] : [s.Environment, s.DataId, s.Step, s.Result.ToLowerInvariant(), s.Error], w, normal, s.Failed ? red : s.Result == "PASSED" ? green : grey);
                y += 6;
            }
        }
        g?.Dispose();
        // page numbers
        for (var i = 0; i < document.PageCount; i++)
        {
            using var gx = XGraphics.FromPdfPage(document.Pages[i]);
            gx.DrawString($"{options.Title}   ·   page {i + 1} of {document.PageCount}", small, grey, new XPoint(Left, document.Pages[i].Height.Point - 24), XStringFormats.TopLeft);
        }
        document.Save(file);
    }
}
