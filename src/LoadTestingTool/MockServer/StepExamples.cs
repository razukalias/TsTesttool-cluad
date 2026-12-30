using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using ClosedXML.Excel;
using LoadTestingTool.Execution;
using Step = LoadTestingTool.MockServer.SampleInstance.Step;

namespace LoadTestingTool.MockServer;

/// <summary>One small example per step type: what it teaches and what this PC needs for it.</summary>
/// <param name="Type">The step type as the step list names it (HTTP, Poll, Web …).</param>
/// <param name="Suffix">The part of the suggested instance name (example-poll).</param>
/// <param name="Needs">What it needs besides this program and its mock server; empty = nothing.</param>
public sealed record StepExample(string Type, string Label, string Suffix, string Learn, string Needs = "");

/// <summary>A ready instance that shows several things together.</summary>
/// <param name="Warning">What a person must know before running it (rows that fail on purpose); empty = nothing.</param>
public sealed record CompleteExample(string Key, string Label, string Suffix, string Learn, string Contains, string Needs, string Warning, Func<string, string, int, string> Build);

/// <summary>Where the practice window for the Desktop example is: the program and its arguments.</summary>
public sealed record PracticeProgram(string Path, string Arguments);

/// <summary>
/// The examples per step type. The chosen ones become one instance: one or a few testcases per type (a few steps, two data rows, a note on every step), one mock server with
/// the routes they call and the files they use. Everything runs on this PC, without internet.
/// </summary>
public static class StepExamples
{
    public const int FirstPort = 8160;

    public static IReadOnlyList<StepExample> All { get; } =
    [
        new("HTTP", "HTTP / REST", "http", "GET and POST: a value of the data row in the address and in the body, and checks on status and answer."),
        new("GraphQL", "GraphQL", "graphql", "A query from a file with a variable from the data row, and checks on the answer."),
        new("CaseQL", "CaseQL", "caseql", "The same as GraphQL for a service that calls its endpoint CaseQL."),
        new("WCF", "SOAP (WCF)", "soap", "A SOAP call with its SOAPAction, and a SOAP fault as the expected answer."),
        new("Web", "Browser", "browser", "Fill in a form, tick a box, upload two files, send it and check what the page says.", "Chrome"),
        new("SQL", "SQL", "sql", "A query with a parameter from the data row on a small SQLite database that comes with it."),
        new("File", "File", "file", "Write an Excel file per data row and read it back, read a CSV as rows and take one value out of a JSON file."),
        new("Desktop", "Desktop app", "desktop", "Fill in a small practice window of this program, press Save and check the text it shows.", "Windows"),
        new("Mail", "Mail", "mail", "Wait for a mail with a sign-in code and use the code in the next step. The example sends the mail to itself."),
        new("WebSocket", "WebSocket / SignalR", "live", "Keep a live connection open, do something with an ordinary call, and check the message the server pushes. Once as a WebSocket, once as a SignalR hub."),
        new("Program", "Program / PowerShell", "program", "Run a script with values of the data row, and check its exit code and the JSON it writes.", OperatingSystem.IsWindows() ? "" : "PowerShell 7"),
        new("FileServer", "SFTP / FTP / shared folder", "files", "Put an order file in a folder, wait for it, read it, and clean up. The example uses a folder; for a real server only Kind and Server change."),
        new("Queue", "Message queue", "queue", "Send an order as a message, and wait for the message of this order while others are in the queue too. The example uses a queue in memory; for a real server only Kind and Server change."),
        new("If", "If", "if", "Row 1 takes the then branch (gold customer), row 2 the else branch."),
        new("While", "While", "while", "Take items from a queue as long as there are any left."),
        new("For", "For", "for", "Do the same call three times with a counter, and stop early on a condition."),
        new("ForEach", "For each", "foreach", "One call per item of a list in an answer, and one per row of a CSV file."),
        new("Poll", "Poll", "poll", "Ask for a job until it is DONE: it says PROCESSING twice first."),
        new("Call", "Call testcase", "call", "One testcase (CreateCustomer) used as a step by two others."),
        new("Transaction", "Transaction", "transaction", "Time sign in, search and open as one business action with a limit."),
        new("Script", "Script", "script", "C# that works out a value from the data row; the returned object is checked like any answer."),
        new("ActionManual", "Manual check", "manual", "The run waits until you press Pass or Fail in the Action Manual tab."),
    ];

    public static IReadOnlyList<CompleteExample> Complete { get; } =
    [
        new("practice", "Practice website for recording", "practice-site", "A whole website to try the recorder on: every kind of field, frames, popups, a sign-in, and a case card with a disabled field and a small window that uploads several files.",
            "3 testcases: two finished recordings and one for your own", "Chrome", "", (folder, workbook, port) => BuildPractice(folder, workbook, port)),
        new("tour", "Tour", "tour", "How the step types work together: values passed from one step to the next, a database value used in an HTTP call, faults, files and loops.",
            "10 testcases", "", "", (folder, workbook, port) => SampleInstance.Build(folder, workbook, port)),
        new("shared", "Shared browser", "shared-browser", "Read an order from a web page, approve it with a REST call, then carry on in the same page.",
            "1 testcase, 3 steps, 2 data rows", "Chrome", "", (folder, workbook, port) => SampleInstance.BuildSharedBrowser(folder, workbook, port)),
        new("smart", "Hybrid smart scenarios", "smart", "Load with one real browser and users that replay it: why rows failed, suggestions, noise and the local AI.",
            "7 testcases, 1 step each, 3 data rows each", "Chrome",
            "Some rows fail on purpose, to show Why rows failed. Others fail until you use what the tool suggests. The note of each step says what to expect.",
            (folder, workbook, port) => SampleInstance.BuildSmartScenarios(folder, workbook, port)),
    ];

    private sealed record DataRow(string DataId, (string Column, object Value)[] Request, (string Column, object Value)[] Expected);
    private sealed record Case(string Name, List<Step> Steps, List<DataRow> Rows);

    private sealed class Parts
    {
        public required string Origin { get; init; }
        public required int SmtpPort { get; init; }
        public required PracticeProgram? Practice { get; init; }
        public List<Case> Cases { get; } = [];
        public List<MockRoute> Routes { get; } = [];
        /// <summary>Files relative to the instance folder.</summary>
        public Dictionary<string, string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Database { get; set; }

        public void Json(string name, string method, string path, string body, int status = 200) =>
            Routes.Add(new() { Name = name, Method = method, Path = path, Response = new MockResponse { Status = status, Body = body } });
    }

    private static List<StepExample> Chosen(IEnumerable<string> types)
    {
        var wanted = types.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return All.Where(e => wanted.Contains(e.Type)).ToList();   // in the order of the list, so the manual check (which waits for a person) runs last
    }

