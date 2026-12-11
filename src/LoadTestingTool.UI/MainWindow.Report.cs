namespace LoadTestingTool.UI;

/// <summary>Which runs go into a report.</summary>
public sealed class ReportFilter
{
    public string Instance { get; set; } = string.Empty;
    public string Testcase { get; set; } = string.Empty;
    public string Environment { get; set; } = string.Empty;
    /// <summary>"all", "passed" or "failed".</summary>
    public string Status { get; set; } = "all";
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    /// <summary>Only the newest run of each instance (inside the dates).</summary>
    public bool LatestOnly { get; set; } = true;

    internal static bool Match(string value, string filter) =>
        string.IsNullOrWhiteSpace(filter) || filter.Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .All(and => and.Split(['|', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(or => value.Contains(or, StringComparison.OrdinalIgnoreCase)));

    public string Describe()
    {
        var parts = new List<string>();
        if (Instance.Length > 0) parts.Add("instance: " + Instance);
        if (Testcase.Length > 0) parts.Add("testcase: " + Testcase);
        if (Environment.Length > 0) parts.Add("environment: " + Environment);
        if (Status != "all") parts.Add("only " + Status);
        if (From is { } f) parts.Add("from " + f.ToString("yyyy-MM-dd"));
        if (To is { } t) parts.Add("to " + t.ToString("yyyy-MM-dd"));
        parts.Add(LatestOnly ? "newest run of each instance" : "all runs");
        return string.Join(", ", parts);
    }
}

public partial class MainWindow
{
    /// <summary>The runs a report holds: for each of the instances (those whose name matches) the newest run, or every run, inside the dates; then only what matches the testcase and environment words and the status. A run is read from its event file, as the Overview does, so a report shows what the Overview shows.</summary>
    internal List<ReportRun> CollectReportRuns(IEnumerable<InstanceInfo> instances, ReportFilter filter)
    {
        var result = new List<ReportRun>();
        foreach (var instance in instances.Where(i => ReportFilter.Match(i.Name, filter.Instance)))
        {
            var runs = SavedRuns(instance).Where(r => (filter.From is not { } from || r.When.Date >= from.Date) && (filter.To is not { } to || r.When.Date <= to.Date)).ToList();
            if (filter.LatestOnly) runs = runs.Take(1).ToList();
            foreach (var run in runs)
            {
                var scratch = new InstanceInfo { Name = instance.Name, FolderPath = instance.FolderPath };   // a copy: the instance on screen is not touched
                try { ReplayRun(scratch, run); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { UiLog($"Report: the run could not be read. instance={instance.Name}; runId={run.RunId}; error={ex.Message}"); continue; }
                var report = ReportBuilder.FromItem(scratch, run.When, run.RunId, r => ReportFilter.Match(r.Testcase, filter.Testcase) && ReportFilter.Match(string.IsNullOrWhiteSpace(r.Environment) ? "default" : r.Environment, filter.Environment));
                if (filter.Testcase.Length > 0 && report.Steps.Count == 0) continue;   // the run has nothing of the testcases asked for
                if (filter.Status == "passed" && report.Result != "PASSED") continue;
                if (filter.Status == "failed" && report.Result != "FAILED") continue;
                result.Add(report);
            }
        }
        return result;
    }

    private ReportWindow? _reportWindow;

    internal void ShowReport()
    {
        if (_reportWindow is { } open) { open.Activate(); return; }
        _reportWindow = new ReportWindow(_instances.ToList(), CollectReportRuns);
        _reportWindow.Closed += (_, _) => _reportWindow = null;
        _reportWindow.Show(Host);
    }
}
