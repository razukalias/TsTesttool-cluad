using System.Net;
using System.Text;
using System.Text.Json;
using LoadTestingTool.Execution;
using LoadTestingTool.Execution.LocalAi;
using LoadTestingTool.Execution.WebFlow;
using Xunit;

namespace WorkbookEditTests;

[Collection("LocalAiSettings")]
public class LocalLanguageModelTests
{
    /// <summary>A tiny OpenAI-style model server on localhost: /v1/models lists the models, /v1/chat/completions answers with <paramref name="answer"/> and keeps the question.</summary>
    internal sealed class FakeModelServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        public string Address { get; }
        public string? LastQuestion { get; private set; }
        public string? LastModel { get; private set; }

        public FakeModelServer(string answer, string[]? models = null, int status = 200)
        {
            var port = FreePort();
            Address = $"http://127.0.0.1:{port}/v1";
            _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            _listener.Start();
            _ = Task.Run(async () =>
            {
                while (_listener.IsListening)
                {
                    HttpListenerContext c;
                    try { c = await _listener.GetContextAsync(); } catch { return; }
                    string reply;
                    if (c.Request.Url!.AbsolutePath.EndsWith("/models"))
                        reply = JsonSerializer.Serialize(new { data = (models ?? ["phi4-mini:latest"]).Select(m => new { id = m }) });
                    else
                    {
                        using var json = JsonDocument.Parse(new StreamReader(c.Request.InputStream).ReadToEnd());
                        LastModel = json.RootElement.GetProperty("model").GetString();
                        LastQuestion = json.RootElement.GetProperty("messages")[1].GetProperty("content").GetString();
                        reply = status == 200 ? JsonSerializer.Serialize(new { choices = new[] { new { message = new { role = "assistant", content = answer } } } }) : "{\"error\":\"model 'x' not found\"}";
                        c.Response.StatusCode = status;
                    }
                    var bytes = Encoding.UTF8.GetBytes(reply);
                    c.Response.ContentType = "application/json";
                    await c.Response.OutputStream.WriteAsync(bytes);
                    c.Response.Close();
                }
            });
        }