    private static Parts Collect(IEnumerable<string> types, int port, int smtpPort, PracticeProgram? practice)
    {
        var parts = new Parts { Origin = $"http://127.0.0.1:{port}", SmtpPort = smtpPort, Practice = practice };
        foreach (var example in Chosen(types)) Add(parts, example.Type);
        return parts;
    }

    /// <summary>How much the chosen examples are together, and whether they need a mock server.</summary>
    public static (int Testcases, int Steps, int Rows, bool MockServer) Size(IEnumerable<string> types)
    {
        var parts = Collect(types, FirstPort, 2525, null);
        return (parts.Cases.Count, parts.Cases.Sum(c => c.Steps.Count), parts.Cases.Sum(c => c.Rows.Count), parts.Routes.Count > 0);
    }

    /// <summary>Writes one instance with the chosen examples into <paramref name="folder"/> and returns the workbook path. A mock server file is written only when a chosen example calls it.</summary>
    public static string Build(string folder, IEnumerable<string> types, string workbookName = LoadTestingTool.Editing.SuiteNames.Workbook, int port = FirstPort, int? smtpPort = null, PracticeProgram? practice = null)
    {
        folder = Path.GetFullPath(folder);
        var chosen = Chosen(types);
        if (chosen.Count == 0) throw new ArgumentException("Choose at least one step type.", nameof(types));
        var parts = Collect(chosen.Select(e => e.Type), port, smtpPort ?? FreePort(25250), practice);
        List<(string, string)> readme = [("Examples", "One small example per step type. The note of each step says what it shows.")];
        readme.AddRange(chosen.Select(e => (e.Label, e.Learn + (e.Needs.Length > 0 ? $" Needs {e.Needs}." : ""))));
        return Write(folder, parts, workbookName, readme);
    }

