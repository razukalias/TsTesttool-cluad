using System.Text.Json;
using System.Text.Json.Nodes;

namespace LoadTestingTool.UI;

// Lets the data editor choose environments and the parallel flag in the same central settings file the dashboard and runner use.
public sealed partial class MainWindow
{
    // Hosts the dashboard's detail tabs in the editor and keeps them on the instance selected there.
    private sealed class EditorRunDetails(MainWindow window) : DataEditor.IRunDetails
    {
        public Avalonia.Controls.TabControl TakeTabs()
        {
            if (window._detailTabs.Parent is Avalonia.Controls.Panel panel) panel.Children.Remove(window._detailTabs);
            else if (window._detailTabs.Parent is Avalonia.Controls.ContentControl holder) holder.Content = null;
            return window._detailTabs;
        }

        private readonly HashSet<string> _lastRunLoaded = new(StringComparer.OrdinalIgnoreCase);

        public DataEditor.RunStatusSnapshot GetStatus(string instanceName)
        {
            var item = window._instances.FirstOrDefault(x => x.Name == instanceName);
            if (item is null) return DataEditor.RunStatusSnapshot.Empty;
            if (_lastRunLoaded.Add(instanceName)) window.LoadLastRun(item);
            var running = false;
            try { running = item.Process is { HasExited: false }; } catch (InvalidOperationException) { }
            var outcomes = OutcomesOf(item.Requests.ToList());
            // Issues the runner raised for a step that has no failed request of its own (for example a validation problem before anything was sent).
            foreach (var issue in item.Issues.ToList().Where(i => i.Severity.Equals("Error", StringComparison.OrdinalIgnoreCase)))
            {
                if (issue.StepName.Length > 0 && outcomes.Any(o => o.State != DataEditor.RunState.Passed && o.Testcase.Equals(issue.Testcase, StringComparison.OrdinalIgnoreCase) && o.Step.Equals(issue.StepName, StringComparison.OrdinalIgnoreCase) && o.DataId.Equals(issue.DataId, StringComparison.OrdinalIgnoreCase))) continue;
                outcomes.Add(new DataEditor.StepOutcome(issue.Testcase, issue.StepName, issue.DataId, issue.Environment, DataEditor.RunClassifier.FromCategory(issue.Category, issue.Message), issue.Message));
            }
            // A rerun of some rows or one environment holds only what it ran: what it did not run keeps its result from the earlier runs, like in the table.
            outcomes.AddRange(window.OutcomesOfEarlierRuns(item, outcomes));
            return new DataEditor.RunStatusSnapshot(running, outcomes);
        }

        public void Focus(string instanceName, DataEditor.RunFocus focus)
        {
            Select(instanceName, focus.Testcase.Length == 0 ? null : new DataEditor.RunScope(focus.Testcase, focus.TestcaseIndex, focus.Step));
            if (focus.State == DataEditor.RunState.AssertionFailed) { window._failedOnly.IsChecked = true; window.RefreshAssertionList(); }
        }

        public void OpenStorageCleanup() => window.ShowStorageCleanup();

        public void OpenReport() => window.ShowReport();

        public void OpenMockServer() => window.ShowMockServer();

        public void OpenRerunCenter() => window.OpenRerunCenter();

        public Task<string?> StartMockServerAsync(string instanceFolder) => InstanceMockServers.StartAsync(Path.GetFullPath(window._config.RunnerDll), instanceFolder);

        public void OpenHistoryLogs(string instanceName) => window.ShowHistoryLogs(instanceName);

        public void Stop(string instanceName)
        {
            if (window._instances.FirstOrDefault(x => x.Name == instanceName) is { } item && item.Process is { HasExited: false }) window.StopOne(item, false);
        }

        public void Show(string instanceName) => Select(instanceName, null);

