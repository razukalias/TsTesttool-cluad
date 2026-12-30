using LoadTestingTool.Domain;
using System.Text.RegularExpressions;

namespace LoadTestingTool.Execution.Desktop;

/// <summary>
/// What a Desktop step script can use. Everything waits for the control (polling, up to <see cref="TimeoutMs"/>) instead of sleeping a fixed time, and fails with what it was waiting for.
/// <code>
/// Launch(@"C:\Windows\System32\calc.exe");
/// Window("Calculator");
/// Click("id=num5Button");
/// await ExpectText("id=CalculatorResults", "5");
/// </code>
/// </summary>
public sealed partial class DesktopGlobals(IDesktopDriver driver, ScriptRuntime runtime, CancellationToken cancel)
{
    public ScriptRuntime Runtime { get; } = runtime;
    public CancellationToken Cancel { get; } = cancel;
    /// <summary>How long to wait for a window or control before giving up.</summary>
    public int TimeoutMs { get; set; } = 15000;
    /// <summary>How often a wait looks again.</summary>
    public int PollMs { get; set; } = 100;
    public string CurrentAction { get; private set; } = string.Empty;
    public void At(string name) => CurrentAction = name;

    /// <summary>Which action of the script starts now (the run puts <c>Mark(n);</c> before every action).</summary>
    public ActionMarks Marks { get; } = new();
    public void Mark(int index) => Marks.Add(index);

    private readonly List<DesktopProcess> _started = [];
    private DesktopWindow? _window;

    public List<StepCheck> Checks { get; } = [];
    public Dictionary<string, object?> Captured { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal IReadOnlyList<DesktopProcess> Started => _started;
    internal DesktopWindow? CurrentWindow => _window;
    /// <summary>When set, every window picked with Window(...) is put over this frame.</summary>
    internal IDesktopViewport? Viewport { get; set; }

    /// <summary>Starts a program. It is closed when the step ends, unless <paramref name="keepOpen"/>.</summary>
    public DesktopProcess Launch(string path, string arguments = "", string workingDirectory = "", bool keepOpen = false)
    {
        var process = driver.Launch(ProductNames.Current(path), arguments, workingDirectory);
        if (!keepOpen) _started.Add(process);
        return process;
    }

    /// <summary>Waits for a window whose title is this text (or contains it with <paramref name="contains"/>) and makes it the window the next lines work in.</summary>
    public async Task<DesktopWindow> Window(string title, bool contains = true)
    {
        if (title.StartsWith('@')) title = Screens.WindowOf(title[1..].Trim()) ?? throw new ArgumentException($"No screen '{title[1..]}' in {DesktopScreens.FileName}.");
        StartDialogWatch();
        var found = await WaitAsync(() => driver.Windows().FirstOrDefault(w => contains ? w.Title.Contains(title, StringComparison.OrdinalIgnoreCase) : string.Equals(w.Title, title, StringComparison.OrdinalIgnoreCase)),
            $"a window titled '{title}'", () => string.Join(", ", driver.Windows().Select(w => $"'{w.Title}'")));
        _window = found;
        if (Viewport is { } frame) { var b = frame.Bounds; try { found.SetBounds(b.X, b.Y, b.Width, b.Height); } catch (Exception) { } }
        try { found.BringToFront(); } catch (Exception) { }
        return found;
    }

    /// <summary>Waits for the control and returns it.</summary>
    public async Task<DesktopElement> Find(string selector)
    {
        var locator = Locator(selector);
        var what = $"the control {locator}";
        if (!RepairSimilar || locator.Ways.All(w => w.OnScreen || w.Sap is not null) || _window is null) return await WaitAsync(() => Locate(locator), what, () => Describe());
        var quick = Math.Min(TimeoutMs, RepairAfterMs);
        try { return await WaitAsync(() => Locate(locator), what, () => string.Empty, quick); }
        catch (TimeoutException) { }
        return TryRepair(locator) ?? await WaitAsync(() => Locate(locator), what, () => Describe() + Closest(locator), Math.Max(PollMs, TimeoutMs - quick));
    }

    /// <summary>True when the control is there now (does not wait).</summary>
    public bool Exists(string selector) => Locate(Locator(selector), quiet: true) is not null;

    public async Task Click(string selector) { var e = await Enabled(selector); e.Click(); }
    public async Task MouseClick(string selector) { var e = await Enabled(selector); e.MouseClick(); }
    public async Task DoubleClick(string selector) { var e = await Enabled(selector); e.DoubleClick(); }
    public async Task RightClick(string selector) { var e = await Enabled(selector); e.RightClick(); }
    /// <summary>Sets the text of a text box (without the keyboard).</summary>
    public async Task Fill(string selector, string text) { var e = await Enabled(selector); e.SetText(text); }
    /// <summary>Focuses the control and types with the keyboard.</summary>
    public async Task Type(string selector, string text) { var e = await Enabled(selector); e.Focus(); e.Type(text); }
    public async Task Select(string selector, string item) { var e = await Enabled(selector); e.Select(item); }
    public async Task Tick(string selector, bool on = true) { var e = await Enabled(selector); e.SetChecked(on); }
    public async Task<string> Text(string selector) => (await Find(selector)).Text;

    private async Task<DesktopElement> Enabled(string selector)
    {
        var element = await Find(selector);
        var locator = Locator(selector);
        // a control that is there but not ready (disabled) is waited for too
        if (!element.Enabled) element = await WaitAsync(() => Locate(locator) is { Enabled: true } e ? e : null, $"the control {locator} to be enabled", () => Describe());
        return element;
    }

    /// <summary>Waits until the control is gone (a dialog closed, a spinner finished).</summary>
    public async Task WaitGone(string selector)
    {
        var locator = Locator(selector);
        await WaitAsync(() => Locate(locator, quiet: true) is null ? new object() : null, $"the control {locator} to go away", () => Describe());
    }

    public async Task ExpectText(string selector, string expected, bool contains = false)
        => await Check($"{selector} shows {(contains ? "containing " : string.Empty)}'{expected}'", () => ExpectAsync(selector, e => contains ? e.Text.Contains(expected, StringComparison.Ordinal) : e.Text == expected, expected, e => e.Text));
    public async Task ExpectEnabled(string selector, bool enabled = true)
        => await Check($"{selector} is {(enabled ? "enabled" : "disabled")}", () => ExpectAsync(selector, e => e.Enabled == enabled, enabled ? "enabled" : "disabled", e => e.Enabled ? "enabled" : "disabled"));
    public async Task ExpectChecked(string selector, bool on = true)
        => await Check($"{selector} is {(on ? "ticked" : "not ticked")}", () => ExpectAsync(selector, e => e.Checked == on, on ? "ticked" : "not ticked", e => e.Checked is null ? "has no tick" : e.Checked == true ? "ticked" : "not ticked"));
    public async Task ExpectGone(string selector)
        => await Check($"{selector} is gone", async () => { var locator = Locator(selector); try { await WaitAsync(() => Locate(locator, quiet: true) is null ? new object() : null, "gone", () => string.Empty); } catch (TimeoutException) { throw new CheckFailed("gone", "still there"); } });

    private async Task ExpectAsync(string selector, Func<DesktopElement, bool> ok, string expected, Func<DesktopElement, string> actual)
    {
        var locator = Locator(selector);
        DesktopElement? last = null;
        try { await WaitAsync(() => { last = Locate(locator); return last is not null && ok(last) ? last : null; }, expected, () => string.Empty); }
        catch (TimeoutException) { throw new CheckFailed(expected, last is null ? "the control was not found" : actual(last)); }
    }

    /// <summary>Runs a check; a failure becomes a FAIL row (what was expected, what was found) and the script goes on.</summary>
    public async Task Check(string name, Func<Task> check)
    {
        try { await check(); Checks.Add(new StepCheck(name, true, string.Empty, string.Empty, string.Empty)); }
        catch (CheckFailed failed) { Checks.Add(new StepCheck(name, false, failed.Expected, failed.Actual, $"expected {failed.Expected}, found {failed.Actual}")); }
        catch (TimeoutException ex) { Checks.Add(new StepCheck(name, false, string.Empty, string.Empty, ex.Message)); }
    }

    /// <summary>Keeps a value the response sheet can judge (a column <c>Step.name</c>).</summary>
    public Task Capture(string name, object? value)
    {
        Captured[name] = value is string text ? Regex.Replace(text, @"\s+", " ").Trim() : value is bool yes ? (yes ? "true" : "false") : value;
        return Task.CompletedTask;
    }

    /// <summary>A picture of the control (or of the window, or of the screen) saved as PNG; returns the path.</summary>
    public async Task<string> Screenshot(string folder, string? selector = null, string name = "screenshot")
    {
        var bytes = selector is null ? (_window?.Capture() ?? driver.CaptureScreen()) : (await Find(selector)).Capture();
        if (bytes is null) return string.Empty;
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{Safe(name)}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png");
        await File.WriteAllBytesAsync(path, bytes, Cancel);
        return path;
    }

    internal static string Safe(string text) => string.Concat(text.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));

