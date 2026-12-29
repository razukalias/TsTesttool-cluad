using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using LoadTestingTool.Domain;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using Microsoft.Playwright;

namespace LoadTestingTool.Execution;

/// <summary>What a Browser step's script can use: <c>page</c> (a new tab), <c>context</c>, <c>browser</c> and <c>Runtime</c> (the run's variables, <c>Runtime.Get("name")</c> or <c>_name_</c>).</summary>
/// <summary>A browser that a Browser step keeps open for the later steps of its testcase row.</summary>
public sealed class SharedBrowser(IPlaywright playwright, IBrowser browser, IBrowserContext context, IPage page, int idleMinutes) : IAsyncDisposable
{
    /// <summary>The window is shown (a step that works in this browser can be stepped through or answer a manual check).</summary>
    public bool Visible { get; init; }
    private Timer? _clock;
    public IPlaywright Playwright { get; } = playwright;
    public IBrowser Browser { get; } = browser;
    public IBrowserContext Context { get; } = context;
    public IPage Page { get; set; } = page;
    /// <summary>Every tab the browser opened, in the order it opened them (a tab that was closed keeps its number): the steps after the first ask for tab <c>n</c> by that number, however many tabs were closed on the way.</summary>
    public List<IPage> Tabs { get; init; } = [];

    private TimeSpan Idle => TimeSpan.FromMinutes(Math.Max(1, idleMinutes));
    /// <summary>Starts the idle clock: a browser nobody uses for the set time is closed (<paramref name="onIdle"/>).</summary>
    internal void StartClock(Action<SharedBrowser> onIdle) { _clock?.Dispose(); _clock = new Timer(_ => onIdle(this), null, Idle, Timeout.InfiniteTimeSpan); }
    /// <summary>Someone uses the browser: the idle clock starts again.</summary>
    internal void Restart() => _clock?.Change(Idle, Timeout.InfiniteTimeSpan);

    public async ValueTask DisposeAsync()
    {
        _clock?.Dispose();
        try { await Context.DisposeAsync(); } catch (Exception ex) when (ex is PlaywrightException or ObjectDisposedException) { }
        try { await Browser.CloseAsync(); } catch (Exception ex) when (ex is PlaywrightException or ObjectDisposedException) { }
        Playwright.Dispose();
    }
}

/// <summary>The shared browsers of the testcase rows: one set per row (its execution context), so rows that run side by side never meet. Closed when the row ends, when a step closes them, or when idle too long.</summary>
public static class BrowserSessions
{
    /// <summary>Step through is on, the step works in a browser of its own, and its settings say Window = headless in so many words: headless wins.</summary>
    internal static bool HeadlessWins(RequestStep step, BrowserStepOptions options)
        => options.StepThrough.Trim().Length > 0 && !options.StepThrough.Trim().Equals("no", StringComparison.OrdinalIgnoreCase)
           && string.IsNullOrWhiteSpace(options.UseBrowserOf) && WindowWrittenAsHeadless(step);

