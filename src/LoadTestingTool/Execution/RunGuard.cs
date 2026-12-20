using System.Collections.Concurrent;
using LoadTestingTool.Domain;

namespace LoadTestingTool.Execution;

/// <summary>
/// Keeps a run within what the PC can take, for every testcase and environment of the run together:
/// at most <see cref="Limit"/> rows at a time (the safe number of the run check), and the live guard: while memory or the processors are nearly full,
/// no new row starts (the rows already running go on). One row always may run, so the guard can slow a run down but never stop it.
/// </summary>
public static class RunGuard
{
    private static SemaphoreSlim? _slots;
    private static int _active, _peakActive, _pauses;
    private static long _startUsedMb, _peakUsedMb, _totalMb;
    private static Timer? _sampler;
    private static readonly ConcurrentQueue<double> CpuSamples = new();
    private static volatile bool _tight;
    private static string _tightWhy = string.Empty;
    private static Action<string>? _note;
    private static readonly object Sync = new();

    /// <summary>The most rows at a time for the whole run (0 = no limit).</summary>
    public static int Limit { get; private set; }
    /// <summary>True while the live guard watches memory and processors.</summary>
    public static bool Watching { get; private set; }
    /// <summary>Free memory below this share of all memory stops new rows.</summary>
    public const double LowMemory = 0.10;
    /// <summary>Processors this busy (percent) in every one of the last <see cref="BusySamples"/> seconds stop new rows.</summary>
    public const double BusyCpu = 95;
    public const int BusySamples = 5;

    public static int Active => Volatile.Read(ref _active);
    public static int PeakActive => Volatile.Read(ref _peakActive);
    public static int Pauses => Volatile.Read(ref _pauses);
    public static long AddedMb => Math.Max(0, Interlocked.Read(ref _peakUsedMb) - Interlocked.Read(ref _startUsedMb));

    /// <summary>Starts the guard for a run. <paramref name="limit"/> 0: no limit on rows; <paramref name="watch"/>: pause new rows while the PC is nearly full. <paramref name="note"/> gets one line when the guard pauses.</summary>
    public static void Start(int limit, bool watch, Action<string>? note = null, int sampleMs = 1000)
    {
        lock (Sync)
        {
            Stop();
            Limit = Math.Max(0, limit);
            _slots = Limit > 0 ? new SemaphoreSlim(Limit, Limit) : null;
            _active = 0; _peakActive = 0; _pauses = 0; _tight = false; _note = note;
            while (CpuSamples.TryDequeue(out _)) { }
            var pc = PcMeter.Measure();
            _startUsedMb = pc.UsedMb; _peakUsedMb = pc.UsedMb; _totalMb = pc.TotalMb;
            Watching = watch;
            _sampler = new Timer(_ => Sample(), null, sampleMs, sampleMs);
        }
    }

    public static void Stop()
    {
        lock (Sync) { _sampler?.Dispose(); _sampler = null; Watching = false; _tight = false; _slots = null; Limit = 0; }
    }

    /// <summary>Takes one measurement (the timer calls it every second; tests call it directly).</summary>
    public static void Sample()
    {
        PcInfo pc;
        try { pc = PcMeter.Measure(); } catch (Exception) { return; }
        if (pc.UsedMb > Interlocked.Read(ref _peakUsedMb)) Interlocked.Exchange(ref _peakUsedMb, pc.UsedMb);
        CpuSamples.Enqueue(pc.CpuBusy);
        while (CpuSamples.Count > BusySamples && CpuSamples.TryDequeue(out _)) { }
        var lowMemory = pc.TotalMb > 0 && pc.FreeMb < LowMemory * pc.TotalMb;
        var busy = CpuSamples.Count >= BusySamples && CpuSamples.All(c => c >= BusyCpu);
        _tightWhy = lowMemory ? $"free memory {PcInfo.Gb(pc.FreeMb)} GB of {PcInfo.Gb(pc.TotalMb)} GB" : busy ? $"processors {pc.CpuBusy:0}% busy for {BusySamples} s" : string.Empty;
        _tight = Watching && (lowMemory || busy);
    }

