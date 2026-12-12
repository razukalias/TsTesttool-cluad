using System.Globalization;
using System.Net;
using System.Text;

namespace LoadTestingTool.UI;

/// <summary>One step of one data row in a report.</summary>
public sealed record ReportStep(string Testcase, string DataId, string Environment, string Step, string StepType, string Result, long DurationMs, string Error, string Agent = "")
{
    public bool Failed => Result is "FAILED" or "UNEXPECTED";
}

/// <summary>One run of one instance, as the report shows it.</summary>
public sealed class ReportRun
{
    public string Instance { get; init; } = string.Empty;
    public string RunId { get; init; } = string.Empty;
    public DateTime When { get; init; }
    public DateTimeOffset? Started { get; init; }
    public DateTimeOffset? Completed { get; init; }
    public List<ReportStep> Steps { get; init; } = [];
    public List<RunIssueInfo> Issues { get; init; } = [];
    /// <summary>The WebFlow transactions of the run with their times and limits.</summary>
    public List<LoadTestingTool.Execution.WebFlow.TransactionLog.Summary> Transactions { get; init; } = [];
    public int Passed => Steps.Count(s => s.Result == "PASSED");
    public int Failed => Steps.Count(s => s.Result == "FAILED");
    public int Unexpected => Steps.Count(s => s.Result == "UNEXPECTED");
    public int Skipped => Steps.Count(s => s.Result == "SKIPPED");
    /// <summary>Passed when it ran and nothing failed; Failed when a step failed, was unexpected or the runner raised an error; No steps when the run recorded none.</summary>
    public string Result => Steps.Count == 0 && Issues.Count == 0 ? "NO STEPS" : Failed + Unexpected > 0 || Issues.Any(i => i.Severity.Equals("Error", StringComparison.OrdinalIgnoreCase)) ? "FAILED" : "PASSED";
    public long P95Ms => Percentile(95);
    public long AverageMs => Steps.Count == 0 ? 0 : (long)Steps.Average(s => s.DurationMs);
    public string Duration => Started is { } s && Completed is { } c ? FormatDuration(c - s) : string.Empty;
    public string Label => DataEditor.RunLabel.Of(RunId, When);
    /// <summary>Steps, passed and failed per agent, for a run that agents did (empty otherwise).</summary>
    public List<(string Agent, int Steps, int Passed, int Failed, long AverageMs)> ByAgent => Steps.Any(s => s.Agent.Length > 0)
        ? Steps.GroupBy(s => s.Agent.Length == 0 ? "this pc" : s.Agent).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Select(g => (g.Key, g.Count(), g.Count(s => s.Result == "PASSED"), g.Count(s => s.Failed), (long)g.Average(s => s.DurationMs))).ToList()
        : [];

    private long Percentile(int p)
    {
        if (Steps.Count == 0) return 0;
        var sorted = Steps.Select(s => s.DurationMs).OrderBy(x => x).ToList();
        return sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p / 100.0 * sorted.Count) - 1)];
    }

    internal static string FormatDuration(TimeSpan span) => span.TotalHours >= 1 ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}" : $"{span.Minutes:00}:{span.Seconds:00}";
}

/// <summary>What goes into a report: which runs and which parts of them.</summary>
public sealed class ReportOptions
{
    public string Title { get; set; } = "Test report";
    public string FilterText { get; set; } = string.Empty;
    public bool AllSteps { get; set; }
    public bool Failures { get; set; } = true;
    public bool Timings { get; set; } = true;
}

/// <summary>Builds a report of chosen runs: one HTML file (everything in it, no other files needed) or a PDF.</summary>
public static class ReportBuilder
{
    public static ReportRun FromItem(InstanceInfo item, DateTime when, string runId, Func<DashboardRequest, bool>? keep = null)
    {
        var steps = DashboardRequest.InWorkbookOrder(item.Requests).Where(r => keep?.Invoke(r) ?? true).Select(r => new ReportStep(r.Testcase, r.DataId, string.IsNullOrWhiteSpace(r.Environment) ? "default" : r.Environment, r.StepName, r.StepType, Classify(r), r.DurationMs, r.Error ?? string.Empty, r.Agent)).ToList();
        return new ReportRun { Instance = item.Name, RunId = runId, When = when, Started = item.StartedAt, Completed = item.CompletedAt, Steps = steps, Issues = item.Issues.ToList(), Transactions = TransactionsOf(item, runId) };
    }

