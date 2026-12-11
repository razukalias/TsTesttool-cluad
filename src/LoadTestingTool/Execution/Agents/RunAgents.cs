using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LoadTestingTool.Domain;
using LoadTestingTool.Reporting;

namespace LoadTestingTool.Execution.Agents;

/// <summary>
/// The shared folder that agents and the app meet in:
/// <c>agents\&lt;name&gt;.json</c> (each agent says every few seconds that it is alive),
/// <c>runs\&lt;run&gt;\</c> with the copied workbook folder (<c>Instances\&lt;instance&gt;</c>), the settings, <c>jobs\part-N.json</c> (+ <c>.taken</c>, <c>.done</c>), <c>stop</c>,
/// and <c>results\&lt;agent&gt;\</c> where each agent writes its events, results and log.
/// </summary>
public sealed class AgentShare(string root)
{
    public string Root { get; } = root;
    public string AgentsFolder => Path.Combine(Root, "agents");
    public string RunsFolder => Path.Combine(Root, "runs");
    public string Run(string runId) => Path.Combine(RunsFolder, Safe(runId));
    public string Jobs(string runId) => Path.Combine(Run(runId), "jobs");
    public string Results(string runId, string agent) => Path.Combine(Run(runId), "results", Safe(agent));
    public string StopFile(string runId) => Path.Combine(Run(runId), "stop");
    public string AgentFile(string name) => Path.Combine(AgentsFolder, Safe(name) + ".json");
    public string AgentStopFile(string name) => Path.Combine(AgentsFolder, Safe(name) + ".stop");

