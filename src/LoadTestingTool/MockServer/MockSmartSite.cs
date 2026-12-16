namespace LoadTestingTool.MockServer;

/// <summary>
/// Case-card sites that make the smart parts of the hybrid load work, one under each path (all in the database smartcases):
/// <list type="bullet">
/// <item><c>/smart/ai</c>: saving answers the case page itself, and it shows a colleague's newest case first in the same table as the user's own:
/// the pattern finds the colleague's number first; Smart linking (Tools → Local AI) picks the user's own.</item>
/// <item><c>/smart/fail</c>: the server fails some users by their owner name: signin… gets the sign-in page, error… a 500, slow… waits 4 s (Why rows failed).</item>
/// <item><c>/smart/stamps</c>: the new case form adds a time stamp, a date and time and a GUID used once by script; the person types who handles it (Suggestions).</item>
/// <item><c>/smart/noise</c>: every page pulls a style, a script, a picture, a keep-alive, a tracking call and an empty frame (Noise).</item>
/// <item><c>/smart/check</c>: the sub case form sends check = the parent's number × 7 + 3, made by script; the server checks it (My changes in View requests).</item>
/// </list>
/// </summary>
public static class MockSmartSite
{
    public const string DefaultPath = "/smart";
    public const string DatabaseName = "smartcases";
    public static readonly string[] Variants = ["ai", "fail", "stamps", "noise", "check"];

    public const string Schema = """
        -- Smart scenarios: case cards per scenario (kind), their sub cases, and the one-time tokens of the stamps form. Reset runs this file, then smartcases.seed.sql.
        create table cases (id integer primary key autoincrement, kind text not null, title text not null, owner text not null, created text default current_timestamp);
        create table subcases (id integer primary key autoincrement, parent_id integer not null references cases(id), title text not null, owner text not null);
        create table tokens (token text primary key);
        """;

    public const string Seed = """
        -- The first new case gets number 4711.
        insert into sqlite_sequence (name, seq) values ('cases', 4710);
        insert into sqlite_sequence (name, seq) values ('subcases', 100);
        """;

    public static string EnsureDatabase(string serversFolder)
    {
        var path = MockDatabase.PathOf(serversFolder, DatabaseName);
        Directory.CreateDirectory(MockDatabase.Folder(serversFolder));
        if (!File.Exists(MockDatabase.SchemaFile(path))) File.WriteAllText(MockDatabase.SchemaFile(path), Schema);
        if (!File.Exists(MockDatabase.SeedFile(path))) File.WriteAllText(MockDatabase.SeedFile(path), Seed);
        if (!File.Exists(path) && MockDatabase.Reset(path) is { } problem) throw new InvalidOperationException(problem);
        return path;
    }

