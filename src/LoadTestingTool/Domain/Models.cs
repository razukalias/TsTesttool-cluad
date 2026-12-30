namespace LoadTestingTool.Domain;

public sealed class AppConfig
{
    public string InstancesRoot { get; set; } = LoadTestingTool.Editing.SuiteNames.Root;
    public string WorkbookName { get; set; } = LoadTestingTool.Editing.SuiteNames.Workbook;
    public string DataEngineBackupFolder { get; set; } = "backup";
    public string ExcelFilePath { get; set; } = "DataEngine.xlsx";
    public string TemplatesFolder { get; set; } = "Templates";
    public string LogsFolder { get; set; } = "Logs";
    public bool InternalLoggingEnabled { get; set; }
    public string HistoryFolder { get; set; } = "History";
    public string ResultsFolder { get; set; } = "Results";
    public bool GenerateResults { get; set; } = true;
    public bool GenerateAggregateHistory { get; set; }
    public bool GenerateRowHistory { get; set; } = true;
    /// <summary>Where history is kept: the history workbooks (default), a SQLite database in the history folder, or both while they are compared.</summary>
    public Reporting.HistoryStorage HistoryStorage { get; set; } = Reporting.HistoryStorage.Files;
    /// <summary>Database history: runs older than this many days are removed after each run (0 keeps everything).</summary>
    public int HistoryRetentionDays { get; set; }
    /// <summary>Database history: only the newest this many runs are kept (0 keeps everything). Works together with the days.</summary>
    public int HistoryRetentionRuns { get; set; }
    /// <summary>Database history: the oldest runs are removed until the data is at most this many megabytes (0 = no limit).</summary>
    public int HistoryRetentionMaxMb { get; set; }
    /// <summary>Database history: the internal log of each testcase is copied into the database when the run ends (the step details window reads it from there).</summary>
    public bool HistoryLogsInDatabase { get; set; } = true;
    /// <summary>Database history: a log file is deleted after its text is stored in the database.</summary>
    public bool HistoryDeleteLogFiles { get; set; }
    /// <summary>Database history: keep a copy of the workbook as it was for each run (identical copies are stored once).</summary>
    public bool HistorySnapshotWorkbook { get; set; } = true;

