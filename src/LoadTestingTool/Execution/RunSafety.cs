using System.Runtime.InteropServices;
using System.Text.Json;
using LoadTestingTool.Domain;

namespace LoadTestingTool.Execution;

/// <summary>What a step asks of the PC while one row runs it, from its type and settings.</summary>
public enum StepLoad
{
    /// <summary>HTTP, GraphQL, SQL, File, Call, Poll, Mail, WebSocket, FileServer, Queue, manual and control steps: little memory, the network decides the speed.</summary>
    Light,
    /// <summary>Script and WebFlow steps, a desktop step on a hidden desktop or on an agent.</summary>
    Medium,
    /// <summary>A lite browser: rows share one browser process, each row has its own context.</summary>
    BrowserLite,
    /// <summary>A browser of its own with no window.</summary>
    BrowserHeadless,
    /// <summary>A browser window on the screen; only a few at a time are useful.</summary>
    BrowserVisible,
    /// <summary>Step through: the person presses Next, so only one row at a time.</summary>
    Stepping,
    /// <summary>A desktop step on this PC's screen: one mouse and one keyboard, so one row at a time.</summary>
    Desktop,
}

/// <summary>The PC as measured now: cores, memory (MB) and how busy the processors are (0–100).</summary>
public sealed record PcInfo(int Cores, long TotalMb, long FreeMb, double CpuBusy)
{
    public long UsedMb => Math.Max(0, TotalMb - FreeMb);
    public override string ToString() => $"{Cores} cores, {Gb(TotalMb)} GB memory ({Gb(FreeMb)} GB free)";
    internal static string Gb(long mb) => (mb / 1024.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>One testcase in one environment as the run will start it.</summary>
public sealed record PlannedWork(string Testcase, string Environment, IReadOnlyList<RequestStep> Steps, int Rows, int Iterations, int MaxParallelRows, bool Sequential)
{
    /// <summary>How many rows of it run at the same time.</summary>
    public int Concurrent => Sequential ? 1 : Math.Max(1, Math.Min(Math.Clamp(MaxParallelRows, 1, 100), Math.Max(1, Rows) * Math.Max(1, Iterations)));
}

/// <summary>What the run check found: how many rows want to run at once, how many the PC can take, and which steps run one row at a time.</summary>
public sealed record SafetyAdvice(
    int Wanted, int SafeRows, StepLoad Heaviest, string HeaviestStep, double MbPerRow,
    int VisibleWindows, IReadOnlyList<string> VisibleSteps, IReadOnlyList<string> QueuedSteps, PcInfo Pc)
{
    /// <summary>More rows want to run at once than the PC can take.</summary>
    public bool TooMany => Wanted > SafeRows;
    /// <summary>More browser windows want to open at once than the window limit.</summary>
    public bool TooManyWindows(int windowLimit) => windowLimit > 0 && VisibleWindows > windowLimit;
    public bool NeedsChoice(int windowLimit) => TooMany || TooManyWindows(windowLimit);

    /// <summary>One line for the log and the console.</summary>
    public string Summary => $"Run safety: {Pc}; {Wanted} row(s) at a time wanted, safe {SafeRows} (heaviest: {HeaviestStep} {RunSafety.Describe(Heaviest)}, about {MbPerRow:0} MB a row)";
}

/// <summary>
/// The run check: sorts the steps by what they ask of the PC, measures the PC and works out how many rows may run at once without running out of memory or processor.
/// Steps that need the screen or a person (Desktop, Step through) are not limited here: they wait their turn in <see cref="StepQueue"/>.
/// </summary>
public static class RunSafety
{
    /// <summary>Browser windows that may be open and working at the same time (0 = no limit).</summary>
    public const int DefaultWindowLimit = 4;

    /// <summary>Memory left free for Windows and other programs: this share of all memory.</summary>
    public const double Reserve = 0.25;

    public static StepLoad Classify(RequestStep step)
    {
        if (!step.Enabled) return StepLoad.Light;
        try
        {
            switch (step.StepType)
            {
                case StepType.Browser:
                {
                    var o = StepConfig.Read<BrowserStepOptions>(step);
                    var stepping = o.StepThrough.Trim().Length > 0 && !o.StepThrough.Trim().Equals("no", StringComparison.OrdinalIgnoreCase);
                    if (stepping && !BrowserSessions.HeadlessWins(step, o)) return StepLoad.Stepping;
                    if (o.Window.Trim().Equals("visible", StringComparison.OrdinalIgnoreCase)) return StepLoad.BrowserVisible;
                    return o.LiteBrowser.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase) ? StepLoad.BrowserLite : StepLoad.BrowserHeadless;
                }
                case StepType.Desktop:
                {
                    var o = StepConfig.Read<DesktopStepOptions>(step);
                    var thisPc = o.RunOn.Trim().Length == 0 || o.RunOn.Trim().Equals("this pc", StringComparison.OrdinalIgnoreCase);
                    var hidden = o.Window.Trim().Equals("hidden desktop", StringComparison.OrdinalIgnoreCase);
                    return thisPc && !hidden ? StepLoad.Desktop : StepLoad.Medium;
                }
                case StepType.Script: case StepType.Program: case StepType.WebFlow: return StepLoad.Medium;
                default: return StepLoad.Light;
            }
        }
        catch (Exception) when (step.StepType == StepType.Browser) { return StepLoad.BrowserHeadless; }   // settings with _column_ values that only a row fills: count it as a browser
        catch (Exception) { return StepLoad.Light; }
    }

    public static string Describe(StepLoad load) => load switch
    {
        StepLoad.BrowserHeadless => "(headless browser)",
        StepLoad.BrowserLite => "(lite browser)",
        StepLoad.BrowserVisible => "(visible browser)",
        StepLoad.Stepping => "(step through)",
        StepLoad.Desktop => "(desktop on this PC)",
        StepLoad.Medium => "(script / web flow)",
        _ => "(HTTP, SQL and other light steps)",
    };

    /// <summary>A first guess of the memory (MB) and processor share one row needs while it runs a step of this kind. <see cref="PcProfile"/> replaces the memory guess with what was measured on this PC.</summary>
    public static (double Mb, double Cores) DefaultCost(StepLoad load) => load switch
    {
        StepLoad.BrowserHeadless => (250, 0.5),
        StepLoad.BrowserLite => (80, 0.25),
        StepLoad.BrowserVisible or StepLoad.Stepping => (350, 0.7),
        StepLoad.Desktop => (100, 0.3),
        StepLoad.Medium => (40, 0.1),
        _ => (5, 0.02),
    };

    public static (double Mb, double Cores) Cost(StepLoad load, PcProfile? profile)
    {
        var (mb, cores) = DefaultCost(load);
        return (profile?.MbPerRow(load) ?? mb, cores);
    }

    /// <summary>The check for a whole run. <paramref name="together"/>: the testcases and environments run at the same time (RunEnvironmentsParallel); otherwise one after another.</summary>
    public static SafetyAdvice Plan(IReadOnlyList<PlannedWork> work, bool together, PcInfo pc, PcProfile? profile = null)
    {
        var heaviest = StepLoad.Light; var heaviestStep = "-"; var heaviestMb = DefaultCost(StepLoad.Light).Mb; var heaviestCores = DefaultCost(StepLoad.Light).Cores;
        var visible = new List<string>(); var queued = new List<string>();
        var wanted = 0; var windows = 0;
        foreach (var item in work)
        {
            var hasWindow = false;
            foreach (var step in item.Steps.Where(s => s.Enabled))
            {
                var load = Classify(step);
                var (mb, cores) = Cost(load, profile);
                if (load is StepLoad.Desktop or StepLoad.Stepping) { if (!queued.Contains(step.StepName)) queued.Add(step.StepName); continue; }   // they wait their turn, one row at a time
                if (load == StepLoad.BrowserVisible) { hasWindow = true; if (!visible.Contains(step.StepName)) visible.Add(step.StepName); }
                if (mb > heaviestMb) { heaviest = load; heaviestStep = step.StepName; heaviestMb = mb; heaviestCores = cores; }
            }
            wanted = together ? wanted + item.Concurrent : Math.Max(wanted, item.Concurrent);
            if (hasWindow) windows = together ? windows + item.Concurrent : Math.Max(windows, item.Concurrent);
        }
        wanted = Math.Max(1, wanted);
        var usable = pc.FreeMb - Reserve * pc.TotalMb;
        var byMemory = usable <= 0 ? 1 : (int)Math.Floor(usable / heaviestMb);
        var byCpu = (int)Math.Floor(pc.Cores / heaviestCores);
        var safe = Math.Clamp(Math.Min(byMemory, byCpu), 1, Math.Max(wanted, 1));
        if (heaviest == StepLoad.Light) safe = Math.Max(safe, Math.Min(wanted, 100));   // light steps: the network sets the pace, not the PC
        return new SafetyAdvice(wanted, safe, heaviest, heaviestStep, heaviestMb, windows, visible, queued, pc);
    }

    /// <summary>Run safety setting: ask (the app asks before a run that needs a choice), auto (the safe choice is made and logged), off (no limit, no guard).</summary>
    public static string NormalizeMode(string? mode) => (mode ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "off" or "no" or "false" or "none" => "off",
        "auto" or "automatic" => "auto",
        "ask" => "ask",
        _ => "auto",
    };
}

/// <summary>Measures the PC: cores, total and free memory, and how busy the processors are (between two calls of <see cref="Measure"/>).</summary>
public static class PcMeter
{
    /// <summary>Tests put a fixed PC here.</summary>
    public static Func<PcInfo>? Override { get; set; }

