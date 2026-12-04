using System.Text;
using Microsoft.Playwright;

namespace LoadTestingTool.Execution;

/// <summary>
/// A snapshot of what the browser shows at one action, written for someone who has to work out why it failed without being there: the action and its error,
/// every page and frame (name, address, text, HTML), what the browser console said, the requests that failed, and screenshots.
/// Password values are left out. It is kept in the Logs folder next to the workbook: <c>snapshot.txt</c> (short, to paste into a message) and the HTML and PNG files it names.
/// </summary>
public sealed class BrowserDiagnostics
{
    private const int KeepMessages = 80, TextPerFrame = 1500, HtmlPerFrame = 200_000;
    private readonly List<string> _console = [];
    private readonly List<string> _network = [];
    private readonly object _lock = new();
    private int _count;

    /// <summary>The text of the last snapshot (what <c>snapshot.txt</c> holds).</summary>
    public string LastText { get; private set; } = string.Empty;

    /// <summary>The folder of the last snapshot.</summary>
    public string LastFolder { get; private set; } = string.Empty;

    public static BrowserDiagnostics Attach(IBrowserContext context)
    {
        var d = new BrowserDiagnostics();
        context.Console += (_, m) => d.Add(d._console, $"[{m.Type}] {Cut(m.Text, 300)}{(string.IsNullOrEmpty(m.Location) ? string.Empty : " (" + m.Location + ")")}");
        context.WebError += (_, e) => d.Add(d._console, "[page error] " + Cut(e.Error, 400));
        context.RequestFailed += (_, r) => d.Add(d._network, $"FAILED {r.Method} {Cut(r.Url, 200)}: {r.Failure}");
        context.Response += (_, r) => { if (r.Status >= 400) d.Add(d._network, $"{r.Status} {r.Request.Method} {Cut(r.Url, 200)}"); };
        return d;
    }

    private void Add(List<string> list, string text)
    {
        lock (_lock) { list.Add($"{DateTime.Now:HH:mm:ss} {text}"); if (list.Count > KeepMessages) list.RemoveAt(0); }
    }

    private static string Cut(string? text, int length) => text is null ? string.Empty : text.Length <= length ? text : text[..length] + "…";

    private const string HtmlScript = """
        () => {
          const c = document.documentElement.cloneNode(true);
          c.querySelectorAll('script').forEach(s => { s.textContent = ''; });
          c.querySelectorAll('input[type=password]').forEach(i => i.setAttribute('value', '(left out)'));
          return c.outerHTML;
        }
        """;

    private const string TextScript = "() => (document.body && document.body.innerText || '').replace(/\\s+/g, ' ').trim()";

    /// <summary>Takes the snapshot into a new folder under <paramref name="root"/>/Logs and returns the folder.</summary>
    public async Task<string> CaptureAsync(IBrowserContext context, IPage? current, string root, string step, string title, string? code, string? locator, IEnumerable<string>? notes, string? error)
    {
        var safe = string.Concat(step.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        var folder = Path.Combine(root, "Logs", $"{safe}-{DateTime.Now:yyyyMMdd-HHmmss}-{Interlocked.Increment(ref _count)}");
        Directory.CreateDirectory(folder);
        var text = new StringBuilder();
        text.AppendLine($"Snapshot of step {step}: {title}");
        text.AppendLine($"Time: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        text.AppendLine($"Browser: {context.Browser?.BrowserType.Name} {context.Browser?.Version}");
        if (!string.IsNullOrWhiteSpace(code)) text.AppendLine().AppendLine("ACTION").AppendLine(code!.Trim());
        if (!string.IsNullOrWhiteSpace(locator)) text.AppendLine().AppendLine("LOCATOR").AppendLine(locator);
        if (notes is not null && notes.Any()) text.AppendLine().AppendLine("LOG OF THE ACTION").AppendLine(string.Join(Environment.NewLine, notes));
        if (!string.IsNullOrWhiteSpace(error)) text.AppendLine().AppendLine("ERROR").AppendLine(Cut(error, 3000));
        var pages = context.Pages.ToList();
        text.AppendLine().AppendLine($"PAGES ({pages.Count})");
        for (var p = 0; p < pages.Count; p++)
        {
            var page = pages[p];
            string title2 = string.Empty;
            try { title2 = await page.TitleAsync(); } catch (PlaywrightException) { }
            text.AppendLine($"Page {p + 1}{(ReferenceEquals(page, current) ? " (the step's page)" : string.Empty)}: {page.Url}  \"{title2}\"");
            try { await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(folder, $"page{p + 1}.png"), FullPage = true, Timeout = 5000 }); text.AppendLine($"  screenshot: page{p + 1}.png"); }
            catch (Exception) { text.AppendLine("  (no screenshot)"); }
            var number = 0;
            await DescribeFrameAsync(page.MainFrame, 0, p + 1, folder, text, () => ++number);
        }
        lock (_lock)
        {
            text.AppendLine().AppendLine($"BROWSER CONSOLE (last {_console.Count})");
            foreach (var line in _console) text.AppendLine(line);
            text.AppendLine().AppendLine($"FAILED OR ERROR REQUESTS (last {_network.Count})");
            foreach (var line in _network) text.AppendLine(line);
        }
        LastText = text.ToString();
        LastFolder = folder;
        await File.WriteAllTextAsync(Path.Combine(folder, "snapshot.txt"), LastText);
        return folder;
    }

    private static async Task DescribeFrameAsync(IFrame frame, int depth, int page, string folder, StringBuilder text, Func<int> next)
    {
        var indent = new string(' ', 2 + depth * 2);
        var file = $"page{page}-frame{next()}.html";
        string pageText = string.Empty;
        try
        {
            var html = await frame.EvaluateAsync<string>(HtmlScript);
            await File.WriteAllTextAsync(Path.Combine(folder, file), html.Length > HtmlPerFrame ? html[..HtmlPerFrame] + "\n<!-- cut -->" : html);
            pageText = Cut(await frame.EvaluateAsync<string>(TextScript), TextPerFrame);
        }
        catch (Exception ex) { file = "(not readable: " + Cut(ex.Message.Split('\n')[0], 120) + ")"; }
        text.AppendLine($"{indent}{(depth == 0 ? "main frame" : $"frame name=\"{frame.Name}\"")} url={frame.Url}");
        text.AppendLine($"{indent}  html: {file}");
        if (pageText.Length > 0) text.AppendLine($"{indent}  text: {pageText}");
        foreach (var child in frame.ChildFrames) await DescribeFrameAsync(child, depth + 1, page, folder, text, next);
    }
}
