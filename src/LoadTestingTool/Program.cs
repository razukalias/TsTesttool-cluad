using System.Net;
using System.Net.Http;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using LoadTestingTool.Domain;
using LoadTestingTool.Excel;
using LoadTestingTool.Execution;
using LoadTestingTool.Reporting;
using LoadTestingTool.Validation;
using Microsoft.Extensions.Configuration;

namespace LoadTestingTool;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        AppConfig? loadedConfig = null;
        string? loadedRunId = null;
        try
        {
            var settingsPath = GetCommandLineValue(args, "--config", "--settings");
            var instanceKey = GetCommandLineValue(args, "--suite", "--instance");
            var serveConfig = GetCommandLineValue(args, "--serve");
            if (args.Any(x => x.Equals("--install-agent", StringComparison.OrdinalIgnoreCase) || x.Equals("--uninstall-agent", StringComparison.OrdinalIgnoreCase)))
                return LoadTestingTool.Execution.Agents.AgentInstaller.Run(args.Any(x => x.Equals("--uninstall-agent", StringComparison.OrdinalIgnoreCase)), GetCommandLineValue(args, "--share"), GetCommandLineValue(args, "--name"), GetCommandLineValue(args, "--max-jobs"), Console.Out);
            if (args.Any(x => x.Equals("--agent", StringComparison.OrdinalIgnoreCase)))
            {
                // an agent on a VM or test PC: takes parts of runs from the shared folder and runs them
                var shareRoot = GetCommandLineValue(args, "--share") ?? Environment.GetEnvironmentVariable("TST_AGENT_SHARE");
                if (string.IsNullOrWhiteSpace(shareRoot)) { Console.Error.WriteLine("[Fatal] --agent needs --share <shared folder>."); return 1; }
                var agentName = GetCommandLineValue(args, "--name") ?? Environment.MachineName;
                var maxJobs = int.TryParse(GetCommandLineValue(args, "--max-jobs"), out var mj) ? Math.Clamp(mj, 1, 16) : 1;
                using var agentStop = new CancellationTokenSource();
                Console.CancelKeyPress += (_, e) => { e.Cancel = true; agentStop.Cancel(); };
                Console.WriteLine("Press Ctrl+C to stop the agent.");
                await new LoadTestingTool.Execution.Agents.AgentWorker(new LoadTestingTool.Execution.Agents.AgentShare(shareRoot), agentName, maxJobs, Console.Out).RunAsync(agentStop.Token);
                return 0;
            }
            LoadTestingTool.Execution.Agents.RowShare.Current = LoadTestingTool.Execution.Agents.RowShare.Parse(GetCommandLineValue(args, "--share-part"), GetCommandLineValue(args, "--share-by"));
            if (args.Any(x => x.Equals("--desktop-agent", StringComparison.OrdinalIgnoreCase)))
            {
                var agentKey = GetCommandLineValue(args, "--key") ?? Environment.GetEnvironmentVariable("TST_AGENT_KEY");
                if (string.IsNullOrWhiteSpace(agentKey)) { agentKey = Guid.NewGuid().ToString("N"); Console.WriteLine($"No --key given: this run uses the key {agentKey}"); }
                var agentPort = int.TryParse(GetCommandLineValue(args, "--port"), out var p) ? p : 7710;
                var hiddenDesktop = args.Any(x => x.Equals("--hidden-desktop", StringComparison.OrdinalIgnoreCase));
                if (hiddenDesktop) Environment.SetEnvironmentVariable(LoadTestingTool.Execution.Desktop.HiddenDesktop.InsideVariable, "1");
                using var agent = new LoadTestingTool.Execution.Desktop.DesktopAgentServer(agentPort, agentKey, GetCommandLineValue(args, "--name"), anyHost: !hiddenDesktop);
                agent.Start();
                Console.WriteLine($"Desktop agent listening on port {agentPort}. Add it to agents.json as {{\"name\":\"{Environment.MachineName}\",\"url\":\"http://<this computer>:{agentPort}\",\"key\":\"…\"}}. Press Ctrl+C to stop.");
                using var agentStop = new CancellationTokenSource();
                Console.CancelKeyPress += (_, e) => { e.Cancel = true; agentStop.Cancel(); };
                try { await Task.Delay(Timeout.Infinite, agentStop.Token); } catch (OperationCanceledException) { }
                return 0;
            }
            if (serveConfig is not null)
            {
                using var stop = new CancellationTokenSource();
                Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
                var portText = GetCommandLineValue(args, "--port");
                return await MockServer.MockServerCli.RunAsync(serveConfig, int.TryParse(portText, out var servePort) ? servePort : null, Console.Out, Console.Error, stop.Token);
            }
            Secrets.SetOverrides(ParseSetValues(args));
            if (args.Any(x => x.Equals("--run-all", StringComparison.OrdinalIgnoreCase))) return await RunAllInstancesAsync(settingsPath);
            var config = LoadConfig(settingsPath, instanceKey);
            BrowserLaunch.WindowsSignInSites = config.WindowsSignInSites;   // Windows sign-in for the browsers of Browser steps
            loadedConfig = config;
            var workbookPath = GetCommandLineValue(args, "--excel", "--workbook") ?? config.ExcelFilePath;
            if (string.IsNullOrWhiteSpace(workbookPath)) throw new InvalidOperationException("No Excel workbook was specified.");
            if (Path.GetFileName(workbookPath).StartsWith("~$", StringComparison.Ordinal)) throw new InvalidOperationException($"The selected workbook is an Excel temporary lock file: '{workbookPath}'. Close Excel or select the real workbook file.");
            if (int.TryParse(GetCommandLineValue(args, "--max-parallel-rows"), out var maxRowsOverride)) config.MaxParallelRows = Math.Clamp(maxRowsOverride, 1, 100);
            config.ResultsFolder = GetCommandLineValue(args, "--results") ?? config.ResultsFolder;
            if (args.Any(a => a.Equals("--validate-only", StringComparison.OrdinalIgnoreCase))) return CiReports.ValidateOnly(workbookPath, GetCommandLineValue(args, "--junit") ?? Path.Combine(config.ResultsFolder, "validation_junit.xml"));
            var failOn = (GetCommandLineValue(args, "--fail-on") ?? "any").Trim().ToLowerInvariant();
            if (failOn is not ("any" or "errors" or "bugs" or "new")) throw new InvalidOperationException("--fail-on must be any, errors, bugs or new.");
            var retries = int.TryParse(GetCommandLineValue(args, "--retry"), out var retryCount) ? Math.Clamp(retryCount, 0, 5) : 0;
            var timeoutMinutes = double.TryParse(GetCommandLineValue(args, "--timeout-minutes"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var minutes) && minutes > 0 ? minutes : 0;
            config.TemplatesFolder = GetCommandLineValue(args, "--templates") ?? config.TemplatesFolder;
            config.HistoryFolder = GetCommandLineValue(args, "--history") ?? config.HistoryFolder;
            config.LogsFolder = GetCommandLineValue(args, "--logs") ?? config.LogsFolder;
            config.ResultsFolder = GetCommandLineValue(args, "--results") ?? config.ResultsFolder;
            if (bool.TryParse(GetCommandLineValue(args, "--generate-results"), out var generateResults)) config.GenerateResults = generateResults;
            if (bool.TryParse(GetCommandLineValue(args, "--internal-log"), out var internalLogging)) config.InternalLoggingEnabled = internalLogging;
            var parallelValue = GetCommandLineValue(args, "--environments-parallel") ?? GetCommandLineValue(args, "--scenarios-parallel");
            if (bool.TryParse(parallelValue, out var environmentsParallel)) config.RunEnvironmentsParallel = environmentsParallel;
            // run safety: --safety ask|auto|off, --safe-rows N (chosen in the app's run check; 0 = no limit), --window-limit N, --browser-window headless (this run only)
            var safetyMode = GetCommandLineValue(args, "--safety") ?? config.RunSafety;
            int? safeRowsChosen = int.TryParse(GetCommandLineValue(args, "--safe-rows"), out var chosenRows) ? Math.Max(0, chosenRows) : null;
            if (int.TryParse(GetCommandLineValue(args, "--window-limit"), out var windowLimit)) config.BrowserWindowLimit = Math.Max(0, windowLimit);
            if (GetCommandLineValue(args, "--browser-window") is { Length: > 0 } forcedWindow) StepConfig.ForceBrowserWindow = forcedWindow.Trim().ToLowerInvariant();
            config.InstanceId = GetCommandLineValue(args, "--instance-id") ?? config.InstanceId;
            config.RunId = GetCommandLineValue(args, "--run-id") ?? config.RunId;
            var uiLaunchId = GetCommandLineValue(args, "--ui-launch-id") ?? "not-provided";
            var uiLaunchAt = GetCommandLineValue(args, "--ui-launch-at") ?? "not-provided";
            config.EnvironmentSelection = GetCommandLineValue(args, "--environments") ?? config.EnvironmentSelection;
            config.RowsExecutionMode = GetCommandLineValue(args, "--rows-execution-mode") ?? GetCommandLineValue(args, "--execution-mode") ?? config.RowsExecutionMode;
            var dataIdSelection = GetCommandLineValue(args, "--dataids") ?? config.DataIdSelection;
            var stepSelection = GetCommandLineValue(args, "--steps") ?? config.StepSelection;
            // --rerun: use the random numbers, GUIDs, dates, script results and response values of the last run instead of making new ones, for every step.
            // --rerun-steps {"1":["StepB"]}: the same, only for those steps (the others in the run generate new values).
            var rerunAll = args.Any(a => a.Equals("--rerun", StringComparison.OrdinalIgnoreCase)) && !string.Equals(GetCommandLineValue(args, "--rerun"), "false", StringComparison.OrdinalIgnoreCase);
            var rerunSteps = ParseRerunSteps(GetCommandLineValue(args, "--rerun-steps"));
            var rerun = rerunAll || rerunSteps.Count > 0;
            // --rerun-of <runId>: this run re-runs that run. Old data (when --rerun / --rerun-steps ask for it) is then the data of that run, not the newest; the history records the link.
            var rerunOf = GetCommandLineValue(args, "--rerun-of");
            if (!config.RowsExecutionMode.Equals("parallel", StringComparison.OrdinalIgnoreCase) && !config.RowsExecutionMode.Equals("sequential", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("rows-execution-mode must be 'parallel' or 'sequential'.");
            var runId = string.IsNullOrWhiteSpace(config.RunId) ? $"{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}"[..25] : config.RunId;
            loadedRunId = runId;
            if (config.GenerateResults) Directory.CreateDirectory(config.ResultsFolder);
            Directory.CreateDirectory(config.HistoryFolder);
            Directory.CreateDirectory(config.LogsFolder);
            var runtimeFolder = config.GenerateResults
                ? config.ResultsFolder
                : Path.Combine(config.LogsFolder, ".runtime");
            Directory.CreateDirectory(runtimeFolder);
            var runEventFolder = Path.Combine(runtimeFolder, $"Run_{InternalLogger.SafeFolderName(runId)}");
            Directory.CreateDirectory(runEventFolder);
            var stopFile = Path.Combine(runtimeFolder, $"run_{InternalLogger.SafeFolderName(runId)}.stop");
            using var cancellation = new CancellationTokenSource();
            using var stopMonitorCancellation = new CancellationTokenSource();
            var timedOut = false;
            if (timeoutMinutes > 0) { var timer = new System.Timers.Timer(TimeSpan.FromMinutes(timeoutMinutes).TotalMilliseconds) { AutoReset = false }; timer.Elapsed += (_, _) => { timedOut = true; Console.Error.WriteLine($"The run took longer than {timeoutMinutes} minutes and is stopped."); try { cancellation.Cancel(); } catch (ObjectDisposedException) { } }; timer.Start(); }
            using var runEvents = new LiveEventWriter(runEventFolder, config.InstanceId, runId, "_aggregate");
            ConsoleCancelEventHandler? cancelHandler = (_, eventArgs) => { eventArgs.Cancel = true; cancellation.Cancel(); Console.Error.WriteLine("Cancellation requested. Finishing the current operation..."); };
            Console.CancelKeyPress += cancelHandler;
            var stopMonitor = MonitorStopFileAsync(stopFile, cancellation, stopMonitorCancellation.Token);
            if (config.Agents.UsesAgents && LoadTestingTool.Execution.Agents.RowShare.Current is null && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TST_AGENT_NAME")) && !args.Any(a => a.Equals("--no-agents", StringComparison.OrdinalIgnoreCase)))
            {
                // the rows go to agents: this process hands out the parts and brings their events and results into this run's folder
                try
                {
                    var coordinator = new LoadTestingTool.Execution.Agents.AgentCoordinator(config, runId, runtimeFolder, runEvents, Console.Out) { WorkbookPath = workbookPath, PassThrough = PassThroughForAgents(args) };
                    var code = await coordinator.RunAsync(cancellation.Token);
                    stopMonitorCancellation.Cancel();
                    return code;
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    runEvents.WriteIssue("Error", "Agents", ex.Message, config.EnvironmentSelection, "", "", "<startup>");
                    Console.Error.WriteLine($"[Fatal] {ex.Message}");
                    return 1;
                }
            }
            var httpHandler = new HttpClientHandler { UseDefaultCredentials = true, AutomaticDecompression = DecompressionMethods.All };
            // the login calls of the authentication profiles use the plain client (same cookies, no credentials added to them); every other request goes through the handler that adds the credentials
            using var loginHttp = new HttpClient(httpHandler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(Math.Max(5, config.RequestTimeoutSeconds)) };
            AuthManager.Current = new AuthManager(config.Auth, loginHttp);   // also without profiles: a step can carry its own "auth" settings
            using var http = new HttpClient(AuthManager.Current is { } authManager ? new AuthHandler(httpHandler, authManager) : httpHandler) { Timeout = Timeout.InfiniteTimeSpan };
            WorkbookModel workbook;
            byte[]? workbookContent = null;   // the workbook as this run reads it, for the database's snapshot
            try
            {
                RunValueMemory.Active = new RunValueMemory(HistoryStores.Reader(config.HistoryFolder, config.HistoryStorage).OpenRunState(rerunOf));
                RunValueMemory.Active.BeginRead(reuse: false);
                workbook = new WorkbookReader().Read(workbookPath);
                if (config.HistorySnapshotWorkbook)
                {
                    try { using var stream = new FileStream(workbookPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var copy = new MemoryStream(); stream.CopyTo(copy); workbookContent = copy.ToArray();
                          if (config.HistoryStorage == HistoryStorage.Files) WorkbookVersions.Save(config.HistoryFolder, runId, workbookContent); }   // the database gets its copy with the run
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"[Warning] The workbook could not be copied into the history: {ex.Message}"); }
                }
            }
            catch (Exception ex)
            {
                var validationLog = WriteStartupFailureLog(config, runId, workbookPath, args, ex);
                runEvents.WriteIssue("Error", "Validation", ex.Message, config.EnvironmentSelection, "", "", "<startup>");
                Console.Error.WriteLine($"[Fatal] {ex.Message}\n[Internal log] {validationLog}");
                return 1;
            }
            var expression = GetCommandLineValue(args, "--testcases") ?? config.TestcaseSelection;
            if (string.IsNullOrWhiteSpace(expression) && config.PromptForTestcaseSelection) { Console.Write("Testcase selection (0=all): "); expression = Console.ReadLine(); }
            var indexes = new TestcaseSelectionParser().Parse(expression, workbook.Testcases.Select(t => t.TestcaseIndex));
            Console.WriteLine($"Selected testcase indexes: {string.Join(", ", indexes)}");
            Console.WriteLine($"Testcase execution order: {(config.RunEnvironmentsParallel ? "parallel" : "sequential")}");
            var selection = new RuntimeSelection { Input = string.IsNullOrWhiteSpace(expression) ? "0" : expression!, Indexes = indexes, Source = GetCommandLineValue(args, "--testcases") is not null ? "command-line" : "appsettings.json" };
            var overall = new RunResult { RunId = runId, Selection = selection, StartedAt = DateTimeOffset.Now };
            // what an earlier runner that was killed left behind (its history was never saved) is picked up before this run starts
            if (config.HistoryStorage != HistoryStorage.Files)
            {
                try
                {
                    var caught = RunRecovery.CatchUp(config, config.ResultsFolder, config.Environments);
                    if (!caught.Nothing) Console.WriteLine($"[Recovery] {caught.RunsRecovered} runs rebuilt from event files, {caught.LogsRenamed} logs of dead runs renamed, {caught.LogsStored} logs stored in the history database.");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"[Warning] Recovery of earlier runs was skipped: {ex.Message}"); }
            }
            var work = new RunSelectionPlanner().Build(workbook, indexes, stepSelection, config.EnvironmentSelection, GetCommandLineValue(args, "--environments-json"), config.Environments);
            // A re-run (--rerun) sees the same generated values as the run it follows: the workbook is read again with the old values put back.
            // Cells that were edited since still get new ones; a run without --rerun always generates new values.
            if (rerun && RunValueMemory.Active is { HasPrevious: true } memory)
            {
                memory.ReuseOnly(rerunAll ? null : RerunPlan.StepsToReuse(workbook, RerunPlan.Parse(GetCommandLineValue(args, "--rerun-steps"))));   // ticked steps and the ones before them
                memory.BeginRead(reuse: true);
                workbook = new WorkbookReader().Read(workbookPath);
                work = new RunSelectionPlanner().Build(workbook, indexes, stepSelection, config.EnvironmentSelection, GetCommandLineValue(args, "--environments-json"), config.Environments);
                Console.WriteLine(rerunAll ? "Rerun: reusing the generated values (random numbers, GUIDs, dates, script results) and saved response values from the last run for unchanged data." : $"Rerun: reusing the last run's generated values for {string.Join(", ", rerunSteps)}; other steps generate new values.");
            }
            else if (rerun) Console.WriteLine(string.IsNullOrWhiteSpace(rerunOf) ? "Rerun: no history found for this workbook (it may have been cleaned up), so new values are generated." : $"Rerun: no history found for run {rerunOf} (it may have been cleaned up), so new values are generated.");
            Console.WriteLine("Selected work: " + string.Join("; ", work.Select(x => $"{x.Testcase.TestcaseIndex} [{(string.IsNullOrEmpty(x.Environment) ? "default" : x.Environment)}]: {string.Join(", ", x.Testcase.Steps.Select(s => s.StepName))}")));
            var flaky = new List<string>();   // rows that failed and passed on a retry
            RunComparison? comparison = null;
            var filters = ParseDataIdSelection(dataIdSelection);
            // --rows-by-environment {"qa":["d2","d5"],"":["d7"]}: each data row runs only in the environments listed for it (a re-run of failed rows); "" is the default environment.
            var rowsByEnvironment = ParseRowsByEnvironment(GetCommandLineValue(args, "--rows-by-environment"));
            if (rowsByEnvironment.Count > 0) work = work.Where(x => rowsByEnvironment.ContainsKey(x.Environment ?? string.Empty)).ToList();
            IReadOnlyDictionary<int, IReadOnlySet<string>> FiltersOf(string? environment, int testcaseIndex)
                => rowsByEnvironment.TryGetValue(environment ?? string.Empty, out var ids)
                    ? new Dictionary<int, IReadOnlySet<string>>(filters) { [testcaseIndex] = ids }
                    : filters;
            var sequentialRows = config.RowsExecutionMode.Equals("loop", StringComparison.OrdinalIgnoreCase) || config.RowsExecutionMode.Equals("sequential", StringComparison.OrdinalIgnoreCase);
            var planned = work.Select(x =>
            {
                var ids = FiltersOf(x.Environment, x.Testcase.TestcaseIndex).TryGetValue(x.Testcase.TestcaseIndex, out var chosen) ? chosen : null;
                var rows = workbook.RequestData.Values.Count(r => r.TestcaseIndex == x.Testcase.TestcaseIndex && (ids is null || ids.Contains(r.DataId)));
                return new PlannedWork(x.Testcase.Testcase, x.Environment ?? string.Empty, x.Testcase.Steps, rows, config.Iterations, config.MaxParallelRows, sequentialRows);
            }).ToList();
            void SafetyIssue(string severity, string text) { runEvents.WriteIssue(severity, "Run safety", text, config.EnvironmentSelection); Console.WriteLine(text); }
            SafetyAdvice? safety = null;
            try { safety = RunSafetyRun.Begin(safetyMode, safeRowsChosen, config.BrowserWindowLimit, planned, config.RunEnvironmentsParallel, SafetyIssue, Console.WriteLine); }
            catch (Exception ex) { Console.Error.WriteLine($"[Warning] The run check could not measure this PC, the run goes on without it: {ex.Message}"); }
            try
            {
                if (config.RunEnvironmentsParallel) await Task.WhenAll(work.Select(x => RunTestcaseAsync(x.Testcase, x.Environment, workbook, overall, http, config, runId, selection, FiltersOf(x.Environment, x.Testcase.TestcaseIndex), uiLaunchId, uiLaunchAt, cancellation.Token)));
                else foreach (var item in work)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    await RunTestcaseAsync(item.Testcase, item.Environment, workbook, overall, http, config, runId, selection, FiltersOf(item.Environment, item.Testcase.TestcaseIndex), uiLaunchId, uiLaunchAt, cancellation.Token);
                }
                // --retry N: the rows that failed run again, up to N more times; a row that passes then is reported as flaky and replaces its failed result
                for (var attempt = 1; attempt <= retries && !cancellation.IsCancellationRequested; attempt++)
                {
                    var failedRows = overall.Testcases.Where(t => t.Result == "FAILED").GroupBy(t => (t.TestcaseIndex, Environment: t.Environment ?? string.Empty)).ToList();
                    if (failedRows.Count == 0) break;
                    Console.WriteLine($"Retry {attempt} of {retries}: {failedRows.Sum(g => g.Select(t => t.DataId).Distinct().Count())} failed rows run again.");
                    foreach (var group in failedRows)
                    {
                        var definition = workbook.Testcases.FirstOrDefault(x => x.TestcaseIndex == group.Key.TestcaseIndex);
                        if (definition is null) continue;
                        var ids = group.Select(t => t.DataId).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        var retryRun = new RunResult { RunId = runId, Selection = selection, StartedAt = DateTimeOffset.Now, Environment = group.Key.Environment };
                        await RunTestcaseAsync(definition, group.Key.Environment, workbook, retryRun, http, config, runId, selection, new Dictionary<int, IReadOnlySet<string>> { [group.Key.TestcaseIndex] = ids }, uiLaunchId, uiLaunchAt, cancellation.Token);
                        lock (overall.Testcases)
                            foreach (var id in ids)
                            {
                                var again = retryRun.Testcases.Where(t => string.Equals(t.DataId, id, StringComparison.OrdinalIgnoreCase)).ToList();
                                if (again.Count == 0) continue;
                                overall.Testcases.RemoveAll(t => t.TestcaseIndex == group.Key.TestcaseIndex && (t.Environment ?? string.Empty) == group.Key.Environment && string.Equals(t.DataId, id, StringComparison.OrdinalIgnoreCase));
                                overall.Testcases.AddRange(again);
                                var label = $"{definition.Testcase} [{(string.IsNullOrEmpty(group.Key.Environment) ? "default" : group.Key.Environment)}] {id} (passed on retry {attempt})";
                                if (again.All(t => t.Result != "FAILED") && !flaky.Contains(label)) flaky.Add(label);
                            }
                    }
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                overall.Cancelled = true;
                Console.Error.WriteLine("Run cancelled.");
            }
            finally
            {
                try { RunSafetyRun.End(safety, SafetyIssue, Console.WriteLine); } catch (Exception ex) { Console.Error.WriteLine($"[Warning] Run safety summary failed: {ex.Message}"); }
                StepConfig.ForceBrowserWindow = null;
                var runState = RunValueMemory.Active?.Export();
                RunValueMemory.Active = null;
                overall.Cancelled |= cancellation.IsCancellationRequested;
                overall.EndedAt = DateTimeOffset.Now;
                var overallResult = overall.Cancelled ? "cancelled" : overall.Testcases.Any(t => t.Result == "FAILED") ? "failed" : "passed";
                var historyPath = string.Empty;
                var historyFiles = Array.Empty<string>();
                try
                {
                    var historyWriter = new HistoryWriter(config) { RunState = runState, RerunOf = rerunOf };
                    if (config.HistoryStorage != HistoryStorage.Database)
                        historyFiles = config.GenerateRowHistory ? historyWriter.WritePerTestcase(overall, workbook).ToArray() : Array.Empty<string>();
                    HistoryStores.SaveToDatabase(config, overall, runState, rerunOf, workbookContent);
                    HistoryStores.SaveLogs(config, runId);
                    if (config.GenerateAggregateHistory && config.HistoryStorage != HistoryStorage.Database)
                    {
                        var aggregateFolder = Path.Combine(config.HistoryFolder, "_aggregate", overallResult);
                        var aggregateName = $"Execution_History_{InternalLogger.SafeFolderName(runId)}.xlsx";
                        historyFiles = historyFiles.Append(historyWriter.Write(overall, aggregateFolder, aggregateName, workbook)).ToArray();
                    }
                    historyPath = historyFiles.FirstOrDefault() ?? string.Empty;
                    if (historyPath.Length == 0 && config.HistoryStorage != HistoryStorage.Files) historyPath = new SqliteHistoryStore(config.HistoryFolder).Path_;   // Database only: say where the history is
                }
                catch (Exception ex) { runEvents.WriteIssue("Warning", "History", ex.Message); Console.Error.WriteLine($"[Warning] History generation failed: {ex.Message}"); }
                if (config.GenerateResults) WriteMetrics(config.ResultsFolder, runId, overall);
                try
                {
                    var ciFolder = Path.Combine(config.ResultsFolder, $"Run_{InternalLogger.SafeFolderName(runId)}");
                    var junitPath = GetCommandLineValue(args, "--junit") ?? (config.GenerateResults ? Path.Combine(ciFolder, "junit.xml") : null);
                    var summaryPath = GetCommandLineValue(args, "--summary") ?? (config.GenerateResults ? Path.Combine(ciFolder, "summary.json") : null);
                    var textPath = GetCommandLineValue(args, "--text") ?? (config.GenerateResults ? Path.Combine(ciFolder, "report.md") : null);
                    comparison = RunComparison.Compare(overall, RunComparison.FindPrevious(config.ResultsFolder, runId, GetCommandLineValue(args, "--compare-with")));
                    var exitNow = CiReports.ExitCode(overall, failOn, timedOut, comparison);
                    if (junitPath is not null) CiReports.WriteJUnit(junitPath, overall);
                    if (summaryPath is not null) CiReports.WriteSummary(summaryPath, overall, exitNow, failOn, comparison, flaky, retries);
                    var markdown = CiText.Markdown(overall, exitNow, comparison, flaky, retries);
                    if (textPath is not null)
                    {
                        CiText.Write(textPath, markdown);
                        if (Environment.GetEnvironmentVariable("TF_BUILD") is "True" or "true") Console.WriteLine($"##vso[task.uploadsummary]{Path.GetFullPath(textPath)}");   // shown on the Azure DevOps run page
                    }
                    if (comparison is not null) Console.WriteLine($"[Compared with {comparison.PreviousRunId}] newly failing={comparison.NewlyFailing.Count}; fixed={comparison.Fixed.Count}; new steps={comparison.NewSteps}; slower={comparison.Slower.Count}");
                    if (flaky.Count > 0) Console.WriteLine($"[Flaky] {flaky.Count} rows passed only on a retry.");
                    var notifyUrl = GetCommandLineValue(args, "--notify-url");
                    if (!string.IsNullOrWhiteSpace(notifyUrl) && (exitNow != 0 || !string.Equals(GetCommandLineValue(args, "--notify-on"), "failure", StringComparison.OrdinalIgnoreCase)))
                    {
                        var summaryText = summaryPath is not null && File.Exists(summaryPath) ? File.ReadAllText(summaryPath) : "{}";
                        var problem = await CiText.NotifyAsync(Secrets.Expand(notifyUrl, "--notify-url"), GetCommandLineValue(args, "--notify-format") ?? "json", summaryText, markdown);
                        Console.WriteLine(problem is null ? "[Notified] The result was sent to the webhook." : $"[Warning] The webhook was not reached: {Secrets.Mask(problem)}");
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException or InvalidDataException) { Console.Error.WriteLine($"[Warning] The CI report could not be written: {ex.Message}"); }
                runEvents.WriteRunCompleted(overall, historyPath);
                Console.WriteLine($"[Run complete] result={(overall.Cancelled ? "CANCELLED" : overall.Testcases.Any(t => t.Result == "FAILED") ? "FAILED" : "PASSED")}; requests={overall.Metrics.TotalRequests}; p95={overall.Metrics.P95DurationMs}ms; rps={overall.Metrics.RequestsPerSecond:F2}; historyFiles={historyFiles.Length}; history={historyPath}");
                try { if (File.Exists(stopFile)) File.Delete(stopFile); } catch { }
                stopMonitorCancellation.Cancel();
                await stopMonitor;
                Console.CancelKeyPress -= cancelHandler;
            }
            return CiReports.ExitCode(overall, failOn, timedOut, comparison);
        }
        catch (Exception ex)
        {
            var location = loadedConfig is null || string.IsNullOrWhiteSpace(loadedRunId) ? null : WriteStartupFailureLog(loadedConfig, loadedRunId, "<startup>", args, ex);
            Console.Error.WriteLine(location is null ? $"[Fatal] {ex.Message}" : $"[Fatal] {ex.Message}\n[Internal log] {location}"); return 1;
        }
    }

    /// <summary>--set NAME=value (repeatable): the values for ${NAME} in appsettings.json and in the workbook.</summary>
    private static Dictionary<string, string> ParseSetValues(string[] args)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].Equals("--set", StringComparison.OrdinalIgnoreCase)) continue;
            var pair = i + 1 < args.Length ? args[i + 1] : string.Empty;
            var at = pair.IndexOf('=');
            if (at <= 0) throw new ArgumentException("--set needs NAME=value, for example --set API_TOKEN=abc123.");
            values[pair[..at].Trim()] = pair[(at + 1)..];
            i++;
        }
        return values;
    }

    private static async Task MonitorStopFileAsync(string stopFile, CancellationTokenSource cancellation, CancellationToken monitorToken)
    {
        try
        {
            while (!monitorToken.IsCancellationRequested)
            {
                if (File.Exists(stopFile)) { cancellation.Cancel(); return; }
                await Task.Delay(250, monitorToken);
            }
        }
        catch (OperationCanceledException) { }
    }

    private static void WriteMetrics(string resultsFolder, string runId, RunResult run)
    {
        var metricsPath = Path.Combine(resultsFolder, $"Run_{InternalLogger.SafeFolderName(runId)}", "metrics.json");
        Directory.CreateDirectory(Path.GetDirectoryName(metricsPath)!);
        File.WriteAllText(metricsPath, JsonSerializer.Serialize(new { runId, run.Cancelled, startedAt = run.StartedAt, endedAt = run.EndedAt, metrics = run.Metrics }, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static string WriteStartupFailureLog(AppConfig config, string runId, string workbookPath, string[] args, Exception exception)
    {
        var file = $"startup_failed_{InternalLogger.SafeFolderName(runId)}.log";
        using var logger = new InternalLogger(config.LogsFolder, config.InstanceId, runId, true, null, file);
        logger.Info($"Runner startup/preflight failure. Workbook={workbookPath}; arguments={string.Join(' ', args)}");
        logger.Error("Runner did not reach testcase execution.", exception);
        return logger.FilePath ?? Path.Combine(config.LogsFolder, file);
    }

    private static async Task RunTestcaseAsync(TestcaseDefinition testcase, string environment, WorkbookModel workbook, RunResult overall, HttpClient http, AppConfig config, string runId, RuntimeSelection selection, IReadOnlyDictionary<int, IReadOnlySet<string>> filters, string uiLaunchId, string uiLaunchAt, CancellationToken cancellationToken)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var testcaseName = InternalLogger.SafeFolderName(testcase.Testcase);
        var environmentName = string.IsNullOrWhiteSpace(environment) ? "default" : InternalLogger.SafeFolderName(environment);
        var threadCount = Math.Max(1, config.Threads);
        var iterationCount = Math.Max(1, config.Iterations);
        var shortRunId = ShortRunId(runId);
        var logStem = $"{testcaseName}_{environmentName}_{{0}}_{stamp}_T{threadCount}_I{iterationCount}_Run_{shortRunId}";
        var runningLogName = string.Format(logStem, "running") + ".log";
        var runningProcessLogName = string.Format(logStem, "running") + "_process.log";
        var folderName = $"{testcaseName}_{environmentName}_{stamp}";
        var resultFolder = config.GenerateResults
            ? Path.Combine(config.ResultsFolder, cancellationToken.IsCancellationRequested ? "cancelled" : "running", folderName + "_" + Guid.NewGuid().ToString("N"))
            : string.Empty;
        if (config.GenerateResults) Directory.CreateDirectory(resultFolder);
        var logFolder = config.LogsFolder;
        Directory.CreateDirectory(logFolder);
        var logger = new InternalLogger(logFolder, config.InstanceId, runId, config.InternalLoggingEnabled, null, runningLogName) { ErrorsOnly = config.InternalLogErrorsOnly };
        var processLogger = new InternalLogger(logFolder, config.InstanceId, runId, config.InternalLoggingEnabled, null, runningProcessLogName) { ErrorsOnly = config.InternalLogErrorsOnly };
        var eventRoot = config.GenerateResults ? config.ResultsFolder : Path.Combine(config.LogsFolder, ".runtime");
        var eventFolder = Path.Combine(eventRoot, $"Run_{InternalLogger.SafeFolderName(runId)}");
        using var events = new LiveEventWriter(eventFolder, config.InstanceId, runId, $"_{InternalLogger.SafeFolderName(testcase.Testcase)}_{Guid.NewGuid():N}");
        var spoolRoot = Path.Combine(eventRoot, $"Run_{InternalLogger.SafeFolderName(runId)}");
        using var spool = config.SpoolResultsToDisk
            ? new RunResultSpool(Path.Combine(spoolRoot, $"rows_{testcaseName}_{environmentName}.ndjson"))
            : null;
        var local = new RunResult { RunId = runId, Selection = selection, StartedAt = DateTimeOffset.Now, Environment = environment };
        logger.Info($"UI diagnostic correlation. uiLaunchId={uiLaunchId}; uiLaunchAt={uiLaunchAt}; runnerStartedAt={DateTimeOffset.Now:O}; processId={Environment.ProcessId}");
        processLogger.Info($"Testcase process started. Index={testcase.TestcaseIndex}; name={testcase.Testcase}; environment={environment}");
        void WriteRequestEvent(RequestResult result)
        {
            events.WriteRequest(result);
            if (result.ManualAction || result.StepType.Equals("ActionManual", StringComparison.OrdinalIgnoreCase)) events.WriteManualCompleted(result);
        }
        var runner = new TestRunner(http, new AssertionEngine(), config.TemplatesFolder, config.RequestTimeoutSeconds, WriteRequestEvent, logger, new FeatureConfig
        {
            WorkspaceRoot = Path.GetFullPath(config.WorkspaceRoot),
            TemplatesFolder = Path.GetFullPath(config.TemplatesFolder),
            Connections = config.Connections,
            Auth = AuthManager.Current
        }, events.WriteManualPending, eventFolder, string.Equals(uiLaunchId, "not-provided", StringComparison.OrdinalIgnoreCase));
        filters.TryGetValue(testcase.TestcaseIndex, out var selectedDataIds);
        runner.Profile = new LoadProfile(config.RampUpSeconds, config.PacingSeconds, config.RunForMinutes);
        LoadTestingTool.Execution.WebFlow.RequestPacer.PerSecond = config.TargetRequestsPerSecond;
        LoadTestingTool.Execution.WebFlow.TransactionLog.Clear();
        try
        {
                await runner.RunAsync(testcase, workbook, local, cancellationToken, environment, config.RowsExecutionMode, selectedDataIds, config.Threads, config.Iterations, config.ParallelRowStartIntervalMs, config.IterationIntervalMs, config.MaxParallelRows, spool is null ? null : new Action<TestcaseResult>(spool.Append));
                // the transactions of the WebFlow steps (one action of the person each): count, average, 95th percentile and the limit, for the log and the report
                foreach (var transactionLine in LoadTestingTool.Execution.WebFlow.TransactionLog.Save(eventFolder, $"{testcaseName}_{environmentName}")) logger.Info(transactionLine);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            local.Cancelled = true;
            logger.Warn($"Testcase cancelled. testcase={testcase.Testcase}; environment={environment}");
        }
        catch (Exception ex)
        {
            logger.Error($"Unhandled testcase execution exception. testcase={testcase.Testcase}; environment={environment}", ex);
            events.WriteIssue("Error", "Unexpected error", ex.Message, environment, testcase.Testcase, selectedDataIds?.FirstOrDefault() ?? "", "<runner>");
            local.Testcases.Add(new TestcaseResult
            {
                RunId = runId, TestcaseIndex = testcase.TestcaseIndex, Testcase = testcase.Testcase,
                DataId = selectedDataIds?.FirstOrDefault() ?? "", Thread = 0, Iteration = 0,
                StartedAt = DateTimeOffset.Now, EndedAt = DateTimeOffset.Now, Environment = environment,
                Requests = { new RequestResult
                {
                    RunId = runId, RequestId = $"FATAL-{Guid.NewGuid():N}", TestcaseIndex = testcase.TestcaseIndex,
                    Testcase = testcase.Testcase, DataId = selectedDataIds?.FirstOrDefault() ?? "", StepName = "<runner>",
                    StartedAt = DateTimeOffset.Now, EndedAt = DateTimeOffset.Now, HttpStatus = 500,
                    ErrorMessage = ex.Message, FailureCategory = FailureCategories.Infrastructure, Environment = environment
                } }
            });
        }
        local.EndedAt = DateTimeOffset.Now;
        var failed = local.Cancelled || local.Testcases.Any(t => t.Result == "FAILED");
        events.WriteTestcaseCompleted(local);
        logger.Info($"Testcase completed. Result={(local.Cancelled ? "CANCELLED" : failed ? "FAILED" : "PASSED")}; requests={local.Metrics.TotalRequests}; p95={local.Metrics.P95DurationMs}ms");
        processLogger.Info($"Testcase process completed. Result={(local.Cancelled ? "CANCELLED" : failed ? "FAILED" : "PASSED")}");
        logger.Dispose();
        processLogger.Dispose();
        var finalResult = local.Cancelled ? "cancelled" : failed ? "failed" : "passed";
        MoveInternalLog(logger.FilePath, Path.Combine(config.LogsFolder, string.Format(logStem, finalResult) + ".log"));
        HistoryStores.LogFinished(config, testcase.Testcase, environment, finalResult, Path.Combine(config.LogsFolder, string.Format(logStem, finalResult) + ".log"));
        MoveInternalLog(processLogger.FilePath, Path.Combine(config.LogsFolder, string.Format(logStem, finalResult) + "_process.log"));
        if (Directory.Exists(resultFolder))
        {
            var environmentFolder = string.IsNullOrWhiteSpace(environment) ? string.Empty : InternalLogger.SafeFolderName(environment);
            var finalFolder = string.IsNullOrWhiteSpace(environmentFolder)
                ? Path.Combine(config.ResultsFolder, finalResult, Path.GetFileName(resultFolder))
                : Path.Combine(config.ResultsFolder, environmentFolder, finalResult, Path.GetFileName(resultFolder));
            Directory.CreateDirectory(Path.GetDirectoryName(finalFolder)!);
            Directory.Move(resultFolder, finalFolder);
        }
        lock (overall.Testcases) overall.Testcases.AddRange(local.Testcases);
        Console.WriteLine($"[Done] {testcase.Testcase} [{(string.IsNullOrWhiteSpace(environment) ? "default" : environment)}] -> {(config.GenerateResults ? resultFolder : "result artifacts disabled")}");
    }

    private static string ShortRunId(string runId)
    {
        var safe = InternalLogger.SafeFolderName(runId);
        return safe.Length <= 8 ? safe : safe[^8..];
    }

    private static void MoveInternalLog(string? source, string destination)
    {
        if (string.IsNullOrWhiteSpace(source) || !File.Exists(source)) return;
        if (File.Exists(destination)) File.Delete(destination);
        File.Move(source, destination);
    }

    private static string DataIdFileName(IReadOnlyList<string> ids)
    {
        if (ids.Count == 0) return "dataid_unknown.xlsx";
        var tokens = ids.Select(InternalLogger.SafeFolderName).ToList();
        return "dataid_" + string.Join("_", tokens) + ".xlsx";
    }

    private static Dictionary<string, IReadOnlySet<string>> ParseRowsByEnvironment(string? json)
    {
        var result = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json)) return result;
        try
        {
            foreach (var pair in System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string[]>>(json) ?? [])
                result[pair.Key] = pair.Value.ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (System.Text.Json.JsonException ex) { throw new InvalidDataException("--rows-by-environment must be a JSON object of environment to data ids.", ex); }
        return result;
    }

    private static IReadOnlyDictionary<int, IReadOnlySet<string>> ParseDataIdSelection(string? value)
    {
        var result = new Dictionary<int, IReadOnlySet<string>>();
        if (string.IsNullOrWhiteSpace(value) || value == "0") return result;
        foreach (var group in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = group.Split(':', 2); if (parts.Length != 2 || !int.TryParse(parts[0], out var index)) throw new InvalidDataException($"Invalid data ID selection group '{group}'. Expected testcase:dataid1,dataid2.");
            var ids = parts[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (ids.Count > 0) result[index] = ids;
        }
        return result;
    }

    private static AppConfig LoadConfig(string? settingsPath = null, string? instanceKey = null)
    {
        var path = Path.GetFullPath(settingsPath ?? "appsettings.json", Directory.GetCurrentDirectory());
        if (settingsPath is null && !File.Exists(path) && File.Exists(Path.Combine(AppContext.BaseDirectory, "appsettings.json"))) path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");   // started from another folder: the settings next to the program
        var baseDirectory = Path.GetDirectoryName(path)!;
        var settingsText = Secrets.Expand(File.ReadAllText(path), Path.GetFileName(path));   // ${NAME} / ${NAME:-fallback}: --set or environment variable
        var root = new ConfigurationBuilder().SetBasePath(baseDirectory).AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(settingsText))).Build();
        var config = new AppConfig(); root.Bind(config);
        config.DataEngineBackupFolder = ResolveCentralPath(baseDirectory, config.DataEngineBackupFolder, "backup");
        if (root["MaxParallelRows"] is null && int.TryParse(root["MaxConcurrentRows"], out var legacyMaxRows)) config.MaxParallelRows = Math.Clamp(legacyMaxRows, 1, 100);
        if (root["ParallelRowStartIntervalMs"] is null && int.TryParse(root["ThreadIntervalMs"], out var legacyStartInterval)) config.ParallelRowStartIntervalMs = Math.Max(0, legacyStartInterval);
        config.RowsExecutionMode = NormalizeRowsExecutionMode(root["RowsExecutionMode"]?.ToString() ?? root["ExecutionMode"]?.ToString() ?? config.RowsExecutionMode);
        // Migrate older central settings that used RunScenariosInParallel.
        if (root["RunEnvironmentsParallel"] is null && bool.TryParse(root["RunScenariosInParallel"], out var legacyParallel))
            config.RunEnvironmentsParallel = legacyParallel;
        if (string.IsNullOrWhiteSpace(instanceKey))
        {
            // without an instance the folders of the settings file are relative to that file, not to the folder the runner was started from
            string Own(string folder) => string.IsNullOrWhiteSpace(folder) || Path.IsPathRooted(folder) ? folder : Path.GetFullPath(folder, baseDirectory);
            config.TemplatesFolder = Own(config.TemplatesFolder); config.HistoryFolder = Own(config.HistoryFolder); config.LogsFolder = Own(config.LogsFolder); config.ResultsFolder = Own(config.ResultsFolder);
            return config;
        }
        // a name from before the folders lost their DataEngine_ still finds its suite
        if (!config.Instances.ContainsKey(instanceKey) && config.Instances.ContainsKey(LoadTestingTool.Editing.SuiteNames.WithoutPrefix(instanceKey))) instanceKey = LoadTestingTool.Editing.SuiteNames.WithoutPrefix(instanceKey);
        if (!config.Instances.TryGetValue(instanceKey, out var instance)) throw new InvalidDataException($"Suite '{instanceKey}' was not found in central settings '{path}'.");
        var instancesRoot = ResolveCentralPath(baseDirectory, string.IsNullOrWhiteSpace(root["InstancesRoot"]) ? LoadTestingTool.Editing.SuiteNames.DefaultRoot(baseDirectory) : config.InstancesRoot, LoadTestingTool.Editing.SuiteNames.Root);
        var derivedFolder = Path.GetFullPath(instanceKey, instancesRoot);
        var legacyFolder = string.IsNullOrWhiteSpace(instance.Folder) ? string.Empty : ResolveCentralPath(baseDirectory, instance.Folder, instanceKey);
        var instanceFolder = Directory.Exists(derivedFolder) || string.IsNullOrWhiteSpace(legacyFolder) ? derivedFolder : legacyFolder;
        config.InstanceId = instanceKey;
        config.SettingsPath = path;
        config.InstanceFolder = instanceFolder;
        if (instance.Agents is not null) config.Agents = instance.Agents;
        config.Auth = AuthSettings.Merge(config.Auth, instance.Auth);
        config.WorkspaceRoot = ResolveCentralPath(instanceFolder, instance.WorkspaceRoot, instanceFolder);
        var globalWorkbook = string.IsNullOrWhiteSpace(config.WorkbookName) ? Path.GetFileName(config.ExcelFilePath) : config.WorkbookName;
        var preferredWorkbook = ResolveCentralPath(instanceFolder, globalWorkbook, config.ExcelFilePath);
        var legacyWorkbook = string.IsNullOrWhiteSpace(instance.Workbook) ? string.Empty : ResolveCentralPath(instanceFolder, instance.Workbook, globalWorkbook);
        config.ExcelFilePath = File.Exists(preferredWorkbook) ? preferredWorkbook
            : File.Exists(legacyWorkbook) ? legacyWorkbook
            : LoadTestingTool.Editing.SuiteNames.FindWorkbook(instanceFolder, globalWorkbook) ?? preferredWorkbook;
        config.TemplatesFolder = ResolveCentralPath(instanceFolder, instance.TemplatesFolder, config.TemplatesFolder);
        config.LogsFolder = ResolveCentralPath(instanceFolder, instance.LogsFolder, config.LogsFolder);
        config.HistoryFolder = ResolveCentralPath(instanceFolder, instance.HistoryFolder, config.HistoryFolder);
        config.ResultsFolder = ResolveCentralPath(instanceFolder, instance.ResultsFolder, config.ResultsFolder);
        if (instance.GenerateResults.HasValue) config.GenerateResults = instance.GenerateResults.Value;
        if (instance.GenerateAggregateHistory.HasValue) config.GenerateAggregateHistory = instance.GenerateAggregateHistory.Value;
        if (instance.GenerateRowHistory.HasValue) config.GenerateRowHistory = instance.GenerateRowHistory.Value;
        if (instance.HistoryStorage.HasValue) config.HistoryStorage = instance.HistoryStorage.Value;
        if (instance.HistoryRetentionDays.HasValue) config.HistoryRetentionDays = instance.HistoryRetentionDays.Value;
        if (instance.HistoryRetentionRuns.HasValue) config.HistoryRetentionRuns = instance.HistoryRetentionRuns.Value;
        if (instance.HistoryRetentionMaxMb.HasValue) config.HistoryRetentionMaxMb = instance.HistoryRetentionMaxMb.Value;
        if (instance.HistoryLogsInDatabase.HasValue) config.HistoryLogsInDatabase = instance.HistoryLogsInDatabase.Value;
        if (instance.HistoryDeleteLogFiles.HasValue) config.HistoryDeleteLogFiles = instance.HistoryDeleteLogFiles.Value;
        if (!string.IsNullOrWhiteSpace(instance.TestcaseSelection)) config.TestcaseSelection = instance.TestcaseSelection;
        if (!string.IsNullOrWhiteSpace(instance.StepSelection)) config.StepSelection = instance.StepSelection;
        if (!string.IsNullOrWhiteSpace(instance.EnvironmentSelection)) config.EnvironmentSelection = instance.EnvironmentSelection;
        if (!string.IsNullOrWhiteSpace(instance.DataIdSelection)) config.DataIdSelection = instance.DataIdSelection;
        if (!string.IsNullOrWhiteSpace(instance.RunId)) config.RunId = instance.RunId;
        config.RowsExecutionMode = NormalizeRowsExecutionMode(instance.RowsExecutionMode ?? instance.ExecutionMode ?? config.RowsExecutionMode);
        if (instance.Threads.HasValue) config.Threads = instance.Threads.Value;
        if (instance.Iterations.HasValue) config.Iterations = instance.Iterations.Value;
        if (instance.ParallelRowStartIntervalMs.HasValue || instance.ThreadIntervalMs.HasValue) config.ParallelRowStartIntervalMs = Math.Max(0, instance.ParallelRowStartIntervalMs ?? instance.ThreadIntervalMs ?? 0);
        if (instance.IterationIntervalMs.HasValue) config.IterationIntervalMs = instance.IterationIntervalMs.Value;
        if (instance.MaxParallelRows.HasValue || instance.MaxConcurrentRows.HasValue) config.MaxParallelRows = Math.Clamp(instance.MaxParallelRows ?? instance.MaxConcurrentRows ?? 100, 1, 100);
        if (instance.SpoolResultsToDisk.HasValue) config.SpoolResultsToDisk = instance.SpoolResultsToDisk.Value;
        if (instance.RampUpSeconds.HasValue) config.RampUpSeconds = Math.Max(0, instance.RampUpSeconds.Value);
        if (instance.PacingSeconds.HasValue) config.PacingSeconds = Math.Max(0, instance.PacingSeconds.Value);
        if (instance.RunForMinutes.HasValue) config.RunForMinutes = Math.Max(0, instance.RunForMinutes.Value);
        if (instance.TargetRequestsPerSecond.HasValue) config.TargetRequestsPerSecond = Math.Max(0, instance.TargetRequestsPerSecond.Value);
        if (instance.InternalLoggingEnabled.HasValue) config.InternalLoggingEnabled = instance.InternalLoggingEnabled.Value;
        if (instance.SaveRequestBodyToHistory.HasValue) config.SaveRequestBodyToHistory = instance.SaveRequestBodyToHistory.Value;
        if (instance.SaveResponseBodyToHistory.HasValue) config.SaveResponseBodyToHistory = instance.SaveResponseBodyToHistory.Value;
        if (instance.MaskSensitiveData.HasValue) config.MaskSensitiveData = instance.MaskSensitiveData.Value;
        if (!string.IsNullOrWhiteSpace(instance.HistoryDetail)) config.HistoryDetail = instance.HistoryDetail;
        if (instance.HistorySampleEvery.HasValue) config.HistorySampleEvery = Math.Max(1, instance.HistorySampleEvery.Value);
        if (instance.InternalLogErrorsOnly.HasValue) config.InternalLogErrorsOnly = instance.InternalLogErrorsOnly.Value;
        if (instance.HistorySheets is not null) config.HistorySheets = instance.HistorySheets;
        return config;
    }
    private static string NormalizeRowsExecutionMode(string? value)
        => value?.Equals("sequential", StringComparison.OrdinalIgnoreCase) == true || value?.Equals("loop", StringComparison.OrdinalIgnoreCase) == true
            ? "sequential"
            : "parallel";

    private static string ResolveCentralPath(string baseDirectory, string? value, string fallback)
    {
        var selected = string.IsNullOrWhiteSpace(value) ? fallback : value;
        return Path.GetFullPath(selected, baseDirectory);
    }
    private static async Task<int> RunAllInstancesAsync(string? settingsPath)
    {
        var path = Path.GetFullPath(settingsPath ?? "appsettings.json", Directory.GetCurrentDirectory());
        var config = LoadConfig(path);
        var enabledInstances = config.Instances.Where(pair => pair.Value.Enabled).ToList();
        if (enabledInstances.Count == 0) throw new InvalidDataException($"No enabled suites are registered in '{path}'.");
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Could not locate the runner executable.");
        var processes = new List<Process>();
        foreach (var pair in enabledInstances)
        {
            var start = new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(path)!, UseShellExecute = false };
            if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
            start.ArgumentList.Add("--config"); start.ArgumentList.Add(path);
            start.ArgumentList.Add("--instance"); start.ArgumentList.Add(pair.Key);
            var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start suite '{pair.Key}'.");
            processes.Add(process);
            Console.WriteLine($"[Started] {pair.Key}; process={process.Id}");
        }
        await Task.WhenAll(processes.Select(async process => { await process.WaitForExitAsync(); process.Dispose(); }));
        return 0;
    }
    /// <summary>The step names in --rerun-steps, a JSON object like {"1":["CreateCustomer"]}; empty when absent or not valid.</summary>
    private static HashSet<string> ParseRerunSteps(string? json)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json)) return names;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            foreach (var property in document.RootElement.EnumerateObject())
                foreach (var name in property.Value.EnumerateArray()) if (name.GetString() is { Length: > 0 } step) names.Add(step);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException) { /* ignored: no step reuses */ }
        return names;
    }

    /// <summary>The run's own choices that the agents' runners need as well (testcases, environments, rows, steps, rerun, --set …); paths, ids and the agents' own options stay here.</summary>
    internal static string[] PassThroughForAgents(string[] args)
    {
        var drop = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--config", "--settings", "--suite", "--instance", "--excel", "--workbook", "--results", "--logs", "--history", "--templates", "--run-id", "--ui-launch-id", "--ui-launch-at", "--instance-id", "--junit", "--summary", "--text", "--notify-url", "--notify-on", "--notify-format", "--share-part", "--share-by", "--compare-with", "--max-parallel-rows" };
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--rerun" };
        var kept = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var hasValue = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal);
            if (drop.Contains(args[i])) { if (hasValue) i++; continue; }
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) continue;
            kept.Add(args[i]);
            if (hasValue && !flags.Contains(args[i])) kept.Add(args[++i]);
        }
        return [.. kept];
    }

    private static string? GetCommandLineValue(string[] args, params string[] names)
    {
        for (var i = 0; i < args.Length; i++)
            if (names.Any(name => args[i].Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException($"Missing value for {args[i]}.");
                return args[i + 1];
            }
        return null;
    }
}
