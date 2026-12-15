using Xunit;
using LoadTestingTool.Execution.WebFlow;

namespace WorkbookEditTests;

/// <summary>A new record's id that a later request sends (a sub case pointing at its parent case): it must be taken from where the server gave it, not sent as the recording's number.</summary>
public class WebFlowParentIdTests
{
    private static readonly DateTimeOffset T = DateTimeOffset.Parse("2026-01-01T10:00:00Z");
    private static KeyValuePair<string, string> H(string name, string value) => new(name, value);
    private static readonly KeyValuePair<string, string>[] Form = [H("Content-Type", "application/x-www-form-urlencoded")];

    [Fact]
    public void An_id_named_only_in_the_redirect_after_saving_is_taken_from_the_Location_header()
    {
        var save = WebFlowHar.FromParts("POST", "https://app.local/case_save.asp", Form, "title=Broken+pipe", "application/x-www-form-urlencoded", 302, [H("Location", "case.asp?id=4711&new=1")], "text/html", string.Empty, 20, T);
        var show = WebFlowHar.FromParts("GET", "https://app.local/case.asp?id=4711&new=1", [], null, string.Empty, 200, [], "text/html", "<html><title>Case</title><h1>Case</h1></html>", 20, T.AddSeconds(1));
        var sub = WebFlowHar.FromParts("POST", "https://app.local/subcase_save.asp", Form, "parentId=4711&title=Valve", "application/x-www-form-urlencoded", 302, [H("Location", "subcase.asp?id=99")], "text/html", string.Empty, 20, T.AddSeconds(2));
        WebFlowHar.Correlate([save, show, sub]);
        Assert.Contains("parentId={{parentId}}", sub.Request.Body);
        Assert.Contains("id={{id}}", show.Request.Url);
        var take = save.Request.Extract.First(e => e.Name == "parentId");
        Assert.Equal("header", take.From);
        // a load user's own new case
        Assert.Equal("5002", WebFlowStepExecutor.Take(take, string.Empty, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Location"] = "case.asp?id=5002&new=1" }, save.Request.Url));
        Assert.Equal("5002", WebFlowStepExecutor.Take(take, string.Empty, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["location"] = "https://app.local/case.asp?id=5002&new=1" }, save.Request.Url));
    }

    [Fact]
    public void An_id_shown_as_text_in_a_cell_is_taken_with_the_tags_before_it()
    {
        var page = "<table>\n  <tr><th>Case no</th>\n      <td class=\"v\">4711</td></tr>\n  <tr><th>Owner</th><td class=\"v\">anna</td></tr></table>";
        var save = WebFlowHar.FromParts("POST", "https://app.local/case_save.asp", Form, "title=Broken+pipe", "application/x-www-form-urlencoded", 200, [], "text/html", page, 20, T);
        var sub = WebFlowHar.FromParts("POST", "https://app.local/subcase_save.asp", Form, "parentId=4711&title=Valve", "application/x-www-form-urlencoded", 200, [], "text/html", "<p>saved</p>", 20, T.AddSeconds(1));
        WebFlowHar.Correlate([save, sub]);
        Assert.Contains("parentId={{parentId}}", sub.Request.Body);
        var take = save.Request.Extract.Single();
        var other = "<table><tr><th>Case no</th><td class=\"v\">5002</td></tr><tr><th>Owner</th><td class=\"v\">bert</td></tr></table>";   // other spacing, other user
        Assert.Equal("5002", WebFlowStepExecutor.Take(take, other, new Dictionary<string, string>(), save.Request.Url));
    }

    [Fact]
    public void A_short_number_in_a_field_named_id_is_connected_too()
    {
        var save = WebFlowHar.FromParts("POST", "https://app.local/case_save.asp", Form, "title=x", "application/x-www-form-urlencoded", 302, [H("Location", "/case.asp?caseid=812")], "text/html", string.Empty, 20, T);
        var sub = WebFlowHar.FromParts("POST", "https://app.local/subcase_save.asp", Form, "parentId=812&title=y&qty=812", "application/x-www-form-urlencoded", 200, [], "text/html", "ok", 20, T.AddSeconds(1));
        WebFlowHar.Correlate([save, sub]);
        Assert.Contains("parentId={{parentId}}", sub.Request.Body);
        Assert.Contains("qty=812", sub.Request.Body);   // not an id field: a short number stays
    }

    [Fact]
    public void A_save_the_server_did_not_take_fails_when_the_recording_was_sent_on_and_the_replay_stayed()
    {
        var item = new WebFlowRequest { Method = "POST", Url = "https://app.local/subcase_save.asp", RecordedStatus = 302 };
        Assert.Contains("did not accept", WebFlowStepExecutor.AutoCheck(item, 200, item.Url, "<title>New sub case</title><span class=err>Parent case missing</span>"));
        Assert.Equal(string.Empty, WebFlowStepExecutor.AutoCheck(item, 302, item.Url, string.Empty));
        Assert.Equal(string.Empty, WebFlowStepExecutor.AutoCheck(item, 200, item.Url, "<title>Sub case</title>", redirectsFollowed: true));
        Assert.Equal(string.Empty, WebFlowStepExecutor.AutoCheck(new WebFlowRequest { Method = "GET", Url = "https://app.local/a", RecordedStatus = 302 }, 200, "https://app.local/a", "x"));
    }

    [Fact]
    public void A_page_whose_title_differs_only_in_numbers_is_the_right_page()
    {
        var item = new WebFlowRequest { Method = "GET", Url = "https://app.local/ASP/StandardMandatoryCaseForm.asp?CASEREF={{CASEREF_2}}", RecordedStatus = 200, ExpectText = "TSTRKK 2026/7937 &Auml;rende" };
        Assert.Equal(string.Empty, WebFlowStepExecutor.AutoCheck(item, 200, item.Url, "<HTML><HEAD><TITLE>TSTRKK 2026/7938 &Auml;rende</TITLE></HEAD></HTML>"));
        Assert.Contains("did not show", WebFlowStepExecutor.AutoCheck(item, 200, item.Url, "<HTML><HEAD><TITLE>Logga in</TITLE></HEAD></HTML>"));
        Assert.Contains("did not show", WebFlowStepExecutor.AutoCheck(item, 200, item.Url, "<HTML><HEAD><TITLE>TSTRKK 2026/7938 Fel</TITLE></HEAD></HTML>"));
        var numbersOnly = new WebFlowRequest { Method = "GET", Url = "https://app.local/x", RecordedStatus = 200, ExpectText = "4711" };
        Assert.Contains("did not show", WebFlowStepExecutor.AutoCheck(numbersOnly, 200, numbersOnly.Url, "<title>4712</title>"));
    }

    [Fact]
    public void A_value_in_an_address_written_by_a_script_is_found_by_its_field_name_not_by_the_numbers_before_it()
    {
        static string Page(string caseRef, string docRef) => "<html> <script language=\"javascript\"> function OnLoad() { window.resizeTo(400, 300); location.href=\"/FileUploadApplication/?userId=rael02&systemId=7&lang=sv%2DSE&DIARYREF=2&CASEREF=" + caseRef + "&DOCUMENTREF=" + docRef + "&MULTIPLE=1&opener=file\"; } </script></html>";
        var uploader = WebFlowHar.FromParts("GET", "https://app.local/Asp/FileUploader.asp?DIARYREF=2&CASEREF=210428", [], null, string.Empty, 200, [], "text/html", Page("210428", "890504"), 20, T);
        var upload = WebFlowHar.FromParts("GET", "https://app.local/FileUploadApplication/?userId=rael02&DIARYREF=2&CASEREF=210428&DOCUMENTREF=890504&MULTIPLE=1", [], null, string.Empty, 200, [], "text/html", "<html><title>Upload</title></html>", 20, T.AddSeconds(1));
        WebFlowHar.Correlate([uploader, upload]);
        Assert.Contains("DOCUMENTREF={{DOCUMENTREF}}", upload.Request.Url);
        var take = uploader.Request.Extract.Single(e => e.Name == "DOCUMENTREF");
        Assert.Equal("890505", WebFlowStepExecutor.Take(take, Page("210429", "890505"), new Dictionary<string, string>(), uploader.Request.Url));   // another user's case number before it
    }

    [Fact]
    public void Other_numbers_before_a_value_may_differ()
    {
        var page = "<p>Case 210428 doc 890504</p>";
        var first = WebFlowHar.FromParts("GET", "https://app.local/a", [], null, string.Empty, 200, [], "text/html", page, 20, T);
        var next = WebFlowHar.FromParts("GET", "https://app.local/b?doc=890504", [], null, string.Empty, 200, [], "text/html", "ok", 20, T.AddSeconds(1));
        WebFlowHar.Correlate([first, next]);
        var take = first.Request.Extract.Single();
        Assert.Equal("890505", WebFlowStepExecutor.Take(take, "<p>Case 210429 doc 890505</p>", new Dictionary<string, string>(), first.Request.Url));
    }
}