        private static int FreePort()
        {
            var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); l.Start();
            var port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return port;
        }

        public void Dispose() { try { _listener.Stop(); _listener.Close(); } catch { } }
    }

    private static FailureGroup Group(string? comparison = null) => new()
    {
        Count = 12, Step = "Cases", Where = "request 52 POST /ASP/SaveCase.asp", Cause = "a save the server did not take", Whose = "your test",
        Suggestion = "A value the server checks is wrong.", Rows = ["Cases / 1", "Cases / 2"], Comparison = comparison,
        Example = "Request 52 (POST /ASP/SaveCase.asp): the server did not accept what was sent",
    };

    [Theory]
    [InlineData("http://localhost:11434/v1", true)]
    [InlineData("http://127.0.0.1:5273/v1", true)]
    [InlineData("http://[::1]:8080/v1", true)]
    [InlineData("http://192.168.1.20:11434/v1", true)]
    [InlineData("http://10.0.4.7:1234/v1", true)]
    [InlineData("http://172.20.0.5:1234/v1", true)]
    [InlineData("http://ai-box:11434/v1", true)]
    [InlineData("http://ai-box.local:11434/v1", true)]
    [InlineData("https://api.openai.com/v1", false)]
    [InlineData("http://8.8.8.8/v1", false)]
    [InlineData("http://172.40.0.5:1234/v1", false)]
    [InlineData("ftp://localhost/v1", false)]
    [InlineData("not an address", false)]
    public void Only_this_PC_and_the_own_network_are_allowed(string address, bool allowed)
    {
        Assert.Equal(allowed, LocalLanguageModel.IsLocal(address, out var reason));
        Assert.Equal(allowed, reason.Length == 0);
    }

    [Fact]
    public async Task A_public_address_is_refused_before_anything_is_sent()
    {
        var answer = await LocalLanguageModel.ExplainAsync(Group(), new LocalAiSettings { Source = ModelSource.Server, ModelAddress = "https://api.example.com/v1" });
        Assert.False(answer.Ok);
        Assert.StartsWith("Not asked:", answer.Text);
    }

    [Fact]
    public async Task Explain_sends_the_finding_the_error_and_the_differing_page_lines_first_and_shows_the_answer()
    {
        using var dir = new TempDir();
        var comparison = dir.Combine("cmp.html");
        File.WriteAllText(comparison, "<table><tr><td>&lt;title&gt;Case&lt;/title&gt;</td><td>&lt;title&gt;Case&lt;/title&gt;</td></tr>"
            + "<tr class=d><td>Parent: 4711</td><td>Parent: 4711 &lt;b&gt;Fel kontrollnummer&lt;/b&gt;</td></tr></table>");
        using var server = new FakeModelServer("<think>hmm</think>Why: the check number is wrong.\nTry: a formula.");
        var answer = await LocalLanguageModel.ExplainAsync(Group(comparison), new LocalAiSettings { Source = ModelSource.Server, ModelAddress = server.Address, ModelName = "phi4-mini" });
        Assert.True(answer.Ok, answer.Text);
        Assert.Equal("The users' page said: \"Fel kontrollnummer\"\nWhy: the check number is wrong.\nTry: a formula.", answer.Text);
        Assert.Equal("phi4-mini", server.LastModel);
        var q = server.LastQuestion!;
        Assert.Contains("Failed rows: 12", q);
        Assert.Contains("Finding of the rules: a save the server did not take", q);
        Assert.Contains("Error text: Request 52", q);
        Assert.Contains("The users' page showed (the browser's did not): Fel kontrollnummer", q);
        Assert.DoesNotContain("title", q);   // lines that are the same are left out
    }

    [Theory]
    [InlineData("Parent: 4711", "Parent: 4711 Fel kontrollnummer", "Fel kontrollnummer")]
    [InlineData("Saved", "Felaktigt kontrollnummer", "Felaktigt kontrollnummer")]
    [InlineData("Ärende 12 sparat av anna", "Ärende 12 låst av bertil", "låst bertil")]
    [InlineData("", "Logga in", "Logga in")]
    [InlineData("Logga in", "", "")]
    public void Extra_is_what_the_second_line_has_that_the_first_does_not(string before, string after, string extra)
        => Assert.Equal(extra, LocalLanguageModel.Extra(before, after));

    [Fact]
    public async Task A_missing_server_or_model_gives_a_message_that_says_what_to_do()
    {
        var none = await LocalLanguageModel.ExplainAsync(Group(), new LocalAiSettings { Source = ModelSource.Server, ModelAddress = "http://127.0.0.1:1/v1" });
        Assert.False(none.Ok);
        Assert.Contains("ollama pull phi4-mini", none.Text);
        using var server = new FakeModelServer("", status: 404);
        var missing = await LocalLanguageModel.ExplainAsync(Group(), new LocalAiSettings { Source = ModelSource.Server, ModelAddress = server.Address, ModelName = "x" });
        Assert.False(missing.Ok);
        Assert.Contains("no model \"x\"", missing.Text);
    }

    [Fact]
    public async Task Test_finds_the_model_or_lists_what_the_server_has()
    {
        using var server = new FakeModelServer("", ["phi4-mini:latest", "qwen2.5:1.5b"]);
        Assert.True((await LocalLanguageModel.CheckAsync(new LocalAiSettings { Source = ModelSource.Server, ModelAddress = server.Address, ModelName = "phi4-mini" })).Ok);
        var other = await LocalLanguageModel.CheckAsync(new LocalAiSettings { Source = ModelSource.Server, ModelAddress = server.Address, ModelName = "llama3" });
        Assert.False(other.Ok);
        Assert.Contains("qwen2.5:1.5b", other.Text);
    }

    [Fact]
    public void The_question_stays_small_on_a_big_page()
    {
        using var dir = new TempDir();
        var comparison = dir.Combine("big.html");
        File.WriteAllText(comparison, "<table>" + string.Concat(Enumerable.Range(0, 2000).Select(i => $"<tr class=d><td>line {i} {new string('a', 80)}</td><td>line {i} {new string('b', 80)}</td></tr>")) + "</table>");
        Assert.True(LocalLanguageModel.Question(Group(comparison)).Length < LocalLanguageModel.PageBudget + 1500);
    }

    [Fact]
    public void Groups_keep_the_first_error_text_as_their_example()
    {
        var groups = FailureExplainer.Explain([("r1", "Cases", "Request 5 (GET /a.asp): the server answered 500"), ("r2", "Cases", "Request 5 (GET /a.asp): the server answered 500")]);
        Assert.Equal("Request 5 (GET /a.asp): the server answered 500", Assert.Single(groups).Example);
    }
}

[Collection("LocalAiSettings")]
public class NoiseLearningTests
{
    private static WebFlowDefinition Flow(params string[] paths) => new()
    {
        Requests = paths.Select(p => p.StartsWith("POST ")
            ? new WebFlowRequest { Method = "POST", Url = "http://site" + p[5..] }
            : new WebFlowRequest { Method = "GET", Url = "http://site" + p }).ToList(),
    };

