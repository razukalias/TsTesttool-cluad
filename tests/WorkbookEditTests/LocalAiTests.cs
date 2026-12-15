using System.Text.RegularExpressions;
using LoadTestingTool.Execution.LocalAi;
using LoadTestingTool.Execution.WebFlow;
using Xunit;

namespace WorkbookEditTests;

public class LocalAiTests
{
    // a case page with a "recently opened" link before the case's own frame: a pattern on CASEREF= finds the recent case first
    private static string Page(string recent, string caseRef) => $$"""
        <HTML><HEAD><TITLE>Case</TITLE></HEAD>
        <div class="recent"><a href="/Asp/Case.asp?CASEREF={{recent}}">Recently opened</a></div>
        <SCRIPT>var g_caseref = {{caseRef}};</SCRIPT>
        <FRAME NAME="TOOLBAR_FRAME" SRC="/Asp/Form_T.asp?DIARYREF=2&CASEREF={{caseRef}}&CACHED=1">
        </HTML>
        """;

    [Fact]
    public void The_classifier_picks_the_candidate_at_the_browsers_place_not_the_patterns_first_match()
    {
        var recorded = Page("100776", "209359");
        var mine = Page("100777", "209360");
        var candidates = WebFlowPosition.Candidates(recorded, mine, "209359", new Regex(@"CASEREF=(\d+)"));
        Assert.Equal(["100777", "209360"], candidates.Select(c => c.Value).Order());
        var model = new LinkClassifier();
        var best = candidates.MaxBy(c => model.Probability(c.F))!;
        Assert.Equal("209360", best.Value);
        Assert.True(model.Probability(best.F) >= 0.5);
        Assert.Equal(1.0, candidates.Single(c => c.Value == "100777").F[1]);   // the pattern's first match
        Assert.True(best.F[4] > candidates.Single(c => c.Value == "100777").F[4]);   // its surroundings are the browser's
    }

    [Fact]
    public void Examples_are_kept_per_instance_and_training_learns_from_them()
    {
        var root = Path.Combine(Path.GetTempPath(), "ai-" + Guid.NewGuid().ToString("N"));
        try
        {
            // a site where the first match is always right and the surroundings mislead: the made-up examples teach that
            var examples = Enumerable.Range(0, 40).Select(i => new LinkExample
            {
                Name = "id",
                Right = "a" + i,
                Candidates =
                [
                    new LinkCandidate { Value = "a" + i, F = [1, 1, 1, 1, 0.2, 0.3, 0] },
                    new LinkCandidate { Value = "b" + i, F = [0, 0, 1, 1, 0.9, 0.9, 1] },
                ],
            }).ToList();
            LinkClassifier.Keep(root, examples.Take(20));
            LinkClassifier.Keep(root, examples.Skip(20));
            Assert.Equal(40, LinkClassifier.Examples(root).Count);
            var before = new LinkClassifier();
            Assert.Equal(0, examples.Count(e => e.Candidates.MaxBy(c => before.Probability(c.F))!.Value == e.Right));   // the starting weights get this site wrong
            var (count, right) = LinkClassifier.TrainInstance(root);
            Assert.Equal(40, count);
            Assert.Equal(40, right);   // after training on the site's own runs it picks right
            Assert.True(File.Exists(LinkClassifier.ModelPath(root)));
            Assert.Equal(40, LinkClassifier.For(root).TrainedOn);
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    [Fact]
    public void The_setting_is_off_unless_chosen_and_is_kept_in_its_own_file()
    {
        var old = LocalAiSettings.FilePath;
        LocalAiSettings.FilePath = Path.Combine(Path.GetTempPath(), "ai-" + Guid.NewGuid().ToString("N"), "local-ai.json");
        try
        {
            Assert.Equal(LocalAiMode.Off, LocalAiSettings.Current.Mode);
            Assert.False(LocalAiSettings.Current.Linking);
            new LocalAiSettings { Mode = LocalAiMode.Linking }.Save();
            Assert.True(LocalAiSettings.Current.Linking);
            Assert.True(LocalAiSettings.Current.KeepExamples);
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(LocalAiSettings.FilePath)!, true); } catch (IOException) { } LocalAiSettings.FilePath = old; }
    }

