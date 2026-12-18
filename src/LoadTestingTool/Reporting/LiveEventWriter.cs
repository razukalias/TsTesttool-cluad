using System.Text.Json;
using LoadTestingTool.Domain;

namespace LoadTestingTool.Reporting;

public sealed class LiveEventWriter : IDisposable
{
    private readonly StreamWriter _writer;
    private readonly object _sync = new();
    private readonly string _instanceId;

    public LiveEventWriter(string folder, string instanceId, string runId, string? fileSuffix = null)
    {
        Directory.CreateDirectory(folder);
        _instanceId = instanceId;
        var path = Path.Combine(folder, $"events_{runId}{fileSuffix ?? string.Empty}.ndjson");
        _writer = new StreamWriter(path, append: false) { AutoFlush = true };
        EventPath = path;
    }

    public string EventPath { get; }

    /// <summary>For If, For, ForEach and While rows: the "output" (true/false, the counter, the item) or "index" (round, from 0) of the small result row, so the editor can show the current round.</summary>
    private static string ControlValue(RequestResult request, string name)
    {
        if (!(request.StepType is "If" or "For" or "ForEach" or "While" or "Transaction" or "Poll") || string.IsNullOrEmpty(request.ResponseBody)) return string.Empty;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(request.ResponseBody);
            return document.RootElement.TryGetProperty(name, out var value) ? (value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() ?? string.Empty : value.GetRawText()) : string.Empty;
        }
        catch (System.Text.Json.JsonException) { return string.Empty; }
    }

    public void WriteRequest(RequestResult request)
    {
        var message = new
        {
            eventType = "request-completed",
            instanceId = _instanceId,
            runId = request.RunId,
            requestId = request.RequestId,
            testcaseIndex = request.TestcaseIndex,
            testcase = request.Testcase,
            dataId = request.DataId,
            excelRow = request.ExcelRowNumber,
            stepOrder = request.StepOrder,
            stepName = request.StepName,
            stepType = request.StepType,
            template = request.TemplateSource,
            targetUrl = request.TargetUrl,
            thread = request.Thread,
            iteration = request.Iteration,
            result = request.Result,
            httpStatus = request.HttpStatus,
            durationMs = request.DurationMs,
            assertionsPassed = request.Assertions.Count(a => a.Result == "PASS"),
            assertionsFailed = request.Assertions.Count(a => a.Result == "FAIL"),
            knownBugs = request.Assertions.Count(a => a.Result == "KNOWN_BUG"),
            errorMessage = request.ErrorMessage,
            failureCategory = request.FailureCategory,
            runtimeReference = request.RuntimeReference,
            runtimeReferenceKey = request.RuntimeReferenceKey
            ,loopRound = request.LoopRound, environment = request.Environment, manualInfo = request.ManualInfo, manualComment = request.ManualComment,
            controlOutput = ControlValue(request, "output"), controlIndex = ControlValue(request, "index")
        };
        Write(message);
        foreach (var assertion in request.Assertions) Write(new
        {
            eventType = "assertion-completed",
            instanceId = _instanceId,
            runId = request.RunId,
            requestId = request.RequestId,
            testcaseIndex = assertion.TestcaseIndex,
            testcase = assertion.Testcase,
            dataId = assertion.DataId,
            stepName = assertion.StepName,
            responsePath = assertion.ResponsePath,
            assertionVerb = assertion.AssertionVerb,
            assertionType = assertion.AssertionType,
            assertionMeaning = assertion.AssertionMeaning,
            expectedValue = assertion.ExpectedValue,
            actualValue = assertion.ActualValue,
            result = assertion.Result,
            failureMessage = assertion.FailureMessage,
            knownBug = assertion.KnownBug,
            bugDescription = assertion.BugDescription,
            bugEnvironments = assertion.BugEnvironments
            ,sourceSheet = "response"
            ,excelRowNumber = assertion.ExcelRowNumber
            ,expectedValueColumn = assertion.ExpectedValueColumn
            // The assertion engine does not own the execution environment;
            // the request does. Use the request environment so UI filters
            // and cross-environment comparisons receive a reliable value.
            ,environment = request.Environment
        });
    }

    public void WriteManualPending(RequestResult request, string manualInfo, int timeoutMinutes)
    {
        Write(new
        {
            eventType = "actionmanual-pending", instanceId = _instanceId, runId = request.RunId,
            requestId = request.RequestId, testcaseIndex = request.TestcaseIndex, testcase = request.Testcase,
            dataId = request.DataId, stepName = request.StepName, stepType = request.StepType,
            environment = request.Environment, manualInfo, timeoutMinutes, startedAt = request.StartedAt, controlFolder = Path.GetDirectoryName(EventPath) ?? string.Empty
        });
    }

    public void WriteManualCompleted(RequestResult request)
    {
        Write(new
        {
            eventType = "actionmanual-completed", instanceId = _instanceId, runId = request.RunId,
            requestId = request.RequestId, testcaseIndex = request.TestcaseIndex, testcase = request.Testcase,
            dataId = request.DataId, stepName = request.StepName, stepType = request.StepType,
            environment = request.Environment, result = request.Result, comment = request.ManualComment,
            manualInfo = request.ManualInfo, errorMessage = request.ErrorMessage, durationMs = request.DurationMs
        });
    }

    public void WriteRunCompleted(RunResult run, string historyFile)
    {
        var metrics = run.Metrics;
        Write(new
        {
            eventType = "run-completed",
            instanceId = _instanceId,
            runId = run.RunId,
            result = run.Cancelled ? "CANCELLED" : run.Testcases.Any(t => t.Result == "FAILED") ? "FAILED" : "PASSED",
            totalTestcases = run.Testcases.Count,
            totalRequests = metrics.TotalRequests,
            failedRequests = metrics.FailedRequests,
            assertionFailures = metrics.AssertionFailures,
            averageDurationMs = metrics.AverageDurationMs,
            p50DurationMs = metrics.P50DurationMs,
            p95DurationMs = metrics.P95DurationMs,
            p99DurationMs = metrics.P99DurationMs,
            requestsPerSecond = metrics.RequestsPerSecond,
            historyFile,
            cancelled = run.Cancelled
            ,environment = run.Environment
        });
    }

    public void WriteTestcaseCompleted(RunResult run, string? historyFile = null)
    {
        Write(new
        {
            eventType = "testcase-completed",
            instanceId = _instanceId,
            runId = run.RunId,
            result = run.Cancelled ? "CANCELLED" : run.Testcases.Any(t => t.Result == "FAILED") ? "FAILED" : "PASSED",
            totalTestcases = run.Testcases.Count,
            totalRequests = run.Testcases.Sum(t => t.Requests.Count),
            historyFile,
            environment = run.Environment
        });
    }

    public void WriteIssue(string severity, string category, string message, string environment = "", string testcase = "", string dataId = "", string stepName = "")
    {
        Write(new
        {
            eventType = "run-issue", instanceId = _instanceId, severity, category, message,
            environment, testcase, dataId, stepName, occurredAt = DateTimeOffset.Now
        });
    }

    /// <summary>The agent this runner works for (TST_AGENT_NAME); every event carries it, so the app shows which computer ran what.</summary>
    private static readonly string? Agent = Environment.GetEnvironmentVariable("TST_AGENT_NAME") is { Length: > 0 } name ? name : null;

    private void Write(object value)
    {
        var line = JsonSerializer.Serialize(value);
        if (Agent is not null && line.Length > 2 && line[0] == '{') line = "{\"agent\":" + JsonSerializer.Serialize(Agent) + "," + line[1..];
        lock (_sync) _writer.WriteLine(line);
    }

    /// <summary>The end of a run that agents did: the totals are counted from their events.</summary>
    public void WriteAgentRunCompleted(string runId, string result, int totalRequests, int failedRequests, double averageMs, long p95Ms, double requestsPerSecond, bool cancelled, string agents)
        => Write(new
        {
            eventType = "run-completed", instanceId = _instanceId, runId, result, totalTestcases = 0, totalRequests, failedRequests, assertionFailures = 0,
            averageDurationMs = averageMs, p50DurationMs = 0L, p95DurationMs = p95Ms, p99DurationMs = 0L, requestsPerSecond, historyFile = string.Empty, cancelled, environment = string.Empty, agents,
        });

    /// <summary>A line written as it is (an event an agent wrote, copied into this run).</summary>
    public void WriteLine(string line) { lock (_sync) _writer.WriteLine(line); }

    public void Dispose() => _writer.Dispose();
}
