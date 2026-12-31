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
    /// <summary>The job file's name without extension (part-003, or part-003-r1 when it is given again): the folder its results go to.</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>Max parallel rows of this part (its share of "max for the whole run"); 0: the instance's own.</summary>
    public int MaxRows { get; set; }
    /// <summary>How often this part was given again after an agent went away.</summary>
    public int Attempt { get; set; }
}

/// <summary>Starts a runner for one job: this program again, with the job's part and the run folder's copy of the workbook.</summary>
public static class AgentRunnerProcess
{
    /// <summary>The folder of one job's results in the share: results\&lt;agent&gt;\&lt;job name&gt;.</summary>
    public static string Folder(AgentShare share, AgentJob job, string agent) => Path.Combine(share.Results(job.RunId, agent), AgentShare.Safe(job.Name.Length > 0 ? job.Name : $"part-{job.Part:000}"));

    public static ProcessStartInfo For(AgentShare share, AgentJob job, string agent)
    {
        var run = share.Run(job.RunId);
        var results = Folder(share, job, agent);
        var exe = Environment.ProcessPath ?? "dotnet";
        var start = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = run };
        var own = Path.Combine(AppContext.BaseDirectory, ProductNames.Runner + (OperatingSystem.IsWindows() ? ".exe" : ""));
        if (Path.GetFileNameWithoutExtension(exe).Equals(ProductNames.Runner, StringComparison.OrdinalIgnoreCase)) start.FileName = exe;
        else if (File.Exists(own) && !Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase) && Path.GetFileNameWithoutExtension(exe).StartsWith(ProductNames.Name, StringComparison.OrdinalIgnoreCase)) start.FileName = own;
        else { start.FileName = Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? exe : "dotnet"; start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, ProductNames.Runner + ".dll")); }
        void Arg(string name, string value) { start.ArgumentList.Add(name); start.ArgumentList.Add(value); }
        Arg("--config", Path.Combine(run, "appsettings.json")); Arg("--instance", job.Instance);
        Arg("--workbook", Path.Combine(run, job.Workbook));
        if (job.Templates.Length > 0) Arg("--templates", Path.Combine(run, job.Templates));
        Arg("--results", Path.Combine(results, "Results")); Arg("--logs", Path.Combine(results, "Logs")); Arg("--history", Path.Combine(results, "History"));
        Arg("--run-id", job.RunId); Arg("--share-part", $"{job.Part}/{job.Parts}"); Arg("--share-by", job.By);
        if (job.MaxRows > 0) Arg("--max-parallel-rows", job.MaxRows.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (var a in job.Arguments) start.ArgumentList.Add(a);
        start.Environment["TST_AGENT_NAME"] = agent;
        return start;
    }

    /// <summary>Where a runner started with <see cref="For"/> watches for its stop file (in the results or in the logs, as the settings say).</summary>
    public static IEnumerable<string> StopFiles(AgentShare share, AgentJob job, string agent)
    {
        var results = Folder(share, job, agent);
        var name = $"run_{InternalLogger.SafeFolderName(job.RunId)}.stop";
        yield return Path.Combine(results, "Results", name);
        yield return Path.Combine(results, "Logs", ".runtime", name);
    }
}