    private static string Write(string folder, Parts parts, string workbookName, List<(string Topic, string Text)> about)
    {
        foreach (var sub in new[] { "Templates", "Files", "Inputs", "Artifacts", "History", "Logs", "Results" }) Directory.CreateDirectory(Path.Combine(folder, sub));
        foreach (var (name, text) in parts.Files)
        {
            var path = Path.Combine(folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        if (parts.Database) SampleDatabase.Create(Path.Combine(folder, "Files", "sample.db"));
        if (parts.Routes.Count > 0) new MockServerConfig { Name = Path.GetFileName(folder), Port = new Uri(parts.Origin).Port, Routes = parts.Routes }.Save(Path.Combine(folder, SampleInstance.MockConfigFile));

        using var book = new XLWorkbook();
        SampleInstance.WriteConfig(book, parts.Cases.SelectMany((c, i) => c.Steps.Select(s => s with { Index = i + 1, Case = c.Name })).ToList(), timeout: 60);
        WriteData(book, "request", parts.Cases, row => row.Request);
        WriteData(book, "response", parts.Cases, row => row.Expected);
        var readme = book.Worksheets.Add("README");
        about.Add(("Mock server", parts.Routes.Count > 0 ? $"{SampleInstance.MockConfigFile} in this folder, {parts.Origin}. A run offers to start it." : "Not needed."));
        for (var i = 0; i < about.Count; i++) { readme.Cell(i + 1, 1).Value = about[i].Topic; readme.Cell(i + 1, 2).Value = about[i].Text; }
        readme.Column(1).Width = 20; readme.Column(2).Width = 110;
        var workbookPath = Path.Combine(folder, workbookName);
        book.SaveAs(workbookPath);
        return workbookPath;
    }

    /// <summary>The practice website for the recorder: the whole test site, two finished recordings (written the way the recorder writes them, so Edit recording shows them) and one testcase to record yourself.</summary>
    public static string BuildPractice(string folder, string workbookName = LoadTestingTool.Editing.SuiteNames.Workbook, int port = FirstPort)
    {
        folder = Path.GetFullPath(folder);
        var p = new Parts { Origin = $"http://127.0.0.1:{port}", SmtpPort = 0, Practice = null };
        p.Routes.AddRange(MockTestSite.Routes());
        var site = p.Origin + MockTestSite.DefaultPath;
        p.Files["Files/letter.txt"] = "A letter to upload.\n";
        p.Files["Files/invoice.txt"] = "An invoice to upload.\n";
        RecordedLocator Label(string text, int tab = 0) => new("label", text, Tab: tab);
        RecordedLocator Button(string text, int tab = 0) => new("role", text, "button", Tab: tab);
        RecordedLocator Css(string css, int tab = 0) => new("css", css, Tab: tab);
        p.Files["Templates/practice-form.csx"] = BrowserCode.Generate(
        [
            new("goto", null, site + "/elements"),
            new("fill", Label("Name"), Column: "visitor"),
            new("select", Css("#country"), Column: "country"),
            new("check", Label("I accept the terms")),
            new("expectreadonly", Label("Read-only")),
            new("click", Button("Save")),
            new("expecttext", Css("#status"), Output: "status"),
        ]);
        p.Files["Templates/practice-attach.csx"] = BrowserCode.Generate(
        [
            new("goto", null, site + "/case"),
            new("expectdisabled", Label("Case number"), Name: "The case number is locked"),
            new("expectvalue", Label("Case number"), "4711"),
            new("expectdisabled", Button("Save case")),
            new("fill", Label("Subject"), Column: "subject"),
            new("click", Button("Attach files")),
            new("popup", null, "1"),
            new("upload", Label("Files", 1), Column: "files", Tab: 1),
            new("click", Button("Upload", 1), Tab: 1),
            new("expectcontains", Css("#upload-status", 1), "files uploaded", Tab: 1, Name: "Wait until the upload is ready"),
            new("click", Button("Done", 1), Tab: 1),
            new("click", Button("Save case")),
            new("expecttext", Css("#case-result"), Output: "result"),
        ]);
        p.Files["Templates/practice-own.csx"] = BrowserCode.Generate([new("goto", null, site)]);
        const string config = "{\"Browser\":\"chrome\"}";
        p.Cases.Add(new("FillInForm",
        [new Step(0, "", "FillForm", "Browser", "practice-form.csx", Config: config, Note: "A finished recording: fill in, choose, tick, check that a field is read-only, save. The name and the country come from the data row; the text after Save is checked by the EXPECTED column FillForm.status. Press Edit recording to see its actions.")],
        [
            new("R1", [("visitor", "Anna"), ("country", "se")], [("{eq}FillForm.status", "Saved")]),
            new("R2", [("visitor", "Bertil"), ("country", "no")], [("{eq}FillForm.status", "Saved")]),
        ]));
        p.Cases.Add(new("AttachFiles",
        [new Step(0, "", "AttachToCase", "Browser", "practice-attach.csx", Config: config, Note: "A finished recording of the hard parts: a check on a disabled field, a small popup window without scroll bars, several files in one upload (the cell holds a|b), and back to the first window. In a visible run the popup is enlarged by itself.")],
        [
            new("R1", [("subject", "New roof"), ("files", "Files/letter.txt|Files/invoice.txt")], [("{eq}AttachToCase.result", "Case 4711 saved: New roof, 2 files")]),
            new("R2", [("subject", "Water damage"), ("files", "Files/letter.txt")], [("{eq}AttachToCase.result", "Case 4711 saved: Water damage, 1 files")]),
        ]));
        p.Cases.Add(new("YourTurn",
        [new Step(0, "", "YourRecording", "Browser", "practice-own.csx", Config: config, Note: "Yours: it only opens the start page of the practice website. Press Edit recording, choose a page there and record what you like. The page Case card has the disabled field and the upload window.")],
        [new("R1", [], [])]));
        return Write(folder, p, workbookName,
        [
            ("Practice website", "A website to practise recording on. Two finished recordings, and YourTurn to record yourself."),
            ("Address", $"{site} (while its mock server runs)"),
            ("Sign in", "User demo, password demo."),
        ]);
    }

    /// <summary>A port for a new example that no mock server in the instances folder uses and nothing listens on now.</summary>
    public static int NextPort(string instancesRoot, int from = FirstPort)
    {
        var used = new HashSet<int>();
        if (Directory.Exists(instancesRoot))
            foreach (var folder in Directory.EnumerateDirectories(instancesRoot))
            {
                var file = Path.Combine(folder, SampleInstance.MockConfigFile);
                try { if (File.Exists(file)) used.Add(MockServerConfig.Load(file).Port); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { /* an unreadable file holds no port */ }
            }
        return FreePort(from, used);
    }

    private static int FreePort(int from, IReadOnlySet<int>? used = null)
    {
        for (var port = from; port < from + 1000; port++)
        {
            if (used?.Contains(port) == true) continue;
            var probe = new TcpListener(IPAddress.Loopback, port);
            try { probe.Start(); return port; }
            catch (SocketException) { }
            finally { probe.Stop(); }
        }
        return MockServerHost.FreePort();
    }

    private static void WriteData(XLWorkbook book, string name, List<Case> cases, Func<DataRow, (string Column, object Value)[]> cells)
    {
        var sheet = book.Worksheets.Add(name);
        List<string> columns = ["testcaseindex", "testcase", "dataid"];
        foreach (var column in cases.SelectMany(c => c.Rows).SelectMany(cells).Select(c => c.Column)) if (!columns.Contains(column)) columns.Add(column);
        for (var c = 0; c < columns.Count; c++) sheet.Cell(1, c + 1).Value = columns[c];
        var r = 2;
        for (var i = 0; i < cases.Count; i++)
            foreach (var row in cases[i].Rows)
            {
                sheet.Cell(r, 1).Value = i + 1; sheet.Cell(r, 2).Value = cases[i].Name; sheet.Cell(r, 3).Value = row.DataId;
                foreach (var (column, value) in cells(row)) sheet.Cell(r, columns.IndexOf(column) + 1).Value = XLCellValue.FromObject(value);
                r++;
            }
        SampleInstance.Style(sheet, columns.Count);
    }

    private static string Quote(string text) => text.Replace("\"", "\"\"");

    private static void Add(Parts p, string type)
    {
        var o = p.Origin;
        // the index and the testcase of a step are filled in when the workbook is written
        Step Http(string name, string url, string verb = "GET", string template = "empty.json", string status = "200", string parent = "", string config = "", string note = "")
        {
            p.Files["Templates/empty.json"] = "{}\n";
            return new Step(0, "", name, "HTTP", template, o + url, verb, Expected: status, Parent: parent, Config: config, Note: note);
        }
        void Echo() { if (p.Routes.All(r => r.Name != "Echo")) p.Json("Echo", "GET", "/echo/{x}", "{\"echo\":\"{{path.x}}\"}"); }

        switch (type)
        {
            case "HTTP":
                p.Files["Templates/order.json"] = "{\n  \"customer\": \"_customer_\",\n  \"sku\": \"_sku_\",\n  \"qty\": _qty_\n}\n";
                p.Json("Get order", "GET", "/orders/{id}", "{\"id\":\"{{path.id}}\",\"status\":\"CREATED\",\"total\":59.9,\"lines\":[{\"sku\":\"SKU-1\",\"qty\":2},{\"sku\":\"SKU-2\",\"qty\":1}]}");
                p.Json("Create order", "POST", "/orders", "{\"id\":\"O-NEW\",\"customer\":\"{{json.customer}}\",\"sku\":\"{{json.sku}}\",\"qty\":{{json.qty}},\"status\":\"CREATED\"}", 201);
                p.Cases.Add(new("Http",
                [
                    Http("GetOrder", "/orders/<From_request_orderid_r>", note: "GET. The order id in the address comes from the data row (column orderid). The answer is checked by the EXPECTED columns GetOrder.…; #count is the number of order lines."),
                    Http("CreateOrder", "/orders", "POST", "order.json", "201", note: "POST. The body is the template order.json, where _customer_, _sku_ and _qty_ are filled from the data row. Expected status 201."),
                ],
                [
                    new("H1", [("orderid", "O1"), ("customer", "C1"), ("sku", "SKU-1"), ("qty", 2)], [("{eq}GetOrder.id", "O1"), ("{eq}GetOrder.status", "PAID {or} CREATED"), ("{gte}GetOrder.lines.#count", 2), ("{eq}CreateOrder.customer", "C1"), ("{eq}CreateOrder.qty", 2)]),
                    new("H2", [("orderid", "O2"), ("customer", "C2"), ("sku", "SKU-9"), ("qty", 5)], [("{eq}GetOrder.id", "O2"), ("{eq}GetOrder.status", "CREATED"), ("{gte}GetOrder.lines.#count", 2), ("{eq}CreateOrder.customer", "C2"), ("{eq}CreateOrder.qty", 5)]),
                ]));
                break;

            case "GraphQL":
                p.Files["Templates/get-book.graphql"] = "query GetBook($id: ID!) {\n  book(id: $id) { id title }\n}\n";
                p.Json("GraphQL: GetBook", "POST", "/graphql", "{\"data\":{\"book\":{\"id\":\"{{json.variables.id}}\",\"title\":\"Book {{json.variables.id}}\"}}}");
                p.Cases.Add(new("GraphQL",
                [new Step(0, "", "GetBook", "GraphQL", "get-book.graphql", o + "/graphql", "POST", Expected: "200", Config: "{\"OperationName\":\"GetBook\",\"Variables\":{\"id\":\"_bookid_\"}}",
                    Note: "The query is the template get-book.graphql. The variable id comes from the data row (_bookid_). The answer is checked as data.book.title.")],
                [
                    new("G1", [("bookid", "B7")], [("{eq}GetBook.data.book.id", "B7"), ("{eq}GetBook.data.book.title", "Book B7")]),
                    new("G2", [("bookid", "B8")], [("{eq}GetBook.data.book.id", "B8"), ("{eq}GetBook.data.book.title", "Book B8")]),
                ]));
                break;

            case "CaseQL":
                p.Files["Templates/get-case.graphql"] = "query GetCase($id: ID!) {\n  case(id: $id) { id status }\n}\n";
                p.Json("CaseQL: GetCase", "POST", "/caseql", "{\"data\":{\"case\":{\"id\":\"{{json.variables.id}}\",\"status\":\"OPEN\"}}}");
                p.Cases.Add(new("CaseQL",
                [new Step(0, "", "GetCase", "CaseQL", "get-case.graphql", o + "/caseql", "POST", Expected: "200", Config: "{\"OperationName\":\"GetCase\",\"Variables\":{\"id\":\"_caseid_\"}}",
                    Note: "Works like a GraphQL step: the query is the template get-case.graphql and the variable id comes from the data row (_caseid_).")],
                [
                    new("Q1", [("caseid", "4711")], [("{eq}GetCase.data.case.id", "4711"), ("{eq}GetCase.data.case.status", "OPEN")]),
                    new("Q2", [("caseid", "4712")], [("{eq}GetCase.data.case.id", "4712"), ("{eq}GetCase.data.case.status", "OPEN")]),
                ]));
                break;

            case "WCF":
                const string envelope = "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body>";
                const string soapConfig = "{\"SoapAction\":\"http://shop.example/IOrders/GetOrder\"}";
                p.Files["Templates/get-order.xml"] = "<GetOrder xmlns=\"http://shop.example/\"><OrderId>_soaporder_</OrderId></GetOrder>\n";
                p.Routes.Add(new() { Name = "SOAP: missing order", Method = "POST", Path = "/Orders.svc", Conditions = [new MockCondition { Source = "xml", Name = "GetOrder.OrderId", Op = "equals", Value = "NOPE" }],
                    Response = new MockResponse { Status = 500, ContentType = "text/xml; charset=utf-8", Body = envelope + "<s:Fault><faultcode>s:Client</faultcode><faultstring>Order {{xml.GetOrder.OrderId}} not found</faultstring></s:Fault></s:Body></s:Envelope>" } });
                p.Routes.Add(new() { Name = "SOAP: GetOrder", Method = "POST", Path = "/Orders.svc",
                    Response = new MockResponse { ContentType = "text/xml; charset=utf-8", Body = envelope + "<GetOrderResponse xmlns=\"http://shop.example/\"><Id>{{xml.GetOrder.OrderId}}</Id><Status>SHIPPED</Status></GetOrderResponse></s:Body></s:Envelope>" } });
                p.Cases.Add(new("Soap",
                [
                    new Step(0, "", "GetOrderSoap", "WCF", "get-order.xml", o + "/Orders.svc", "POST", "xml", "200", Config: soapConfig, Note: "The template holds only the content of the SOAP body; the program puts the envelope around it and sends the SOAPAction."),
                    new Step(0, "", "GetMissingSoap", "WCF", "get-order.xml", o + "/Orders.svc", "POST", "xml", "500", Config: soapConfig, Note: "A SOAP fault that is expected (status 500). This step has its own column GetMissingSoap.soaporder = NOPE; the text of the fault is checked."),
                ],
                [
                    new("W1", [("soaporder", "O42"), ("GetMissingSoap.soaporder", "NOPE")], [("{eq}GetOrderSoap.GetOrderResponse.Id", "O42"), ("{eq}GetOrderSoap.GetOrderResponse.Status", "SHIPPED"), ("{eq}GetMissingSoap.Fault.faultstring", "Order NOPE not found")]),
                    new("W2", [("soaporder", "O43"), ("GetMissingSoap.soaporder", "NOPE")], [("{eq}GetOrderSoap.GetOrderResponse.Id", "O43"), ("{eq}GetOrderSoap.GetOrderResponse.Status", "SHIPPED"), ("{eq}GetMissingSoap.Fault.faultstring", "Order NOPE not found")]),
                ]));
                break;

            case "Web":
                p.Files["Files/letter.txt"] = "A letter to upload.\n";
                p.Files["Files/invoice.txt"] = "An invoice to upload.\n";
                p.Files["Templates/register.csx"] =
                    "// Opens the form, fills it in from the data row, uploads two files, sends it and keeps what the page says.\n" +
                    $"await page.GotoAsync(\"{o}/register\");\n" +
                    "await page.Locator(\"#name\").FillAsync(Runtime.Text(\"visitor\"));\n" +
                    "await page.Locator(\"#terms\").CheckAsync();\n" +
                    "await page.Locator(\"#files\").SetInputFilesAsync(Files(Runtime.Text(\"files\")));\n" +
                    "await page.Locator(\"#send\").ClickAsync();\n" +
                    "await Capture(\"result\", await page.Locator(\"#result\").InnerTextAsync(), page.Locator(\"#result\"));\n";
                p.Routes.Add(new() { Name = "Register page", Method = "GET", Path = "/register", Response = new MockResponse { ContentType = "text/html; charset=utf-8", Body =
                    "<!doctype html><html><head><meta charset=\"utf-8\"><title>Register</title></head><body><h1>Register</h1>" +
                    "<p><label>Name <input id=\"name\"></label></p><p><label><input type=\"checkbox\" id=\"terms\"> I accept the terms</label></p>" +
                    "<p><label>Files <input type=\"file\" id=\"files\" multiple></label></p><p><button id=\"send\">Send</button></p><p id=\"result\"></p>" +
                    "<script>document.getElementById('send').onclick=function(){var t=document.getElementById('terms').checked;" +
                    "document.getElementById('result').textContent=t?'Welcome '+document.getElementById('name').value+', '+document.getElementById('files').files.length+' files received':'Accept the terms first';};</script></body></html>" } });
                p.Cases.Add(new("Browser",
                [new Step(0, "", "Register", "Browser", "register.csx", Config: "{\"Browser\":\"chrome\"}", Note: "The script is the template register.csx: Edit recording shows it as a list of actions. The name and the files come from the data row; the text of the page is kept as 'result' and checked by the EXPECTED column Register.result.")],
                [
                    new("B1", [("visitor", "Anna"), ("files", "Files/letter.txt|Files/invoice.txt")], [("{eq}Register.result", "Welcome Anna, 2 files received")]),
                    new("B2", [("visitor", "Bertil"), ("files", "Files/letter.txt")], [("{eq}Register.result", "Welcome Bertil, 1 files received")]),
                ]));
                break;

            case "SQL":
                p.Database = true;
                p.Files["Templates/orders-of-customer.sql"] = "select id, status, total from orders where customer_id = @c order by id\n";
                p.Cases.Add(new("Sql",
                [new Step(0, "", "OrdersOfCustomer", "SQL", "orders-of-customer.sql", Config: "{\"Provider\":\"Sqlite\",\"ConnectionString\":\"Data Source=Files/sample.db\",\"Parameters\":{\"c\":\"_sqlcustomer_\"}}",
                    Note: "The query is the template orders-of-customer.sql; its parameter @c comes from the data row. #count is the number of rows found. The database is Files/sample.db.")],
                [
                    new("S1", [("sqlcustomer", "C1")], [("{eq}OrdersOfCustomer.#count", 2)]),
                    new("S2", [("sqlcustomer", "C2")], [("{eq}OrdersOfCustomer.#count", 1)]),
                ]));
                break;

            case "File":
                p.Files["Files/people.csv"] = "id,name,email\n1,Ann,ann@example.test\n2,Bob,bob@example.test\n3,Cy,cy@example.test\n";
                p.Files["Files/payload.json"] = "{\n  \"customer\": { \"id\": \"C-100\", \"name\": \"Example Customer\" }\n}\n";
                p.Cases.Add(new("File",
                [
                    new Step(0, "", "WriteExcel", "File", Config: "{\"Action\":\"Write\",\"Path\":\"Artifacts/_report_.xlsx\",\"Content\":\"id,name\\n1,_person_\\n\",\"Sheet\":\"People\"}", Note: "Write: the extension decides the format, so this CSV text becomes an Excel file. The file name and the person come from the data row."),
                    new Step(0, "", "ReadExcel", "File", Config: "{\"Action\":\"Read\",\"Path\":\"Artifacts/_report_.xlsx\",\"ReturnAs\":\"rows\"}", Note: "Read as rows: the file written above comes back as {\"rows\":[{id,name}]}, checked as rows[0].name."),
                    new Step(0, "", "ReadCsv", "File", Config: "{\"Action\":\"Read\",\"Path\":\"Files/people.csv\",\"ReturnAs\":\"rows\"}", Note: "The same for a CSV file. Word and PDF files give text."),
                    new Step(0, "", "ReadJson", "File", Config: "{\"Action\":\"Json\",\"Path\":\"Files/payload.json\",\"OutputVariable\":\"customerId\",\"JsonPath\":\"$.customer.id\"}", Note: "Json: takes one value out of a JSON file and keeps it as _customerId_ for later steps."),
                ],
                [
                    new("F1", [("report", "report-1"), ("person", "Ann")], [("{eq}ReadExcel.rows[0].name", "Ann"), ("{eq}ReadCsv.rows.#count", 3)]),
                    new("F2", [("report", "report-2"), ("person", "Bob")], [("{eq}ReadExcel.rows[0].name", "Bob"), ("{eq}ReadCsv.rows.#count", 3)]),
                ]));
                break;

            case "Desktop":
                var program = p.Practice ?? new PracticeProgram(ProductNames.Editor + ".exe", "--practice-window");
                p.Files["Templates/practice.csx"] =
                    "// Starts the practice window of this program, fills it in from the data row, saves and keeps the text it shows.\n" +
                    "// If the program was moved, change the path here.\n" +
                    $"Launch(@\"{Quote(program.Path)}\", @\"{Quote(program.Arguments)}\");\n" +
                    "await Window(\"Practice window\");\n" +
                    "await Fill(\"id=txtName\", Runtime.Text(\"customername\"));\n" +
                    "await Tick(\"id=chkGold\");\n" +
                    "await Click(\"id=btnSave\");\n" +
                    "Capture(\"result\", await Text(\"id=lblResult\"));\n";
                p.Cases.Add(new("Desktop",
                [new Step(0, "", "SaveCustomer", "Desktop", "practice.csx", Note: "The script is the template practice.csx. Controls are found by their id. The text of the window is kept as 'result' and checked by the EXPECTED column SaveCustomer.result. Runs on Windows only.")],
                [
                    new("D1", [("customername", "Anna")], [("{eq}SaveCustomer.result", "Saved: Anna (gold)")]),
                    new("D2", [("customername", "Bertil")], [("{eq}SaveCustomer.result", "Saved: Bertil (gold)")]),
                ]));
                break;

            case "Mail":
                p.Files["Templates/send-code.csx"] =
                    "// Plays the system you test: it sends a mail with a sign-in code to the mail receiver of this program.\n" +
                    $"using (var smtp = new System.Net.Mail.SmtpClient(\"127.0.0.1\", {p.SmtpPort}))\n" +
                    "    smtp.Send(\"shop@example.test\", \"_email_\", \"Your sign-in code\", \"Hello, your code is \" + _signincode_);\n" +
                    "return new { sent = true };\n";
                p.Json("Sign in with code", "GET", "/signin", "{\"signedIn\":true,\"code\":\"{{query.code}}\"}");
                p.Cases.Add(new("Mail",
                [
                    new Step(0, "", "SendCode", "Script", "send-code.csx", Note: "Plays the system you test: sends a mail with a code. In a real test this is the step that asks for the code (a web page, an HTTP call)."),
                    new Step(0, "", "WaitForCode", "Mail", Config: $"{{\"Server\":\"smtp://127.0.0.1:{p.SmtpPort}\",\"To\":\"_email_\",\"Subject\":\"sign-in code\",\"WaitSeconds\":20}}", Note: "Waits for the mail to this row's address and takes the 6-digit code out of it. smtp://… is the mail receiver of this program; it can also read Mailpit, MailHog, Microsoft 365 or IMAP."),
                    Http("SignIn", "/signin?code=<From_response_WaitForCode.code_r>", note: "Uses the code of the mail."),
                ],
                [
                    new("M1", [("email", "anna@example.test"), ("signincode", "481516")], [("{eq}WaitForCode.code", "481516"), ("{eq}SignIn.code", "481516")]),
                    new("M2", [("email", "bertil@example.test"), ("signincode", "234200")], [("{eq}WaitForCode.code", "234200"), ("{eq}SignIn.code", "234200")]),
                ]));
                break;

            case "FileServer":
                p.Files["Templates/order-file.json"] = "{ \"order\": \"_order_\", \"qty\": _qty_ }\n";
                p.Files["Files/drop/readme.txt"] = "This folder plays the file server.\n";
                p.Cases.Add(new("FileServer",
                [
                    new Step(0, "", "PutOrder", "FileServer", "order-file.json", Config: "{\"Kind\":\"Folder\",\"Server\":\"Files/drop\",\"Action\":\"upload\",\"Path\":\"in/order-_order_.json\",\"MakeFolder\":\"yes\"}", Note: "Puts a file there; its content is the template. For a real server set Kind to SFTP or FTP, Server to its name, and add User and password."),
                    new Step(0, "", "ReadOrder", "FileServer", Config: "{\"Kind\":\"Folder\",\"Server\":\"Files/drop\",\"Action\":\"read\",\"Path\":\"in/*_order_.json\",\"WaitSeconds\":10}", Note: "Waits until a file with this order's number is there, and reads it. It is JSON, so its values are checked by name."),
                    new Step(0, "", "CleanUp", "FileServer", Config: "{\"Kind\":\"Folder\",\"Server\":\"Files/drop\",\"Action\":\"delete\",\"Path\":\"in/order-_order_.json\"}", Note: "Takes the file away again."),
                ],
                [
                    new("F1", [("order", "5001"), ("qty", 2)], [("{eq}ReadOrder.json.order", "5001"), ("{eq}ReadOrder.json.qty", 2), ("{eq}CleanUp.deleted", 1)]),
                    new("F2", [("order", "5002"), ("qty", 7)], [("{eq}ReadOrder.json.order", "5002"), ("{eq}ReadOrder.json.qty", 7), ("{eq}CleanUp.deleted", 1)]),
                ]));
                break;

            case "Queue":
                p.Files["Templates/order-message.json"] = "{ \"order\": { \"id\": \"_order_\", \"qty\": _qty_ } }\n";
                p.Cases.Add(new("Queue",
                [
                    new Step(0, "", "SendOrder", "Queue", "order-message.json", Config: "{\"Kind\":\"Example\",\"Action\":\"send\",\"Queue\":\"orders\",\"Properties\":{\"tenant\":\"_tenant_\"}}", Note: "The template is the message. For a real server set Kind to RabbitMQ, Service Bus, Kafka or MSMQ, and give Server, User and password."),
                    new Step(0, "", "GotOrder", "Queue", Config: "{\"Kind\":\"Example\",\"Action\":\"wait\",\"Queue\":\"orders\",\"Match\":{\"order.id\":\"_order_\"},\"WaitSeconds\":10}", Note: "Waits for the message of this order. The messages of the other rows are in the same queue and stay there for them."),
                    new Step(0, "", "NoMore", "Queue", Config: "{\"Kind\":\"Example\",\"Action\":\"wait\",\"Queue\":\"orders\",\"Match\":{\"order.id\":\"_order_\"},\"Expect\":\"no message\",\"WaitSeconds\":1}", Note: "No second message for this order may come."),
                ],
                [
                    new("M1", [("order", "7001"), ("qty", 2), ("tenant", "north")], [("{eq}GotOrder.body.order.id", "7001"), ("{eq}GotOrder.body.order.qty", 2), ("{eq}GotOrder.headers.tenant", "north")]),
                    new("M2", [("order", "7002"), ("qty", 5), ("tenant", "south")], [("{eq}GotOrder.body.order.id", "7002"), ("{eq}GotOrder.body.order.qty", 5), ("{eq}GotOrder.headers.tenant", "south")]),
                ]));
                break;

            case "Program":
                p.Files["Templates/count-files.ps1"] =
                    "# _pattern_ comes from the data row. The script runs in the suite folder; the JSON it writes is read by name.\n" +
                    "$files = @(Get-ChildItem -Path 'Files' -Filter '_pattern_')\n" +
                    "@{ count = $files.Count; first = ($files | Sort-Object Name | Select-Object -First 1).Name } | ConvertTo-Json\n";
                p.Files["Templates/check-stock.ps1"] =
                    "param([int] $Stock)\n" +
                    "if ($Stock -lt 5) { Write-Output 'Order more'; exit 2 }\n" +
                    "Write-Output 'Enough'\n";
                p.Files["Files/north.report.txt"] = "North\n"; p.Files["Files/south.report.txt"] = "South\n";
                p.Cases.Add(new("Program",
                [
                    new Step(0, "", "CountReports", "Program", "count-files.ps1", Config: "{\"Kind\":\"PowerShell\"}", Note: "A PowerShell script (the template). What it writes is JSON, so count and first are checked by name."),
                    new Step(0, "", "CheckStock", "Program", "check-stock.ps1", Config: "{\"Kind\":\"PowerShell\",\"Arguments\":\"-Stock _stock_\",\"ExitCodes\":\"0,2\"}", Note: "A script with a parameter. It ends with exit code 2 when the stock is low; 0 and 2 are both good here, and the EXPECTED column says which one this row wants."),
                ],
                [
                    new("P1", [("pattern", "*.report.txt"), ("stock", 12)], [("{eq}CountReports.json.count", 2), ("{eq}CountReports.json.first", "north.report.txt"), ("{eq}CheckStock.exitCode", 0), ("{eq}CheckStock.output", "Enough")]),
                    new("P2", [("pattern", "south.*"), ("stock", 3)], [("{eq}CountReports.json.count", 1), ("{eq}CountReports.json.first", "south.report.txt"), ("{eq}CheckStock.exitCode", 2), ("{eq}CheckStock.output", "Order more")]),
                ]));
                break;

            case "WebSocket":
            {
                var live = o.Replace("http://", "ws://");
                p.Files["Templates/ping.json"] = "{ \"type\": \"ping\", \"text\": \"_word_\" }\n";
                p.Files["Templates/join-arguments.json"] = "[ \"_shop_\" ]\n";
                p.Files["Templates/new-order.json"] = "{ \"orderId\": \"_order_\", \"shop\": \"_shop_\" }\n";
                p.Routes.Add(new() { Name = "Live ping", Method = "WS", Path = "/live", Response = new MockResponse { Body = "{\"type\":\"pong\",\"text\":\"{{json.text}}\"}" } });
                p.Routes.Add(new() { Name = "Order hub: join", Method = "SIGNALR", Path = "/hubs/orders", Conditions = [new() { Source = "json", Name = "method", Value = "JoinShop" }], Response = new MockResponse { Body = "{\"joined\":\"{{json.arguments[0]}}\"}" } });
                p.Routes.Add(new() { Name = "New order (tells the hub)", Method = "POST", Path = "/orders-live", Response = new MockResponse { Status = 201, Body = "{\"created\":\"{{json.orderId}}\"}" },
                    Push = new MockPush { Path = "/hubs/orders", Event = "OrderCreated", Body = "{\"orderId\":\"{{json.orderId}}\",\"shop\":\"{{json.shop}}\",\"status\":\"NEW\"}", DelayMs = 200 } });
                p.Cases.Add(new("WebSocket",
                [
                    new Step(0, "", "Ping", "WebSocket", "ping.json", live + "/live", Note: "Opens the connection, sends the template and waits for the answer. The answer is checked like any JSON answer."),
                    new Step(0, "", "PingAgain", "WebSocket", "ping.json", Config: "{\"Match\":{\"type\":\"pong\"}}", Note: "No address: it uses the connection that is still open in this row. Match says which message it waits for."),
                ],
                [
                    new("L1", [("word", "hello")], [("{eq}Ping.text", "hello"), ("{eq}PingAgain.type", "pong")]),
                    new("L2", [("word", "hej")], [("{eq}Ping.text", "hej"), ("{eq}PingAgain.type", "pong")]),
                ]));
                p.Cases.Add(new("SignalR",
                [
                    new Step(0, "", "JoinShop", "WebSocket", "join-arguments.json", o + "/hubs/orders", Config: "{\"Kind\":\"SignalR\",\"Method\":\"JoinShop\"}", Note: "Connects to the hub and calls its method JoinShop; the template is the list of arguments. The connection stays open, so nothing that comes after this is missed."),
                    Http("NewOrder", "/orders-live", "POST", "new-order.json", "201", note: "An ordinary call. It makes the server push OrderCreated to everybody on the hub."),
                    new Step(0, "", "OrderCreated", "WebSocket", Config: "{\"Kind\":\"SignalR\",\"Action\":\"wait\",\"Event\":\"OrderCreated\",\"Match\":{\"orderId\":\"_order_\",\"shop\":\"<From_response_JoinShop.result.joined_r>\"},\"WaitSeconds\":10}", Note: "Waits for the push of this row's own order (the other row's order comes too and is left alone)."),
                ],
                [
                    new("S1", [("shop", "Stockholm"), ("order", "A-1")], [("{eq}JoinShop.result.joined", "Stockholm"), ("{eq}OrderCreated.arguments[0].status", "NEW"), ("{eq}OrderCreated.arguments[0].orderId", "A-1")]),
                    new("S2", [("shop", "Malmö"), ("order", "A-2")], [("{eq}JoinShop.result.joined", "Malmö"), ("{eq}OrderCreated.arguments[0].status", "NEW"), ("{eq}OrderCreated.arguments[0].orderId", "A-2")]),
                ]));
                break;
            }

            case "If":
                Echo();
                p.Json("Customer C1", "GET", "/customers/C1", "{\"id\":\"C1\",\"tier\":\"gold\"}");
                p.Json("Customer C2", "GET", "/customers/C2", "{\"id\":\"C2\",\"tier\":\"standard\"}");
                p.Cases.Add(new("If",
                [
                    Http("GetCustomer", "/customers/_ifcustomer_", note: "An ordinary call first: the If looks at its answer."),
                    new Step(0, "", "IsGold", "If", Condition: "<From_response_GetCustomer.tier_r> eq gold", Note: "Steps with parent IsGold run when the condition is true, steps with parent IsGold:else when it is not. Row I1 is gold, row I2 is not."),
                    Http("GiveDiscount", "/echo/discount", parent: "IsGold", note: "The then branch: runs for row I1, skipped for row I2."),
                    Http("NormalPrice", "/echo/normal", parent: "IsGold:else", note: "The else branch: runs for row I2, skipped for row I1."),
                ],
                [
                    new("I1", [("ifcustomer", "C1")], [("{eq}GetCustomer.tier", "gold"), ("{eq}GiveDiscount.echo", "discount")]),
                    new("I2", [("ifcustomer", "C2")], [("{eq}GetCustomer.tier", "standard"), ("{eq}NormalPrice.echo", "normal")]),
                ]));
                break;

            case "While":
                foreach (var queue in new[] { "Q1", "Q2" })   // a queue per data row, so rows that run at the same time do not take each other's items
                    p.Routes.Add(new() { Name = "Queue " + queue, Method = "GET", Path = "/queues/" + queue, SequenceLoop = true,
                        Sequence = [new() { Body = "{\"item\":\"first\",\"left\":2}" }, new() { Body = "{\"item\":\"second\",\"left\":1}" }, new() { Body = "{\"item\":\"third\",\"left\":0}" }] });
                p.Cases.Add(new("While",
                [
                    new Step(0, "", "ItemsLeft", "While", Condition: "<From_response_TakeItem.left_r> ne 0", Config: "max=10;delayms=100", Note: "Repeats the steps inside it while the condition holds. The queue has 3 items, so there are 3 rounds. max stops a loop that would never end."),
                    Http("TakeItem", "/queues/_queue_", parent: "ItemsLeft", note: "Takes the next item. The answer says how many are left."),
                ],
                [
                    new("L1", [("queue", "Q1")], [("{eq}TakeItem.left", "2 {or} 1 {or} 0")]),
                    new("L2", [("queue", "Q2")], [("{eq}TakeItem.left", "2 {or} 1 {or} 0")]),
                ]));
                break;

            case "For":
                Echo();
                p.Json("Page of a book", "GET", "/books/{book}/{page}", "{\"book\":\"{{path.book}}\",\"page\":\"{{path.page}}\"}");
                p.Cases.Add(new("For",
                [
                    new Step(0, "", "Pages", "For", Config: "from=1;to=3", Note: "Repeats the steps inside it with _i_ = 1, 2, 3."),
                    Http("OpenPage", "/books/_book_/_i_", parent: "Pages", note: "One call per round; _i_ is the number of the round."),
                    new Step(0, "", "UntilTwo", "For", Config: "from=1;to=9;stopwhen=_i_ eq 2", Note: "stopwhen is checked after each round and ends the loop early: this one runs 2 rounds, not 9."),
                    Http("OpenPart", "/echo/part-_i_", parent: "UntilTwo", note: "Runs twice."),
                ],
                [new("N1", [("book", "red")], []), new("N2", [("book", "blue")], [])]));
                break;

            case "ForEach":
                Echo();
                p.Files["Files/people.csv"] = "id,name,email\n1,Ann,ann@example.test\n2,Bob,bob@example.test\n3,Cy,cy@example.test\n";
                p.Json("Basket", "GET", "/baskets/{id}", "{\"id\":\"{{path.id}}\",\"items\":[\"pen\",\"ink\",\"book\"]}");
                p.Cases.Add(new("ForEach",
                [
                    Http("GetBasket", "/baskets/_basket_", note: "An ordinary call first: its answer has a list of items."),
                    new Step(0, "", "EachItem", "ForEach", Config: "items=<From_response_GetBasket.items_r>;var=item", Note: "Repeats the steps inside it once per item of the list: pen, ink, book."),
                    Http("ShowItem", "/echo/_item_", parent: "EachItem", note: "One call per item; _item_ is the item."),
                    new Step(0, "", "EachPerson", "ForEach", Config: "file=people.csv;var=person", Note: "Once per row of a data file (CSV, Excel or JSON)."),
                    Http("ShowPerson", "/echo/_person.name_", parent: "EachPerson", note: "One call per row; _person.name_ is a column of the file."),
                ],
                [new("E1", [("basket", "K1")], [("{eq}GetBasket.items.#count", 3)]), new("E2", [("basket", "K2")], [("{eq}GetBasket.items.#count", 3)])]));
                break;

            case "Poll":
                foreach (var job in new[] { "J1", "J2" })
                    p.Routes.Add(new() { Name = "Job " + job, Method = "GET", Path = "/jobs/" + job, SequenceLoop = true,
                        Sequence = [new() { Body = "{\"state\":\"PROCESSING\"}" }, new() { Body = "{\"state\":\"PROCESSING\"}" }, new() { Body = "{\"state\":\"DONE\"}" }] });
                p.Cases.Add(new("Poll",
                [
                    new Step(0, "", "WaitUntilDone", "Poll", Condition: "<From_response_GetJob.state_r> eq DONE", Config: "max=10;delayms=300", Note: "Repeats the steps inside it until the condition holds. The job says PROCESSING twice and then DONE, so it asks 3 times. max is the most tries, delayms the wait between them."),
                    Http("GetJob", "/jobs/_job_", parent: "WaitUntilDone", note: "Asks for the state of the job."),
                ],
                [
                    new("P1", [("job", "J1")], [("{eq}GetJob.state", "PROCESSING {or} DONE")]),
                    new("P2", [("job", "J2")], [("{eq}GetJob.state", "PROCESSING {or} DONE")]),
                ]));
                break;

            case "Call":
                p.Files["Templates/new-customer.json"] = "{ \"name\": \"_newname_\" }\n";
                p.Json("New customer", "POST", "/new-customers", "{\"id\":\"C-{{json.name}}\",\"name\":\"{{json.name}}\"}", 201);
                p.Json("Order of a customer", "POST", "/new-customers/{id}/orders", "{\"customer\":\"{{path.id}}\",\"status\":\"ORDERED\"}", 201);
                p.Json("Invoice of a customer", "POST", "/new-customers/{id}/invoices", "{\"customer\":\"{{path.id}}\",\"status\":\"SENT\"}", 201);
                Step CallIt(string name) => new(0, "", name, "Call", Config: "testcase=CreateCustomer", Note: "Runs the steps of the testcase CreateCustomer here, with the data of this row.");
                p.Cases.Add(new("CreateCustomer",
                [Http("NewCustomer", "/new-customers", "POST", "new-customer.json", "201", note: "The shared part, written once. The two testcases below use it as a step. It also runs on its own.")],
                [new("C1", [("newname", "Anna")], [("{eq}NewCustomer.id", "C-Anna")])]));
                p.Cases.Add(new("OrderForCustomer",
                [CallIt("MakeCustomer"), Http("PlaceOrder", "/new-customers/<From_response_NewCustomer.id_r>/orders", "POST", status: "201", note: "Uses the id the called testcase got: a called step is read by its own name (NewCustomer).")],
                [new("C2", [("newname", "Bertil")], [("{eq}PlaceOrder.customer", "C-Bertil")])]));
                p.Cases.Add(new("InvoiceForCustomer",
                [CallIt("MakeCustomerToo"), Http("SendInvoice", "/new-customers/<From_response_NewCustomer.id_r>/invoices", "POST", status: "201", note: "The same customer testcase, used for something else.")],
                [new("C3", [("newname", "Cecilia")], [("{eq}SendInvoice.customer", "C-Cecilia")])]));
                break;

            case "Transaction":
                Echo();
                p.Cases.Add(new("Transaction",
                [
                    new Step(0, "", "FindCase", "Transaction", Config: "name=Find a case;sla=5000", Note: "Times the steps inside it as one action and fails when they take longer than the limit (sla, in ms). The report shows it by its name."),
                    Http("TxSignIn", "/echo/signin", parent: "FindCase", note: "Part of the transaction."),
                    Http("TxSearch", "/echo/search-_searchfor_", parent: "FindCase", note: "Part of the transaction."),
                    Http("TxOpen", "/echo/open-_searchfor_", parent: "FindCase", note: "Part of the transaction."),
                ],
                [
                    new("T1", [("searchfor", "4711")], [("{lt}FindCase.output", 5000), ("{eq}TxOpen.echo", "open-4711")]),
                    new("T2", [("searchfor", "4712")], [("{lt}FindCase.output", 5000), ("{eq}TxOpen.echo", "open-4712")]),
                ]));
                break;

            case "Script":
                p.Files["Templates/price.csx"] =
                    "// _amount_ and _price_ come from the data row. The returned object is the answer of the step.\n" +
                    "var total = _amount_ * _price_;\nreturn new { total, big = total > 100 ? \"yes\" : \"no\" };\n";
                p.Cases.Add(new("Script",
                [new Step(0, "", "WorkOutPrice", "Script", "price.csx", Note: "The code is the template price.csx. It returns an object, so total and big are checked like the fields of any answer.")],
                [
                    new("X1", [("amount", 2), ("price", 21)], [("{eq}WorkOutPrice.total", 42), ("{eq}WorkOutPrice.big", "no")]),
                    new("X2", [("amount", 5), ("price", 30)], [("{eq}WorkOutPrice.total", 150), ("{eq}WorkOutPrice.big", "yes")]),
                ]));
                break;

            case "ActionManual":
                p.Cases.Add(new("Manual",
                [new Step(0, "", "AskPerson", "ActionManual", Config: "{\"Message\":\"_message_\"}", Note: "The run waits here: open the Action Manual tab, read the message and press Pass or Fail. The message comes from the data row.")],
                [
                    new("A1", [("AskPerson.message", "This is a practice question: press Pass.")], []),
                    new("A2", [("AskPerson.message", "And one more: press Pass again, or Fail to see what a failed check looks like.")], []),
                ]));
                break;

            default: throw new ArgumentException($"There is no example for the step type '{type}'.", nameof(type));
        }
    }
}
