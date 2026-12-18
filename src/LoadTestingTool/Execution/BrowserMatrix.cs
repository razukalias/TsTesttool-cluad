using System.Text.Json;
using System.Text.RegularExpressions;
using LoadTestingTool.Domain;
using Microsoft.Playwright;

namespace LoadTestingTool.Execution;

/// <summary>
/// One Browser step, several screens or browsers: the settings <c>Sizes</c> ("1366x768, iPhone 13, iPad Mini") and <c>Browsers</c> ("chrome, firefox")
/// run the script once per combination. Every check row and the error name the combination ("[firefox · iPhone 13] …"); the step passes when all pass.
/// </summary>
public static class BrowserMatrix
{
    public sealed record Variant(string Browser, string Size)
    {
        public string Label => string.Join(" · ", new[] { Browser, Size }.Where(x => x.Length > 0));
    }

    private static List<string> Items(string text) => (text ?? string.Empty).Split([',', '\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The combinations to run; none when neither setting is used (or a step through, which is for one person at one screen).</summary>
    public static List<Variant> Variants(BrowserStepOptions options)
    {
        var browsers = Items(options.Browsers);
        var sizes = Items(options.Sizes);
        if (browsers.Count == 0 && sizes.Count == 0) return [];
        if (!options.StepThrough.Trim().Equals("no", StringComparison.OrdinalIgnoreCase) && options.StepThrough.Trim().Length > 0) return [];
        if (!string.IsNullOrWhiteSpace(options.UseBrowserOf)) return [];   // a step in another step's browser has no browser of its own to vary
        if (browsers.Count == 0) browsers = [string.Empty];
        if (sizes.Count == 0) sizes = [string.Empty];
        return browsers.SelectMany(b => sizes.Select(s => new Variant(b, s))).ToList();
    }

    /// <summary>The settings of one combination: its browser, and a fixed page size (width x height) or a device.</summary>
    public static BrowserStepOptions Apply(BrowserStepOptions options, Variant variant)
    {
        var copy = JsonSerializer.Deserialize<BrowserStepOptions>(JsonSerializer.Serialize(options))!;
        copy.Sizes = string.Empty; copy.Browsers = string.Empty; copy.Capture = options.Capture;
        if (variant.Browser.Length > 0) copy.Browser = variant.Browser;
        if (Regex.Match(variant.Size, @"^(\d{2,5})\s*[x×]\s*(\d{2,5})$") is { Success: true } m)
        {
            copy.Viewport = "fixed size"; copy.ViewportWidth = int.Parse(m.Groups[1].Value); copy.ViewportHeight = int.Parse(m.Groups[2].Value); copy.Device = string.Empty;
        }
        else if (variant.Size.Length > 0) copy.Device = variant.Size;
        if (copy.ShareBrowser.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase)) copy.ShareBrowser = "no";   // later steps could not tell which one to use
        return copy;
    }

    /// <summary>A Playwright device ("iPhone 13", "Pixel 7", "iPad Mini" …): screen, scale, touch, mobile and user agent. An unknown name says which ones are near it.</summary>
    public static BrowserNewContextOptions DeviceOptions(IPlaywright playwright, string name)
    {
        var devices = playwright.Devices;
        var key = devices.Keys.FirstOrDefault(k => k.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (key is null)
        {
            var near = devices.Keys.Where(k => k.Split(' ')[0].Equals(name.Trim().Split(' ')[0], StringComparison.OrdinalIgnoreCase) && !k.EndsWith("landscape", StringComparison.OrdinalIgnoreCase)).Take(30);
            throw new InvalidDataException($"There is no device called '{name.Trim()}'. {(near.Any() ? "Similar: " + string.Join(", ", near) + "." : "Use a size such as 390x844, or a name such as iPhone 13, Pixel 7, iPad Mini.")}");
        }
        return devices[key];
    }

    /// <summary>Runs every combination one after another and makes one result of them.</summary>
    public static async Task<StepResult> RunAsync(StepExecutionRequest request, BrowserStepOptions options, IReadOnlyList<Variant> variants, Func<BrowserStepOptions, Variant, Task<StepResult>> run)
    {
        var total = new StepResult { StepType = StepType.Browser, StepName = request.Step.StepName, Succeeded = true };
        var summary = new List<Dictionary<string, object?>>();
        var errors = new List<string>();
        foreach (var variant in variants)
        {
            if (request.CancellationToken.IsCancellationRequested) break;
            var one = await run(options, variant);
            total.DurationMs += one.DurationMs;
            total.Succeeded &= one.Succeeded;
            foreach (var check in one.Checks) total.Checks.Add(check with { Name = $"[{variant.Label}] {check.Name}" });
            foreach (var action in one.Actions) total.Actions.Add(action);
            foreach (var (key, value) in one.Outputs) { if (!total.Outputs.ContainsKey(key)) total.Outputs[key] = value; total.Outputs[$"{variant.Label}.{key}"] = value; }
            if (!one.Succeeded) errors.Add($"[{variant.Label}] {one.ErrorMessage}");
            summary.Add(new Dictionary<string, object?> { ["variant"] = variant.Label, ["passed"] = one.Succeeded, ["error"] = one.ErrorMessage, ["durationMs"] = one.DurationMs });
            if (total.RequestText.Length == 0) { total.RequestText = one.RequestText; total.LogBody = one.LogBody; total.LogMethod = one.LogMethod; }
        }
        total.Outputs["variants"] = summary;
        total.ResponseText = JsonSerializer.Serialize(summary);
        total.ErrorMessage = string.Join(" | ", errors);
        // the step's result for a response column is "did it pass on every screen and browser" (each check row already says where)
        total.Checks.Insert(0, new StepCheck($"Ran on {variants.Count} combinations", errors.Count == 0, string.Join(", ", variants.Select(v => v.Label)), errors.Count == 0 ? "all passed" : $"{errors.Count} failed", string.Empty));
        return total;
    }
}

/// <summary>
/// "One user only" (Browser setting OneUserOnly): the first data row that reaches the step runs it in every iteration, every other row skips it. A
/// hybrid load test: many WebFlow users make the load, one real browser measures how the pages feel meanwhile.
/// </summary>
public static class OneUser
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Owners = new(StringComparer.OrdinalIgnoreCase);

    public static bool Wanted(RequestStep step)
    {
        if (step.StepType != StepType.Browser || !step.StepConfig.Contains("OneUserOnly", StringComparison.OrdinalIgnoreCase)) return false;
        try { return StepConfig.Read<BrowserStepOptions>(step).OneUserOnly.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase); }
        catch (Exception) { return false; }
    }

    /// <summary>True when this row runs the step: it is the first row that asked for it (in this testcase and environment), or that row again in a later iteration.</summary>
    public static bool Claim(string testcase, string step, string environment, string rowKey) => Owners.GetOrAdd($"{testcase}\u001F{step}\u001F{environment}", rowKey) == rowKey;

    public static void Clear() => Owners.Clear();
}

/// <summary>Browser setting SaveAsWebFlow: what the browser sent while the step ran (a HAR file Playwright wrote) becomes WebFlow requests, noise left out and values that travel connected.</summary>
public static class BrowserToWebFlow
{
    public static string Save(string harPath, string workspaceRoot, string name, IEnumerable<(string Method, string Url, string ContentType, byte[] Data)>? uploads = null)
    {
        var entries = WebFlow.WebFlowHar.Parse(File.ReadAllText(harPath));
        WebFlow.WebFlowHar.AttachUploads(entries, uploads);
        WebFlow.WebFlowHar.Correlate(entries);
        var flow = WebFlow.WebFlowHar.ToFlow(entries);
        var file = name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? name : name + ".json";
        var path = Path.IsPathRooted(file) ? file : Path.Combine(workspaceRoot, "Templates", file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, flow.ToJson());
        return path;
    }
}
