using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace LoadTestingTool.Execution;

/// <summary>
/// An action's own wait and retry, kept in the script as a comment line above it: <c>// tst-action: wait=0 retry=2</c>.
/// Empty (no number) means the step's setting: Pause between actions, Retry a failed action.
/// </summary>
public static partial class ActionSettings
{
    public const string Marker = "// tst-action:";

    public static (int? Wait, int? Retry) Of(string code)
    {
        foreach (var line in code.Split('\n'))
        {
            var text = line.Trim();
            if (!text.StartsWith(Marker, StringComparison.Ordinal)) continue;
            int? Read(string name) => Regex.Match(text, $@"\b{name}\s*=\s*(\d+)") is { Success: true } m && int.TryParse(m.Groups[1].Value, out var n) ? Math.Min(n, 3_600_000) : null;
            return (Read("wait"), Read("retry"));
        }
        return (null, null);
    }

    /// <summary>The comment line for an action, or null when it uses the step's settings.</summary>
    public static string? Line(int? wait, int? retry)
    {
        var parts = new List<string>();
        if (wait is { } w) parts.Add($"wait={Math.Max(0, w)}");
        if (retry is { } r) parts.Add($"retry={Math.Max(0, r)}");
        return parts.Count == 0 ? null : $"{Marker} {string.Join(" ", parts)}";
    }

    /// <summary>The statement without the marker line (the other comment lines stay).</summary>
    public static (string Statement, int? Wait, int? Retry) Split(string statement)
    {
        var (wait, retry) = Of(statement);
        var lines = statement.Split('\n').Where(l => !l.TrimStart().StartsWith(Marker, StringComparison.Ordinal));
        return (string.Join("\n", lines).Trim(), wait, retry);
    }

    /// <summary>
    /// The statement made to try again when it fails before it did anything: <c>await Try(n, tries, async () =&gt; { … });</c>,
    /// or <c>var x = await Try(n, tries, async () =&gt; await …);</c>. Other statements (if, loops, declarations without await) are left as they are (null).
    /// </summary>
    public static string? WithRetry(string code, int index, int retries)
    {
        var lines = code.Split('\n');
        var lead = lines.TakeWhile(l => l.TrimStart().StartsWith("//", StringComparison.Ordinal)).ToList();
        var statement = string.Join("\n", lines.Skip(lead.Count)).Trim();
        if (!statement.EndsWith(';')) return null;
        var head = lead.Count == 0 ? string.Empty : string.Join("\n", lead) + "\n";
        var body = statement[..^1].TrimEnd();
        if (Declaration().Match(body) is { Success: true } d)
            return $"{head}var {d.Groups[1].Value} = await Try({index}, {retries}, async () => await {d.Groups[2].Value});";
        if (body.StartsWith("await ", StringComparison.Ordinal) && !body.StartsWith("await using", StringComparison.Ordinal) && !body.StartsWith("await foreach", StringComparison.Ordinal))
            return $"{head}await Try({index}, {retries}, async () => {{ {statement} }});";
        return null;
    }

    /// <summary>
    /// The time limit of a whole step whose actions may wait and be tried again: each action may take the step's Timeout once per try, plus the waits after the actions and before retries.
    /// Without retries or waits it is just the Timeout, as before.
    /// </summary>
    public static TimeSpan StepLimit(string script, int timeoutSeconds, int pauseMs, int retries, int retryWaitMs, int settleMs = 0)
    {
        pauseMs = Math.Max(0, pauseMs) + Math.Max(0, settleMs);   // the settling may take up to its limit after each action
        var own = Regex.Matches(script, @"tst-action:[^\n]*").Select(m => Of(m.Value)).ToList();
        var mostTries = 1 + Math.Max(Math.Max(0, retries), own.Select(o => o.Retry ?? 0).DefaultIfEmpty(0).Max());
        int count;
        try { count = BrowserStepThrough.Split(script).Items.Count; } catch (Exception) { count = 0; }
        var waits = (long)Math.Max(0, pauseMs) * Math.Max(0, count - own.Count(o => o.Wait is not null)) + own.Sum(o => (long)(o.Wait ?? 0));
        var retryWaits = (long)Math.Max(0, retryWaitMs) * (mostTries - 1) * Math.Max(1, count);
        return mostTries == 1 && waits == 0 ? TimeSpan.FromSeconds(timeoutSeconds)
            : TimeSpan.FromSeconds((double)timeoutSeconds * mostTries) + TimeSpan.FromMilliseconds(waits + (mostTries > 1 ? retryWaits : 0));
    }

