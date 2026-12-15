using LoadTestingTool.Execution.WebFlow;
using Xunit;

namespace WorkbookEditTests;

public class WebFlowChangesTests
{
    private static WebFlowDefinition Flow() => new()
    {
        Requests =
        [
            new WebFlowRequest { Name = "a", Method = "GET", Url = "https://site/asp/case.asp?CASEREF=1" },
            new WebFlowRequest { Name = "b", Method = "POST", Url = "https://site/asp/save.asp", Body = "x=1", Extract = [new WebFlowExtract { Name = "id", From = "body", Pattern = "id=(\\d+)" }] },
            new WebFlowRequest { Name = "c", Method = "GET", Url = "https://site/asp/case.asp?CASEREF=2" },
            new WebFlowRequest { Name = "d", Method = "GET", Url = "https://site/asp/keepalive.asp" },
        ],
    };

    [Fact]
    public void Changes_are_found_again_by_method_path_and_which_one_and_survive_a_new_recording()
    {
        var changes = WebFlowChanges.ToJson(
        [
            new WebFlowChange { Method = "GET", Path = "/asp/case.asp", Nth = 2, Url = "https://site/asp/case.asp?CASEREF={{caseRef}}" },
            new WebFlowChange { Method = "POST", Path = "/asp/save.asp", Body = "x={{= 1 + 1 }}", Takes = [new WebFlowExtract { Name = "id", From = "header", Pattern = "Location:id=(\\d+)" }] },
            new WebFlowChange { Method = "GET", Path = "/asp/keepalive.asp", Off = true },
            new WebFlowChange { Method = "GET", Path = "/asp/gone.asp" },   // empty: not kept
        ]);
        Assert.Equal(3, WebFlowChanges.Parse(changes).Count);
        var flow = Flow();   // a new recording: other numbers in the query
        var (applied, notFound) = WebFlowChanges.Apply(flow, changes);
        Assert.Equal(3, applied.Count);
        Assert.Empty(notFound);
        Assert.Equal(["a", "b", "c"], flow.Requests.Select(r => r.Name));
        Assert.Equal("https://site/asp/case.asp?CASEREF=1", flow.Requests[0].Url);   // the first one is not changed
        Assert.Equal("https://site/asp/case.asp?CASEREF={{caseRef}}", flow.Requests[2].Url);
        Assert.Equal("x={{= 1 + 1 }}", flow.Requests[1].Body);
        Assert.Equal(("header", "Location:id=(\\d+)"), (flow.Requests[1].Extract[0].From, flow.Requests[1].Extract[0].Pattern));
    }

    [Fact]
    public void A_change_whose_request_is_gone_is_reported()
    {
        var changes = WebFlowChanges.ToJson([new WebFlowChange { Method = "POST", Path = "/asp/upload.asp", Body = "x" }]);
        var (applied, notFound) = WebFlowChanges.Apply(Flow(), changes);
        Assert.Empty(applied);
        Assert.Equal("/asp/upload.asp", Assert.Single(notFound).Path);
        Assert.Equal("/asp/save.asp", WebFlowChanges.PathOf("https://site/asp/save.asp?a=1"));
        Assert.Equal("/asp/save.asp", WebFlowChanges.PathOf("{{base}}/asp/save.asp?a=1".Replace("{{base}}", "http://h:81")));
    }
}
