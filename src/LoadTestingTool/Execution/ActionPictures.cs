using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis.Scripting;
using Microsoft.Playwright;

namespace LoadTestingTool.Execution;

/// <summary>
/// Debug recording of a hidden browser run: before every action a picture of the window the action works in is saved, with a red border round the action's element.
/// The pictures of a row are in <c>&lt;run folder&gt;/&lt;row&gt;/</c> with an <c>index.ndjson</c> that the picture window reads while the run goes on. Switched on by the environment variable
/// <c>TST_ACTION_PICTURES</c> (the run folder), which the application sets when "Record action pictures" is ticked for an instance.
/// </summary>
public sealed class ActionPictures
{
    public const string EnvironmentVariable = "TST_ACTION_PICTURES";
    private static readonly object Gate = new();
    private readonly string _folder;
    private readonly string _step;
    private int _count;

    private ActionPictures(string folder, string step) { _folder = folder; _step = step; }

    /// <summary>The recording for this row and step, or null when the run does not record.</summary>
    public static ActionPictures? Open(string rowLabel, string step, string? runFolder = null)
    {
        runFolder ??= Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (string.IsNullOrWhiteSpace(runFolder)) return null;
        try
        {
            var folder = Path.Combine(runFolder.Trim(), SafeName(rowLabel.Length == 0 ? "row" : rowLabel));
            Directory.CreateDirectory(folder);
            var pictures = new ActionPictures(folder, step);
            if (!File.Exists(Path.Combine(folder, "index.ndjson"))) pictures.Write(new { kind = "row", label = rowLabel.Length == 0 ? "row" : rowLabel });
            pictures._count = Directory.GetFiles(folder, "*.png").Length;
            return pictures;
        }
        catch (Exception) { return null; }
    }

    public static string SafeName(string text) => string.Concat(text.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_')).Trim('_');

    private void Write(object line)
    {
        try { lock (Gate) File.AppendAllText(Path.Combine(_folder, "index.ndjson"), JsonSerializer.Serialize(line) + "\n", Encoding.UTF8); } catch (Exception) { }
    }

    public void StepStarted() => Write(new { kind = "step", step = _step, status = "running", at = DateTime.Now.ToString("HH:mm:ss") });
    public void StepEnded(bool passed, string error = "") => Write(new { kind = "step", step = _step, status = passed ? "passed" : "failed", error, at = DateTime.Now.ToString("HH:mm:ss") });

    /// <summary>The picture before action <paramref name="index"/> (0-based): the window the action works in, with its element outlined.</summary>
    public async Task BeforeAsync(int index, IReadOnlyList<StepAction> actions, BrowserGlobals globals, ScriptOptions options, IPage main)
    {
        try
        {
            var action = index >= 0 && index < actions.Count ? actions[index] : null;
            var tab = action is null ? 0 : ActionTrace.TabOf(action.Code);
            IPage window = main;
            try { if (tab > 0) { var other = globals.Tab(tab); if (!other.IsClosed) window = other; } } catch (Exception) { }
            await ShootAsync(window, action?.Code ?? string.Empty, globals, options, action?.Number ?? index + 1, action?.Name ?? string.Empty, false);
        }
        catch (Exception) { }
    }

    /// <summary>The picture when the step ended: after the last action, or of the failed window (with the border) when it failed.</summary>
    public async Task EndAsync(IPage window, bool failed, string failedCode, BrowserGlobals globals, ScriptOptions options, int number)
    {
        try { await ShootAsync(window, failed ? failedCode : string.Empty, globals, options, number, failed ? "failed" : "end", true); }
        catch (Exception) { }
    }

    /// <summary>Saves a picture taken some other way (the Desktop step): the frame is already drawn in it.</summary>
    public void Save(byte[] png, int number, string name, string code, string title, bool last)
    {
        try
        {
            var file = $"{++_count:000}-{SafeName(_step)}-{(last ? name : number.ToString())}.png";
            File.WriteAllBytes(Path.Combine(_folder, file), png);
            Write(new { kind = "picture", file, step = _step, action = last ? 0 : number, name, code = last ? string.Empty : ActionTrace.Short(code), url = string.Empty, title, bordered = !last && code.Length > 0, at = DateTime.Now.ToString("HH:mm:ss") });
        }
        catch (Exception) { }
    }

    private async Task ShootAsync(IPage window, string code, BrowserGlobals globals, ScriptOptions options, int number, string name, bool last)
    {
        var file = $"{++_count:000}-{SafeName(_step)}-{(last ? name : number.ToString())}.png";
        var bordered = false;
        async Task Shoot() => await window.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(_folder, file), FullPage = false, Timeout = 5000 });
        if (code.Length > 0) bordered = await FailedElement.ShootWithBorderAsync(code, globals, options, Shoot);
        else await Shoot();
        string title = string.Empty;
        try { title = await window.TitleAsync(); } catch (Exception) { }
        Write(new { kind = "picture", file, step = _step, action = last ? 0 : number, name, code = last ? string.Empty : ActionTrace.Short(code), url = window.Url, title, bordered, at = DateTime.Now.ToString("HH:mm:ss") });
    }
}