    public static List<MockRoute> Routes(string basePath = DefaultPath, string database = "Databases/" + DatabaseName + ".db")
    {
        var b = "/" + basePath.Trim().Trim('/');
        var routes = new List<MockRoute>();
        void Add(string name, string method, string path, MockResponse response, MockDataAction? data = null, List<MockCondition>? when = null) =>
            routes.Add(new MockRoute { Name = "Smart: " + name, Method = method, Path = b + path, Response = response, Data = data, Conditions = when ?? [] });
        MockDataAction Sql(string sql, int notFound = 0, string notFoundBody = "", params (string Name, string Value)[] parameters)
        {
            var action = new MockDataAction { Database = database, Sql = sql, NotFoundStatus = notFound, NotFoundBody = notFoundBody };
            foreach (var (n, v) in parameters) action.Parameters[n] = v;
            return action;
        }

        Add("start", "GET", "", Html(b, Doc(b, "Smart scenarios", """
            <h1>Smart scenarios</h1>
            <p>Five case-card sites, each making one smart part of the hybrid load work. Record the flow of one (New case → Save → New sub case → Save sub case) as a Web step with Hybrid load.</p>
            <ul>
              <li><a href='{B}/ai/case_new.asp'>ai</a>: a colleague's newest case is shown first, in the same table as yours (Smart linking picks yours)</li>
              <li><a href='{B}/fail/case_new.asp'>fail</a>: owners named signin…, error… or slow… get the sign-in page, a 500 or a slow answer (Why rows failed)</li>
              <li><a href='{B}/stamps/case_new.asp'>stamps</a>: the form adds a time stamp, a date, a GUID used once and who handles it (Suggestions)</li>
              <li><a href='{B}/noise/case_new.asp'>noise</a>: keep-alive, tracking, an empty frame, styles and pictures (Noise)</li>
              <li><a href='{B}/check/case_new.asp'>check</a>: the sub case form sends the parent's number × 7 + 3, made by script (My changes)</li>
            </ul>
            <p><a href='{B}/report.asp'>All cases and their sub cases</a></p>
            """)));

        // the noise the noise site's pages pull
        Add("style", "GET", "/css/site.css", new MockResponse { ContentType = "text/css", Body = "body{font-family:Segoe UI,Arial;margin:24px}" });
        Add("script", "GET", "/js/app.js", new MockResponse { ContentType = "application/javascript", Body = "window.app = { started: Date.now() };" });
        Add("picture", "GET", "/img/logo.png", new MockResponse { ContentType = "image/png", Body = "png" });
        Add("keep-alive", "GET", "/keepalive.asp", new MockResponse { ContentType = "text/plain", Body = "ok" });
        Add("tracking", "GET", "/collect", new MockResponse { Status = 204, ContentType = "text/plain", Body = "" });
        Add("empty frame", "GET", "/emptypage.asp", new MockResponse { ContentType = "text/html", Body = "<html><body></body></html>" });

        foreach (var v in Variants)
        {
            var p = "/" + v;
            var noisy = v == "noise";
            string Page(string title, string body, string script = "") => Doc(b, title, body, script, noisy);

            // new case form
            var stamps = v == "stamps"
                ? "<input type='hidden' name='ts' id='ts'><input type='hidden' name='stamp' id='stamp'><input type='hidden' name='token' id='token'><p><label>Handled by <input id='who' name='user'></label></p>"
                : "";
            var stampScript = v == "stamps"
                ? """
                  document.getElementById('f').onsubmit = function () {
                    var d = new Date(), z = function (n) { return (n < 10 ? '0' : '') + n; };
                    document.getElementById('ts').value = Math.floor(d.getTime() / 1000);
                    document.getElementById('stamp').value = d.getFullYear() + '-' + z(d.getMonth() + 1) + '-' + z(d.getDate()) + 'T' + z(d.getHours()) + ':' + z(d.getMinutes()) + ':' + z(d.getSeconds());
                    document.getElementById('token').value = crypto.randomUUID ? crypto.randomUUID() : 'xxxxxxxx-xxxx-4xxx-8xxx-xxxxxxxxxxxx'.replace(/x/g, function () { return (Math.random() * 16 | 0).toString(16); });
                  };
                  """
                : "";
            Add(v + ": new case form", "GET", p + "/case_new.asp", Html(b, Page("New case", $"""
                <h1>New case card ({v})</h1>
                <form id='f' method='post' action='{b}{p}/case_save.asp'>{stamps}
                  <p><label>Owner <input id='owner' name='owner'></label></p>
                  <p><label>Title <input id='title' name='title'></label></p>
                  <p><button id='save'>Save</button></p>
                </form>
                """, stampScript)));

            // the case page: its number in a table, and the link to a new sub case
            var caseBody = $"{{{{row.news}}}}<h1>Case card</h1><table><tr><th>Case no</th><td id='no'>{{{{row.id}}}}</td></tr><tr><th>Owner</th><td>{{{{row.owner}}}}</td></tr></table>"
                + $"<p><a id='sub' href='{b}{p}/subcase_new.asp?parent={{{{row.id}}}}'>New sub case</a></p><p id='saved'>{{{{query.sub}}}}</p>";
            // the ai site shows the newest case of someone else first, in the same table (old sites repeat the same markup, ids and all)
            var news = v == "ai"
                ? "case when (select max(id) from cases where kind = 'ai' and owner <> c.owner) is null then '' else "
                  + "'<table class=''news''><tr><th>Case no</th><td id=''no''>' || (select max(id) from cases where kind = 'ai' and owner <> c.owner) || '</td></tr></table>' end"
                : "''";
            var select = $"select c.id, c.owner, c.title, {news} as news from cases c";
            Add(v + ": case card", "GET", p + "/case.asp", Html(b, Page("Case card", caseBody)),
                Sql(select + " where c.id = @id;", 404, Doc(b, "No such case", "<p class='err'>There is no case {{query.id}}.</p>"), ("id", "{{query.id}}")));

            // saving a case
            var insert = $"insert into cases (kind, title, owner) values ('{v}', @title, @owner);";
            (string, string)[] caseParameters = [("title", "{{form.title}}"), ("owner", "{{form.owner}}")];
            var toCase = new List<MockHeader> { new() { Name = "Location", Value = b + p + "/case.asp?id={{lastid}}" } };
            switch (v)
            {
                case "ai":
                    // the page answers the saved case itself (no redirect, no number in the address): the number is only on the page
                    Add("ai: save case (answers the case page)", "POST", p + "/case_save.asp", Html(b, Page("Case card", caseBody)),
                        Sql(insert + "\n" + select + " where c.id = last_insert_rowid();", 0, "", caseParameters));
                    break;
                case "fail":
                    Add("fail: owner signin… gets the sign-in page", "POST", p + "/case_save.asp",
                        Html(b, Doc(b, "Logga in", "<h1>Logga in</h1><form><p><input name='u'></p><p><input name='p' type='password'></p><button>Logga in</button></form><p>Your session has expired.</p>")),
                        when: [new MockCondition { Source = "body", Op = "contains", Value = "owner=signin" }]);
                    Add("fail: owner error… gets a server error", "POST", p + "/case_save.asp",
                        Html(b, Doc(b, "Server error", "<h1>500 - Internal server error</h1>"), 500),
                        when: [new MockCondition { Source = "body", Op = "contains", Value = "owner=error" }]);
                    Add("fail: owner slow… waits 4 s", "POST", p + "/case_save.asp",
                        new MockResponse { Status = 302, ContentType = "text/html", Headers = toCase, DelayMs = 4000 },
                        Sql(insert, 0, "", caseParameters), [new MockCondition { Source = "body", Op = "contains", Value = "owner=slow" }]);
                    Add("fail: save case", "POST", p + "/case_save.asp", new MockResponse { Status = 302, ContentType = "text/html", Headers = toCase }, Sql(insert, 0, "", caseParameters));
                    break;
                case "stamps":
                    // the token may be used once: a form sent again saves nothing
                    Add("stamps: save case (a token only once)", "POST", p + "/case_save.asp", new MockResponse { Status = 302, ContentType = "text/html", Headers = toCase },
                        Sql("insert or ignore into tokens (token) values (@token);\n" + $"insert into cases (kind, title, owner) select '{v}', @title, @owner where changes() = 1 and @token <> '';",
                            200, Doc(b, "New case", "<h1>New case card</h1><p class='err' id='error'>This form was already sent (token {{form.token}}). Nothing was saved.</p>"),
                            [.. caseParameters, ("token", "{{form.token}}")]));
                    break;
                default:
                    Add(v + ": save case", "POST", p + "/case_save.asp", new MockResponse { Status = 302, ContentType = "text/html", Headers = toCase }, Sql(insert, 0, "", caseParameters));
                    break;
            }

            // the sub case form and its save
            var check = v == "check"
                ? "<input type='hidden' name='check' id='check'>"
                : "";
            var checkScript = v == "check" ? "document.getElementById('f').onsubmit = function () { document.getElementById('check').value = parseInt(document.getElementById('pid').value, 10) * 7 + 3; };" : "";
            Add(v + ": new sub case form", "GET", p + "/subcase_new.asp", Html(b, Page("New sub case", $$$"""
                <h1>New sub case card</h1>
                <form id='f' method='post' action='{{{b}}}{{{p}}}/subcase_save.asp'>
                  <input type='hidden' id='pid' name='parentId' value='{{query.parent}}'>{{{check}}}
                  <p>Under case {{query.parent}}</p>
                  <p><label>Owner <input id='sub-owner' name='owner'></label></p>
                  <p><label>Title <input id='sub-title' name='title'></label></p>
                  <p><button id='sub-save'>Save sub case</button></p>
                </form>
                """, checkScript)));
            var checkSql = v == "check" ? " and cast(@check as integer) = id * 7 + 3" : "";
            (string, string)[] subParameters = [("parent", "{{form.parentId}}"), ("title", "{{form.title}}"), ("owner", "{{form.owner}}"), ("check", "{{form.check}}")];
            Add(v + ": save sub case (only under the owner's own case)", "POST", p + "/subcase_save.asp",
                new MockResponse { Status = 302, ContentType = "text/html", Headers = [new MockHeader { Name = "Location", Value = b + p + "/case.asp?id={{form.parentId}}&sub=Sub+case+{{lastid}}+saved" }] },
                Sql($"insert into subcases (parent_id, title, owner) select id, @title, @owner from cases where id = @parent and owner = @owner{checkSql};", 200,
                    Doc(b, "New sub case", "<h1>New sub case card</h1><p class='err' id='error'>The sub case was not saved: the parent case {{form.parentId}} is not yours" + (v == "check" ? ", or the check number {{form.check}} is wrong" : "") + ".</p>"),
                    subParameters));
        }

        Add("report", "GET", "/report.asp", new MockResponse { Status = 200, ContentType = "application/json", Body = "{{rows}}" },
            Sql("select c.kind, c.id, c.owner, c.title, count(s.id) as subcases from cases c left join subcases s on s.parent_id = c.id group by c.id order by c.id;"));
        return routes;
    }

