using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using LoadTestingTool.MockServer;
using Xunit;

namespace WorkbookEditTests;

/// <summary>&lt;From_…&gt; references work wherever a step has them: the address, the headers and the settings of every step type; a value with underscores (many tokens) stays as it is.</summary>
public class ReferencesInSettingsTests
{
    private const string Token = "eyJ_a_b.x_yz_Q-1";

    private static async Task<List<RequestResult>> RunAsync(MockServerConfig mock, params RequestStep[] steps)
    {
        var folder = Directory.CreateTempSubdirectory("refs-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "Templates")); Directory.CreateDirectory(Path.Combine(folder, "Files"));
            File.WriteAllText(Path.Combine(folder, "Templates", "empty.json"), "{}");
            File.WriteAllText(Path.Combine(folder, "Templates", "body.json"), "{\"t\":\"<From_response_Login.token_r>\",\"c\":\"_col_\"}");
            File.WriteAllText(Path.Combine(folder, "Templates", "q.sql"), "select @a as a, @b as b, '_col_' as c, '<From_response_Login.token_r>_col_' as d");
            using var host = new MockServerHost(mock, folder); host.Start();
            var testcase = new TestcaseDefinition { TestcaseIndex = 1, Testcase = "T", Steps = [.. steps] };
            var model = new WorkbookModel { Testcases = [testcase], RequestData = new Dictionary<(int Index, string DataId), RequestDataRow> { [(1, "D1")] = new RequestDataRow { TestcaseIndex = 1, Testcase = "T", DataId = "D1", Variables = new Dictionary<string, string> { ["col"] = "Anna_M_x" } } } };
            var run = new RunResult { RunId = "r", StartedAt = DateTimeOffset.Now };
            await new TestRunner(new HttpClient(), new AssertionEngine(), Path.Combine(folder, "Templates"), 30, features: new FeatureConfig { WorkspaceRoot = folder }).RunAsync(testcase, model, run, CancellationToken.None);
            return run.Testcases.SelectMany(t => t.Requests).ToList();
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(folder, true); } catch (IOException) { } }
    }

    private static readonly int Port = MockServerHost.FreePort();
    private static string Origin => $"http://127.0.0.1:{Port}";
    private static MockServerConfig Mock() => new()
    {
        Port = Port,
        Routes =
        [
            new() { Method = "GET", Path = "/login", Response = new() { Body = $"{{\"token\":\"{Token}\"}}" } },
            new() { Method = "POST", Path = "/echo", Response = new() { Body = "{\"auth\":\"{{header.Authorization}}\",\"q\":\"{{query.q}}\",\"body\":\"{{json.t}}\",\"col\":\"{{json.c}}\"}" } },
            new() { Method = "POST", Path = "/graph", Response = new() { Body = "{\"data\":{\"auth\":\"{{header.Authorization}}\",\"q\":\"{{query.q}}\",\"v\":\"{{json.variables.v}}\"}}" } },
        ],
    };
    private static RequestStep Step(string name, StepType type, string url = "", string config = "{}", string template = "", string verb = "GET", string auth = "") => new()
    { TestcaseIndex = 1, Testcase = "T", StepName = name, StepType = type, TargetUrl = url.Length > 0 ? Origin + url : "", StepConfig = config, TemplateSource = template, Verb = verb, ContentType = "json", Headers = auth.Length > 0 ? new Dictionary<string, string> { ["Authorization"] = auth } : [] };

    [Fact]
    public async Task Every_step_type_fills_references_and_keeps_underscores_of_the_value()
    {
        const string reference = "<From_response_Login.token_r>";
        var results = await RunAsync(Mock(),
            Step("Login", StepType.Http, "/login", template: "empty.json"),
            Step("Web", StepType.Http, "/echo?q=" + reference, template: "body.json", verb: "POST", auth: "Bearer " + reference),
            Step("Graph", StepType.GraphQL, "/graph?q=" + reference, "{\"Inline\":\"query { x }\",\"Variables\":{\"v\":\"" + reference + " _col_\"}}", auth: "Bearer " + reference),
            Step("Db", StepType.Sql, "", "{\"Provider\":\"Sqlite\",\"ConnectionString\":\"Data Source=:memory:\",\"Parameters\":{\"a\":\"" + reference + "\",\"b\":\"_col_\"}}", "q.sql"),
            Step("Out", StepType.File, "", "{\"Action\":\"Write\",\"Path\":\"Files/a.txt\",\"Content\":\"" + reference + "\"}"),
            Step("In", StepType.File, "", "{\"Action\":\"Read\",\"Path\":\"Files/a.txt\"}"));
        Assert.True(results.Count == 6 && results.All(r => r.Result == "PASS"), string.Join("\n", results.Select(r => $"{r.StepName}: {r.Result} {r.ErrorMessage} {r.ResponseBody}")));
        string Body(string step) => results.Single(r => r.StepName == step).ResponseBody;
        Assert.Contains($"\"auth\":\"Bearer {Token}\"", Body("Web")); Assert.Contains($"\"q\":\"{Token}\"", Body("Web")); Assert.Contains($"\"body\":\"{Token}\",\"col\":\"Anna_M_x\"", Body("Web"));
        Assert.Contains($"\"auth\":\"Bearer {Token}\"", Body("Graph")); Assert.Contains($"\"v\":\"{Token} Anna_M_x\"", Body("Graph"));
        Assert.Contains($"\"a\":\"{Token}\",\"b\":\"Anna_M_x\"", Body("Db"));
        Assert.Contains($"\"c\":\"Anna_M_x\",\"d\":\"{Token}Anna_M_x\"", Body("Db"));   // a value right before a column name
        Assert.Contains(Token, Body("In"));
    }

    [Fact]
    public async Task A_mistyped_column_name_is_still_an_error()
    {
        var results = await RunAsync(Mock(), Step("Login", StepType.Http, "/login?x=_colum_", template: "empty.json"));
        Assert.Contains("Missing request variable 'colum'", results.Single().ErrorMessage);
    }
}
