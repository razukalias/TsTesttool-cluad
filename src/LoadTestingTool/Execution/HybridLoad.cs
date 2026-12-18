using System.Text.Json.Nodes;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LoadTestingTool.Domain;
using LoadTestingTool.Execution.WebFlow;

namespace LoadTestingTool.Execution;

/// <summary>What the browser user's run sent (a HAR) and when each of its actions began: filled by the Browser step for the hybrid load.</summary>
public sealed class HybridCapture
{
    public string Har { get; set; } = string.Empty;
    /// <summary>Every request the browser sent, in order, with the action that was running then (waits and checks do not send requests: the one before them).</summary>
    public List<(string Method, string Url, string Action)> Sent { get; } = [];
    /// <summary>The answers to the page's own calls (fetch, XMLHttpRequest), taken on the way in: the recording loses one when the page goes on at once (a save that
    /// answers {"id":4711} and then opens the new case), and that answer is where the new id comes from.</summary>
    public List<(string Method, string Url, string Body)> Answers { get; } = [];
    /// <summary>The raw body of every multipart upload the browser sent (the HAR keeps no body for one).</summary>
    public List<(string Method, string Url, string ContentType, byte[] Data)> Uploads { get; } = [];
}

/// <summary>
/// The hybrid load of one Browser step: the first data row runs the real browser every round (it measures and checks), every other row sends the
/// requests that browser sent, as a WebFlow, with its own row values. The requests come from the browser's first round of this run, or (so the load
/// users need not wait) from the last run's, saved next to the template, as long as the script has not changed since.
/// </summary>
public static class HybridLoad
{
    private sealed class Hub
    {
        public string? Owner;
        public WebFlowDefinition? Flow;
        public string? Problem;
        public readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Refreshed;
        /// <summary>The rows that run a lite browser (HybridBrowserUsers above 1).</summary>
        public readonly HashSet<string> LiteRows = new(StringComparer.OrdinalIgnoreCase);
    }

    private static readonly ConcurrentDictionary<string, Hub> Hubs = new(StringComparer.OrdinalIgnoreCase);

    public static void Clear() => Hubs.Clear();

    /// <summary>
    /// The action that is running now, by the marks the run put before each action: the last one that is not a wait or a check (a click's request
    /// often leaves after the next line, a wait, has begun). Its name, or its code shortened when it has none.
    /// </summary>
    public static string ActionAt(IReadOnlyList<StepAction> actions, IReadOnlyList<(int Index, long Stamp)> marks)
    {
        for (var i = marks.Count - 1; i >= 0; i--)
        {
            var index = marks[i].Index;
            if (index < 0 || index >= actions.Count) continue;
            var code = actions[index].Code;
            if (System.Text.RegularExpressions.Regex.IsMatch(code, @"\bWaitFor\w*Async\b|Assertions\.Expect|\bExpect\w*\(|\bCheck\(|\bCapture\(|\bTimed\(|\bPageSpeed\(|\bCheckAccessibility\(") && !code.Contains("ClickAsync", StringComparison.Ordinal)) continue;
            if (actions[index].Name.Length > 0) return actions[index].Name;
            var go = System.Text.RegularExpressions.Regex.Match(code, @"GotoAsync\(\s*\$?""([^""]+)""");
            if (go.Success) return "Open " + (Uri.TryCreate(go.Groups[1].Value, UriKind.Absolute, out var uri) ? uri.AbsolutePath : go.Groups[1].Value);
            return ActionTrace.Short(code);
        }
        return string.Empty;
    }