/// <summary>
/// An agent: <c>OmniTestEngine.Runner --agent --share \\server\tst-share [--name VM1] [--max-jobs 1]</c>. It says it is alive, takes jobs, runs each with a runner of its own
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
                if (File.Exists(Path.ChangeExtension(file, ".taken")) || File.Exists(Path.ChangeExtension(file, ".lost"))) continue;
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
        if (job.Name.Length == 0) job.Name = Path.GetFileNameWithoutExtension(file);
        var folder = AgentRunnerProcess.Folder(share, job, name);
        Directory.CreateDirectory(folder);
        var start = AgentRunnerProcess.For(share, job, name);
        var output = Path.Combine(folder, "runner.txt");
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
            log.WriteLine($"Took part {job.Part + 1} of {job.Parts} of run {job.RunId} ({job.Instance}){(job.Attempt > 0 ? $", given again (try {job.Attempt + 1})" : string.Empty)}.");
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
/// (events, results, logs) into this run's own folder, so the Overview, the report and the saved runs see one run. It passes a stop on, gives the part of an agent
/// that went away to another one, brings the agents' history into this PC's history, and ends with the totals of all agents.
/// </summary>
public sealed class AgentCoordinator(AppConfig config, string runId, string runtimeFolder, LiveEventWriter events, TextWriter log)
{
    public string[] PassThrough { get; init; } = [];
    public string WorkbookPath { get; init; } = string.Empty;
    private readonly Dictionary<string, long> _offsets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, StreamWriter> _mirrors = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Result folders (agent\job) of parts that were lost: not copied (any more), their copied events are taken away again.</summary>
    private readonly HashSet<string> _dropped = new(StringComparer.OrdinalIgnoreCase);
    private string RunFolder => Path.Combine(runtimeFolder, $"Run_{InternalLogger.SafeFolderName(runId)}");

