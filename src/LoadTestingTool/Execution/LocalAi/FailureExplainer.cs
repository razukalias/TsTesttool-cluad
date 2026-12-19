using System.Net;
using System.Text.RegularExpressions;

namespace LoadTestingTool.Execution.LocalAi;

/// <summary>One cause shared by several failed rows: where, why, whose problem it probably is, and what to do.</summary>
public sealed class FailureGroup
{
    public int Count { get; set; }
    public string Step { get; set; } = string.Empty;
    /// <summary>"request 81 POST /FileUploadApplication/Upload", or the step when the error names no request.</summary>
    public string Where { get; set; } = string.Empty;
    public string Cause { get; set; } = string.Empty;
    /// <summary>"your test", "the server" or "not sure".</summary>
    public string Whose { get; set; } = string.Empty;
    public string Suggestion { get; set; } = string.Empty;
    public List<string> Rows { get; set; } = [];
    public string? Comparison { get; set; }
    /// <summary>The error text of the first row, as the run wrote it (what Explain in words starts from).</summary>
    public string Example { get; set; } = string.Empty;
    /// <summary>For a failed check: what it expected and what it found, for the first rows (the found value often differs per row).</summary>
    public List<(string Expected, string Found)> Checks { get; set; } = [];
    /// <summary>What the users' page showed where the browser's differed (set when the question is made).</summary>
    public string? UsersText { get; set; }
}

/// <summary>
/// Explain (rules, no model): groups failed rows by the same cause and names the causes met with hybrid loads and WebFlow steps, each with whose problem
/// it probably is and a suggestion. Reads the error text and, when there is one, the comparison file of the failed request.
/// </summary>
public static class FailureExplainer
{
    private static readonly Regex RequestError = new(@"^Request (?<n>\d+) \((?<method>[A-Z]+) (?<path>[^)]*)\): (?<problem>.*?)(?:\s*\(comparison: (?<comparison>[^)]+)\))?\s*$", RegexOptions.Singleline);
    private static readonly Regex SignIn = new(@"logga in|log[ -]?in|sign[ -]?in|inloggning|session (has )?expired|sessionen", RegexOptions.IgnoreCase);

    /// <summary>A failed check of a row as the Run Summary passes it: <c>Check failed: name | expected: … | found: …</c>.</summary>
    public static string CheckText(string name, string expected, string found) => $"Check failed: {name} | expected: {expected} | found: {found}";

    private static readonly Regex CheckFailure = new(@"^Check failed: (?<path>.*?) \| expected: (?<e>.*?) \| found: (?<a>.*)$", RegexOptions.Singleline);

