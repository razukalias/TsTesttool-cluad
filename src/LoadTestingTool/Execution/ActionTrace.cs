using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace LoadTestingTool.Execution;

/// <summary>One action (statement) of a Browser or Desktop script as a run did it: <c>passed</c>, <c>failed</c> or <c>notrun</c>.</summary>
public sealed record StepAction(int Number, string Name, string Code, string Status, long Ms, string Error);

/// <summary>The <c>Mark(n);</c> lines a run puts before each action tell which action runs now and when it started.</summary>
public sealed class ActionMarks
{
    private readonly List<(int Index, long Stamp)> _marks = [];
    public void Add(int index) { lock (_marks) _marks.Add((index, Stopwatch.GetTimestamp())); }
    public List<(int Index, long Stamp)> Snapshot() { lock (_marks) return [.. _marks]; }
}

/// <summary>Cuts a script into its actions, marks them for a run, and turns the marks into the pass/fail list that the report shows.</summary>
public static class ActionTrace
{
    /// <summary>
    /// The script with a <c>Mark(n);</c> line (and the action's name, <c>At("name");</c>, when it has one) before each action, and the actions as the person knows them.
    /// <paramref name="shown"/> is the script before any rewriting (fallbacks), so the list shows the code as it was recorded. Returns the script unchanged when it cannot be cut.
    /// </summary>
    public static (string Script, List<StepAction> Actions) Prepare(string shown, string toRun, bool pictures = false) => Prepare(shown, toRun, pictures, timing: false, retries: 0);

    /// <param name="timing">Also the waits and retries of a Browser step: after each action (but the last) <c>await After(n, own);</c>, the action's own wait or the step's Pause between actions;
    /// an action with retries (its own, or <paramref name="retries"/> of the step) is wrapped in <c>Try(n, …)</c>.</param>
    public static (string Script, List<StepAction> Actions) Prepare(string shown, string toRun, bool pictures, bool timing, int retries)
    {
        List<StepThroughItem> display, running;
        try { display = BrowserStepThrough.Split(shown).Items; running = BrowserStepThrough.Split(toRun).Items; }
        catch (Exception) { return (toRun, []); }
        if (running.Count == 0) return (toRun, []);
        var source = display.Count == running.Count ? display : running;
        var actions = source.Select((item, i) => new StepAction(i + 1, BrowserCode.SplitName(item.Code).Name, item.Code, "notrun", 0, string.Empty)).ToList();
        var text = new StringBuilder();
        var cursor = 0;
        for (var i = 0; i < running.Count; i++)
        {
            var at = toRun.IndexOf(running[i].Code, cursor, StringComparison.Ordinal);
            if (at < 0) return (toRun, actions);   // cannot place the marks: run as it is, the list has no result
            text.Append(toRun, cursor, at - cursor);
            text.Append($"Mark({i});{Environment.NewLine}");
            if (pictures) text.Append($"await Picture({i});{Environment.NewLine}");
            var name = BrowserCode.SplitName(running[i].Code).Name;
            if (name.Length > 0) text.Append($"At({BrowserCode.Literal(name)});{Environment.NewLine}");
            var code = running[i].Code;
            if (timing)
            {
                var (ownWait, ownRetry) = ActionSettings.Of(code);
                if ((ownRetry ?? retries) > 0 && ActionSettings.WithRetry(code, i, ownRetry ?? -1) is { } wrapped) code = wrapped;
                text.Append(code);
                if (i < running.Count - 1) text.Append($"{Environment.NewLine}await After({i}, {ownWait ?? -1});");
            }
            else text.Append(code);
            cursor = at + running[i].Code.Length;
        }
        text.Append(toRun, cursor, toRun.Length - cursor);
        return (text.ToString(), actions);
    }

    /// <summary>What happened to each action: the ones before the last mark passed, the last one passed when the step did and failed when it did not, the rest did not run.</summary>
    public static List<StepAction> Build(IReadOnlyList<StepAction> actions, ActionMarks marks, bool succeeded, string error)
    {
        var seen = marks.Snapshot();
        var end = Stopwatch.GetTimestamp();
        var result = new List<StepAction>(actions.Count);
        foreach (var action in actions)
        {
            var at = seen.FindIndex(m => m.Index == action.Number - 1);
            if (at < 0) { result.Add(action with { Status = "notrun" }); continue; }
            var last = seen.FindLastIndex(m => m.Index == action.Number - 1) == seen.Count - 1;
            var next = at + 1 < seen.Count ? seen[at + 1].Stamp : end;
            var ms = (long)Stopwatch.GetElapsedTime(seen[at].Stamp, next).TotalMilliseconds;
            result.Add(last && !succeeded ? action with { Status = "failed", Ms = ms, Error = error } : action with { Status = "passed", Ms = ms });
        }
        return result;
    }

    /// <summary>"Action 3 of 7 (page.WaitForPopupAsync…)": which action failed, for the start of the error. Empty when none failed or the action has a name (the caller says the name).</summary>
    public static string FailedLabel(IReadOnlyList<StepAction> actions)
    {
        var failed = actions.FirstOrDefault(a => a.Status == "failed");
        return failed is null ? string.Empty : $"Action {failed.Number} of {actions.Count} ({Short(failed.Code)}): ";
    }

    /// <summary>The tab (0 is the first page) the action that was running last works in: the highest <c>pageN</c> its code names (<c>page2</c> is tab 1); 0 when it names none.</summary>
    public static int LastActionTab(IReadOnlyList<StepAction> actions, ActionMarks marks)
    {
        var seen = marks.Snapshot();
        if (seen.Count == 0) return 0;
        var action = actions.FirstOrDefault(a => a.Number - 1 == seen[^1].Index);
        if (action is null) return 0;
        return TabOf(action.Code);
    }

    /// <summary>The tab (0 is the first page) one action's code works in: the highest <c>pageN</c> it names (<c>page2</c> is tab 1); 0 when it names none.</summary>
    public static int TabOf(string code)
    {
        var best = 0;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(code, @"\bpage(\d+)\b"))
            if (int.TryParse(m.Groups[1].Value, out var n) && n >= 2) best = Math.Max(best, n - 1);
        return best;
    }

    public static string Short(string code)
    {
        var line = code.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("//")) ?? code.Trim();
        if (line.StartsWith("await ", StringComparison.Ordinal)) line = line[6..];
        return line.Length > 80 ? line[..77] + "…" : line;
    }

    /// <summary>The list as lines for the step's log (one JSON object per line), read back by <see cref="Parse"/>.</summary>
    public static string Format(IReadOnlyList<StepAction> actions)
        => string.Join("\n", actions.Select(a => JsonSerializer.Serialize(new { n = a.Number, name = a.Name, status = a.Status, ms = a.Ms, code = a.Code, error = a.Error })));

    public static List<StepAction> Parse(string text)
    {
        var list = new List<StepAction>();
        foreach (var line in text.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith('{')))
        {
            try
            {
                using var doc = JsonDocument.Parse(line); var r = doc.RootElement;
                list.Add(new StepAction(r.GetProperty("n").GetInt32(), r.GetProperty("name").GetString() ?? "", r.GetProperty("code").GetString() ?? "", r.GetProperty("status").GetString() ?? "notrun", r.GetProperty("ms").GetInt64(), r.GetProperty("error").GetString() ?? ""));
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
        }
        return list;
    }
}
