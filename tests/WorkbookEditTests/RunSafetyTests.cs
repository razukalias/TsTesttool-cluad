using ClosedXML.Excel;
using LoadTestingTool.Domain;
using LoadTestingTool.Excel;
using LoadTestingTool.Execution;
using LoadTestingTool.MockServer;
using Xunit;

namespace WorkbookEditTests;

[CollectionDefinition("RunGuard", DisableParallelization = true)]
public sealed class RunGuardCollection;

/// <summary>The run check: which steps are heavy, how many rows this PC can take, the queues for Desktop and Step through, and the live guard.</summary>
[Collection("RunGuard")]
public sealed class RunSafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"safety-{Guid.NewGuid():N}");

    public RunSafetyTests()
    {
        Directory.CreateDirectory(_root);
        PcProfile.FilePath = Path.Combine(_root, "pc-profile.json");
    }

    public void Dispose()
    {
        PcMeter.Override = null; RunGuard.Stop(); StepQueue.WindowLimit = RunSafety.DefaultWindowLimit; StepQueue.Reset(); StepConfig.ForceBrowserWindow = null;
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private static RequestStep Step(string name, StepType type, string config = "{}", bool enabled = true) => new() { StepName = name, StepType = type, StepConfig = config, Enabled = enabled };
    private static readonly PcInfo Pc8 = new(8, 16384, 9216, 10);   // 8 cores, 16 GB, 9 GB free

    [Fact]
    public void Steps_are_sorted_by_what_they_ask_of_the_PC()
    {
        Assert.Equal(StepLoad.BrowserHeadless, RunSafety.Classify(Step("b", StepType.Browser)));
        Assert.Equal(StepLoad.BrowserVisible, RunSafety.Classify(Step("b", StepType.Browser, """{"Window":"visible"}""")));
        Assert.Equal(StepLoad.Stepping, RunSafety.Classify(Step("b", StepType.Browser, """{"Window":"visible","StepThrough":"yes"}""")));
        Assert.Equal(StepLoad.Stepping, RunSafety.Classify(Step("b", StepType.Browser, """{"StepThrough":"asserts only"}""")));
        Assert.Equal(StepLoad.BrowserHeadless, RunSafety.Classify(Step("b", StepType.Browser, """{"Window":"headless","StepThrough":"yes"}""")));   // headless wins over stepping
        Assert.Equal(StepLoad.BrowserLite, RunSafety.Classify(Step("b", StepType.Browser, """{"LiteBrowser":"yes"}""")));
        Assert.Equal(StepLoad.Desktop, RunSafety.Classify(Step("d", StepType.Desktop)));
        Assert.Equal(StepLoad.Medium, RunSafety.Classify(Step("d", StepType.Desktop, """{"Window":"hidden desktop"}""")));
        Assert.Equal(StepLoad.Medium, RunSafety.Classify(Step("d", StepType.Desktop, """{"RunOn":"testpc2"}""")));
        Assert.Equal(StepLoad.Light, RunSafety.Classify(Step("h", StepType.Http)));
        Assert.Equal(StepLoad.Medium, RunSafety.Classify(Step("s", StepType.Script)));
    }

    [Fact]
    public void Forty_headless_browser_rows_are_too_many_for_an_8_core_16_GB_PC()
    {
        var work = new[] { new PlannedWork("Login", "", [Step("Get", StepType.Http), Step("Browser1", StepType.Browser)], Rows: 40, Iterations: 1, MaxParallelRows: 100, Sequential: false) };
        var advice = RunSafety.Plan(work, together: false, Pc8);
        Assert.Equal(40, advice.Wanted);
        // memory: (9216 − 25 % of 16384) / 250 = 20; processors: 8 / 0.5 = 16
        Assert.Equal(16, advice.SafeRows);
        Assert.True(advice.TooMany);
        Assert.Equal("Browser1", advice.HeaviestStep);
        Assert.Contains("8 cores, 16.0 GB memory (9.0 GB free)", advice.Summary);
    }

    [Fact]
    public void Light_steps_are_never_held_back_and_desktop_steps_are_queued_not_counted()
    {
        var work = new[] { new PlannedWork("Api", "", [Step("Get", StepType.Http), Step("Desk1", StepType.Desktop), Step("Step1", StepType.Browser, """{"StepThrough":"yes"}""")], 60, 1, 100, false) };
        var advice = RunSafety.Plan(work, false, new PcInfo(2, 4096, 1024, 50));
        Assert.Equal(60, advice.SafeRows);
        Assert.False(advice.TooMany);
        Assert.Equal(["Desk1", "Step1"], advice.QueuedSteps);
    }

    [Fact]
    public void Environments_in_parallel_add_up_and_visible_windows_are_counted()
    {
        IReadOnlyList<RequestStep> steps = [Step("Browser1", StepType.Browser, """{"Window":"visible"}""")];
        var work = new[] { new PlannedWork("A", "qa", steps, 6, 1, 100, false), new PlannedWork("A", "staging", steps, 6, 1, 100, false) };
        var together = RunSafety.Plan(work, together: true, Pc8);
        Assert.Equal(12, together.Wanted);
        Assert.Equal(12, together.VisibleWindows);
        Assert.True(together.TooManyWindows(4));
        Assert.Equal(["Browser1"], together.VisibleSteps);
        var oneAfterTheOther = RunSafety.Plan(work, together: false, Pc8);
        Assert.Equal(6, oneAfterTheOther.Wanted);
        var sequential = RunSafety.Plan([new PlannedWork("A", "", steps, 6, 3, 100, true)], false, Pc8);
        Assert.Equal(1, sequential.Wanted);
        Assert.False(sequential.TooManyWindows(4));
    }

    [Fact]
    public void A_PC_short_of_memory_still_gets_one_row()
    {
        var advice = RunSafety.Plan([new PlannedWork("A", "", [Step("B", StepType.Browser)], 10, 1, 100, false)], false, new PcInfo(4, 8192, 1500, 0));
        Assert.Equal(1, advice.SafeRows);
    }

    [Fact]
    public void What_a_run_measured_replaces_the_guess_half_way_and_within_limits()
    {
        var profile = new PcProfile();
        Assert.Null(profile.Learn(StepLoad.Light, 500, 10));   // light steps are not learned
        Assert.Null(profile.Learn(StepLoad.BrowserHeadless, 500, 1));   // one row says too little
        Assert.Null(profile.Learn(StepLoad.BrowserHeadless, 2000, 2));   // a small run (an example) is mostly start-up memory
        Assert.Equal(150, profile.Learn(StepLoad.BrowserHeadless, 1500, 10));
        Assert.Equal(575, profile.Learn(StepLoad.BrowserHeadless, 100_000, 10));   // capped at 4 × 250, then half way: (150 + 1000) / 2
        profile.Save();
        Assert.Equal(575, PcProfile.Load().MbPerRow(StepLoad.BrowserHeadless));
        var advice = RunSafety.Plan([new PlannedWork("A", "", [Step("B", StepType.Browser)], 40, 1, 100, false)], false, Pc8, PcProfile.Load());
        Assert.Equal(8, advice.SafeRows);   // (9216 − 4096) / 575 = 8
    }

    [Fact]
    public void A_forced_headless_window_makes_a_visible_step_headless_for_the_run()
    {
        var step = Step("b", StepType.Browser, """{"window":"visible","SlowMoMs":10}""");
        StepConfig.ForceBrowserWindow = "headless";
        Assert.Equal(StepLoad.BrowserHeadless, RunSafety.Classify(step));
        Assert.Equal(10, StepConfig.Read<BrowserStepOptions>(step).SlowMoMs);
        StepConfig.ForceBrowserWindow = null;
        Assert.Equal(StepLoad.BrowserVisible, RunSafety.Classify(step));
    }

    [Fact]
    public async Task Desktop_steps_take_turns_and_the_waits_are_counted()
    {
        StepQueue.Reset();
        var desk = Step("Desk1", StepType.Desktop);
        var first = await StepQueue.WaitTurnAsync(desk, null, CancellationToken.None);
        var second = StepQueue.WaitTurnAsync(desk, null, CancellationToken.None);
        await Task.Delay(100);
        Assert.False(second.IsCompleted);
        var http = await StepQueue.WaitTurnAsync(Step("Get", StepType.Http), null, CancellationToken.None);   // other steps do not wait
        http.Dispose();
        first.Dispose();
        (await second.WaitAsync(TimeSpan.FromSeconds(2))).Dispose();
        Assert.Equal(1, StepQueue.Waited["Desk1"]);
    }

    [Fact]
    public async Task Visible_windows_wait_beyond_the_window_limit()
    {
        StepQueue.WindowLimit = 2;
        var visible = Step("Browser1", StepType.Browser, """{"Window":"visible"}""");
        var a = await StepQueue.WaitTurnAsync(visible, null, CancellationToken.None);
        var b = await StepQueue.WaitTurnAsync(visible, null, CancellationToken.None);
        var c = StepQueue.WaitTurnAsync(visible, null, CancellationToken.None);
        await Task.Delay(100);
        Assert.False(c.IsCompleted);
        a.Dispose();
        (await c.WaitAsync(TimeSpan.FromSeconds(2))).Dispose(); b.Dispose();
        StepQueue.WindowLimit = 0;
        var free = new[] { await StepQueue.WaitTurnAsync(visible, null, CancellationToken.None), await StepQueue.WaitTurnAsync(visible, null, CancellationToken.None), await StepQueue.WaitTurnAsync(visible, null, CancellationToken.None) };
        foreach (var turn in free) turn.Dispose();
    }

    [Fact]
    public async Task The_guard_holds_new_rows_while_memory_is_nearly_full_but_never_the_only_row()
    {
        var free = 8000L;
        PcMeter.Override = () => new PcInfo(4, 16000, Interlocked.Read(ref free), 20);
        var notes = new List<string>();
        RunGuard.Start(0, watch: true, note: notes.Add, sampleMs: 60_000);
        Interlocked.Exchange(ref free, 900);   // below 10 %
        RunGuard.Sample();
        var only = await RunGuard.EnterRowAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));   // nothing runs: it starts anyway
        var next = RunGuard.EnterRowAsync(CancellationToken.None);
        await Task.Delay(700);
        Assert.False(next.IsCompleted);
        Assert.Single(notes);
        Assert.Contains("nearly full", notes[0]);
        Interlocked.Exchange(ref free, 6000);
        RunGuard.Sample();
        (await next.WaitAsync(TimeSpan.FromSeconds(3))).Dispose();
        only.Dispose();
        Assert.Equal(1, RunGuard.Pauses);
        Assert.Equal(2, RunGuard.PeakActive);
        Assert.Equal(7100, RunGuard.AddedMb);   // used went from 8000 to 15100
    }

    [Fact]
    public async Task Busy_processors_hold_new_rows_only_after_several_busy_seconds()
    {
        var cpu = 99.0;
        PcMeter.Override = () => new PcInfo(4, 16000, 8000, cpu);
        RunGuard.Start(0, watch: true, sampleMs: 60_000);
        var running = await RunGuard.EnterRowAsync(CancellationToken.None);
        for (var i = 0; i < RunGuard.BusySamples - 1; i++) RunGuard.Sample();
        (await RunGuard.EnterRowAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(1))).Dispose();   // 4 busy seconds: not yet
        RunGuard.Sample();
        var held = RunGuard.EnterRowAsync(CancellationToken.None);
        await Task.Delay(700);
        Assert.False(held.IsCompleted);
        cpu = 40; RunGuard.Sample();
        (await held.WaitAsync(TimeSpan.FromSeconds(3))).Dispose();
        running.Dispose();
    }

    [Fact]
    public void Off_sets_no_limit_and_auto_limits_to_the_safe_number_with_a_note()
    {
        PcMeter.Override = () => Pc8;
        var issues = new List<(string, string)>();
        IReadOnlyList<PlannedWork> work = [new PlannedWork("Login", "", [Step("Browser1", StepType.Browser)], 40, 1, 100, false)];
        Assert.Null(RunSafetyRun.Begin("off", null, 4, work, false, (s, t) => issues.Add((s, t)), _ => { }));
        Assert.Equal(0, RunGuard.Limit);
        Assert.False(RunGuard.Watching);
        Assert.Equal(0, StepQueue.WindowLimit);
        var advice = RunSafetyRun.Begin("ask", null, 4, work, false, (s, t) => issues.Add((s, t)), _ => { });   // the runner cannot ask: ask works as auto
        Assert.NotNull(advice);
        Assert.Equal(16, RunGuard.Limit);
        Assert.True(RunGuard.Watching);
        var note = Assert.Single(issues);
        Assert.Equal("Info", note.Item1);
        Assert.Contains("16 row(s) at a time instead of 40", note.Item2);
        RunSafetyRun.Begin("auto", 0, 4, work, false, (s, t) => issues.Add((s, t)), _ => { });   // "keep 40 anyway" in the app
        Assert.Equal(0, RunGuard.Limit);
        Assert.Contains("as chosen", issues[^1].Item2);
        RunSafetyRun.End(advice, (s, t) => issues.Add((s, t)), _ => { });
        Assert.Equal(0, RunGuard.Limit);
    }

    [Fact]
    public async Task The_runner_starts_no_more_rows_at_a_time_than_the_limit()
    {
        var port = MockServerHost.FreePort();
        using var host = new MockServerHost(new MockServerConfig { Name = "t", Port = port, Routes = [new MockRoute { Method = "GET", Path = "/slow", Response = new MockResponse { Body = "{}", DelayMs = 400 } }] });
        host.Start();
        Directory.CreateDirectory(Path.Combine(_root, "Templates"));
        File.WriteAllText(Path.Combine(_root, "Templates", "empty.json"), "{}");
        var path = Path.Combine(_root, "w.xlsx");
        using (var book = new XLWorkbook())
        {
            string[] header = ["testcaseindex", "testcase", "stepname", "steptype", "templetsource", "targetUrl", "verb", "contenttype", "expectedstatus", "stoponfailure", "enabled", "timeout", "stage"];
            object[] values = [1, "case1", "Slow", "HTTP", "empty.json", $"http://127.0.0.1:{port}/slow", "GET", "json", "", true, true, 30, "Test"];
            var config = book.AddWorksheet("config");
            for (var c = 0; c < header.Length; c++) { config.Cell(1, c + 1).Value = header[c]; config.Cell(2, c + 1).Value = XLCellValue.FromObject(values[c]); }
            foreach (var name in new[] { "request", "response" })
            {
                var sheet = book.AddWorksheet(name);
                sheet.Cell(1, 1).Value = "testcaseindex"; sheet.Cell(1, 2).Value = "testcase"; sheet.Cell(1, 3).Value = "dataid";
                for (var r = 0; r < 6; r++) { sheet.Cell(r + 2, 1).Value = 1; sheet.Cell(r + 2, 2).Value = "case1"; sheet.Cell(r + 2, 3).Value = $"R{r + 1}"; }
            }
            book.SaveAs(path);
        }
        var model = new WorkbookReader().Read(path);

        async Task<int> MostAtOnce()
        {
            var runner = new TestRunner(new HttpClient(), new AssertionEngine(), Path.Combine(_root, "Templates"), 30, features: new FeatureConfig { WorkspaceRoot = _root });
            var run = new RunResult { RunId = "r", StartedAt = DateTimeOffset.Now };
            await runner.RunAsync(model.Testcases[0], model, run, CancellationToken.None, executionMode: "parallel", maxConcurrentRows: 6);
            Assert.Equal(6, run.Testcases.Count);
            Assert.All(run.Testcases, t => Assert.Equal("PASSED", t.Result));
            var rows = run.Testcases.Select(t => (t.StartedAt, t.EndedAt)).ToList();
            return rows.Max(a => rows.Count(b => b.StartedAt <= a.StartedAt && a.StartedAt < b.EndedAt));
        }

        PcMeter.Override = () => Pc8;
        RunGuard.Start(2, watch: false);
        Assert.True(await MostAtOnce() <= 2);
        RunGuard.Stop();
        Assert.True(await MostAtOnce() >= 4);
    }
}