    /// <summary>True when the step's settings say Window = headless in so many words (the editor writes it when headless is chosen), as opposed to leaving Window out.</summary>
    internal static bool WindowWrittenAsHeadless(RequestStep step)
    {
        try
        {
            using var document = StepConfig.Parse(step);
            return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && document.RootElement.EnumerateObject().Any(p => p.Name.Equals("Window", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == System.Text.Json.JsonValueKind.String && p.Value.GetString()!.Trim().Equals("headless", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception) { return false; }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<LoadTestingTool.Domain.ExecutionContext, System.Collections.Concurrent.ConcurrentDictionary<string, SharedBrowser>> Rows = new();

    private static System.Collections.Concurrent.ConcurrentDictionary<string, SharedBrowser> Of(LoadTestingTool.Domain.ExecutionContext row) => Rows.GetValue(row, _ => new(StringComparer.OrdinalIgnoreCase));

    /// <summary>The open shared browser of that step in this row, or null (not shared, failed, closed).</summary>
    public static SharedBrowser? Find(LoadTestingTool.Domain.ExecutionContext row, string step)
    {
        if (!Of(row).TryGetValue(step.Trim(), out var shared)) return null;
        shared.Restart();
        return shared.Browser.IsConnected ? shared : null;
    }

    public static async Task OpenAsync(LoadTestingTool.Domain.ExecutionContext row, string step, SharedBrowser shared)
    {
        var all = Of(row);
        if (all.TryRemove(step, out var old)) await old.DisposeAsync();   // the step ran again (a loop): its new browser replaces the old one
        all[step] = shared;
        shared.StartClock(idle =>
        {
            var names = all.Where(p => ReferenceEquals(p.Value, idle)).Select(p => p.Key).ToList();   // the step that started it and the steps that handed it on
            if (names.Count == 0) return;
            foreach (var name in names) all.TryRemove(name, out _);
            _ = idle.DisposeAsync().AsTask();
        });
    }

    /// <summary>Another step names the same open browser as its own (a step that works in a shared browser and shares it on).</summary>
    public static void Alias(LoadTestingTool.Domain.ExecutionContext row, string step, SharedBrowser shared) => Of(row)[step.Trim()] = shared;

    /// <summary>Closes one shared browser (step given) or all of the row.</summary>
    public static async Task CloseAsync(LoadTestingTool.Domain.ExecutionContext row, string? step = null)
    {
        if (!Rows.TryGetValue(row, out var all)) return;
        var closing = new List<SharedBrowser>();
        foreach (var name in step is null ? all.Keys.ToList() : [step.Trim()])
            if (all.TryRemove(name, out var shared) && !closing.Contains(shared)) closing.Add(shared);
        foreach (var shared in closing)   // one browser, however many step names reach it
            foreach (var other in all.Where(p => ReferenceEquals(p.Value, shared)).Select(p => p.Key).ToList()) all.TryRemove(other, out _);
        foreach (var shared in closing) await shared.DisposeAsync();
    }

    public static int OpenCount(LoadTestingTool.Domain.ExecutionContext row) => Rows.TryGetValue(row, out var all) ? all.Count : 0;
}

/// <summary>Logins (cookies and storage of a browser context) that Browser steps keep in memory for the run, by name. Never written to a file.</summary>
public static class BrowserLogins
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Saved = new(StringComparer.OrdinalIgnoreCase);
    public static void Save(string name, string state) => Saved[name] = state;
    public static string? Find(string name) => Saved.TryGetValue(name, out var state) ? state : null;
    public static void Clear() => Saved.Clear();
    /// <summary>The name with its _column_ parts filled in from the row (one login per user).</summary>
    public static string NameFor(string name, ScriptRuntime runtime) => Regex.Replace(name.Trim(), @"_([\p{L}\p{N}._-]+)_", m => runtime.Get(m.Groups[1].Value)?.ToString() ?? m.Value);
}

public sealed partial class BrowserGlobals
{
    public required ScriptRuntime Runtime { get; init; }
    public required IPage page { get; init; }
    public required IBrowserContext context { get; init; }
    public required IBrowser browser { get; init; }

    /// <summary>The name of the action that runs now (set by <c>At("name");</c> lines the recorder saved names for), so a failure can say which action it was.</summary>
    public string CurrentAction { get; private set; } = string.Empty;

    public void At(string name) => CurrentAction = name;

    /// <summary>Which action of the script starts now (the run puts <c>Mark(n);</c> before every action).</summary>
    public ActionMarks Marks { get; } = new();
    public void Mark(int index) { if (Abandoned) throw new OperationCanceledException("The step's time limit is over."); Marks.Add(index); }

    /// <summary>The step ended at its time limit: the script does no further action.</summary>
    internal volatile bool Abandoned;

    /// <summary>Set when the run records action pictures: takes the picture before action <c>index</c> (the run puts <c>await Picture(n);</c> after each <c>Mark(n);</c>).</summary>
    public Func<int, Task>? PictureHook { get; set; }
    public async Task Picture(int index) { if (PictureHook is { } hook) await hook(index); }

    /// <summary>How the next pop-up (alert, confirm, prompt) is answered: <c>AnswerDialog(true);</c> presses OK, <c>AnswerDialog(false);</c> Cancel. Put it before the action that opens the pop-up.</summary>
    public void AnswerDialog(bool accept = true, string? text = null) => BrowserDialogs.Answer(context, accept, text);

    /// <summary>Every tab the browser opened, in order (the first one is 0); a closed tab keeps its number.</summary>
    public List<IPage> Tabs { get; init; } = [];

    /// <summary>
    /// Drags from one element to another the way a person does: the mouse goes to the spot in <paramref name="from"/>, is pressed, moves over to the spot in <paramref name="to"/> in small steps
    /// (editors that draw a line or move a node follow every move), rests a moment over the target, and is released. The spots are fractions of the element's size (0.5, 0.5 is the middle).
    /// </summary>
    public async Task Drag(ILocator from, ILocator to, double fromX = 0.5, double fromY = 0.5, double toX = 0.5, double toY = 0.5, int steps = 15)
    {
        await from.ScrollIntoViewIfNeededAsync();
        var a = await from.BoundingBoxAsync() ?? throw new PlaywrightException("Drag: the element to drag from is not on the page.");
        var b = await to.BoundingBoxAsync() ?? throw new PlaywrightException("Drag: the element to drop on is not on the page.");
        var page = from.Page;
        // a spot up to 1 is a fraction of the element, a bigger one is pixels from its top left corner (what the recorder writes for a big element such as a canvas)
        static double At(double start, double size, double spot) => spot > 1 ? start + Math.Min(spot, size) : start + size * spot;
        await page.Mouse.MoveAsync((float)At(a.X, a.Width, fromX), (float)At(a.Y, a.Height, fromY));
        await page.Mouse.DownAsync();
        await Task.Delay(60, Cancel);
        var endX = (float)At(b.X, b.Width, toX); var endY = (float)At(b.Y, b.Height, toY);
        await page.Mouse.MoveAsync(endX - 1, endY - 1, new() { Steps = Math.Max(2, steps) });
        await page.Mouse.MoveAsync(endX, endY);   // a last small move: the target notices the pointer is over it, and the drop is exactly on the spot
        await Task.Delay(80, Cancel);
        await page.Mouse.UpAsync();
    }

    /// <summary>The tab with this number (0 is the first page): what a step that goes on in a shared browser uses for the tabs the step before opened.</summary>
    public IPage Tab(int number)
    {
        lock (Tabs) if (number >= 0 && number < Tabs.Count) return Tabs[number];
        var pages = context.Pages;
        return number >= 0 && number < pages.Count ? pages[number] : throw new InvalidOperationException($"The browser has not opened a tab number {number} (it opened {Math.Max(Tabs.Count, pages.Count)}).");
    }

    /// <summary>True when the browser window is visible (a person can see it): notes are drawn next to their element, manual checks ask, checks leave a ✓ or ✗ mark. In a hidden window a manual check is reported as not answered.</summary>
    public bool Visual { get; set; }

    /// <summary>Cancelled when the run is stopped: a manual check then stops waiting for an answer (the step time limit does not cut a person off).</summary>
    public CancellationToken Cancel { get; set; }

    /// <summary>The values the script reported with <see cref="Capture"/>: they become the step's outputs, which the response sheet's columns (<c>Step.name</c>) judge.</summary>
    public Dictionary<string, object?> Captured { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Reports a value the page shows under a name (a recorded assert that a response column judges): the column <c>{verb}Step.name</c> holds what is expected, with all the cell's functions.</summary>
    public async Task Capture(string name, object? value, ILocator? element = null)
    {
        Captured[name] = value is string text ? System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim() : value is bool yes ? (yes ? "true" : "false") : value;   // a yes/no is the text true or false, so a cell holding true judges it
        Verdicts.Remove(name);
        if (!Visual) return;
        // a person watching sees it as any other check: green when the row's cell in the response column agrees, red with expected and found when it does not
        await PendingAsync(element, name);
        ColumnVerdict? verdict = null;
        if (JudgeColumn is not null) try { verdict = await JudgeColumn(name, Captured[name]); } catch (Exception ex) when (ex is not OperationCanceledException) { }   // (a cell that cannot be worked out yet: the run says so at the end)
        if (verdict is not null) Verdicts[name] = verdict;
        if (element is null) return;
        if (verdict is null) await PageNotes.RunAsync(element, "mark", name, null, "read: " + (Captured[name]?.ToString() ?? "(nothing)"), replaces: name);   // the cell is empty: nothing is checked, only read
        else await PageNotes.RunAsync(element, "mark", verdict.Text, verdict.Passed, verdict.Passed == true ? string.Empty : (verdict.Passed is null ? $"known bug: {verdict.Text}, " : string.Empty) + $"expected {verdict.Expected}, found {verdict.Actual}", replaces: name);
    }

    /// <summary>What the response columns said about the values read so far (only in a visible run).</summary>
    internal Dictionary<string, ColumnVerdict> Verdicts { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Func<string, object?, Task<ColumnVerdict?>>? JudgeColumn { get; set; }

    private const string ItemNameJs = "e => { const t = (e.innerText ?? e.textContent ?? '').replace(/\\s+/g, ' ').trim(); if (t) return t; const l = e.labels && e.labels[0]; return ((l && l.innerText) || e.getAttribute('aria-label') || e.value || '').replace(/\\s+/g, ' ').trim(); }";
    private const string ItemValueJs = "e => typeof e.value === 'string' ? e.value : (e.getAttribute('value') ?? e.getAttribute('data-value') ?? e.id ?? '')";
    private const string ItemSelectedJs = "e => e.selected === true || e.checked === true || e.getAttribute('aria-selected') === 'true' || e.getAttribute('aria-checked') === 'true' || e.getAttribute('aria-current') === 'true'";

    /// <summary>
    /// What a list shows: the names (what is written on the items), the values or the selected items, in order, joined with <c>|</c>. <paramref name="container"/> is the drop-down, list, menu, radio group or table;
    /// <paramref name="itemSelector"/> finds the items inside it (empty: the container's children).
    /// </summary>
    public async Task<string> Items(ILocator container, string itemSelector, string what)
    {
        var items = string.IsNullOrWhiteSpace(itemSelector) ? container.Locator(":scope > *") : container.Locator(itemSelector);
        var js = $"(els, what) => {{ const sel = {ItemSelectedJs}; const name = {ItemNameJs}; const value = {ItemValueJs}; return (what === 'selected' ? els.filter(sel) : els).map(what === 'values' ? value : name).join('|'); }}";
        return await items.EvaluateAllAsync<string>(js, what);
    }

    /// <summary>A check on a list: waits (like Playwright's own checks) until the list reads as expected, otherwise it fails with what was expected and what was found.</summary>
    /// <summary>Where the saved pictures are (Baselines in the workbook folder); the step sets it.</summary>
    public string BaselineFolder { get; set; } = "Baselines";

    /// <summary>The files of an upload from a data-row cell: paths separated by | (or one per line), for <c>SetInputFilesAsync(Files(Runtime.Text("files")))</c>.
    /// A path that is not full is looked for in the workspace (the folder of Baselines) first.</summary>
    public string[] Files(string? paths)
    {
        var root = Path.GetDirectoryName(Path.GetFullPath(BaselineFolder)) ?? string.Empty;
        return BrowserCode.FilesIn(paths ?? string.Empty)
            .Select(p => !Path.IsPathRooted(p) && root.Length > 0 && File.Exists(Path.Combine(root, p)) ? Path.Combine(root, p) : p)
            .ToArray();
    }

    /// <summary>
    /// Checks that an area of the page ("x,y,width,height" in CSS pixels of the window, then optionally "|x,y,w,h; …" parts of the area to ignore) looks like the saved picture
    /// <paramref name="name"/> (Baselines/name.png). The first time it is saved; a different picture fails with the share of pixels that differ, and the seen and difference pictures are saved next to it.
    /// </summary>
    public async Task ExpectArea(IPage tab, string name, string area, double tolerance = 0.01, int timeoutMs = 5000)
    {
        var parts = area.Split('|', 2);
        var n = parts[0].Split(',').Select(v => float.Parse(v.Trim(), System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        if (n.Length != 4) throw new ArgumentException($"An area looks like 'x,y,width,height', not '{parts[0]}'.");
        var ignore = parts.Length > 1 ? parts[1] : null;
        async Task<LoadTestingTool.Execution.Desktop.PngImage> Shot() => LoadTestingTool.Execution.Desktop.PngImage.Decode(await tab.ScreenshotAsync(new PageScreenshotOptions { Style = PageNotes.OutOfPictures, Clip = new Clip { X = n[0], Y = n[1], Width = n[2], Height = n[3] }, Animations = ScreenshotAnimations.Disabled }));
        var safe = string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        var file = Path.Combine(BaselineFolder, safe + ".png");
        if (!File.Exists(file)) { Directory.CreateDirectory(BaselineFolder); await File.WriteAllBytesAsync(file, (await Shot()).Encode()); return; }
        var baseline = LoadTestingTool.Execution.Desktop.PngImage.Decode(await File.ReadAllBytesAsync(file));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        LoadTestingTool.Execution.Desktop.PngImage actual; double difference;
        while (true)
        {
            actual = await Shot();
            LoadTestingTool.Execution.Desktop.DesktopImages.Mask(ignore, baseline, actual);
            difference = LoadTestingTool.Execution.Desktop.DesktopImages.Difference(baseline, actual);
            if (difference <= tolerance || watch.ElapsedMilliseconds >= timeoutMs) break;
            await Task.Delay(200, Cancel);
        }
        if (difference <= tolerance) return;
        await File.WriteAllBytesAsync(Path.ChangeExtension(file, ".actual.png"), actual.Encode());
        await File.WriteAllBytesAsync(Path.ChangeExtension(file, ".diff.png"), LoadTestingTool.Execution.Desktop.DesktopImages.DiffImage(baseline, actual).Encode());
        throw new PlaywrightException($"The area {parts[0]} does not look like '{name}': {difference * 100:0.##} % of it differs (see {Path.GetFileName(Path.ChangeExtension(file, ".diff.png"))}).{KeptPictures(file)}");
    }

    public async Task ExpectItems(ILocator container, string itemSelector, string what, string expected, int timeoutMs = 5000)
    {
        static string Norm(string text) => string.Join("|", (text ?? string.Empty).Split('|').Select(part => Regex.Replace(part, @"\s+", " ").Trim()));
        var want = Norm(expected);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        string got;
        while (true)
        {
            got = Norm(await Items(container, itemSelector, what));
            if (got == want) return;
            if (watch.ElapsedMilliseconds >= timeoutMs) break;
            await Task.Delay(100, Cancel);
        }
        throw new PlaywrightException($"The {what} of the list differ: expected {want}\nReceived: {got}");
    }

    /// <summary>How long <see cref="Pick"/> waits for the chosen way of finding an element before it looks for another way (ms).</summary>
    public int FallbackWaitMs { get; set; } = 2500;

    /// <summary>
    /// Finds an element by the way that was chosen, or, when that finds nothing within a short time (a real site changes its ids and texts), by one of the other ways saved with the recording.
    /// When none finds anything either, the chosen one is returned and the action fails or waits as it always did. A fallback that was used is a row in the response, so it is noticed.
    /// </summary>
    /// <summary>The locator as it is: a script statement cannot start <c>await (…)</c>, so the picked locator goes through this name.</summary>
    public ILocator Found(ILocator locator) => locator;

    /// <summary>The locators that found nothing and the saved ways that worked instead, as script text: what "Update the script" puts in the template.</summary>
    public List<(string From, string To)> Healed { get; } = [];

    /// <summary>
    /// <see cref="Pick(ILocator, ILocator[])"/> with the script text of each way, so a way that had to be used can heal the script: the run writes
    /// (or suggests) the template with that way instead of the one that found nothing.
    /// </summary>
    public async Task<ILocator> Pick(ILocator chosen, string chosenCode, params (string Code, ILocator Locator)[] others)
    {
        var picked = await Pick(chosen, others.Select(o => o.Locator).ToArray());
        if (!ReferenceEquals(picked, chosen))
            foreach (var other in others)
                if (ReferenceEquals(other.Locator, picked)) { lock (Healed) if (!Healed.Contains((chosenCode, other.Code))) Healed.Add((chosenCode, other.Code)); break; }
        return picked;
    }

    public async Task<ILocator> Pick(ILocator chosen, params ILocator[] others)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                if (await chosen.CountAsync() > 0) return chosen;
                if (watch.ElapsedMilliseconds >= FallbackWaitMs)
                    foreach (var other in others)
                        if (await other.CountAsync() > 0)
                        {
                            Checks.Add(new StepCheck("The chosen locator found nothing, another saved way was used", true, chosen.ToString() ?? string.Empty, other.ToString() ?? string.Empty, string.Empty));
                            return other;
                        }
            }
            catch (Exception ex) when (ex is PlaywrightException or TimeoutException) { return chosen; }
            if (watch.ElapsedMilliseconds >= FallbackWaitMs) return chosen;
            await Task.Delay(100, Cancel);
        }
    }

    /// <summary>What <see cref="Check"/> found, in order; the step turns each into a pass/fail row of the response.</summary>
    public List<StepCheck> Checks { get; } = [];

    /// <summary>Runs one check (a recorded assert). A failure is kept as a FAIL row with what was expected and what was found, and the script goes on; Playwright's wait for the page to settle still applies. With <paramref name="element"/> a stepping run marks the element ✓ or ✗.</summary>
    public async Task Check(string name, Func<Task> check, ILocator? element = null)
    {
        _missingShown = false;
        await PendingAsync(element, name);
        try { await check(); Checks.Add(new StepCheck(name, true, string.Empty, string.Empty, string.Empty)); await MarkAsync(element, true, name, string.Empty); }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            var text = ex.Message;
            var first = text.Split('\n')[0].Trim();
            var expected = Regex.Match(first, @"expected\s+(.+)$", RegexOptions.IgnoreCase) is { Success: true } e ? e.Groups[1].Value : Regex.Match(text, @"Expected[^:\r\n]*:\s*(.+)") is { Success: true } e2 ? e2.Groups[1].Value.Trim() : string.Empty;
            var actual = Regex.Match(text, @"(?:Actual value|But was|Received[^:\r\n]*):\s*(.+)") is { Success: true } r ? r.Groups[1].Value.Trim() : string.Empty;
            Checks.Add(new StepCheck(name, false, expected, actual, first));
            await MarkAsync(element, false, name, (expected.Length > 0 || actual.Length > 0 ? $"expected {expected}, found {(actual.Length > 0 ? actual : "(unknown)")}" : first));
        }
    }

    /// <summary>
    /// Waits for something (an element, the network) and measures how long it took. Within <paramref name="limitMs"/> it is a PASS row that says how long it took ("took 640 ms, limit 2000 ms");
    /// later, or never, it is a FAIL row with the time, and the script goes on. This is how a slow frame or a slow payload shows up as a number and not only as a timeout.
    /// </summary>
    public async Task Timed(string name, int limitMs, Func<Task> wait, ILocator? element = null)
    {
        await PendingAsync(element, name);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        string? problem = null;
        try { await wait(); }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException) { problem = ex.Message.Split('\n')[0].Trim(); }
        watch.Stop();
        var took = (int)watch.ElapsedMilliseconds;
        var passed = problem is null && took <= limitMs;
        var actual = problem is null ? $"took {took} ms" : $"not done after {took} ms";
        Checks.Add(new StepCheck(name, passed, $"within {limitMs} ms", actual, passed ? string.Empty : problem ?? $"took {took} ms, more than the {limitMs} ms allowed"));
        await MarkAsync(element, passed, name, $"{actual}, limit {limitMs} ms");
    }

    /// <summary>A note on an element (recorded with the note option of the bar): drawn next to the element while a person steps through; otherwise nothing happens.</summary>
    public async Task Note(ILocator element, string text)
    {
        if (Visual) await PageNotes.RunAsync(element, "note", text, null, null);
    }

    /// <summary>A check a person answers: while stepping through, a pass/fail form opens next to the element; in any other run it is reported as not answered (it does not fail the test).</summary>
    public async Task Manual(ILocator element, string text)
    {
        if (!Visual) { Checks.Add(new StepCheck(text, false, "Pass", "not answered", "A manual check needs a person: set Window to visible.", Answered: false, Manual: true)); return; }
        var asking = PageNotes.RunAsync(element, "manual", text, null, null);
        var stopped = Task.Delay(Timeout.Infinite, Cancel);
        var answer = await Task.WhenAny(asking, stopped) == asking ? await asking : null;
        if (answer is null) { Checks.Add(new StepCheck(text, false, "Pass", "not answered", "The manual check was not answered.", Answered: false, Manual: true)); return; }
        var parts = answer.Split('|', 2);
        var passed = parts[0] == "pass";
        var comment = parts.Length > 1 ? parts[1].Trim() : string.Empty;
        Checks.Add(new StepCheck(text, passed, "Pass", passed ? (comment.Length > 0 ? comment : "Pass") : (comment.Length > 0 ? comment : "Fail"), passed ? string.Empty : "Answered Fail by hand" + (comment.Length > 0 ? ": " + comment : string.Empty), Manual: true));
    }

    /// <summary>The placeholder of a check on its element, drawn before the check runs; the result replaces it (green when it held, red when it did not).</summary>
    private async Task PendingAsync(ILocator? element, string name)
    {
        if (Visual && element is not null) await PageNotes.RunAsync(element, "pending", name, null, null, waitMs: 1500);
    }

    private async Task MarkAsync(ILocator? element, bool passed, string name, string detail)
    {
        detail = NamedFiles.Without(detail);
        if (!Visual || element is null) return;
        if (!passed && _missingShown) { _missingShown = false; return; }   // its empty place is marked already
        // the element is not there to be marked (hidden, gone): a failure is shown where it should be
        if (await PageNotes.RunAsync(element, "mark", name, passed, detail, waitMs: 1000) is null && !passed) await ShowMissingAsync(element.Page, name + (detail.Length > 0 ? " — " + detail : string.Empty), null, element);
        _missingShown = false;
    }
}

/// <summary>Draws notes, marks and the manual-check form in the page, next to an element.</summary>
internal static class PageNotes
{
    /// <summary>The style that keeps the notes, marks and panel of this program out of a picture that is compared (it reaches into every frame).</summary>
    public const string OutOfPictures = "[data-tst-note], [data-tst-panel] { display: none !important; }";

    private const string Script = """
        (el, a) => new Promise(resolve => {
          if (a.kind !== 'mark') el.scrollIntoView({ block: 'center', inline: 'center' });
          const host = document.createElement('div');
          host.style.cssText = 'all:initial;position:fixed;top:0;left:0;width:0;height:0;z-index:2147483646';
          host.setAttribute('data-tst-note', a.kind === 'pending' ? 'pending:' + a.text : a.kind);
          const root = host.attachShadow({ mode: 'closed' });
          const font = 'font:12px/1.4 system-ui,Segoe UI,sans-serif;';
          const mk = (css, text) => { const n = document.createElement('div'); n.style.cssText = css; if (text !== undefined) n.textContent = text; return n; };
          const keep = (node, place) => { root.append(node); const tick = () => { if (!el.isConnected) { node.remove(); clearInterval(t); return; } place(el.getBoundingClientRect()); }; const t = setInterval(tick, 250); tick(); };
          document.documentElement.appendChild(host);
          if (a.kind === 'pending' || a.kind === 'mark') {
            // the placeholder of a check is replaced by its result
            if (a.kind === 'mark') document.querySelectorAll('[data-tst-note="pending:' + (a.replaces || a.text).replace(/"/g, '') + '"]').forEach(n => n.remove());
          }
          if (a.kind === 'pending') {
            el.scrollIntoView({ block: 'center', inline: 'center' });
            const frame = mk('position:fixed;pointer-events:none;box-sizing:border-box;border:2px dashed #1a73e8;border-radius:3px');
            const tag = mk('position:fixed;max-width:320px;border-radius:6px;padding:2px 8px;pointer-events:none;color:#fff;background:#1a73e8;' + font, '◔ check: ' + a.text.slice(0, 120));
            root.append(frame);
            keep(frame, r => { frame.style.left = r.left + 'px'; frame.style.top = r.top + 'px'; frame.style.width = r.width + 'px'; frame.style.height = r.height + 'px'; });
            keep(tag, r => { tag.style.left = Math.max(4, Math.min(r.left, innerWidth - 330)) + 'px'; tag.style.top = (r.bottom + 4 + 26 > innerHeight ? Math.max(4, r.top - 30) : r.bottom + 4) + 'px'; });
            resolve('shown'); return;
          }
          if (a.kind === 'mark') {
            const ok = a.passed, neutral = a.neutral;
            const color = neutral ? '#1a73e8' : ok ? '#1e8e3e' : '#d93025';
            const badge = mk('position:fixed;width:22px;height:22px;border-radius:11px;text-align:center;line-height:22px;color:#fff;font:bold 13px system-ui;pointer-events:none;background:' + color, neutral ? 'i' : ok ? '✓' : '✗');
            badge.title = a.text + (a.detail ? ' — ' + a.detail : ''); (window.__tstMarks = window.__tstMarks || []).push({ text: a.text, passed: ok, detail: a.detail });
            keep(badge, r => { badge.style.left = Math.max(0, r.right - 11) + 'px'; badge.style.top = Math.max(0, r.top - 11) + 'px'; });
            const ring = mk('position:fixed;pointer-events:none;box-sizing:border-box;border:2px solid ' + color + ';border-radius:3px');
            root.append(ring); keep(ring, r => { ring.style.left = r.left + 'px'; ring.style.top = r.top + 'px'; ring.style.width = r.width + 'px'; ring.style.height = r.height + 'px'; });
            // what the check was and what the page had (a failure: expected and found), in a chip under the element
            const shown = (neutral ? a.detail : (ok ? a.text : a.text + ' — ' + a.detail)).slice(0, 140);
            if (shown) {
              const chip = mk('position:fixed;max-width:320px;border-radius:6px;padding:3px 8px;pointer-events:none;color:#fff;box-shadow:0 2px 8px rgba(0,0,0,.3);background:' + color + ';' + font, (neutral ? 'ⓘ ' : ok ? '✓ ' : '✗ ') + shown);
              keep(chip, r => { chip.style.left = Math.max(4, Math.min(r.left, innerWidth - 330)) + 'px'; chip.style.top = (r.bottom + 4 + 26 > innerHeight ? Math.max(4, r.top - 30) : r.bottom + 4) + 'px'; });
            }
            resolve('shown'); return;
          }
          const card = mk('position:fixed;max-width:320px;background:#fff8d6;color:#1a1a1a;border:1px solid #d4b106;border-radius:8px;padding:8px 10px;box-shadow:0 4px 16px rgba(0,0,0,.25);' + font);
          const outline = mk('position:fixed;pointer-events:none;border:2px solid #d4b106;border-radius:3px;box-sizing:border-box');
          const place = r => {
            outline.style.left = r.left + 'px'; outline.style.top = r.top + 'px'; outline.style.width = r.width + 'px'; outline.style.height = r.height + 'px';
            const h = card.offsetHeight || 60;
            card.style.left = Math.max(6, Math.min(r.left, innerWidth - 330)) + 'px';
            card.style.top = (r.bottom + 8 + h > innerHeight ? Math.max(6, r.top - h - 8) : r.bottom + 8) + 'px';
          };
          if (a.kind === 'note') {
            card.textContent = '📝 ' + a.text;
            root.append(outline); keep(card, place); resolve('shown'); return;
          }
          card.append(mk('font-weight:600;margin-bottom:6px', '☐ ' + a.text));
          const input = document.createElement('input');
          input.placeholder = 'Comment (optional)';
          input.style.cssText = 'width:100%;box-sizing:border-box;height:26px;border:1px solid #c9c9c9;border-radius:5px;padding:0 6px;background:#fff;color:#1a1a1a;' + font;
          input.onkeydown = e => e.stopPropagation();
          const row = mk('display:flex;gap:8px;margin-top:6px');
          const done = pass => { const comment = input.value; card.remove(); outline.remove(); const ok = pass;
            const badge = mk('position:fixed;width:22px;height:22px;border-radius:11px;text-align:center;line-height:22px;color:#fff;font:bold 13px system-ui;pointer-events:none;background:' + (ok ? '#1e8e3e' : '#d93025'), ok ? '✓' : '✗');
            badge.title = a.text + (comment ? ' — ' + comment : '');
            keep(badge, r => { badge.style.left = Math.max(0, r.right - 11) + 'px'; badge.style.top = Math.max(0, r.top - 11) + 'px'; });
            resolve((pass ? 'pass|' : 'fail|') + comment); };
          const button = (text, color, pass) => { const b = mk('cursor:pointer;color:#fff;padding:4px 14px;border-radius:5px;user-select:none;background:' + color, text); b.onclick = () => done(pass); return b; };
          row.append(button('✓ Pass', '#1e8e3e', true), button('✗ Fail', '#d93025', false));
          card.append(input, row);
          window.__tstAnswer = (pass, comment) => { input.value = comment || ''; done(pass); };   // (also how a test answers: the form sits in a closed shadow root)
          root.append(outline); keep(card, place);
        })
        """;

    private const string MissingScript = """
        (el, a) => {
          let box = a.w > 0 ? { x: a.x, y: a.y, w: a.w, h: a.h } : null;
          if (!box && el) {
            // a hidden element has no place of its own: the nearest thing round it that shows
            for (let n = el; n && n !== document.body && n !== document.documentElement; n = n.parentElement) { const r = n.getBoundingClientRect(); if (r.width > 4 && r.height > 4) { box = { x: r.left + scrollX, y: r.top + scrollY, w: r.width, h: r.height }; break; } }
          }
          document.querySelectorAll('[data-tst-note^="pending:"]').forEach(n => n.remove());
          const host = document.createElement('div');
          host.style.cssText = 'all:initial;position:fixed;top:0;left:0;width:0;height:0;z-index:2147483646'; host.setAttribute('data-tst-note', 'missing');
          const root = host.attachShadow({ mode: 'closed' });
          const mk = (css, text) => { const n = document.createElement('div'); n.style.cssText = css; if (text !== undefined) n.textContent = text; root.append(n); return n; };
          const chip = mk('position:fixed;max-width:360px;border-radius:6px;padding:4px 10px;pointer-events:none;color:#fff;background:#d93025;box-shadow:0 2px 8px rgba(0,0,0,.3);font:bold 12px/1.4 system-ui,Segoe UI,sans-serif', '✗ ' + a.text.slice(0, 200));
          document.documentElement.appendChild(host);
          (window.__tstMarks = window.__tstMarks || []).push({ text: a.text, passed: false, detail: '', missing: box || true });
          if (!box) { chip.style.left = '50%'; chip.style.top = '60px'; chip.style.transform = 'translateX(-50%)'; return; }
          if (box.y < scrollY || box.y + box.h > scrollY + innerHeight) window.scrollTo({ left: scrollX, top: Math.max(0, box.y + box.h / 2 - innerHeight / 2), behavior: 'instant' });
          const ring = mk('position:fixed;pointer-events:none;box-sizing:border-box;border:3px dashed #d93025;background:rgba(217,48,37,.12);border-radius:3px');
          const place = () => {
            const x = box.x - scrollX, y = box.y - scrollY;
            Object.assign(ring.style, { left: x + 'px', top: y + 'px', width: Math.max(24, box.w) + 'px', height: Math.max(24, box.h) + 'px' });
            const below = y + Math.max(24, box.h) + 4; chip.style.left = Math.max(4, Math.min(x, innerWidth - 370)) + 'px'; chip.style.top = (below + 28 > innerHeight ? Math.max(4, y - 32) : below) + 'px';
          };
          place(); setInterval(place, 250);
        }
        """;

    /// <summary>Marks the place of something that is not there. True when it was drawn.</summary>
    public static async Task<bool> MissingAsync(IFrame? frame, IPage page, ILocator? element, string text, PicturePlace? place)
    {
        var data = new { text, x = place?.X ?? 0, y = place?.Y ?? 0, w = place?.W ?? 0, h = place?.H ?? 0 };
        try
        {
            if (frame is not null) { await frame.EvaluateAsync($"a => ({MissingScript})(null, a)", data); return true; }
            if (element is not null && await element.CountAsync() > 0) { await element.First.EvaluateAsync(MissingScript, data, new() { Timeout = 1000 }); return true; }
            await page.EvaluateAsync($"a => ({MissingScript})(null, a)", data);
            return true;
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException) { return false; }
    }

    /// <summary>Takes every note, mark and placeholder off the pages of the browser (the step is over).</summary>
    public static async Task ClearAsync(IPage page)
    {
        try
        {
            foreach (var frame in page.Frames)
                try { await frame.EvaluateAsync("() => document.querySelectorAll('[data-tst-note]').forEach(n => n.remove())"); }
                catch (Exception ex) when (ex is PlaywrightException or TimeoutException) { }
        }
        catch (Exception ex) when (ex is PlaywrightException or ObjectDisposedException) { }
    }

    /// <summary>Shows a note, a mark or a manual check next to the element; for a manual check it waits for the answer ("pass|comment" or "fail|comment"), else it answers "shown". Null when it could not be shown.</summary>
    public static async Task<string?> RunAsync(ILocator element, string kind, string text, bool? passed, string? detail, int waitMs = 5000, string? replaces = null)
    {
        try
        {
            await element.First.WaitForAsync(new() { Timeout = waitMs });
            // a manual check waits for the person as long as it takes
            return await element.First.EvaluateAsync<string>(Script, new { kind, text, passed = passed ?? false, neutral = passed is null, detail = detail ?? string.Empty, replaces = replaces ?? string.Empty }, new() { Timeout = 0 });
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException) { return null; }
    }
}

/// <summary>One check of a Browser script: its name, whether it held, and (when it failed) what was expected and what the page had.</summary>
public sealed record StepCheck(string Name, bool Passed, string Expected, string Actual, string Message, bool Answered = true, bool Manual = false);

/// <summary>Installs the browsers Playwright drives (a one-time download per machine).</summary>
public static class BrowserInstaller
{
    public static readonly string[] Browsers = ["chromium", "firefox", "webkit"];

    /// <summary>Runs <c>playwright install &lt;browser&gt;</c>. Returns 0 when it worked.</summary>
    public static int Install(string browser)
        => Microsoft.Playwright.Program.Main(["install", Browsers.Contains(browser, StringComparer.OrdinalIgnoreCase) ? browser.ToLowerInvariant() : "chromium"]);

    /// <summary>The text of a failure that means the browser is missing, turned into what to do about it.</summary>
    public static string Explain(string message)
        => message.Contains("Headless mode is disallowed", StringComparison.OrdinalIgnoreCase)
            ? "Headless mode is blocked on this computer by a group policy (set by the administrator) for the browser that was started (Edge or Chrome). Nothing needs to be installed. Either set Window to visible on the Browser step, or set Browser to chromium (the browser that comes with Playwright, which the policy does not cover; install it once with Install browser), or ask the administrator to allow headless mode."
            : message.Contains("Executable doesn't exist", StringComparison.OrdinalIgnoreCase) || message.Contains("playwright install", StringComparison.OrdinalIgnoreCase)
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

    /// <summary>Every statement of the script that saved other ways to find its element tries them when the chosen way finds nothing (see <see cref="BrowserCode.WithFallbacks"/>).</summary>
    internal static string ApplyFallbacks(string script)
    {
        if (!script.Contains("// tst-choices:", StringComparison.Ordinal)) return script;
        foreach (var item in BrowserStepThrough.Split(script).Items)
        {
            var changed = BrowserCode.WithFallbacks(item.Code);
            if (!ReferenceEquals(changed, item.Code) && changed != item.Code) script = script.Replace(item.Code, changed);
        }
        return script;
    }

    public async Task<StepResult> ExecuteAsync(StepExecutionRequest request)
    {
        BrowserStepOptions options;
        try { options = StepConfig.Read<BrowserStepOptions>(request.Step); }
        catch (Exception ex) { return new StepResult { StepType = StepType, StepName = request.Step.StepName, ErrorMessage = ex.Message }; }
        // Window = headless wins over the debug setting Step through: the step then runs (and is timed, matrixed, hybrid) like any unattended step
        var headlessWins = BrowserSessions.HeadlessWins(request.Step, options);
        if (headlessWins) options.StepThrough = "no";
        var variants = BrowserMatrix.Variants(options);
        StepResult outcome;
        if (HybridLoad.Wanted(options) && variants.Count <= 1 && (options.StepThrough.Trim().Length == 0 || options.StepThrough.Trim().Equals("no", StringComparison.OrdinalIgnoreCase)))
            outcome = await HybridLoad.RunAsync(request, options, o => ExecuteAsync(request, o, variants.FirstOrDefault()));
        else
            outcome = variants.Count <= 1 ? await ExecuteAsync(request, options, variants.FirstOrDefault()) : await BrowserMatrix.RunAsync(request, options, variants, (o, v) => ExecuteAsync(request, o, v));
        if (headlessWins) outcome.Outputs["stepThrough"] = "off: Window is headless, and a headless browser opens no window to step through (set Window to visible to step through)";
        return outcome;
    }

    private async Task<StepResult> ExecuteAsync(StepExecutionRequest request, BrowserStepOptions given, BrowserMatrix.Variant? variant)
    {
        var started = Stopwatch.GetTimestamp();
        var result = new StepResult { StepType = StepType, StepName = request.Step.StepName };
        IPage? page = null;
        var tabs = new List<IPage>();
        var options = new BrowserStepOptions();
        IPlaywright playwright = null!; IBrowser browser = null!; IBrowserContext context = null!;
        var keepOpen = false;   // true: this step's browser is shared and stays open for the later steps of the row
        List<(string Method, string Url, string ContentType, byte[] Data)> uploads = [];   // the raw multipart bodies: the hybrid capture's own list when there is one
        string? harPath = null;   // SaveAsWebFlow: the network of the step, written by the browser when its context closes
        var borrowed = false;   // true: the browser belongs to an earlier step
        var lite = false;   // true: a lite browser: the browser process is shared with other rows (LiteBrowsers), this step only owns its context
        try
        {
            options = variant is null ? given : BrowserMatrix.Apply(given, variant);
            uploads = options.Capture?.Uploads ?? uploads;
            var code = string.IsNullOrWhiteSpace(request.TemplateText) ? options.Inline : request.TemplateText;
            if (!string.IsNullOrWhiteSpace(options.Source)) code = await File.ReadAllTextAsync(WorkspaceGuard.Resolve(request.WorkspaceRoot, options.Source), request.CancellationToken);
            if (string.IsNullOrWhiteSpace(code)) throw new InvalidDataException(MissingScript.Message("Browser", request));
            var assertsOnly = options.StepThrough.Trim().Equals("asserts only", StringComparison.OrdinalIgnoreCase);
            var stepThrough = assertsOnly || options.StepThrough.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase);
            // Window = headless wins over the debug setting: stepping needs a window, so with a hidden window the step simply runs at its own speed
            if (stepThrough && string.IsNullOrWhiteSpace(options.UseBrowserOf) && BrowserSessions.WindowWrittenAsHeadless(request.Step))
            {
                stepThrough = false; assertsOnly = false;
                result.Outputs["stepThrough"] = "off: Window is headless, and a headless browser opens no window to step through (set Window to visible to step through)";
            }
            result.RequestText = code;
            result.LogMethod = $"Browser ({BrowserLaunch.ResolveDefault(options.Browser, !options.Window.Trim().Equals("visible", StringComparison.OrdinalIgnoreCase))})";
            result.LogBody = code;
            var scriptCode = CSharpScriptStepExecutor.ExpandRuntimePlaceholders(code);

            var runtimeForNames = new ScriptRuntime(request.Context, null);
            SharedBrowser? shared = null;
            if (!string.IsNullOrWhiteSpace(options.UseBrowserOf))
                shared = BrowserSessions.Find(request.Context, options.UseBrowserOf)
                    ?? throw new InvalidOperationException($"The browser of step '{options.UseBrowserOf.Trim()}' is not open. That step must run before this one in the same row, have 'Share this browser with later steps' on, and have succeeded; a shared browser is also closed when it is idle for {options.ShareMinutes} minutes or a step closed it.");
            // stepping through shows the actions in the page, so it needs a window: the step's own browser is then visible whatever Window says; a shared browser is as visible as its first step made it
            // lite browser: a headless context in a browser shared by many rows; not with stepping, a shared browser or one the later steps use
            lite = Yes(options.LiteBrowser) && shared is null && !stepThrough && !Yes(options.ShareBrowser);
            if (Yes(options.LiteBrowser) && !lite) result.Outputs["liteBrowser"] = "off: a lite browser cannot be stepped through or shared with later steps";
            var visible = shared is not null ? shared.Visible : !lite && (stepThrough || options.Window.Trim().Equals("visible", StringComparison.OrdinalIgnoreCase));
            if (stepThrough && !visible)
                throw new InvalidOperationException($"Step through needs a visible browser, and the browser of step '{options.UseBrowserOf?.Trim()}' that this step works in is headless. Set Window to 'visible' on that step.");
            // a visible run that is not stepped through still shows a panel with the progress: it runs the actions one by one, without waiting for a button
            var passive = visible && !stepThrough;
            var traced = new List<StepAction>();
            var recording = stepThrough || passive ? null : ActionPictures.Open(request.RowLabel, request.Step.StepName);   // debug: a picture before every action of a hidden run
            if (!(stepThrough || passive)) { var shownScript = scriptCode; (scriptCode, traced) = ActionTrace.Prepare(shownScript, ApplyFallbacks(shownScript), recording is not null, timing: true, retries: options.RetryActions); if (traced.Count == 0) scriptCode = BrowserCode.WithActionNames(ApplyFallbacks(shownScript)); }   // a stepped (or shown) run does it per action, when the action runs
            var headless = !visible;
            string? popupNote = null;
            BrowserGlobals? globalsForNotes = null;   // its retry notes go into the result, also when the step fails
            // Pause between actions: the tool waits after each action itself (an action's own wait replaces it); only a script it cannot cut into actions still gets the browser's slow motion
            var slowMo = stepThrough || passive || traced.Count > 0 ? 0 : options.SlowMoMs;
            var fixedSize = BrowserLaunch.FixedViewport(options.Viewport, headless, options.ViewportWidth, options.ViewportHeight);
            if (shared is null)
            {
                async Task<IBrowser> Launch(IPlaywright with)
                {
                    var launch = BrowserLaunch.Options(options.Browser, headless, options.Channel, options.NaturalBrowser, slowMo, maximized: !fixedSize);
                    BrowserLaunch.AddWindowsSignIn(launch, options.Browser, options.WindowsSignInSites);   // the step's own list wins over the program's
                    return await BrowserLaunch.TypeFor(with, options.Browser).LaunchAsync(launch);
                }
                if (lite)
                {
                    var key = string.Join("\u001F", options.Browser, options.Channel, options.NaturalBrowser, slowMo, options.WindowsSignInSites, fixedSize);
                    (playwright, browser) = await LiteBrowsers.AcquireAsync(key, options.LiteUsersPerChrome, Launch, request.CancellationToken);
                    result.Outputs["liteBrowser"] = $"shared headless browser ({LiteBrowsers.Processes} process(es) open)";
                }
                else
                {
                    playwright = await Playwright.CreateAsync();
                    browser = await Launch(playwright);
                }
                var useLogin = string.IsNullOrWhiteSpace(options.UseLogin) ? null : BrowserLogins.NameFor(options.UseLogin, runtimeForNames);
                var startState = useLogin is null ? null : BrowserLogins.Find(useLogin);
                if (useLogin is not null) result.Outputs["login"] = startState is null ? $"no login saved as '{useLogin}': started clean" : $"started with the login saved as '{useLogin}'";
                var contextOptions = new BrowserNewContextOptions { ViewportSize = fixedSize ? new ViewportSize { Width = options.ViewportWidth, Height = options.ViewportHeight } : ViewportSize.NoViewport, StorageState = startState };
                if (!string.IsNullOrWhiteSpace(options.Device)) { contextOptions = BrowserMatrix.DeviceOptions(playwright, options.Device); contextOptions.StorageState = startState; result.Outputs["device"] = options.Device.Trim(); }
                if (!string.IsNullOrWhiteSpace(options.SaveAsWebFlow) || options.Capture is not null) { harPath = Path.Combine(Path.GetTempPath(), $"tst-{Guid.NewGuid():N}.har"); contextOptions.RecordHarPath = harPath; contextOptions.RecordHarContent = HarContentPolicy.Embed; }
                context = await browser.NewContextAsync(contextOptions);
                // a small popup (window.open with a size, resizeTo) would hide its buttons in a window the page follows: make it as big as its opener
                if (visible && !fixedSize && BrowserPopups.Enlarge(options.PopupWindows)) await BrowserPopups.WatchAsync(context, note => popupNote = note);
                if (lite && !Yes(options.LiteResources))
                    await context.RouteAsync(_ => true, async route => { if (LiteBrowsers.Skipped(route.Request.ResourceType)) await route.AbortAsync(); else await route.FallbackAsync(); });
            }
            else { borrowed = true; playwright = shared.Playwright; browser = shared.Browser; context = shared.Context; tabs = shared.Tabs; result.Outputs["sharedBrowserOf"] = options.UseBrowserOf!.Trim(); }
            try
            {
            var seconds = Math.Max(1, options.TimeoutSeconds);
            var stepWait = stepThrough && options.StepWaitSeconds > 0 ? Math.Min(options.StepWaitSeconds, seconds) : 0;   // stepping: a wrong locator fails soon, Retry / Edit / Pick follow
            context.SetDefaultTimeout((stepWait > 0 ? stepWait : seconds) * 1000);
            var sharesBrowser = options.ShareBrowser.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase) || (borrowed && !options.CloseSharedBrowser.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase));
            var stepping = stepThrough || passive ? new BrowserStepThrough(request.Step.StepName) { Passive = passive, RowLabel = request.RowLabel, Shares = sharesBrowser, AssertsOnly = assertsOnly, TemplatePath = string.IsNullOrWhiteSpace(options.Source) && !string.IsNullOrWhiteSpace(request.TemplateText) ? request.TemplatePath : string.Empty } : null;
            var diagnostics = stepThrough || options.Diagnostics.Trim().Equals("on failure", StringComparison.OrdinalIgnoreCase) ? BrowserDiagnostics.Attach(context) : null;
            if (stepping is not null) { stepping.Diagnostics = diagnostics; stepping.LogsRoot = request.WorkspaceRoot; await stepping.AttachAsync(context, browser); }
            BrowserDialogs.Install(context);
            var pageErrors = options.PageErrors.Trim().Equals("ignore", StringComparison.OrdinalIgnoreCase) ? null : new PageErrorWatch(options.IgnorePageErrors);
            pageErrors?.Attach(context);
            var tracing = BrowserTrace.Wanted(options.Trace) && stepping is null && !lite;   // a stepped run has its own snapshots and Retry
            if (tracing) { try { await BrowserTrace.StartAsync(context, request.Step.StepName); } catch (PlaywrightException) { tracing = false; } }
            context.Page += (_, opened) => opened.FileChooser += (_, _) => { };   // a recorded click that opens the file box must not open it (the file is set by its own action)
            if (!borrowed) context.Page += (_, opened) => { lock (tabs) tabs.Add(opened); };   // every tab gets its number when it opens
            page = shared?.Page ?? await context.NewPageAsync();
            // Stop: a Playwright action does not see the run's token and would go on until it ends or times out (and Slow motion adds its pause to each one).
            // Closing the browser makes the action that is running fail at once, so the step and the run end within a second or two.
            var stopContext = context; var stopBrowser = browser; var stopOwnProcess = !lite && !borrowed;
            using var closeOnStop = (request.StopToken ?? request.CancellationToken).Register(() => _ = Task.Run(async () =>
            {
                try { await stopContext.CloseAsync().WaitAsync(TimeSpan.FromSeconds(3)); } catch (Exception) { }
                if (stopOwnProcess) try { await stopBrowser.CloseAsync().WaitAsync(TimeSpan.FromSeconds(3)); } catch (Exception) { }
            }));
            if (stepping is not null) stepping.Page = page;
            if (stepping is not null) stepping.WaitSeconds = stepWait;
            var network = new NetworkLog();
            network.Attach(context);
            var globals = new BrowserGlobals { Runtime = new ScriptRuntime(request.Context, null), page = page, context = context, browser = browser, Tabs = tabs, Visual = visible, JudgeColumn = request.JudgeColumn, FailedPicturesFolder = Path.Combine(request.WorkspaceRoot, "Screenshots"), Cancel = request.CancellationToken, BaselineFolder = Path.Combine(request.WorkspaceRoot, "Baselines"), Network = network };
            globalsForNotes = globals;
            if (options.Capture is { } hybridCapture)
            {
                context.Request += (_, sent) => { var action = HybridLoad.ActionAt(traced, globals.Marks.Snapshot()); lock (hybridCapture.Sent) hybridCapture.Sent.Add((sent.Method, sent.Url, action)); };
                // the page's own calls (fetch, XMLHttpRequest): their answers are taken on the way in, because the recording loses one when the page goes on
                // right after it (a save that answers {"id":4711} and then opens the new case) and that answer is where the new id comes from
                await context.RouteAsync(_ => true, async route =>
                {
                    if (route.Request.ResourceType is not ("fetch" or "xhr")) { await route.FallbackAsync(); return; }
                    IAPIResponse answer;
                    try { answer = await route.FetchAsync(); }
                    catch (PlaywrightException) { await route.FallbackAsync(); return; }
                    // a sign-in it cannot do (Windows sign-in, a proxy): nothing was taken, the browser sends it itself
                    if (answer.Status is 401 or 407) { await answer.DisposeAsync(); await route.FallbackAsync(); return; }
                    try
                    {
                        if (answer.Status is >= 200 and < 300) { var text = await answer.TextAsync(); lock (hybridCapture.Answers) hybridCapture.Answers.Add((route.Request.Method, route.Request.Url, text)); }
                        await route.FulfillAsync(new RouteFulfillOptions { Response = answer });
                    }
                    catch (PlaywrightException) { }
                });
            }
            // the raw body of every multipart upload: the HAR keeps none, and the browser hands the bytes of a file over only to a route. Registered after the hybrid
            // route above, so it runs first and passes every request on (Fallback) untouched
            if (harPath is not null)
                await context.RouteAsync(_ => true, async route =>
                {
                    try
                    {
                        var sent = route.Request;
                        if (sent.Method is "POST" or "PUT" or "PATCH" && sent.Headers.TryGetValue("content-type", out var contentType) && contentType is not null && LoadTestingTool.Execution.WebFlow.MultipartBody.IsMultipart(contentType)
                            && sent.PostDataBuffer is { Length: > 0 } body)
                            lock (uploads) uploads.Add((sent.Method, sent.Url, contentType, body));
                    }
                    catch (PlaywrightException) { }
                    await route.FallbackAsync();
                });
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(request.CancellationToken);
            if (stepping is null || stepping.Passive) timeout.CancelAfter(ActionSettings.StepLimit(scriptCode, seconds, options.SlowMoMs, options.RetryActions, options.RetryActionWaitMs,
                options.SettleAfterActions.Trim().Equals("on", StringComparison.OrdinalIgnoreCase) ? options.SettleMaxMs : 0));   // a step-through run takes as long as the person needs
            var scriptOptions = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly)
                .AddReferences(ScriptMetadataReferences.Create(typeof(IPage).Assembly))
                .AddImports("System", "System.Linq", "System.Collections.Generic", "System.Threading.Tasks", "System.Text.RegularExpressions", "LoadTestingTool.Domain", "Microsoft.Playwright");
            if (options.SettleAfterActions.Trim().Equals("on", StringComparison.OrdinalIgnoreCase) && options.SettleMaxMs > 0) { globals.Settle = await PageSettle.AttachAsync(context); globals.SettleMaxMs = options.SettleMaxMs; }
            globals.ActionPauseMs = Math.Max(0, options.SlowMoMs); globals.RetryActions = Math.Max(0, options.RetryActions); globals.RetryActionWaitMs = Math.Max(0, options.RetryActionWaitMs);
            if (recording is not null) { recording.StepStarted(); globals.PictureHook = i => recording.BeforeAsync(i, traced, globals, scriptOptions, page); }
            try
            {
                var value = stepping is not null ? await stepping.RunAsync(scriptCode, scriptOptions, globals, timeout.Token) : await WithinLimitAsync(CSharpScript.EvaluateAsync<object?>(scriptCode, scriptOptions, globals, typeof(BrowserGlobals), timeout.Token), globals, timeout.Token);
                if (stepping is { Verdict: "failed" }) throw new InvalidOperationException("The step was marked as failed in the step-through panel (Close · failed).");
                result.Outputs["result"] = value;
                if (!string.IsNullOrWhiteSpace(options.SaveLogin))
                {
                    var saveAs = BrowserLogins.NameFor(options.SaveLogin, runtimeForNames);
                    BrowserLogins.Save(saveAs, await context.StorageStateAsync());
                    result.Outputs["loginSaved"] = saveAs;
                }
                result.Checks.AddRange(globals.Checks);
                foreach (var captured in globals.Captured) result.Outputs[captured.Key] = captured.Value;
                if (options.MeasureSpeed.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase))
                    try { foreach (var (key, number) in await globals.PageSpeed("speed")) result.Outputs[key] = number; } catch (PlaywrightException) { }
                if (!options.Accessibility.Trim().Equals("no", StringComparison.OrdinalIgnoreCase) && options.Accessibility.Trim().Length > 0)
                {
                    var before = globals.Checks.Count;
                    await globals.CheckAccessibility("page", options.Accessibility.Trim());
                    result.Checks.AddRange(globals.Checks.Skip(before));
                    result.Outputs["accessibilityProblems"] = globals.Captured["page.accessibilityProblems"];
                }
                if (pageErrors?.Check(options.PageErrors) is { } pageCheck) { result.Checks.Add(pageCheck); result.Outputs["pageErrors"] = pageErrors.Found.ToList(); }
                if (globals.Healed.Count > 0)
                {
                    result.Outputs["healed"] = globals.Healed.Select(h => $"{h.From} → {h.To}").ToList();
                    var note = string.IsNullOrWhiteSpace(options.Source) && string.IsNullOrWhiteSpace(options.Inline) ? BrowserHealing.Write(request.TemplatePath, globals.Healed, options.Heal) : null;
                    result.Checks.Add(new StepCheck($"Locator healed ({globals.Healed.Count})", true, string.Empty, string.Join(" | ", globals.Healed.Select(h => $"{h.From} → {h.To}")) + (note is null ? string.Empty : " " + note), note ?? string.Empty));   // a passed row keeps only its actual value, so the note goes there
                }
                if (options.SettleSeconds > 0) { try { await page.WaitForLoadStateAsync(LoadState.NetworkIdle, new() { Timeout = options.SettleSeconds * 1000 }); } catch (Exception ex) when (ex is TimeoutException or PlaywrightException) { } }
                var pageText = string.Empty;
                pageText = await PageTextAsync(page);
                if (pageText.Length > 20000) pageText = pageText[..20000];
                result.Outputs["text"] = pageText;
                // an assertion on the response checks what the script returned, else what the page shows
                result.ResponseText = value is null ? pageText : JsonSerializer.Serialize(value);
                // values the script reported (recorded asserts that a response column judges) are paths of the response: Step.Total reads the value reported as "Total"
                if (globals.Captured.Count > 0)
                {
                    var body = new System.Text.Json.Nodes.JsonObject();
                    try { if (value is not null && System.Text.Json.Nodes.JsonNode.Parse(result.ResponseText) is System.Text.Json.Nodes.JsonObject own) foreach (var property in own.ToList()) { own.Remove(property.Key); body[property.Key] = property.Value; } else if (value is not null) body["result"] = System.Text.Json.Nodes.JsonNode.Parse(result.ResponseText); else body["text"] = pageText; }
                    catch (JsonException) { body["result"] = result.ResponseText; }
                    foreach (var captured in globals.Captured) body[captured.Key] = captured.Value is null ? null : JsonSerializer.SerializeToNode(captured.Value);
                    result.ResponseText = body.ToJsonString();
                }
                result.Outputs["url"] = page.Url;
                result.Outputs["title"] = await page.TitleAsync();
                result.Succeeded = true;
                if (tracing)
                {
                    tracing = false;
                    var closing = !borrowed && !(options.ShareBrowser.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase) && stepping is not { BrowserClosed: true });
                    if (await BrowserTrace.StopAsync(context, options.Trace, false, closing, request.WorkspaceRoot, result.StepName) is { } trace) result.Outputs["trace"] = trace;
                }
                if (recording is not null) { await recording.EndAsync(page, false, string.Empty, globals, scriptOptions, traced.Count + 1); recording.StepEnded(true); }
                if (traced.Count > 0) result.Actions = ActionTrace.Build(traced, globals.Marks, true, string.Empty);
                else if (stepping is { Items.Count: > 0 }) result.Actions = stepping.ToActions();   // a visible or stepped run: its own list, action by action
                if (options.Screenshot.Equals("always", StringComparison.OrdinalIgnoreCase)) result.Outputs["screenshot"] = await TakeScreenshotAsync(page, request, result.StepName);
                if (borrowed && shared is not null) shared.Page = page;   // the page the step ended on (it may have opened another) is the one the next step starts on
                if (!borrowed && options.ShareBrowser.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase) && stepping is not { BrowserClosed: true })
                {
                    await BrowserSessions.OpenAsync(request.Context, request.Step.StepName, new SharedBrowser(playwright, browser, context, page, options.ShareMinutes) { Visible = visible, Tabs = tabs });
                    keepOpen = true;
                    result.Outputs["sharedBrowser"] = request.Step.StepName;
                }
                if (borrowed && (options.CloseSharedBrowser.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase) || stepping is { BrowserClosed: true })) await BrowserSessions.CloseAsync(request.Context, options.UseBrowserOf);
                else if (borrowed && shared is not null && options.ShareBrowser.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase))
                {
                    // a step that works in a shared browser and shares it as well: the next step can name this step, it gets the same browser (a chain)
                    BrowserSessions.Alias(request.Context, request.Step.StepName, shared);
                    result.Outputs["sharedBrowser"] = request.Step.StepName;
                }
            }
            catch (Exception ex)
            {
                result.Checks.AddRange(globals.Checks);
                foreach (var captured in globals.Captured) result.Outputs[captured.Key] = captured.Value;
                if (pageErrors?.Check(options.PageErrors) is { } pageCheck) { result.Checks.Add(pageCheck); result.Outputs["pageErrors"] = pageErrors.Found.ToList(); }
                string? traceFile = null;
                if (tracing && !request.Stopped)
                {
                    tracing = false;
                    try { traceFile = await BrowserTrace.StopAsync(context, options.Trace, true, !borrowed, request.WorkspaceRoot, result.StepName); } catch (Exception) { }
                    if (traceFile is not null) result.Outputs["trace"] = traceFile;
                }
                string? snapshotFolder = null;
                // the window the failed action worked in (a site that opens another window): the screenshot is of that one, the main page's is kept as a second file
                var failedPage = page;
                try { var tab = ActionTrace.LastActionTab(traced, globals.Marks); if (tab > 0) { var other = globals.Tab(tab); if (!other.IsClosed) failedPage = other; } } catch (Exception) { }
                if (diagnostics is not null && (stepping is null || stepping.Passive) && !request.Stopped)
                    try { snapshotFolder = await diagnostics.CaptureAsync(context, failedPage, request.WorkspaceRoot, result.StepName, "the step failed", null, null, null, ex.ToString()); result.Outputs["diagnostics"] = snapshotFolder; } catch (Exception) { }
                var stoppedByUser = request.Stopped;
                if (!stoppedByUser && !options.Screenshot.Equals("never", StringComparison.OrdinalIgnoreCase))
                {
                    // a red border round the element the failed action worked on (when the action names one and it is on the page)
                    var failedAction = result.Actions.FirstOrDefault(a => a.Status == "failed") ?? traced.FirstOrDefault(a => a.Number - 1 == globals.Marks.Snapshot().LastOrDefault().Index);
                    var marked = failedAction is not null && !request.Stopped && await FailedElement.MarkAsync(failedAction.Code, globals, scriptOptions, CancellationToken.None);
                    result.Outputs["screenshot"] = await TakeScreenshotAsync(failedPage, request, result.StepName);
                    if (marked) result.Outputs["elementMarked"] = true;
                    if (!ReferenceEquals(failedPage, page) && !page.IsClosed) result.Outputs["screenshotMainPage"] = await TakeScreenshotAsync(page, request, result.StepName + "-main");
                }
                if (recording is not null && !request.Stopped)
                {
                    var failedCode = traced.FirstOrDefault(a => a.Number - 1 == globals.Marks.Snapshot().LastOrDefault().Index);
                    await recording.EndAsync(failedPage, true, failedCode?.Code ?? string.Empty, globals, scriptOptions, failedCode?.Number ?? traced.Count + 1);
                    recording.StepEnded(false, ex.Message.Length > 300 ? ex.Message[..300] : ex.Message);
                }
                var failedError = BrowserInstaller.Explain(ex.Message);
                if (traced.Count > 0 && ex is not CompilationErrorException) result.Actions = ActionTrace.Build(traced, globals.Marks, false, failedError);
                else if (stepping is { Items.Count: > 0 }) result.Actions = stepping.ToActions();
                var actionLabel = globals.CurrentAction.Length > 0 && ex is not CompilationErrorException ? $"Action \"{globals.CurrentAction}\": " : ex is CompilationErrorException ? string.Empty : ActionTrace.FailedLabel(result.Actions);
                result.ErrorMessage = actionLabel + BrowserInstaller.Explain(ex is CompilationErrorException ? ex.Message : ex.Message) + (result.Outputs.TryGetValue("screenshot", out var shot) && shot is string path && path.Length > 0 ? $" (screenshot{(result.Outputs.ContainsKey("screenshotMainPage") ? " of the window that failed" : string.Empty)}: {path})" : string.Empty) + (result.Outputs.TryGetValue("screenshotMainPage", out var mainShot) && mainShot is string mainPath && mainPath.Length > 0 ? $" (main page: {mainPath})" : string.Empty) + (snapshotFolder is { Length: > 0 } ? $" (diagnostic snapshot: {snapshotFolder})" : string.Empty) + (traceFile is not null ? $" (trace: {traceFile})" : string.Empty);
                if (!stoppedByUser && ex is OperationCanceledException && timeout.IsCancellationRequested)
                    result.ErrorMessage = $"{actionLabel}The step took longer than its time limit (Timeout) and was ended." + (result.Outputs.TryGetValue("screenshot", out var late) && late is string { Length: > 0 } picture ? $" (screenshot: {picture})" : string.Empty);
                if (stoppedByUser) result.ErrorMessage = "Stopped by the user" + (globals.CurrentAction.Length > 0 ? $" during action \"{globals.CurrentAction}\"." : ".");
            }
            }
            finally
            {
                // the marks of this step's checks stay on the page until the step ends; a browser that goes on to the next step gets a clean page
                if (popupNote is { } popup) result.Outputs["popupWindow"] = popup;
                if (globalsForNotes?.RetryNotes is { Count: > 0 } retried) lock (retried) result.Outputs["actionRetries"] = string.Join(" ", retried);
                if (globalsForNotes?.SettleNotes is { Count: > 0 } unsettled) lock (unsettled) result.Outputs["notSettled"] = string.Join(" ", unsettled.Take(20));
                var stopping = request.Stopped;
                // a red rectangle drawn by the last action would be gone with the window before anybody has seen it
                if (globalsForNotes is { Visual: true, MissingShownAt: { } drawn } && !stopping && !borrowed && !keepOpen && 3000 - (Environment.TickCount64 - drawn) is > 0 and var left)
                    try { await Task.Delay((int)left, request.StopToken ?? request.CancellationToken); } catch (OperationCanceledException) { }
                if ((borrowed || keepOpen) && page is not null && !stopping) await PageNotes.ClearAsync(page);
                // what this step started is closed, unless it is shared with the later steps; a borrowed browser belongs to the step that started it
                if (!borrowed && !keepOpen)
                {
                    // when the run is stopped nobody waits for a polite goodbye: each close gets a few seconds at most
                    var limit = stopping ? TimeSpan.FromSeconds(3) : Timeout.InfiniteTimeSpan;
                    try { if (context is not null) await context.DisposeAsync().AsTask().WaitAsync(limit); } catch (Exception ex) when (ex is PlaywrightException or ObjectDisposedException or TimeoutException) { }
                    if (lite) { if (browser is not null) LiteBrowsers.Release(browser); }   // the process stays for the other rows
                    else
                    {
                        try { if (browser is not null) await browser.CloseAsync().WaitAsync(limit); } catch (Exception ex) when (ex is PlaywrightException or ObjectDisposedException or TimeoutException) { }
                        playwright?.Dispose();
                    }
                    if (harPath is not null && File.Exists(harPath))
                    {
                        if (options.Capture is { } capture)
                        {
                            // the hybrid load: what was sent, and when each action began (the marks are stopwatch times, the HAR has clock times)
                            try
                            {
                                capture.Har = File.ReadAllText(harPath);
                            }
                            catch (IOException) { }
                        }
                        if (!string.IsNullOrWhiteSpace(options.SaveAsWebFlow))
                        try { result.Outputs["webflow"] = BrowserToWebFlow.Save(harPath, request.WorkspaceRoot, options.SaveAsWebFlow.Trim(), uploads); }
                        catch (Exception ex) { result.Outputs["webflowError"] = ex.Message; }
                        finally { try { File.Delete(harPath); } catch (IOException) { } }
                    }
                }
            }
        }
        catch (Exception ex) { result.ErrorMessage = BrowserInstaller.Explain(ex.Message); }
        result.DurationMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return result;
    }

    /// <summary>
    /// The text the page shows, for the step's response: the body's text, and on a frameset page (which has no body) the text of its frames. Never waits for an
    /// element and never fails the step: a page that is gone, busy or slow gives what could be read within a few seconds.
    /// </summary>
    internal static async Task<string> PageTextAsync(IPage page)
    {
        const string read = "() => document.body && document.body.tagName !== 'FRAMESET' ? document.body.innerText : ''";
        var text = new System.Text.StringBuilder();
        try
        {
            text.Append(await page.EvaluateAsync<string>(read).WaitAsync(TimeSpan.FromSeconds(5)));
            if (text.Length == 0)
                foreach (var frame in page.Frames.Where(f => f != page.MainFrame))
                {
                    try { var part = await frame.EvaluateAsync<string>(read).WaitAsync(TimeSpan.FromSeconds(3)); if (!string.IsNullOrWhiteSpace(part)) text.AppendLine(part); }
                    catch (Exception ex) when (ex is PlaywrightException or TimeoutException) { }
                    if (text.Length > 20000) break;
                }
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException) { }
        return text.ToString();
    }

    /// <summary>How long the action that is running may go on after the step's time limit, so its own error (which names the element it waited for) is the one that is shown.</summary>
    private static readonly TimeSpan LimitGrace = TimeSpan.FromSeconds(5);

    /// <summary>Waits for the script, but not past the step's time limit: a Playwright action does not see that limit. The page is still open afterwards (for the screenshot) and the script does no further action.</summary>
    private static async Task<object?> WithinLimitAsync(Task<object?> script, BrowserGlobals globals, CancellationToken limit)
    {
        using var end = new CancellationTokenSource();
        using var watch = limit.Register(() => end.CancelAfter(LimitGrace));
        try { return await script.WaitAsync(end.Token); }
        catch (OperationCanceledException) when (!script.IsCompleted)
        {
            globals.Abandoned = true;
            _ = script.ContinueWith(t => t.Exception, TaskScheduler.Default);   // it ends with an error when the browser closes: seen, so not reported again
            throw;
        }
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
    private static bool Yes(string? value) => (value ?? string.Empty).Trim().Equals("yes", StringComparison.OrdinalIgnoreCase);
}