        public void Select(string instanceName, DataEditor.RunScope? scope)
        {
            window._scope = scope;
            window._scopeInstance = instanceName;
            var item = window._instances.FirstOrDefault(x => x.Name == instanceName);
            if (item is null) return;
            window.LoadLastRun(item);
            window._selectedInstance = item;
            // The poll re-reads the list's selection every 500 ms; without this the hidden dashboard list overrides the editor's choice and the Overview never follows the run.
            if (!ReferenceEquals(window._instanceList.SelectedItem, item)) window._instanceList.SelectedItem = item;
            window.ShowDetails(item);
        }
    }

    // With no run in this session, replays the newest saved run so the views show its last results.
    /// <summary>For tests: the status the tree reads for an instance that is registered here.</summary>
    internal DataEditor.RunStatusSnapshot StatusForTests(InstanceInfo item)
    {
        if (!_instances.Contains(item)) _instances.Add(item);
        return new EditorRunDetails(this).GetStatus(item.Name);
    }

    private static List<DataEditor.StepOutcome> OutcomesOf(IEnumerable<DashboardRequest> requests)
    {
        var outcomes = new List<DataEditor.StepOutcome>();
        foreach (var request in requests)
        {
            if (DataEditor.RunClassifier.Classify(request.Result, request.FailureCategory, request.Error) is not { } state) continue;
            outcomes.Add(new DataEditor.StepOutcome(request.Testcase, request.StepName, request.DataId, request.Environment, state, request.Error ?? string.Empty, DataEditor.StepOutcome.NoteOf(request.StepType, request.ControlOutput, request.ControlIndex)));
        }
        return outcomes;
    }

    /// <summary>A data row in one environment of one testcase: the unit a rerun replaces.</summary>
    private static (string Testcase, string DataId, string Environment) RowKey(DataEditor.StepOutcome o)
        => (o.Testcase.ToUpperInvariant(), o.DataId.Trim().ToUpperInvariant(), string.IsNullOrWhiteSpace(o.Environment) || o.Environment.Equals("default", StringComparison.OrdinalIgnoreCase) ? string.Empty : o.Environment.ToUpperInvariant());

    private sealed class EarlierOutcomes { public string Key = string.Empty; public List<DataEditor.StepOutcome> Outcomes = []; public IReadOnlyList<SavedRun> Runs = []; public DateTime RunsScanned; }
    private readonly Dictionary<string, EarlierOutcomes> _earlierOutcomes = new(StringComparer.OrdinalIgnoreCase);
    private const int MaxEarlierRunsForStatus = 20;

    /// <summary>
    /// The step results of rows and environments that the shown run did not run, taken from the runs before it (newest first, the newest result of a row wins),
    /// until a run that covered everything the newer ones had. The same rule as the table's, so the tree and the table agree after a partial rerun.
    /// </summary>
    private List<DataEditor.StepOutcome> OutcomesOfEarlierRuns(InstanceInfo item, IReadOnlyList<DataEditor.StepOutcome> shown)
    {
        if (string.IsNullOrWhiteSpace(item.CurrentRunId) || shown.Count == 0) return [];
        var key = $"{item.CurrentRunId}|{shown.Count}";
        if (!_earlierOutcomes.TryGetValue(item.Name, out var cache)) _earlierOutcomes[item.Name] = cache = new EarlierOutcomes();
        if (cache.Key == key) return cache.Outcomes;
        if (DateTime.UtcNow - cache.RunsScanned > TimeSpan.FromSeconds(10) || cache.Runs.Count == 0) { cache.Runs = SavedRuns(item); cache.RunsScanned = DateTime.UtcNow; }
        var found = new List<DataEditor.StepOutcome>();
        var at = cache.Runs.ToList().FindIndex(r => r.RunId.Equals(item.CurrentRunId, StringComparison.OrdinalIgnoreCase));
        if (at >= 0)
        {
            var covered = shown.Select(RowKey).ToHashSet();
            // runs hidden by New run do not fill up the ones after it
            var hidden = DataEditor.NewRunStart.HiddenRuns(item.ResultsFolder);
            if (hidden.Contains(item.CurrentRunId)) hidden = new HashSet<string>();
            foreach (var run in cache.Runs.Skip(at + 1).Where(r => !hidden.Contains(r.RunId)).Take(MaxEarlierRunsForStatus))
            {
                if (LoadOtherRun(item, run) is not { } other) continue;
                var before = OutcomesOf(other.Requests);
                var keys = before.Select(RowKey).ToHashSet();
                found.AddRange(before.Where(o => !covered.Contains(RowKey(o))));
                var complete = covered.All(keys.Contains);   // this run had every row the newer ones had: nothing older is needed
                covered.UnionWith(keys);
                if (complete) break;
            }
        }
        cache.Key = key; cache.Outcomes = found;
        return found;
    }

