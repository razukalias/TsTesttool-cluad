using LoadTestingTool.Execution.LocalAi;
using Xunit;

namespace WorkbookEditTests;

public class FailureExplainerTests
{
    [Fact]
    public void Failed_rows_are_grouped_by_cause_with_whose_problem_it_is_and_a_suggestion()
    {
        var dir = Path.Combine(Path.GetTempPath(), "explain-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var loginComparison = Path.Combine(dir, "Cases-request52.html");
        File.WriteAllText(loginComparison, "<table><tr><th>Recorded</th><th>Replayed</th></tr><tr class=d><td>&lt;TITLE&gt;TSTRKK 2026/7937 &amp;Auml;rende&lt;/TITLE&gt;</td><td>&lt;TITLE&gt;Logga in&lt;/TITLE&gt;</td></tr></table>");
        try
        {
            var failures = Enumerable.Range(1, 170).Select(i => ($"D{i + 1}", "Cases", "Request 81 (POST /FileUploadApplication/Upload): POST /FileUploadApplication/Upload answered 400."))
                .Concat(Enumerable.Range(1, 10).Select(i => ($"D{i + 200}", "Cases", $"Request 52 (GET /ASP/StandardMandatoryCaseForm.asp): the value CASEREF_2 was not found in the answer. (comparison: {loginComparison})")))
                .Concat([("D300", "Cases", "Request 12 (GET /asp/list.asp): GET /asp/list.asp answered 500."), ("D301", "Cases", "Request 12 (GET /asp/list.asp): GET /asp/list.asp answered 503.")])
                .Concat([("D400", "Cases", "Request 30 (POST /subcase_save.asp): the recording was sent on to the next page (302) after this POST, the replay stayed on the page (200): the server probably did not accept what was sent")])
                .Concat([("D500", "Login", "Timeout 30000ms exceeded.\nwaiting for Locator(\"#save\")")]);
            var groups = FailureExplainer.Explain(failures);
            Assert.Equal(170, groups[0].Count);
            Assert.Equal("request 81 POST /FileUploadApplication/Upload", groups[0].Where);
            Assert.Contains("upload", groups[0].Cause);
            Assert.Equal("not sure", groups[0].Whose);   // since uploads are replayed as real multipart bodies, an old recording or the server's own rule
            Assert.Contains("UploadFile", groups[0].Suggestion);
            var lost = groups.Single(g => g.Where.StartsWith("request 52"));
            Assert.Equal(10, lost.Count);
            Assert.Contains("sign-in page", lost.Cause);   // read from the comparison: the users got "Logga in"
            Assert.Equal("the server", lost.Whose);
            Assert.Equal(10, lost.Rows.Count);
            var server = groups.Where(g => g.Where.StartsWith("request 12")).ToList();
            Assert.Equal(2, server.Count);   // 500 and 503 are two causes
            Assert.All(server, g => Assert.Equal("the server", g.Whose));
            Assert.Contains(groups, g => g.Cause.StartsWith("a save the server did not take"));
            Assert.Contains(groups, g => g.Where == "step Login" && g.Cause.Contains("waited in vain"));
        }
        finally { Directory.Delete(dir, true); }
    }
}
