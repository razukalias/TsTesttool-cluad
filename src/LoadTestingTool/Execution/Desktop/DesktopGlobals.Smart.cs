using System.Diagnostics;
using System.Text.RegularExpressions;
using LoadTestingTool.Domain;

namespace LoadTestingTool.Execution.Desktop;

/// <summary>
/// The smarter part of the Desktop script: several ways to find a control and finding it by its label, named screens, waits that know when the program is ready,
/// rules for dialogs (and crashes), menus, trees, tabs and keys, grids, a clean start, checks of what the program did outside its window, timings and resources.
/// </summary>
public sealed partial class DesktopGlobals
{
    // ------------------------------------------------------------------ finding
    /// <summary>Where Screens.json is (the workbook folder); the step sets it.</summary>
    public string ScreensFolder { get; set; } = ".";
    private DesktopScreens? _screens;
    internal DesktopScreens Screens => _screens ??= DesktopScreens.Load(ScreensFolder);

    /// <summary>Controls that were found by a later way than the first ("id=a" did not fit, "label=User" did): the step lists them so the selector can be updated.</summary>
    public List<string> FallbacksUsed { get; } = [];

    private DesktopLocator Locator(string selector) => DesktopLocator.Parse(_repaired.TryGetValue(selector.Trim(), out var again) ? again : selector, Screens);

    // ------------------------------------------------------------------ repair
    /// <summary>yes: when no way of a selector finds the control, the control that looks most like it is taken (see <see cref="DesktopRepairs"/>) and the step says so.</summary>
    public bool RepairSimilar { get; set; }
    /// <summary>How long a selector is waited for before a similar control is looked for (a control that is only slow to appear must not be mistaken for a missing one).</summary>
    internal int RepairAfterMs { get; set; } = 2500;
    /// <summary>The selectors of the script that should be written differently: what stands in the script and what it should say ("id=a" → "id=b || id=a"). Quoted, as they stand in the script.</summary>
    public List<(string From, string To)> Healed { get; } = [];
    /// <summary>What was healed, in words (also for selectors that live in Screens.json and cannot be changed in the script).</summary>
    internal List<string> HealedNotes { get; } = [];
    /// <summary>The controls of Screens.json (<c>@Login.User</c>) whose saved ways should be these: screen, control, new ways.</summary>
    internal List<(string Screen, string Control, string Ways)> HealedScreens { get; } = [];
    private readonly Dictionary<string, string> _repaired = new(StringComparer.Ordinal);

    private void Heal(DesktopLocator locator, string newText, string why)
    {
        lock (HealedNotes)
        {
            var note = $"{locator.Text} → {newText} ({why})";
            if (HealedNotes.Contains(note)) return;
            HealedNotes.Add(note);
            if (Regex.Match(locator.Text, @"^@([\w ]+)\.([\w ]+)$") is { Success: true } screen) HealedScreens.Add((screen.Groups[1].Value.Trim(), screen.Groups[2].Value.Trim(), newText));
            else if (!locator.Text.Contains('@')) Healed.Add(("\"" + locator.Text + "\"", "\"" + newText + "\""));
        }
    }

    /// <summary>The control that looks most like the one meant, when no way finds it (one try, no waiting). The selector is then written as the new one for the rest of the run.</summary>
    private DesktopElement? TryRepair(DesktopLocator locator)
    {
        if (_window is null) return null;
        IReadOnlyList<DesktopElement> all;
        try { all = _window.FindAll(DesktopSelector.Parse("name~=")); } catch (Exception) { return null; }
        if (DesktopRepairs.Best(all, locator) is not { } fix) return null;
        var text = string.Join(" || ", new[] { fix.Selector }.Concat(locator.Ways.Select(w => w.Text)).Distinct().Take(3));
        _repaired[locator.Text] = text;
        Heal(locator, text, $"repaired: {fix.Why}, {fix.Score:P0} alike");
        return fix.Element;
    }

    private string Closest(DesktopLocator locator)
    {
        try
        {
            if (_window is null) return string.Empty;
            var close = DesktopRepairs.Closest(_window.FindAll(DesktopSelector.Parse("name~=")), locator).Take(3).ToList();
            return close.Count == 0 ? string.Empty : " Closest: " + string.Join(", ", close.Select(c => $"{c.Element.ControlType} '{c.Element.Name}'{(c.Element.AutomationId.Length > 0 ? $" id={c.Element.AutomationId}" : string.Empty)} ({c.Score:P0} alike)")) + ".";
        }
        catch (Exception) { return string.Empty; }
    }

    /// <summary>The control the locator names now, by its first way that finds one; null when none does (or there is no window yet and it needs one).</summary>
    private DesktopElement? Locate(DesktopLocator locator, bool quiet = false)
    {
        ThrowIfDialogFailed();
        for (var i = 0; i < locator.Ways.Count; i++)
        {
            var way = locator.Ways[i];
            DesktopElement? found;
            if (way.OnScreen) found = quiet ? null : FindOnScreen(way);
            else if (way.Sap is { } sapId) found = Sap().Find(sapId);
            else
            {
                if (_window is null) throw new InvalidOperationException("No window yet: call Window(\"title\") first.");
                if (way.Label is { } label)
                {
                    var all = _window.FindAll(DesktopSelector.Parse("name~="));
                    var candidates = way with { Label = null };
                    found = DesktopLabels.Find(all, label, way.ControlType);
                    if (found is not null && (way.AutomationId ?? way.Name ?? way.NameContains ?? way.ClassName) is not null && !candidates.Matches(found.AutomationId, found.Name, found.ClassName, found.ControlType)) found = null;
                }
                else if (way.Anchor is not null) found = Pick(way, DesktopAnchors.Find(_window.FindAll(DesktopSelector.Parse("name~=")), way));
                else found = Pick(way, _window.FindAll(way));
            }
            if (found is null) continue;
            if (i > 0 && !quiet)
            {
                var note = $"{locator.First} did not find the control; {way} did";
                lock (FallbacksUsed) if (!FallbacksUsed.Contains(note)) FallbacksUsed.Add(note);
                Heal(locator, string.Join(" || ", new[] { way.Text }.Concat(locator.Ways.Select(w => w.Text)).Distinct().Take(3)), $"{way.Text} found it, {locator.First} did not");
            }
            return found;
        }
        return null;
    }