    private static (ulong Idle, ulong Total)? _lastCpu;
    private static readonly object Sync = new();

    public static PcInfo Measure()
    {
        if (Override is { } fake) return fake();
        var (total, free) = Memory();
        return new PcInfo(Environment.ProcessorCount, total, free, CpuBusy());
    }

    private static (long TotalMb, long FreeMb) Memory()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
                if (GlobalMemoryStatusEx(ref status)) return ((long)(status.TotalPhys / 1048576), (long)(status.AvailPhys / 1048576));
            }
            else if (File.Exists("/proc/meminfo"))
            {
                long total = 0, available = 0;
                foreach (var line in File.ReadLines("/proc/meminfo"))
                {
                    if (line.StartsWith("MemTotal:", StringComparison.Ordinal)) total = Kb(line);
                    else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal)) available = Kb(line);
                }
                if (total > 0) return (total / 1024, available / 1024);
            }
        }
        catch (Exception) { }
        var gc = GC.GetGCMemoryInfo();
        var all = gc.TotalAvailableMemoryBytes / 1048576;
        return (all, Math.Max(0, all - gc.MemoryLoadBytes / 1048576));
        static long Kb(string line) => long.TryParse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1], out var v) ? v : 0;
    }

    /// <summary>Busy share (0–100) of all processors since the last call; 0 on the first call.</summary>
    private static double CpuBusy()
    {
        (ulong Idle, ulong Total)? now = null;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (GetSystemTimes(out var idle, out var kernel, out var user)) now = (idle, kernel + user);   // kernel time includes idle time
            }
            else if (File.Exists("/proc/stat"))
            {
                var parts = File.ReadLines("/proc/stat").First().Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(ulong.Parse).ToArray();
                now = (parts[3] + (parts.Length > 4 ? parts[4] : 0), parts.Aggregate(0UL, (a, b) => a + b));
            }
        }
        catch (Exception) { }
        if (now is null) return 0;
        lock (Sync)
        {
            var before = _lastCpu; _lastCpu = now;
            if (before is null || now.Value.Total <= before.Value.Total) return 0;
            var total = now.Value.Total - before.Value.Total; var idle = now.Value.Idle - before.Value.Idle;
            return Math.Clamp(100.0 * (total - Math.Min(idle, total)) / total, 0, 100);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length; public uint MemoryLoad; public ulong TotalPhys; public ulong AvailPhys; public ulong TotalPageFile; public ulong AvailPageFile; public ulong TotalVirtual; public ulong AvailVirtual; public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
}

