using System.Text.Json.Nodes;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Security.Cryptography;
using LoadTestingTool.Domain;
using LoadTestingTool.Reporting;

namespace LoadTestingTool.Execution;

internal sealed class RuntimeReferenceException : Exception
{
    public RuntimeReferenceException(string key, string reference)
        : base($"Missing runtime response value '{key}' for From_ reference '{reference}'.")
    {
        Key = key;
        Reference = reference;
    }

    public RuntimeReferenceException(string key, string reference, string message) : base(message)
    {
        Key = key;
        Reference = reference;
    }

    public string Key { get; }
    public string Reference { get; }
}

public sealed class TestRunner
{
    private readonly HttpClient _client; private readonly AssertionEngine _assertions; private readonly string _templatesFolder; private readonly int _timeoutSeconds; private readonly Action<RequestResult>? _requestCompleted; private readonly Action<RequestResult, string, int>? _manualPending; private readonly string _manualControlFolder; private readonly bool _allowConsoleManual; private readonly InternalLogger _logger; private readonly FeatureConfig _features; private readonly ExecutionPipeline _pipeline; private int _sequence;
    // the row (and step) being run on this async flow, stamped on every finished step so the dashboard can list steps in workbook order
    private static readonly AsyncLocal<(int Row, int Step)> Position = new();

    private static void MaskSecrets(RequestResult r)
    {
        r.TargetUrl = Secrets.Mask(r.TargetUrl); r.RequestHeaders = Secrets.Mask(r.RequestHeaders); r.RequestBody = Secrets.Mask(r.RequestBody);
        r.ResponseHeaders = Secrets.Mask(r.ResponseHeaders); r.ResponseBody = Secrets.Mask(r.ResponseBody); r.ErrorMessage = Secrets.Mask(r.ErrorMessage);
        foreach (var c in r.Correlations) c.ExtractedValue = Secrets.Mask(c.ExtractedValue);
        foreach (var a in r.Assertions) { a.ExpectedValue = Secrets.Mask(a.ExpectedValue); a.ActualValue = Secrets.Mask(a.ActualValue); }
        if (r.Variables is Dictionary<string, string> variables) foreach (var key in variables.Keys.ToList()) variables[key] = Secrets.Mask(variables[key]);
    }

    private void Publish(RequestResult result)
    {
        result.ExcelRowNumber = Position.Value.Row;
        result.StepOrder = Position.Value.Step;
        if (Secrets.Any) MaskSecrets(result);   // a value that came from ${NAME} never reaches the history or the live events
        _requestCompleted?.Invoke(result);
    }

    public TestRunner(HttpClient client, AssertionEngine assertions, string templatesFolder, int timeoutSeconds, Action<RequestResult>? requestCompleted = null, InternalLogger? logger = null, FeatureConfig? features = null, Action<RequestResult, string, int>? manualPending = null, string? manualControlFolder = null, bool allowConsoleManual = false)
    {
        _client = client; _assertions = assertions; _templatesFolder = templatesFolder; _timeoutSeconds = Math.Max(1, timeoutSeconds); _requestCompleted = requestCompleted; _manualPending = manualPending; _manualControlFolder = manualControlFolder ?? string.Empty; _allowConsoleManual = allowConsoleManual; _logger = logger ?? new InternalLogger(string.Empty, "disabled", "disabled", false); _features = features ?? new FeatureConfig { WorkspaceRoot = Directory.GetCurrentDirectory() };
        _pipeline = new ExecutionPipeline(new StepExecutorRegistry([new GraphQlStepExecutor(_client), new GraphQlStepExecutor(_client, flattenCaseQl: true), new BrowserStepExecutor(), new LoadTestingTool.Execution.Desktop.DesktopStepExecutor(), new LoadTestingTool.Execution.WebFlow.WebFlowStepExecutor(), new FileStepExecutor(), new SqlStepExecutor(_features), new MailStepExecutor(), new WebSocketStepExecutor(_client), new ProgramStepExecutor(), new FileServerStepExecutor(), new QueueStepExecutor(), new CSharpScriptStepExecutor()]));
    }

    /// <summary>What the steps of one data row share: the extracted values, where they came from, the request cells and the loop variables. An asynchronous step works on its own copy.</summary>
    private sealed class RowState(Dictionary<string, string> correlation, Dictionary<string, CorrelationRecord> sources, Dictionary<string, string> references, Dictionary<string, string> loopVars)
    {
        public Dictionary<string, string> Correlation { get; } = correlation;
        public Dictionary<string, CorrelationRecord> Sources { get; } = sources;
        public Dictionary<string, string> References { get; } = references;
        public Dictionary<string, string> LoopVars { get; } = loopVars;
        /// <summary>The variable names of the innermost loop the running step is inside (<c>i</c>, <c>item</c>, <c>index</c>, <c>round</c>); a condition may write them without underscores.</summary>
        public string[] InnerLoopNames { get; set; } = [];
        public RowState Clone() => new(new(Correlation, StringComparer.OrdinalIgnoreCase), new(Sources, StringComparer.OrdinalIgnoreCase), new(References, StringComparer.OrdinalIgnoreCase), new(LoopVars, StringComparer.OrdinalIgnoreCase)) { InnerLoopNames = InnerLoopNames };
    }

    private sealed class BackgroundStep(string stepName, Task<bool> task, RowState state, Dictionary<string, string> before)
    {
        public string StepName { get; } = stepName;
        public Task<bool> Task { get; } = task;
        public RowState State { get; } = state;
        public Dictionary<string, string> Before { get; } = before;
        public bool Merged { get; set; }
    }

    public async Task RunAsync(TestcaseDefinition testcase, WorkbookModel workbook, RunResult run, CancellationToken cancellationToken, string environment = "", string executionMode = "parallel", IReadOnlySet<string>? selectedDataIds = null, int threads = 1, int iterations = 1, int threadIntervalMs = 0, int iterationIntervalMs = 0, int maxConcurrentRows = 100, Action<TestcaseResult>? rowCompleted = null)
    {
        MailStepExecutor.StartReceivers(workbook);   // a Mail step with server=smtp://… needs its receiver listening before the system sends the mail
        var dataRows = workbook.RequestData.Values.Where(r => r.TestcaseIndex == testcase.TestcaseIndex && (selectedDataIds is null || selectedDataIds.Contains(r.DataId))).OrderBy(r => r.DataId, StringComparer.OrdinalIgnoreCase).ToList();
        _logger.Section($"TESTCASE {testcase.TestcaseIndex}: {testcase.Testcase} - START");
        _logger.Info($"Testcase summary | dataRows={dataRows.Count} | steps={testcase.Steps.Count} | environment={environment}");
        var sequential = executionMode.Equals("loop", StringComparison.OrdinalIgnoreCase) || executionMode.Equals("sequential", StringComparison.OrdinalIgnoreCase);
        var workerCount = sequential ? 1 : Math.Clamp(maxConcurrentRows, 1, 100);
        var iterationCount = Math.Max(1, iterations);
        var workerInterval = Math.Max(0, threadIntervalMs);
        var iterationInterval = Math.Max(0, iterationIntervalMs);
        _logger.Info($"Execution mode: {(sequential ? "sequential" : "parallel rows")}; maxConcurrentRows={workerCount}; configuredThreads={Math.Max(1, threads)}; iterations={iterationCount}; threadIntervalMs={workerInterval}; iterationIntervalMs={iterationInterval}");
        var nextWorker = 0;
        var profile = Profile;
        var deadline = profile.RunForMinutes > 0 ? DateTimeOffset.Now.AddMinutes(profile.RunForMinutes) : DateTimeOffset.MaxValue;
        if (profile.RampUpSeconds > 0 || profile.PacingSeconds > 0 || profile.RunForMinutes > 0) _logger.Info($"Load profile: ramp-up {profile.RampUpSeconds} s; pacing {profile.PacingSeconds} s; run for {profile.RunForMinutes} min");
        IEnumerable<(RequestDataRow data, int iteration)> executionUnits = LoadTestingTool.Execution.Agents.RowShare.Current is { } share
            ? share.Filter(dataRows, iterationCount, sequential).Select(u => (data: u.Data, iteration: u.Iteration)).ToList()   // this runner does one part of a run shared out over agents
            : profile.RunForMinutes > 0 ? Timed(dataRows, profile.RunForMinutes > 0 && iterations <= 1 ? int.MaxValue : iterationCount, deadline)   // more rounds until the time is up
            : dataRows.SelectMany(data => Enumerable.Range(1, iterationCount).Select(iteration => (data, iteration))).ToList();
        await Parallel.ForEachAsync(executionUnits, new ParallelOptions { MaxDegreeOfParallelism = workerCount, CancellationToken = cancellationToken }, async (unit, token) =>
        {
                var data = unit.data;
                var iteration = unit.iteration;
                var unitNumber = Interlocked.Increment(ref nextWorker) - 1;
                var threadId = unitNumber % workerCount + 1;
                var unitStarted = DateTimeOffset.Now;
                // the first round of the parallel rows starts spread out: over the ramp-up time, or one start interval apart
                if (unitNumber < workerCount && unitNumber > 0)
                {
                    var delayMs = profile.RampUpSeconds > 0 ? (long)profile.RampUpSeconds * 1000 * unitNumber / workerCount : (long)unitNumber * workerInterval;
                    if (delayMs > 0) await Task.Delay(TimeSpan.FromMilliseconds(delayMs), token);
                    unitStarted = DateTimeOffset.Now;
                }
                using var rowPlace = await RunGuard.EnterRowAsync(token);   // the run's safe number of rows at a time, and the live guard while the PC is nearly full
                _logger.Section($"DATA ROW {data.DataId} | thread={threadId} | iteration={iteration}");
                var testcaseResult = new TestcaseResult { RunId = run.RunId, TestcaseIndex = testcase.TestcaseIndex, ExcelRowNumber = data.ExcelRowNumber, TestcaseRowNumber = data.TestcaseRowNumber, Testcase = testcase.Testcase, DataId = data.DataId, Thread = threadId, Iteration = iteration, Environment = environment, StartedAt = DateTimeOffset.Now };
                var rowState = new RowState(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), new Dictionary<string, CorrelationRecord>(StringComparer.OrdinalIgnoreCase), data.Variables.ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase), new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)); var stepOrder = 0;
                // Steps marked "async" run on a private copy of this state; what they extracted is merged into the row's own state by the main flow (before a later step, or at the end of the row).
                var activeState = new AsyncLocal<RowState?>();
                RowState S() => activeState.Value ?? rowState;
                var background = new List<BackgroundStep>();
                var asyncStop = 0;
                var executionContext = new LoadTestingTool.Domain.ExecutionContext();
                var rowKey = RunValueMemory.RowKey(testcase.TestcaseIndex, data.DataId, iteration, environment);
                InsertedValues.Begin();
                GeneratedTokens.Scope.Value = new GeneratedTokens.RowScope(rowKey);   // random numbers, GUIDs and dates are made when a step needs them, fresh for every row and iteration
                if (RunValueMemory.Active is { Reuse: true } rowMemory)
                    foreach (var saved in rowMemory.PreviousRow(rowKey)) S().Correlation[saved.Key] = saved.Value;   // what earlier steps extracted in the last run
                