    private static MockResponse Html(string b, string html, int status = 200) => new() { Status = status, ContentType = "text/html; charset=utf-8", Body = html.Replace("{B}", b) };

    private static string Doc(string b, string title, string body, string script = "", bool noisy = false)
    {
        var head = noisy ? $"<link rel='stylesheet' href='{b}/css/site.css'><script src='{b}/js/app.js'></script>" : "<style>body{font-family:Segoe UI,Arial;margin:24px}td,th{border:1px solid #bbb;padding:4px 8px}.err{color:#b00020}.news{background:#f4f4f4}</style>";
        var tail = noisy ? $"<img src='{b}/img/logo.png' alt=''><iframe src='{b}/emptypage.asp' style='display:none'></iframe><script>fetch('{b}/keepalive.asp'); fetch('{b}/collect?e=view');</script>" : "";
        return "<!doctype html><html><head><meta charset='utf-8'><title>" + title + "</title>" + head + "</head><body>" + body.Replace("{B}", b) + tail
            + (script.Length > 0 ? "<script>" + script + "</script>" : "") + "</body></html>";
    }

    /// <summary>The Playwright script of a scenario: new case, save, new sub case, save (owner from the row's owner column; who handles it from this PC's user).</summary>
    public static string Script(string origin, string variant, string basePath = DefaultPath) => $$"""
        // {{variant}}: new case card → save → new sub case card → save. Every row types its own owner (the owner column).
        await page.GotoAsync("{{origin}}{{basePath}}/{{variant}}/case_new.asp");
        await page.Locator("#owner").FillAsync(Runtime.Text("owner"));
        await page.Locator("#title").FillAsync("Leak at " + Runtime.Text("owner"));
        if (await page.Locator("#who").CountAsync() > 0) await page.Locator("#who").FillAsync(System.Environment.UserName);
        // tst-name: Save case
        await page.Locator("#save").ClickAsync();
        await page.Locator("#sub").ClickAsync();
        await page.WaitForURLAsync("**/subcase_new.asp*");
        await page.Locator("#sub-owner").FillAsync(Runtime.Text("owner"));
        await page.Locator("#sub-title").FillAsync("Valve");
        // tst-name: Save sub case
        await page.Locator("#sub-save").ClickAsync();
        await page.WaitForURLAsync("**/case.asp?id=*&sub=*");
        """;
}