    private IReadOnlyList<DesktopElement> FindNow(DesktopSelector selector)
    {
        if (_window is null) throw new InvalidOperationException("No window yet: call Window(\"title\") first.");
        return _window.FindAll(selector);
    }

    private static DesktopElement? Pick(DesktopSelector selector, IReadOnlyList<DesktopElement> found)
        => found.Count == 0 ? null : selector.Index is { } i ? (i < found.Count ? found[i] : null) : found[0];

    private string Describe()
    {
        try { return _window is null ? string.Empty : "The window has: " + string.Join(", ", _window.FindAll(DesktopSelector.Parse("name~=")).Take(15).Select(e => $"{e.ControlType} '{e.Name}'{(e.AutomationId.Length > 0 ? $" id={e.AutomationId}" : string.Empty)}")); }
        catch (Exception) { return string.Empty; }
    }

    private async Task<T> WaitAsync<T>(Func<T?> probe, string what, Func<string> hint, int? limitMs = null) where T : class
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            Cancel.ThrowIfCancellationRequested();
            var value = probe();
            if (value is not null) return value;
            if (watch.ElapsedMilliseconds >= (limitMs ?? TimeoutMs))
            {
                var more = hint();
                throw new TimeoutException($"Waited {TimeoutMs / 1000.0:0.#} s for {what}, but it did not show up.{(more.Length > 0 ? " " + more : string.Empty)}");
            }
            await Task.Delay(PollMs, Cancel);
        }
    }

    private sealed class CheckFailed(string expected, string actual) : Exception
    {
        public string Expected { get; } = expected;
        public string Actual { get; } = actual;
    }
}