    public static string Safe(string text) => string.Concat(text.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_'));

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>The version both sides must have: a job is only taken by an agent of the same version.</summary>
    public static string Version { get; } = typeof(AgentShare).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? typeof(AgentShare).Assembly.GetName().Version?.ToString() ?? "0";

    /// <summary>The agents that said they were alive within <paramref name="fresh"/>.</summary>
    public List<AgentStatus> Agents(TimeSpan? fresh = null, bool all = false)
    {
        var list = new List<AgentStatus>();
        if (!Directory.Exists(AgentsFolder)) return list;
        foreach (var file in Directory.GetFiles(AgentsFolder, "*.json"))
        {
            try
            {
                var status = JsonSerializer.Deserialize<AgentStatus>(ReadShared(file), Json);
                if (status is null) continue;
                status.Online = DateTimeOffset.UtcNow - status.LastSeen < (fresh ?? TimeSpan.FromSeconds(15));
                if (all || status.Online) list.Add(status);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        }
        return list.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Writes a file so that a reader never sees half of it (written next to it, then moved over it).</summary>
    public static void WriteWhole(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N")[..6] + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, true);
    }
}

/// <summary>What an agent says about itself in <c>agents\&lt;name&gt;.json</c>.</summary>
public sealed class AgentStatus
{
    public string Name { get; set; } = string.Empty;
    public string Machine { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public int MaxJobs { get; set; } = 1;
    public List<string> Running { get; set; } = [];
    public DateTimeOffset LastSeen { get; set; }
    public DateTimeOffset Started { get; set; }
    public string Os { get; set; } = string.Empty;
    [System.Text.Json.Serialization.JsonIgnore] public bool Online { get; set; }
}

/// <summary>One part of a run, for an agent to take.</summary>
public sealed class AgentJob
{
    public string RunId { get; set; } = string.Empty;
    public string Instance { get; set; } = string.Empty;
    public int Part { get; set; }
    public int Parts { get; set; }
    /// <summary>items, rows or iterations (see <see cref="RowShare"/>).</summary>
    public string By { get; set; } = "items";
    /// <summary>Only this agent may take it (by rows / by iterations); empty: whoever is free.</summary>
    public string For { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    /// <summary>Paths in the run folder: the workbook and the templates folder.</summary>
    public string Workbook { get; set; } = string.Empty;
    public string Templates { get; set; } = string.Empty;
    /// <summary>The selection of the run (--testcases, --environments, --dataids, --steps …), passed on as it is.</summary>
    public List<string> Arguments { get; set; } = [];
    public DateTimeOffset Created { get; set; }
}

/// <summary>Starts a runner for one job: this program again, with the job's part and the run folder's copy of the workbook.</summary>
public static class AgentRunnerProcess
{
    public static ProcessStartInfo For(AgentShare share, AgentJob job, string agent, string historyFolder)
    {
        var run = share.Run(job.RunId);
        var results = share.Results(job.RunId, agent);
        var exe = Environment.ProcessPath ?? "dotnet";
        var start = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = run };
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) { start.FileName = exe; start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "LoadTestingTool.dll")); }
        else start.FileName = File.Exists(Path.Combine(AppContext.BaseDirectory, "LoadTestingTool.exe")) ? Path.Combine(AppContext.BaseDirectory, "LoadTestingTool.exe") : exe;
        void Arg(string name, string value) { start.ArgumentList.Add(name); start.ArgumentList.Add(value); }
        Arg("--config", Path.Combine(run, "appsettings.json")); Arg("--instance", job.Instance);
        Arg("--workbook", Path.Combine(run, job.Workbook));
        if (job.Templates.Length > 0) Arg("--templates", Path.Combine(run, job.Templates));
        Arg("--results", Path.Combine(results, "Results")); Arg("--logs", Path.Combine(results, "Logs")); Arg("--history", historyFolder);
        Arg("--run-id", job.RunId); Arg("--share-part", $"{job.Part}/{job.Parts}"); Arg("--share-by", job.By);
        foreach (var a in job.Arguments) start.ArgumentList.Add(a);
        start.Environment["TST_AGENT_NAME"] = agent;
        return start;
    }

    /// <summary>Where a runner started with <see cref="For"/> watches for its stop file (in the results or in the logs, as the settings say).</summary>
    public static IEnumerable<string> StopFiles(AgentShare share, AgentJob job, string agent)
    {
        var results = share.Results(job.RunId, agent);
        var name = $"run_{InternalLogger.SafeFolderName(job.RunId)}.stop";
        yield return Path.Combine(results, "Results", name);
        yield return Path.Combine(results, "Logs", ".runtime", name);
    }
}

/// <summary>
/// An agent: <c>LoadTestingTool --agent --share \\server\tst-share [--name VM1] [--max-jobs 1]</c>. It says it is alive, takes jobs, runs each with a runner of its own
/// (results into the share) and marks them done. A job of another version is left for another agent.
/// </summary>
public sealed class AgentWorker(AgentShare share, string name, int maxJobs, TextWriter log)
{
    private readonly Dictionary<string, Process> _running = [];
    private readonly Dictionary<string, DateTime> _stopSeen = [];
    private readonly DateTimeOffset _started = DateTimeOffset.UtcNow;
    /// <summary>Only take jobs of this run (the app taking its own part); null: any run.</summary>
    public string? OnlyRun { get; init; }

    public async Task RunAsync(CancellationToken cancel)
    {
        Directory.CreateDirectory(share.AgentsFolder);
        log.WriteLine($"Agent '{name}' (version {AgentShare.Version}) uses {share.Root}, up to {maxJobs} job(s) at a time.");
        try
        {
            while (!cancel.IsCancellationRequested)
            {
                Beat();
                Reap();
                if (File.Exists(share.AgentStopFile(name))) { StopAll("asked to stop its jobs"); try { File.Delete(share.AgentStopFile(name)); } catch (IOException) { } }
                foreach (var (job, process) in _running.ToList())
                    if (File.Exists(share.StopFile(job.Split('|')[0]))) StopOne(job, process);
                if (_running.Count < Math.Max(1, maxJobs)) TryTake();
                try { await Task.Delay(1000, cancel); } catch (OperationCanceledException) { }
            }
        }
        finally
        {
            StopAll("the agent stops");
            try { File.Delete(share.AgentFile(name)); } catch (Exception) { }
        }
    }