    /// <summary>The WebFlow transactions of a run (the transactions_*.json files the runners wrote into the run's folder), added up over its testcases and environments.</summary>
    public static List<LoadTestingTool.Execution.WebFlow.TransactionLog.Summary> TransactionsOf(InstanceInfo item, string runId)
    {
        var list = new List<LoadTestingTool.Execution.WebFlow.TransactionLog.Summary>();
        if (string.IsNullOrWhiteSpace(item.FolderPath) || runId.Length == 0) return list;
        var safe = LoadTestingTool.Reporting.InternalLogger.SafeFolderName(runId);
        foreach (var folder in new[] { Path.Combine(item.FolderPath, "Results", "Run_" + safe), Path.Combine(item.FolderPath, "Logs", ".runtime", "Run_" + safe) }.Where(Directory.Exists))
            foreach (var file in Directory.GetFiles(folder, "transactions_*.json"))
                try { list.AddRange(System.Text.Json.JsonSerializer.Deserialize<List<LoadTestingTool.Execution.WebFlow.TransactionLog.Summary>>(File.ReadAllText(file)) ?? []); }
                catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { }
        return list.GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.Count() == 1 ? g.First() : new LoadTestingTool.Execution.WebFlow.TransactionLog.Summary(g.Key, g.Sum(t => t.Count),
            g.Sum(t => t.AverageMs * t.Count) / Math.Max(1, g.Sum(t => t.Count)), g.Max(t => t.P95Ms), g.Max(t => t.MaxMs), g.Max(t => t.LimitMs), g.Sum(t => t.OverLimit))).OrderBy(t => t.Name).ToList();
    }

    private static string Classify(DashboardRequest r)
    {
        if (r.Result.Equals("PASS", StringComparison.OrdinalIgnoreCase)) return "PASSED";
        if (r.Result.Equals("SKIPPED", StringComparison.OrdinalIgnoreCase)) return "SKIPPED";
        var unexpected = !string.IsNullOrWhiteSpace(r.Error) || (!string.IsNullOrWhiteSpace(r.FailureCategory) && r.FailureCategory is not "None" and not "Assertion" and not "HttpStatus");
        return unexpected ? "UNEXPECTED" : "FAILED";
    }

    // ---------------------------------------------------------------- html
    public static string ToHtml(IReadOnlyList<ReportRun> runs, ReportOptions options)
    {
        string H(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);
        string Badge(string result) => $"<span class=\"b {result.Replace(' ', '-').ToLowerInvariant()}\">{H(result.ToLowerInvariant())}</span>";
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>").Append(H(options.Title)).Append("</title><style>")
            .Append("body{font:14px/1.45 Segoe UI,Arial,sans-serif;margin:32px;color:#1c2330;max-width:1100px}h1{font-size:26px;margin:0 0 4px}h2{font-size:19px;margin:28px 0 6px;border-bottom:1px solid #d5dbe6;padding-bottom:4px}h3{font-size:15px;margin:18px 0 4px}")
            .Append("table{border-collapse:collapse;width:100%;margin:6px 0 12px}th,td{text-align:left;padding:4px 8px;border-bottom:1px solid #e4e8f0;vertical-align:top}th{background:#f2f4f9;font-size:12px;text-transform:uppercase;letter-spacing:.03em;color:#566}")
            .Append(".b{display:inline-block;padding:1px 8px;border-radius:9px;font-size:12px;font-weight:600}.passed{background:#dff3e4;color:#17692f}.failed,.unexpected{background:#fbe0e0;color:#a31d1d}.skipped,.no-steps{background:#ececec;color:#555}")
            .Append(".muted{color:#667}.err{color:#a31d1d;white-space:pre-wrap}.kpi{display:inline-block;margin:0 22px 8px 0}.kpi b{display:block;font-size:22px}@media print{body{margin:12mm}h2{page-break-after:avoid}tr{page-break-inside:avoid}}")
            .Append("</style></head><body>");
        html.Append("<h1>").Append(H(options.Title)).Append("</h1><div class=\"muted\">Created ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append(options.FilterText.Length > 0 ? " · " + H(options.FilterText) : string.Empty).Append("</div>");
        var steps = runs.Sum(r => r.Steps.Count); var failed = runs.Sum(r => r.Failed + r.Unexpected); var passed = runs.Sum(r => r.Passed);
        html.Append("<p>")
            .Append($"<span class=\"kpi\"><b>{runs.Count}</b>run{(runs.Count == 1 ? "" : "s")}</span>")
            .Append($"<span class=\"kpi\"><b>{steps}</b>steps</span><span class=\"kpi\"><b>{passed}</b>passed</span><span class=\"kpi\"><b>{failed}</b>failed</span>")
            .Append($"<span class=\"kpi\"><b>{(steps == 0 ? "–" : Math.Round(100.0 * passed / steps).ToString(CultureInfo.InvariantCulture) + " %")}</b>pass rate</span></p>");
        html.Append("<h2>Runs</h2><table><tr><th>Instance</th><th>Run</th><th>Result</th><th>Steps</th><th>Passed</th><th>Failed</th>").Append(options.Timings ? "<th>Duration</th><th>Avg ms</th><th>p95 ms</th>" : string.Empty).Append("</tr>");
        foreach (var run in runs)
            html.Append($"<tr><td>{H(run.Instance)}</td><td>{H(run.Label)}</td><td>{Badge(run.Result)}</td><td>{run.Steps.Count}</td><td>{run.Passed}</td><td>{run.Failed + run.Unexpected}</td>")
                .Append(options.Timings ? $"<td>{H(run.Duration)}</td><td>{run.AverageMs}</td><td>{run.P95Ms}</td>" : string.Empty).Append("</tr>");
        html.Append("</table>");
        foreach (var run in runs)
        {
            html.Append($"<h2>{H(run.Instance)} · {H(run.Label)} {Badge(run.Result)}</h2>");
            var errors = run.Issues.Where(i => i.Severity.Equals("Error", StringComparison.OrdinalIgnoreCase) && !i.FromRequest).ToList();
            if (errors.Count > 0)
            {
                html.Append("<h3>Run issues</h3><table><tr><th>Where</th><th>Message</th></tr>");
                foreach (var issue in errors) html.Append($"<tr><td>{H(string.Join(" › ", new[] { issue.Testcase, issue.DataId, issue.StepName }.Where(x => x.Length > 0)))}</td><td class=\"err\">{H(issue.Message)}</td></tr>");
                html.Append("</table>");
            }
            if (run.Steps.Count == 0) { html.Append("<p class=\"muted\">This run recorded no finished step.</p>"); continue; }
            if (run.ByAgent is { Count: > 0 } agents)
            {
                html.Append("<h3>Agents</h3><table><tr><th>Agent</th><th>Steps</th><th>Passed</th><th>Failed</th>").Append(options.Timings ? "<th>Avg ms</th>" : string.Empty).Append("</tr>");
                foreach (var a in agents) html.Append($"<tr><td>{H(a.Agent)}</td><td>{a.Steps}</td><td>{a.Passed}</td><td>{(a.Failed > 0 ? $"<span class=\"err\">{a.Failed}</span>" : "0")}</td>").Append(options.Timings ? $"<td>{a.AverageMs}</td>" : string.Empty).Append("</tr>");
                html.Append("</table>");
            }
            if (run.Transactions.Count > 0)
            {
                html.Append("<h3>Transactions</h3><table><tr><th>Transaction</th><th>Count</th><th>Avg ms</th><th>p95 ms</th><th>Max ms</th><th>Limit</th><th>Over the limit</th></tr>");
                foreach (var t in run.Transactions)
                    html.Append($"<tr><td>{H(t.Name)}</td><td>{t.Count}</td><td>{t.AverageMs}</td><td>{(t.LimitMs > 0 && t.P95Ms > t.LimitMs ? $"<span class=\"err\">{t.P95Ms}</span>" : t.P95Ms.ToString())}</td><td>{t.MaxMs}</td><td>{(t.LimitMs > 0 ? t.LimitMs + " ms" : "–")}</td><td>{(t.OverLimit > 0 ? $"<span class=\"err\">{t.OverLimit}</span>" : "0")}</td></tr>");
                html.Append("</table>");
            }
            foreach (var testcase in run.Steps.GroupBy(s => s.Testcase))
            {
                var tcFailed = testcase.Count(s => s.Failed); var tcRows = testcase.Select(s => $"{s.Environment}|{s.DataId}").Distinct().Count();
                html.Append($"<h3>{H(testcase.Key)} <span class=\"muted\">· {tcRows} data row{(tcRows == 1 ? "" : "s")}, {testcase.Count()} steps, {tcFailed} failed</span></h3>");
                var shown = options.AllSteps ? testcase.ToList() : testcase.Where(s => s.Failed).ToList();
                if (shown.Count == 0) { html.Append("<p class=\"muted\">All steps passed.</p>"); continue; }
                html.Append("<table><tr><th>Env</th><th>Data</th><th>Step</th><th>Result</th>").Append(options.Timings ? "<th>ms</th>" : string.Empty).Append("<th>Error</th></tr>");
                foreach (var s in shown)
                    html.Append($"<tr><td>{H(s.Environment)}</td><td>{H(s.DataId)}{(s.Agent.Length > 0 ? $" <span class=\"muted\">· {H(s.Agent)}</span>" : string.Empty)}</td><td>{H(s.Step)} <span class=\"muted\">{H(s.StepType)}</span></td><td>{Badge(s.Result)}</td>")
                        .Append(options.Timings ? $"<td>{s.DurationMs}</td>" : string.Empty).Append($"<td class=\"err\">{H(s.Error)}</td></tr>");
                html.Append("</table>");
            }
        }
        html.Append("</body></html>");
        return html.ToString();
    }
}