                static void AddRequest(TestcaseResult into, RequestResult r)
                {
                    r.LoopRound = LoopRoundLabel(GeneratedTokens.Scope.Value?.Round);
                    lock (into.Requests) into.Requests.Add(r);   // steps running in the background add theirs too
                }
                // Merges what finished asynchronous steps extracted into the current state. Only the flow that owns the state calls it, so no lock is needed.
                void MergeFinished()
                {
                    foreach (var item in background.Where(b => !b.Merged && b.Task.IsCompleted).ToList())
                    {
                        item.Merged = true;
                        if (item.Task.IsCanceled) continue;
                        if (item.Task.IsFaulted) { _logger.Error($"ASYNC STEP FAILED | step={item.StepName} | {item.Task.Exception?.GetBaseException().Message}"); Volatile.Write(ref asyncStop, 1); continue; }
                        foreach (var pair in item.State.Correlation)
                            if (!item.Before.TryGetValue(pair.Key, out var was) || was != pair.Value) S().Correlation[pair.Key] = pair.Value;
                        foreach (var pair in item.State.Sources) S().Sources.TryAdd(pair.Key, pair.Value);
                        if (!item.Task.Result) Volatile.Write(ref asyncStop, 1);   // it failed with "stop on failure": the steps that have not started do not start
                    }
                }
                // The wait of a step is how it gives asynchronous steps time: whatever they extracted meanwhile is available to this step's variables.
                void RefreshFromFinishedAsyncSteps(Dictionary<string, string> variables)
                {
                    if (background.Count == 0) return;
                    MergeFinished();
                    foreach (var pair in S().Correlation)
                    {
                        if (executionContext.TryGet(pair.Key, out var existing) && existing is not string) continue;
                        variables[pair.Key] = pair.Value;
                        executionContext.Set(pair.Key, pair.Value, VariableScope.Iteration);
                    }
                }
                async Task JoinBackgroundAsync()
                {
                    var pending = background.Where(b => !b.Merged).Select(b => b.Task).ToList();
                    if (pending.Count > 0) _logger.Info($"ASYNC WAIT | waiting for {pending.Count} asynchronous step(s) to end before the row ends");
                    try { await Task.WhenAll(pending); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) { /* each failure is logged by MergeFinished */ }
                    MergeFinished();
                }
                async Task<bool> RunStepAsync(RequestStep request)   // false = stop this data row
                {
                    MergeFinished();
                    if (token.IsCancellationRequested) { _logger.Info($"STEP SKIPPED | reason=the run was stopped | step={request.StepName}"); return false; }   // Stop: no further step starts, whatever Stop on failure says
                    if (Volatile.Read(ref asyncStop) != 0) { _logger.Info($"STEP SKIPPED | reason=an asynchronous step failed and stops the row | step={request.StepName}"); return false; }
                    Position.Value = (data.ExcelRowNumber, stepOrder + 1);
                    _logger.Info($"---- STEP {stepOrder + 1}: {request.StepName} | type={request.StepType.WireName()} | dataid={data.DataId} | iteration={iteration} ----");
                    InlineScriptRunner.Origin = $"testcase={testcase.Testcase}; dataid={data.DataId}; step={request.StepName}; environment={(environment.Length == 0 ? "default" : environment)}; iteration={iteration}";
                    if (data.Dontrun.Contains(request.StepName, StringComparer.OrdinalIgnoreCase))
                    {
                        _logger.Info($"STEP SKIPPED | reason=request.dontrun | step={request.StepName}");
                        return true;
                    }
                    if (!request.Enabled) { _logger.Info($"STEP SKIPPED | reason=disabled | step={request.StepName}"); return true; }
                    if (OneUser.Wanted(request) && !OneUser.Claim(testcase.Testcase, request.StepName, environment, data.DataId)) { _logger.Info($"STEP SKIPPED | reason=one user only (another row runs it) | step={request.StepName}"); return true; }
                    if (request.RunAsync && activeState.Value is null)
                    {
                        // Start it in the background on a private copy of the row's state and carry on with the next step.
                        var state = S().Clone();
                        var before = new Dictionary<string, string>(state.Correlation, StringComparer.OrdinalIgnoreCase);
                        _logger.Info($"STEP ASYNC | started in the background, the next step does not wait | step={request.StepName}");
                        var task = Task.Run(async () => { activeState.Value = state; return await RunStepBodyAsync(request); }, token);
                        background.Add(new BackgroundStep(request.StepName, task, state, before));
                        return true;
                    }
                    return await RunStepBodyAsync(request);
                }
                async Task<bool> RunStepBodyAsync(RequestStep request)
                {
                    RelativeScope.Current = new RelativeScope { PreviousStep = PreviousRequestStep(request), LastRound = RelativeScope.Current?.LastRound };
                    if (request.StepType == StepType.Call) return await RunCallAsync(request);
                    if (request.StepType.IsControl()) return await RunControlAsync(request);
                    Dictionary<string, string> variables;
                    IReadOnlySet<string> redactedVariables;
                    try
                    {
                        RunValueMemory.StepScope.Value = $"{rowKey}|{request.StepName}";
                        RunValueMemory.StepName.Value = request.StepName;
                        variables = StepVariables(data, request.StepName);
                        redactedVariables = StepRedactedVariables(data, request.StepName);
                        var cellVariables = variables.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);   // the step's own request cells (not env or earlier responses)
                        if (!string.IsNullOrWhiteSpace(environment)) variables["env"] = environment;
                        foreach (var pair in S().Correlation)
                        {
                            // A binary File step publishes a typed reference into the execution
                            // context. Do not replace it with the serialized response/S().Correlation
                            // string before a later HTTP step consumes _variable_, _*variable*_,
                            // or BodyFileVariable.
                            if (executionContext.TryGet(pair.Key, out var existing) && existing is not string) continue;
                            variables[pair.Key] = pair.Value;
                        }
                        foreach (var loopVar in S().LoopVars) variables[loopVar.Key] = loopVar.Value;   // _i_, _item_ ... of the loops this step is inside
                        foreach (var variable in variables) executionContext.Set(variable.Key, variable.Value, VariableScope.Iteration);
                        var fileVariables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        var fileCells = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var key in variables.Keys.ToList())
                        {
                            // <from_filepath>name / <from_filepath_base64>name: the whole cell is the content of a file, read now.
                            if (cellVariables.Contains(key) && FileTokens.TryParse(variables[key], out var fileMode, out var filePath, out var fileSelector))
                            {
                                var cellText = variables[key];
                                try
                                {
                                    (string Value, int Bytes, string FileName) loaded;
                                    if (fileMode == FileTokens.Mode.Binary)
                                    {
                                        // A binary reference that streams: the cell becomes the marker, the typed reference sits in the context.
                                        var reference = await FileTokens.ReferenceAsync(_features.WorkspaceRoot, filePath, token);
                                        executionContext.Set(key, reference, VariableScope.Iteration);
                                        loaded = ($"_*{key}*_", (int)reference.SizeBytes, Path.GetFileName(reference.Path));
                                    }
                                    else loaded = await FileTokens.LoadAsync(_features.WorkspaceRoot, fileMode, filePath, token, fileSelector);
                                    variables[key] = loaded.Value;
                                    fileVariables.Add(key);
                                    fileCells[key] = cellText.Trim();
                                    _logger.Info($"FILE VALUE | step={request.StepName} | variable={key} | file={loaded.FileName} | {(fileMode == FileTokens.Mode.Base64 ? "base64 of " : string.Empty)}{loaded.Bytes} bytes | content not logged");
                                }
                                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                                {
                                    throw new RuntimeReferenceException(key, $"{FileTokens.Prefix(fileMode)}{filePath}", ex.Message);
                                }
                                continue;
                            }
                            variables[key] = await ResolveDynamicValueAsync(variables[key], S().Correlation, S().References, executionContext, token);
                        }
                        if (fileVariables.Count > 0)
                        {
                            var withFiles = new RedactedVariableSet(redactedVariables.Concat(fileVariables));
                            foreach (var cell in fileCells) withFiles.FileCells[cell.Key] = cell.Value;
                            redactedVariables = withFiles;
                        }   // file content never goes to the log or the history
                    }
                    catch (RuntimeReferenceException ex)
                    {
                        var failure = CreateRuntimeReferenceFailure(run, testcase, data.DataId, request, Interlocked.Increment(ref stepOrder), threadId, iteration, environment, ex);
                        AddRequest(testcaseResult, failure);
                        Publish(failure);
                        _logger.Warn($"Stopping current data row after missing runtime reference. testcase={testcase.TestcaseIndex}; dataid={data.DataId}; stepName={request.StepName}; iteration={iteration}; reference={ex.Reference}");
                        return false;
                    }
                    foreach (var variable in variables) executionContext.Set(variable.Key, variable.Value, VariableScope.Iteration);
                    var waitExpression = await ResolveDynamicValueAsync(request.WaitExpression, S().Correlation, S().References, executionContext, token);
                    waitExpression = Substitute(waitExpression, variables).Trim();
                    if (!string.IsNullOrWhiteSpace(waitExpression) && !waitExpression.Equals("0", StringComparison.OrdinalIgnoreCase))
                    {
                        if (int.TryParse(waitExpression, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var waitMs) && waitMs >= 0)
                        {
                            if (waitMs > 0) { _logger.Info($"Waiting {waitMs} ms before dataid={data.DataId}, step {request.StepName}."); await Task.Delay(waitMs, token); RefreshFromFinishedAsyncSteps(variables); }
                        }
                        else
                        {
                            var manualWait = await ExecuteActionManualAsync(run, testcase, data.DataId, request, variables, waitExpression, Interlocked.Increment(ref stepOrder), threadId, iteration, token, environment, waitDriven: true);
                            AddRequest(testcaseResult, manualWait);
                            if (manualWait.Result == "FAIL") return false;
                        }
                    }
                    foreach (var source in S().Sources.Values) if (string.IsNullOrWhiteSpace(source.UsedByStepName) || !source.UsedByStepName.Split(',', StringSplitOptions.TrimEntries).Contains(request.StepName, StringComparer.OrdinalIgnoreCase)) source.UsedByStepName = string.IsNullOrWhiteSpace(source.UsedByStepName) ? request.StepName : $"{source.UsedByStepName},{request.StepName}";
                    var definitions = workbook.Assertions.GetValueOrDefault((request.TestcaseIndex, data.DataId, request.StepName)) ?? [];
                    var result = request.StepType == StepType.ActionManual
                        ? await ExecuteActionManualAsync(run, testcase, data.DataId, request, variables, await ManualMessageAsync(request, variables, S().Correlation, S().References, executionContext, token), Interlocked.Increment(ref stepOrder), threadId, iteration, token, environment)
                        : await ExecuteRequestAsync(run, testcase, data.DataId, request, variables, redactedVariables, definitions, S().References, Interlocked.Increment(ref stepOrder), threadId, iteration, S().Correlation, S().Sources, executionContext, token, environment);
                    AddRequest(testcaseResult, result);
                    foreach (var (outName, outSource) in StepOutputs.Parse(request.StepConfig))
                    {
                        if (StepOutputs.Check(outName, outSource) is { } outProblem) { _logger.Warn($"OUTPUT IGNORED | step={request.StepName} | {outProblem}"); continue; }
                        var outKey = StepOutputs.KeyFor(request.StepName, outSource);
                        var outValue = S().Correlation.TryGetValue(outKey, out var found) ? found : string.Empty;
                        S().Correlation[outName] = outValue;
                        if (!S().Correlation.ContainsKey(outKey)) _logger.Warn($"OUTPUT EMPTY | step={request.StepName} | {outName} | the response has no '{outSource}'");
                        else _logger.Info($"OUTPUT | step={request.StepName} | {outName}={(outValue.Length > 80 ? outValue[..77] + "…" : outValue)}");
                    }
                    if (result.FailureCategory.Equals("RuntimeReference", StringComparison.OrdinalIgnoreCase)) { _logger.Warn($"Stopping current data row after missing runtime reference. dataid={data.DataId}; step={request.StepName}; iteration={iteration}; remaining rows will continue."); return false; }
                    if (result.Result == "FAIL" && request.StopOnFailure) { _logger.Warn($"Stopping current data row after failed dataid={data.DataId}, step {request.StepName} because stopOnFailure=true."); return false; }
                    return true;
                }
                // the steps a control step finds its children in: the testcase's own, or those of the testcase a Call step is running
                IReadOnlyList<RequestStep> scopeSteps = testcase.Steps;
                var callDepth = 0;
                string? PreviousRequestStep(RequestStep current)
                {
                    var list = scopeSteps.ToList();
                    var at = list.FindIndex(x => ReferenceEquals(x, current));
                    for (var i = at - 1; i >= 0; i--) if (!list[i].StepType.IsControl() && list[i].TestcaseIndex == current.TestcaseIndex) return list[i].StepName;
                    return null;
                }
                async Task<bool> RunCallAsync(RequestStep call)
                {
                    string? FailCall(string message)
                    {
                        var failure = CreateControlFailure(run, testcase, data.DataId, call, Interlocked.Increment(ref stepOrder), threadId, iteration, environment, message);
                        AddRequest(testcaseResult, failure); Publish(failure);
                        _logger.Warn($"CALL FAILED | step={call.StepName} | {message}");
                        return null;
                    }
                    var target = StepConfig.Read<CallStepOptions>(call).Testcase.Trim();
                    var called = workbook.Testcases.FirstOrDefault(t => t.Testcase.Equals(target, StringComparison.OrdinalIgnoreCase));
                    if (called is null) { FailCall($"Call '{call.StepName}': there is no testcase called '{target}'."); return false; }
                    if (called.TestcaseIndex == testcase.TestcaseIndex) { FailCall($"Call '{call.StepName}': a testcase cannot call itself."); return false; }
                    if (callDepth >= 8) { FailCall($"Call '{call.StepName}': testcases call each other too deep (more than 8 levels): '{target}' calls back."); return false; }
                    var saved = scopeSteps;
                    scopeSteps = called.Steps; callDepth++;
                    _logger.Info($"CALL | step={call.StepName} | testcase={called.Testcase} | steps={called.Steps.Count}");
                    try { return await RunSequenceAsync(called.Steps.Where(step => step.Parent.Length == 0 || !called.Steps.Any(p => p.StepName.Equals(step.Parent, StringComparison.OrdinalIgnoreCase)))); }
                    finally { scopeSteps = saved; callDepth--; }
                }
                async Task<bool> RunSequenceAsync(IEnumerable<RequestStep> steps)
                {
                    foreach (var step in steps) if (!await RunStepAsync(step)) return false;
                    return true;
                }
                // If, While, For and ForEach: they send nothing themselves, they decide whether, how often and over what their steps run.
                async Task<bool> RunControlAsync(RequestStep control)
                {
                    var config = ControlConfig.Parse(control.StepConfig);
                    var onFailure = config.GetValueOrDefault("onfailure", "stop").Trim().ToLowerInvariant();
                    bool FailControl(string message)
                    {
                        var failure = CreateControlFailure(run, testcase, data.DataId, control, Interlocked.Increment(ref stepOrder), threadId, iteration, environment, message);
                        AddRequest(testcaseResult, failure);
                        Publish(failure);
                        _logger.Warn($"CONTROL STEP FAILED | step={control.StepName} | {message}");
                        return false;
                    }
                    // <Step>.output (and <Step>.index for loops) is always available to later steps; it also becomes a small result row the response sheet can check.
                    string? pendingOutput = null, pendingIndex = null;
                    async Task EmitAsync(string output, string? index)
                    {
                        var key = control.StepName;
                        S().Correlation[$"{key}.output"] = output;
                        if (index is not null) S().Correlation[$"{key}.index"] = index;
                        var now = DateTimeOffset.Now;
                        var body = new System.Text.Json.Nodes.JsonObject { ["output"] = output };
                        if (index is not null) body["index"] = index;
                        var row = new RequestResult
                        {
                            RunId = run.RunId, RequestId = $"CTL-{Interlocked.Increment(ref _sequence):D8}", TestcaseIndex = control.TestcaseIndex, Testcase = testcase.Testcase, DataId = data.DataId,
                            StepName = control.StepName, StepType = control.StepType.WireName(), Thread = threadId, Iteration = iteration, SequenceOrder = Interlocked.Increment(ref stepOrder), StartedAt = now, EndedAt = now,
                            Verb = control.StepType.WireName(), StepConfig = control.StepConfig, HttpStatus = 200, ResponseBody = body.ToJsonString(), Environment = environment
                        };
                        var defs = workbook.Assertions.GetValueOrDefault((control.TestcaseIndex, data.DataId, control.StepName)) ?? [];
                        if (defs.Count == 0 && config.TryGetValue("rows", out var rowsSetting) && rowsSetting.Trim().ToLowerInvariant() is "no" or "false" or "off" or "0") return;   // rows switched off and nothing checks them
                        if (control.AssertEnabled && defs.Count > 0)
                        {
                            var (plain, bugs) = BugTag.Strip(defs, environment);
                            var resolved = await ResolveAssertionReferencesAsync(plain, S().Correlation, S().References, executionContext, token);
                            var evaluated = _assertions.Evaluate(row.ResponseBody, "json", resolved, run.RunId, row.RequestId, 200, control.IgnoreEmpty, control.AssertOnlyResponse, null);
                            BugTag.Apply(evaluated, bugs);
                            row.Assertions.AddRange(evaluated);
                            if (row.Assertions.Any(a => a.Result == "FAIL")) row.FailureCategory = FailureCategories.Assertion;
                        }
                        AddRequest(testcaseResult, row);
                        Publish(row);
                    }
                    IEnumerable<RequestStep> Inside(bool elseBranch) => scopeSteps.Where(step => step.Parent.Equals(control.StepName, StringComparison.OrdinalIgnoreCase) && step.InElse == elseBranch).ToList();
                    async Task<string> TextAsync(string text)
                    {
                        var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var pair in S().Correlation) vars[pair.Key] = pair.Value;
                        foreach (var pair in StepVariables(data, control.StepName)) vars[pair.Key] = pair.Value;   // the request columns of this step (_to_ = Step.to) and the shared ones
                        foreach (var pair in S().LoopVars) vars[pair.Key] = pair.Value;
                        if (!string.IsNullOrWhiteSpace(environment)) vars["env"] = environment;
                        var resolved = await ResolveDynamicValueAsync(text ?? string.Empty, S().Correlation, S().References, executionContext, token);
                        return Substitute(resolved, vars).Trim();
                    }
                    async Task<long> NumberAsync(string key, long fallback, bool required = false)
                    {
                        if (!config.TryGetValue(key, out var text) || string.IsNullOrWhiteSpace(text))
                            return required ? throw new InvalidDataException($"'{key}' is missing in the step config.") : fallback;
                        var resolved = await TextAsync(text);
                        return long.TryParse(resolved, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : throw new InvalidDataException($"'{key}' must be a whole number, but it is '{resolved}'.");
                    }
                    async Task<bool> ConditionTextAsync(string? text)
                    {
                        if (!ConditionScript.IsScript(text)) return ConditionEvaluator.Evaluate(await TextAsync(text ?? string.Empty));
                        var names = S().Correlation.Keys.Concat(S().LoopVars.Keys).Concat(StepVariables(data, control.StepName).Keys).Append("env").ToList();
                        return await ConditionScript.EvaluateAsync(text!, names, TextAsync, token);
                    }
                    async Task<bool> ConditionAsync() => await ConditionTextAsync(string.IsNullOrWhiteSpace(control.Condition) ? control.Condition : LoopConditionText.WithPlainNames(control.Condition, S().InnerLoopNames));
                    var totalMs = control.ResponseTimeoutMs > 0 ? control.ResponseTimeoutMs : control.TimeoutSeconds > 0 ? control.TimeoutSeconds * 1000L : 0L;
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    // 0 = next round, 1 = leave the loop, 2 = stop the data row, 3 = the whole loop took longer than its timeout
                    Dictionary<string, string>? endOfLastRound = null;   // what the steps gave at the end of the previous round, for @lastround
                    async Task<int> RoundAsync(int number)
                    {
                        RelativeScope.Current = new RelativeScope { PreviousStep = RelativeScope.Current?.PreviousStep, LastRound = endOfLastRound };
                        if (token.IsCancellationRequested) return 2;   // Stop: the loop ends now, even with On failure = continue
                        if (totalMs > 0 && watch.ElapsedMilliseconds > totalMs) return 3;
                        var scope = GeneratedTokens.Scope.Value;
                        var outer = scope?.Round ?? string.Empty;
                        if (scope is not null) scope.Round = $"{outer}/{control.StepName}#{number}";   // new random numbers, GUIDs and dates every round
                        _logger.Info($"LOOP ROUND | loop={control.StepName} | type={control.StepType.WireName()} | round={number}");
                        if (pendingOutput is not null) await EmitAsync(pendingOutput, pendingIndex);
                        try { return await RunSequenceAsync(Inside(false)) ? 0 : onFailure switch { "continue" => 0, "break" => 1, _ => 2 }; }
                        finally { if (scope is not null) scope.Round = outer; endOfLastRound = new Dictionary<string, string>(S().Correlation, StringComparer.OrdinalIgnoreCase); }
                    }
                    async Task<bool> LoopAsync(string variable, IEnumerable<string> values, string? indexName, IReadOnlyList<IReadOnlyDictionary<string, string>>? records = null, IReadOnlyList<string>? fields = null)
                    {
                        var fieldNames = (fields ?? []).Select(f => variable + "." + f).ToList();
                        var savedFields = fieldNames.ToDictionary(n => n, n => S().LoopVars.TryGetValue(n, out var old) ? old : null);
                        S().LoopVars.TryGetValue(variable, out var savedValue);
                        var savedIndex = indexName is not null && S().LoopVars.TryGetValue(indexName, out var oldIndex) ? oldIndex : null;
                        var savedNames = S().InnerLoopNames;
                        S().InnerLoopNames = new[] { variable }.Concat(fieldNames).Concat(indexName is null ? [] : new[] { indexName }).ToArray();
                        try
                        {
                            var round = 0;
                            var position = 0;
                            var skipWhen = config.GetValueOrDefault("skipwhen");
                            var stopWhen = config.GetValueOrDefault("stopwhen");
                            async Task<bool> MetAsync(string? text) => !string.IsNullOrWhiteSpace(text)
                                && await ConditionTextAsync(LoopConditionText.WithPlainNames(text, new[] { variable }.Concat(fieldNames).Concat(indexName is null ? [] : new[] { indexName })));
                            foreach (var value in values)
                            {
                                S().LoopVars[variable] = value;
                                if (records is not null && position < records.Count)
                                    foreach (var field in fields ?? []) S().LoopVars[variable + "." + field] = records[position].GetValueOrDefault(field) ?? string.Empty;
                                if (indexName is not null) S().LoopVars[indexName] = position.ToString(System.Globalization.CultureInfo.InvariantCulture);
                                position++;
                                if (await MetAsync(skipWhen)) { _logger.Info($"LOOP SKIP | step={control.StepName} | {variable}={value} | skipwhen={skipWhen}"); continue; }
                                _logger.Info($"LOOP ROUND | step={control.StepName} | round={round + 1} | {variable}={value}");
                                round++;
                                pendingOutput = value; pendingIndex = (position - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                                var outcome = await RoundAsync(round);
                                if (outcome == 1) break;
                                if (outcome == 2) return false;
                                if (outcome == 3) return FailControl($"The loop ran longer than its timeout ({totalMs} ms) after {round - 1} rounds.");
                                if (await MetAsync(stopWhen)) { _logger.Info($"LOOP STOP | step={control.StepName} | after round {round} | stopwhen={stopWhen}"); break; }
                            }
                            return true;
                        }
                        finally
                        {
                            S().InnerLoopNames = savedNames;
                            if (savedValue is null) S().LoopVars.Remove(variable); else S().LoopVars[variable] = savedValue;
                            foreach (var (name, old) in savedFields) { if (old is null) S().LoopVars.Remove(name); else S().LoopVars[name] = old; }
                            if (indexName is not null) { if (savedIndex is null) S().LoopVars.Remove(indexName); else S().LoopVars[indexName] = savedIndex; }
                        }
                    }
                    try
                    {
                        var max = await NumberAsync("max", control.StepType == StepType.While ? 100 : control.StepType == StepType.Poll ? 30 : 10000);
                        totalMs = await NumberAsync("timeoutms", totalMs);   // the whole loop; checked between rounds, a running step has its own timeout
                        switch (control.StepType)
                        {
                            case StepType.If:
                            {
                                var met = await ConditionAsync();
                                _logger.Info($"IF | step={control.StepName} | condition={control.Condition} | result={met}");
                                await EmitAsync(met ? "true" : "false", null);
                                return await RunSequenceAsync(Inside(!met));
                            }
                            case StepType.Transaction:
                            {
                                // the steps inside are one transaction: one name and one time (from the first of them starting to the last one ending), judged against the limit
                                var name = (await TextAsync(config.GetValueOrDefault("name", control.StepName))) is { Length: > 0 } given ? given : control.StepName;
                                var limit = LoadTestingTool.Execution.WebFlow.TransactionLog.LimitFor(name, config.GetValueOrDefault("sla") ?? config.GetValueOrDefault("limit"));
                                var timer = System.Diagnostics.Stopwatch.StartNew();
                                var inside = await RunSequenceAsync(Inside(false));
                                var ms = timer.ElapsedMilliseconds;
                                LoadTestingTool.Execution.WebFlow.TransactionLog.Add(name, ms, limit);
                                S().Correlation[$"{control.StepName}.ms"] = ms.ToString(System.Globalization.CultureInfo.InvariantCulture);
                                _logger.Info($"TRANSACTION | step={control.StepName} | name={name} | ms={ms} | limit={limit} | steps ok={inside}");
                                await EmitAsync(ms.ToString(System.Globalization.CultureInfo.InvariantCulture), null);
                                if (!inside) return onFailure == "continue";
                                if (limit > 0 && ms > limit) return FailControl($"Transaction '{name}' took {ms} ms, more than its limit of {limit} ms.");
                                return true;
                            }
                            case StepType.For:
                            {
                                var from = await NumberAsync("from", 1);
                                var by = await NumberAsync("step", 1);
                                if (by == 0) return FailControl("'step' cannot be 0.");
                                var to = config.ContainsKey("to") ? await NumberAsync("to", 0) : config.ContainsKey("count") ? from + (await NumberAsync("count", 0) - 1) * by : throw new InvalidDataException("Give 'to' or 'count' in the step config.");
                                var values = new List<string>();
                                for (var value = from; by > 0 ? value <= to : value >= to; value += by)
                                {
                                    if (values.Count >= max) return FailControl($"The loop would run more than {max} rounds (set 'max' to allow more).");
                                    values.Add(value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                                }
                                return await LoopAsync(config.GetValueOrDefault("var", "i"), values, null);
                            }
                            case StepType.ForEach:
                            {
                                var values = new List<string>();
                                IReadOnlyList<IReadOnlyDictionary<string, string>>? records = null; IReadOnlyList<string>? fields = null;
                                if (config.TryGetValue("file", out var fileText) && !string.IsNullOrWhiteSpace(fileText))
                                {
                                    // rows of a CSV / Excel / JSON file: item.<column> per round
                                    var options = new RowSourceOptions
                                    {
                                        Format = await TextAsync(config.GetValueOrDefault("format", "")), Sheet = await TextAsync(config.GetValueOrDefault("sheet", "")),
                                        Delimiter = await TextAsync(config.GetValueOrDefault("delimiter", "")), Column = await TextAsync(config.GetValueOrDefault("column", "")),
                                        JsonPath = await TextAsync(config.GetValueOrDefault("path", "$")),
                                        Header = !(await TextAsync(config.GetValueOrDefault("header", "yes"))).Trim().ToLowerInvariant().Equals("no"),
                                        Skip = int.TryParse(await TextAsync(config.GetValueOrDefault("skip", "0")), out var skip) ? skip : 0,
                                        Take = int.TryParse(await TextAsync(config.GetValueOrDefault("take", "0")), out var take) ? take : 0
                                    };
                                    RowSet rows;
                                    try { rows = RowSources.FromFile(_features.WorkspaceRoot, (await TextAsync(fileText)).Trim(), options); }
                                    catch (InvalidDataException ex) { return FailControl(ex.Message); }
                                    values.AddRange(rows.Values); records = rows.Records; fields = rows.Columns;
                                }
                                else
                                {
                                    var source = await TextAsync(config.TryGetValue("items", out var itemsText) ? itemsText : throw new InvalidDataException("'items' is missing in the step config (a JSON array, a <From_response_...> reference, a comma list, or 'file' to read a CSV / Excel / JSON file)."));
                                    if (source.StartsWith('['))
                                    {
                                        using var document = JsonDocument.Parse(source);
                                        foreach (var element in document.RootElement.EnumerateArray()) values.Add(element.ValueKind == JsonValueKind.String ? element.GetString() ?? string.Empty : element.GetRawText());
                                        // objects in the array also give item.<field> per round
                                        var set = RowSources.FromJsonArray(document.RootElement);
                                        if (set.Records is not null && set.Records.Count == values.Count) { records = set.Records; fields = set.Columns; }
                                    }
                                    else values.AddRange(source.Split(config.GetValueOrDefault("separator", ","), StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                                }
                                if (values.Count > max) return FailControl($"The list has {values.Count} items, more than 'max' ({max}).");
                                return await LoopAsync(config.GetValueOrDefault("var", "item"), values, config.GetValueOrDefault("index", "index"), records, fields);
                            }
                            default:   // While
                            {
                                var isPoll = control.StepType == StepType.Poll;   // Poll = wait UNTIL the condition holds: the steps inside run at least once, then again after the delay until it does
                                var delay = await NumberAsync("delayms", isPoll ? 1000 : 0);
                                var rounds = 0;
                                S().LoopVars.TryGetValue("round", out var savedRound);
                                var savedWhileNames = S().InnerLoopNames;
                                S().InnerLoopNames = savedWhileNames.Append("round").ToArray();
                                try
                                {
                                    while (true)
                                    {
                                        bool met;
                                        if (isPoll && rounds == 0) met = true;   // a poll always checks once before it can be done
                                        else
                                        {
                                            try { met = await ConditionAsync(); }
                                            catch (RuntimeReferenceException) when (rounds == 0) { met = true; }   // a polling loop reads the response of a step inside it: before that step has run once, the wait is not over
                                            if (isPoll) met = !met;   // Poll: the condition is what it waits FOR
                                        }
                                        if (!met) break;
                                        if (rounds >= max)
                                        {
                                            if (config.GetValueOrDefault("onlimit", "fail").Equals("continue", StringComparison.OrdinalIgnoreCase)) { _logger.Warn($"WHILE LIMIT | step={control.StepName} | stopped after {max} rounds, continuing"); break; }
                                            return FailControl(isPoll ? $"The condition '{control.Condition}' was still not true after {max} tries (set 'max' or 'onlimit=continue')." : $"The condition '{control.Condition}' was still true after {max} rounds (set 'max' or 'onlimit=continue').");
                                        }
                                        rounds++;
                                        S().LoopVars["round"] = rounds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                                        _logger.Info($"LOOP ROUND | step={control.StepName} | round={rounds}");
                                        pendingOutput = rounds.ToString(System.Globalization.CultureInfo.InvariantCulture); pendingIndex = (rounds - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                                        var outcome = await RoundAsync(rounds);
                                        if (outcome == 1) break;
                                        if (outcome == 2) return false;
                                        if (outcome == 3) return FailControl($"The loop ran longer than its timeout ({totalMs} ms) after {rounds - 1} rounds.");
                                        if (delay > 0) await Task.Delay((int)Math.Min(delay, int.MaxValue), token);
                                    }
                                }
                                finally { S().InnerLoopNames = savedWhileNames; if (savedRound is null) S().LoopVars.Remove("round"); else S().LoopVars["round"] = savedRound; }
                                return true;
                            }
                        }
                    }
                    catch (RuntimeReferenceException ex) { return FailControl($"{control.StepType.WireName()} '{control.StepName}': {ex.Message}"); }
                    catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or System.FormatException or OverflowException) { return FailControl($"{control.StepType.WireName()} '{control.StepName}': {ex.Message}"); }
                }
                try { await RunSequenceAsync(testcase.Steps.Where(step => step.Parent.Length == 0 || !testcase.Steps.Any(p => p.TestcaseIndex == step.TestcaseIndex && p.StepName.Equals(step.Parent, StringComparison.OrdinalIgnoreCase)))); }
                finally { await JoinBackgroundAsync(); await BrowserSessions.CloseAsync(executionContext); await LiveConnections.CloseAsync(executionContext); await QueueRows.CloseAsync(executionContext); }   // the row ends when its asynchronous steps have ended; the browsers its Browser steps shared are closed with it
                RunValueMemory.Active?.SetRow(rowKey, rowState.Correlation);
                testcaseResult.EndedAt = DateTimeOffset.Now;
                lock (run.Testcases) run.Testcases.Add(testcaseResult);
                rowCompleted?.Invoke(testcaseResult);
                if (sequential && iteration < iterationCount && iterationInterval > 0) await Task.Delay(iterationInterval, token);
                // pacing: an iteration takes at least this long (not past the end of a timed run)
                if (profile.PacingSeconds > 0)
                {
                    var rest = unitStarted.AddSeconds(profile.PacingSeconds) - DateTimeOffset.Now;
                    if (deadline != DateTimeOffset.MaxValue && DateTimeOffset.Now + rest > deadline) rest = deadline - DateTimeOffset.Now;
                    if (rest > TimeSpan.Zero) await Task.Delay(rest, token);
                }
        });
        _logger.Section($"TESTCASE {testcase.TestcaseIndex}: {testcase.Testcase} - END");
    }

    /// <summary>The load profile of the run: ramp-up, pacing and a run that goes on for a time (set by the runner before RunAsync).</summary>
    public LoadProfile Profile { get; set; } = new(0, 0, 0);

    /// <summary>Round after round of the rows until the time is up (or <paramref name="maxRounds"/> rounds): a timed load test.</summary>
    private static IEnumerable<(RequestDataRow data, int iteration)> Timed(IReadOnlyList<RequestDataRow> rows, int maxRounds, DateTimeOffset deadline)
    {
        for (var round = 1; round <= maxRounds && DateTimeOffset.Now < deadline; round++)
            foreach (var row in rows)
            {
                if (DateTimeOffset.Now >= deadline) yield break;
                yield return (row, round);
            }
    }

    /// <summary>The text shown to the person for a manual step: the step's Message setting (with _column_ placeholders and &lt;From_response_…&gt; references), otherwise the ManualInfo column of the data sheet.</summary>
    private async Task<string> ManualMessageAsync(RequestStep step, Dictionary<string, string> variables, Dictionary<string, string> correlation, IReadOnlyDictionary<string, string>? references, LoadTestingTool.Domain.ExecutionContext context, CancellationToken token)
    {
        string? message = null;
        if (!string.IsNullOrWhiteSpace(step.StepConfig))
        {
            try
            {
                using var config = StepConfig.Parse(step);
                foreach (var property in config.RootElement.EnumerateObject())
                    if (property.Name.Equals("Message", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String) message = property.Value.GetString();
            }
            catch (JsonException) { }
        }
        if (string.IsNullOrWhiteSpace(message)) return variables.TryGetValue("manualinfo", out var info) ? Substitute(info, variables) : string.Empty;
        var resolved = await ResolveDynamicValueAsync(message, correlation, references, context, token);
        return Substitute(resolved, variables);
    }

    private async Task<RequestResult> ExecuteActionManualAsync(RunResult run, TestcaseDefinition testcase, string dataId, RequestStep step, Dictionary<string, string> variables, string manualInfo, int sequence, int thread, int iteration, CancellationToken cancellationToken, string environment, bool waitDriven = false)
    {
        var started = DateTimeOffset.Now;
        var environmentKey = string.IsNullOrWhiteSpace(environment) ? "default" : environment;
        var request = new RequestResult { RunId = run.RunId, RequestId = $"MANUAL-{SafeManualId(environmentKey)}-{Guid.NewGuid():N}", TestcaseIndex = step.TestcaseIndex, Testcase = testcase.Testcase, DataId = dataId, StepName = step.StepName, StepType = step.StepType.WireName(), Thread = thread, Iteration = iteration, SequenceOrder = sequence, StartedAt = started, EndedAt = started, Verb = step.StepType.WireName(), StepConfig = StepConfig.Mask(GeneratedTokens.Resolve(step.StepConfig)), HttpStatus = 200, Environment = environment, ManualAction = true, WaitExpression = step.WaitExpression };
        request.ManualInfo = manualInfo;
        var timeoutMinutes = waitDriven
            ? (step.TimeoutSeconds > 0 ? Math.Max(1, (int)Math.Ceiling(step.TimeoutSeconds / 60d)) : Math.Max(1, step.ManualTimeoutMinutes))
            : (step.ManualTimeoutMinutes > 0 ? step.ManualTimeoutMinutes : Math.Max(1, (int)Math.Ceiling(step.TimeoutSeconds / 60d)));
        _logger.Info($"ACTION MANUAL PENDING [{request.RequestId}] testcase={testcase.TestcaseIndex}; testcaseName={testcase.Testcase}; dataid={dataId}; stepName={step.StepName}; environment={environment}; timeoutMinutes={timeoutMinutes}; manualInfo={request.ManualInfo}");
        _manualPending?.Invoke(request, request.ManualInfo, timeoutMinutes);
        if (_allowConsoleManual && !Console.IsInputRedirected)
        {
            Console.WriteLine($"\nACTION MANUAL REQUIRED\nEnvironment: {environment}\nTestcase: {testcase.Testcase}\nRow: {dataId}\nStep: {step.StepName}\n\n{request.ManualInfo}\n\nEnter P for Pass or F for Fail:");
            var answer = Console.ReadLine();
            request.ManualComment = "Console response";
            request.HttpStatus = answer?.Trim().Equals("P", StringComparison.OrdinalIgnoreCase) == true ? 200 : 500;
        }
        else
        {
            var deadline = DateTimeOffset.Now.AddMinutes(timeoutMinutes);
            var responded = false;
            while (!cancellationToken.IsCancellationRequested && DateTimeOffset.Now < deadline)
            {
                if (!string.IsNullOrWhiteSpace(_manualControlFolder) && ManualActionControl.TryReadResponse(_manualControlFolder, request.RequestId, out var response))
                {
                    request.HttpStatus = response.Result.Equals("pass", StringComparison.OrdinalIgnoreCase) ? 200 : 500;
                    request.ManualComment = response.Comment;
                    responded = true;
                    break;
                }
                await Task.Delay(250, cancellationToken);
            }
            if (!responded && DateTimeOffset.Now >= deadline)
            {
                request.HttpStatus = 500;
                request.FailureCategory = "ActionManual";
                request.ErrorMessage = $"Manual wait timed out after {timeoutMinutes} minute(s).";
            }
            else if (request.HttpStatus == 500 && string.IsNullOrWhiteSpace(request.ErrorMessage)) { request.FailureCategory = "ActionManual"; request.ErrorMessage = waitDriven ? "Manual wait failed by operator." : "ActionManual failed by operator."; }
        }
        request.EndedAt = DateTimeOffset.Now;
        request.DurationMs = (long)(request.EndedAt - request.StartedAt).TotalMilliseconds;
        _logger.Info($"ACTION MANUAL COMPLETED [{request.RequestId}] result={request.Result}; comment={request.ManualComment}; durationMs={request.DurationMs}{OptionalError(request.ErrorMessage)}");
        Publish(request);
        return request;
    }

    private static Dictionary<string, string> StepVariables(RequestDataRow data, string stepName)
    {
        var prefix = stepName + ".";
        var variables = new Dictionary<string, string>(data.Variables.Where(x => !x.Key.Contains('.', StringComparison.Ordinal)).ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        foreach (var variable in data.Variables.Where(x => x.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            variables[variable.Key[prefix.Length..]] = variable.Value;
        return variables;
    }
    private static IReadOnlySet<string> StepRedactedVariables(RequestDataRow data, string stepName)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var prefix = stepName + ".";
        foreach (var name in data.RedactedVariables)
        {
            names.Add(name);
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) names.Add(name[prefix.Length..]);
        }
        return names;
    }

    private RequestResult CreateControlFailure(RunResult run, TestcaseDefinition testcase, string dataId, RequestStep step, int sequence, int thread, int iteration, string environment, string message)
    {
        var now = DateTimeOffset.Now;
        return new RequestResult
        {
            RunId = run.RunId, RequestId = $"CTL-{Interlocked.Increment(ref _sequence):D8}", TestcaseIndex = step.TestcaseIndex, Testcase = testcase.Testcase, DataId = dataId,
            StepName = step.StepName, StepType = step.StepType.WireName(), Thread = thread, Iteration = iteration, SequenceOrder = sequence, StartedAt = now, EndedAt = now,
            Verb = step.StepType.WireName(), StepConfig = step.StepConfig, HttpStatus = 0, ErrorMessage = message, FailureCategory = FailureCategories.Control, Environment = environment
        };
    }

    private RequestResult CreateRuntimeReferenceFailure(RunResult run, TestcaseDefinition testcase, string dataId, RequestStep step, int sequence, int thread, int iteration, string environment, RuntimeReferenceException exception)
    {
        var now = DateTimeOffset.Now;
        var requestId = $"REF-{Interlocked.Increment(ref _sequence):D8}";
        var message = exception.Message;
        _logger.Error($"RUNTIME REFERENCE FAILURE [{requestId}] testcase={testcase.TestcaseIndex}; testcaseName={testcase.Testcase}; dataid={dataId}; stepName={step.StepName}; thread={thread}; iteration={iteration}; reference={exception.Reference}; key={exception.Key}", exception);
        return new RequestResult
        {
            RunId = run.RunId,
            RequestId = requestId,
            TestcaseIndex = step.TestcaseIndex,
            Testcase = testcase.Testcase,
            DataId = dataId,
            StepName = step.StepName,
            StepType = step.StepType.WireName(),
            Thread = thread,
            Iteration = iteration,
            SequenceOrder = sequence,
            StartedAt = now,
            EndedAt = now,
            Verb = step.StepType.WireName(),
            TemplateSource = step.TemplateSource,
            StepConfig = StepConfig.Mask(GeneratedTokens.Resolve(step.StepConfig)),
            HttpStatus = 0,
            ErrorMessage = message,
            FailureCategory = "RuntimeReference",
            RuntimeReference = exception.Reference,
            RuntimeReferenceKey = exception.Key,
            Environment = environment
        };
    }

    private async Task<RequestResult> ExecuteRequestAsync(RunResult run, TestcaseDefinition testcase, string dataId, RequestStep step, Dictionary<string, string> variables, IReadOnlySet<string> redactedVariables, IReadOnlyList<AssertionDefinition> definitions, IReadOnlyDictionary<string, string> requestReferences, int sequence, int thread, int iteration, Dictionary<string, string> correlation, Dictionary<string, CorrelationRecord> correlationSources, LoadTestingTool.Domain.ExecutionContext executionContext, CancellationToken cancellationToken, string environment)
    {
        using var configVariables = StepConfig.UseVariables(variables);   // the step's settings may hold _column_ placeholders
        AuthScope? authScope = null;
        if (_features.Auth is { } authManager && (step.StepType is StepType.Http or StepType.Wcf or StepType.GraphQL or StepType.CaseQL or StepType.WebSocket))
        {
            try
            {
                using var settings = StepConfig.Parse(step);
                if (authManager.Select(settings.RootElement, environment) is { } chosen) authScope = new AuthScope { ProfileName = chosen.Name, Profile = chosen.Profile, Variables = variables };
            }
            catch (InvalidDataException ex)
            {
                var failure = CreateControlFailure(run, testcase, dataId, step, sequence, thread, iteration, environment, ex.Message);
                failure.FailureCategory = "Authentication";
                return failure;
            }
        }
        using var authEnter = AuthScope.Enter(authScope);
        if (!step.StepType.IsHttpLike())
        {
            var nonHttp = await ExecuteNonHttpAsync(run, testcase, dataId, step, variables, redactedVariables, definitions, requestReferences, sequence, thread, iteration, correlation, correlationSources, executionContext, cancellationToken, environment);
            if (authScope is { Applied.Count: > 0 }) nonHttp.RequestHeaders += $"{(nonHttp.RequestHeaders.Length > 0 ? "; " : string.Empty)}authentication={authScope.ProfileName} ({string.Join(", ", authScope.Applied)} added, value hidden)";
            return nonHttp;
        }
        var started = DateTimeOffset.Now; var sw = Stopwatch.StartNew(); var requestId = $"REQ-{Interlocked.Increment(ref _sequence):D8}"; var templatePath = Path.Combine(_templatesFolder, step.TemplateSource);
        _logger.Info($"Request starting. RequestId={requestId}; testcase={testcase.TestcaseIndex}; dataid={dataId}; stepName={step.StepName}; thread={thread}; iteration={iteration}; verb={step.Verb}; url={step.TargetUrl}; template={templatePath}; ignoreempty={step.IgnoreEmpty}");
        var result = new RequestResult { RunId = run.RunId, RequestId = requestId, TestcaseIndex = step.TestcaseIndex, Testcase = testcase.Testcase, DataId = dataId, StepName = step.StepName, StepType = step.StepType.WireName(), Thread = thread, Iteration = iteration, SequenceOrder = sequence, StartedAt = started, WaitMs = step.WaitMs, WaitExpression = step.WaitExpression, Verb = step.Verb, TargetUrl = GeneratedTokens.ToDisplay(step.TargetUrl), TemplateSource = step.TemplateSource, StepConfig = StepConfig.Mask(GeneratedTokens.Resolve(step.StepConfig)), ContentType = ResolveContentType(step), RequestHeaders = string.Join("; ", step.Headers.Select(h => $"{h.Key}={h.Value}")), Variables = new Dictionary<string, string>(variables, StringComparer.OrdinalIgnoreCase), RedactedVariables = redactedVariables, Environment = environment };
        try
        {
            foreach (var runtimeVariable in executionContext.Snapshot())
                if (runtimeVariable.Value is string runtimeText)
                    variables[runtimeVariable.Key] = runtimeText;
            var resolvedUrl = await ResolveDynamicValueAsync(step.TargetUrl.Replace("{env}", environment, StringComparison.OrdinalIgnoreCase), correlation, requestReferences, executionContext, cancellationToken);
            result.TargetUrl = Substitute(resolvedUrl, variables); var originalTemplate = string.IsNullOrWhiteSpace(step.TemplateSource) ? string.Empty : await File.ReadAllTextAsync(templatePath, cancellationToken); var resolvedTemplate = string.IsNullOrWhiteSpace(originalTemplate) ? string.Empty : await ResolveDynamicValueAsync(originalTemplate, correlation, requestReferences, executionContext, cancellationToken);
            var streamedTemplate = PrepareStreamingBinaryTemplate(resolvedTemplate, result.ContentType, variables, executionContext, _features.WorkspaceRoot);
            var body = streamedTemplate is null ? TemplateRenderer.Render(resolvedTemplate, result.ContentType, variables) : string.Empty;
            var resolvedTemplateForLog = streamedTemplate is null ? body : resolvedTemplate;
            _logger.Info($"STEP RESOLUTION [{requestId}]\nSTEP TYPE: HTTP\nORIGINAL TARGET: {step.TargetUrl}\nRESOLVED TARGET: {result.TargetUrl}\nORIGINAL TEMPLATE:\n{originalTemplate}\nRESOLVED TEMPLATE:\n{InternalLogger.RedactVariableValues(resolvedTemplateForLog, redactedVariables, variables)}\nVARIABLES:\n{FormatVariables(variables, redactedVariables)}");
            using var request = new HttpRequestMessage(new HttpMethod(step.StepType == StepType.Wcf ? "POST" : step.Verb), result.TargetUrl);
            var wcf = step.StepType == StepType.Wcf ? SoapEnvelope.Options(step) : null;
            var binaryBody = ResolveBinaryHttpBody(step, executionContext);
            if (result.ContentType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
            {
                var multipart = CreateMultipartContent(step, _features.WorkspaceRoot, variables, executionContext);
                request.Content = multipart.Content;
                result.RequestBody = multipart.Summary;
            }
            else if (streamedTemplate is not null)
            {
                request.Content = new StreamingBase64FileJsonContent(streamedTemplate.Value.Prefix, streamedTemplate.Value.Suffix, streamedTemplate.Value.File, ResolveHttpMediaType(result.ContentType));
                result.RequestBody = streamedTemplate.Value.Summary;
            }
            else if (binaryBody is not null)
            {
                request.Content = new StreamContent(File.OpenRead(binaryBody.Path));
                request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(binaryBody.ContentType);
                result.RequestBody = $"[binary file body omitted: {binaryBody.SizeBytes} bytes, sha256={binaryBody.Sha256}]";
            }
            else
            {
                if (wcf is not null)
                {
                    var envelope = SoapEnvelope.Wrap(body, wcf);
                    result.RequestBody = SoapEnvelope.MaskSecrets(InternalLogger.RedactVariableValues(envelope, redactedVariables, variables));
                    request.Content = new StringContent(envelope, Encoding.UTF8, "text/xml");
                    request.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(SoapEnvelope.ContentType(wcf));
                    if (!SoapEnvelope.Is12(wcf.SoapVersion)) request.Headers.TryAddWithoutValidation("SOAPAction", $"\"{wcf.SoapAction}\"");
                }
                else
                {
                result.RequestBody = InternalLogger.RedactVariableValues(body, redactedVariables, variables);
                if (!step.Verb.Equals("HEAD", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrWhiteSpace(body)) request.Content = new StringContent(body, Encoding.UTF8, result.ContentType.Equals("xml", StringComparison.OrdinalIgnoreCase) ? "application/xml" : "application/json");
                }
            }
            var resolvedHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in step.Headers)
            {
                var value = await ResolveDynamicValueAsync(header.Value, correlation, requestReferences, executionContext, cancellationToken);
                resolvedHeaders[header.Key] = Substitute(value, variables);
            }
            result.RequestHeaders = InternalLogger.RedactVariableValues(string.Join("; ", resolvedHeaders.Select(h => $"{h.Key}={h.Value}")), redactedVariables, variables); foreach (var h in resolvedHeaders) if (!h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) && !request.Headers.TryAddWithoutValidation(h.Key, h.Value)) request.Content?.Headers.TryAddWithoutValidation(h.Key, h.Value);
            _logger.Info($"STEP REQUEST [{requestId}]\nTYPE: HTTP\nSTEP: {step.StepName}\nENVIRONMENT: {environment}\nTARGET: {result.TargetUrl}\nMETHOD: {step.Verb}\nTEMPLATE: {step.TemplateSource}\nHEADERS:\n{result.RequestHeaders}\nDETAILS:\ncontentType={result.ContentType}\nBODY:\n{result.RequestBody}");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); timeout.CancelAfter(StepTimeout(step)); using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token);
            result.HttpStatus = (int)response.StatusCode; if (authScope is { Applied.Count: > 0 }) result.RequestHeaders += $"{(result.RequestHeaders.Length > 0 ? "; " : string.Empty)}authentication={authScope.ProfileName} ({string.Join(", ", authScope.Applied)} added, value hidden)"; var responseHeaderValues = response.Headers.Concat(response.Content.Headers).ToList(); result.ResponseHeaders = string.Join("\n", responseHeaderValues.Select(h => $"{h.Key}={string.Join(",", h.Value)}")); result.ResponseBody = await AnswerText.ReadAsync(response.Content, timeout.Token);
            PublishResponseValues(step.StepName, result.ResponseBody, result.ContentType, correlation); correlation[$"{step.StepName}.statusCode"] = result.HttpStatus.ToString(System.Globalization.CultureInfo.InvariantCulture); PublishResponseHeaders(step.StepName, responseHeaderValues.ToDictionary(h => h.Key, h => string.Join(",", h.Value)), correlation);
            _logger.Info($"STEP RESPONSE [{requestId}]\nSTATUS: {result.HttpStatus}\nHEADERS:\n{result.ResponseHeaders}\nBODY:\n{result.ResponseBody}");
            if (step.AssertEnabled)
            {
                var (plain, bugs) = BugTag.Strip(definitions, environment);
                var resolvedDefinitions = await ResolveAssertionReferencesAsync(plain, correlation, requestReferences, executionContext, cancellationToken);
                var evaluated = _assertions.Evaluate(result.ResponseBody, result.ContentType, resolvedDefinitions, run.RunId, requestId, result.HttpStatus, step.IgnoreEmpty, step.AssertOnlyResponse, responseHeaderValues.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase));
                BugTag.Apply(evaluated, bugs);
                result.Assertions.AddRange(evaluated);
            }
            foreach (var bug in result.Assertions.Where(a => a.Result == "KNOWN_BUG"))
                _logger.Warn($"KNOWN BUG [{requestId}] step={step.StepName}; responsePath={bug.ResponsePath}; expected={bug.ExpectedValue}; actual={bug.ActualValue}; bug={bug.BugDescription}");
            var failedAssertions = result.Assertions.Where(a => a.Result == "FAIL").ToList();
            if (failedAssertions.Count > 0) result.FailureCategory = FailureCategories.Assertion;
            _logger.Info($"ASSERTIONS COMPLETED [{requestId}]\nPASSED: {result.Assertions.Count(a => a.Result == "PASS")}\nFAILED: {failedAssertions.Count}");
            foreach (var assertion in failedAssertions)
                _logger.Warn($"ASSERTION FAILED [{requestId}] testcase={testcase.TestcaseIndex}; testcaseName={testcase.Testcase}; dataid={dataId}; stepName={step.StepName}; responsePath={assertion.ResponsePath}; operator={assertion.AssertionVerb}; expected={assertion.ExpectedValue}; actual={assertion.ActualValue}; message={assertion.FailureMessage}");
            foreach (var assertion in result.Assertions.Where(a => a.Result == "PASS" && !string.IsNullOrWhiteSpace(a.ExtractVariable))) { var record = new CorrelationRecord { DataId = dataId, SourceStepName = step.StepName, ResponsePath = assertion.ResponsePath, Variable = assertion.ExtractVariable!, ExtractedValue = assertion.ActualValue }; result.Correlations.Add(record); correlation[record.Variable] = record.ExtractedValue; correlationSources[record.Variable] = record; }
            var expectedStatus = GeneratedTokens.Resolve(step.ExpectedStatus);
            var hasExpectedStatus = !string.IsNullOrWhiteSpace(expectedStatus);
            var expectedStatusMatches = hasExpectedStatus && StatusMatches(result.HttpStatus, expectedStatus);
            result.ExpectedStatusMatched = expectedStatusMatches;
            var soapFault = step.StepType == StepType.Wcf ? SoapEnvelope.FaultOf(result.ResponseBody) : null;
            if ((hasExpectedStatus && !expectedStatusMatches) || (!hasExpectedStatus && (!response.IsSuccessStatusCode || soapFault is not null)))
            {
                result.ErrorMessage = hasExpectedStatus
                    ? $"Expected status '{expectedStatus}' but received '{result.HttpStatus}'."
                    : soapFault is not null ? $"SOAP fault: {soapFault} (HTTP {result.HttpStatus})."
                    : $"Unexpected HTTP status {(int)response.StatusCode} {response.StatusCode}.";
                result.FailureCategory = FailureCategories.HttpStatus;
                _logger.Error($"HTTP STATUS FAILURE [{requestId}] | testcase={testcase.TestcaseIndex} | dataid={dataId} | step={step.StepName} | actual={result.HttpStatus} | expected={(hasExpectedStatus ? expectedStatus : "2xx/3xx")}");
            }
        }
        catch (Exception ex)
        {
            result.ErrorMessage = TimedOut(ex, step, cancellationToken) ?? FormatException("HTTP request preparation/execution failed", ex);
            if (ex is RuntimeReferenceException referenceException)
            {
                result.FailureCategory = FailureCategories.RuntimeReference;
                result.RuntimeReference = referenceException.Reference;
                result.RuntimeReferenceKey = referenceException.Key;
            }
            else result.FailureCategory = ClassifyException(ex, FailureCategories.Network, cancellationToken);
            result.HttpStatus = 0;
            _logger.Error($"REQUEST FAILED [{requestId}] testcase={testcase.TestcaseIndex}; testcaseName={testcase.Testcase}; dataid={dataId}; stepName={step.StepName}; stepType={step.StepType.WireName()}; template={templatePath}; templateExists={File.Exists(templatePath)}; url={result.TargetUrl}; verb={step.Verb}; contentType={result.ContentType}; requestBody={result.RequestBody}; requestHeaders={result.RequestHeaders}", ex);
        }
        finally
        {
            sw.Stop(); result.DurationMs = sw.ElapsedMilliseconds; result.EndedAt = DateTimeOffset.Now;
            _logger.Info($"REQUEST COMPLETED [{requestId}] testcase={testcase.TestcaseIndex}; testcaseName={testcase.Testcase}; dataid={dataId}; stepName={step.StepName}; result={result.Result}; status={result.HttpStatus}; durationMs={result.DurationMs}{OptionalError(result.ErrorMessage)}");
        }
        Publish(result); return result;
    }

    private async Task<RequestResult> ExecuteNonHttpAsync(RunResult run, TestcaseDefinition testcase, string dataId, RequestStep step, Dictionary<string, string> variables, IReadOnlySet<string> redactedVariables, IReadOnlyList<AssertionDefinition> definitions, IReadOnlyDictionary<string, string> requestReferences, int sequence, int thread, int iteration, Dictionary<string, string> correlation, Dictionary<string, CorrelationRecord> correlationSources, LoadTestingTool.Domain.ExecutionContext context, CancellationToken cancellationToken, string environment)
    {
        // Desktop and Step through: one row at a time; visible windows: a few at a time. The wait comes first, so it is neither the step's time nor part of its time limit.
        var turn = await StepQueue.WaitTurnAsync(step, line => _logger.Info(line), cancellationToken);
        var started = DateTimeOffset.Now; var requestId = $"STEP-{Interlocked.Increment(ref _sequence):D8}";
        var templatePath = string.IsNullOrWhiteSpace(step.TemplateSource) ? string.Empty : Path.Combine(_templatesFolder, step.TemplateSource);
        var result = new RequestResult { RunId = run.RunId, RequestId = requestId, TestcaseIndex = step.TestcaseIndex, Testcase = testcase.Testcase, DataId = dataId, StepName = step.StepName, StepType = step.StepType.WireName(), Thread = thread, Iteration = iteration, SequenceOrder = sequence, StartedAt = started, WaitMs = step.WaitMs, WaitExpression = step.WaitExpression, Verb = step.StepType.WireName(), TargetUrl = GeneratedTokens.ToDisplay(step.TargetUrl), TemplateSource = step.TemplateSource, StepConfig = StepConfig.Mask(GeneratedTokens.Resolve(step.StepConfig)), ContentType = step.ContentType, Variables = new Dictionary<string, string>(variables, StringComparer.OrdinalIgnoreCase), RedactedVariables = redactedVariables, Environment = environment };
        try
        {
            using var ownTurn = turn;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (!IsSteppedBrowserStep(step)) timeout.CancelAfter(StepTimeout(step));   // somebody who steps through takes the time he needs; the step's own limits apply to each action
            step = await WithReferencesAsync(step, text => ResolveDynamicValueAsync(text, correlation, requestReferences, context, timeout.Token));
            var templateText = string.Empty;
            var originalTemplate = string.Empty;
            result.TargetUrl = context.ResolveUrl(step.TargetUrl);
            _logger.Info($"STEP TEMPLATE LOAD [{requestId}] testcase={testcase.TestcaseIndex}; testcaseName={testcase.Testcase}; dataid={dataId}; stepName={step.StepName}; stepType={step.StepType.WireName()}; environment={environment}; template={templatePath}; templateExists={(!string.IsNullOrWhiteSpace(templatePath) && File.Exists(templatePath))}; configuredTargetUrl={step.TargetUrl}; resolvedTargetUrl={result.TargetUrl}; ignoreempty={step.IgnoreEmpty}; stepConfig={StepConfig.Mask(step.StepConfig)}");
            foreach (var runtimeVariable in context.Snapshot())
                if (runtimeVariable.Value is string runtimeText)
                    variables[runtimeVariable.Key] = runtimeText;
            if (!string.IsNullOrWhiteSpace(step.TemplateSource))
            {
                originalTemplate = await File.ReadAllTextAsync(templatePath, timeout.Token);
                var replaceNames = ReplacesUnderscoreNames(step);
                if (step.StepType == StepType.WebFlow)
                {
                    // recorded requests and pages are full of text like __VIEWSTATE or _values_ that is no variable of ours; the step fills its own {{name}} places (request columns, taken-out values)
                    templateText = replaceNames ? TemplateRenderer.Render(originalTemplate, result.ContentType, variables, ignoreUnknown: true) : originalTemplate;
                }
                else
                {
                    templateText = await ResolveDynamicValueAsync(originalTemplate, correlation, requestReferences, context, timeout.Token);
                    if (replaceNames) templateText = TemplateRenderer.Render(templateText, result.ContentType, variables, ignoreUnknown: step.StepType is StepType.Browser or StepType.Script or StepType.Desktop or StepType.Program);
                }
            }
            _logger.Info($"STEP RESOLUTION [{requestId}]\nSTEP TYPE: {step.StepType.WireName()}\nORIGINAL TARGET: {step.TargetUrl}\nRESOLVED TARGET: {result.TargetUrl}\nORIGINAL TEMPLATE:\n{originalTemplate}\nRESOLVED TEMPLATE:\n{InternalLogger.RedactVariableValues(templateText, redactedVariables, variables)}\nVARIABLES:\n{FormatVariables(variables, redactedVariables)}");
            // while a visible Browser step runs, a value read for a response column is judged at once by the same cells and rules as at the end, so the page can show ✓ or ✗
            async Task<ColumnVerdict?> JudgeColumn(string name, object? value)
            {
                var own = definitions.Where(d => !d.Unchecked && d.ResponsePath.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
                if (own.Count == 0) return null;
                var (plain, bugs) = BugTag.Strip(own, environment);
                var resolved = await ResolveAssertionReferencesAsync(plain, correlation, requestReferences, context, cancellationToken);
                var body = new System.Text.Json.Nodes.JsonObject { [name] = value is null ? null : JsonSerializer.SerializeToNode(value) }.ToJsonString();
                var judged = _assertions.Evaluate(body, "json", resolved, run.RunId, requestId, null, step.IgnoreEmpty, assertOnlyResponse: true).ToList();
                BugTag.Apply(judged, bugs);
                if (judged.Count == 0) return null;
                static string Rule(AssertionResult a) => a.AssertionVerb switch { "eq" => "is", "ne" => "is not", "in" => "is one of", "startswith" => "starts with", "endswith" => "ends with", "notcontains" => "does not contain", "notempty" => "is not empty", "empty" => "is empty", "regex" => "matches", var other => other };
                static string Wanted(AssertionResult a) => a.AssertionVerb is "notempty" or "empty" or "exists" or "notexists" ? Rule(a) : $"{(a.AssertionVerb == "eq" ? string.Empty : Rule(a) + " ")}'{a.ExpectedValue}'";
                var worst = judged.FirstOrDefault(a => a.Result == "FAIL") ?? judged.FirstOrDefault(a => a.Result == "KNOWN_BUG") ?? judged[0];
                return new ColumnVerdict(worst.Result switch { "PASS" => true, "FAIL" => false, _ => null }, $"Check {name} {(worst.AssertionVerb == "eq" ? "is " : string.Empty)}{Wanted(worst)}", Wanted(worst), $"'{worst.ActualValue}'");
            }
            var execution = await _pipeline.ExecuteAsync(new StepExecutionRequest { Step = step, Context = context, WorkspaceRoot = _features.WorkspaceRoot, TemplateText = templateText, TemplatePath = templatePath, TemplatesFolder = _templatesFolder, RowLabel = $"{testcase.Testcase} · {dataId}", Environment = environment, JudgeColumn = step.AssertEnabled && step.StepType == StepType.Browser ? JudgeColumn : null, CancellationToken = timeout.Token, StopToken = cancellationToken });
            StepExecutionResultMapper.PublishOutputs(execution, context);
            if (step.StepType is StepType.File or StepType.Script && execution.Outputs.Count > 0)
            {
                // The constant name every File and Script step answers to: <StepName>.output (typed in the context, text in the correlation store).
                var main = execution.Outputs.TryGetValue("result", out var scriptValue) ? scriptValue : execution.Outputs.First().Value;
                context.Set($"{step.StepName}.output", main, VariableScope.Iteration);
                correlation[$"{step.StepName}.output"] = main is string mainText ? mainText : JsonSerializer.Serialize(main);
            }
            result.RequestBody = InternalLogger.RedactVariableValues(execution.RequestText, redactedVariables, variables); result.ResponseBody = execution.ResponseText; result.HttpStatus = execution.StatusCode == 0 && execution.Succeeded ? 200 : execution.StatusCode; result.ErrorMessage = execution.ErrorMessage;
            PublishResponseValues(step.StepName, result.ResponseBody, "json", correlation); correlation[$"{step.StepName}.statusCode"] = result.HttpStatus.ToString(System.Globalization.CultureInfo.InvariantCulture); PublishResponseHeaders(step.StepName, execution.ResponseHeaders, correlation); result.ResponseHeaders = string.Join("\n", execution.ResponseHeaders.Select(h => $"{h.Key}={h.Value}"));
            var shownBody = InternalLogger.RedactVariableValues(string.IsNullOrEmpty(execution.LogBody) ? templateText : execution.LogBody, redactedVariables, variables);
            _logger.Info($"STEP REQUEST [{requestId}]\nTYPE: {step.StepType.WireName()}\nSTEP: {step.StepName}\nENVIRONMENT: {environment}\nTARGET: {result.TargetUrl}\nMETHOD: {execution.LogMethod}\nTEMPLATE: {step.TemplateSource}\nHEADERS:\n{string.Join("; ", step.Headers.Select(h => $"{h.Key}={h.Value}"))}\nDETAILS:\n{FormatDetails(execution.LogDetails, StepConfig.Mask(step.StepConfig))}\nBODY:\n{shownBody}");
            _logger.Info($"STEP RESPONSE [{requestId}]\nSTATUS: {result.HttpStatus}\nHEADERS:\n\nBODY:\n{execution.ResponseText}{OptionalErrorLine(execution.ErrorMessage)}{(execution.Actions.Count > 0 ? "\nACTIONS:\n" + ActionTrace.Format(execution.Actions) : string.Empty)}");
            if (!execution.Succeeded || !string.IsNullOrWhiteSpace(execution.ErrorMessage))
                _logger.Error($"STEP EXECUTION FAILURE [{requestId}] testcase={testcase.TestcaseIndex}; testcaseName={testcase.Testcase}; dataid={dataId}; stepName={step.StepName}; stepType={step.StepType.WireName()}; template={templatePath}; templateExists={(!string.IsNullOrWhiteSpace(templatePath) && File.Exists(templatePath))}; targetUrl={step.TargetUrl}; status={result.HttpStatus}; error={execution.ErrorMessage}");
            foreach (var output in execution.Outputs) { var text = output.Value is string s ? s : JsonSerializer.Serialize(output.Value); var record = new CorrelationRecord { DataId = dataId, SourceStepName = step.StepName, ResponsePath = output.Key, Variable = output.Key, ExtractedValue = text }; correlation[output.Key] = text; correlationSources[output.Key] = record; result.Correlations.Add(record); }
            if (step.AssertEnabled)
            {
                var (plain, bugs) = BugTag.Strip(definitions, environment);
                var resolvedDefinitions = await ResolveAssertionReferencesAsync(plain, correlation, requestReferences, context, cancellationToken);
                var evaluated = _assertions.Evaluate(WrapOutput(step, execution, result.ResponseBody), "json", resolvedDefinitions, run.RunId, requestId, result.HttpStatus, step.IgnoreEmpty, step.AssertOnlyResponse, execution.ResponseHeaders);
                BugTag.Apply(evaluated, bugs);
                result.Assertions.AddRange(evaluated);
            }
            // the checks a script reported (a Browser step's recorded asserts): one row each, PASS or FAIL
            foreach (var check in execution.Checks)
                result.Assertions.Add(new AssertionResult { RunId = run.RunId, RequestId = requestId, TestcaseIndex = testcase.TestcaseIndex, Testcase = testcase.Testcase, DataId = dataId, StepName = step.StepName, ResponsePath = check.Name, AssertionVerb = check.Manual ? "manual" : "check", AssertionType = "Page check", AssertionMeaning = check.Name, ExpectedValue = check.Expected, ActualValue = check.Passed ? (check.Actual.Length > 0 ? check.Actual : "ok") : check.Actual, Result = !check.Answered ? "NOT_ANSWERED" : check.Passed ? "PASS" : "FAIL", FailureMessage = check.Passed || !check.Answered ? string.Empty : $"Check failed: {check.Name}. {check.Message}" });
            foreach (var assertion in result.Assertions.Where(a => a.Result == "FAIL"))
            {
                result.FailureCategory = FailureCategories.Assertion;
                _logger.Warn($"ASSERTION FAILED [{requestId}] testcase={testcase.TestcaseIndex}; testcaseName={testcase.Testcase}; dataid={dataId}; stepName={step.StepName}; stepType={step.StepType.WireName()}; responsePath={assertion.ResponsePath}; operator={assertion.AssertionVerb}; expected={assertion.ExpectedValue}; actual={assertion.ActualValue}; message={assertion.FailureMessage}");
            }
        }
        catch (Exception ex)
        {
            result.ErrorMessage = TimedOut(ex, step, cancellationToken) ?? FormatException("Step preparation/execution failed", ex);
            if (ex is RuntimeReferenceException referenceException)
            {
                result.FailureCategory = FailureCategories.RuntimeReference;
                result.RuntimeReference = referenceException.Reference;
                result.RuntimeReferenceKey = referenceException.Key;
            }
            else result.FailureCategory = ClassifyException(ex, step.StepType switch
            {
                StepType.Sql => FailureCategories.Sql,
                StepType.File => FailureCategories.FileSystem,
                StepType.Script => FailureCategories.Script,
                StepType.Browser => FailureCategories.Browser,
                StepType.Desktop => FailureCategories.Desktop,
                StepType.WebSocket => FailureCategories.Network,
                StepType.Program => FailureCategories.Script,
                StepType.FileServer => FailureCategories.FileSystem,
                StepType.Queue => FailureCategories.Network,
                _ => FailureCategories.Infrastructure
            }, cancellationToken);
            _logger.Error($"STEP FAILED [{requestId}] testcase={testcase.TestcaseIndex}; testcaseName={testcase.Testcase}; dataid={dataId}; stepName={step.StepName}; stepType={step.StepType.WireName()}; template={templatePath}; templateExists={(!string.IsNullOrWhiteSpace(templatePath) && File.Exists(templatePath))}; targetUrl={step.TargetUrl}; verb={step.Verb}; contentType={step.ContentType}; stepConfig={StepConfig.Mask(step.StepConfig)}; requestPayload={result.RequestBody}; responsePayload={result.ResponseBody}; status={result.HttpStatus}", ex);
        }
        finally
        {
            result.EndedAt = DateTimeOffset.Now; result.DurationMs = (long)(result.EndedAt - result.StartedAt).TotalMilliseconds;
            _logger.Info($"STEP COMPLETED [{requestId}] testcase={testcase.TestcaseIndex}; testcaseName={testcase.Testcase}; dataid={dataId}; stepName={step.StepName}; stepType={step.StepType.WireName()}; result={result.Result}; status={result.HttpStatus}; durationMs={result.DurationMs}{OptionalError(result.ErrorMessage)}");
        }
        Publish(result); return result;
    }
    /// <summary>
    /// The step with the references to earlier answers and request cells (&lt;From_…&gt;) filled in where a person writes them: the address, the headers and the text values of the settings.
    /// Code written in the settings (Inline) is left as it is.
    /// </summary>
    private static async Task<RequestStep> WithReferencesAsync(RequestStep step, Func<string, Task<string>> resolve)
    {
        static bool Has(string? text) => text?.Contains("<From_", StringComparison.OrdinalIgnoreCase) == true;
        if (!Has(step.TargetUrl) && !step.Headers.Values.Any(Has) && !Has(step.StepConfig)) return step;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in step.Headers) headers[name] = Has(value) ? await resolve(value) : value;
        var config = step.StepConfig;
        if (Has(config))
        {
            using var document = StepConfig.Parse(step);
            var node = JsonNode.Parse(document.RootElement.GetRawText())!;
            await FillAsync(node);
            config = node.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
        return step.With(Has(step.TargetUrl) ? await resolve(step.TargetUrl) : step.TargetUrl, headers, config);

        async Task FillAsync(JsonNode? node)
        {
            if (node is JsonObject map)
                foreach (var key in map.Select(p => p.Key).ToList())
                {
                    if (key.Equals("Inline", StringComparison.OrdinalIgnoreCase) && step.StepType is StepType.Script or StepType.Browser or StepType.Desktop or StepType.WebFlow) continue;
                    if (map[key] is JsonValue text && text.TryGetValue<string>(out var value)) { if (Has(value)) map[key] = await resolve(value); }
                    else await FillAsync(map[key]);
                }
            else if (node is JsonArray list)
                for (var i = 0; i < list.Count; i++)
                    if (list[i] is JsonValue text && text.TryGetValue<string>(out var value)) { if (Has(value)) list[i] = await resolve(value); }
                    else await FillAsync(list[i]);
        }
    }

    /// <summary>A Browser step that is stepped through (or whose checks are): it waits for a person, so the step timeout does not run out while he reads the page.</summary>
    private static bool IsSteppedBrowserStep(RequestStep step)
    {
        if (step.StepType != StepType.Browser) return false;
        try { var o = StepConfig.Read<BrowserStepOptions>(step); return !o.StepThrough.Trim().Equals("no", StringComparison.OrdinalIgnoreCase) && !BrowserSessions.HeadlessWins(step, o); }
        catch (Exception) { return false; }
    }

    /// <summary>How long a step may wait: its <c>responsetimeout</c>, else its <c>timeout</c> seconds, else the application default.</summary>
    internal TimeSpan StepTimeout(RequestStep step)
        => step.ResponseTimeoutMs > 0 ? TimeSpan.FromMilliseconds(step.ResponseTimeoutMs)
         : TimeSpan.FromSeconds(step.TimeoutSeconds > 0 ? step.TimeoutSeconds : _timeoutSeconds);

    /// <summary>The message for a step that stopped waiting; the run goes on with the next step while the server may still be working.</summary>
    private string? TimedOut(Exception ex, RequestStep step, CancellationToken runToken)
        => ex is OperationCanceledException && !runToken.IsCancellationRequested
            ? $"Timed out after {(long)StepTimeout(step).TotalMilliseconds} ms waiting for the response; the next step runs, the server may still be processing the request."
            : null;

    private static string SafeManualId(string value)
        => string.Concat(value.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_'));

    private static string OptionalError(string? error) => string.IsNullOrWhiteSpace(error) ? string.Empty : $"; error={error}";
    private static string OptionalErrorLine(string? error) => string.IsNullOrWhiteSpace(error) ? string.Empty : $"\nERROR: {error}";
    /// <summary>The log's DETAILS lines: <c>name=value</c>, each on one line, with the step's own settings last.</summary>
    private static string FormatDetails(IReadOnlyDictionary<string, string> details, string? stepConfig)
    {
        static string OneLine(string? text) => System.Text.RegularExpressions.Regex.Replace(text ?? string.Empty, @"\s*\r?\n\s*", " ").Trim();
        var lines = details.Select(d => $"{d.Key}={OneLine(d.Value)}").ToList();
        if (!string.IsNullOrWhiteSpace(stepConfig)) lines.Add($"stepConfig={OneLine(stepConfig)}");
        return lines.Count == 0 ? "(none)" : string.Join("\n", lines);
    }

    private static string FormatVariables(IReadOnlyDictionary<string, string> variables, IReadOnlySet<string> redactedVariables)
    {
        if (variables.Count == 0) return "(none)";
        return string.Join(Environment.NewLine, variables.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase).Select(x => $"{x.Key}={InternalLogger.RedactVariableValues(x.Value, redactedVariables, variables)}"));
    }
    private static string FormatException(string context, Exception exception) => $"{context}: {exception.GetType().Name}: {exception.Message}";
    private static string ClassifyException(Exception exception, string fallback, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return FailureCategories.Cancelled;
        if (exception is TimeoutException or TaskCanceledException) return FailureCategories.Timeout;
        if (exception is HttpRequestException) return FailureCategories.Network;
        if (exception is JsonException) return FailureCategories.ResponseParse;
        if (exception is InvalidDataException) return FailureCategories.VariableResolution;
        return fallback;
    }
    private static string ResolveRuntimeReferences(string value, IReadOnlyDictionary<string, string> correlation, IReadOnlyDictionary<string, string>? requestReferences, LoadTestingTool.Domain.ExecutionContext context)
    {
        return Regex.Replace(value ?? string.Empty, @"<From_(?:(request|response)_)?([^_>]+)_(r|\d+)>", match =>
        {
            var source = match.Groups[1].Value;
            var key = match.Groups[2].Value;
            var contextKey = key;
            if (!context.TryGet(contextKey, out var typedValue) && key.Contains('.', StringComparison.Ordinal))
            {
                var lastPart = key[(key.LastIndexOf('.') + 1)..];
                if (context.TryGet(lastPart, out typedValue)) contextKey = key;
            }
            if (typedValue is BinaryFileReference)
            {
                // Keep the binary reference typed in the execution context and
                // convert only the internal template representation into the
                // existing streaming marker. The workbook author still writes
                // <From_response_Step.output_r>.
                context.Set(contextKey, typedValue, VariableScope.Iteration);
                return $"_*{contextKey}*_";
            }
            var values = source.Equals("request", StringComparison.OrdinalIgnoreCase) ? requestReferences : correlation;
            if (key.StartsWith('@'))
            {
                var (mapped, over, problem) = RelativeScope.Map(key);
                if (mapped is null) throw new RuntimeReferenceException(key, match.Value, problem!);
                key = mapped;
                if (over is not null) values = over;
            }
            return values is not null && values.TryGetValue(key, out var actual)
                ? InsertedValues.Add(actual)
                : throw new RuntimeReferenceException(key, match.Value);
        }, RegexOptions.IgnoreCase);
    }
    private async Task<string> ResolveDynamicValueAsync(string value, IReadOnlyDictionary<string, string> correlation, IReadOnlyDictionary<string, string>? requestReferences, LoadTestingTool.Domain.ExecutionContext context, CancellationToken cancellationToken)
    {
        // <if(condition; then; else)> first: only the chosen value is used, so references in the others are never read.
        if (InlineIf.Contains(value)) value = InlineIf.Expand(value, condition => context.Resolve(GeneratedTokens.Resolve(ResolveRuntimeReferences(condition, correlation, requestReferences, context))));
        var resolved = ResolveRuntimeReferences(value, correlation, requestReferences, context);
        resolved = GeneratedTokens.Resolve(resolved);
        // Inline scripts and random/time tokens can give a different answer every time; when a few steps are re-run, they give the last run's answer.
        // The text after the references are filled in is the key, so a changed reference (an earlier step ran again) still resolves anew.
        return RunValueMemory.Active is { } memory
            ? await memory.StepTextAsync(resolved, () => InlineScriptRunner.ResolveTokensAsync(resolved, context, _features.WorkspaceRoot, _features, _logger, cancellationToken))
            : await InlineScriptRunner.ResolveTokensAsync(resolved, context, _features.WorkspaceRoot, _features, _logger, cancellationToken);
    }
    private async Task<IReadOnlyList<AssertionDefinition>> ResolveAssertionReferencesAsync(IReadOnlyList<AssertionDefinition> definitions, IReadOnlyDictionary<string, string> correlation, IReadOnlyDictionary<string, string>? requestReferences, LoadTestingTool.Domain.ExecutionContext context, CancellationToken cancellationToken)
    {
        var result = new List<AssertionDefinition>(definitions.Count);
        foreach (var definition in definitions)
        {
            result.Add(new AssertionDefinition
            {
                TestcaseIndex = definition.TestcaseIndex, Testcase = definition.Testcase, DataId = definition.DataId, StepName = definition.StepName,
                ResponsePath = definition.ResponsePath, AssertionVerb = definition.AssertionVerb, HeaderAssertionVerb = definition.HeaderAssertionVerb,
                ExpectedValue = await ResolveDynamicValueAsync(definition.ExpectedValue, correlation, requestReferences, context, cancellationToken),
                ExtractVariable = definition.ExtractVariable, ExcelRowNumber = definition.ExcelRowNumber, ExpectedValueColumn = definition.ExpectedValueColumn,
                ResponseColumn = definition.ResponseColumn, Unchecked = definition.Unchecked
            });
        }
        return result;
    }
    /// <summary>Makes the response headers readable by later steps as <c>&lt;From_response_Step.responseHeader.Name&gt;</c>.</summary>
    private static void PublishResponseHeaders(string stepName, IReadOnlyDictionary<string, string> headers, Dictionary<string, string> correlation)
    {
        foreach (var header in headers) correlation[$"{stepName}.{AssertionEngine.ResponseHeaderPrefix}{header.Key}"] = header.Value;
    }

    private static void PublishResponseValues(string stepName, string body, string contentType, Dictionary<string, string> correlation)
    {
        if (string.IsNullOrWhiteSpace(body)) return;
        try
        {
            if (contentType.Equals("json", StringComparison.OrdinalIgnoreCase) || body.TrimStart().StartsWith("{"))
            {
                using var document = JsonDocument.Parse(body);
                PublishJsonRuntimeNodes(stepName, document.RootElement, string.Empty, correlation);
            }
            else
            {
                var values = new AssertionEngine().Normalize(body, contentType);
                foreach (var pair in values) correlation[$"{stepName}.{pair.Key}"] = pair.Value;
            }
        }
        catch (Exception) { /* Assertion evaluation records malformed payloads; preserve the original step result. */ }
    }

    private static void PublishJsonRuntimeNodes(string stepName, JsonElement element, string path, Dictionary<string, string> correlation)
    {
        if (!string.IsNullOrEmpty(path))
        {
            var value = element.ValueKind switch
            {
                JsonValueKind.Null => string.Empty,
                JsonValueKind.String => element.GetString() ?? string.Empty,
                _ => element.GetRawText()
            };
            correlation[$"{stepName}.{path}"] = value;
        }
        if (element.ValueKind == JsonValueKind.Object)
            foreach (var property in element.EnumerateObject())
                PublishJsonRuntimeNodes(stepName, property.Value, string.IsNullOrEmpty(path) ? property.Name : $"{path}.{property.Name}", correlation);
        else if (element.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in element.EnumerateArray()) PublishJsonRuntimeNodes(stepName, item, $"{path}[{index++}]", correlation);
        }
    }
    /// <summary>Whether <c>_name_</c> in the step's template is replaced by a variable: the step setting UnderscoreVariables (auto, replace, ignore) for WebFlow, Browser, Desktop and Script steps; every other step type always replaces.</summary>
    internal static bool ReplacesUnderscoreNames(RequestStep step)
    {
        if (step.StepType is not (StepType.WebFlow or StepType.Browser or StepType.Desktop or StepType.Script or StepType.Program)) return true;
        string mode;
        try { mode = StepConfig.Read<UnderscoreOption>(step).UnderscoreVariables; } catch (Exception) { mode = "auto"; }
        return mode.Trim().ToLowerInvariant() switch { "ignore" => false, "replace" => true, _ => step.StepType != StepType.WebFlow };
    }

    private static readonly Regex UnderscoreName = new(@"_([\p{L}\p{N}._-]+)_", RegexOptions.Compiled);
    private static string Substitute(string value, IReadOnlyDictionary<string, string> vars) => InsertedValues.Replace(UnderscoreName, value ?? "", m => vars.TryGetValue(m.Groups[1].Value, out var v) ? InsertedValues.Add(v) : throw new InvalidDataException($"Missing request variable '{m.Groups[1].Value}'."));
    internal static (string Prefix, string Suffix, BinaryFileReference File, string Summary)? PrepareStreamingBinaryTemplate(string template, string contentType, IReadOnlyDictionary<string, string> variables, LoadTestingTool.Domain.ExecutionContext context, string? workspaceRoot = null)
    {
        var source = template ?? string.Empty;
        var tokenPattern = @"_(?:\*(?<star>[\p{L}\p{N}._-]+)\*|(?<plain>[\p{L}\p{N}._-]+))_";
        Match? match = null;
        BinaryFileReference? file = null;
        foreach (Match candidate in Regex.Matches(source, tokenPattern, RegexOptions.CultureInvariant))
        {
            var candidateName = candidate.Groups["star"].Success ? candidate.Groups["star"].Value : candidate.Groups["plain"].Value;
            var explicitMarker = candidate.Groups["star"].Success;
            // A request column (e.g. payload = <From_response_ReadPdf.output_r>) holds the reference marker; the file is the one a File step made in this run.
            var viaColumn = !explicitMarker && variables.TryGetValue(candidateName, out var columnText) ? Regex.Match(columnText ?? string.Empty, @"^\s*_\*([\p{L}\p{N}._-]+)\*_\s*$") : null;
            var lookupName = viaColumn is { Success: true } ? viaColumn.Groups[1].Value : candidateName;
            if (context.TryGet(lookupName, out var candidateValue) && candidateValue is BinaryFileReference candidateFile)
            {
                match = candidate;
                file = candidateFile;
                break;
            }
            // A normal underscore token remains an ordinary string token. The
            // explicit _*variable*_ form still fails fast when it is not binary.
            if (explicitMarker) throw new InvalidDataException($"Streaming template variable '{candidateName}' is missing or is not a binary file reference.");
        }
        if (match is null || file is null) return null;
        var variableName = match.Groups["star"].Success ? match.Groups["star"].Value : match.Groups["plain"].Value;
        if (!File.Exists(file.Path)) throw new FileNotFoundException($"Streaming template file for '{variableName}' was not found.", file.Path);
        var marker = match.Value;
        var protectedTemplate = source.Replace(marker, "STREAMEDBINARYMARKERTOKEN", StringComparison.Ordinal);
        protectedTemplate = TemplateRenderer.Render(protectedTemplate, contentType, variables);
        var markerIndex = protectedTemplate.IndexOf("STREAMEDBINARYMARKERTOKEN", StringComparison.Ordinal);
        if (markerIndex < 0) throw new InvalidDataException($"Streaming template marker for '{variableName}' was altered during template rendering.");
        var prefix = protectedTemplate[..markerIndex];
        var suffix = protectedTemplate[(markerIndex + "STREAMEDBINARYMARKERTOKEN".Length)..];
        var encodedLength = 4L * ((file.SizeBytes + 2L) / 3L);
        var summary = $"[NoLog streamed Base64 variable: {variableName}; bytes={file.SizeBytes}; base64Bytes={encodedLength}; sha256={file.Sha256}; contentType={file.ContentType}]";
        return (prefix, suffix, file, summary);
    }
    private static string ResolveHttpMediaType(string contentType) => contentType.Equals("json", StringComparison.OrdinalIgnoreCase) ? "application/json" : contentType.Equals("xml", StringComparison.OrdinalIgnoreCase) ? "application/xml" : contentType;
    /// <summary>For File and Script steps the response sheet can check <c>Step.output</c>: the body is wrapped as {"output": value}.</summary>
    private static string WrapOutput(RequestStep step, StepResult execution, string body)
    {
        if (step.StepType is not (StepType.File or StepType.Script) || execution.Outputs.Count == 0) return body;
        var main = execution.Outputs.TryGetValue("result", out var scriptValue) ? scriptValue : execution.Outputs.First().Value;
        var node = main is BinaryFileReference ? JsonSerializer.SerializeToNode(main) : main is string text ? System.Text.Json.Nodes.JsonValue.Create(text) : JsonSerializer.SerializeToNode(main);
        // Keep every path that worked before: a JSON object body gets an extra "output" property, anything else is wrapped.
        try { if (System.Text.Json.Nodes.JsonNode.Parse(body) is System.Text.Json.Nodes.JsonObject obj && !obj.ContainsKey("output")) { obj["output"] = node; return obj.ToJsonString(); } } catch (JsonException) { }
        return new System.Text.Json.Nodes.JsonObject { ["output"] = node }.ToJsonString();
    }
    private static BinaryFileReference? ResolveBinaryHttpBody(RequestStep step, LoadTestingTool.Domain.ExecutionContext context)
    {
        if (string.IsNullOrWhiteSpace(step.StepConfig)) return null;
        using var config = StepConfig.Parse(step);
        var root = config.RootElement;
        var property = root.EnumerateObject().FirstOrDefault(p => p.NameEquals("BodyFileVariable") || p.NameEquals("BinaryBodyVariable") || p.NameEquals("bodyFileVariable") || p.NameEquals("binaryBodyVariable"));
        if (property.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(property.Value.GetString())) return null;
        var variable = property.Value.GetString()!;
        if (!context.TryGet(variable, out var value) || value is not BinaryFileReference reference)
            throw new InvalidDataException($"HTTP binary body variable '{variable}' is missing or is not a binary file reference.");
        if (!File.Exists(reference.Path)) throw new FileNotFoundException("The binary body file reference no longer exists.", reference.Path);
        var contentType = root.EnumerateObject().FirstOrDefault(p => p.NameEquals("ContentType") || p.NameEquals("contentType"));
        return contentType.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(contentType.Value.GetString())
            ? new BinaryFileReference { Path = reference.Path, SizeBytes = reference.SizeBytes, Sha256 = reference.Sha256, ContentType = contentType.Value.GetString()! }
            : reference;
    }
    internal static (MultipartFormDataContent Content, string Summary) CreateMultipartContent(RequestStep step, string workspaceRoot, IReadOnlyDictionary<string, string> variables, LoadTestingTool.Domain.ExecutionContext context)
    {
        var options = StepConfig.Read<MultipartStepOptions>(step);
        if (options.Parts.Count == 0) throw new InvalidDataException($"Multipart HTTP step '{step.StepName}' must define at least one part.");
        var content = new MultipartFormDataContent(); var files = new List<string>(); var names = new List<string>();
        foreach (var part in options.Parts)
        {
            var name = RenderMultipartValue(part.Name ?? string.Empty, variables, context).Trim();
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException($"Multipart step '{step.StepName}' contains a part without a name.");
            names.Add(name);
            if (part.Type.Equals("file", StringComparison.OrdinalIgnoreCase))
            {
                // A file reference (a File step's output, written _*ReadPdf.output*_ or held by a request column) is the file itself; anything else is a path in the workspace.
                var fileReference = ReferencedFile(part.Path, context);
                var relative = fileReference is null ? RenderMultipartValue(part.Path ?? string.Empty, variables, context) : part.Path!;
                fileReference ??= ReferencedFile(relative, context);
                var path = fileReference?.Path ?? WorkspaceGuard.Resolve(workspaceRoot, relative);
                if (!File.Exists(path)) throw new FileNotFoundException($"Multipart file part '{relative}' was not found.", path);
                var info = new FileInfo(path); using var hash = SHA256.Create(); using var stream = File.OpenRead(path); var digest = Convert.ToHexString(hash.ComputeHash(stream)).ToLowerInvariant();
                var fileContent = new StreamContent(File.OpenRead(path));
                fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(string.IsNullOrWhiteSpace(part.ContentType) ? "application/octet-stream" : part.ContentType);
                var fileName = string.IsNullOrWhiteSpace(part.FileName) ? info.Name : RenderMultipartValue(part.FileName, variables, context);
                content.Add(fileContent, name, fileName); files.Add($"{name}:{fileName}; bytes={info.Length}; sha256={digest}; contentType={fileContent.Headers.ContentType}");
            }
            else
            {
                var value = RenderMultipartValue(part.Value ?? string.Empty, variables, context);
                content.Add(new StringContent(value, Encoding.UTF8), name);
            }
        }
        var summary = $"[multipart body omitted; parts={string.Join(", ", names)}; files={(files.Count == 0 ? "none" : string.Join(" | ", files))}]";
        return (content, summary);
    }
    private static BinaryFileReference? ReferencedFile(string? text, LoadTestingTool.Domain.ExecutionContext context)
    {
        var marker = System.Text.RegularExpressions.Regex.Match((text ?? string.Empty).Trim(), @"^_\*([\p{L}\p{N}._\-\[\]]+)\*_$");
        return marker.Success && context.TryGet(marker.Groups[1].Value, out var value) && value is BinaryFileReference reference ? reference : null;
    }
    private static string RenderMultipartValue(string value, IReadOnlyDictionary<string, string> variables, LoadTestingTool.Domain.ExecutionContext context)
    {
        var resolved = context.Resolve(value ?? string.Empty);
        return TemplateRenderer.Render(resolved, "text/plain", variables);
    }
    private static string ResolveContentType(RequestStep step) => step.StepType == StepType.Wcf ? "xml" : !string.IsNullOrWhiteSpace(step.ContentType) ? step.ContentType : Path.GetExtension(step.TemplateSource).TrimStart('.').ToLowerInvariant() switch { "xml" => "xml", _ => "json" };
    private static bool StatusMatches(int actual, string expected) => expected.Contains('-') ? int.TryParse(expected.Split('-')[0], out var min) && int.TryParse(expected.Split('-')[1], out var max) && actual >= min && actual <= max : expected.EndsWith("xx", StringComparison.OrdinalIgnoreCase) && int.TryParse(expected[..1], out var family) ? actual / 100 == family : int.TryParse(expected, out var exact) && actual == exact;

    /// <summary>"/Outer#2/Inner#5" becomes "Outer #2 > Inner #5".</summary>
    internal static string LoopRoundLabel(string? round) => string.IsNullOrEmpty(round) ? string.Empty
        : string.Join(" > ", round.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Replace("#", " #")));
}
