namespace LoadTestingTool.MockServer;

/// <summary>
/// An old-ASP-like case site to try the hybrid load on: saving a case card gives it a new number from the database, the case page links to a new sub case card
/// that names its parent (subcase_new.asp?parent=4711, a hidden parentId field), and the server only takes a sub case whose parent belongs to the same owner.
/// Two ways to save: a form post that redirects (302 to case.asp?id=…) and a save by script that answers {"id":…} and then opens the case.
/// A load user that sends the browser's case number instead of its own is refused with a normal page ("The parent case is not yours"), as such sites do.
/// </summary>
public static class MockCaseCardSite
{
    public const string DefaultPath = "/casecards";
    public const string DatabaseName = "casecards";

    public const string Schema = """
        -- Case cards. Reset runs this file, then casecards.seed.sql.
        create table cases (id integer primary key autoincrement, title text not null, owner text not null, created text default current_timestamp);
        create table subcases (id integer primary key autoincrement, parent_id integer not null references cases(id), title text not null, owner text not null);
        """;

    public const string Seed = """
        -- The first new case gets number 4711.
        insert into sqlite_sequence (name, seq) values ('cases', 4710);
        insert into sqlite_sequence (name, seq) values ('subcases', 100);
        """;

    /// <summary>Makes the database (with its schema and seed scripts) when it is not there yet. Returns its path.</summary>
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
        static string Doc(string title, string body, string script = "") =>
            "<!doctype html><html><head><meta charset='utf-8'><title>" + title + "</title>"
            + "<style>body{font-family:Segoe UI,Arial;margin:24px}table{border-collapse:collapse}td,th{border:1px solid #bbb;padding:4px 8px;text-align:left}.err{color:#b00020}</style></head><body>"
            + body + (script.Length > 0 ? "<script>" + script + "</script>" : "") + "</body></html>";
        MockResponse Html(string html, int status = 200, List<MockHeader>? headers = null) =>
            new() { Status = status, ContentType = "text/html; charset=utf-8", Body = html.Replace("{B}", b), Headers = headers ?? [] };
        void Add(string name, string method, string path, MockResponse response, MockDataAction? data = null) =>
            routes.Add(new MockRoute { Name = "Case cards: " + name, Method = method, Path = b + path, Response = response, Data = data });

        Add("start", "GET", "", Html(Doc("Case cards", """
            <h1>Case cards</h1>
            <p>Make a case card, then a sub case card under it. The server gives every new case its own number and only takes a sub case whose parent case has the same owner.</p>
            <p><a id='new-case' href='{B}/case_new.asp'>New case card</a> · <a id='report' href='{B}/report.asp'>All cases and their sub cases</a></p>
            """)));
        Add("new case form", "GET", "/case_new.asp", Html(Doc("New case", """
            <h1>New case card</h1>
            <form method='post' action='{B}/case_save.asp'>
              <p><label>Owner <input id='owner' name='owner'></label></p>
              <p><label>Title <input id='title' name='title'></label></p>
              <p><button id='save'>Save</button> <button type='button' id='save-script'>Save (script)</button></p>
            </form>
            """, """
            document.getElementById('save-script').onclick = function () {
              var body = 'owner=' + encodeURIComponent(document.getElementById('owner').value) + '&title=' + encodeURIComponent(document.getElementById('title').value);
              fetch('{B}/case_save_script.asp', { method: 'POST', headers: { 'Content-Type': 'application/x-www-form-urlencoded' }, body: body })
                .then(function (r) { return r.json(); }).then(function (j) { location.href = '{B}/case.asp?id=' + j.id; });
            };
            """)));
        var insertCase = new MockDataAction
        {
            Database = database, Sql = "insert into cases (title, owner) values (@title, @owner);",
            Parameters = new(StringComparer.OrdinalIgnoreCase) { ["title"] = "{{form.title}}", ["owner"] = "{{form.owner}}" }
        };
        Add("save case (redirects to the new case)", "POST", "/case_save.asp", Html("", 302, [new MockHeader { Name = "Location", Value = b + "/case.asp?id={{lastid}}" }]), insertCase);
        Add("save case by script (answers its number)", "POST", "/case_save_script.asp", new MockResponse { Status = 200, ContentType = "application/json", Body = "{\"id\":{{lastid}}}" },
            new MockDataAction { Database = database, Sql = insertCase.Sql, Parameters = new(insertCase.Parameters, StringComparer.OrdinalIgnoreCase) });
        Add("case card", "GET", "/case.asp", Html(Doc("Case {{row.id}}", """
            <h1>Case card</h1>
            <table><tr><th>Case no</th><td id='case-no'>{{row.id}}</td></tr><tr><th>Title</th><td>{{row.title}}</td></tr><tr><th>Owner</th><td>{{row.owner}}</td></tr></table>
            <p><a id='new-sub' href='{B}/subcase_new.asp?parent={{row.id}}'>New sub case card</a></p>
            <p id='saved'>{{query.sub}}</p>
            """)),
            new MockDataAction { Database = database, Sql = "select * from cases where id = @id;", Parameters = new(StringComparer.OrdinalIgnoreCase) { ["id"] = "{{query.id}}" },
                NotFoundStatus = 404, NotFoundBody = Doc("No such case", "<p class='err'>There is no case {{query.id}}.</p>").Replace("{B}", b) });
        Add("new sub case form", "GET", "/subcase_new.asp", Html(Doc("New sub case", """
            <h1>New sub case card</h1>
            <form method='post' action='{B}/subcase_save.asp'>
              <input type='hidden' name='parentId' value='{{query.parent}}'>
              <p>Under case {{query.parent}}</p>
              <p><label>Owner <input id='sub-owner' name='owner'></label></p>
              <p><label>Title <input id='sub-title' name='title'></label></p>
              <p><button id='sub-save'>Save sub case</button></p>
            </form>
            """)));
        Add("save sub case (only under the owner's own case)", "POST", "/subcase_save.asp",
            Html("", 302, [new MockHeader { Name = "Location", Value = b + "/case.asp?id={{form.parentId}}&sub=Sub+case+{{lastid}}+saved" }]),
            new MockDataAction
            {
                Database = database,
                Sql = "insert into subcases (parent_id, title, owner) select id, @title, @owner from cases where id = @parent and owner = @owner;",
                Parameters = new(StringComparer.OrdinalIgnoreCase) { ["parent"] = "{{form.parentId}}", ["title"] = "{{form.title}}", ["owner"] = "{{form.owner}}" },
                NotFoundStatus = 200,
                NotFoundBody = Doc("New sub case", "<h1>New sub case card</h1><p class='err' id='error'>The parent case {{form.parentId}} is not yours, or does not exist. The sub case was not saved.</p>")
            });
        Add("report", "GET", "/report.asp", new MockResponse { Status = 200, ContentType = "application/json", Body = "{{rows}}" },
            new MockDataAction
            {
                Database = database,
                Sql = "select c.id, c.owner, c.title, count(s.id) as subcases from cases c left join subcases s on s.parent_id = c.id group by c.id order by c.id;"
            });
        return routes;
    }
}