    private void LoadLastRun(InstanceInfo item)
    {
        if (item.Process is { HasExited: false } || !string.IsNullOrWhiteSpace(item.CurrentRunFolder) || item.Requests.Count > 0 || item.EventLinePositions.Count > 0) return;
        try
        {
            var hidden = DataEditor.NewRunStart.HiddenRuns(item.ResultsFolder);
            var newest = new[] { item.ResultsFolder, item.LogsFolder }
                .Where(Directory.Exists)
                .SelectMany(folder => Directory.GetFiles(folder, "events_*.ndjson", SearchOption.AllDirectories))
                .Select(file => new FileInfo(file))
                .Where(file => !hidden.Contains(DataEditor.RunResultsReader.RunIdOf(file.Name)))
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .FirstOrDefault();
            if (newest is null) { if (hidden.Count > 0) item.CurrentRunId = string.Empty; return; }   // started empty: the settings still name the last run
            var name = Path.GetFileNameWithoutExtension(newest.Name)["events_".Length..];
            item.CurrentRunId = name.Length >= 25 ? name[..25] : name;
            item.CurrentRunFolder = newest.DirectoryName ?? string.Empty;
            UiLog($"Loading the last saved run for the editor. suite={item.Name}; runId={item.CurrentRunId}; folder={item.CurrentRunFolder}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { UiLog($"Could not find the last run of {item.Name}: {ex.Message}"); }
    }

    private sealed class EditorEnvironmentSettings(MainWindow window) : DataEditor.IEnvironmentSettings
    {
        public IReadOnlyList<string> Environments
            => window._config.Environments.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        public bool RunParallel => window._config.RunEnvironmentsParallel;

        public string InstancesRoot => Path.GetFullPath(window._config.InstancesRoot);
        public string WorkbookName => window._config.WorkbookName;
        public string? SettingsFile => string.IsNullOrWhiteSpace(window._config.SettingsFile) ? null : Path.GetFullPath(window._config.SettingsFile);

        public string? RegisterInstance(string name, string? copyFrom)
        {
            try
            {
                window.RegisterCentralInstance(Path.Combine(InstancesRoot, name));
                if (copyFrom is not null)
                {
                    var root = ReadRoot();
                    var instances = root["Instances"] as JsonObject ?? new JsonObject();
                    if (instances[copyFrom] is JsonObject source)
                    {
                        var copy = JsonNode.Parse(source.ToJsonString()) as JsonObject ?? new JsonObject();
                        copy["Enabled"] = true;
                        instances[name] = copy;
                        root["Instances"] = instances;
                        Write(root);
                    }
                }
                window.RefreshInstances();
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                return ex.Message;
            }
        }

        public string? RenameInstance(string oldName, string newName)
        {
            try
            {
                var root = ReadRoot();
                var instances = root["Instances"] as JsonObject ?? new JsonObject();
                var existing = instances[oldName];
                instances.Remove(oldName);
                instances[newName] = existing is null ? new JsonObject { ["Enabled"] = true } : JsonNode.Parse(existing.ToJsonString());
                root["Instances"] = instances;
                Write(root);
                if (window._config.Instances.Remove(oldName, out var definition)) window._config.Instances[newName] = definition;
                window.RefreshInstances();
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return ex.Message; }
        }

        public string? BackupFolder => string.IsNullOrWhiteSpace(window._config.DataEngineBackupFolder) ? null : Path.GetFullPath(window._config.DataEngineBackupFolder);

        public IReadOnlyList<(string Name, string Path)> ReloadSuites()
        {
            var fresh = LoadConfig(window._config.SettingsFile);
            window._config.InstancesRoot = fresh.InstancesRoot;
            window._config.WorkbookName = fresh.WorkbookName;
            window._config.Instances = fresh.Instances;
            window.RefreshInstances();
            return window._instances.Select(i => (i.Name, i.WorkbookPath)).ToList();
        }

        public string? UnregisterInstance(string name)
        {
            try
            {
                var root = ReadRoot();
                if (root["Instances"] is JsonObject instances && instances.Remove(name)) { root["Instances"] = instances; Write(root); }
                window._config.Instances.Remove(name);
                window.RefreshInstances();
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return ex.Message; }
        }

        public IReadOnlyList<string> GetSelection(string instanceName)
        {
            var saved = window._instances.FirstOrDefault(x => x.Name == instanceName)?.EnvironmentSelection ?? string.Empty;
            // An instance with no selection of its own runs in the central default (the runner does the same), so the editor must show that, not "all".
            if (string.IsNullOrWhiteSpace(saved)) saved = window._config.EnvironmentSelection ?? string.Empty;
            return saved.Split([',', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        }

        public string? SaveSelections(IReadOnlyDictionary<string, IReadOnlyList<string>> selections)
        {
            try
            {
                var root = ReadRoot();
                var instances = root["Instances"] as JsonObject ?? new JsonObject();
                foreach (var (name, environments) in selections)
                {
                    var instance = instances[name] as JsonObject ?? new JsonObject();
                    instance["EnvironmentSelection"] = string.Join(',', environments);
                    instances[name] = instance;
                }
                root["Instances"] = instances;
                Write(root);
                foreach (var (name, environments) in selections)
                {
                    if (window._config.Instances.TryGetValue(name, out var central)) central.EnvironmentSelection = string.Join(',', environments);
                    if (window._instances.FirstOrDefault(x => x.Name == name) is not { } item) continue;
                    item.EnvironmentSelection = string.Join(',', environments);
                    item.EnvironmentSelectionJson = JsonSerializer.Serialize(environments);
                }
                window.UiLog($"Environments saved from the data editor. {string.Join("; ", selections.Select(p => $"{p.Key}={string.Join(',', p.Value)}"))}");
                return null;
            }
            catch (Exception ex)
            {
                window.UiLog($"Could not save environment selection: {ex}");
                return $"Could not save the environments to {Path.GetFileName(window._config.SettingsFile)}: {ex.Message}";
            }
        }

        public (string Testcases, string Steps) GetRunSelection(string instanceName)
        {
            var item = window._instances.FirstOrDefault(x => x.Name == instanceName);
            return (item?.TestcaseSelection ?? string.Empty, item?.StepSelectionJson ?? string.Empty);
        }

        public string? SaveRunSelection(string instanceName, string testcases, string stepsJson)
        {
            try
            {
                var root = ReadRoot();
                var instances = root["Instances"] as JsonObject ?? new JsonObject();
                var instance = instances[instanceName] as JsonObject ?? new JsonObject();
                instance["TestcaseSelection"] = testcases;
                instance["StepSelection"] = stepsJson;
                instances[instanceName] = instance;
                root["Instances"] = instances;
                Write(root);
                if (window._config.Instances.TryGetValue(instanceName, out var central))
                {
                    central.TestcaseSelection = testcases;
                    central.StepSelection = stepsJson;
                }
                if (window._instances.FirstOrDefault(x => x.Name == instanceName) is { } item)
                {
                    item.TestcaseSelection = testcases;
                    item.StepSelectionJson = stepsJson;
                    item.HasAppliedSelection = true;
                }
                window.UiLog($"Run selection saved from the data editor. suite={instanceName}; testcases={testcases}; steps={stepsJson}");
                return null;
            }
            catch (Exception ex)
            {
                window.UiLog($"Could not save the run selection: {ex}");
                return $"Could not save the selection to {Path.GetFileName(window._config.SettingsFile)}: {ex.Message}";
            }
        }

        public string? SaveEnvironmentList(IReadOnlyList<string> environments)
        {
            try
            {
                var root = ReadRoot();
                root["Environments"] = new JsonArray(environments.Select(e => (JsonNode?)JsonValue.Create(e)).ToArray());
                var kept = new Dictionary<string, List<string>>();
                if (root["Instances"] is JsonObject instances)
                    foreach (var (name, node) in instances.ToList())
                    {
                        if (node is not JsonObject instance || instance["EnvironmentSelection"]?.GetValue<string>() is not { Length: > 0 } selection) continue;
                        // Names that no longer exist cannot stay selected; "Default" (steps with no environment) always can.
                        var remaining = selection.Split([',', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                            .Where(x => x.Equals("Default", StringComparison.OrdinalIgnoreCase) || environments.Contains(x, StringComparer.OrdinalIgnoreCase)).ToList();
                        instance["EnvironmentSelection"] = string.Join(',', remaining);
                        if (instance["EnvironmentSelectionJson"] is not null) instance["EnvironmentSelectionJson"] = remaining.Count == 0 ? "" : JsonSerializer.Serialize(remaining);
                        kept[name] = remaining;
                    }
                Write(root);
                window._config.Environments = environments.ToList();
                foreach (var (name, remaining) in kept)
                {
                    if (window._config.Instances.TryGetValue(name, out var central)) central.EnvironmentSelection = string.Join(',', remaining);
                    if (window._instances.FirstOrDefault(x => x.Name == name) is not { } item) continue;
                    item.EnvironmentSelection = string.Join(',', remaining);
                    item.EnvironmentSelectionJson = remaining.Count == 0 ? "" : JsonSerializer.Serialize(remaining);
                }
                window.UiLog($"Environment list saved from the data editor: {string.Join(", ", environments)}");
                return null;
            }
            catch (Exception ex)
            {
                window.UiLog($"Could not save the environment list: {ex}");
                return $"Could not save the environments to {Path.GetFileName(window._config.SettingsFile)}: {ex.Message}";
            }
        }

        public string? SaveRunParallel(bool value)
        {
            try
            {
                var root = ReadRoot();
                root["RunEnvironmentsParallel"] = value;
                // The runner and dashboard keep one central flag; an older per-instance value would hide it.
                if (root["Instances"] is JsonObject instances)
                    foreach (var pair in instances)
                        if (pair.Value is JsonObject configured) configured.Remove("RunEnvironmentsParallel");
                Write(root);
                window._config.RunEnvironmentsParallel = value;
                foreach (var item in window._instances) item.RunEnvironmentsParallel = value;
                window.UiLog($"Run environments in parallel set to {value} from the data editor.");
                return null;
            }
            catch (Exception ex)
            {
                window.UiLog($"Could not save the parallel setting: {ex}");
                return $"Could not save the parallel setting to {Path.GetFileName(window._config.SettingsFile)}: {ex.Message}";
            }
        }

        public DataEditor.ExecutionValues GetExecution(string? instance)
        {
            var config = window._config;
            if (instance is null)
                return new DataEditor.ExecutionValues(NormalizeRowsExecutionMode(config.RowsExecutionMode), Math.Clamp(config.MaxParallelRows, 1, 100), Math.Max(1, config.Iterations),
                    Math.Max(0, config.ParallelRowStartIntervalMs), Math.Max(0, config.IterationIntervalMs));
            try
            {
                if (ReadRoot()["Instances"] is not JsonObject instances || instances[instance] is not JsonObject own) return DataEditor.ExecutionValues.None;
                int? Number(params string[] names)
                {
                    foreach (var name in names)
                        if (own[name] is { } node && int.TryParse(node.ToString(), out var value)) return value;
                    return null;
                }
                var mode = own["RowsExecutionMode"]?.ToString() ?? own["ExecutionMode"]?.ToString();
                return new DataEditor.ExecutionValues(string.IsNullOrWhiteSpace(mode) ? null : NormalizeRowsExecutionMode(mode), Number("MaxParallelRows", "MaxConcurrentRows"), Number("Iterations"),
                    Number("ParallelRowStartIntervalMs", "ThreadIntervalMs"), Number("IterationIntervalMs"));
            }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { return DataEditor.ExecutionValues.None; }
        }

        public LoadTestingTool.Execution.AuthSettings GetAuth(string? instance)
        {
            try
            {
                var root = ReadRoot();
                var node = instance is null ? root["Auth"] : (root["Instances"] as JsonObject)?[instance] is JsonObject own ? own["Auth"] : null;
                return LoadTestingTool.Execution.AuthJson.Read(node);
            }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { return new LoadTestingTool.Execution.AuthSettings(); }
        }

        public string? SaveAuth(string? instance, LoadTestingTool.Execution.AuthSettings settings)
        {
            try
            {
                var root = ReadRoot();
                var written = LoadTestingTool.Execution.AuthJson.Write(settings);
                if (instance is null) { if (written is null) root.Remove("Auth"); else root["Auth"] = written; }
                else
                {
                    var instances = root["Instances"] as JsonObject ?? new JsonObject();
                    var own = instances[instance] as JsonObject ?? new JsonObject();
                    if (written is null) own.Remove("Auth"); else own["Auth"] = written;
                    instances[instance] = own;
                    root["Instances"] = instances;
                }
                Write(root);
                window.UiLog($"Authentication profiles saved from the data editor. scope={instance ?? "global"}; profiles={settings.Profiles.Count}; default={settings.Default}");
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                window.UiLog($"Could not save the authentication profiles: {ex}");
                return $"Could not save the authentication profiles to {Path.GetFileName(window._config.SettingsFile)}: {ex.Message}";
            }
        }

        public LoadTestingTool.Domain.AgentRunSettings? GetAgents(string? instance)
        {
            try
            {
                var root = ReadRoot();
                var node = instance is null ? root["Agents"] : (root["Instances"] as JsonObject)?[instance] is JsonObject own ? own["Agents"] : null;
                if (node is null) return instance is null ? new LoadTestingTool.Domain.AgentRunSettings() : null;
                return node.Deserialize<LoadTestingTool.Domain.AgentRunSettings>(new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
            }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { return instance is null ? new LoadTestingTool.Domain.AgentRunSettings() : null; }
        }

        public string? SaveAgents(string? instance, LoadTestingTool.Domain.AgentRunSettings? settings)
        {
            try
            {
                var root = ReadRoot();
                var node = settings is null ? null : System.Text.Json.JsonSerializer.SerializeToNode(settings);
                if (node is JsonObject o) o.Remove("UsesAgents");
                if (instance is null) root["Agents"] = node ?? JsonSerializer.SerializeToNode(new LoadTestingTool.Domain.AgentRunSettings());
                else
                {
                    var instances = root["Instances"] as JsonObject ?? new JsonObject();
                    var own = instances[instance] as JsonObject ?? new JsonObject();
                    if (node is null) own.Remove("Agents"); else own["Agents"] = node;
                    instances[instance] = own; root["Instances"] = instances;
                }
                Write(root);
                window.UiLog($"Agent settings saved. scope={instance ?? "global"}; runOn={settings?.RunOn ?? "(global)"}");
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                return $"Could not save the agent settings to {Path.GetFileName(window._config.SettingsFile)}: {ex.Message}";
            }
        }

        public DataEditor.LoadProfileSettings? GetLoadProfile(string? instance)
        {
            try
            {
                var root = ReadRoot();
                var node = instance is null ? root : (root["Instances"] as JsonObject)?[instance] as JsonObject;
                if (node is null || (instance is not null && !DataEditor.LoadProfileSettings.Keys.Any(k => node[k] is not null))) return instance is null ? new() : null;
                double Number(string key) => node[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d : 0;
                return new DataEditor.LoadProfileSettings { RampUpSeconds = (int)Number("RampUpSeconds"), PacingSeconds = (int)Number("PacingSeconds"), RunForMinutes = (int)Number("RunForMinutes"), TargetRequestsPerSecond = Number("TargetRequestsPerSecond") };
            }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { return instance is null ? new() : null; }
        }

        public string? SaveLoadProfile(string? instance, DataEditor.LoadProfileSettings? settings)
        {
            try
            {
                var root = ReadRoot();
                JsonObject target;
                if (instance is null) target = root;
                else
                {
                    var instances = root["Instances"] as JsonObject ?? new JsonObject();
                    target = instances[instance] as JsonObject ?? new JsonObject();
                    instances[instance] = target; root["Instances"] = instances;
                }
                foreach (var key in DataEditor.LoadProfileSettings.Keys) target.Remove(key);
                if (settings is not null)
                {
                    target["RampUpSeconds"] = settings.RampUpSeconds; target["PacingSeconds"] = settings.PacingSeconds;
                    target["RunForMinutes"] = settings.RunForMinutes; target["TargetRequestsPerSecond"] = settings.TargetRequestsPerSecond;
                }
                Write(root);
                window.UiLog($"Load profile saved. scope={instance ?? "global"}");
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                return $"Could not save the load profile to {Path.GetFileName(window._config.SettingsFile)}: {ex.Message}";
            }
        }

        public string AgentShare
        {
            get { try { return ReadRoot()["AgentShare"]?.ToString() ?? string.Empty; } catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { return string.Empty; } }
        }

        public string? SaveAgentShare(string path)
        {
            try { var root = ReadRoot(); root["AgentShare"] = path.Trim(); Write(root); window.UiLog($"Agent shared folder set to {path}"); return null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return $"Could not save the shared folder: {ex.Message}"; }
        }

        public string? SaveExecution(string? instance, string key, string? value)
        {
            if (value is not null)
            {
                var invalid = DataEditor.ExecutionKeys.Validate(key, value, out var normalized);
                if (invalid is not null) return invalid;
                value = normalized;
            }
            else if (instance is null) return "A global value cannot be empty.";
            try
            {
                var root = ReadRoot();
                var instances = root["Instances"] as JsonObject ?? new JsonObject();
                // Older files used these names for the same settings; remove them so the saved value is the one that is read.
                string[] aliases = key switch
                {
                    DataEditor.ExecutionKeys.MaxRows => ["MaxConcurrentRows"],
                    DataEditor.ExecutionKeys.StartInterval => ["ThreadIntervalMs"],
                    DataEditor.ExecutionKeys.Mode => ["ExecutionMode"],
                    _ => []
                };
                JsonNode? Typed() => key == DataEditor.ExecutionKeys.Mode ? JsonValue.Create(value) : JsonValue.Create(int.Parse(value!));
                if (instance is null)
                {
                    root[key] = Typed();
                    foreach (var pair in instances)
                        if (pair.Value is JsonObject configured)
                        {
                            configured.Remove(key);
                            foreach (var alias in aliases) configured.Remove(alias);
                        }
                }
                else
                {
                    var own = instances[instance] as JsonObject ?? new JsonObject();
                    foreach (var alias in aliases) own.Remove(alias);
                    if (value is null) own.Remove(key); else own[key] = Typed();
                    instances[instance] = own;
                    root["Instances"] = instances;
                }
                Write(root);
                ApplyExecution(instance, key, value);
                window.UiLog($"Row execution setting saved from the data editor. scope={instance ?? "global"}; {key}={value ?? "(inherit)"}");
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                window.UiLog($"Could not save the row execution setting: {ex}");
                return $"Could not save {key} to {Path.GetFileName(window._config.SettingsFile)}: {ex.Message}";
            }
        }

        // Keeps the dashboard's in-memory settings in step with the file, so runs started afterwards use the new values.
        private void ApplyExecution(string? instance, string key, string? value)
        {
            var config = window._config;
            if (instance is null)
            {
                switch (key)
                {
                    case DataEditor.ExecutionKeys.Mode: config.RowsExecutionMode = value!; break;
                    case DataEditor.ExecutionKeys.MaxRows: config.MaxParallelRows = int.Parse(value!); break;
                    case DataEditor.ExecutionKeys.Iterations: config.Iterations = int.Parse(value!); break;
                    case DataEditor.ExecutionKeys.StartInterval: config.ParallelRowStartIntervalMs = int.Parse(value!); break;
                    case DataEditor.ExecutionKeys.IterationInterval: config.IterationIntervalMs = int.Parse(value!); break;
                }
                foreach (var central in config.Instances.Values) ClearOverride(central, key);
            }
            else if (config.Instances.TryGetValue(instance, out var central))
            {
                if (value is null) ClearOverride(central, key); else SetOverride(central, key, value);
            }
            foreach (var item in window._instances.Where(i => instance is null || i.Name == instance))
            {
                config.Instances.TryGetValue(item.Name, out var central);
                switch (key)
                {
                    case DataEditor.ExecutionKeys.Mode: item.RowsExecutionMode = NormalizeRowsExecutionMode(central?.RowsExecutionMode ?? central?.ExecutionMode ?? config.RowsExecutionMode); break;
                    case DataEditor.ExecutionKeys.MaxRows: item.MaxParallelRows = Math.Clamp(central?.MaxParallelRows ?? central?.MaxConcurrentRows ?? config.MaxParallelRows, 1, 100); break;
                    case DataEditor.ExecutionKeys.Iterations: item.Iterations = Math.Max(1, central?.Iterations ?? config.Iterations); break;
                    case DataEditor.ExecutionKeys.StartInterval: item.ParallelRowStartIntervalMs = Math.Max(0, central?.ParallelRowStartIntervalMs ?? central?.ThreadIntervalMs ?? config.ParallelRowStartIntervalMs); break;
                    case DataEditor.ExecutionKeys.IterationInterval: item.IterationIntervalMs = Math.Max(0, central?.IterationIntervalMs ?? config.IterationIntervalMs); break;
                }
            }
        }

        private static void ClearOverride(UiInstanceDefinition central, string key)
        {
            switch (key)
            {
                case DataEditor.ExecutionKeys.Mode: central.RowsExecutionMode = null; central.ExecutionMode = null; break;
                case DataEditor.ExecutionKeys.MaxRows: central.MaxParallelRows = null; central.MaxConcurrentRows = null; break;
                case DataEditor.ExecutionKeys.Iterations: central.Iterations = null; break;
                case DataEditor.ExecutionKeys.StartInterval: central.ParallelRowStartIntervalMs = null; central.ThreadIntervalMs = null; break;
                case DataEditor.ExecutionKeys.IterationInterval: central.IterationIntervalMs = null; break;
            }
        }

        private static void SetOverride(UiInstanceDefinition central, string key, string value)
        {
            switch (key)
            {
                case DataEditor.ExecutionKeys.Mode: central.RowsExecutionMode = value; central.ExecutionMode = null; break;
                case DataEditor.ExecutionKeys.MaxRows: central.MaxParallelRows = int.Parse(value); central.MaxConcurrentRows = null; break;
                case DataEditor.ExecutionKeys.Iterations: central.Iterations = int.Parse(value); break;
                case DataEditor.ExecutionKeys.StartInterval: central.ParallelRowStartIntervalMs = int.Parse(value); central.ThreadIntervalMs = null; break;
                case DataEditor.ExecutionKeys.IterationInterval: central.IterationIntervalMs = int.Parse(value); break;
            }
        }

        private JsonObject ReadRoot()
            => (File.Exists(window._config.SettingsFile) ? JsonNode.Parse(File.ReadAllText(window._config.SettingsFile)) as JsonObject : null) ?? new JsonObject();

        private void Write(JsonObject root)
            => File.WriteAllText(window._config.SettingsFile, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
    }
}
