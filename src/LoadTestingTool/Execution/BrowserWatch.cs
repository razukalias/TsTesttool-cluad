using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace LoadTestingTool.Execution;

/// <summary>
/// What went wrong inside the page while a Browser step ran, even when the script's own actions passed: a JavaScript error, an error in the console,
/// a request that got a 4xx or 5xx answer, a request that failed (no answer). Many real bugs only show there. The step setting <c>PageErrors</c> decides
/// whether they fail the step (<c>fail</c>), are only listed (<c>report</c>, the default) or are not looked at (<c>ignore</c>).
/// </summary>
public sealed class PageErrorWatch
{
    private readonly List<string> _found = [];
    private readonly List<string> _ignore;
    private readonly HashSet<IPage> _watched = [];

    public PageErrorWatch(string? ignoreLines)
        => _ignore = (ignoreLines ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>What was found, in order (at most 200: a page that loops on an error does not fill the memory).</summary>
    public IReadOnlyList<string> Found { get { lock (_found) return _found.ToList(); } }

    /// <summary>Watches every page of the context: the ones open now and the ones that open later.</summary>
    public void Attach(IBrowserContext context)
    {
        foreach (var page in context.Pages) Watch(page);
        context.Page += (_, page) => Watch(page);
    }

    private void Watch(IPage page)
    {
        lock (_watched) if (!_watched.Add(page)) return;
        page.PageError += (_, error) => Add("JavaScript error: " + FirstLine(error));
        page.Console += (_, message) => { if (message.Type == "error") Add("Console error: " + FirstLine(message.Text)); };
        page.Response += (_, response) => { if (response.Status >= 400) Add($"{response.Status} {response.Request.Method} {response.Url}"); };
        page.RequestFailed += (_, request) => Add($"No answer: {request.Method} {request.Url} ({request.Failure})");
    }

    private static string FirstLine(string text) => (text ?? string.Empty).Split('\n')[0].Trim();

    /// <summary>Adds one finding unless a line of the ignore list matches it (a part of the text, or /a pattern/). A missing favicon is never a finding.</summary>
    public void Add(string finding)
    {
        if (Ignored(finding, _ignore)) return;
        lock (_found) if (_found.Count < 200 && !_found.Contains(finding)) _found.Add(finding);
    }

    public static bool Ignored(string finding, IEnumerable<string> ignore)
    {
        if (finding.Contains("favicon", StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var line in ignore)
        {
            if (line.Length > 2 && line.StartsWith('/') && line.EndsWith('/'))
            {
                try { if (Regex.IsMatch(finding, line[1..^1], RegexOptions.IgnoreCase)) return true; } catch (ArgumentException) { }
            }
            else if (finding.Contains(line, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>The check row the step gets: none when nothing was found or the setting is <c>ignore</c>; a FAIL row with <c>fail</c>; a PASS row that lists them with <c>report</c>.</summary>
    public StepCheck? Check(string setting)
    {
        var found = Found;
        var mode = (setting ?? string.Empty).Trim().ToLowerInvariant();
        if (found.Count == 0 || mode == "ignore") return null;
        var list = string.Join(" | ", found.Take(10)) + (found.Count > 10 ? $" | +{found.Count - 10} more" : string.Empty);
        return mode == "fail"
            ? new StepCheck($"Errors in the page ({found.Count})", false, "no errors in the page", list, $"The page had {found.Count} error(s): {list}")
            : new StepCheck($"Errors in the page ({found.Count}, reported only)", true, string.Empty, list, string.Empty);
    }
}

/// <summary>
/// A Playwright trace of a Browser step (setting <c>Trace</c>: <c>no</c>, <c>on failure</c>, <c>always</c>): every action with the page before and after it,
/// the network, the console and the timing, in one .zip file that the trace viewer replays. A browser shared between steps keeps one trace and every step
/// saves its own part (a chunk).
/// </summary>
public static class BrowserTrace
{
    public static bool Wanted(string? setting) => (setting ?? string.Empty).Trim().ToLowerInvariant() is "on failure" or "always";

    /// <summary>Starts tracing on the context, or a new part when the context is traced already (a shared browser).</summary>
    public static async Task StartAsync(IBrowserContext context, string title)
    {
        try { await context.Tracing.StartAsync(new TracingStartOptions { Screenshots = true, Snapshots = true, Title = title }); }
        catch (PlaywrightException) { await context.Tracing.StartChunkAsync(new TracingStartChunkOptions { Title = title }); }
    }

    /// <summary>Ends the step's part: saved as a file when it should be kept (returns the path), else thrown away. <paramref name="closing"/>: the context closes after this step.</summary>
    public static async Task<string?> StopAsync(IBrowserContext context, string setting, bool failed, bool closing, string workspaceRoot, string step)
    {
        var keep = failed || setting.Trim().Equals("always", StringComparison.OrdinalIgnoreCase);
        string? path = null;
        if (keep)
        {
            var folder = Path.Combine(workspaceRoot, "Traces");
            Directory.CreateDirectory(folder);
            var safe = string.Concat(step.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
            path = Path.Combine(folder, $"{safe}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.zip");
        }
        try
        {
            if (closing) await context.Tracing.StopAsync(new TracingStopOptions { Path = path });
            else await context.Tracing.StopChunkAsync(new TracingStopChunkOptions { Path = path });
        }
        catch (PlaywrightException) { return null; }
        return path is not null && File.Exists(path) ? path : null;
    }
}

/// <summary>
/// Self-healing that a person approves: when a run had to use another saved way to find an element (the chosen locator found nothing), the template can
/// be changed to use the way that worked. <c>Heal</c>: <c>suggest</c> (default) writes the changed script next to the template (<c>name.healed.cs</c>) for
/// "Update the script" in the overview; <c>update</c> changes the template at once (a copy of the old one is kept); <c>no</c> leaves it.
/// </summary>
public static class BrowserHealing
{
    /// <summary>The script with every statement that used <c>From</c> using <c>To</c> instead. Comment lines (the saved ways) are left as they are.</summary>
    public static string Apply(string script, IEnumerable<(string From, string To)> heals)
    {
        var lines = script.Replace("\r\n", "\n").Split('\n');
        foreach (var (from, to) in heals.Distinct())
            for (var i = 0; i < lines.Length; i++)
                if (!lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal) && lines[i].Contains(from, StringComparison.Ordinal))
                    lines[i] = lines[i].Replace(from, to, StringComparison.Ordinal);
        var joined = string.Join("\n", lines);
        return script.Contains("\r\n", StringComparison.Ordinal) ? joined.Replace("\n", "\r\n") : joined;
    }

    /// <summary>The file the suggested script is written to: <c>Templates/login.cs</c> → <c>Templates/login.healed.cs</c>.</summary>
    public static string SuggestionPath(string templatePath) => Path.Combine(Path.GetDirectoryName(templatePath) ?? ".", Path.GetFileNameWithoutExtension(templatePath) + ".healed" + Path.GetExtension(templatePath));

    /// <summary>Writes the healed script as the setting says and returns the text for the step's row: what changed and where the script is.</summary>
    public static string? Write(string templatePath, IReadOnlyList<(string From, string To)> heals, string setting)
    {
        var mode = (setting ?? string.Empty).Trim().ToLowerInvariant();
        if (heals.Count == 0 || mode == "no" || string.IsNullOrWhiteSpace(templatePath) || !File.Exists(templatePath)) return null;
        var old = File.ReadAllText(templatePath);
        var healed = Apply(old, heals);
        if (healed == old) return null;
        if (mode == "update")
        {
            var backups = Path.Combine(Path.GetDirectoryName(templatePath) ?? ".", ".backup");
            Directory.CreateDirectory(backups);
            File.Copy(templatePath, Path.Combine(backups, $"{Path.GetFileNameWithoutExtension(templatePath)}-{DateTime.Now:yyyyMMdd-HHmmss}{Path.GetExtension(templatePath)}"), overwrite: true);
            File.WriteAllText(templatePath, healed);
            return $"The script was updated to the ways that worked (the old one is in {backups})";
        }
        var suggestion = SuggestionPath(templatePath);
        File.WriteAllText(suggestion, healed);
        return $"(healed script: {suggestion})";
    }

    /// <summary>"Update the script": the suggested script replaces the template (a copy of the old one is kept) and the suggestion goes away.</summary>
    public static void Accept(string suggestionPath)
    {
        var name = Path.GetFileName(suggestionPath);
        var template = Path.Combine(Path.GetDirectoryName(suggestionPath) ?? ".", name.Replace(".healed", string.Empty, StringComparison.Ordinal));
        if (File.Exists(template))
        {
            var backups = Path.Combine(Path.GetDirectoryName(template) ?? ".", ".backup");
            Directory.CreateDirectory(backups);
            File.Copy(template, Path.Combine(backups, $"{Path.GetFileNameWithoutExtension(template)}-{DateTime.Now:yyyyMMdd-HHmmss}{Path.GetExtension(template)}"), overwrite: true);
        }
        File.Copy(suggestionPath, template, overwrite: true);
        File.Delete(suggestionPath);
    }
}