    private void Beat()
    {
        try
        {
            var status = new AgentStatus { Name = name, Machine = Environment.MachineName, Version = AgentShare.Version, MaxJobs = Math.Max(1, maxJobs), Running = _running.Keys.ToList(), LastSeen = DateTimeOffset.UtcNow, Started = _started, Os = System.Runtime.InteropServices.RuntimeInformation.OSDescription };
            AgentShare.WriteWhole(share.AgentFile(name), JsonSerializer.Serialize(status, AgentShare.Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.WriteLine($"Cannot write to the share: {ex.Message}"); }
    }

    private void TryTake()
    {
        if (!Directory.Exists(share.RunsFolder)) return;
        var runs = OnlyRun is null ? Directory.GetDirectories(share.RunsFolder) : [share.Run(OnlyRun)];
        foreach (var runFolder in runs.Where(Directory.Exists).OrderBy(Directory.GetCreationTimeUtc))
        {
            var jobs = Path.Combine(runFolder, "jobs");
            if (!Directory.Exists(jobs) || File.Exists(Path.Combine(runFolder, "stop"))) continue;
            foreach (var file in Directory.GetFiles(jobs, "part-*.json").OrderBy(f => f, StringComparer.Ordinal))
            {
                if (File.Exists(Path.ChangeExtension(file, ".taken"))) continue;
                AgentJob? job;
                try { job = JsonSerializer.Deserialize<AgentJob>(AgentShare.ReadShared(file), AgentShare.Json); }
                catch (Exception ex) when (ex is IOException or JsonException) { continue; }
                if (job is null || (job.For.Length > 0 && !job.For.Equals(name, StringComparison.OrdinalIgnoreCase))) continue;
                if (job.Version != AgentShare.Version) { log.WriteLine($"Job {Path.GetFileName(file)} of run {job.RunId} needs version {job.Version}; this agent is {AgentShare.Version}. Left for another agent."); continue; }
                try { using var claim = new FileStream(Path.ChangeExtension(file, ".taken"), FileMode.CreateNew, FileAccess.Write); claim.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { agent = name, at = DateTimeOffset.UtcNow }))); }
                catch (IOException) { continue; }   // another agent was quicker
                Start(job, file);
                return;
            }
        }
    }

    private void Start(AgentJob job, string file)
    {
        var history = Path.Combine(Path.GetTempPath(), "tst-agent", AgentShare.Safe(job.RunId), "History");
        Directory.CreateDirectory(history);
        Directory.CreateDirectory(share.Results(job.RunId, name));
        var start = AgentRunnerProcess.For(share, job, name, history);
        var output = Path.Combine(share.Results(job.RunId, name), $"runner_part-{job.Part}.txt");
        try
        {
            var process = Process.Start(start) ?? throw new InvalidOperationException("no process");
            var sink = new StreamWriter(output, append: true) { AutoFlush = true };
            process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (sink) sink.WriteLine(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (sink) sink.WriteLine(e.Data); };
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) => { try { lock (sink) sink.Dispose(); } catch (Exception) { } };
            process.BeginOutputReadLine(); process.BeginErrorReadLine();
            _running[$"{job.RunId}|{job.Part}|{file}"] = process;
            log.WriteLine($"Took part {job.Part + 1} of {job.Parts} of run {job.RunId} ({job.Instance}).");
        }
        catch (Exception ex)
        {
            log.WriteLine($"Could not start the runner for {Path.GetFileName(file)}: {ex.Message}");
            Done(file, -1, ex.Message);
        }
    }

    private void Reap()
    {
        foreach (var (key, process) in _running.ToList())
        {
            if (!process.HasExited) continue;
            _running.Remove(key);
            var file = key.Split('|', 3)[2];
            Done(file, process.ExitCode, string.Empty);
            log.WriteLine($"Finished {Path.GetFileName(file)} of run {key.Split('|')[0]} (exit code {process.ExitCode}).");
            process.Dispose();
        }
    }

    private void Done(string jobFile, int exitCode, string error)
    {
        try { AgentShare.WriteWhole(Path.ChangeExtension(jobFile, ".done"), JsonSerializer.Serialize(new { agent = name, exitCode, error, at = DateTimeOffset.UtcNow }, AgentShare.Json)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.WriteLine($"Cannot mark {jobFile} done: {ex.Message}"); }
    }

    private void StopOne(string key, Process process)
    {
        // the runner stops itself when its stop file appears (it ends the rows and writes its results); after a minute it is ended
        var file = key.Split('|', 3)[2];
        AgentJob? job = null;
        try { job = JsonSerializer.Deserialize<AgentJob>(AgentShare.ReadShared(file), AgentShare.Json); } catch (Exception) { }
        if (job is not null) foreach (var stop in AgentRunnerProcess.StopFiles(share, job, name)) { try { Directory.CreateDirectory(Path.GetDirectoryName(stop)!); if (!File.Exists(stop)) File.WriteAllText(stop, "stop"); } catch (Exception) { } }
        if (!_stopSeen.TryGetValue(key, out var seen)) _stopSeen[key] = seen = DateTime.UtcNow;
        try { if (DateTime.UtcNow - seen > TimeSpan.FromMinutes(1)) process.Kill(true); } catch (Exception) { }
    }

    private void StopAll(string why)
    {
        foreach (var (key, process) in _running.ToList())
        {
            try { if (!process.HasExited) { log.WriteLine($"Stopping {key.Split('|')[0]}: {why}."); process.Kill(true); process.WaitForExit(5000); } } catch (Exception) { }
            Done(key.Split('|', 3)[2], -1, why);
            _running.Remove(key);
        }
    }
}