    public async Task<int> RunAsync(CancellationToken cancel)
    {
        var settings = config.Agents;
        if (string.IsNullOrWhiteSpace(config.AgentShare)) throw new InvalidOperationException("Run on agents needs the shared folder: set it in Tools → Agents… (AgentShare in the settings).");
        var share = new AgentShare(config.AgentShare.Trim());
        if (!Directory.Exists(share.Root)) throw new DirectoryNotFoundException($"The agents' shared folder {share.Root} cannot be reached from this PC.");
        var chosen = settings.RunOn.Trim().Equals("chosen agents", StringComparison.OrdinalIgnoreCase);
        var local = $"{Environment.MachineName} (this pc)";
        var alive = share.Agents();
        foreach (var a in alive.Where(a => a.Version != AgentShare.Version)) events.WriteIssue("Warning", "Agents", $"Agent {a.Name} has version {a.Version}, this run needs {AgentShare.Version}: it takes no part.");
        bool Usable(AgentStatus a) => a.Version == AgentShare.Version && (!chosen || settings.Names.Contains(a.Name, StringComparer.OrdinalIgnoreCase));
        var workers = alive.Where(Usable).Select(a => a.Name).ToList();
        if (chosen) foreach (var missing in settings.Names.Where(n => !workers.Contains(n, StringComparer.OrdinalIgnoreCase))) events.WriteIssue("Warning", "Agents", $"Agent {missing} is not online (or has another version): it takes no part.");
        if (settings.AlsoThisPc) workers.Add(local);
        if (workers.Count == 0) throw new InvalidOperationException($"No agent is online in {share.Root}{(chosen ? $" (chosen: {string.Join(", ", settings.Names)})" : string.Empty)}. Start one with: OmniTestEngine.Runner --agent --share \"{share.Root}\" --name VM1");

        var run = share.Run(runId);
        log.WriteLine($"Run {runId}: copying the workbook folder to {run} …");
        var (workbook, templates) = CopyWorkspace(run);
        CopySettings(run, settings.CopySecrets);
        var split = settings.Split.Trim().ToLowerInvariant();
        var by = split.StartsWith("by rows") ? "rows" : split.StartsWith("by iterations") ? "iterations" : "items";
        var fixedParts = by != "items";
        var parts = fixedParts ? workers.Count : Math.Max(1, settings.Parts > 0 ? settings.Parts : workers.Count * 2);
        var maxRows = settings.MaxTotalRows > 0 ? Math.Clamp(settings.MaxTotalRows / workers.Count, 1, 100) : 0;
        if (settings.MaxTotalRows > 0 && settings.MaxTotalRows < workers.Count) events.WriteIssue("Warning", "Agents", $"Max for the whole run is {settings.MaxTotalRows} but {workers.Count} computers take part: each runs 1 row at a time, {workers.Count} together.");
        Directory.CreateDirectory(share.Jobs(runId));
        var template = new AgentJob { RunId = runId, Instance = config.InstanceId, Parts = parts, By = by, Version = AgentShare.Version, Workbook = workbook, Templates = templates, Arguments = [.. PassThrough], MaxRows = maxRows };
        for (var k = 0; k < parts; k++) WriteJob(share, Copy(template, k, fixedParts ? workers[k] : string.Empty, 0));
        events.WriteIssue("Info", "Agents", $"The run is shared out in {parts} part(s) ({(by == "items" ? "shared queue" : "by " + by)}) over {string.Join(", ", workers)}{(maxRows > 0 ? $", at most {maxRows} row(s) at a time each" : string.Empty)}.");
        log.WriteLine($"Run {runId}: {parts} part(s) for {string.Join(", ", workers)}.");

        using var localCancel = new CancellationTokenSource();
        Task? localWorker = null;
        if (settings.AlsoThisPc) localWorker = new AgentWorker(share, local, 1, TextWriter.Null) { OnlyRun = runId }.RunAsync(localCancel.Token);

        var lost = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stopped = false;
        while (true)
        {
            Mirror(share);
            if (cancel.IsCancellationRequested && !stopped) { stopped = true; try { File.WriteAllText(share.StopFile(runId), "stop"); } catch (Exception) { } log.WriteLine("Stop passed on to the agents."); }
            var jobFiles = Directory.GetFiles(share.Jobs(runId), "part-*.json");
            bool Finished(string f) => File.Exists(Path.ChangeExtension(f, ".done")) || lost.Contains(f);
            if (jobFiles.All(Finished)) break;
            if (stopped && jobFiles.All(f => Finished(f) || !File.Exists(Path.ChangeExtension(f, ".taken")))) break;
            var online = share.Agents().Where(a => a.Version == AgentShare.Version).Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (settings.AlsoThisPc) online.Add(local);
            foreach (var file in jobFiles.Where(f => !Finished(f)))
            {
                AgentJob? job;
                try { job = JsonSerializer.Deserialize<AgentJob>(AgentShare.ReadShared(file), AgentShare.Json); } catch (Exception) { continue; }
                if (job is null) continue;
                var taker = TakenBy(file);
                var owner = taker ?? (job.For.Length > 0 ? job.For : null);
                if (owner is null || online.Contains(owner)) continue;
                if (share.Agents(TimeSpan.FromSeconds(30)).Any(a => a.Name.Equals(owner, StringComparison.OrdinalIgnoreCase))) continue;   // a short hiccup
                lost.Add(file);
                try { File.WriteAllText(Path.ChangeExtension(file, ".lost"), owner); } catch (Exception) { }
                if (taker is not null) Drop(share, job, taker);
                var others = online.Where(n => !n.Equals(owner, StringComparison.OrdinalIgnoreCase)).ToList();
                if (!stopped && job.Attempt < Math.Max(0, settings.Retries) && others.Count > 0)
                {
                    var again = Copy(job, job.Part, string.Empty, job.Attempt + 1);
                    WriteJob(share, again);
                    events.WriteIssue("Warning", "Agents", $"Agent {owner} went away: part {job.Part + 1} of {job.Parts} is given to another agent ({string.Join(", ", others)}); the steps it had done are shown again by the new one.");
                }
                else events.WriteIssue("Error", "Agents", $"Agent {owner} went away: part {job.Part + 1} of {job.Parts} of this run did not finish{(taker is null ? " (it never started)" : string.Empty)}.");
            }
            await Task.Delay(1000, CancellationToken.None);
        }
        Mirror(share);
        localCancel.Cancel();
        if (localWorker is not null) try { await localWorker; } catch (Exception) { }
        foreach (var writer in _mirrors.Values) writer.Dispose();
        _mirrors.Clear();
        var finished = FinishedParts(share).ToList();
        foreach (var (agent, job) in finished) ReportFailedPart(share, agent, job);
        CopyResults(share, finished);
        MergeHistory(share, finished);
        var failedParts = Directory.GetFiles(share.Jobs(runId), "part-*.done").Count(f => { try { return JsonNode.Parse(AgentShare.ReadShared(f))?["exitCode"]?.GetValue<int>() is int code && code != 0; } catch (Exception) { return true; } });
        var unfinished = Directory.GetFiles(share.Jobs(runId), "part-*.json").Count(f => !File.Exists(Path.ChangeExtension(f, ".done")) && !(lost.Contains(f) && Directory.GetFiles(share.Jobs(runId), Path.GetFileNameWithoutExtension(f) + "-r*.json").Length > 0));
        var (total, failed, average, p95) = Totals();
        var result = cancel.IsCancellationRequested ? "CANCELLED" : failed > 0 || failedParts > 0 || unfinished > 0 ? "FAILED" : "PASSED";
        events.WriteAgentRunCompleted(runId, result, total, failed, average, p95, 0, cancel.IsCancellationRequested, string.Join(", ", workers));
        log.WriteLine($"Run {runId} on agents: {result}, {total} step(s), {failed} failed.");
        return result == "PASSED" ? 0 : cancel.IsCancellationRequested ? 2 : 1;
    }