/// <summary>What runs on this PC really used: the memory one row of each kind took, measured at the end of runs and kept in a file of this PC.</summary>
public sealed class PcProfile
{
    public Dictionary<string, double> RowMb { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> Runs { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static string FilePath { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TSLoadTestingTool", "pc-profile.json");

    public double? MbPerRow(StepLoad load) => RowMb.TryGetValue(load.ToString(), out var mb) && mb > 0 ? mb : null;

    public static PcProfile Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<PcProfile>(File.ReadAllText(FilePath)) ?? new() : new(); }
        catch (Exception) { return new(); }
    }

    public void Save()
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!); File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception) { }
    }

    /// <summary>A run with fewer rows at a time teaches nothing: the start-up memory of the browser and the runner, shared by a few rows, looks like a very heavy row.</summary>
    public const int MinRowsToLearn = 5;

    /// <summary>Takes in one run's measurement: the memory the run added at its peak, shared by the rows that ran then. Only browser kinds are learned (light steps are too small to measure);
    /// the value stays between a third and four times the first guess, and each run moves it half way. Returns the new value, or null when nothing was learned.</summary>
    public double? Learn(StepLoad load, long addedMb, int rows)
    {
        if (load is not (StepLoad.BrowserHeadless or StepLoad.BrowserLite or StepLoad.BrowserVisible) || rows < MinRowsToLearn || addedMb <= 0) return null;
        var guess = RunSafety.DefaultCost(load).Mb;
        var measured = Math.Clamp((double)addedMb / rows, guess / 3, guess * 4);
        var key = load.ToString();
        var value = RowMb.TryGetValue(key, out var old) && old > 0 ? (old + measured) / 2 : measured;
        RowMb[key] = Math.Round(value);
        Runs[key] = Runs.GetValueOrDefault(key) + 1;
        return RowMb[key];
    }
}