/// <summary>
/// The app's side of a run shared out over agents: it copies the workbook folder and the settings into the share, writes the parts, then copies what the agents write
/// (events, results) into this run's own folder, so the Overview, the report and the saved runs see one run. It passes a stop on, notices an agent that went away,
/// and ends with the totals of all agents.
/// </summary>
public sealed class AgentCoordinator(AppConfig config, string runId, string runtimeFolder, LiveEventWriter events, TextWriter log)
{
    public string[] PassThrough { get; init; } = [];
    public string WorkbookPath { get; init; } = string.Empty;
    private readonly Dictionary<string, long> _offsets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, StreamWriter> _mirrors = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(long Ms, bool Failed)> _requests = [];

    public async Task<int> RunAsync(CancellationToken cancel)
    {
        var settings = config.Agents;
        if (string.IsNullOrWhiteSpace(config.AgentShare)) throw new InvalidOperationException("Run on agents needs the shared folder: set it in Tools → Agents… (AgentShare in the settings).");
        var share = new AgentShare(config.AgentShare.Trim());
        if (!Directory.Exists(share.Root)) throw new DirectoryNotFoundException($"The agents' shared folder {share.Root} cannot be reached from this PC.");
        var local = $"{Environment.MachineName} (this pc)";
        var alive = share.Agents();
        var other = alive.Where(a => a.Version != AgentShare.Version).ToList();
        foreach (var a in other) events.WriteIssue("Warning", "Agents", $"Agent {a.Name} has version {a.Version}, this run needs {AgentShare.Version}: it takes no part.");
        var usable = alive.Where(a => a.Version == AgentShare.Version && (!settings.RunOn.Trim().Equals("chosen agents", StringComparison.OrdinalIgnoreCase) || settings.Names.Contains(a.Name, StringComparer.OrdinalIgnoreCase))).Select(a => a.Name).ToList();
        if (settings.RunOn.Trim().Equals("chosen agents", StringComparison.OrdinalIgnoreCase))
            foreach (var missing in settings.Names.Where(n => !usable.Contains(n, StringComparer.OrdinalIgnoreCase))) events.WriteIssue("Warning", "Agents", $"Agent {missing} is not online (or has another version): it takes no part.");
        var workers = usable.ToList();
        if (settings.AlsoThisPc) workers.Add(local);
        if (workers.Count == 0) throw new InvalidOperationException($"No agent is online in {share.Root}{(settings.RunOn.Trim().Equals("chosen agents", StringComparison.OrdinalIgnoreCase) ? $" (chosen: {string.Join(", ", settings.Names)})" : string.Empty)}. Start one with: LoadTestingTool --agent --share \"{share.Root}\" --name VM1");

        var run = share.Run(runId);
        log.WriteLine($"Run {runId}: copying the workbook folder to {run} …");
        var (workbook, templates) = CopyWorkspace(run);
        CopySettings(run);
        var split = settings.Split.Trim().ToLowerInvariant();
        var by = split.StartsWith("by rows") ? "rows" : split.StartsWith("by iterations") ? "iterations" : "items";
        var fixedParts = by != "items";
        var parts = fixedParts ? workers.Count : Math.Max(1, settings.Parts > 0 ? settings.Parts : workers.Count * 2);
        Directory.CreateDirectory(share.Jobs(runId));
        for (var k = 0; k < parts; k++)
        {
            var job = new AgentJob { RunId = runId, Instance = config.InstanceId, Part = k, Parts = parts, By = by, For = fixedParts ? workers[k] : string.Empty, Version = AgentShare.Version, Workbook = workbook, Templates = templates, Arguments = [.. PassThrough], Created = DateTimeOffset.UtcNow };
            AgentShare.WriteWhole(Path.Combine(share.Jobs(runId), $"part-{k:000}.json"), JsonSerializer.Serialize(job, AgentShare.Json));
        }
        events.WriteIssue("Info", "Agents", $"The run is shared out in {parts} part(s) ({(by == "items" ? "shared queue" : "by " + by)}) over {string.Join(", ", workers)}.");
        log.WriteLine($"Run {runId}: {parts} part(s) for {string.Join(", ", workers)}.");

        using var localCancel = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken.None);
        Task? localWorker = null;
        if (settings.AlsoThisPc) localWorker = new AgentWorker(share, local, 1, TextWriter.Null) { OnlyRun = runId }.RunAsync(localCancel.Token);