    /// <summary>A row asks to start: it waits for a free place (the limit) and, while the PC is nearly full and other rows run, for the PC to have room. Dispose the result when the row ends.</summary>
    public static async Task<IDisposable> EnterRowAsync(CancellationToken token)
    {
        var slots = _slots;
        if (slots is not null) await slots.WaitAsync(token);
        try
        {
            var paused = false;
            while (_tight && Active > 0)
            {
                if (!paused) { paused = true; Interlocked.Increment(ref _pauses); _note?.Invoke($"Run guard: a new row waits, the PC is nearly full ({_tightWhy}); {Active} row(s) are running and it starts when there is room. Response times measured now may show this PC's load, not the server's."); }
                await Task.Delay(500, token);
            }
        }
        catch { slots?.Release(); throw; }
        var now = Interlocked.Increment(ref _active);
        int peak;
        while (now > (peak = Volatile.Read(ref _peakActive)) && Interlocked.CompareExchange(ref _peakActive, now, peak) != peak) { }
        return new Leave(slots);
    }

    private sealed class Leave(SemaphoreSlim? slots) : IDisposable
    {
        private int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0) return;
            Interlocked.Decrement(ref _active);
            slots?.Release();
        }
    }
}

/// <summary>
/// Steps that need the screen or a person run one row at a time, while the other steps of the rows go on in parallel:
/// a Desktop step on this PC (one mouse, one keyboard), a Browser step with Step through (one person pressing Next), and visible browser windows (a few at a time, <see cref="WindowLimit"/>).
/// The queues are shared by all testcases and environments of the run.
/// </summary>
public static class StepQueue
{
    private static readonly SemaphoreSlim DesktopTurn = new(1, 1);
    private static readonly SemaphoreSlim SteppingTurn = new(1, 1);
    private static SemaphoreSlim _windows = new(RunSafety.DefaultWindowLimit, RunSafety.DefaultWindowLimit);
    private static int _windowLimit = RunSafety.DefaultWindowLimit;
    private static readonly ConcurrentDictionary<string, int> WaitedSteps = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Visible browser windows working at the same time (0 = no limit).</summary>
    public static int WindowLimit
    {
        get => _windowLimit;
        set { _windowLimit = Math.Max(0, value); _windows = new SemaphoreSlim(Math.Max(1, _windowLimit), Math.Max(1, _windowLimit)); }
    }

    /// <summary>Steps that waited for their turn in this run, with how many times.</summary>
    public static IReadOnlyDictionary<string, int> Waited => WaitedSteps;
    public static void Reset() => WaitedSteps.Clear();

    /// <summary>Waits until the step may run (at once when it needs no turn). Dispose the result when the step ends.</summary>
    public static async Task<IDisposable> WaitTurnAsync(RequestStep step, Action<string>? log, CancellationToken token)
    {
        if (step.StepType is not (StepType.Browser or StepType.Desktop)) return Nothing.Instance;
        var load = RunSafety.Classify(step);
        var (gate, why) = load switch
        {
            StepLoad.Desktop => (DesktopTurn, "a Desktop step uses this PC's mouse and keyboard, so one row at a time"),
            StepLoad.Stepping => (SteppingTurn, "Step through waits for you, so one row at a time"),
            StepLoad.BrowserVisible when _windowLimit > 0 => (_windows, $"at most {_windowLimit} browser windows at a time"),
            _ => ((SemaphoreSlim?)null, ""),
        };
        if (gate is null) return Nothing.Instance;
        if (gate.CurrentCount == 0)
        {
            WaitedSteps.AddOrUpdate(step.StepName, 1, (_, n) => n + 1);
            log?.Invoke($"QUEUE WAIT | step={step.StepName} | waits for its turn: {why}");
        }
        await gate.WaitAsync(token);
        return new Turn(gate);
    }

    private sealed class Turn(SemaphoreSlim gate) : IDisposable
    {
        private int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) gate.Release(); }
    }

    private sealed class Nothing : IDisposable { public static readonly Nothing Instance = new(); public void Dispose() { } }
}