    public static List<FailureGroup> Explain(IEnumerable<(string Row, string Step, string Error)> failures)
    {
        var groups = new Dictionary<string, FailureGroup>(StringComparer.Ordinal);
        foreach (var (row, step, error) in failures)
        {
            var (where, cause, whose, suggestion, comparison) = Judge(step, error ?? string.Empty);
            var key = step + "\u001F" + where + "\u001F" + cause;
            if (!groups.TryGetValue(key, out var group))
                groups[key] = group = new FailureGroup { Step = step, Where = where, Cause = cause, Whose = whose, Suggestion = suggestion, Comparison = comparison, Example = error ?? string.Empty };
            group.Count++;
            if (group.Rows.Count < 10) group.Rows.Add(row);
            if (CheckFailure.Match(error ?? string.Empty) is { Success: true } c && group.Checks.Count < 5) group.Checks.Add((c.Groups["e"].Value.Trim(), c.Groups["a"].Value.Trim()));
        }
        return groups.Values.OrderByDescending(g => g.Count).ThenBy(g => g.Step, StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static (string Where, string Cause, string Whose, string Suggestion, string? Comparison) Judge(string step, string error)
    {
        if (CheckFailure.Match(error.Trim()) is { Success: true } check) return Check(check.Groups["path"].Value.Trim(), check.Groups["e"].Value.Trim(), check.Groups["a"].Value.Trim());
        var m = RequestError.Match(error.Trim());
        if (!m.Success) return Other(step, error);
        // without the query: each user has its own numbers there (case.asp?id=4712, 4713), and the same request is one group
        var where = $"request {m.Groups["n"].Value} {m.Groups["method"].Value} {m.Groups["path"].Value.Split('?')[0]}";
        var problem = m.Groups["problem"].Value;
        var comparison = m.Groups["comparison"].Success ? m.Groups["comparison"].Value.Trim() : null;
        var replayed = ReplayedText(comparison);
        var path = m.Groups["path"].Value;
        var status = Regex.Match(problem, @"answered (\d{3})") is { Success: true } s ? int.Parse(s.Groups[1].Value) : 0;
        var upload = Regex.IsMatch(path + " " + replayed, @"upload|multipart|file", RegexOptions.IgnoreCase) && m.Groups["method"].Value == "POST";

        if (SignIn.IsMatch(TitleOf(replayed)) || (status == 0 && SignIn.IsMatch(problem)))
            return (where, "the server answered with its sign-in page: the user's session was lost (often a sign-in that times out under load)", "the server",
                "Look at the server's session and sign-in settings under load; with Windows sign-in, give each row its own account (WindowsUser, WindowsPassword).", comparison);
        if (status is 401 or 407)
            return (where, $"the server asked for a sign-in ({status})", "your test",
                "For Windows sign-in: give each row its own account (WindowsUser, WindowsPassword) and list the site under Sites that sign in with Windows.", comparison);
        if (status == 403)
            return (where, "the server refused it (403): the user may not do this", "not sure",
                "Check that the user of these rows has the right to do it; a test user without the role fails here.", comparison);
        if (status >= 500)
            return (where, $"the server failed ({status})", "the server",
                "A server error under load is a finding of the test: look in the server's log at the time of the run.", comparison);
        if (upload && status is >= 400 and < 500)
            return (where, $"the server refused an upload ({status})", "not sure",
                "Uploads are replayed as real multipart bodies. A recording made before this version has no file in it: delete the .hybrid.json and record again. If the server wants a different file for each user, give each row its own in the column UploadFile (a path under the workbook folder). Otherwise let the users who upload run a real browser.", comparison);
        if (problem.Contains("was not found in the answer", StringComparison.Ordinal))
        {
            var name = Regex.Match(problem, @"value (\S+) was not found") is { Success: true } v ? v.Groups[1].Value : "a value";
            return (where, $"the value {name} was not in the answer the users got", "your test",
                "Delete the .hybrid.json and record again (the page may have changed); if it keeps failing, turn on Smart linking (Tools → Local AI) or send the comparison file.", comparison);
        }
        if (problem.Contains("did not accept what was sent", StringComparison.Ordinal))
            return (where, "a save the server did not take: the browser was sent on to the next page, the users stayed on the form", "your test",
                "A value the server checks is wrong for these users (a parent's number, a field it refuses): look at the form in the comparison file for its message.", comparison);
        if (problem.Contains("did not show", StringComparison.Ordinal))
            return (where, "the users got another page than the browser" + (TitleOf(replayed) is { Length: > 0 } t ? $" (\"{t}\")" : string.Empty), "not sure",
                "Open the comparison file: if the page is right but differs in a word, the check is too strict; if it is an error page, the step before it went wrong.", comparison);
        if (Regex.IsMatch(problem, @"timed out|connection|refused|reset|unreachable", RegexOptions.IgnoreCase))
            return (where, "no answer in time (time-out or the connection was closed)", "the server",
                "The server or the network did not keep up: compare with the load profile (ramp-up, users) and the server's resources.", comparison);
        if (status is >= 400 and < 500)
            return (where, $"the server refused what was sent ({status})", "your test",
                "A value the users send is wrong for them: look at the request in the comparison file (a number the browser had, a field the page makes by script → Formulas).", comparison);
        return (where, problem.Length > 160 ? problem[..160] + "…" : problem, "not sure", "Open the comparison file of one of these rows.", comparison);
    }

    /// <summary>A failed check (a page check of a Browser step, an expected value of a response column): grouped by the check and by how it failed, not by the value found (it differs per row).</summary>
    private static (string, string, string, string, string?) Check(string name, string expected, string found)
    {
        var where = $"check {name}";
        static string Bare(string v) => Regex.Replace(v.ToLowerInvariant(), @"[\d\s]+", string.Empty);
        if (Regex.IsMatch(found, @"not on the page|not found|no element|Timeout \d+ms|waiting for", RegexOptions.IgnoreCase) || found.Length == 0)
            return (where, "the element the check looks at was not there (or not in time)", "not sure",
                "The page changed (a locator to update: Pick locator) or it came late under load; look at the step's picture of the moment it failed.", null);
        if (Regex.IsMatch(found + " " + expected, @"picture|bild", RegexOptions.IgnoreCase) || name.Contains("ExpectImage", StringComparison.OrdinalIgnoreCase))
            return (where, "the picture check found a part that changed", "not sure",
                "Open the failure picture: a real change is a finding; a part that changes by itself can be left out in Pictures… (or Learn again).", null);
        if (expected.Length > 0 && Bare(expected) == Bare(found))
            return (where, "the value differs only in its numbers or spaces", "your test",
                "The expected value holds a number that changes per row or run (a case number, a date): put it in a column per row, or check without it ({contains}, {regex}).", null);
        if (Regex.IsMatch(name + " " + expected, @"colou?r|background|färg", RegexOptions.IgnoreCase))
            return (where, "the element has another colour than the check expects", "not sure",
                "The colour usually shows a state (a status light): the application is in another state for these rows, or the colours were changed.", null);
        return (where, "the page showed another value than the check expects", "not sure",
            "Compare expected and found below: if the application is right, update the expected value (a column per row if it differs); if not, it is a finding (tag it as a bug).", null);
    }

    private static (string, string, string, string, string?) Other(string step, string error)
    {
        var first = error.Split('\n')[0].Trim();
        if (Regex.IsMatch(first, @"Timeout \d+ms exceeded|waiting for (locator|selector)", RegexOptions.IgnoreCase))
            return ($"step {step}", "the browser waited in vain for something on the page", "not sure",
                "The page was slow under load (the server) or it changed (the script): look at the step's picture of the moment it failed.", null);
        if (Regex.IsMatch(first, @"hybrid load: no requests|had not finished", RegexOptions.IgnoreCase))
            return ($"step {step}", "the load users had no requests: the browser user had not recorded yet", "your test",
                "Let the browser user finish its first round (a longer time-out), or run once with one row first.", null);
        return ($"step {step}", first.Length > 160 ? first[..160] + "…" : first, "not sure", "Open the step details of one of these rows.", null);
    }

    /// <summary>The lines of a comparison file as (browser, users) text, the differing ones first; empty when there is none.</summary>
    public static List<(string Browser, string Users, bool Differs)> ComparisonLines(string? comparison)
    {
        if (comparison is null || !File.Exists(comparison)) return [];
        try
        {
            var html = File.ReadAllText(comparison);
            return Regex.Matches(html, @"<tr(?<d> class=d)?><td>(?<a>.*?)</td><td>(?<b>.*?)</td></tr>", RegexOptions.Singleline)
                .Select(c => (Plain(c.Groups["a"].Value), Plain(c.Groups["b"].Value), c.Groups["d"].Success))
                .OrderByDescending(l => l.Item3).ToList();
        }
        catch (IOException) { return []; }
    }

    private static string Plain(string html) => Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(WebUtility.HtmlDecode(html), "<[^>]+>", " ")), @"\s+", " ").Trim();

    /// <summary>The replayed side of a comparison file, as text (empty when there is none).</summary>
    private static string ReplayedText(string? comparison)
    {
        if (comparison is null || !File.Exists(comparison)) return string.Empty;
        try
        {
            var html = File.ReadAllText(comparison);
            var cells = Regex.Matches(html, @"<tr(?: class=d)?><td>(?<a>.*?)</td><td>(?<b>.*?)</td></tr>", RegexOptions.Singleline);
            return WebUtility.HtmlDecode(string.Join("\n", cells.Select(c => c.Groups["b"].Value)));
        }
        catch (IOException) { return string.Empty; }
    }

    private static string TitleOf(string text) => Regex.Match(text, @"<title>\s*(.*?)\s*</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline) is { Success: true } t ? WebUtility.HtmlDecode(t.Groups[1].Value) : string.Empty;
}