    private static string Root(TempDir dir) { var root = dir.Combine("inst"); Directory.CreateDirectory(root); return root; }

    [Fact]
    public void A_kept_path_is_not_suggested_again()
    {
        using var dir = new TempDir();
        var root = Root(dir);
        var flow = Flow("/asp/keepalive.asp", "/css/site.css", "/asp/case.asp");
        var ruled = HybridNoiseFinder.Find(flow);
        Assert.Equal(2, ruled.Count);
        NoiseLearning.Remember(root, ruled.Where(n => n.Path == "/asp/keepalive.asp"), used: false);
        var now = NoiseLearning.Apply(flow, ruled, NoiseLearning.Load(root));
        Assert.Equal(["/css/site.css"], now.Select(n => n.Path));
    }

    [Fact]
    public void A_kind_kept_three_times_and_never_used_is_no_longer_suggested()
    {
        using var dir = new TempDir();
        var root = Root(dir);
        var ruled = HybridNoiseFinder.Find(Flow("/a/poll.asp", "/b/ping", "/c/beacon", "/x/site.css"));
        NoiseLearning.Remember(root, ruled.Where(n => NoiseLearning.KindOf(n.Why) == "background"), used: false);
        var later = Flow("/d/heartbeat.asp", "/y/other.css");
        var now = NoiseLearning.Apply(later, HybridNoiseFinder.Find(later), NoiseLearning.Load(root));
        Assert.Equal(["/y/other.css"], now.Select(n => n.Path));
    }

    [Fact]
    public void A_used_path_teaches_its_shape_and_shared_words_without_any_rule()
    {
        using var dir = new TempDir();
        var root = Root(dir);
        NoiseLearning.Remember(root, [new HybridNoise { Path = "/asp/refreshstatus_17.asp", Why = "learned by hand" }, new HybridNoise { Path = "/asp/x/refreshstatus.asp", Why = "learned by hand" }], used: true);
        var flow = Flow("/asp/refreshstatus_42.asp", "/asp/refreshstatus_43.asp", "/other/refreshstatus_box.asp", "/asp/case.asp", "POST /asp/refreshstatus_9.asp");
        var now = NoiseLearning.Apply(flow, HybridNoiseFinder.Find(flow), NoiseLearning.Load(root));
        Assert.Equal(["/asp/refreshstatus_42.asp", "/asp/refreshstatus_43.asp", "/other/refreshstatus_box.asp"], now.Select(n => n.Path).OrderBy(p => p, StringComparer.Ordinal));
        Assert.Contains("like /asp/refreshstatus_17.asp", now.First(n => n.Path == "/asp/refreshstatus_42.asp").Why);
        Assert.Contains("\"refreshstatus\"", now.First(n => n.Path == "/other/refreshstatus_box.asp").Why);
    }

    [Fact]
    public void A_request_a_value_is_taken_from_and_a_left_out_path_are_never_suggested()
    {
        using var dir = new TempDir();
        var root = Root(dir);
        NoiseLearning.Remember(root, [new HybridNoise { Path = "/asp/status_1.asp", Why = "x" }], used: true);
        var flow = Flow("/asp/status_2.asp", "/asp/status_3.asp");
        flow.Requests[0].Extract.Add(new WebFlowExtract { Name = "id", Pattern = "id=(\\d+)" });
        Assert.Empty(NoiseLearning.Apply(flow, [], NoiseLearning.Load(root), ["/asp/status_3.asp"]));
    }

    [Fact]
    public void Learning_off_remembers_nothing_and_Forget_clears_it()
    {
        using var dir = new TempDir();
        var root = Root(dir);
        var old = LocalAiSettings.FilePath;
        LocalAiSettings.FilePath = dir.Combine("local-ai.json");
        try
        {
            new LocalAiSettings { LearnNoise = false }.Save();
            NoiseLearning.Remember(root, [new HybridNoise { Path = "/a.css", Why = "a style" }], used: false);
            Assert.Empty(NoiseLearning.Load(root));
            new LocalAiSettings().Save();
            NoiseLearning.Remember(root, [new HybridNoise { Path = "/a.css", Why = "a style" }], used: false);
            NoiseLearning.Remember(root, [new HybridNoise { Path = "/a.css", Why = "a style" }], used: true);
            Assert.True(Assert.Single(NoiseLearning.Load(root)).Used);   // the later answer replaces the earlier
            NoiseLearning.Forget(root);
            Assert.Empty(NoiseLearning.Load(root));
        }
        finally { LocalAiSettings.FilePath = old; }
    }
}