    /// <summary>A part whose runner ended with an error: the error it printed ([Fatal] …) becomes a run issue, so it shows here and not only on the agent.</summary>
    private void ReportFailedPart(AgentShare share, string agent, string job)
    {
        try
        {
            var done = JsonNode.Parse(AgentShare.ReadShared(Path.Combine(share.Jobs(runId), job + ".done")));
            if ((done?["exitCode"]?.GetValue<int>() ?? 0) is 0 or 3) return;   // 3: stopped
            var output = Path.Combine(share.Results(runId, agent), AgentShare.Safe(job), "runner.txt");
            var fatal = File.Exists(output) ? File.ReadLines(output).LastOrDefault(l => l.StartsWith("[Fatal]", StringComparison.Ordinal))?["[Fatal]".Length..].Trim() : null;
            var error = done?["error"]?.ToString();
            events.WriteIssue("Error", "Agents", $"Agent {agent}, {job}: {fatal ?? (string.IsNullOrWhiteSpace(error) ? $"the runner ended with exit code {done?["exitCode"]}" : error)}", "", "", "", "<runner>");
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException) { }
    }

    private static AgentJob Copy(AgentJob t, int part, string forAgent, int attempt) => new()
    {
        RunId = t.RunId, Instance = t.Instance, Part = part, Parts = t.Parts, By = t.By, For = forAgent, Version = t.Version, Workbook = t.Workbook, Templates = t.Templates,
        Arguments = [.. t.Arguments], MaxRows = t.MaxRows, Attempt = attempt, Created = DateTimeOffset.UtcNow, Name = attempt == 0 ? $"part-{part:000}" : $"part-{part:000}-r{attempt}",
    };

    private static void WriteJob(AgentShare share, AgentJob job) => AgentShare.WriteWhole(Path.Combine(share.Jobs(job.RunId), job.Name + ".json"), JsonSerializer.Serialize(job, AgentShare.Json));

    private static string? TakenBy(string jobFile)
    {
        var taken = Path.ChangeExtension(jobFile, ".taken");
        if (!File.Exists(taken)) return null;
        try { return JsonNode.Parse(AgentShare.ReadShared(taken))?["agent"]?.GetValue<string>(); } catch (Exception) { return null; }
    }

    /// <summary>The parts that ended (.done), with the agent that did them: (agent, job name).</summary>
    private IEnumerable<(string Agent, string Job)> FinishedParts(AgentShare share)
    {
        foreach (var done in Directory.GetFiles(share.Jobs(runId), "part-*.done"))
        {
            string? agent = null;
            try { agent = JsonNode.Parse(AgentShare.ReadShared(done))?["agent"]?.GetValue<string>(); } catch (Exception) { }
            if (agent is not null) yield return (agent, Path.GetFileNameWithoutExtension(done));
        }
    }