/// <summary>Starts and ends the run check for one run of the runner: the safe limit, the live guard, the queues, the notes in the Overview, and what this PC learned.</summary>
public static class RunSafetyRun
{
    /// <param name="mode">ask, auto or off (the runner cannot ask, so ask works as auto).</param>
    /// <param name="safeRows">Chosen in the app's run check: the rows at a time (0 = no limit). Null: the runner works it out.</param>
    /// <param name="issue">(severity, text) for the run's issues: Info or Warning.</param>
    public static SafetyAdvice? Begin(string? mode, int? safeRows, int windowLimit, IReadOnlyList<PlannedWork> work, bool together, Action<string, string> issue, Action<string> console)
    {
        mode = RunSafety.NormalizeMode(mode);
        StepQueue.Reset();
        if (mode == "off")
        {
            StepQueue.WindowLimit = 0;
            RunGuard.Start(0, watch: false);
            console("Run safety: off (no row limit, no guard; Desktop and Step through still wait their turn)");
            return null;
        }
        StepQueue.WindowLimit = windowLimit;
        var advice = RunSafety.Plan(work, together, PcMeter.Measure(), PcProfile.Load());
        var limit = safeRows ?? (advice.TooMany ? advice.SafeRows : 0);
        var warned = 0;
        RunGuard.Start(limit, watch: true, note: text =>
        {
            if (Interlocked.Increment(ref warned) == 1) issue("Warning", text);   // the first pause goes to the Overview, the rest only to the console
            console(text);
        });
        console(advice.Summary);
        if (limit > 0 && limit < advice.Wanted)
            issue("Info", $"Run safety: {limit} row(s) at a time instead of {advice.Wanted}, so this PC ({advice.Pc}) does not run out of memory; the heaviest step is {advice.HeaviestStep} {RunSafety.Describe(advice.Heaviest)}, about {advice.MbPerRow:0} MB a row.");
        else if (safeRows is 0 && advice.TooMany)
            issue("Info", $"Run safety: {advice.Wanted} row(s) at a time as chosen (safe for this PC: {advice.SafeRows}); the run guard holds new rows back if the PC gets full.");
        if (advice.QueuedSteps.Count > 0 && advice.Wanted > 1)
            console($"Run safety: {string.Join(", ", advice.QueuedSteps)} run one row at a time (the other steps of the rows run in parallel).");
        return advice;
    }

    public static void End(SafetyAdvice? advice, Action<string, string> issue, Action<string> console)
    {
        var peak = RunGuard.PeakActive; var added = RunGuard.AddedMb; var pauses = RunGuard.Pauses;
        RunGuard.Stop();
        if (StepQueue.Waited.Count > 0)
            issue("Info", $"Run safety: these steps waited for their turn (one row at a time, or a few browser windows at a time): {string.Join(", ", StepQueue.Waited.Select(p => $"{p.Key} ({p.Value}×)"))}.");
        if (pauses > 0)
            console($"Run guard: new rows waited {pauses} time(s) because the PC was nearly full.");
        if (advice is null) return;
        var profile = PcProfile.Load();
        if (profile.Learn(advice.Heaviest, added, peak) is { } learned)
        {
            profile.Save();
            console($"Run safety: this PC used about {learned:0} MB a row for {RunSafety.Describe(advice.Heaviest)} (next run check uses it).");
        }
    }
}
