using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Scripting;
using Microsoft.Playwright;

namespace LoadTestingTool.Execution;

/// <summary>One statement of a Browser script, as the step-through run shows and runs it.</summary>
public sealed class StepThroughItem
{
    public int Number { get; init; }
    public string Code { get; set; } = "";
    /// <summary>The code as the run started (or as it was last saved): what a change is measured against.</summary>
    public string Initial { get; set; } = "";
    public bool Changed => !string.Equals(Code.Trim(), Initial.Trim(), StringComparison.Ordinal);
    /// <summary>The action in words, as the recorder lists it ("Click #SUBMIT"); a line the recorder would not write is shown as its code.</summary>
    public string Title { get { if (_titled != Code) { _title = Words(Code); _titled = Code; } return _title; } }
    private string? _titled;
    private string _title = "";

    private static string Words(string code)
    {
        var name = BrowserCode.SplitName(code).Name;
        var actions = BrowserCode.ParseStatement(code);
        if (actions[0].Kind == "code") return name.Length > 0 ? $"{name}  ·  {Short(code)}" : Short(code);
        var text = actions[0].Describe().Replace(" → judged by response column ", " → column ") + (actions.Count > 1 ? " (opens a tab)" : string.Empty);
        return text.Length > 120 ? text[..117] + "…" : text;
    }
    /// <summary>pending, done, failed or skipped.</summary>
    public string Status { get; set; } = "pending";
    /// <summary>The expression in the code that finds the element (e.g. <c>page.GetByRole(...)</c>), when there is one.</summary>
    public string? LocatorText { get; set; }
    public List<string> Log { get; } = [];
    /// <summary>How long the action took (its last try), for the step's Actions list.</summary>
    public long Ms { get; set; }
    /// <summary>Why it failed (its last try), for the step's Actions list.</summary>
    public string Error { get; set; } = "";

    private static string Short(string code)
    {
        var line = code.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("//")) ?? code.Trim();
        line = Regex.Replace(line, @"^(await\s+)", string.Empty);
        return line.Length > 90 ? line[..87] + "…" : line;
    }
}

/// <summary>
/// Runs a Browser script one statement at a time while the person watches and steps: the page shows a panel with the actions, the browser shows which element
/// each action will use, and a failing action stops so the locator can be fixed and the action tried again. The variables of the script live on between the statements.
/// </summary>
public sealed class BrowserStepThrough
{
    private static readonly HashSet<string> LocatorActions = new(StringComparer.Ordinal)
    {
        "ClickAsync", "DblClickAsync", "FillAsync", "SetInputFilesAsync", "CheckAsync", "UncheckAsync", "SetCheckedAsync", "SelectOptionAsync", "PressAsync", "WaitForAsync", "HoverAsync", "FocusAsync", "TapAsync", "TypeAsync", "PressSequentiallyAsync", "ClearAsync", "SetInputFilesAsync", "ScrollIntoViewIfNeededAsync",
    };

    private readonly string _title;
    private readonly Channel<(string Name, string? Arg)> _commands = Channel.CreateUnbounded<(string, string?)>();
    private readonly object _lock = new();
    private readonly TimeSpan _idle;
    private IBrowser? _browser;

    /// <summary>Only the checks (assert, capture, note, manual check) wait for Next; every other action runs at once. A failing action still stops.</summary>
    public bool AssertsOnly { get; set; }

    /// <summary>Whether a statement is a check a person wants to see the result of: a recorded assert, a captured value, a note or a manual check.</summary>
    public static bool IsCheckStatement(string code) => Regex.IsMatch(code, @"(^|\n)\s*(await\s+)?(Check|Manual|Capture|Note)\(|Assertions\.Expect\(");

    /// <summary>Only shows the progress (step, row, actions with their results): nothing waits for a button and a failure ends the run as it does without the panel.</summary>
    public bool Passive { get; init; }

    /// <summary>The testcase and data row the step runs for; shown in the panel.</summary>
    public string RowLabel { get; init; } = string.Empty;

    /// <summary>The step keeps its browser for the next steps: the finished panel offers "Go to next step" next to "Close browser".</summary>
    public bool Shares { get; init; }

    /// <summary>The person closed the browser from the finished panel: the later steps do not get it.</summary>
    public bool BrowserClosed { get; private set; }

    /// <summary>"failed" when the person closed the finished step with Close · failed (the step then fails with that as the reason); empty otherwise.</summary>
    public string Verdict { get; private set; } = string.Empty;

    private IBrowserContext? _context;

    /// <summary>Takes the snapshots (set by the step; null: none).</summary>
    public BrowserDiagnostics? Diagnostics { get; set; }

    /// <summary>The folder the snapshots go under (<c>Logs</c> inside it).</summary>
    public string LogsRoot { get; set; } = string.Empty;

    /// <summary>The page of the step (the snapshot marks it).</summary>
    public IPage? Page { get; set; }

    /// <summary>Saves a snapshot of everything the browser shows now, for the action <paramref name="item"/>; it is named in the panel's log. Returns the folder (empty when none could be taken).</summary>
    public async Task<string> SnapshotAsync(StepThroughItem item, string? error)
    {
        if (Diagnostics is null || _context is null) return string.Empty;
        try
        {
            var folder = await Diagnostics.CaptureAsync(_context, Page, LogsRoot, _title, $"action {item.Number}: {item.Title}", item.Code, item.LocatorText, item.Log, error);
            item.Log.Add("Snapshot saved: " + folder);
            lock (_lock) { _notes.Add("Snapshot saved: " + folder); }
            return folder;
        }
        catch (Exception ex) { item.Log.Add("The snapshot could not be taken: " + ex.Message.Split('\n')[0]); return string.Empty; }
    }

    private ScriptState<object>? _state;
    private RecordedAction? _picked;
    private bool _runToEnd;
    private string _mode = "starting";
    private int _current = 1;
    private readonly List<string> _notes = [];