    [Fact]
    public async Task With_the_setting_on_a_replay_sends_the_value_the_classifier_chose_and_keeps_the_choice_as_an_example()
    {
        var port = new Random().Next(50001, 60000);
        using var server = new System.Net.HttpListener();
        server.Prefixes.Add($"http://localhost:{port}/");
        server.Start();
        _ = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                System.Net.HttpListenerContext c;
                try { c = await server.GetContextAsync(); } catch (Exception) { return; }
                var path = c.Request.Url!.AbsolutePath;
                var ok = path == "/case" || c.Request.QueryString["c"] == "209360";
                c.Response.StatusCode = ok ? 200 : 400;
                var bytes = System.Text.Encoding.UTF8.GetBytes(path == "/case" ? Page("100777", "209360") : ok ? "<title>Sub</title>" : "<title>Error</title>wrong case");
                c.Response.ContentType = "text/html"; c.Response.OutputStream.Write(bytes); c.Response.Close();
            }
        });
        var flow = new WebFlowDefinition
        {
            Requests =
            [
                new WebFlowRequest { Name = "case", Method = "GET", Url = $"http://localhost:{port}/case", RecordedStatus = 200, RecordedBody = Page("100776", "209359"),
                    Extract = [new WebFlowExtract { Name = "caseref", From = "body", Pattern = @"CASEREF=(\d+)", Recorded = "209359" }] },
                new WebFlowRequest { Name = "use", Method = "GET", Url = $"http://localhost:{port}/use?c={{{{caseref}}}}", RecordedStatus = 200 },
            ],
        }.ToJson();
        var root = Path.Combine(Path.GetTempPath(), "ai-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var old = LocalAiSettings.FilePath;
        LocalAiSettings.FilePath = Path.Combine(root, "local-ai.json");
        async Task<LoadTestingTool.Domain.StepResult> Run() => await new LoadTestingTool.Execution.WebFlow.WebFlowStepExecutor().ExecuteAsync(new LoadTestingTool.Domain.StepExecutionRequest
        {
            Step = new LoadTestingTool.Domain.RequestStep { StepName = "Flow", StepType = LoadTestingTool.Domain.StepType.WebFlow, StepConfig = "{\"AutoChecks\":\"yes\",\"StopOnError\":\"yes\"}" },
            Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = root, TemplateText = flow, CancellationToken = CancellationToken.None,
        });
        try
        {
            var off = await Run();
            Assert.False(off.Succeeded);   // the pattern's first match is the recently opened case
            new LocalAiSettings { Mode = LocalAiMode.Linking }.Save();
            var on = await Run();
            Assert.True(on.Succeeded, on.ErrorMessage);
            Assert.Contains("chosen by the local AI among 2 candidates", on.ResponseText);
            var kept = LinkClassifier.Examples(root);
            Assert.Single(kept);
            Assert.Equal("209360", kept[0].Right);
        }
        finally { server.Stop(); LocalAiSettings.FilePath = old; try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    [Fact]
    public void A_recording_suggests_formulas_for_time_stamps_guids_and_the_windows_user()
    {
        var at = DateTimeOffset.Now;
        var flow = new WebFlowDefinition { Requests =
        [
            new WebFlowRequest { Method = "POST", Url = "https://app.local/save.asp?ts=" + at.ToUnixTimeSeconds(), BodyType = "form",
                Body = $"id={{{{caseId}}}}&ms={at.ToUnixTimeMilliseconds()}&stamp={at:yyyyMMddHHmmss}&req=3f2504e0-4f89-11d3-9a0c-0305e82c3301&user=TSNET%5Crael02&nr=4711&old=20190101120000" },
            new WebFlowRequest { Method = "GET", Url = "https://app.local/x?ts=" + at.ToUnixTimeSeconds() },
        ] };
        var found = LoadTestingTool.Execution.HybridSuggestions.Find(flow, at, "rael02", alreadyFormulas: ["stamp"]).ToDictionary(x => x.Field, x => x.Formula);
        Assert.Equal("{{$unixtime}}", found["ts"]);
        Assert.Equal("{{$timestamp}}", found["ms"]);
        Assert.Equal("{{$guid}}", found["req"]);
        Assert.Equal("{{WindowsUser}}", found["user"]);
        Assert.False(found.ContainsKey("stamp"));   // already a formula
        Assert.False(found.ContainsKey("nr"));      // an ordinary number
        Assert.False(found.ContainsKey("old"));     // a date long before the recording
        Assert.False(found.ContainsKey("id"));      // linked
        Assert.Equal("{{$now:yyyyMMddHHmmss}}", LoadTestingTool.Execution.HybridSuggestions.Find(flow, at, "rael02").Single(x => x.Field == "stamp").Formula);
    }

    [Fact]
    public void Noise_is_found_by_path_and_left_out_but_never_a_request_a_value_comes_from()
    {
        WebFlowRequest Get(string path, bool source = false) => new() { Method = "GET", Url = "https://app.local" + path + "?x=1", Extract = source ? [new WebFlowExtract { Name = "id", Pattern = "id=(\\d+)" }] : [] };
        var flow = new WebFlowDefinition { Requests =
        [
            Get("/ASP/StandardMandatoryCaseForm.asp", source: true),
            Get("/asp/emptypage.asp"), Get("/asp/emptypage.asp"), Get("/asp/emptypage.asp"),
            Get("/css/w3d3.css"), Get("/JavaScript/quickbutton_subform.js"),
            Get("/asp/keepalive.asp"), Get("/asp/keepalive.asp"),
            Get("/asp/empty-but-used.asp", source: true),
            new WebFlowRequest { Method = "POST", Url = "https://app.local/asp/emptysave.asp" },
            Get("/Asp/StandardMandatoryCaseForm_T.asp"),
        ] };
        var noise = LoadTestingTool.Execution.HybridNoiseFinder.Find(flow).ToDictionary(n => n.Path, n => n.Count);
        Assert.Equal(3, noise["/asp/emptypage.asp"]);
        Assert.Equal(2, noise["/asp/keepalive.asp"]);
        Assert.True(noise.ContainsKey("/css/w3d3.css") && noise.ContainsKey("/JavaScript/quickbutton_subform.js"));
        Assert.False(noise.ContainsKey("/asp/empty-but-used.asp"));   // a value comes from it
        Assert.False(noise.ContainsKey("/asp/emptysave.asp"));        // a POST
        Assert.False(noise.ContainsKey("/Asp/StandardMandatoryCaseForm_T.asp"));
        Assert.Empty(LoadTestingTool.Execution.HybridNoiseFinder.Find(flow, ["/asp/emptypage.asp", "*.css", "*.js", "/asp/keep*"]));
        var left = LoadTestingTool.Execution.HybridNoiseFinder.LeaveOut(flow, "/asp/emptypage.asp\n*.css\n/asp/keep*\n/asp/empty*");
        Assert.Equal(6, left);   // 3 empty pages, the style file, 2 keep-alives; empty-but-used stays (a value comes from it)
        Assert.Contains(flow.Requests, r => r.Url.Contains("empty-but-used"));
        Assert.Contains(flow.Requests, r => r.Url.Contains("emptysave"));   // /asp/empty* matches, but a POST (a save) is never left out
    }
}