        var reportedLost = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stopped = false;
        while (true)
        {
            Mirror(share, run);
            if (cancel.IsCancellationRequested && !stopped) { stopped = true; try { File.WriteAllText(share.StopFile(runId), "stop"); } catch (Exception) { } log.WriteLine("Stop passed on to the agents."); }
            var jobFiles = Directory.GetFiles(share.Jobs(runId), "part-*.json");
            var done = jobFiles.Count(f => File.Exists(Path.ChangeExtension(f, ".done")) || reportedLost.Contains(f));
            if (done >= jobFiles.Length) break;
            if (stopped && jobFiles.All(f => File.Exists(Path.ChangeExtension(f, ".done")) || !File.Exists(Path.ChangeExtension(f, ".taken")) || reportedLost.Contains(f))) break;
            var online = share.Agents().Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (settings.AlsoThisPc) online.Add(local);
            foreach (var file in jobFiles.Where(f => !reportedLost.Contains(f) && !File.Exists(Path.ChangeExtension(f, ".done"))))
            {
                var taker = TakenBy(file);
                AgentJob? job = null;
                try { job = JsonSerializer.Deserialize<AgentJob>(AgentShare.ReadShared(file), AgentShare.Json); } catch (Exception) { }
                var owner = taker ?? (job?.For is { Length: > 0 } f ? f : null);
                if (owner is null || online.Contains(owner)) continue;
                if (taker is null && share.Agents(TimeSpan.FromSeconds(60)).Any(a => a.Name.Equals(owner, StringComparison.OrdinalIgnoreCase))) continue;   // a short hiccup
                reportedLost.Add(file);
                events.WriteIssue("Error", "Agents", $"Agent {owner} went away: part {(job?.Part ?? 0) + 1} of {job?.Parts} of this run did not finish (its rows that did not end are missing).");
            }
            await Task.Delay(1000, CancellationToken.None);
        }
        Mirror(share, run);
        localCancel.Cancel();
        if (localWorker is not null) try { await localWorker; } catch (Exception) { }
        CopyResults(share, run);
        foreach (var writer in _mirrors.Values) writer.Dispose();
        var failedParts = Directory.GetFiles(share.Jobs(runId), "part-*.done").Count(f => { try { return JsonNode.Parse(AgentShare.ReadShared(f))?["exitCode"]?.GetValue<int>() is int code && code != 0; } catch (Exception) { return true; } });
        var total = _requests.Count; var failed = _requests.Count(r => r.Failed);
        var sorted = _requests.Select(r => r.Ms).OrderBy(x => x).ToList();
        var p95 = sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(sorted.Count * 0.95) - 1)];
        var result = cancel.IsCancellationRequested ? "CANCELLED" : failed > 0 || failedParts > 0 || reportedLost.Count > 0 ? "FAILED" : "PASSED";
        events.WriteAgentRunCompleted(runId, result, total, failed, sorted.Count == 0 ? 0 : sorted.Average(), p95, 0, cancel.IsCancellationRequested, string.Join(", ", workers));
        log.WriteLine($"Run {runId} on agents: {result}, {total} step(s), {failed} failed.");
        return result == "PASSED" ? 0 : cancel.IsCancellationRequested ? 2 : 1;
    }

    private static string? TakenBy(string jobFile)
    {
        var taken = Path.ChangeExtension(jobFile, ".taken");
        if (!File.Exists(taken)) return null;
        try { return JsonNode.Parse(AgentShare.ReadShared(taken))?["agent"]?.GetValue<string>(); } catch (Exception) { return null; }
    }

    /// <summary>The instance folder into runs\&lt;run&gt;\Instances\&lt;instance&gt; (without results, logs and history); returns the workbook and the templates as paths in the run folder.</summary>
    private (string Workbook, string Templates) CopyWorkspace(string run)
    {
        var source = Path.GetFullPath(config.InstanceFolder.Length > 0 ? config.InstanceFolder : Path.GetDirectoryName(WorkbookPath)!);
        var relativeRoot = Path.Combine("Instances", config.InstanceId);
        var target = Path.Combine(run, relativeRoot);
        var skip = new[] { config.ResultsFolder, config.LogsFolder, config.HistoryFolder }.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => Path.GetFullPath(f).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar).ToList();
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var full = Path.GetFullPath(file);
            if (skip.Any(s => full.StartsWith(s, StringComparison.OrdinalIgnoreCase)) || Path.GetFileName(full).StartsWith("~$", StringComparison.Ordinal)) continue;
            var relative = Path.GetRelativePath(source, full);
            if (relative.Split(Path.DirectorySeparatorChar).Any(p => p is "ActionPictures" or ".runtime")) continue;
            var to = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            try { using var input = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var output = File.Create(to); input.CopyTo(output); }
            catch (IOException ex) { log.WriteLine($"Not copied (in use): {relative}: {ex.Message}"); }
        }
        string InRun(string path, string fallbackName)
        {
            var full = Path.GetFullPath(path);
            if (full.StartsWith(source.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return Path.Combine(relativeRoot, Path.GetRelativePath(source, full));
            // outside the instance folder: copied next to it
            var to = Path.Combine(relativeRoot, "_shared", fallbackName);
            if (File.Exists(full)) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(run, to))!); File.Copy(full, Path.Combine(run, to), true); }
            else if (Directory.Exists(full)) foreach (var f in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories)) { var dest = Path.Combine(run, to, Path.GetRelativePath(full, f)); Directory.CreateDirectory(Path.GetDirectoryName(dest)!); File.Copy(f, dest, true); }
            return to;
        }
        var workbook = InRun(WorkbookPath, Path.GetFileName(WorkbookPath));
        var templates = string.IsNullOrWhiteSpace(config.TemplatesFolder) || !Directory.Exists(config.TemplatesFolder) ? string.Empty : InRun(config.TemplatesFolder, "Templates");
        return (workbook, templates);
    }

    /// <summary>The settings file into the run folder: the instance's folders point into the copy, and it runs on the agent itself (no agents again).</summary>
    private void CopySettings(string run)
    {
        var root = config.SettingsPath.Length > 0 && File.Exists(config.SettingsPath) ? JsonNode.Parse(File.ReadAllText(config.SettingsPath)) as JsonObject ?? new JsonObject() : new JsonObject();
        root["InstancesRoot"] = "Instances";
        root.Remove("AgentShare");
        root["Agents"] = new JsonObject { ["RunOn"] = "this pc" };
        if (root["Instances"] is JsonObject instances)
            foreach (var pair in instances.ToList())
                if (pair.Value is JsonObject own)
                {
                    own.Remove("Agents"); own.Remove("Folder");
                    foreach (var key in new[] { "WorkspaceRoot", "TemplatesFolder", "LogsFolder", "HistoryFolder", "ResultsFolder", "Workbook" })
                        if (own[key]?.ToString() is { } value && Path.IsPathRooted(value)) own.Remove(key);
                }
        AgentShare.WriteWhole(Path.Combine(run, "appsettings.json"), root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>Copies the new lines of every agent's event files into this run's folder (Run_&lt;id&gt;\agent_&lt;name&gt;\), without the agents' own end-of-run lines.</summary>
    private void Mirror(AgentShare share, string run)
    {
        var results = Path.Combine(run, "results");
        if (!Directory.Exists(results)) return;
        foreach (var agentFolder in Directory.GetDirectories(results))
        {
            var agent = Path.GetFileName(agentFolder);
            string[] files;
            try { files = Directory.GetFiles(agentFolder, $"events_{runId}*.ndjson", SearchOption.AllDirectories); } catch (IOException) { continue; }
            foreach (var file in files)
            {
                try
                {
                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    var offset = _offsets.GetValueOrDefault(file);
                    if (stream.Length <= offset) continue;
                    stream.Seek(offset, SeekOrigin.Begin);
                    var buffer = new byte[stream.Length - offset];
                    var read = stream.Read(buffer, 0, buffer.Length);
                    var last = Array.LastIndexOf(buffer, (byte)'\n', read - 1);
                    if (last < 0) continue;   // half a line: next time
                    _offsets[file] = offset + last + 1;
                    if (!_mirrors.TryGetValue(file, out var writer))
                    {
                        var target = Path.Combine(runtimeFolder, $"Run_{InternalLogger.SafeFolderName(runId)}", "agent_" + agent, Path.GetFileName(file));
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        writer = _mirrors[file] = new StreamWriter(target, append: true) { AutoFlush = true };
                    }
                    foreach (var line in Encoding.UTF8.GetString(buffer, 0, last + 1).Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0))
                    {
                        if (line.Contains("\"eventType\":\"run-completed\"", StringComparison.Ordinal)) continue;
                        if (line.Contains("\"eventType\":\"request-completed\"", StringComparison.Ordinal))
                            try { var e = JsonNode.Parse(line); _requests.Add((e?["durationMs"]?.GetValue<long>() ?? 0, !string.Equals(e?["result"]?.ToString(), "PASS", StringComparison.OrdinalIgnoreCase) && !string.Equals(e?["result"]?.ToString(), "SKIPPED", StringComparison.OrdinalIgnoreCase))); } catch (Exception) { }
                        writer.WriteLine(line);
                    }
                }
                catch (IOException) { }
            }
        }
    }

    /// <summary>At the end: each agent's results (report.md, junit.xml, summary.json, screenshots) and log into this run's folder, next to its events.</summary>
    private void CopyResults(AgentShare share, string run)
    {
        var results = Path.Combine(run, "results");
        if (!Directory.Exists(results)) return;
        var summary = new StringBuilder($"# Run {runId} on agents\n\n| Agent | Steps | Failed |\n|---|---|---|\n");
        foreach (var agentFolder in Directory.GetDirectories(results))
        {
            var agent = Path.GetFileName(agentFolder);
            var target = Path.Combine(runtimeFolder, $"Run_{InternalLogger.SafeFolderName(runId)}", "agent_" + agent);
            foreach (var file in Directory.EnumerateFiles(agentFolder, "*", SearchOption.AllDirectories))
            {
                if (Path.GetFileName(file).StartsWith("events_", StringComparison.Ordinal)) continue;   // already mirrored line by line
                var to = Path.Combine(target, Path.GetRelativePath(agentFolder, file));
                try { Directory.CreateDirectory(Path.GetDirectoryName(to)!); using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var output = File.Create(to); input.CopyTo(output); }
                catch (IOException) { }
            }
            var mine = Directory.Exists(target) ? Directory.GetFiles(target, $"events_{runId}*.ndjson", SearchOption.AllDirectories) : [];
            int steps = 0, failed = 0;
            foreach (var file in mine)
                foreach (var line in File.ReadLines(file).Where(l => l.Contains("\"eventType\":\"request-completed\"", StringComparison.Ordinal)))
                { steps++; if (!line.Contains("\"result\":\"PASS\"", StringComparison.Ordinal) && !line.Contains("\"result\":\"SKIPPED\"", StringComparison.Ordinal)) failed++; }
            summary.Append($"| {agent} | {steps} | {failed} |\n");
        }
        try { File.WriteAllText(Path.Combine(runtimeFolder, $"Run_{InternalLogger.SafeFolderName(runId)}", "agents.md"), summary.ToString()); } catch (IOException) { }
    }
}