    /// <summary>ocr= or image=: looks at the screen once (the caller waits and looks again).</summary>
    private DesktopElement? FindOnScreen(DesktopSelector way)
    {
        var shot = driver.CaptureScreen();
        if (shot is null) return null;
        var screen = PngImage.Decode(shot);
        if (way.Image is { } image)
        {
            var path = ResolvePicture(image);
            if (!File.Exists(path)) throw new FileNotFoundException($"The picture {image} is not in {BaselineFolder}.");
            var m = DesktopImages.Find(screen, PngImage.Decode(File.ReadAllBytes(path)));
            return m is { Score: >= 0.95 } ? new DesktopScreenSpot(driver, m.X, m.Y, m.Width, m.Height, Path.GetFileNameWithoutExtension(image)) : null;
        }
        var result = DesktopOcr.Read(screen.Encode(), "eng");
        return DesktopOcr.FindPhrase(result.Words, way.ScreenText!) is { } t ? new DesktopScreenSpot(driver, t.X, t.Y, t.Width, t.Height, way.ScreenText!) : null;
    }

    /// <summary>What kind of program the current window belongs to, and what works with it.</summary>
    public DesktopAppInfo AppType()
    {
        if (_window is null) throw new InvalidOperationException("No window yet: call Window(\"title\") first.");
        var count = -1;
        try { count = _window.FindAll(DesktopSelector.Parse("name~=")).Count; } catch (Exception) { }
        return DesktopAppInfo.Detect(_window.ClassName, _window.FrameworkId, _window.ProcessId > 0 ? driver.Modules(_window.ProcessId) : [], count, _window.FrameworkId == "JavaAccessBridge");
    }

    // ------------------------------------------------------------------ SAP GUI
    private SapGui? _sap;
    /// <summary>Set by a test: how SAP GUI is reached.</summary>
    internal Func<SapGui>? SapFactory { get; set; }

    private SapGui Sap() => _sap ??= SapFactory?.Invoke() ?? (OperatingSystem.IsWindows() ? SapGui.Attach() : throw new PlatformNotSupportedException("SAP GUI for Windows runs on Windows."));