    /// <summary>A lost part: its copied events go, so the part given again is not counted twice.</summary>
    private void Drop(AgentShare share, AgentJob job, string agent)
    {
        var key = Path.Combine(AgentShare.Safe(agent), AgentShare.Safe(job.Name));
        _dropped.Add(key);
        foreach (var (source, writer) in _mirrors.Where(m => m.Key.StartsWith(Path.Combine(share.Run(runId), "results", key) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList()) { writer.Dispose(); _mirrors.Remove(source); }
        try { var target = Path.Combine(RunFolder, "agent_" + AgentShare.Safe(agent), AgentShare.Safe(job.Name)); if (Directory.Exists(target)) Directory.Delete(target, true); } catch (Exception) { }
    }

    /// <summary>The instance folder into runs\&lt;run&gt;\Instances\&lt;instance&gt; (without results, logs and history); returns the workbook and the templates as paths in the run folder.</summary>
    internal (string Workbook, string Templates) CopyWorkspace(string run)
    {
        var source = Path.GetFullPath(config.InstanceFolder.Length > 0 ? config.InstanceFolder : Path.GetDirectoryName(WorkbookPath)!);
        var relativeRoot = Path.Combine("Instances", config.InstanceId);
        var target = Path.Combine(run, relativeRoot);
        var skip = new[] { config.ResultsFolder, config.LogsFolder, config.HistoryFolder }.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => Path.GetFullPath(f).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar).ToList();
        var ignore = LoadTestingTool.Versioning.GitIgnoreFile.RulesFor(source);   // the ignore patterns of the Git tab also say what is not sent to the agents
        var notSent = 0;
        var workbookFull = WorkbookPath.Length > 0 ? Path.GetFullPath(WorkbookPath) : string.Empty;   // the workbook always goes, whatever the patterns say
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var full = Path.GetFullPath(file);
            if (skip.Any(s => full.StartsWith(s, StringComparison.OrdinalIgnoreCase)) || Path.GetFileName(full).StartsWith("~$", StringComparison.Ordinal)) continue;
            var relative = Path.GetRelativePath(source, full);
            if (ignore is not null && !string.Equals(full, workbookFull, StringComparison.OrdinalIgnoreCase) && (relative.Split(Path.DirectorySeparatorChar)[0] == ".git" || relative == ".gitignore" || ignore.IsIgnored(relative))) { if (relative != ".gitignore" && !relative.StartsWith(".git" + Path.DirectorySeparatorChar, StringComparison.Ordinal)) notSent++; continue; }
            if (relative.Split(Path.DirectorySeparatorChar).Any(p => p is "ActionPictures" or ".runtime")) continue;
            var to = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            try { using var input = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var output = File.Create(to); input.CopyTo(output); }
            catch (IOException ex) { log.WriteLine($"Not copied (in use): {relative}: {ex.Message}"); }
        }
        if (notSent > 0) log.WriteLine($"Not sent to the agents ({notSent} file(s)): they match the ignore patterns of the Git tab.");
        string InRun(string path, string fallbackName)
        {
            var full = Path.GetFullPath(path);
            if (full.StartsWith(source.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return Path.Combine(relativeRoot, Path.GetRelativePath(source, full));
            var to = Path.Combine(relativeRoot, "_shared", fallbackName);   // outside the instance folder: copied next to it
            if (File.Exists(full)) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(run, to))!); File.Copy(full, Path.Combine(run, to), true); }
            else if (Directory.Exists(full)) foreach (var f in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories)) { var dest = Path.Combine(run, to, Path.GetRelativePath(full, f)); Directory.CreateDirectory(Path.GetDirectoryName(dest)!); File.Copy(f, dest, true); }
            return to;
        }
        var workbook = InRun(WorkbookPath, Path.GetFileName(WorkbookPath));
        var templates = string.IsNullOrWhiteSpace(config.TemplatesFolder) || !Directory.Exists(config.TemplatesFolder) ? string.Empty : InRun(config.TemplatesFolder, "Templates");
        return (workbook, templates);
    }

    /// <summary>
    /// The settings file into the run folder: the instance's folders point into the copy, it runs on the agent itself (no agents again), and passwords, keys and
    /// tokens written in it as plain text become ${TST_SECRET_…} placeholders (unless "copy secrets" is on): the agents read them from their own environment.
    /// </summary>
    internal void CopySettings(string run, bool copySecrets)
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
        if (!copySecrets)
        {
            var names = HideSecrets(root);
            if (names.Count > 0) events.WriteIssue("Warning", "Agents", $"The settings hold {names.Count} password(s), key(s) or token(s) as plain text; they are not copied to the share. Set these on every agent computer (environment variable or --set): {string.Join(", ", names)}. Or tick \"Copy passwords to the share\".");
        }
        AgentShare.WriteWhole(Path.Combine(run, "appsettings.json"), root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static readonly System.Text.RegularExpressions.Regex SecretKey = new(@"(password|passwd|pwd|secret|token|apikey|api_key|accesskey|privatekey|clientsecret)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private static readonly System.Text.RegularExpressions.Regex SecretInConnection = new(@"((?:password|pwd)\s*=\s*)([^;]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Replaces the secrets of a settings tree by ${TST_SECRET_PATH} and returns the variable names.</summary>
    internal static List<string> HideSecrets(JsonNode node, string path = "")
    {
        var names = new List<string>();
        static string Var(string path) => "TST_SECRET_" + System.Text.RegularExpressions.Regex.Replace(path.ToUpperInvariant(), "[^A-Z0-9]+", "_").Trim('_');
        if (node is JsonObject obj)
            foreach (var pair in obj.ToList())
            {
                var here = path.Length == 0 ? pair.Key : path + "_" + pair.Key;
                if (pair.Value is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 && !text.Contains("${", StringComparison.Ordinal))
                {
                    if (SecretKey.IsMatch(pair.Key)) { var v = Var(here); obj[pair.Key] = "${" + v + "}"; names.Add(v); }
                    else if (SecretInConnection.IsMatch(text)) { var v = Var(here + "_password"); obj[pair.Key] = SecretInConnection.Replace(text, m => m.Groups[1].Value + "${" + v + "}"); names.Add(v); }
                }
                else if (pair.Value is not null) names.AddRange(HideSecrets(pair.Value, here));
            }
        else if (node is JsonArray array)
            for (var i = 0; i < array.Count; i++) if (array[i] is { } item) names.AddRange(HideSecrets(item, $"{path}_{i}"));
        return names;
    }

    /// <summary>Copies the new lines of every agent's event files into this run's folder (Run_&lt;id&gt;\agent_&lt;name&gt;\&lt;part&gt;\), without the agents' own end-of-run lines.</summary>
    private void Mirror(AgentShare share)
    {
        var results = Path.Combine(share.Run(runId), "results");
        if (!Directory.Exists(results)) return;
        foreach (var agentFolder in Directory.GetDirectories(results))
            foreach (var jobFolder in Directory.GetDirectories(agentFolder))
            {
                var key = Path.Combine(Path.GetFileName(agentFolder), Path.GetFileName(jobFolder));
                if (_dropped.Contains(key)) continue;
                string[] files;
                try { files = Directory.GetFiles(jobFolder, $"events_{runId}*.ndjson", SearchOption.AllDirectories); } catch (IOException) { continue; }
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
                            var target = Path.Combine(RunFolder, "agent_" + Path.GetFileName(agentFolder), Path.GetFileName(jobFolder), Path.GetFileName(file));
                            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                            writer = _mirrors[file] = new StreamWriter(target, append: true) { AutoFlush = true };
                        }
                        foreach (var line in Encoding.UTF8.GetString(buffer, 0, last + 1).Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0))
                            if (!line.Contains("\"eventType\":\"run-completed\"", StringComparison.Ordinal)) writer.WriteLine(line);
                    }
                    catch (IOException) { }
                }
            }
    }

    /// <summary>Steps, failed steps, average and p95 of every step the agents ran (the copied events, without the parts that were lost).</summary>
    private (int Total, int Failed, double Average, long P95) Totals()
    {
        var durations = new List<long>(); var failed = 0;
        if (Directory.Exists(RunFolder))
            foreach (var file in Directory.GetFiles(RunFolder, $"events_{runId}*.ndjson", SearchOption.AllDirectories).Where(f => Path.GetDirectoryName(f) != RunFolder))
                foreach (var line in File.ReadLines(file).Where(l => l.Contains("\"eventType\":\"request-completed\"", StringComparison.Ordinal)))
                {
                    try
                    {
                        var e = JsonNode.Parse(line);
                        durations.Add(e?["durationMs"]?.GetValue<long>() ?? 0);
                        var result = e?["result"]?.ToString() ?? string.Empty;
                        if (!result.Equals("PASS", StringComparison.OrdinalIgnoreCase) && !result.Equals("SKIPPED", StringComparison.OrdinalIgnoreCase)) failed++;
                    }
                    catch (Exception) { }
                }
        durations.Sort();
        var p95 = durations.Count == 0 ? 0 : durations[Math.Min(durations.Count - 1, (int)Math.Ceiling(durations.Count * 0.95) - 1)];
        return (durations.Count, failed, durations.Count == 0 ? 0 : durations.Average(), p95);
    }

    /// <summary>At the end: each finished part's results (report.md, junit.xml, summary.json, screenshots) and log into this run's folder, next to its events, and agents.md.</summary>
    private void CopyResults(AgentShare share, IReadOnlyList<(string Agent, string Job)> finished)
    {
        foreach (var (agent, job) in finished)
        {
            var source = Path.Combine(share.Results(runId, agent), AgentShare.Safe(job));
            if (!Directory.Exists(source)) continue;
            var target = Path.Combine(RunFolder, "agent_" + AgentShare.Safe(agent), AgentShare.Safe(job));
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(source, file);
                if (Path.GetFileName(file).StartsWith("events_", StringComparison.Ordinal) || relative.StartsWith("History" + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue;   // events: copied line by line; history: merged
                var to = Path.Combine(target, relative);
                try { Directory.CreateDirectory(Path.GetDirectoryName(to)!); using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var output = File.Create(to); input.CopyTo(output); }
                catch (IOException) { }
            }
        }
        var summary = new StringBuilder($"# Run {runId} on agents\n\n| Agent | Part | Steps | Failed |\n|---|---|---|---|\n");
        foreach (var (agent, job) in finished.OrderBy(f => f.Agent).ThenBy(f => f.Job))
        {
            var folder = Path.Combine(RunFolder, "agent_" + AgentShare.Safe(agent), AgentShare.Safe(job));
            int steps = 0, failed = 0;
            if (Directory.Exists(folder))
                foreach (var file in Directory.GetFiles(folder, $"events_{runId}*.ndjson", SearchOption.AllDirectories))
                    foreach (var line in File.ReadLines(file).Where(l => l.Contains("\"eventType\":\"request-completed\"", StringComparison.Ordinal)))
                    { steps++; if (!line.Contains("\"result\":\"PASS\"", StringComparison.Ordinal) && !line.Contains("\"result\":\"SKIPPED\"", StringComparison.Ordinal)) failed++; }
            summary.Append($"| {agent} | {job} | {steps} | {failed} |\n");
        }
        try { Directory.CreateDirectory(RunFolder); File.WriteAllText(Path.Combine(RunFolder, "agents.md"), summary.ToString()); } catch (IOException) { }
    }

    /// <summary>The history the agents wrote for their parts goes into this PC's history: the database rows are added to its database, history files are copied next to its own.</summary>
    private void MergeHistory(AgentShare share, IReadOnlyList<(string Agent, string Job)> finished)
    {
        if (string.IsNullOrWhiteSpace(config.HistoryFolder)) return;
        foreach (var (agent, job) in finished)
        {
            var history = Path.Combine(share.Results(runId, agent), AgentShare.Safe(job), "History");
            if (!Directory.Exists(history)) continue;
            try
            {
                var database = Path.Combine(history, SqliteHistoryStore.FileName);
                if (config.HistoryStorage != HistoryStorage.Files && File.Exists(database)) new SqliteHistoryStore(config.HistoryFolder).MergeRunFrom(database, runId);
                if (config.HistoryStorage != HistoryStorage.Database)
                    foreach (var file in Directory.EnumerateFiles(history, "*", SearchOption.AllDirectories).Where(f => !Path.GetFileName(f).StartsWith(SqliteHistoryStore.FileName, StringComparison.OrdinalIgnoreCase)))
                    {
                        var to = Path.Combine(config.HistoryFolder, Path.GetRelativePath(history, file));
                        if (File.Exists(to) && Path.GetRelativePath(history, file).StartsWith(WorkbookVersions.FolderName, StringComparison.OrdinalIgnoreCase)) continue;   // the same workbook copy
                        if (File.Exists(to)) to = Path.Combine(Path.GetDirectoryName(to)!, Path.GetFileNameWithoutExtension(to) + "_" + AgentShare.Safe(agent) + Path.GetExtension(to));
                        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                        File.Copy(file, to, true);
                    }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
            {
                events.WriteIssue("Warning", "Agents", $"The history of {agent} ({job}) could not be added to this PC's history: {ex.Message}");
            }
        }
    }
}

/// <summary>
/// Starts the agent by itself when the user signs in to Windows (a scheduled task "OmniTestEngine Agent"). Not a Windows service: a service runs without a desktop,
/// so visible browsers and Desktop steps could not run in it.
/// </summary>
public static class AgentInstaller
{
    public const string TaskName = "OmniTestEngine Agent";
    /// <summary>The task of an earlier version: it starts a program that has another name now, so it goes when this one is made or removed.</summary>
    public const string OldTaskName = "TsTestTool Agent";

    public static int Run(bool uninstall, string? share, string? name, string? maxJobs, TextWriter log)
    {
        if (!OperatingSystem.IsWindows()) { log.WriteLine("Installing the agent is for Windows. On other systems start it from your own start-up script: OmniTestEngine.Runner --agent --share <folder>."); return 1; }
        var start = new ProcessStartInfo("schtasks.exe") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        if (uninstall) { foreach (var a in new[] { "/Delete", "/TN", TaskName, "/F" }) start.ArgumentList.Add(a); }
        else
        {
            if (string.IsNullOrWhiteSpace(share)) { log.WriteLine("--install-agent needs --share <shared folder>."); return 1; }
            var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, ProductNames.Runner + ".exe");
            var command = $"\"{exe}\" --agent --share \"{share}\" --name \"{name ?? Environment.MachineName}\" --max-jobs {(int.TryParse(maxJobs, out var m) ? m : 1)}";
            foreach (var a in new[] { "/Create", "/TN", TaskName, "/TR", command, "/SC", "ONLOGON", "/RL", "LIMITED", "/F" }) start.ArgumentList.Add(a);
        }
        var oldRemoved = RemoveOldTask();
        using var process = Process.Start(start)!;
        var said = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (uninstall && oldRemoved && process.ExitCode != 0) { log.WriteLine($"The task \"{OldTaskName}\" is removed."); return 0; }
        log.WriteLine(said);
        if (process.ExitCode == 0) log.WriteLine(uninstall ? $"The task \"{TaskName}\" is removed." : $"The agent starts by itself when you sign in to Windows (task \"{TaskName}\"). Start it now with the same command, or sign out and in.");
        return process.ExitCode;
    }

    private static bool RemoveOldTask()
    {
        var start = new ProcessStartInfo("schtasks.exe") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in new[] { "/Delete", "/TN", OldTaskName, "/F" }) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        process.StandardOutput.ReadToEnd(); process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0;
    }
}