    /// <summary>The template file the script came from; empty when the script is inline (then changes cannot be saved).</summary>
    public string TemplatePath { get; init; } = string.Empty;

    public BrowserStepThrough(string title, TimeSpan? idle = null) { _title = title; _idle = idle ?? TimeSpan.FromMinutes(10); }

    public List<StepThroughItem> Items { get; private set; } = [];
    internal void LoadItems(string code) { lock (_lock) Items = Split(code).Items; }
    /// <summary>ready (waiting for Next), running, failed (waiting for a fix) or finished.</summary>
    public string Mode { get { lock (_lock) return _mode; } }
    public int Current { get { lock (_lock) return _current; } }

    // ---------------------------------------------------------------- splitting
    /// <summary>The usings of the script and its top-level statements, each one an action of the list.</summary>
    public static (string Usings, List<StepThroughItem> Items) Split(string code)
    {
        var root = (CompilationUnitSyntax)CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(kind: SourceCodeKind.Script)).GetRoot();
        var usings = string.Concat(root.Usings.Select(u => u.ToString() + "\n"));
        var items = new List<StepThroughItem>();
        foreach (var member in root.Members)
        {
            var text = member.ToFullString().Trim();
            if (text.Length == 0) continue;
            items.Add(new StepThroughItem { Number = items.Count + 1, Code = text, Initial = text, LocatorText = LocatorExpression(text) });
        }
        return (usings, items);
    }

    /// <summary>The comment lines after the last statement of a script (empty when there are none, or when there is no statement).</summary>
    public static string Ending(string code)
    {
        var root = (CompilationUnitSyntax)CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(kind: SourceCodeKind.Script)).GetRoot();
        return root.Members.Count == 0 ? string.Empty : root.EndOfFileToken.LeadingTrivia.ToFullString().Trim();
    }

    /// <summary>The expression in a statement that finds the element (<c>page.GetByRole(…)</c> before <c>.ClickAsync()</c>, or the argument of <c>Assertions.Expect</c>), else null.</summary>
    public static string? LocatorExpression(string statement)
    {
        var root = CSharpSyntaxTree.ParseText(statement, new CSharpParseOptions(kind: SourceCodeKind.Script)).GetRoot();
        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            // Note(locator, text) and Manual(locator, text): the element is the first argument
            if (call.Expression is IdentifierNameSyntax { Identifier.Text: "Note" or "Manual" } && call.ArgumentList.Arguments.Count >= 1 && Regex.IsMatch(call.ArgumentList.Arguments[0].Expression.ToString(), @"^page\d*\b")) return call.ArgumentList.Arguments[0].Expression.ToString();
            if (call.Expression is not MemberAccessExpressionSyntax access) continue;
            var name = access.Name.Identifier.Text;
            ExpressionSyntax? candidate = null;
            if (LocatorActions.Contains(name)) candidate = access.Expression;
            else if (name == "Expect" && access.Expression.ToString() == "Assertions" && call.ArgumentList.Arguments.Count == 1) candidate = call.ArgumentList.Arguments[0].Expression;
            if (candidate is null || candidate is IdentifierNameSyntax) continue;   // a bare page variable is a page, not an element
            if (Regex.IsMatch(candidate.ToString(), @"^page\d*\b")) return candidate.ToString();
        }
        return null;
    }

    // ---------------------------------------------------------------- page side
    /// <summary>Sets up a browser context: the panel in every page, its two bindings, and the pick-a-locator script of the recorder (without its bar).</summary>
    /// <summary>The step-through engine a browser context currently serves. A context (a shared browser) can be stepped through by one step after the other, and its bindings can be set up only once.</summary>
    private sealed class Slot { public BrowserStepThrough? Current; public bool Attached; }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IBrowserContext, Slot> Slots = new();

    public async Task AttachAsync(IBrowserContext context, IBrowser browser)
    {
        _browser = browser;
        _context = context;
        var slot = Slots.GetOrCreateValue(context);
        slot.Current = this;
        if (slot.Attached) { await InjectIntoOpenPagesAsync(context); return; }   // a shared browser: the panel's channel exists and now talks to this step
        slot.Attached = true;
        await context.ExposeBindingAsync("__tstDbgText", (BindingSource _) => slot.Current?.Diagnostics?.LastText ?? string.Empty);
        await context.ExposeBindingAsync("__tstDbgState", (BindingSource _) => slot.Current?.StateJson() ?? "{}");
        await context.ExposeBindingAsync("__tstDbgCmd", (BindingSource _, string json) =>
        {
            try { using var doc = JsonDocument.Parse(json); var name = doc.RootElement.GetProperty("name").GetString() ?? ""; var arg = doc.RootElement.TryGetProperty("arg", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null; slot.Current?.Command(name, arg); }
            catch (JsonException) { }
        });
        var recorder = new BrowserRecorder();
        recorder.Recorded += action => { if (action.Kind == "pick") slot.Current?.OnPicked(action); };
        await recorder.AttachAsync(context, pickOnly: true);
        await context.AddInitScriptAsync(OverlayScript);
        await InjectIntoOpenPagesAsync(context);
    }

    private static async Task InjectIntoOpenPagesAsync(IBrowserContext context)
    {
        // the pages that are open were loaded before: they get the page scripts now (the init scripts only reach pages loaded afterwards)
        foreach (var page in context.Pages)
            foreach (var frame in page.Frames)
            {
                try
                {
                    await frame.EvaluateAsync("window.__tstPickOnly = true;");
                    await frame.EvaluateAsync(BrowserRecorder.RecorderScript);
                    await frame.EvaluateAsync(OverlayScript);
                }
                catch (Exception ex) when (ex is PlaywrightException or TimeoutException) { }   // a frame that is just going away
            }
    }

    /// <summary>A button of the panel (or a test) asks for something: next, runall, skip, retry, stop, close, edit (arg: the new code), pick, use (arg: the number of a picked choice).</summary>
    public void Command(string name, string? arg = null)
    {
        _commands.Writer.TryWrite((name, arg));
        if (name == "stop") { lock (_lock) { _notes.Add("Stopping the run…"); } try { _stopCts.Cancel(); } catch (ObjectDisposedException) { } }   // also while an action or "Run to end" is under way
    }

    private readonly CancellationTokenSource _stopCts = new();

    internal void OnPicked(RecordedAction action)
    {
        lock (_lock) { _picked = action; _notes.Add("Picked: " + (action.Locator?.Code ?? "")); }
    }

    /// <summary>When the action that is running began (null: none is running).</summary>
    private long? _runBegun;

    /// <summary>How many seconds an action waits for its element while stepping (shown in the "working on it" line); 0 = not shown.</summary>
    public int WaitSeconds { get; set; }

    public string StateJson()
    {
        lock (_lock)
        {
            var item = Items.Count >= _current && _current >= 1 ? Items[_current - 1] : null;
            var log = new List<string>(_notes.TakeLast(4));
            if (item is not null) log.AddRange(item.Log);
            if (_mode == "running" && _runBegun is { } begun && Stopwatch.GetElapsedTime(begun).TotalSeconds >= 2)
                log.Add($"Working on it… {(int)Stopwatch.GetElapsedTime(begun).TotalSeconds} s" + (WaitSeconds > 0 ? $" (it waits up to {WaitSeconds} s for its element)" : string.Empty));
            var picks = _picked?.Choices?.Take(10).Select(c => c.Text).ToList() ?? [];
            return JsonSerializer.Serialize(new
            {
                title = _title, mode = _mode, current = _current, code = item?.Code ?? "",
                changes = Items.Count(i => i.Changed), canSave = TemplatePath.Length > 0, snapshot = Diagnostics is { LastText.Length: > 0 }, canSnap = Diagnostics is not null, assertsOnly = AssertsOnly, passive = Passive, row = RowLabel, shares = Shares,
                items = Items.Select(i => new { n = i.Number, title = i.Title, status = i.Status }),
                log, picks,
            });
        }
    }

    /// <summary>"Asserts only": after a check has run, its result (the same ✓/✗ and values as are drawn next to the element) is in the panel's log and the run waits for Next.</summary>
    private async Task WaitAfterCheckAsync(StepThroughItem item, BrowserGlobals globals, int checksBefore, Dictionary<string, object?> capturedBefore, CancellationToken cancellationToken)
    {
        LogResults(item, globals, checksBefore, capturedBefore);
        if (item.Code.Contains("Manual(", StringComparison.Ordinal) || _runToEnd) return;   // a manual check was answered by hand: nothing more to ask
        while (true)
        {
            lock (_lock) { _mode = "ready"; }
            var (name, _) = await WaitForCommandAsync(cancellationToken);
            if (name == "runall") { Note("Running all the remaining actions without stopping…"); _runToEnd = true; return; }
            if (name is "next" or "skip" or "retry") { Note(name == "skip" ? "Skipped." : "Going on…"); return; }
            if (name == "stop") throw new OperationCanceledException("The step-through run was stopped.");
            if (name == "snapshot") await SnapshotAsync(item, null);
            else if (name == "save") SaveChanges();
        }
    }

    /// <summary>What the checks and captures of an action found, in the log of the action (the same ✓/✗ and values that are drawn next to the element). Returns whether a check failed.</summary>
    private static bool LogResults(StepThroughItem item, BrowserGlobals globals, int checksBefore, Dictionary<string, object?> capturedBefore)
    {
        var failed = false;
        foreach (var c in globals.Checks.Skip(checksBefore))
        {
            if (!c.Passed) failed = true;
            item.Log.Add(c.Manual ? $"{(c.Passed ? "✓" : "✗")} {c.Name}: {c.Actual}" : c.Passed ? $"✓ {c.Name}" : $"✗ {c.Name}: expected {c.Expected}, found {(c.Actual.Length > 0 ? c.Actual : c.Message)}");
        }
        foreach (var c in globals.Captured.Where(c => !capturedBefore.TryGetValue(c.Key, out var old) || !Equals(old, c.Value)))
        {
            // a value a response column judges reads like any other check
            if (!globals.Verdicts.TryGetValue(c.Key, out var v)) { item.Log.Add($"read {c.Key} = {c.Value}"); continue; }
            if (v.Passed == false) failed = true;
            item.Log.Add(v.Passed == true ? $"✓ {v.Text}" : $"{(v.Passed == false ? "✗" : "known bug:")} {v.Text}: expected {v.Expected}, found {v.Actual}");
        }
        return failed;
    }

    // ---------------------------------------------------------------- running
    /// <summary>Runs the script; returns what it returned. Throws when the person stops it, closes the browser or leaves it waiting too long.</summary>
    public async Task<object?> RunAsync(string code, ScriptOptions options, BrowserGlobals globals, CancellationToken cancellationToken)
    {
        var (usings, items) = Split(code);
        lock (_lock) { Items = items; _current = 1; _mode = "starting"; }
        _state = await CSharpScript.RunAsync(usings, options, globals, typeof(BrowserGlobals), cancellationToken);
        var index = 0;
        while (index < items.Count)
        {
            if (_stopCts.IsCancellationRequested) throw new OperationCanceledException("The step-through run was stopped.");
            var item = items[index];
            lock (_lock) { _current = item.Number; _mode = "running"; }   // not ready until the element it will use has been looked at
            // "asserts only": the other actions run at once; a check runs first and then waits, with its result drawn next to the element
            var quick = (AssertsOnly || Passive) && !_runToEnd && item.Status != "failed";
            var checkItem = quick && !Passive && IsCheckStatement(item.Code);
            if (!quick) await PreviewAsync(item, cancellationToken);
            var go = _runToEnd || quick;
            while (!go)
            {
                lock (_lock) { _mode = item.Status == "failed" ? "failed" : "ready"; }
                // an element that was not there when the action came up (a slow frame) is looked for again while the person thinks
                var (name, arg) = await WaitForCommandAsync(cancellationToken, item.Log.Any(l => l.StartsWith("Finds 0", StringComparison.Ordinal) || l.StartsWith("The chosen locator finds 0", StringComparison.Ordinal)) ? () => PreviewAsync(item, cancellationToken) : null);
                switch (name)
                {
                    case "next": case "retry": Note(item.Status == "failed" ? $"Trying action {item.Number} again…" : $"Running action {item.Number}…"); go = true; break;
                    case "runall": Note("Running all the remaining actions without stopping…"); _runToEnd = true; go = true; break;
                    case "skip": await ClearHighlightAsync(item); item.Status = "skipped"; item.Log.Add("Skipped."); Note($"Skipped action {item.Number}."); go = false; index++; goto nextItem;
                    case "stop": Note("Stopping the run…"); await ClearHighlightAsync(item); throw new OperationCanceledException("The step-through run was stopped.");
                    case "edit": if (arg is not null) { lock (_lock) { _mode = "running"; } item.Code = arg; item.LocatorText = LocatorExpression(arg); item.Log.Add("Code changed."); await PreviewAsync(item, cancellationToken); } break;
                    case "use": lock (_lock) { _mode = "running"; } UsePicked(item, arg); await PreviewAsync(item, cancellationToken); break;
                    case "pick": Note("Click the element you want on the page."); break;   // the page script has switched to its pick mode
                    case "save": SaveChanges(); Note("Changes saved to the Template."); break;
                    case "snapshot": await SnapshotAsync(item, null); break;
                }
            }
            await ClearHighlightAsync(item);
            lock (_lock) { _mode = "running"; }
            DrainCommands();
            var begun = System.Diagnostics.Stopwatch.GetTimestamp();
            lock (_lock) { _runBegun = begun; }
            var checksBefore = globals.Checks.Count;
            var capturedBefore = globals.Captured.ToDictionary(c => c.Key, c => c.Value);
            try
            {
                var (ownWait, ownRetry) = ActionSettings.Of(item.Code);
                var tries = Math.Max(0, ownRetry ?? globals.RetryActions);
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        var running = _state!.ContinueWithAsync(BrowserCode.WithFallbacks(item.Code), null, cancellationToken);
                        if (await Task.WhenAny(running, Task.Delay(Timeout.Infinite, _stopCts.Token)) != running)   // Stop while the action is under way: do not wait for it
                        {
                            _ = running.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                            throw new OperationCanceledException("The step-through run was stopped.", _stopCts.Token);
                        }
                        _state = await running;
                        if (attempt > 1) { item.Log.Add($"Passed on try {attempt} of {tries + 1}."); lock (globals.RetryNotes) globals.RetryNotes.Add($"Action {item.Number} passed on try {attempt} of {tries + 1}."); }
                        break;
                    }
                    catch (Exception ex) when (attempt <= tries && ActionRetry.BeforeActing(ex) && !cancellationToken.IsCancellationRequested && !_stopCts.IsCancellationRequested)
                    {
                        // it failed before it did anything (not there, covered, not ready): try again, as the step's Retry a failed action says
                        item.Log.Add($"Failed on try {attempt}: {FirstLines(ex.Message, 1)} Trying again…");
                        if (globals.RetryActionWaitMs > 0) await Task.Delay(globals.RetryActionWaitMs, cancellationToken);
                    }
                }
                item.Status = "done";
                item.Ms = (long)System.Diagnostics.Stopwatch.GetElapsedTime(begun).TotalMilliseconds;
                item.Error = string.Empty;
                if (Passive && LogResults(item, globals, checksBefore, capturedBefore))
                {
                    item.Status = "failed";   // a check that did not hold is shown, the run goes on
                    item.Error = string.Join("; ", item.Log.Where(l => l.StartsWith("✗", StringComparison.Ordinal)).TakeLast(3));
                }
                item.Log.Add($"Done in {(long)System.Diagnostics.Stopwatch.GetElapsedTime(begun).TotalMilliseconds} ms.");
                if (checkItem) await WaitAfterCheckAsync(item, globals, checksBefore, capturedBefore, cancellationToken);
                index++;
                // the wait after the action when nobody presses Next (a visible run, Run to the end, asserts only): its own, or the step's Pause between actions
                if ((Passive || _runToEnd || quick) && index < items.Count) await globals.After(item.Number - 1, ownWait ?? -1);   // its own wait, or the page let settle and the step's pause
                if (item.Code.TrimStart().StartsWith("return ", StringComparison.Ordinal)) break;
            }
            catch (OperationCanceledException) when (_stopCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                await ClearHighlightAsync(item);
                throw new OperationCanceledException("The step-through run was stopped.");
            }
            catch (Exception ex) when (Passive && (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
            {
                // nobody steps: the action failed as it would without the panel, which shows where
                item.Status = "failed";
                item.Log.Add("Failed: " + FirstLines(ex.Message, 3));
                item.Ms = (long)System.Diagnostics.Stopwatch.GetElapsedTime(begun).TotalMilliseconds;
                item.Error = FirstLines(ex.Message, 3);
                lock (_lock) { _mode = "finished"; _runBegun = null; }
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                item.Status = "failed";
                item.Log.Add("Failed: " + FirstLines(ex is CompilationErrorException ? ex.Message : ex.Message, 6));
                item.Ms = (long)System.Diagnostics.Stopwatch.GetElapsedTime(begun).TotalMilliseconds;
                item.Error = FirstLines(ex.Message, 3);
                await SnapshotAsync(item, ex.ToString());   // what the browser shows at the failure, to send to whoever helps
                _runToEnd = false;   // stop at the failure
            }
            lock (_lock) { _runBegun = null; }
            nextItem:;
        }
        // all actions are through: keep the page open for a look until the person closes the step (unless they asked to run straight to the end)
        if (!_runToEnd && !Passive)
        {
            lock (_lock) { _mode = "finished"; _notes.Add(Shares ? "All actions are done. Press Go to next step to carry on in this browser, or Close browser to end it." : "All actions are done. Press Close to end the step."); }
            while (true)
            {
                var (name, _) = await WaitForCommandAsync(cancellationToken);
                if (name == "save") SaveChanges();
                else if (name == "snapshot" && Items.Count > 0) await SnapshotAsync(Items[^1], null);
                else if (name is "continue" or "next" or "runall") { Note("Going on to the next step."); break; }
                else if (name == "close") { if (Shares) BrowserClosed = true; Note(Shares ? "Closing the browser: the step passed." : "Closing the step: it passed."); break; }
                else if (name == "closefail") { Verdict = "failed"; if (Shares) BrowserClosed = true; Note("Closing the step: you marked it as failed."); break; }
                else if (name == "stop") { Note("Closing the step."); break; }
            }
        }
        lock (_lock) { _mode = "finished"; }
        return _state!.ReturnValue;
    }

    /// <summary>
    /// The actions as the step's Actions list (the same as a hidden run's): passed, failed (the last try failed), skipped, or not run; an action that was
    /// changed while stepping shows its new code and says so; a failure that Retry fixed counts as passed.
    /// </summary>
    public List<StepAction> ToActions()
    {
        List<StepThroughItem> items;
        lock (_lock) items = Items.ToList();
        return items.Select(i => new StepAction(i.Number, BrowserCode.SplitName(i.Code).Name, i.Changed ? i.Code + "\n// changed while stepping" : i.Code,
            i.Status switch { "done" => "passed", "failed" => "failed", "skipped" => "skipped", _ => "notrun" },
            i.Status is "done" or "failed" ? i.Ms : 0, i.Status == "failed" ? i.Error : string.Empty)).ToList();
    }

    /// <summary>
    /// Writes the changed actions back into the template file: each into the statement at the same position, but only where that statement of the file is the one the
    /// run started with (a statement that had a value filled in, e.g. by {{variable}} or _column_, is left alone and reported). Returns what was done, also added to the panel's log.
    /// </summary>
    public string SaveChanges()
    {
        string Say(string text) { lock (_lock) _notes.Add(text); return text; }
        var changed = Items.Where(i => i.Changed).ToList();
        if (changed.Count == 0) return Say("Nothing was changed.");
        if (TemplatePath.Length == 0 || !File.Exists(TemplatePath)) return Say("Not saved: the script is not in a template file (it is inline in the step). Copy the code from the box instead.");
        try
        {
            var bytes = File.ReadAllBytes(TemplatePath);
            var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            var text = File.ReadAllText(TemplatePath);
            var root = (CompilationUnitSyntax)CSharpSyntaxTree.ParseText(text, new CSharpParseOptions(kind: SourceCodeKind.Script)).GetRoot();
            var members = root.Members.Where(m => m.ToFullString().Trim().Length > 0).ToList();
            if (members.Count != Items.Count) return Say($"Not saved: the template file has {members.Count} actions, the run had {Items.Count} (the file was changed, or a {{variable}} in it adds or removes lines).");
            var saved = new List<StepThroughItem>(); var skipped = new List<string>();
            var edits = new List<(int Start, int Length, string Text)>();
            foreach (var item in changed)
            {
                var member = members[item.Number - 1];
                var full = member.ToFullString();
                if (!string.Equals(full.Trim(), item.Initial.Trim(), StringComparison.Ordinal)) { skipped.Add($"{item.Number}. {item.Title}"); continue; }
                var lead = full[..(full.Length - full.TrimStart().Length)]; var tail = full[full.TrimEnd().Length..];
                edits.Add((member.FullSpan.Start, member.FullSpan.Length, lead + item.Code.Trim() + tail));
                saved.Add(item);
            }
            foreach (var edit in edits.OrderByDescending(e => e.Start)) text = text[..edit.Start] + edit.Text + text[(edit.Start + edit.Length)..];
            if (saved.Count > 0) File.WriteAllText(TemplatePath, text, new System.Text.UTF8Encoding(bom));
            foreach (var item in saved) item.Initial = item.Code;
            var message = saved.Count == 0 ? "Nothing saved." : $"Saved {saved.Count} changed action(s) to {Path.GetFileName(TemplatePath)}.";
            if (skipped.Count > 0) message += " Not saved (the file's code differs from what the run used, e.g. a value was filled in): " + string.Join("; ", skipped) + ". Copy that code by hand.";
            return Say(message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Say("Not saved: " + ex.Message); }
    }

    private void UsePicked(StepThroughItem item, string? arg)
    {
        if (_picked?.Choices is not { } choices || _picked.Locator is null || !int.TryParse(arg, out var at) || at < 0 || at >= choices.Count) return;
        if (item.LocatorText is null) { item.Log.Add("This action has no locator to replace; edit the code instead."); return; }
        var code = _picked.WithChoice(choices[at]).Locator!.Code;
        var position = item.Code.IndexOf(item.LocatorText, StringComparison.Ordinal);
        if (position < 0) return;
        item.Code = item.Code[..position] + code + item.Code[(position + item.LocatorText.Length)..];
        item.LocatorText = code;
        item.Log.Add("Locator changed to: " + code);
        lock (_lock) { _picked = null; }
    }

    private void Note(string text) { lock (_lock) { _notes.Add(text); } }

    private void DrainCommands() { while (_commands.Reader.TryRead(out _)) { } }   // a stop is not lost: it is held by _stopCts

    private async Task<(string Name, string? Arg)> WaitForCommandAsync(CancellationToken cancellationToken, Func<Task>? every = null)
    {
        var started = DateTime.UtcNow;
        var lastTick = DateTime.UtcNow;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_commands.Reader.TryRead(out var command)) return command;
            if (_browser is { IsConnected: false }) throw new OperationCanceledException("The browser was closed during the step-through run.");
            if (DateTime.UtcNow - started > _idle) throw new TimeoutException($"The step-through run waited {_idle.TotalMinutes:0} minutes for a button; the step was ended.");
            if (every is not null && DateTime.UtcNow - lastTick > TimeSpan.FromMilliseconds(1500)) { lastTick = DateTime.UtcNow; try { await every(); } catch (Exception ex) when (ex is not OperationCanceledException) { } }
            await Task.Delay(100, cancellationToken);
        }
    }

    // ---------------------------------------------------------------- what an action will do
    private async Task PreviewAsync(StepThroughItem item, CancellationToken cancellationToken)
    {
        item.Log.RemoveAll(l => l.StartsWith("Finds ", StringComparison.Ordinal) || l.StartsWith("The chosen locator finds 0", StringComparison.Ordinal) || l.StartsWith("Cannot look", StringComparison.Ordinal));
        if (item.LocatorText is null || _state is null) return;
        try
        {
            var found = await _state.ContinueWithAsync<object?>(item.LocatorText, null, cancellationToken);
            if (found.ReturnValue is not ILocator locator) { item.Log.Add("Cannot look for the element: it is " + (found.ReturnValue?.GetType().Name ?? "nothing")); return; }
            var count = await locator.CountAsync();
            if (count == 0)
            {
                // another way saved with the recording may find it: the action will use that one when the chosen one finds nothing
                var other = await FirstOtherWayAsync(item, cancellationToken);
                item.Log.Add(other is null ? "Finds 0 elements now. The action waits for it to appear (and fails if it does not)." : $"The chosen locator finds 0 elements now, but another saved way finds 1: {other}. The action will use it when the chosen one still finds nothing.");
                return;
            }
            var info = await locator.First.EvaluateAsync<string>(Describe, null, new LocatorEvaluateOptions { Timeout = 2000 });
            item.Log.Add(count == 1 ? "Finds 1 element: " + info : $"Finds {count} elements, the first is: {info}. An action on several fails (strict mode): choose a more exact locator or add .First / .Nth(n).");
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { item.Log.Add("Cannot look for the element: " + FirstLines(ex.Message, 1)); }
    }

    private async Task<string?> FirstOtherWayAsync(StepThroughItem item, CancellationToken cancellationToken)
    {
        var changed = BrowserCode.WithFallbacks(item.Code);
        if (changed == item.Code) return null;
        var (statement, choices) = BrowserCode.SplitChoices(item.Code);
        var primary = LocatorExpression(statement);
        foreach (var choice in choices ?? [])
        {
            if (choice.Count != 1 || choice.Locator.Value == primary || !changed.Contains(choice.Locator.Value, StringComparison.Ordinal)) continue;
            try
            {
                var found = await _state!.ContinueWithAsync<object?>(choice.Locator.Value, null, cancellationToken);
                if (found.ReturnValue is ILocator locator && await locator.CountAsync() > 0) return choice.Label;
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
        }
        return null;
    }

    private async Task ClearHighlightAsync(StepThroughItem item)
    {
        if (item.LocatorText is null || _state is null) return;
        try
        {
            var found = await _state.ContinueWithAsync<object?>(item.LocatorText);
            if (found.ReturnValue is ILocator locator && await locator.CountAsync() > 0)
                await locator.First.EvaluateAsync("e => { if (e.dataset.tstPrev !== undefined) { e.style.outline = e.dataset.tstPrev; delete e.dataset.tstPrev; } }", null, new LocatorEvaluateOptions { Timeout = 1000 });
        }
        catch (Exception) { }
    }

    /// <summary>Runs in the page for the element: draws a frame around it and scrolls it into view; returns a short description of the element.</summary>
    private const string Describe = """
        e => {
          if (e.dataset.tstPrev === undefined) e.dataset.tstPrev = e.style.outline;
          e.style.outline = '3px solid #ff9f1c'; e.style.outlineOffset = '2px';
          try { e.scrollIntoView({ block: 'center', inline: 'center' }); } catch (x) {}
          const a = n => e.getAttribute(n);
          let s = '<' + e.tagName.toLowerCase();
          for (const n of ['id', 'name', 'type', 'class', 'title', 'aria-label', 'href']) { const v = a(n); if (v) s += ' ' + n + '="' + (v.length > 40 ? v.slice(0, 37) + '…' : v) + '"'; }
          s += '>';
          const t = (e.innerText || e.value || '').trim().replace(/\s+/g, ' '); if (t) s += ' "' + (t.length > 40 ? t.slice(0, 37) + '…' : t) + '"';
          return s;
        }
        """;

    private static string FirstLines(string text, int lines) => string.Join(" ", text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(lines));

    // ---------------------------------------------------------------- the panel in the page
    public const string OverlayScript = """
        (() => {
          if (window.top !== window || window.__tstDbgOn) return; window.__tstDbgOn = true;
          const mk = (tag, css, text) => { const n = document.createElement(tag); if (css) n.style.cssText = css; if (text !== undefined) n.textContent = text; return n; };
          const cmd = (name, arg) => { try { window.__tstDbgCmd(JSON.stringify({ name, arg: arg === undefined ? null : arg })); } catch (e) {} };
          const icons = { pending: '○', done: '✓', failed: '✗', skipped: '↷' }, colours = { pending: '#9fb3c8', done: '#6fcf97', failed: '#ff6b6b', skipped: '#c9a227' };
          let host = null, els = null, last = '', lastKey = '', hidden = false;
          const build = () => {
            if (!document.documentElement) return false;
            host = mk('div', 'all:initial;position:fixed;right:0;bottom:0;width:0;height:0;z-index:2147483646'); host.setAttribute('data-tst-panel', '');
            const root = host.attachShadow({ mode: window.__tstDbgOpen ? 'open' : 'closed' });   // open only when a test asks, so it can press the buttons
            const panel = mk('div', 'position:fixed;right:10px;bottom:10px;width:400px;max-height:74vh;overflow:auto;box-sizing:border-box;background:#0f1b2d;color:#e3edf9;border:1px solid #2f5b8f;border-radius:10px;box-shadow:0 6px 24px rgba(0,0,0,.5);font:12px/1.45 system-ui,Segoe UI,sans-serif;padding:8px');
            const head = mk('div', 'display:flex;align-items:center;gap:8px;margin-bottom:6px');
            const title = mk('div', 'flex:1;font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis');
            const fold = mk('div', 'cursor:pointer;padding:0 6px;color:#9fb3c8', '–');
            const help = mk('div', 'cursor:pointer;padding:0 6px;color:#9fb3c8;border:1px solid #33557f;border-radius:50%;font-weight:700', '?');
            help.title = 'What the buttons do';
            head.append(title, help, fold);
            head.style.cursor = 'move'; title.style.userSelect = 'none';
            const body = mk('div', '');
            const list = mk('div', 'max-height:150px;overflow:auto;border:1px solid #223a5a;border-radius:6px;padding:2px;margin-bottom:6px');
            const log = mk('div', 'white-space:pre-wrap;word-break:break-word;background:#0a1322;border-radius:6px;padding:6px;min-height:34px;max-height:110px;overflow:auto;margin-bottom:6px;color:#cfe0f3');
            const code = mk('textarea', 'width:100%;box-sizing:border-box;height:62px;background:#0a1322;color:#e3edf9;border:1px solid #223a5a;border-radius:6px;font:11px/1.4 Consolas,monospace;padding:4px;resize:vertical');
            code.spellcheck = false;
            const picks = mk('div', 'margin:4px 0');
            const row = mk('div', 'display:flex;flex-wrap:wrap;gap:6px;margin-top:6px');
            const btn = {};
            const add = (key, label, primary) => { const b = mk('button', 'cursor:pointer;border-radius:6px;padding:4px 10px;border:1px solid ' + (primary ? '#3b82f6' : '#33557f') + ';background:' + (primary ? '#2563eb' : '#16263d') + ';color:#fff;font:inherit', label); b.onclick = () => click(key); btn[key] = b; row.append(b); };
            add('next', '▶ Next', true); add('runall', 'Run to end'); add('skip', 'Skip'); add('retry', '↻ Retry'); add('pick', '⌖ Pick element'); add('edit', 'Apply code'); add('save', '💾 Save changes to the Template'); add('snapshot', '📸 Snapshot'); add('copysnap', '📋 Copy snapshot'); add('stop', '■ Stop'); add('close', 'Close', true); add('closefail', 'Close · failed'); add('continue', 'Go to next step ▶', true);
            const helpBox = mk('div', 'display:none;background:#0a1322;border:1px solid #223a5a;border-radius:6px;padding:6px;margin-bottom:6px;color:#cfe0f3;white-space:pre-wrap', [
              '▶ Next: run this step, then stop at the next one.', 'Run to end: run all the remaining steps without stopping.', 'Skip: leave this step out and go on.',
              '↻ Retry / Try again: run the same step once more.', '⌖ Pick element: click the right element on the page to replace the step\'s locator.',
              'Apply code: use the code you edited in the box below for this step (then press Next or Retry).', '💾 Save changes to the Template: keep your changes for later runs.',
              '📸 Snapshot: save what the browser shows now (needs the diagnostic log).', '📋 Copy snapshot: copy that text to paste it into a message.', '■ Stop: end the run.  Close: end the step when all is done.',
              'Drag the title bar to move this panel.'].join('\n'));
            help.onclick = () => { helpBox.style.display = helpBox.style.display === 'none' ? '' : 'none'; };
            body.append(helpBox, list, log, code, picks, row);
            panel.append(head, body); root.append(panel);
            // move the panel by its title bar (it starts at the bottom right corner)
            head.onmousedown = e => {
              if (e.target === fold || e.target === help || e.button !== 0) return;
              const r = panel.getBoundingClientRect(), dx = e.clientX - r.left, dy = e.clientY - r.top;
              panel.style.right = 'auto'; panel.style.bottom = 'auto'; panel.style.left = r.left + 'px'; panel.style.top = r.top + 'px';
              const cover = mk('div', 'position:fixed;inset:0;z-index:1;cursor:move'); root.append(cover);
              const move = ev => { panel.style.left = Math.max(0, Math.min(innerWidth - 60, ev.clientX - dx)) + 'px'; panel.style.top = Math.max(0, Math.min(innerHeight - 30, ev.clientY - dy)) + 'px'; };
              const up = () => { cover.remove(); removeEventListener('mousemove', move, true); removeEventListener('mouseup', up, true); };
              addEventListener('mousemove', move, true); addEventListener('mouseup', up, true); e.preventDefault();
            };
            fold.onclick = () => { hidden = !hidden; body.style.display = hidden ? 'none' : ''; fold.textContent = hidden ? '+' : '–'; };
            els = { panel, help, title, list, log, code, picks, btn, body };
            document.documentElement.appendChild(host);
            return true;
          };
          let pendingState = null, pendingAt = 0, lastError = '';   // after a button that moves the run on, every button waits (is grey) until the run has answered
          const click = key => {
            if (['next', 'runall', 'skip', 'retry', 'edit'].includes(key) && els) { pendingState = last; pendingAt = Date.now(); for (const k of ['next', 'runall', 'skip', 'retry', 'pick', 'edit']) { els.btn[k].disabled = true; els.btn[k].style.opacity = '.35'; } }
            if (key === 'edit') cmd('edit', els.code.value);
            else if (key === 'pick') { cmd('pick'); try { window.__tstHook.setMode('pick'); } catch (e) {} }
            else cmd(key);
          };
          const render = st => {
            els.title.textContent = (st.passive ? '● ' : '▶ Step through: ') + st.title + (st.row ? '  ·  ' + st.row : '');
            els.list.textContent = '';
            for (const it of st.items) {
              const r = mk('div', 'padding:1px 4px;border-radius:4px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;color:' + colours[it.status] + (it.n === st.current ? ';background:#1d3557;font-weight:600' : ''), icons[it.status] + ' ' + it.n + '. ' + it.title);
              els.list.append(r); if (it.n === st.current) setTimeout(() => { try { r.scrollIntoView({ block: 'nearest' }); } catch (e) {} }, 0);
            }
            els.log.textContent = st.log.join('\n');
            els.log.scrollTop = els.log.scrollHeight;
            const key = st.current + '|' + st.mode + '|' + st.code;
            if (key !== lastKey) { lastKey = key; els.code.value = st.code; }
            els.btn.copysnap.onclick = async () => {
              try { const t = await window.__tstDbgText(); const ta = document.createElement('textarea'); ta.value = t; ta.style.cssText = 'position:fixed;top:0;left:0;opacity:0'; document.documentElement.appendChild(ta); ta.select(); document.execCommand('copy'); ta.remove(); els.log.textContent = 'The snapshot text is copied: paste it into a message.'; } catch (e) { els.log.textContent = 'Could not copy: ' + e; }
            };
            const on = (k, v) => { els.btn[k].disabled = !v; els.btn[k].style.opacity = v ? '1' : '.35'; els.btn[k].style.cursor = v ? 'pointer' : 'not-allowed'; els.btn[k].style.filter = v ? '' : 'grayscale(1)'; els.btn[k].style.display = ''; };
            const m = st.mode, idle = m === 'ready' || m === 'failed';
            on('next', idle); on('runall', idle); on('skip', idle); on('retry', m === 'failed'); on('snapshot', idle || m === 'finished'); on('copysnap', !!st.snapshot); on('pick', idle); on('edit', idle); on('save', (idle || m === 'finished') && st.changes > 0 && st.canSave); els.btn.save.style.display = st.changes > 0 && st.canSave ? '' : 'none'; els.btn.save.textContent = '💾 Save ' + st.changes + ' changed to the Template'; on('stop', m !== 'finished'); on('close', m === 'finished');
            if (!st.canSnap) { els.btn.snapshot.style.display = 'none'; els.btn.copysnap.style.display = 'none'; }   // no diagnostic log: nothing to take
            if (st.assertsOnly && m === 'ready') { els.btn.pick.style.display = 'none'; els.btn.edit.style.display = 'none'; }   // the pause after a check only listens for next/skip/retry/run/stop/snapshot/save
            els.btn.next.textContent = m === 'failed' ? '▶ Try again' : '▶ Next';
            els.btn.retry.style.display = 'none';
            els.btn.close.style.display = m === 'finished' ? '' : 'none';
            els.btn.close.textContent = st.shares ? 'Close browser · passed' : 'Close · passed';
            els.btn.closefail.style.display = m === 'finished' ? '' : 'none'; els.btn.closefail.textContent = st.shares ? 'Close browser · failed' : 'Close · failed'; els.btn.closefail.style.background = '#8a1f1f';
            els.btn.close.style.background = st.shares ? '#16263d' : '#2563eb';
            els.btn.continue.style.display = m === 'finished' && st.shares ? '' : 'none';
            els.code.disabled = !idle;
            els.picks.textContent = '';
            st.picks.forEach((p, i) => { const b = mk('div', 'cursor:pointer;padding:2px 6px;border-radius:4px;background:#16263d;margin:2px 0;color:#9ad1ff', 'Use: ' + p); b.onclick = () => cmd('use', String(i)); els.picks.append(b); });
            if (st.passive) { for (const k of Object.keys(els.btn)) els.btn[k].style.display = 'none'; els.code.style.display = 'none'; els.picks.style.display = 'none'; els.help.style.display = 'none'; }
          };
          const tick = async () => {
            try {
              if (!host) { if (!build()) { setTimeout(tick, 100); return; } }
              if (!host.isConnected && document.documentElement) document.documentElement.appendChild(host);
              const s = await window.__tstDbgState();
              if (s !== last) { last = s; pendingState = null; render(JSON.parse(s)); }
              else if (pendingState !== null && Date.now() - pendingAt > 3000) { pendingState = null; render(JSON.parse(last)); }   // the run did not answer: the buttons come back
            } catch (e) { lastError = String(e && e.stack || e).slice(0, 300); }
            setTimeout(tick, 150);
          };
          tick();
          window.__tstDbg = {
            // for tests: where a button is, and what the panel says
            button: name => { const b = els && els.btn[name]; if (!b) return null; const r = b.getBoundingClientRect(); return { x: r.x + r.width / 2, y: r.y + r.height / 2, disabled: b.disabled, visible: b.style.display !== 'none' && r.width > 0 }; },
            title: () => els ? els.title.textContent : '', state: () => last.slice(0, 120), pending: () => pendingState === null ? 'none' : 'pending', error: () => lastError,
            log: () => els ? els.log.textContent : '', code: () => els ? els.code.value : '', list: () => els ? els.list.textContent : '', setCode: v => { els.code.value = v; },
          };
        })();
        """;
}