    /// <summary>Works with SAP GUI: the running SAP GUI (first connection, first session), or the system <paramref name="system"/> (its name in SAP Logon), opened when needed.
    /// Controls are then found by their SAP id: <c>sap=wnd[0]/usr/ctxtVBAK-AUART</c>.</summary>
    public Task SapConnect(string? system = null, int connection = 0, int session = 0)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("SAP GUI for Windows runs on Windows.");
        _sap = SapGui.Attach(system, connection, session);
        StartDialogWatch();
        return Task.CompletedTask;
    }

    /// <summary>Starts a SAP transaction: <c>SapTransaction("VA01")</c>.</summary>
    public Task SapTransaction(string code) { ThrowIfDialogFailed(); Sap().Transaction(code); return Task.CompletedTask; }

    /// <summary>Presses a SAP key by its number (0 Enter, 3 Back, 11 Save …) as SAP's own recordings write it.</summary>
    public Task SapKey(int key, int window = 0) { ThrowIfDialogFailed(); Sap().SendVKey(key, window); return Task.CompletedTask; }

    /// <summary>The SAP status bar text ("Order 4711 has been saved").</summary>
    public string SapStatus() => Sap().Status().Text;

    /// <summary>Check: the SAP status bar contains the text, and (when given) is of this kind: S success, E error, W warning. The number in it is kept as <c>sap_number</c>.</summary>
    public async Task ExpectSapStatus(string contains, string? type = null)
        => await Check($"SAP status '{contains}'{(type is null ? string.Empty : $" ({type})")}", () =>
        {
            var (text, kind) = Sap().Status();
            if (Regex.Match(text, @"\b\d{4,}\b") is { Success: true } number) Captured["sap_number"] = number.Value;
            var ok = text.Contains(contains, StringComparison.OrdinalIgnoreCase) && (type is null || kind.Equals(type, StringComparison.OrdinalIgnoreCase));
            return ok ? Task.CompletedTask : throw new CheckFailed($"'{contains}'{(type is null ? string.Empty : $" ({type})")}", $"'{text}' ({(kind.Length == 0 ? "no message" : kind)})");
        });

    // ------------------------------------------------------------------ waits
    /// <summary>Waits until the program is idle: it answers Windows and used (almost) no processor for <paramref name="quietMs"/>.</summary>
    public async Task WaitIdle(int quietMs = 500)
    {
        var process = ProgramProcess() ?? throw new InvalidOperationException("WaitIdle needs a program: Launch or Window first.");
        var quietSince = Stopwatch.StartNew();
        var last = Cpu(process);
        await WaitAsync(() =>
        {
            ThrowIfDialogFailed();
            try { process.Refresh(); } catch (Exception) { return new object(); }
            if (process.HasExited) return new object();
            var now = Cpu(process);
            var busy = (now - last).TotalMilliseconds > PollMs * 0.1 || (OperatingSystem.IsWindows() && !SafeResponding(process));
            last = now;
            if (busy) quietSince.Restart();
            return quietSince.ElapsedMilliseconds >= quietMs ? new object() : null;
        }, $"the program to be idle for {quietMs} ms", () => "It kept working (or did not answer Windows).");
    }

    private static TimeSpan Cpu(Process p) { try { return p.TotalProcessorTime; } catch (Exception) { return TimeSpan.Zero; } }
    private static bool SafeResponding(Process p) { try { return p.Responding; } catch (Exception) { return true; } }

    /// <summary>Waits until a progress bar is full (or gone).</summary>
    public async Task WaitProgress(string selector)
    {
        var locator = Locator(selector);
        await WaitAsync(() => Locate(locator, quiet: true) is not { } e ? new object() : e.Range is { } r && r.Value >= r.Maximum ? new object() : null,
            $"the progress {locator} to finish", () => Locate(locator, quiet: true)?.Range is { } r ? $"It is at {r.Value} of {r.Maximum}." : string.Empty);
    }

    /// <summary>Waits until the control's text is no longer what it is now (a result that is being calculated, a status that changes).</summary>
    public async Task<string> WaitChange(string selector)
    {
        var locator = Locator(selector);
        var before = (await Find(selector)).Text;
        var after = await WaitAsync(() => Locate(locator) is { } e && e.Text != before ? e.Text : null, $"the text of {locator} to change from '{before}'", () => string.Empty);
        return after;
    }

    /// <summary>Waits until the control is enabled (a button that becomes ready).</summary>
    public async Task WaitEnabled(string selector) => await Enabled(selector);

    /// <summary>Waits until no window with this title (or containing it) is open any more.</summary>
    public async Task WaitWindowGone(string title)
        => await WaitAsync(() => driver.Windows().Any(w => w.Title.Contains(title, StringComparison.OrdinalIgnoreCase)) ? null : new object(), $"the window '{title}' to close", () => string.Empty);

    // ------------------------------------------------------------------ dialog rules
    private readonly List<(Regex Match, string? Button)> _dialogRules = [];
    private string? _dialogFailure;
    private Task? _dialogWatch;
    private readonly HashSet<string> _handled = [];
    private DateTime _startedAt = DateTime.Now;

    /// <summary>Whenever a window whose title or text matches appears (from now on), press this button: <c>OnDialog("Are you sure", "Yes")</c>. The text is a part of the title or a regular expression in /…/.</summary>
    public void OnDialog(string titleOrText, string button) { lock (_dialogRules) _dialogRules.Add((Pattern(titleOrText), button)); StartDialogWatch(); }

    /// <summary>A window whose title or text matches fails the step with what it says (and a picture of it): <c>FailOnDialog("Error")</c>.</summary>
    public void FailOnDialog(string titleOrText) { lock (_dialogRules) _dialogRules.Add((Pattern(titleOrText), null)); StartDialogWatch(); }

    /// <summary>Rules from the step's settings, one per line: <c>Are you sure =&gt; Yes</c>, <c>Error =&gt; fail</c>.</summary>
    internal void AddDialogRules(string? text)
    {
        foreach (var line in (text ?? string.Empty).Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("//")))
        {
            var parts = line.Split("=>", 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || parts[0].Length == 0) throw new ArgumentException($"A dialog rule looks like 'Are you sure => Yes' or 'Error => fail', not '{line}'.");
            if (parts[1].Equals("fail", StringComparison.OrdinalIgnoreCase)) FailOnDialog(parts[0]); else OnDialog(parts[0], parts[1]);
        }
    }

    private static Regex Pattern(string text) => text.Length > 2 && text.StartsWith('/') && text.EndsWith('/') ? new Regex(text[1..^1], RegexOptions.IgnoreCase) : new Regex(Regex.Escape(text), RegexOptions.IgnoreCase);

    private static readonly Regex Crash = new(@"has stopped working|stopped working|is not responding|Program Error|Unhandled exception|funktioniert nicht mehr|har slutat fungera|svarar inte", RegexOptions.IgnoreCase);

    internal void StartDialogWatch()
    {
        if (_dialogWatch is not null) return;
        _startedAt = DateTime.Now;
        _dialogWatch = Task.Run(async () =>
        {
            while (!Cancel.IsCancellationRequested && _dialogFailure is null)
            {
                try { CheckDialogs(); } catch (Exception) { }
                try { await Task.Delay(300, Cancel); } catch (OperationCanceledException) { return; }
            }
        });
    }

    /// <summary>Looks at the open windows once: a crash box, or a window a rule names.</summary>
    internal void CheckDialogs()
    {
        List<(Regex Match, string? Button)> rules; lock (_dialogRules) rules = [.. _dialogRules];
        foreach (var window in driver.Windows())
        {
            string title; try { title = window.Title; } catch (Exception) { continue; }
            if (ReferenceEquals(window, _window) && rules.Count == 0) continue;
            var key = $"{title}|{window.ProcessId}|{window.Bounds}";
            if (_handled.Contains(key)) continue;
            string? processName = null;
            try { if (window.ProcessId > 0) processName = Process.GetProcessById(window.ProcessId).ProcessName; } catch (Exception) { }
            var text = WindowText(window);
            if (Crash.IsMatch(title) || Crash.IsMatch(text) || string.Equals(processName, "WerFault", StringComparison.OrdinalIgnoreCase))
            {
                if (!ConcernsProgram(title, text, processName)) continue;
                _handled.Add(key);
                Fail($"The program crashed: \"{title}\" — {text}", window);
                return;
            }
            foreach (var (match, button) in rules)
            {
                if (!match.IsMatch(title) && !match.IsMatch(text)) continue;
                _handled.Add(key);
                if (button is null) { Fail($"The window \"{title}\" appeared: {text}", window); return; }
                var press = window.FindAll(DesktopSelector.Parse($"type=Button; name={button}")).FirstOrDefault() ?? window.FindAll(DesktopSelector.Parse($"name={button}")).FirstOrDefault()
                    ?? window.FindAll(DesktopSelector.Parse("type=Button")).FirstOrDefault(b => DesktopLabels.Clean(b.Name).Equals(button, StringComparison.OrdinalIgnoreCase));
                if (press is null) { Fail($"The window \"{title}\" appeared but has no button '{button}' (rule \"{match} => {button}\").", window); return; }
                press.Click();
                lock (DialogsHandled) DialogsHandled.Add($"\"{title}\" → {button}");
                break;
            }
        }
    }

    /// <summary>The dialogs the rules answered ("Are you sure?" → Yes); the step lists them.</summary>
    public List<string> DialogsHandled { get; } = [];

    private bool ConcernsProgram(string title, string text, string? processName)
    {
        var names = StartedNames();
        if (_window is not null) names.Add(_window.Title);
        return names.Count == 0 || names.Any(n => n.Length > 0 && (title.Contains(n, StringComparison.OrdinalIgnoreCase) || text.Contains(n, StringComparison.OrdinalIgnoreCase))) || string.Equals(processName, "WerFault", StringComparison.OrdinalIgnoreCase);
    }

    private List<string> StartedNames()
    {
        var list = new List<string>();
        foreach (var p in _started) try { if (!p.HasExited) list.Add(Process.GetProcessById(p.Id).ProcessName); } catch (Exception) { }
        return list;
    }

    private static string WindowText(DesktopWindow window)
    {
        try { return string.Join(" ", window.FindAll(DesktopSelector.Parse("type=Text")).Select(t => t.Name).Where(n => n.Length > 0).Take(8)); }
        catch (Exception) { return string.Empty; }
    }

    private void Fail(string message, DesktopWindow window)
    {
        try { var png = window.Capture(); if (png is not null) { Directory.CreateDirectory(Path.Combine(ScreensFolder, "Screenshots")); var file = Path.Combine(ScreensFolder, "Screenshots", $"dialog-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png"); File.WriteAllBytes(file, png); Captured["dialogScreenshot"] = file; } } catch (Exception) { }
        var program = ProgramProcess();
        if (program is not null && Crash.IsMatch(message))
        {
            try { var errors = driver.RecentErrors(program.ProcessName, _startedAt.AddMinutes(-1)); if (errors.Count > 0) message += " | Windows event log: " + string.Join(" | ", errors.Take(2)); } catch (Exception) { }
        }
        _dialogFailure = message;
    }

    private void ThrowIfDialogFailed() { if (_dialogFailure is { } why) throw new DesktopDialogException(why); }
    internal string? DialogFailure => _dialogFailure;

    // ------------------------------------------------------------------ menus, trees, tabs, keys
    /// <summary>Opens a menu path and clicks the last item: <c>Menu("File &gt; Save as")</c>. Sub-menus that open as their own windows are searched too.</summary>
    public async Task Menu(string path)
    {
        var parts = Path_(path);
        for (var i = 0; i < parts.Count; i++)
        {
            var name = parts[i];
            var item = await WaitAsync(() => AllProgramControls($"type=MenuItem; name={name}").FirstOrDefault() ?? AllProgramControls("type=MenuItem").FirstOrDefault(m => DesktopLabels.Clean(m.Name).Equals(name, StringComparison.OrdinalIgnoreCase)),
                $"the menu item '{name}'", () => "Menu items: " + string.Join(", ", AllProgramControls("type=MenuItem").Select(m => m.Name).Distinct().Take(20)));
            if (i < parts.Count - 1) { try { item.Expand(); } catch (NotSupportedException) { item.Click(); } }
            else item.Click();
        }
    }

    /// <summary>Opens a tree path and selects the last item: <c>TreeItem("Customers &gt; 2024 &gt; Anna")</c>; <paramref name="tree"/> names the tree when the window has several.</summary>
    public async Task TreeItem(string path, string? tree = null)
    {
        DesktopElement scope = tree is null ? (_window ?? throw new InvalidOperationException("No window yet: call Window(\"title\") first.")) : await Find(tree);
        var parts = Path_(path);
        for (var i = 0; i < parts.Count; i++)
        {
            var name = parts[i];
            var current = scope;
            var item = await WaitAsync(() => current.FindAll(DesktopSelector.Parse($"type=TreeItem; name={name}")).FirstOrDefault(), $"the tree item '{name}'", () => "Items: " + string.Join(", ", current.FindAll(DesktopSelector.Parse("type=TreeItem")).Select(t => t.Name).Take(20)));
            if (i < parts.Count - 1) { try { if (item.Expanded != true) item.Expand(); } catch (NotSupportedException) { item.DoubleClick(); } scope = item; }
            else item.SelectSelf();
        }
    }

    /// <summary>Selects a tab by its name: <c>Tab("Settings")</c>.</summary>
    public async Task Tab(string name)
    {
        var tab = await WaitAsync(() => FindAllInWindow($"type=TabItem; name={name}").FirstOrDefault() ?? FindAllInWindow("type=TabItem").FirstOrDefault(t => DesktopLabels.Clean(t.Name).Equals(name, StringComparison.OrdinalIgnoreCase)),
            $"the tab '{name}'", () => "Tabs: " + string.Join(", ", FindAllInWindow("type=TabItem").Select(t => t.Name)));
        tab.SelectSelf();
    }

    /// <summary>Presses keys in the program: <c>Keys("Ctrl+S")</c>, <c>Keys("Alt+F4")</c>, <c>Keys("F5")</c>, <c>Keys("Enter")</c>.</summary>
    public Task Keys(string keys)
    {
        ThrowIfDialogFailed();
        if (_sap is not null && (_window is null || _window.ClassName.StartsWith("SAP_FRONTEND", StringComparison.Ordinal))) { _sap.SendVKey(SapGui.VKey(keys)); return Task.CompletedTask; }   // SAP takes its own keys
        try { _window?.BringToFront(); } catch (Exception) { }
        driver.SendKeys(keys);
        return Task.CompletedTask;
    }

    private static List<string> Path_(string path) => path.Split('>', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() is { Count: > 0 } list ? list : throw new ArgumentException("A path looks like 'File > Save as'.");

    private IReadOnlyList<DesktopElement> FindAllInWindow(string selector)
        => (_window ?? throw new InvalidOperationException("No window yet: call Window(\"title\") first.")).FindAll(DesktopSelector.Parse(selector));

    /// <summary>The controls of every window of the program (menus and pop-ups are windows of their own).</summary>
    private List<DesktopElement> AllProgramControls(string selector)
    {
        var parsed = DesktopSelector.Parse(selector);
        var pid = _window?.ProcessId ?? 0;
        var list = new List<DesktopElement>();
        if (_window is not null) list.AddRange(_window.FindAll(parsed));
        foreach (var w in driver.Windows().Where(w => !ReferenceEquals(w, _window) && (pid == 0 || w.ProcessId == pid || w.ClassName == "#32768")))
            try { list.AddRange(w.FindAll(parsed)); if (parsed.Matches(w.AutomationId, w.Name, w.ClassName, w.ControlType)) list.Add(w); } catch (Exception) { }
        return list;
    }

    // ------------------------------------------------------------------ grids
    /// <summary>The grid (DataGrid, list view, table) as rows of column → text.</summary>
    public async Task<List<Dictionary<string, string>>> Table(string selector)
    {
        var table = await TableOf(selector);
        return table.Rows.Select(r => table.Columns.Select((c, i) => (c, i)).ToDictionary(x => x.c.Length > 0 ? x.c : $"#{x.i + 1}", x => x.i < r.Cells.Count ? r.Cells[x.i] : string.Empty, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>The text of one cell: <c>await Cell("id=grid", "Name=Anna", "Status")</c>.</summary>
    public async Task<string> Cell(string selector, string row, string column)
    {
        var table = await TableOf(selector);
        var c = DesktopRows.ColumnIndex(table, column);
        var r = DesktopRows.Matching(table, row);
        if (r.Count == 0) throw new InvalidOperationException($"No row of {selector} has {row}.");
        var cells = table.Rows[r[0]].Cells;
        return c < cells.Count ? cells[c] : string.Empty;
    }

    /// <summary>Selects the first row that matches: <c>SelectRow("id=grid", "Name=Anna")</c>.</summary>
    public async Task SelectRow(string selector, string row)
    {
        var (table, index) = await WaitForValueAsync(async () =>
        {
            var t = await TableOf(selector);
            var m = DesktopRows.Matching(t, row);
            return m.Count > 0 ? (t, m[0]) : default((DesktopTable, int)?);
        }, $"a row of {selector} with {row}");
        (table.Rows[index].Element ?? throw new NotSupportedException("This grid's rows cannot be selected.")).SelectSelf();
    }

    /// <summary>Check: the row that matches has this text in the column: <c>ExpectCell("id=grid", "Name=Anna", "Status", "Paid")</c>.</summary>
    public async Task ExpectCell(string selector, string row, string column, string expected)
        => await Check($"{selector}: {column} of the row {row} is '{expected}'", async () =>
        {
            string last = "the row was not found";
            try
            {
                await WaitForAsync(async () =>
                {
                    var t = await TableOf(selector);
                    var m = DesktopRows.Matching(t, row);
                    if (m.Count == 0) { last = "the row was not found"; return null; }
                    var c = DesktopRows.ColumnIndex(t, column); var cells = t.Rows[m[0]].Cells;
                    last = c < cells.Count ? cells[c] : string.Empty;
                    return last.Trim() == expected.Trim() ? (object)true : null;
                }, "the cell");
            }
            catch (TimeoutException) { throw new CheckFailed($"'{expected}'", last == "the row was not found" ? last : $"'{last}'"); }
        });

    /// <summary>Check: the grid has this many rows (or at least, with <paramref name="atLeast"/>).</summary>
    public async Task ExpectRowCount(string selector, int count, bool atLeast = false)
        => await Check($"{selector} has {(atLeast ? "at least " : string.Empty)}{count} row(s)", async () =>
        {
            var n = -1;
            try { await WaitForAsync(async () => { n = (await TableOf(selector)).Rows.Count; return (atLeast ? n >= count : n == count) ? (object)true : null; }, "the rows"); }
            catch (TimeoutException) { throw new CheckFailed($"{(atLeast ? "at least " : string.Empty)}{count} row(s)", $"{n} row(s)"); }
        });

    /// <summary>Check: the grid shows exactly this table, given as CSV (first line the column names; only those columns are compared, rows in order).</summary>
    public async Task ExpectTable(string selector, string csv)
        => await Check($"{selector} shows the expected table", async () =>
        {
            var (columns, rows) = DesktopRows.ParseCsv(csv);
            var problem = "not read";
            try
            {
                await WaitForAsync(async () =>
                {
                    var t = await TableOf(selector);
                    var idx = columns.Select(c => DesktopRows.ColumnIndex(t, c)).ToList();
                    if (t.Rows.Count != rows.Count) { problem = $"{t.Rows.Count} row(s) instead of {rows.Count}"; return null; }
                    for (var r = 0; r < rows.Count; r++)
                        for (var c = 0; c < columns.Count; c++)
                        {
                            var actual = idx[c] < t.Rows[r].Cells.Count ? t.Rows[r].Cells[idx[c]].Trim() : string.Empty;
                            var wanted = c < rows[r].Count ? rows[r][c] : string.Empty;
                            if (actual != wanted) { problem = $"row {r + 1}, {columns[c]}: '{actual}' instead of '{wanted}'"; return null; }
                        }
                    return (object)true;
                }, "the table");
            }
            catch (TimeoutException) { throw new CheckFailed("the expected table", problem); }
        });

    private async Task<DesktopTable> TableOf(string selector)
    {
        var element = await Find(selector);
        return element.Table() ?? throw new NotSupportedException($"{element.ControlType} '{element.Name}' is not a grid, list view or table that Windows can read.");
    }

    private async Task<T> WaitForAsync<T>(Func<Task<T?>> probe, string what) where T : class
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            Cancel.ThrowIfCancellationRequested(); ThrowIfDialogFailed();
            var value = await probe();
            if (value is not null) return value;
            if (watch.ElapsedMilliseconds >= TimeoutMs) throw new TimeoutException($"Waited {TimeoutMs / 1000.0:0.#} s for {what}, but it did not show up.");
            await Task.Delay(PollMs, Cancel);
        }
    }

    private async Task<T> WaitForValueAsync<T>(Func<Task<T?>> probe, string what) where T : struct
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            Cancel.ThrowIfCancellationRequested(); ThrowIfDialogFailed();
            var value = await probe();
            if (value is { } v) return v;
            if (watch.ElapsedMilliseconds >= TimeoutMs) throw new TimeoutException($"Waited {TimeoutMs / 1000.0:0.#} s for {what}, but it did not show up.");
            await Task.Delay(PollMs, Cancel);
        }
    }

    // ------------------------------------------------------------------ clean start and the system
    /// <summary>Set by the step: "System changes: allowed". Without it, actions that change files, the registry or end programs refuse.</summary>
    public bool SystemChangesAllowed { get; set; }

    private void NeedSystemChanges(string what)
    {
        if (!SystemChangesAllowed) throw new InvalidOperationException($"{what} changes this computer. Set \"System changes\" to \"allowed\" in the step's Program tab to let it.");
    }

    /// <summary>Ends every running copy of a program (by process name, without .exe) so the test starts clean; returns how many.</summary>
    public int CloseRunning(string processName)
    {
        NeedSystemChanges($"CloseRunning(\"{processName}\")");
        var n = 0;
        foreach (var p in Process.GetProcessesByName(processName.Replace(".exe", string.Empty, StringComparison.OrdinalIgnoreCase)))
            try { p.Kill(true); p.WaitForExit(5000); n++; } catch (Exception) { } finally { p.Dispose(); }
        return n;
    }

    /// <summary>Works with a program that is already running: its window (by process name, or a part of its title) becomes the current one.</summary>
    public async Task<DesktopWindow> Attach(string processNameOrTitle)
    {
        var name = processNameOrTitle.Replace(".exe", string.Empty, StringComparison.OrdinalIgnoreCase);
        var ids = Process.GetProcessesByName(name).Select(p => { try { return p.Id; } finally { p.Dispose(); } }).ToHashSet();
        var window = await WaitAsync(() => driver.Windows().FirstOrDefault(w => ids.Contains(w.ProcessId)) ?? driver.Windows().FirstOrDefault(w => w.Title.Contains(processNameOrTitle, StringComparison.OrdinalIgnoreCase)),
            $"a running program '{processNameOrTitle}'", () => "Open windows: " + string.Join(", ", driver.Windows().Select(w => $"'{w.Title}'").Take(15)));
        driver.LockTo(window.ProcessId > 0 ? window.ProcessId : null);
        _window = window;
        StartDialogWatch();
        try { window.BringToFront(); } catch (Exception) { }
        return window;
    }

    /// <summary>Copies a file (a test database, a settings file) into place, replacing what is there.</summary>
    public void CopyFile(string from, string to)
    {
        NeedSystemChanges($"CopyFile to {to}");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(to))!);
        File.Copy(ResolveFile(from), to, true);
    }

    /// <summary>Empties a folder (the program's settings or cache folder) so the program starts as new. Refuses drive roots and the Windows and Program Files folders.</summary>
    public void ResetFolder(string folder)
    {
        NeedSystemChanges($"ResetFolder(\"{folder}\")");
        var expanded = Path.GetFullPath(Environment.ExpandEnvironmentVariables(folder));
        var full = expanded.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (full.Length == 0 || string.Equals(Path.GetPathRoot(expanded), expanded, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"ResetFolder refuses {expanded}: name the program's own folder (for example %APPDATA%\\MyProgram).");
        var forbidden = new[] { Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetFolderPath(Environment.SpecialFolder.System) }.Where(f => f.Length > 0);
        if (Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar) == full || forbidden.Any(f => string.Equals(f.TrimEnd(Path.DirectorySeparatorChar), full, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"ResetFolder refuses {full}: name the program's own folder (for example %APPDATA%\\MyProgram).");
        if (!Directory.Exists(full)) { Directory.CreateDirectory(full); return; }
        foreach (var f in Directory.GetFiles(full)) File.Delete(f);
        foreach (var d in Directory.GetDirectories(full)) Directory.Delete(d, true);
    }

    /// <summary>Sets a registry value: <c>SetRegistry(@"HKCU\Software\MyProgram", "Server", "test01")</c>. Numbers are written as DWORD.</summary>
    public void SetRegistry(string key, string name, object value)
    {
        NeedSystemChanges($"SetRegistry({key})");
        DesktopSystem.SetRegistry(key, name, value);
    }

    /// <summary>Deletes a registry value (or the whole key when <paramref name="name"/> is null).</summary>
    public void DeleteRegistry(string key, string? name = null)
    {
        NeedSystemChanges($"DeleteRegistry({key})");
        DesktopSystem.DeleteRegistry(key, name);
    }

    private string ResolveFile(string path) => Path.IsPathRooted(path) || File.Exists(path) ? path : Path.Combine(ScreensFolder, path);

    // ------------------------------------------------------------------ checks outside the window
    /// <summary>Check: the file is there (waits for it), and contains the text when given.</summary>
    public async Task ExpectFile(string path, string? contains = null)
        => await Check($"the file {path} {(contains is null ? "is there" : $"contains '{contains}'")}", async () =>
        {
            var full = Environment.ExpandEnvironmentVariables(path);
            try { await WaitAsync(() => File.Exists(full) && (contains is null || ReadShared(full).Contains(contains, StringComparison.Ordinal)) ? new object() : null, "the file", () => string.Empty); }
            catch (TimeoutException) { throw new CheckFailed(contains is null ? "the file" : $"'{contains}' in the file", File.Exists(full) ? "the file without that text" : "no file"); }
        });

    /// <summary>Check: the file is not there.</summary>
    public async Task ExpectNoFile(string path)
        => await Check($"the file {path} is not there", () => File.Exists(Environment.ExpandEnvironmentVariables(path)) ? throw new CheckFailed("no file", "the file is there") : Task.CompletedTask);

    private static string ReadShared(string path)
    {
        try { using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var r = new StreamReader(s); return r.ReadToEnd(); }
        catch (IOException) { return string.Empty; }
    }

    /// <summary>Check: the registry value is this.</summary>
    public async Task ExpectRegistry(string key, string name, string expected)
        => await Check($"{key}\\{name} is '{expected}'", () =>
        {
            var actual = DesktopSystem.ReadRegistry(key, name);
            return actual == expected ? Task.CompletedTask : throw new CheckFailed($"'{expected}'", actual is null ? "no value" : $"'{actual}'");
        });

    /// <summary>Check: since the step started, Windows logged an event (Application log) of this source that contains the text.</summary>
    public async Task ExpectEventLog(string source, string contains)
        => await Check($"the event log has '{contains}' from {source}", () =>
        {
            var found = DesktopSystem.EventLog(source, _startedAt.AddSeconds(-5));
            return found.Any(e => e.Contains(contains, StringComparison.OrdinalIgnoreCase)) ? Task.CompletedTask : throw new CheckFailed($"an event with '{contains}'", found.Count == 0 ? "no event of that source" : $"'{found[0]}'");
        });

    /// <summary>Check: the clipboard holds this text (or contains it).</summary>
    public async Task ExpectClipboard(string expected, bool contains = false)
        => await Check($"the clipboard {(contains ? "contains" : "is")} '{expected}'", () =>
        {
            var actual = driver.Clipboard();
            return (contains ? actual.Contains(expected, StringComparison.Ordinal) : actual == expected) ? Task.CompletedTask : throw new CheckFailed($"'{expected}'", $"'{actual}'");
        });

    /// <summary>Check: the program the step started ended with this exit code (waits for it to end).</summary>
    public async Task ExpectExitCode(int code)
        => await Check($"the program ends with exit code {code}", async () =>
        {
            var process = _started.LastOrDefault() ?? throw new CheckFailed($"exit code {code}", "no program was started with Launch");
            try { await WaitAsync(() => process.HasExited ? new object() : null, "the program to end", () => string.Empty); }
            catch (TimeoutException) { throw new CheckFailed($"exit code {code}", "the program is still running"); }
            if (process.ExitCode != code) throw new CheckFailed($"exit code {code}", $"exit code {process.ExitCode}");
        });

    // ------------------------------------------------------------------ what a field holds
    /// <summary>Check: the control's text matches the regular expression.</summary>
    public async Task ExpectMatch(string selector, string pattern)
        => await Check($"{selector} matches /{pattern}/", async () =>
        {
            var last = string.Empty;
            try { await WaitAsync(() => Locate(Locator(selector)) is { } e && Regex.IsMatch(last = e.Text, pattern) ? new object() : null, "the text", () => string.Empty); }
            catch (TimeoutException) { throw new CheckFailed($"/{pattern}/", $"'{last}'"); }
        });

    /// <summary>Check: the control shows a number (1 234,50 and 1,234.50 are read too), between <paramref name="min"/> and <paramref name="max"/> when given; kept as <c>&lt;selector&gt;_number</c>.</summary>
    public async Task ExpectNumber(string selector, double? min = null, double? max = null)
        => await Check($"{selector} is a number{(min is null ? string.Empty : $" ≥ {min}")}{(max is null ? string.Empty : $" ≤ {max}")}", async () =>
        {
            var text = (await Find(selector)).Text;
            var number = ReadNumber(text) ?? throw new CheckFailed("a number", $"'{text}'");
            Captured[Safe(selector) + "_number"] = number;
            if (min is { } lo && number < lo || max is { } hi && number > hi) throw new CheckFailed($"between {min?.ToString() ?? "…"} and {max?.ToString() ?? "…"}", number.ToString(System.Globalization.CultureInfo.InvariantCulture));
        });

    /// <summary>Check: the control shows a date (in this computer's format, or yyyy-MM-dd).</summary>
    public async Task ExpectDate(string selector)
        => await Check($"{selector} is a date", async () =>
        {
            var text = (await Find(selector)).Text.Trim();
            if (!DateTime.TryParse(text, System.Globalization.CultureInfo.CurrentCulture, System.Globalization.DateTimeStyles.None, out _) && !DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
                throw new CheckFailed("a date", $"'{text}'");
        });

    /// <summary>A number in a text: spaces and the thousands sign are left out, comma or point as the decimal sign (whichever comes last).</summary>
    public static double? ReadNumber(string text)
    {
        var t = Regex.Replace(text ?? string.Empty, @"[\s\u00A0'’]|[^\d,.\-+]", string.Empty);
        if (t.Length == 0 || !t.Any(char.IsDigit)) return null;
        var comma = t.LastIndexOf(','); var point = t.LastIndexOf('.');
        if (comma > point) t = t.Replace(".", string.Empty).Replace(',', '.');
        else t = t.Replace(",", string.Empty);
        return double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    /// <summary>Check: a rectangle of the window (pixels from its top left) looks like the saved picture; <paramref name="ignore"/>: parts of that rectangle not compared ("x,y,w,h; …").</summary>
    public async Task ExpectImageArea(string name, int x, int y, int width, int height, double tolerance = 0.01, string? ignore = null)
        => await Check($"the area {x},{y} {width}x{height} looks like '{name}'", async () =>
        {
            byte[] Shot() => PngImage.Decode(Picture(null, null)).Crop(Math.Max(0, x), Math.Max(0, y), width, height).Encode();
            var file = Path.Combine(BaselineFolder, Safe(name) + ".png");
            if (!File.Exists(file)) { Directory.CreateDirectory(BaselineFolder); await File.WriteAllBytesAsync(file, Shot(), Cancel); Captured[Safe(name) + "_baseline"] = "created"; return; }
            var baseline = PngImage.Decode(await File.ReadAllBytesAsync(file, Cancel));
            var watch = Stopwatch.StartNew(); PngImage actual; double difference;
            while (true)
            {
                actual = PngImage.Decode(Shot());
                DesktopImages.Mask(ignore, baseline, actual);
                difference = DesktopImages.Difference(baseline, actual);
                if (difference <= tolerance || watch.ElapsedMilliseconds >= TimeoutMs) break;
                await Task.Delay(Math.Max(PollMs, 200), Cancel);
            }
            Captured[Safe(name) + "_difference"] = Math.Round(difference * 100, 2) + " %";
            if (difference <= tolerance) return;
            await File.WriteAllBytesAsync(Path.ChangeExtension(file, ".actual.png"), actual.Encode(), Cancel);
            await File.WriteAllBytesAsync(Path.ChangeExtension(file, ".diff.png"), DesktopImages.DiffImage(baseline, actual).Encode(), Cancel);
            throw new CheckFailed($"at most {tolerance * 100:0.##} % different", $"{difference * 100:0.##} % different");
        });

    // ------------------------------------------------------------------ time and resources
    private readonly Dictionary<string, Stopwatch> _timers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Starts (again) a named stopwatch: <c>StartTimer("login")</c>.</summary>
    public void StartTimer(string name) => _timers[name] = Stopwatch.StartNew();

    /// <summary>Check: the time since <c>StartTimer(name)</c> is at most this; the time is kept for the response sheet as <c>name_ms</c>.</summary>
    public async Task ExpectTime(string name, int maxMs)
        => await Check($"'{name}' within {maxMs} ms", () =>
        {
            if (!_timers.TryGetValue(name, out var watch)) throw new CheckFailed($"within {maxMs} ms", $"no StartTimer(\"{name}\")");
            var ms = watch.ElapsedMilliseconds;
            Captured[name + "_ms"] = ms;
            return ms <= maxMs ? Task.CompletedTask : throw new CheckFailed($"at most {maxMs} ms", $"{ms} ms");
        });

    /// <summary>Check: the window appears within this time (from now).</summary>
    public async Task ExpectWindowWithin(string title, int maxMs)
        => await Check($"the window '{title}' appears within {maxMs} ms", async () =>
        {
            var watch = Stopwatch.StartNew();
            var before = TimeoutMs; TimeoutMs = maxMs;
            try { await Window(title); }
            catch (TimeoutException) { throw new CheckFailed($"within {maxMs} ms", "it did not appear"); }
            finally { TimeoutMs = before; }
            Captured[Safe(title) + "_ms"] = watch.ElapsedMilliseconds;
        });

    /// <summary>The memory the program uses now (working set, MB).</summary>
    public double MemoryMb() { var p = ProgramProcess() ?? throw new InvalidOperationException("No program: Launch or Window first."); p.Refresh(); return Math.Round(p.WorkingSet64 / 1048576.0, 1); }

    /// <summary>How busy the program is (percent of one processor) over <paramref name="sampleMs"/>.</summary>
    public async Task<double> CpuPercent(int sampleMs = 1000)
    {
        var p = ProgramProcess() ?? throw new InvalidOperationException("No program: Launch or Window first.");
        var a = Cpu(p); var w = Stopwatch.StartNew();
        await Task.Delay(sampleMs, Cancel);
        p.Refresh();
        return Math.Round((Cpu(p) - a).TotalMilliseconds / w.Elapsed.TotalMilliseconds * 100, 1);
    }

    /// <summary>Check: the program uses at most this much memory (MB); the value is kept as <c>memory_mb</c>.</summary>
    public async Task ExpectMemoryBelow(double mb)
        => await Check($"the program uses less than {mb} MB", () =>
        {
            var now = MemoryMb(); Captured["memory_mb"] = now;
            return now < mb ? Task.CompletedTask : throw new CheckFailed($"less than {mb} MB", $"{now} MB");
        });

    /// <summary>The program's process: the one of the current window, else the last one started.</summary>
    private Process? ProgramProcess()
    {
        try { if (_window is { ProcessId: > 0 } w) return Process.GetProcessById(w.ProcessId); } catch (Exception) { }
        try { if (_started.LastOrDefault() is { HasExited: false } s) return Process.GetProcessById(s.Id); } catch (Exception) { }
        return null;
    }

    // ------------------------------------------------------------------ action pictures (debug)
    /// <summary>Set when the run records action pictures: takes the picture before action <c>index</c>.</summary>
    public Func<int, Task>? PictureHook { get; set; }
    public async Task Picture(int index) { if (PictureHook is { } hook) await hook(index); }

    /// <summary>A picture of the current window (or the screen) with a red frame round the control the code names; null when none can be taken.</summary>
    internal byte[]? PictureWithBorder(string code)
    {
        byte[]? png;
        try { png = _window?.Capture() ?? driver.CaptureScreen(); } catch (Exception) { return null; }
        if (png is null) return null;
        try
        {
            var selector = Regex.Match(code, @"^\s*(?:await\s+)?\w+\(\s*""((?:[^""\\]|\\.)*)""").Groups[1].Value.Replace("\\\"", "\"").Replace("\\\\", "\\");
            if (selector.Length == 0 || selector.StartsWith("@") && !selector.Contains('.')) return png;
            var element = Locate(Locator(selector), quiet: true);
            if (element?.Bounds is not { } b) return png;
            var origin = _window?.Bounds ?? new DesktopBounds(0, 0, 0, 0);
            var picture = PngImage.Decode(png);
            DesktopImages.DrawFrame(picture, b.X - origin.X, b.Y - origin.Y, b.Width, b.Height);
            return picture.Encode();
        }
        catch (Exception) { return png; }
    }
}

/// <summary>A dialog rule (or a crash) stopped the step.</summary>
public sealed class DesktopDialogException(string message) : Exception(message);