    public string InstanceId { get; set; } = "default";
    public string RunId { get; set; } = string.Empty;
    public int RequestTimeoutSeconds { get; set; } = 300;
    public int Threads { get; set; } = 1;
    public int Iterations { get; set; } = 1;
    public int ParallelRowStartIntervalMs { get; set; }
    public int IterationIntervalMs { get; set; }
    public int MaxParallelRows { get; set; } = 100;
    /// <summary>Run safety: auto (default; the safe number of rows at a time for this PC is used and logged, and the run guard holds new rows back while the PC is nearly full), ask (the app asks before such a run; the runner alone works as auto) or off.</summary>
    public string RunSafety { get; set; } = "auto";
    /// <summary>Run safety: visible browser windows working at the same time (0 = no limit); the other rows wait their turn.</summary>
    public int BrowserWindowLimit { get; set; } = LoadTestingTool.Execution.RunSafety.DefaultWindowLimit;
    /// <summary>Load profile: the parallel rows start spread over this many seconds (worker 2 a bit after worker 1 …) instead of all at once; 0: off.</summary>
    public int RampUpSeconds { get; set; }
    /// <summary>Load profile: one iteration of a row takes at least this many seconds (the rest is waited), so a user does a fixed number of rounds per hour; 0: off.</summary>
    public int PacingSeconds { get; set; }
    /// <summary>Load profile: the rows go on with new iterations until this many minutes have passed (Iterations is then the most); 0: off.</summary>
    public int RunForMinutes { get; set; }
    /// <summary>Load profile: at most this many HTTP requests per second, all steps together (per testcase and environment); 0: no limit.</summary>
    public double TargetRequestsPerSecond { get; set; }
    /// <summary>The sites a browser (recorder and Browser steps) may sign in to with the Windows account, commas between (*.corp.local). Empty: the browser's own rules.</summary>
    public string WindowsSignInSites { get; set; } = string.Empty;
    public bool SpoolResultsToDisk { get; set; } = true;
    public bool RunEnvironmentsParallel { get; set; }
    public string RowsExecutionMode { get; set; } = "parallel";
    public string TestcaseSelection { get; set; } = "0";
    public string StepSelection { get; set; } = "";
    public string EnvironmentSelection { get; set; } = "";
    public string DataIdSelection { get; set; } = "";
    public bool PromptForTestcaseSelection { get; set; }
    public bool SaveRequestBodyToHistory { get; set; } = true;
    public bool SaveResponseBodyToHistory { get; set; } = true;
    /// <summary>"All" keeps the full detail of every request in history; "FailedAndSample" keeps it for failed requests and for every <see cref="HistorySampleEvery"/>th passing one (the Load test profile).</summary>
    public string HistoryDetail { get; set; } = LoadTestingTool.Reporting.HistoryProfiles.DetailAll;
    public int HistorySampleEvery { get; set; } = LoadTestingTool.Reporting.HistoryProfiles.DefaultSampleEvery;
    /// <summary>The internal log keeps only warnings and errors.</summary>
    public bool InternalLogErrorsOnly { get; set; }
    public Dictionary<string, bool> HistorySheets { get; set; } = HistorySheetCatalog.CreateDefaults();
    public bool MaskSensitiveData { get; set; } = true;
    public List<string> Environments { get; set; } = [];
    public string WorkspaceRoot { get; set; } = ".";
    public Dictionary<string, SqlConnectionProfile> Connections { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Authentication profiles for every instance and the profile used when a step does not choose one.</summary>
    public LoadTestingTool.Execution.AuthSettings Auth { get; set; } = new();
    public Dictionary<string, CentralInstanceConfig> Instances { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The shared folder the agents (other computers) and this app use to hand out run parts and bring back results (\\server\tst-share).</summary>
    public string AgentShare { get; set; } = string.Empty;
    /// <summary>Where the rows of a run go: this PC or agents. An instance can have its own.</summary>
    public AgentRunSettings Agents { get; set; } = new();
    /// <summary>Not from the file: the settings file and the instance folder this config was read from.</summary>
    public string SettingsPath { get; set; } = string.Empty;
    public string InstanceFolder { get; set; } = string.Empty;
}

/// <summary>How a run is shared out over agents. RunOn "this pc" (default) runs everything here.</summary>
public sealed class AgentRunSettings
{
    /// <summary>"this pc", "all agents" or "chosen agents".</summary>
    public string RunOn { get; set; } = "this pc";
    /// <summary>The agents to use with "chosen agents".</summary>
    public List<string> Names { get; set; } = [];
    /// <summary>"shared queue" (parts handed out to whoever is free), "by rows" (each agent its own rows, all iterations), "by iterations" (each agent its own iterations of every row).</summary>
    public string Split { get; set; } = "shared queue";
    /// <summary>How many parts the shared queue has; 0: twice the number of agents.</summary>
    public int Parts { get; set; }
    /// <summary>This PC takes parts too.</summary>
    public bool AlsoThisPc { get; set; }
    /// <summary>At most this many rows at the same time over all agents together (0: no limit; each agent uses Max parallel rows). Shared out evenly: each part gets its share.</summary>
    public int MaxTotalRows { get; set; }
    /// <summary>A part of an agent that went away is given to another agent, at most this many times.</summary>
    public int Retries { get; set; } = 1;
    /// <summary>Passwords, keys and tokens written in the settings file go into the share as they are. Off: they are replaced by ${TST_SECRET_…} and must be set on the agents.</summary>
    public bool CopySecrets { get; set; }

    public bool UsesAgents => !RunOn.Trim().Equals("this pc", StringComparison.OrdinalIgnoreCase) && RunOn.Trim().Length > 0;
}

public sealed class CentralInstanceConfig
{
    public bool Enabled { get; set; } = true;
    /// <summary>Profiles and default of this instance; they win over the global ones of the same name.</summary>
    public LoadTestingTool.Execution.AuthSettings? Auth { get; set; }
    // Legacy migration fields. New settings derive these values from the instance key and AppConfig.
    public string Folder { get; set; } = string.Empty;
    public string Workbook { get; set; } = string.Empty;
    public string? TemplatesFolder { get; set; }
    public string? LogsFolder { get; set; }
    public string? HistoryFolder { get; set; }
    public string? ResultsFolder { get; set; }
    public bool? GenerateResults { get; set; }
    public bool? GenerateAggregateHistory { get; set; }
    public bool? GenerateRowHistory { get; set; }
    public Reporting.HistoryStorage? HistoryStorage { get; set; }
    public int? HistoryRetentionDays { get; set; }
    public int? HistoryRetentionRuns { get; set; }
    public int? HistoryRetentionMaxMb { get; set; }
    public bool? HistoryLogsInDatabase { get; set; }
    public bool? HistoryDeleteLogFiles { get; set; }
    public string? WorkspaceRoot { get; set; }
    public string? TestcaseSelection { get; set; }
    public string? StepSelection { get; set; }
    public string? EnvironmentSelection { get; set; }
    public string? DataIdSelection { get; set; }
    public string? RunId { get; set; }
    public string? RowsExecutionMode { get; set; }
    // Legacy aliases accepted during migration from older appsettings files.
    public string? ExecutionMode { get; set; }
    public int? Threads { get; set; }
    public int? Iterations { get; set; }
    public int? ParallelRowStartIntervalMs { get; set; }
    public int? ThreadIntervalMs { get; set; }
    public int? IterationIntervalMs { get; set; }
    public int? MaxParallelRows { get; set; }
    public int? MaxConcurrentRows { get; set; }
    public int? RampUpSeconds { get; set; }
    public int? PacingSeconds { get; set; }
    public int? RunForMinutes { get; set; }
    public double? TargetRequestsPerSecond { get; set; }
    /// <summary>This instance's own agent settings (all of them replace the global ones).</summary>
    public AgentRunSettings? Agents { get; set; }
    public bool? SpoolResultsToDisk { get; set; }
    public bool? RunEnvironmentsParallel { get; set; }
    public bool? InternalLoggingEnabled { get; set; }
    public bool? SaveRequestBodyToHistory { get; set; }
    public bool? SaveResponseBodyToHistory { get; set; }
    public string? HistoryDetail { get; set; }
    public int? HistorySampleEvery { get; set; }
    public bool? InternalLogErrorsOnly { get; set; }
    public bool? MaskSensitiveData { get; set; }
    public Dictionary<string, bool>? HistorySheets { get; set; }
}

public static class HistorySheetCatalog
{
    public static readonly string[] Names =
    [
        "RunSummary", "Metrics", "TestcaseSummary", "RequestHistory", "RuntimeReferenceErrors",
        "AssertionHistory", "Variables", "CorrelationHistory", "DataEngineRequestRows", "DataEngineConfig",
        "Config", "Request", "Response"
    ];

    public static Dictionary<string, bool> CreateDefaults() => Names.ToDictionary(x => x, _ => true, StringComparer.OrdinalIgnoreCase);

    public static bool IsEnabled(IReadOnlyDictionary<string, bool>? settings, string name)
        => settings is null || !settings.TryGetValue(name, out var enabled) || enabled;
}

public sealed class TestcaseDefinition
{
    public int TestcaseIndex { get; init; }
    public string Testcase { get; init; } = string.Empty;
    public IReadOnlyList<RequestStep> Steps { get; init; } = [];
}

public sealed class RequestStep
{
    /// <summary>A copy with another address, other headers and other settings.</summary>
    public RequestStep With(string targetUrl, Dictionary<string, string> headers, string stepConfig)
    {
        var copy = (RequestStep)MemberwiseClone();
        copy._targetUrl = targetUrl; copy._headers = headers; copy._stepConfig = stepConfig;
        return copy;
    }
    private string _targetUrl = string.Empty;
    private IReadOnlyDictionary<string, string> _headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private string _stepConfig = "{}";
    public int TestcaseIndex { get; init; }
    public string Testcase { get; init; } = string.Empty;
    public string StepName { get; init; } = string.Empty;
    public StepType StepType { get; init; } = StepType.Http;
    public ExecutionStage Stage { get; init; } = ExecutionStage.Test;
    public bool Enabled { get; init; } = true;
    /// <summary>The control step (If, While, For, ForEach) this step runs inside, from the config column <c>parent</c>; empty at the top level.</summary>
    public string Parent { get; init; } = string.Empty;
    /// <summary>For a step inside an If: true when it belongs to the else branch (<c>parent</c> written as <c>Name:else</c>).</summary>
    public bool InElse { get; init; }
    /// <summary>The condition of an If or While (config column <c>condition</c>), for example <c>_status_ eq 200</c>.</summary>
    public string Condition { get; init; } = string.Empty;
    public int TimeoutSeconds { get; init; }
    /// <summary>The wait limit in milliseconds (config column <c>responsetimeout</c>); when set it wins over <see cref="TimeoutSeconds"/>.</summary>
    public int ResponseTimeoutMs { get; init; }
    public int ManualTimeoutMinutes { get; init; }
    public string StepConfig { get => _stepConfig; init => _stepConfig = value; }
    public int Sequence { get; init; }
    public string TemplateSource { get; init; } = string.Empty;
    public string TargetUrl { get => _targetUrl; init => _targetUrl = value; }
    public string Verb { get; init; } = "POST";
    public string ContentType { get; init; } = string.Empty;
    public int WaitMs { get; init; }
    public string WaitExpression { get; init; } = "0";
    public string ExpectedStatus { get; init; } = string.Empty;
    public bool StopOnFailure { get; init; } = true;
    /// <summary>Start the step in the background and carry on with the next one; the data row waits for it at its end.</summary>
    public bool RunAsync { get; init; }
    public bool IgnoreEmpty { get; init; }
    public bool AssertEnabled { get; init; } = true;
    public bool AssertOnlyResponse { get; init; }
    public IReadOnlyList<string> Environments { get; init; } = [];
    public IReadOnlyDictionary<string, string> Headers { get => _headers; init => _headers = value; }
}

public sealed class RequestDataRow
{
    public int TestcaseIndex { get; init; }
    public int ExcelRowNumber { get; init; }
    public int TestcaseRowNumber { get; init; }
    public string Testcase { get; init; } = string.Empty;
    public string DataId { get; init; } = string.Empty;
    public IReadOnlyList<string> Dontrun { get; init; } = [];
    public IReadOnlyDictionary<string, string> Variables { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlySet<string> RedactedVariables { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
}

public sealed class AssertionDefinition
{
    public int TestcaseIndex { get; init; }
    public string Testcase { get; init; } = string.Empty;
    public string DataId { get; init; } = string.Empty;
    public string StepName { get; init; } = string.Empty;
    public string ResponsePath { get; init; } = string.Empty;
    public string AssertionVerb { get; init; } = "eq";
    public string HeaderAssertionVerb { get; init; } = "eq";
    public string ExpectedValue { get; set; } = string.Empty;
    public string? ExtractVariable { get; init; }
    public int ExcelRowNumber { get; init; }
    public int ExpectedValueColumn { get; init; }
    public int ResponseColumn { get; init; }

    /// <summary>The workbook has this column for the row but its cell is blank: nothing is checked, and the field is not reported as an unexpected response path.</summary>
    public bool Unchecked { get; init; }

    /// <summary>A copy that expects another value (used to take a known-bug tag out of the cell text).</summary>
    internal AssertionDefinition WithExpectedValue(string value)
    {
        var copy = (AssertionDefinition)MemberwiseClone();
        copy.ExpectedValue = value;
        return copy;
    }
}

public sealed class WorkbookModel
{
    public IReadOnlyList<TestcaseDefinition> Testcases { get; init; } = [];
    public IReadOnlyDictionary<(int Index, string DataId), RequestDataRow> RequestData { get; init; } = new Dictionary<(int, string), RequestDataRow>();
    public IReadOnlyDictionary<(int Index, string DataId, string StepName), IReadOnlyList<AssertionDefinition>> Assertions { get; init; } = new Dictionary<(int, string, string), IReadOnlyList<AssertionDefinition>>();
}

public sealed class RuntimeSelection
{
    public string Input { get; init; } = "0";
    public IReadOnlyList<int> Indexes { get; init; } = [];
    public string Source { get; init; } = "appsettings.json";
}

public sealed class RunResult
{
    public string RunId { get; init; } = string.Empty;
    public RuntimeSelection Selection { get; init; } = new();
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset EndedAt { get; set; }
    public string Environment { get; init; } = string.Empty;
    public List<TestcaseResult> Testcases { get; } = [];
    public bool Cancelled { get; set; }
    public RunMetrics Metrics => RunMetrics.From(Testcases.SelectMany(t => t.Requests));
}

public sealed class RunMetrics
{
    public int TotalRequests { get; init; }
    public int PassedRequests { get; init; }
    public int FailedRequests { get; init; }
    public int CancelledRequests { get; init; }
    public int AssertionFailures { get; init; }
    public double AverageDurationMs { get; init; }
    public long P50DurationMs { get; init; }
    public long P95DurationMs { get; init; }
    public long P99DurationMs { get; init; }
    public long MaxDurationMs { get; init; }
    public double RequestsPerSecond { get; init; }

    public static RunMetrics From(IEnumerable<RequestResult> source)
    {
        var requests = source.ToList();
        var durations = requests.Select(r => Math.Max(0, r.DurationMs)).OrderBy(x => x).ToList();
        var elapsedMs = requests.Count == 0 ? 0 : (requests.Max(r => r.EndedAt) - requests.Min(r => r.StartedAt)).TotalMilliseconds;
        return new RunMetrics
        {
            TotalRequests = requests.Count,
            PassedRequests = requests.Count(r => r.Result == "PASS"),
            FailedRequests = requests.Count(r => r.Result == "FAIL"),
            CancelledRequests = requests.Count(r => r.FailureCategory == FailureCategories.Cancelled),
            AssertionFailures = requests.Sum(r => r.Assertions.Count(a => a.Result == "FAIL")),
            AverageDurationMs = durations.Count == 0 ? 0 : durations.Average(),
            P50DurationMs = Percentile(durations, 0.50),
            P95DurationMs = Percentile(durations, 0.95),
            P99DurationMs = Percentile(durations, 0.99),
            MaxDurationMs = durations.Count == 0 ? 0 : durations[^1],
            RequestsPerSecond = elapsedMs <= 0 ? 0 : requests.Count / (elapsedMs / 1000d)
        };
    }

    private static long Percentile(IReadOnlyList<long> values, double percentile)
    {
        if (values.Count == 0) return 0;
        var index = Math.Clamp((int)Math.Ceiling(values.Count * percentile) - 1, 0, values.Count - 1);
        return values[index];
    }
}

public static class FailureCategories
{
    public const string Configuration = "Configuration";
    public const string WorkbookValidation = "WorkbookValidation";
    public const string Template = "Template";
    public const string VariableResolution = "VariableResolution";
    public const string RuntimeReference = "RuntimeReference";
    public const string Network = "Network";
    public const string Timeout = "Timeout";
    public const string HttpStatus = "HttpStatus";
    public const string ResponseParse = "ResponseParse";
    public const string Assertion = "Assertion";
    public const string Sql = "Sql";
    public const string FileSystem = "FileSystem";
    public const string Script = "Script";
    public const string Browser = "Browser";
    public const string Desktop = "Desktop";
    public const string Control = "Control";
    public const string Cancelled = "Cancelled";
    public const string Infrastructure = "Infrastructure";
}

public sealed class TestcaseResult
{
    public string RunId { get; init; } = string.Empty;
    public int TestcaseIndex { get; init; }
    public int ExcelRowNumber { get; init; }
    public int TestcaseRowNumber { get; init; }
    public string Testcase { get; init; } = string.Empty;
    public string DataId { get; init; } = string.Empty;
    public int Thread { get; init; }
    public int Iteration { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset EndedAt { get; set; }
    public string Environment { get; init; } = string.Empty;
    public List<RequestResult> Requests { get; } = [];
    public string Result => Requests.Any(r => r.Result == "FAIL") ? "FAILED" : Requests.Count == 0 || Requests.All(r => r.Result == "SKIPPED") ? "SKIPPED" : "PASSED";
}

public sealed class RequestResult
{
    public string RunId { get; init; } = string.Empty;
    public string RequestId { get; init; } = Guid.NewGuid().ToString("N");
    public int TestcaseIndex { get; init; }
    /// <summary>The data row's row number in the workbook and the step's position in the row; they let a list of finished steps be put in workbook order.</summary>
    public int ExcelRowNumber { get; set; }
    public int StepOrder { get; set; }
    public string Testcase { get; init; } = string.Empty;
    public string DataId { get; init; } = string.Empty;
    public string StepName { get; init; } = string.Empty;
    public string StepType { get; init; } = string.Empty;
    public int Thread { get; init; }
    public int Iteration { get; init; }
    public int SequenceOrder { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset EndedAt { get; set; }
    public int WaitMs { get; init; }
    public string WaitExpression { get; init; } = "0";
    public string Verb { get; init; } = string.Empty;
    public string TargetUrl { get; set; } = string.Empty;
    public string TemplateSource { get; init; } = string.Empty;
    public string StepConfig { get; init; } = string.Empty;
    public string ContentType { get; init; } = string.Empty;
    public string RequestHeaders { get; set; } = string.Empty;
    public string RequestBody { get; set; } = string.Empty;
    public int HttpStatus { get; set; }
    public string ResponseHeaders { get; set; } = string.Empty;
    public string ResponseBody { get; set; } = string.Empty;
    public long DurationMs { get; set; }
    public IReadOnlyDictionary<string, string> Variables { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlySet<string> RedactedVariables { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public List<CorrelationRecord> Correlations { get; } = [];
    public List<AssertionResult> Assertions { get; } = [];
    public string ErrorMessage { get; set; } = string.Empty;
    /// <summary>Which round of which loop made this result, e.g. "Poll #3" (empty outside loops).</summary>
    public string LoopRound { get; set; } = string.Empty;
    public string FailureCategory { get; set; } = string.Empty;
    public string RuntimeReference { get; set; } = string.Empty;
    public string RuntimeReferenceKey { get; set; } = string.Empty;
    public string ManualInfo { get; set; } = string.Empty;
    public string ManualComment { get; set; } = string.Empty;
    public bool ManualAction { get; set; }
    public string Environment { get; init; } = string.Empty;
    /// <summary>True when the step names an expected status (for example 404 or 500 in a negative test) and the response had it; the status then does not fail the step.</summary>
    public bool ExpectedStatusMatched { get; set; }
    public string Result => ErrorMessage.Length > 0 || Assertions.Any(a => a.Result == "FAIL") || (!ExpectedStatusMatched && HttpStatus is < 200 or >= 300) ? "FAIL" : "PASS";
}

public sealed class CorrelationRecord
{
    public string DataId { get; init; } = string.Empty;
    public string SourceStepName { get; init; } = string.Empty;
    public string ResponsePath { get; init; } = string.Empty;
    public string Variable { get; init; } = string.Empty;
    public string ExtractedValue { get; set; } = string.Empty;
    public string UsedByStepName { get; set; } = string.Empty;
}

public sealed class AssertionResult
{
    public string RunId { get; init; } = string.Empty;
    public string RequestId { get; init; } = string.Empty;
    public int TestcaseIndex { get; init; }
    public string Testcase { get; init; } = string.Empty;
    public string DataId { get; init; } = string.Empty;
    public string StepName { get; init; } = string.Empty;
    public string ResponsePath { get; init; } = string.Empty;
    public string AssertionVerb { get; init; } = "eq";
    public string AssertionType { get; init; } = "Value assertion";
    public string AssertionMeaning { get; init; } = string.Empty;
    public string ExpectedValue { get; set; } = string.Empty;
    public string ActualValue { get; set; } = string.Empty;
    /// <summary>PASS, FAIL, or KNOWN_BUG: the assertion failed, but its cell carries a &lt;bug: …&gt; tag for this environment, so it does not fail the test.</summary>
    public string Result { get; set; } = "FAIL";
    public string FailureMessage { get; init; } = string.Empty;
    /// <summary>True when the cell carries a &lt;bug: …&gt; tag for this environment (the assertion passing then means the bug may be fixed).</summary>
    public bool KnownBug { get; set; }
    public string BugDescription { get; set; } = string.Empty;
    /// <summary>The environments the tag lists (comma separated, or <c>all</c>).</summary>
    public string BugEnvironments { get; set; } = string.Empty;
    public string? ExtractVariable { get; init; }
    public int ExcelRowNumber { get; init; }
    public int ExpectedValueColumn { get; init; }
    public string Environment { get; init; } = string.Empty;
}

/// <summary>
/// The variables whose value must not be written out. For a cell that was <c>&lt;from_filepath&gt;name</c> it also remembers that
/// cell text, so a history copy can show where the content came from instead of hiding it.
/// </summary>
public sealed class RedactedVariableSet : HashSet<string>
{
    public RedactedVariableSet(IEnumerable<string> names) : base(names, StringComparer.OrdinalIgnoreCase) { }
    public Dictionary<string, string> FileCells { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>How a load test runs over time: rows starting spread over a ramp-up, each iteration at least the pacing long, and rounds until the time is up.</summary>
public sealed record LoadProfile(int RampUpSeconds, int PacingSeconds, int RunForMinutes);