    public static bool Wanted(BrowserStepOptions options) => options.HybridLoad.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase);

    /// <summary>"Shop · D1" → "D1": the data row of a row label (its iterations count as the same user).</summary>
    private static string RowOf(string rowLabel) => rowLabel.Contains(" · ", StringComparison.Ordinal) ? rowLabel[(rowLabel.LastIndexOf(" · ", StringComparison.Ordinal) + 3)..] : rowLabel;

    private static string TestcaseOf(string rowLabel) => rowLabel.Contains(" · ", StringComparison.Ordinal) ? rowLabel[..rowLabel.LastIndexOf(" · ", StringComparison.Ordinal)] : string.Empty;

    /// <summary>Where the requests are kept between runs: next to the template (login.cs → login.hybrid.json), else in Templates under the step's name.</summary>
    public static string SavedPath(StepExecutionRequest request)
        => !string.IsNullOrWhiteSpace(request.TemplatePath)
            ? Path.Combine(Path.GetDirectoryName(request.TemplatePath) ?? ".", Path.GetFileNameWithoutExtension(request.TemplatePath) + ".hybrid.json")
            : Path.Combine(request.WorkspaceRoot, "Templates", string.Concat(request.Step.StepName.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_')) + ".hybrid.json");

    public static string ScriptHash(string script) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(script.Replace("\r\n", "\n").Trim())))[..16];

    /// <summary>Runs the step as the browser user or as a load user.</summary>
    public static async Task<StepResult> RunAsync(StepExecutionRequest request, BrowserStepOptions options, Func<BrowserStepOptions, Task<StepResult>> runBrowser)
    {
        var key = $"{TestcaseOf(request.RowLabel)}\u001F{request.Step.StepName}\u001F{request.Environment}";
        var hub = Hubs.GetOrAdd(key, _ => new Hub());
        var row = RowOf(request.RowLabel);
        var isBrowser = string.Equals(Interlocked.CompareExchange(ref hub.Owner, row, null) ?? row, row, StringComparison.OrdinalIgnoreCase);
        if (isBrowser) return await AsBrowserAsync(request, options, hub, runBrowser);
        // "Browser users: 5": the next 4 rows run the script in a lite browser (the page's scripts run, values are fresh); the others send its requests
        bool lite;
        lock (hub.LiteRows) lite = hub.LiteRows.Contains(row) || (hub.LiteRows.Count < options.HybridBrowserUsers - 1 && hub.LiteRows.Add(row));
        if (!lite) return await AsLoadUserAsync(request, options, hub);
        var copy = JsonSerializer.Deserialize<BrowserStepOptions>(JsonSerializer.Serialize(options))!;
        copy.HybridLoad = "no"; copy.LiteBrowser = "yes"; copy.Capture = null;
        var result = await runBrowser(copy);
        result.Outputs["hybrid"] = "lite browser user";
        return result;
    }

    private static async Task<StepResult> AsBrowserAsync(StepExecutionRequest request, BrowserStepOptions options, Hub hub, Func<BrowserStepOptions, Task<StepResult>> runBrowser)
    {
        // the first round of the run records what the browser sends; later rounds only measure
        // Keep this recording: the browser user only measures, the load users use the saved file as it is
        var keep = options.HybridKeep.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase) && File.Exists(SavedPath(request));
        var capture = hub.Refreshed || keep ? null : new HybridCapture();
        var copy = JsonSerializer.Deserialize<BrowserStepOptions>(JsonSerializer.Serialize(options))!;
        copy.HybridLoad = "no"; copy.Capture = capture;
        StepResult result;
        try { result = await runBrowser(copy); }
        catch (Exception ex) { hub.Problem = ex.Message; hub.Ready.TrySetResult(); throw; }
        result.Outputs["hybrid"] = "browser user";
        if (capture is null) { if (keep) hub.Ready.TrySetResult(); return result; }
        hub.Refreshed = true;
        if (capture.Har.Length == 0)
        {
            hub.Problem = result.Succeeded ? "the browser user's run sent nothing that could be kept" : "the browser user's first round failed: " + result.ErrorMessage;
            hub.Ready.TrySetResult();
            return result;
        }
        try
        {
            var (flow, report) = Build(capture, request.Context.Snapshot(), options);
            flow.Source = ScriptHash(request.TemplateText);
            var path = SavedPath(request);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, flow.ToJson());
            // my changes go on the users' requests, not into the file: the file stays the recording, so View requests can show and undo them
            var (applied, notFound) = WebFlowChanges.Apply(flow, options.RequestChanges);
            report.AddRange(applied);
            foreach (var lost in notFound) report.Add($"my change to {lost.Method} {lost.Path} (#{lost.Nth}) found no such request in the new recording");
            hub.Flow = flow;
            result.Outputs["hybridRequests"] = flow.Requests.Count;
            result.Outputs["hybridFile"] = path;
            if (report.Count > 0) result.Checks.Add(new StepCheck("Hybrid load: values the load users cannot make", true, string.Empty, string.Join(" | ", report), string.Empty));
        }
        catch (Exception ex) { hub.Problem = "the browser's requests could not be turned into load requests: " + ex.Message; }
        hub.Ready.TrySetResult();
        return result;
    }

    private static async Task<StepResult> AsLoadUserAsync(StepExecutionRequest request, BrowserStepOptions options, Hub hub)
    {
        var flow = hub.Flow;
        if (flow is null)
        {
            // the last run's requests, when the script is still the same: the load starts at once
            var saved = SavedPath(request);
            if (File.Exists(saved))
            {
                try
                {
                    var old = WebFlowDefinition.Parse(File.ReadAllText(saved));
                    var keep = options.HybridKeep.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase);
                    var fresh = options.HybridStart.Trim().Equals("new recording", StringComparison.OrdinalIgnoreCase);
                    if (keep || (!fresh && old.Source == ScriptHash(request.TemplateText)))
                    {
                        ApplyFormulas(old, options.HybridFormulas); HybridNoiseFinder.LeaveOut(old, options.HybridLeaveOut); WebFlowChanges.Apply(old, options.RequestChanges);
                        flow = old;
                        lock (hub) hub.Flow ??= old;   // the browser user does not record when the recording is kept
                    }
                }
                catch (Exception ex) when (ex is IOException or JsonException) { }
            }
        }
        if (flow is null)
        {
            // the first run of this script: wait until the browser user has done its first round
            var wait = TimeSpan.FromMinutes(Math.Max(2, options.TimeoutSeconds * 4 / 60.0));
            var done = await Task.WhenAny(hub.Ready.Task, Task.Delay(wait, request.CancellationToken));
            flow = hub.Flow;
            if (flow is null)
                return new StepResult
                {
                    StepType = StepType.Browser, StepName = request.Step.StepName,
                    ErrorMessage = done == hub.Ready.Task ? $"Hybrid load: no requests for the load users, because {hub.Problem ?? "the browser user stopped"}." : $"Hybrid load: the browser user had not finished its first round after {wait.TotalMinutes:0} minutes.",
                };
        }
        // the pauses and sending again come from the step's Timing and checks (the same keys as a WebFlow step); the rest is the hybrid's own
        var timing = StepConfig.Read<WebFlowStepOptions>(new RequestStep { StepName = request.Step.StepName, StepType = StepType.WebFlow, StepConfig = string.IsNullOrWhiteSpace(request.Step.StepConfig) ? "{}" : request.Step.StepConfig });
        var webflow = new WebFlowStepOptions
        {
            AutoChecks = "yes", PageResources = options.HybridPageResources, Sla = options.HybridSla, StopOnError = "yes",
            Think = timing.Think, MaxThinkMs = timing.MaxThinkMs, WaitBetweenMs = timing.WaitBetweenMs, WaitBetweenMaxMs = timing.WaitBetweenMaxMs,
            RetryCount = timing.RetryCount, RetryWaitMs = timing.RetryWaitMs, RetryOn = timing.RetryOn, RequestTimeoutSeconds = timing.RequestTimeoutSeconds,
        };
        var step = new RequestStep
        {
            StepName = request.Step.StepName, StepType = StepType.WebFlow, StepConfig = JsonSerializer.Serialize(webflow), Enabled = request.Step.Enabled,
            TestcaseIndex = request.Step.TestcaseIndex, Testcase = request.Step.Testcase,
        };
        var result = await new WebFlowStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = step, Context = request.Context, WorkspaceRoot = request.WorkspaceRoot, TemplateText = flow.ToJson(), CancellationToken = request.CancellationToken,
            RowLabel = request.RowLabel, Environment = request.Environment,
        });
        result.Outputs["hybrid"] = "load user";
        // values found at the same place: their new patterns go into the shared requests and the file, so the next users and runs find them by pattern again
        if (result.Outputs.Remove(WebFlowStepExecutor.RepairsKey, out var repaired) && repaired is JsonArray repairs && repairs.Count > 0)
        {
            lock (hub)
            {
                var changed = 0;
                foreach (var repair in repairs.OfType<JsonObject>())
                {
                    var target = flow.Requests.FirstOrDefault(r => r.Name == (string?)repair["request"])?.Extract.FirstOrDefault(e => e.Name == (string?)repair["name"]);
                    if (target is null || target.Pattern == (string?)repair["pattern"]) continue;
                    target.From = (string?)repair["from"] ?? target.From; target.Pattern = (string?)repair["pattern"] ?? target.Pattern; changed++;
                }
                if (changed > 0)
                {
                    // into the file as recorded (without my changes and left-out requests): the same repairs, by request name
                    try
                    {
                        var file = WebFlowDefinition.Parse(File.ReadAllText(SavedPath(request)));
                        foreach (var repair in repairs.OfType<JsonObject>())
                            if (file.Requests.FirstOrDefault(r => r.Name == (string?)repair["request"])?.Extract.FirstOrDefault(e => e.Name == (string?)repair["name"]) is { } inFile)
                            { inFile.From = (string?)repair["from"] ?? inFile.From; inFile.Pattern = (string?)repair["pattern"] ?? inFile.Pattern; }
                        File.WriteAllText(SavedPath(request), file.ToJson());
                    }
                    catch (Exception ex) when (ex is IOException or JsonException) { }
                    result.Outputs["hybridRepaired"] = $"{changed} pattern(s) made again from a load user's answer and saved";
                }
            }
        }
        return result;
    }

    /// <summary>
    /// The load users' requests from what the browser sent: noise left out, values that travel from answer to request connected, the browser user's
    /// row values replaced by their columns (so every row signs in as its own user), and each request in the transaction of the action that sent it.
    /// </summary>
    /// <summary>
    /// The formulas of HybridFormulas ("ts = {{$now:yyyyMMddHHmmss}}", one per line): every request field of that name gets the formula instead of the
    /// browser's value, so each load user makes its own (a value the page's script computed). Returns what was changed.
    /// </summary>
    public static List<string> ApplyFormulas(WebFlowDefinition flow, string formulas)
    {
        var done = new List<string>();
        foreach (var line in (formulas ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = line.IndexOf('=');
            if (eq <= 0 || line.StartsWith('#')) continue;
            var name = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            var count = 0;
            foreach (var request in flow.Requests)
                foreach (var param in WebFlowParams.List(request).Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    if (param.Value == value) continue;
                    WebFlowParams.Replace(request, param, value); count++;
                }
            if (count > 0) done.Add($"formula {name} = {value}: {count} field(s)");
        }
        return done;
    }

    /// <summary>An answer the recording has no text for gets the one read while the browser ran (same method and address, in order).</summary>
    internal static void FillLostAnswers(List<WebFlowEntry> entries, HybridCapture capture)
    {
        List<(string Method, string Url, string Body)> answers;
        lock (capture.Answers) answers = capture.Answers.ToList();
        foreach (var entry in entries.Where(e => e.ResponseBody.Length == 0 && e.Status is >= 200 and < 300))
        {
            var at = answers.FindIndex(a => a.Method.Equals(entry.Request.Method, StringComparison.OrdinalIgnoreCase) && a.Url == entry.Request.Url);
            if (at < 0) continue;
            entry.ResponseBody = answers[at].Body;
            answers.RemoveAt(at);
        }
    }

    public static (WebFlowDefinition Flow, List<string> Report) Build(HybridCapture capture, IReadOnlyDictionary<string, object?> row, BrowserStepOptions options)
    {
        var entries = WebFlowHar.Parse(capture.Har);
        FillLostAnswers(entries, capture);
        // the row's own values (user name, owner …) become its columns below: a page that shows them ("Leak at anna") must not be where they come from
        var own = row.Where(r => r.Value is not null && !r.Key.Contains('.') && !r.Key.StartsWith('_'))
            .Select(r => Convert.ToString(r.Value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty).Where(v => v.Length >= 3);
        WebFlowHar.Correlate(entries, own);
        var sent = capture.Sent.ToList();
        foreach (var entry in entries.Where(e => e.Keep))
        {
            // the same request in the browser's own list (same method and address, the first not used yet) says which action sent it
            var at = sent.FindIndex(s => s.Method.Equals(entry.Request.Method, StringComparison.OrdinalIgnoreCase) && s.Url == entry.Request.Url);
            if (at < 0) continue;
            if (sent[at].Action.Length > 0) entry.Request.Transaction = sent[at].Action;
            sent.RemoveAt(at);
        }
        WebFlowHar.AttachUploads(entries, capture.Uploads);
        var flow = WebFlowHar.ToFlow(entries);
        var report = new List<string>();
        // the values of the browser user's row become their columns: row 2 then sends its own user name, order number …
        var values = row.Where(r => r.Value is not null && !r.Key.Contains('.') && !r.Key.StartsWith('_'))
            .Select(r => (Column: r.Key, Value: Convert.ToString(r.Value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty))
            .Where(v => v.Value.Length >= 3 && !(v.Value is "true" or "false" or "null") && !v.Value.Contains("{{", StringComparison.Ordinal))
            .OrderByDescending(v => v.Value.Length).ToList();
        foreach (var request in flow.Requests)
            foreach (var (column, value) in values)
            {
                var token = "{{" + column + "}}";
                string Swap(string text) => text.Replace(value, token, StringComparison.Ordinal).Replace(Uri.EscapeDataString(value), token, StringComparison.Ordinal).Replace(WebUtility.UrlEncode(value), token, StringComparison.Ordinal);
                request.Url = Swap(request.Url);
                if (request.Body is not null) request.Body = Swap(request.Body);
                foreach (var header in request.Headers.Keys.ToList()) request.Headers[header] = Swap(request.Headers[header]);
                if (!string.IsNullOrEmpty(request.ExpectText)) request.ExpectText = request.ExpectText.Replace(value, token, StringComparison.Ordinal);   // "Orders of anna" → "Orders of {{user}}"
            }
        if (HybridNoiseFinder.LeaveOut(flow, options.HybridLeaveOut) is > 0 and var left) report.Add($"left out {left} request(s) (Leave out these requests)");
        foreach (var applied in ApplyFormulas(flow, options.HybridFormulas)) report.Add(applied);
        // what each user should make for itself (a time stamp, a GUID, the Windows user): shown in the step's run-mode section with a Use button
        flow.Suggestions = HybridSuggestions.Find(flow, DateTimeOffset.Now, alreadyFormulas: (options.HybridFormulas ?? string.Empty).Split('\n').Select(l => l.Split('=')[0].Trim()).Where(n => n.Length > 0));
        foreach (var suggestion in flow.Suggestions) report.Add($"suggestion: {suggestion.Field} = {suggestion.Formula} ({suggestion.Why})");
        flow.Noise = HybridNoiseFinder.Find(flow, (options.HybridLeaveOut ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        foreach (var entry in entries.Where(e => e.Keep && e.Status >= 400)) report.Add($"{entry.Request.Method} {entry.Request.Url} answered {entry.Status} for the browser too");
        return (flow, report);
    }
}
