using System.Diagnostics;
using System.Text.Json;
using LoadTestingTool.Domain;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using Microsoft.Playwright;

namespace LoadTestingTool.Execution;

/// <summary>What a Browser step's script can use: <c>page</c> (a new tab), <c>context</c>, <c>browser</c> and <c>Runtime</c> (the run's variables, <c>Runtime.Get("name")</c> or <c>_name_</c>).</summary>
public sealed class BrowserGlobals
{
    public required ScriptRuntime Runtime { get; init; }
    public required IPage page { get; init; }
    public required IBrowserContext context { get; init; }
    public required IBrowser browser { get; init; }
}

/// <summary>Installs the browsers Playwright drives (a one-time download per machine).</summary>
public static class BrowserInstaller
{
    public static readonly string[] Browsers = ["chromium", "firefox", "webkit"];

    /// <summary>Runs <c>playwright install &lt;browser&gt;</c>. Returns 0 when it worked.</summary>
    public static int Install(string browser)
        => Microsoft.Playwright.Program.Main(["install", Browsers.Contains(browser, StringComparer.OrdinalIgnoreCase) ? browser.ToLowerInvariant() : "chromium"]);

    /// <summary>The text of a failure that means the browser is missing, turned into what to do about it.</summary>
    public static string Explain(string message)
        => message.Contains("Executable doesn't exist", StringComparison.OrdinalIgnoreCase) || message.Contains("playwright install", StringComparison.OrdinalIgnoreCase)
            ? "The browser is not installed on this computer. Install it once: in the editor press Install browser in the Browser step, or run  playwright install chromium  (firefox, webkit)."
            : message;
}

/// <summary>
/// The Browser step: runs a Playwright C# script (template or Inline; <c>_name_</c> reads a request column) in a browser of its own: <c>page</c>, <c>context</c>,
/// <c>browser</c> and <c>Runtime</c> are ready. A screenshot is kept on failure (or always, or never; setting Screenshot).
/// </summary>
public sealed class BrowserStepExecutor : IStepExecutor
{
    public StepType StepType => StepType.Browser;

    public async Task<StepResult> ExecuteAsync(StepExecutionRequest request)
    {
        var started = Stopwatch.GetTimestamp();
        var result = new StepResult { StepType = StepType, StepName = request.Step.StepName };
        IPage? page = null;
        var options = new BrowserStepOptions();
        try
        {
            options = StepConfig.Read<BrowserStepOptions>(request.Step);
            var code = string.IsNullOrWhiteSpace(request.TemplateText) ? options.Inline : request.TemplateText;
            if (!string.IsNullOrWhiteSpace(options.Source)) code = await File.ReadAllTextAsync(WorkspaceGuard.Resolve(request.WorkspaceRoot, options.Source), request.CancellationToken);
            if (string.IsNullOrWhiteSpace(code)) throw new InvalidDataException("A Browser step needs a script (the Template, or Inline in the step settings).");
            var stepThrough = options.StepThrough.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase);
            if (stepThrough && !options.Window.Trim().Equals("visible", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Step through needs the Window setting 'visible' (the actions are shown and run in the page). Set Step through to 'no' for an unattended run.");
            result.RequestText = code;
            result.LogMethod = $"Browser ({options.Browser})";
            result.LogBody = code;
            var scriptCode = CSharpScriptStepExecutor.ExpandRuntimePlaceholders(code);

            using var playwright = await Playwright.CreateAsync();
            var browserType = BrowserLaunch.TypeFor(playwright, options.Browser);
            await using var browser = await browserType.LaunchAsync(BrowserLaunch.Options(options.Browser, !options.Window.Trim().Equals("visible", StringComparison.OrdinalIgnoreCase), options.Channel, options.NaturalBrowser, options.SlowMoMs));
            await using var context = await browser.NewContextAsync(new BrowserNewContextOptions { ViewportSize = new ViewportSize { Width = options.ViewportWidth, Height = options.ViewportHeight } });
            var seconds = Math.Max(1, options.TimeoutSeconds);
            context.SetDefaultTimeout(seconds * 1000);
            var stepping = stepThrough ? new BrowserStepThrough(request.Step.StepName) { TemplatePath = string.IsNullOrWhiteSpace(options.Source) && !string.IsNullOrWhiteSpace(request.TemplateText) ? request.TemplatePath : string.Empty } : null;
            if (stepping is not null) await stepping.AttachAsync(context, browser);
            page = await context.NewPageAsync();
            var globals = new BrowserGlobals { Runtime = new ScriptRuntime(request.Context, null), page = page, context = context, browser = browser };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(request.CancellationToken);
            if (stepping is null) timeout.CancelAfter(TimeSpan.FromSeconds(seconds));   // a step-through run takes as long as the person needs
            var scriptOptions = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly)
                .AddReferences(ScriptMetadataReferences.Create(typeof(IPage).Assembly))
                .AddImports("System", "System.Linq", "System.Collections.Generic", "System.Threading.Tasks", "System.Text.RegularExpressions", "LoadTestingTool.Domain", "Microsoft.Playwright");
            try
            {
                var value = stepping is not null ? await stepping.RunAsync(scriptCode, scriptOptions, globals, timeout.Token) : await CSharpScript.EvaluateAsync<object?>(scriptCode, scriptOptions, globals, typeof(BrowserGlobals), timeout.Token);
                result.Outputs["result"] = value;
                if (options.SettleSeconds > 0) { try { await page.WaitForLoadStateAsync(LoadState.NetworkIdle, new() { Timeout = options.SettleSeconds * 1000 }); } catch (Exception ex) when (ex is TimeoutException or PlaywrightException) { } }
                var pageText = string.Empty;
                try { pageText = (await page.InnerTextAsync("body")) ?? string.Empty; } catch (PlaywrightException) { }
                if (pageText.Length > 20000) pageText = pageText[..20000];
                result.Outputs["text"] = pageText;
                // an assertion on the response checks what the script returned, else what the page shows
                result.ResponseText = value is null ? pageText : JsonSerializer.Serialize(value);
                result.Outputs["url"] = page.Url;
                result.Outputs["title"] = await page.TitleAsync();
                result.Succeeded = true;
                if (options.Screenshot.Equals("always", StringComparison.OrdinalIgnoreCase)) result.Outputs["screenshot"] = await TakeScreenshotAsync(page, request, result.StepName);
            }
            catch (Exception ex)
            {
                if (!options.Screenshot.Equals("never", StringComparison.OrdinalIgnoreCase)) result.Outputs["screenshot"] = await TakeScreenshotAsync(page, request, result.StepName);
                result.ErrorMessage = BrowserInstaller.Explain(ex is CompilationErrorException ? ex.Message : ex.Message) + (result.Outputs.TryGetValue("screenshot", out var shot) && shot is string path && path.Length > 0 ? $" (screenshot: {path})" : string.Empty);
            }
        }
        catch (Exception ex) { result.ErrorMessage = BrowserInstaller.Explain(ex.Message); }
        result.DurationMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return result;
    }

    private static async Task<string> TakeScreenshotAsync(IPage page, StepExecutionRequest request, string step)
    {
        try
        {
            var folder = Path.Combine(request.WorkspaceRoot, "Screenshots");
            Directory.CreateDirectory(folder);
            var safe = string.Concat(step.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
            var path = Path.Combine(folder, $"{safe}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png");
            await page.ScreenshotAsync(new PageScreenshotOptions { Path = path, FullPage = true });
            return path;
        }
        catch (Exception) { return string.Empty; }
    }
}