    [GeneratedRegex(@"^var\s+([A-Za-z_]\w*)\s*=\s*await\s+(.+)$", RegexOptions.Singleline)]
    private static partial Regex Declaration();
}

/// <summary>Which failures may be tried again: only those where the action did not do anything yet.</summary>
public static class ActionRetry
{
    /// <summary>
    /// True when the action failed before it acted: the element was not there, not visible, covered or not ready, or a check did not hold yet.
    /// False when it may have acted already (Playwright's log says it performed the action, or it was waiting for what the action should cause, such as a popup or a download):
    /// trying that again could click "Save" twice. Errors that are not the browser's (a script's own exception, a stop) are not tried again either.
    /// </summary>
    public static bool BeforeActing(Exception ex)
    {
        if (ex is OperationCanceledException) return false;
        if (ex is not (PlaywrightException or TimeoutException)) return false;
        var text = ex.Message;
        string[] acted = ["performing ", "action done", "waiting for event", "waiting for scheduled navigations", "navigated to", "Target page, context or browser has been closed", "Target closed"];
        return !acted.Any(a => text.Contains(a, StringComparison.OrdinalIgnoreCase));
    }
}

public sealed partial class BrowserGlobals
{
    /// <summary>The step's "Pause between actions" (ms): the wait after each action that has no wait of its own.</summary>
    public int ActionPauseMs { get; set; }
    /// <summary>The step's "Retry a failed action": how many more tries an action without its own number gets.</summary>
    public int RetryActions { get; set; }
    /// <summary>The wait before trying an action again (ms).</summary>
    public int RetryActionWaitMs { get; set; } = 1000;
    /// <summary>"Action 5 passed on try 2 of 3" lines, for the step's result.</summary>
    public List<string> RetryNotes { get; } = [];

    /// <summary>The wait after action <paramref name="index"/>: its own (<paramref name="own"/> ≥ 0) or the step's Pause between actions.</summary>
    /// <summary>The wait after action <paramref name="index"/>: its own (<paramref name="own"/> ≥ 0) replaces everything; otherwise the page is let settle (when the step says so) and then the step's Pause between actions.</summary>
    public async Task After(int index, int own = -1)
    {
        if (own >= 0) { if (own > 0) await Task.Delay(own, Cancel); return; }
        await SettleAfter(index);
        if (ActionPauseMs > 0) await Task.Delay(ActionPauseMs, Cancel);
    }

    public Task Try(int index, int retries, Func<Task> action) => Try<object?>(index, retries, async () => { await action(); return null; });

    /// <summary>Runs an action, and when it fails before it did anything, tries it again up to <paramref name="retries"/> more times (<paramref name="retries"/> &lt; 0: the step's setting).</summary>
    public async Task<T> Try<T>(int index, int retries, Func<Task<T>> action)
    {
        var more = retries >= 0 ? retries : RetryActions;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var value = await action();
                if (attempt > 1) lock (RetryNotes) RetryNotes.Add($"Action {index + 1} passed on try {attempt} of {more + 1}.");
                return value;
            }
            catch (Exception ex) when (attempt <= more && ActionRetry.BeforeActing(ex) && !Cancel.IsCancellationRequested)
            {
                lock (RetryNotes) RetryNotes.Add($"Action {index + 1} failed on try {attempt} ({FirstLine(ex.Message)}); trying again.");
                if (RetryActionWaitMs > 0) await Task.Delay(RetryActionWaitMs, Cancel);
            }
        }
        static string FirstLine(string text) { var line = text.Split('\n')[0].Trim(); return line.Length > 160 ? line[..160] + "…" : line; }
    }
}
