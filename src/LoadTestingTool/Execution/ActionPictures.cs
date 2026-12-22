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
    /// <summary>The switch file the application can write while the run goes on ("on|folder" or "off|folder"): Show actions now, Pause and Stop pictures.</summary>
    public const string SwitchVariable = "TST_ACTION_PICTURES_SWITCH";
    private static readonly object Gate = new();
    private readonly string _row;
    private readonly string _step;
    private readonly string? _fixedRunFolder;
    private string _folder = string.Empty;
    private bool _stepAnnounced, _stepStarted;
    private int _count;

    private ActionPictures(string row, string step, string? fixedRunFolder) { _row = row; _step = step; _fixedRunFolder = fixedRunFolder; }

    /// <summary>The recording for this row and step, or null when the run cannot record (no folder and no switch). With a switch it records only while the switch is on.</summary>
    public static ActionPictures? Open(string rowLabel, string step, string? runFolder = null)
    {
        runFolder ??= Environment.GetEnvironmentVariable(EnvironmentVariable);
        var hasSwitch = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SwitchVariable));
        if (string.IsNullOrWhiteSpace(runFolder) && !hasSwitch) return null;
        return new ActionPictures(rowLabel.Length == 0 ? "row" : rowLabel, step, string.IsNullOrWhiteSpace(runFolder) ? null : runFolder.Trim());
    }

    /// <summary>The run folder the pictures go to now, or null while they are off: the switch decides when there is one, else the folder the run was started with.</summary>
    private string? RunFolder => PictureSwitch.Read() is { } state ? (state.On ? state.Folder : null) : _fixedRunFolder;

    /// <summary>True when a picture is to be taken now; makes the row's folder and announces the row and the step the first time.</summary>
    private bool Ready()
    {
        var runFolder = RunFolder;
        if (string.IsNullOrWhiteSpace(runFolder)) return false;
        try
        {
            var folder = Path.Combine(runFolder, SafeName(_row));
            if (folder != _folder)
            {
                Directory.CreateDirectory(folder);
                _folder = folder; _stepAnnounced = false;
                if (!File.Exists(Path.Combine(folder, "index.ndjson"))) Write(new { kind = "row", label = _row });
                _count = Directory.GetFiles(folder, "*.png").Length;
            }
            if (!_stepAnnounced && _stepStarted) { _stepAnnounced = true; Write(new { kind = "step", step = _step, status = "running", at = DateTime.Now.ToString("HH:mm:ss") }); }
            return true;
        }
        catch (Exception) { return false; }
    }

    public static string SafeName(string text) => string.Concat(text.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_')).Trim('_');

    private void Write(object line)
    {
        if (_folder.Length == 0) return;
        try { lock (Gate) File.AppendAllText(Path.Combine(_folder, "index.ndjson"), JsonSerializer.Serialize(line) + "\n", Encoding.UTF8); } catch (Exception) { }
    }

    public void StepStarted() { _stepStarted = true; Ready(); }
    public void StepEnded(bool passed, string error = "") { if (_stepAnnounced && Ready()) Write(new { kind = "step", step = _step, status = passed ? "passed" : "failed", error, at = DateTime.Now.ToString("HH:mm:ss") }); }

    /// <summary>The picture before action <paramref name="index"/> (0-based): the window the action works in, with its element outlined.</summary>
    public async Task BeforeAsync(int index, IReadOnlyList<StepAction> actions, BrowserGlobals globals, ScriptOptions options, IPage main)
    {
        if (!Ready()) return;   // pictures off (or paused) now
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
        if (!Ready()) return;
        try { await ShootAsync(window, failed ? failedCode : string.Empty, globals, options, number, failed ? "failed" : "end", true); }
        catch (Exception) { }
    }

    /// <summary>Saves a picture taken some other way (the Desktop step): the frame is already drawn in it.</summary>
    public void Save(byte[] png, int number, string name, string code, string title, bool last)
    {
        if (!Ready()) return;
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

/// <summary>
/// The on/off switch of action pictures for a running run: a small file whose path the application gives the runner (<see cref="ActionPictures.SwitchVariable"/>),
/// holding "on|run folder" or "off|run folder". Show actions now writes on, the picture panel's Pause and Stop write off. It is read at most a few times a second.
/// </summary>
public static class PictureSwitch
{
    private static readonly object Sync = new();
    private static DateTime _readAt = DateTime.MinValue;
    private static (bool On, string Folder)? _state;

    public static string? FilePath => Environment.GetEnvironmentVariable(ActionPictures.SwitchVariable) is { Length: > 0 } path ? path.Trim() : null;

    /// <summary>The switch now, or null when there is no switch file (the run then records as it was started).</summary>
    public static (bool On, string Folder)? Read()
    {
        if (FilePath is not { } path) return null;
        lock (Sync)
        {
            if ((DateTime.UtcNow - _readAt).TotalMilliseconds < 300) return _state;
            _readAt = DateTime.UtcNow;
            try { _state = File.Exists(path) ? Parse(File.ReadAllText(path)) : null; } catch (IOException) { }   // being written: keep the last state
            return _state;
        }
    }

    public static (bool On, string Folder)? Parse(string text)
    {
        var parts = text.Trim().Split('|', 2);
        if (parts.Length < 2 || parts[1].Trim().Length == 0) return null;
        return (parts[0].Trim().Equals("on", StringComparison.OrdinalIgnoreCase), parts[1].Trim());
    }

    /// <summary>Writes the switch (the application side).</summary>
    public static void Write(string path, bool on, string folder)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, $"{(on ? "on" : "off")}|{folder}");
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Forgets what was read (tests).</summary>
    public static void Reset() { lock (Sync) { _readAt = DateTime.MinValue; _state = null; } }
}
