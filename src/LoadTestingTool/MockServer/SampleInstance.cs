using ClosedXML.Excel;
using LoadTestingTool.Execution;

namespace LoadTestingTool.MockServer;

/// <summary>
/// Builds the "learn" instance: one small working testcase per step type (HTTP, WCF, GraphQL, SQL on SQLite, File, Script and the
/// control steps If/While/For/ForEach), each step with a note that says what it shows. It runs against the local mock server
/// (<see cref="MockConfigFile"/>, started from the editor's Mock server window) and the sample database, so it needs no internet.
/// </summary>
public static class SampleInstance
{
    public const string TemplateName = "Complex: every step type, with files and a mock server (runs offline)";
    public const string SimpleTemplateName = "Simple: one HTTP step against a mock server (runs offline)";
    public const string SharedBrowserTemplateName = "Shared browser: Browser, REST, Browser in the same page (runs offline)";
    public const string SmartTemplateName = "Hybrid smart scenarios: local AI, Why rows failed, suggestions, noise, my changes (runs offline, needs Chrome)";
    public const int SmartPort = 8150;
    public const string MockConfigFile = "MockServer.json";
    public const string ProfileName = "AllStepsSqlite";
    public const int DefaultPort = 8099;

    /// <summary>The columns of the config sheet, as a new workbook has them.</summary>
    public static IReadOnlyList<string> ConfigHeaders => Headers;

    private static readonly string[] Headers =
    [
        "testcaseindex", "testcase", "stepname", "steptype", "templetsource", "targetUrl", "verb", "contenttype", "threads", "iterations", "wait",
        "expectedstatus", "stoponfailure", "enabled", "timeout", "stage", "parent", "condition", "stepconfig", "header_Accept", "header_Content-Type", "assertonlyresponse", "note"
    ];

    internal sealed record Step(int Index, string Case, string Name, string Type, string Template = "", string Url = "", string Verb = "GET", string Content = "json",
        string Expected = "", string Parent = "", string Condition = "", string Config = "", string Note = "", bool Enabled = true, bool StopOnFailure = true);

    /// <summary>Writes the instance into <paramref name="folder"/> (created if needed) and returns the workbook path. <paramref name="settingsFile"/>, when given, gets the SQLite connection profile.</summary>
    public static string Build(string folder, string workbookName = LoadTestingTool.Editing.SuiteNames.Workbook, int port = DefaultPort, string? settingsFile = null)
    {
        folder = Path.GetFullPath(folder);
        foreach (var sub in new[] { "Templates", "Files", "Inputs", "Artifacts", "History", "Logs", "Results" }) Directory.CreateDirectory(Path.Combine(folder, sub));
        var origin = $"http://127.0.0.1:{port}";

        File.WriteAllText(Path.Combine(folder, "Templates", "order.json"), "{\n  \"customer\": \"_customer_\",\n  \"sku\": \"_sku_\",\n  \"qty\": _qty_\n}\n");
        File.WriteAllText(Path.Combine(folder, "Templates", "get-order.xml"), "<GetOrder xmlns=\"http://shop.example/\"><OrderId>_orderid_</OrderId></GetOrder>\n");
        File.WriteAllText(Path.Combine(folder, "Templates", "empty.json"), "{}\n");
        File.WriteAllText(Path.Combine(folder, "Templates", "get-order.graphql"), "query GetOrder($id: ID!) {\n  order(id: $id) { id status }\n}\n");
        File.WriteAllText(Path.Combine(folder, "Templates", "orders-of-customer.sql"), "select id, status, total from orders where customer_id = @c order by id\n");
        File.WriteAllText(Path.Combine(folder, "Templates", "calc.csx"), "var total = 2 * 21;\nreturn new { total, label = \"answer\" };\n");
        File.WriteAllText(Path.Combine(folder, "Files", "input.txt"), "hello from the sample instance\n");
        File.WriteAllText(Path.Combine(folder, "Files", "people.csv"), "id,name,email\n1,Ann,ann@example.test\n2,Bob,bob@example.test\n3,Cy,cy@example.test\n");
        File.WriteAllText(Path.Combine(folder, "Files", "payload.json"), "{\n  \"customer\": { \"id\": \"C-100\", \"name\": \"Example Customer\" }\n}\n");

        SampleDatabase.Create(Path.Combine(folder, "Files", "sample.db"));

        var mock = MockConfig(port);
        mock.Save(Path.Combine(folder, MockConfigFile));

        var steps = Steps(origin);
        using (var workbook = new XLWorkbook())
        {
            WriteConfig(workbook, steps); WriteRequest(workbook); WriteResponse(workbook); WriteReadme(workbook, origin);
            workbook.SaveAs(Path.Combine(folder, workbookName));
        }
        File.WriteAllText(Path.Combine(folder, "README.md"),
            $"# Sample suite (all step types)\n\nEvery testcase shows one step type; the `note` column of the config sheet explains each step.\n\n1. Open the editor, press **Mock server…**, open `{MockConfigFile}` from this folder and press Run (port {port}).\n2. Run the suite. Everything passes without internet.\n\nThe SQL step uses the connection profile `{ProfileName}` (SQLite, `Files/sample.db`), registered in the central settings file when the suite is created.\n" +
            "ActionManual (testcase 10) is disabled: it waits for a person, so enable it when you want to try it.\n");
        return Path.Combine(folder, workbookName);
    }

    /// <summary>The small start: one testcase with one HTTP step and a mock server with the route it calls. Runs offline.</summary>
    public static string BuildSimple(string folder, string workbookName = LoadTestingTool.Editing.SuiteNames.Workbook, int port = DefaultPort)
    {
        folder = Path.GetFullPath(folder);
        foreach (var sub in new[] { "Templates", "Files", "Inputs", "Artifacts", "History", "Logs", "Results" }) Directory.CreateDirectory(Path.Combine(folder, sub));
        var origin = $"http://127.0.0.1:{port}";
        File.WriteAllText(Path.Combine(folder, "Templates", "empty.json"), "{}\n");
        new MockServerConfig
        {
            Name = "SimpleInstance", Port = port,
            Routes = [new() { Name = "Get user", Method = "GET", Path = "/users/{id}", Response = new MockResponse { Body = "{\"id\":\"{{path.id}}\",\"name\":\"Ann\",\"active\":true}" } }]
        }.Save(Path.Combine(folder, MockConfigFile));
        using (var workbook = new XLWorkbook())
        {
            WriteConfig(workbook, [new(1, "FirstTest", "GetUser", "HTTP", "empty.json", origin + "/users/<From_request_userid_r>", Expected: "200", Note: "One HTTP GET. The user id comes from this row's request data (<From_request_userid_r>); the response sheet checks the answer.")]);
            var request = workbook.Worksheets.Add("request");
            string[] rh = ["testcaseindex", "testcase", "dataid", "userid"];
            for (var c = 0; c < rh.Length; c++) request.Cell(1, c + 1).Value = rh[c];
            object[][] rows = [[1, "FirstTest", "U1", "7"], [1, "FirstTest", "U2", "8"]];
            for (var r = 0; r < rows.Length; r++) for (var c = 0; c < rows[r].Length; c++) request.Cell(r + 2, c + 1).Value = XLCellValue.FromObject(rows[r][c]);
            Style(request, rh.Length);
            var response = workbook.Worksheets.Add("response");
            string[] ph = ["testcaseindex", "testcase", "dataid", "{eq}GetUser.statusCode", "{eq}GetUser.name", "{eq}GetUser.id"];
            for (var c = 0; c < ph.Length; c++) response.Cell(1, c + 1).Value = ph[c];
            object[][] answers = [[1, "FirstTest", "U1", 200, "Ann", "7"], [1, "FirstTest", "U2", 200, "Ann", "8"]];
            for (var r = 0; r < answers.Length; r++) for (var c = 0; c < answers[r].Length; c++) response.Cell(r + 2, c + 1).Value = XLCellValue.FromObject(answers[r][c]);
            Style(response, ph.Length);
            var readme = workbook.Worksheets.Add("README");
            string[][] lines = [["Simple suite", "One testcase, one HTTP step, two data rows."], ["Before you run", $"Start the mock server (editor: Mock server… > open {MockConfigFile} > Run). It listens on {origin}."], ["Next", "Add steps in the editor, or create the Complex suite to see every step type."]];
            for (var r = 0; r < lines.Length; r++) { readme.Cell(r + 1, 1).Value = lines[r][0]; readme.Cell(r + 1, 2).Value = lines[r][1]; }
            readme.Column(1).Width = 20; readme.Column(2).Width = 110;
            workbook.SaveAs(Path.Combine(folder, workbookName));
        }
        File.WriteAllText(Path.Combine(folder, "README.md"), $"# Simple instance\n\nOne HTTP step. Open the editor, press **Mock server…**, open `{MockConfigFile}` from this folder and press Run, then run the suite.\n");
        return Path.Combine(folder, workbookName);
    }

    /// <summary>
    /// Browser step 1 reads an order from a web page and leaves the browser open (shared); a REST step asks the mock server for an approval code
    /// with those values; Browser step 3 carries on in the same page (the note typed in step 1 is still there), enters the code and closes the browser.
    /// </summary>
    public static string BuildSharedBrowser(string folder, string workbookName = LoadTestingTool.Editing.SuiteNames.Workbook, int port = DefaultPort, bool chain = false, string browserOptions = "")
    {
        folder = Path.GetFullPath(folder);
        foreach (var sub in new[] { "Templates", "Files", "Inputs", "Artifacts", "History", "Logs", "Results" }) Directory.CreateDirectory(Path.Combine(folder, sub));
        var origin = $"http://127.0.0.1:{port}";
        File.WriteAllText(Path.Combine(folder, "Templates", "empty.json"), "{}\n");
        File.WriteAllText(Path.Combine(folder, "Templates", "read-order.csx"),
            $"// Step 1: open the order page, report what it shows (a response column judges it), and type a note. The browser stays open: this step shares it.\n" +
            $"await page.GotoAsync(\"{origin}/shop?order=_orderid_\");\n" +
            "await Capture(\"orderId\", await page.Locator(\"#order-id\").InnerTextAsync(), page.Locator(\"#order-id\"));\n" +
            "await Capture(\"total\", await page.Locator(\"#total\").InnerTextAsync(), page.Locator(\"#total\"));\n" +
            "await page.Locator(\"#note\").FillAsync(\"written in step 1\");\n");
        File.WriteAllText(Path.Combine(folder, "Templates", "use-approval.csx"),
            "// Step 3: works in the browser of step 1, on the same page: the note typed there is still in the field.\n" +
            "await page.Locator(\"#code\").FillAsync(\"_approvalCode_\");\n" +
            "await page.GetByRole(AriaRole.Button, new() { Name = \"Approve\" }).ClickAsync();\n" +
            "await Capture(\"result\", await page.Locator(\"#result\").InnerTextAsync(), page.Locator(\"#result\"));\n" +
            "await Capture(\"note\", await page.Locator(\"#note\").InputValueAsync(), page.Locator(\"#note\"));\n");

        const string page = "<!doctype html><html><head><meta charset=\"utf-8\"><title>Order</title></head><body><h1>Order</h1>" +
            "<p>Order: <b id=\"order-id\"></b></p><p>Total: <b id=\"total\"></b> EUR</p>" +
            "<p><label>Note <input id=\"note\"></label></p><p><label>Approval code <input id=\"code\"></label> <button id=\"approve\">Approve</button></p><p id=\"result\"></p>" +
            "<script>var totals={'O-100':'59.90','O-200':'120.00'};var order=new URLSearchParams(location.search).get('order')||'O-100';" +
            "document.getElementById('order-id').textContent=order;document.getElementById('total').textContent=totals[order]||'0.00';" +
            "document.getElementById('approve').onclick=function(){var c=document.getElementById('code').value;document.getElementById('result').textContent=c?'Approved: '+c:'Enter the code first';};</script></body></html>";
        new MockServerConfig
        {
            Name = "SharedBrowserInstance", Port = port,
            Routes =
            [
                new() { Name = "Order page", Method = "GET", Path = "/shop", Response = new MockResponse { ContentType = "text/html; charset=utf-8", Body = page } },
                new() { Name = "Approve order", Method = "POST", Path = "/api/approvals", Response = new MockResponse { Body = "{\"order\":\"{{query.order}}\",\"total\":\"{{query.total}}\",\"approvalCode\":\"AP-{{query.order}}\",\"status\":\"APPROVED\"}" } },
            ]
        }.Save(Path.Combine(folder, MockConfigFile));

        List<Step> steps =
        [
            new(1, "ApproveOrder", "ReadOrder", "Browser", "read-order.csx", Config: "{\"Browser\":\"chrome\",\"ShareBrowser\":\"yes\"" + browserOptions + "}", Note: "Browser step 1: opens the order page, reports the order id and the total (response columns judge them) and types a note. 'Share this browser with later steps' is on, so the browser stays open. Window = visible in the Browser tab shows it."),
            new(1, "ApproveOrder", "Approve", "HTTP", "empty.json", origin + "/api/approvals?order=<From_response_ReadOrder.orderId_r>&total=<From_response_ReadOrder.total_r>", "POST", Expected: "200", Config: "{\"outputs\":\"approvalCode=approvalCode\"}", Note: "REST step: sends the values step 1 read from the page and keeps the approval code it gets back as the variable approvalCode."),
            new(1, "ApproveOrder", "UseApproval", "Browser", "use-approval.csx", Config: "{\"Browser\":\"chrome\",\"UseBrowserOf\":\"ReadOrder\"," + (chain ? "\"ShareBrowser\":\"yes\"" : "\"CloseSharedBrowser\":\"yes\"") + browserOptions + "}", Note: "Browser step 3: 'Work in the browser of step' = ReadOrder, so it carries on in the same page (the note from step 1 is still in the field), enters the code from the REST step and closes that browser."),
        ];
        // a chain: a step that works in a shared browser shares it on, and the next step names that step
        if (chain) steps.Add(new(1, "ApproveOrder", "UseApprovalCopy", "Browser", "use-approval.csx", Config: "{\"Browser\":\"chrome\",\"UseBrowserOf\":\"UseApproval\",\"CloseSharedBrowser\":\"yes\"" + browserOptions + "}", Note: "Browser step 4: works in the browser of UseApproval, which shared it on."));
        using (var workbook = new XLWorkbook())
        {
            WriteConfig(workbook, steps);
            var request = workbook.Worksheets.Add("request");
            string[] rh = ["testcaseindex", "testcase", "dataid", "orderid"];
            for (var c = 0; c < rh.Length; c++) request.Cell(1, c + 1).Value = rh[c];
            object[][] rows = [[1, "ApproveOrder", "O1", "O-100"], [1, "ApproveOrder", "O2", "O-200"]];
            for (var r = 0; r < rows.Length; r++) for (var c = 0; c < rows[r].Length; c++) request.Cell(r + 2, c + 1).Value = XLCellValue.FromObject(rows[r][c]);
            Style(request, rh.Length);
            var response = workbook.Worksheets.Add("response");
            string[] ph = ["testcaseindex", "testcase", "dataid", "{eq}ReadOrder.orderId", "{eq}ReadOrder.total", "{eq}Approve.statusCode", "{eq}Approve.status", "{eq}UseApproval.result", "{eq}UseApproval.note"];
            for (var c = 0; c < ph.Length; c++) response.Cell(1, c + 1).Value = ph[c];
            object[][] answers = [[1, "ApproveOrder", "O1", "O-100", "59.90", 200, "APPROVED", "Approved: AP-O-100", "written in step 1"], [1, "ApproveOrder", "O2", "O-200", "120.00", 200, "APPROVED", "Approved: AP-O-200", "written in step 1"]];
            for (var r = 0; r < answers.Length; r++) for (var c = 0; c < answers[r].Length; c++) response.Cell(r + 2, c + 1).Value = XLCellValue.FromObject(answers[r][c]);
            Style(response, ph.Length);
            var readme = workbook.Worksheets.Add("README");
            string[][] lines = [["Shared browser", "Browser, REST, Browser: the last step carries on in the page of the first."], ["Before you run", $"Start the mock server (editor: Mock server… > open {MockConfigFile} > Run). It serves the order page and the approval route on {origin}. The Browser steps need Chrome (or install browsers from the Browser tab)."], ["Try", "In step 1 (Browser tab) set Window to visible to watch. Turn 'Share this browser' off: step 3 then fails with 'the browser of step ReadOrder is not open'."]];
            for (var r = 0; r < lines.Length; r++) { readme.Cell(r + 1, 1).Value = lines[r][0]; readme.Cell(r + 1, 2).Value = lines[r][1]; }
            readme.Column(1).Width = 20; readme.Column(2).Width = 110;
            workbook.SaveAs(Path.Combine(folder, workbookName));
        }
        File.WriteAllText(Path.Combine(folder, "README.md"), $"# Shared browser instance\n\nOne testcase, three steps, two data rows: **ReadOrder** (Browser, shares its browser) reads an order from a page, **Approve** (HTTP) sends it to the mock server and keeps the approval code, **UseApproval** (Browser, works in the browser of ReadOrder) enters the code on the same page and closes the browser.\n\nOpen the editor, press **Mock server…**, open `{MockConfigFile}` from this folder and press Run, then run the suite.\n");
        return Path.Combine(folder, workbookName);
    }

    /// <summary>
    /// The smart scenarios (<see cref="MockSmartSite"/>): seven testcases of one Web step each (How it runs = Hybrid load, three rows: row 1 the browser user,
    /// the others replay), against the mock server of the instance. Each shows one smart part: the local AI's choice, Why rows failed (three causes),
    /// the suggestions, the noise list and a change in View requests.
    /// </summary>
    public static string BuildSmartScenarios(string folder, string workbookName = LoadTestingTool.Editing.SuiteNames.Workbook, int port = SmartPort)
    {
        folder = Path.GetFullPath(folder);
        foreach (var sub in new[] { "Templates", "Files", "Inputs", "Artifacts", "History", "Logs", "Results" }) Directory.CreateDirectory(Path.Combine(folder, sub));
        var origin = $"http://127.0.0.1:{port}";
        MockSmartSite.EnsureDatabase(folder);
        new MockServerConfig { Name = "SmartScenarios", Port = port, Routes = MockSmartSite.Routes() }.Save(Path.Combine(folder, MockConfigFile));

        // one script per testcase: a hybrid recording is kept per script (Templates/<script>.hybrid.json)
        (int Index, string Case, string Step, string Variant, string Script, string[] Owners, string Extra, string Note)[] cases =
        [
            (1, "AI_ChooseValue", "AiCases", "ai", "smart-ai.csx", ["anna", "bertil", "cecilia"], "",
                "The case page shows a colleague's newest case first, in the same table as yours. Tools → Local AI = Smart linking: every row saves its sub case under its own case (the request line says 'chosen by the local AI among 2 candidates'). Off: rows 2 and 3 fail at Save sub case ('not yours'), and Why rows failed says 'a save the server did not take' (your test)."),
            (2, "Fail_SignIn", "SignInCases", "fail", "smart-fail-signin.csx", ["anna", "signin-bertil", "signin-cecilia"], "",
                "Rows 2 and 3 get the sign-in page when they save. Expected: they fail; Run Summary → Why rows failed: 'the server answered with its sign-in page' (the server)."),
            (3, "Fail_ServerError", "ErrorCases", "fail", "smart-fail-error.csx", ["anna", "error-bertil", "error-cecilia"], "",
                "Rows 2 and 3 get a 500 when they save. Expected: they fail; Why rows failed: 'the server failed (500)' (the server)."),
            (4, "Fail_Slow", "SlowCases", "fail", "smart-fail-slow.csx", ["anna", "slow-bertil", "slow-cecilia"], ",\"RequestTimeoutSeconds\":2",
                "Rows 2 and 3 wait 4 s for the save; the step allows 2 s (RequestTimeoutSeconds). Expected: they fail; Why rows failed: 'no answer in time' (the server)."),
            (5, "Suggestions", "StampCases", "stamps", "smart-stamps.csx", ["anna", "bertil", "cecilia"], "",
                "The form adds a time stamp, a date, a GUID used once, and who handles it. First run: rows 2 and 3 fail ('already sent'). The Web tab → Requests lists suggestions ts, stamp, token, user: Use them (not user when all rows run as you) and run again: all pass."),
            (6, "Noise", "NoiseCases", "noise", "smart-noise.csx", ["anna", "bertil", "cecilia"], "",
                "Every page pulls a keep-alive, a tracking call, an empty frame, a style and a picture. After a run, the Web tab → Requests lists them as noise; Use all and run again: the load users no longer send them, and all pass."),
            (7, "MyChange", "CheckCases", "check", "smart-check.csx", ["anna", "bertil", "cecilia"], "",
                "The sub case form sends check = parent × 7 + 3, made by script. First run: rows 2 and 3 fail ('check number is wrong'). View requests… → POST /smart/check/subcase_save.asp → in the body put check={{= (int.Parse(parentId) * 7 + 3).ToString() }} (use the name the body has for the parent, here parentId) → Save my change. Record again and run: all pass, and the change stays on every new recording."),
        ];
        var steps = new List<Step>();
        foreach (var c in cases)
        {
            File.WriteAllText(Path.Combine(folder, "Templates", c.Script), MockSmartSite.Script(origin, c.Variant));
            steps.Add(new(c.Index, c.Case, c.Step, "Browser", c.Script, Config: "{\"Browser\":\"chrome\",\"HybridLoad\":\"yes\"" + c.Extra + "}", Note: c.Note, StopOnFailure: false));
        }
        using (var workbook = new XLWorkbook())
        {
            WriteConfig(workbook, steps, threads: 3, timeout: 120);
            var request = workbook.Worksheets.Add("request");
            string[] rh = ["testcaseindex", "testcase", "dataid", "owner"];
            for (var c = 0; c < rh.Length; c++) request.Cell(1, c + 1).Value = rh[c];
            var r = 2;
            foreach (var c in cases)
                for (var i = 0; i < c.Owners.Length; i++)
                {
                    object[] values = [c.Index, c.Case, $"{c.Variant.ToUpperInvariant()[0]}{c.Index}-{i + 1}", c.Owners[i]];
                    for (var k = 0; k < values.Length; k++) request.Cell(r, k + 1).Value = XLCellValue.FromObject(values[k]);
                    r++;
                }
            Style(request, rh.Length);
            var response = workbook.Worksheets.Add("response");   // no checks of answers: the hybrid's own page checks judge the rows
            string[] ph = ["testcaseindex", "testcase", "dataid"];
            for (var c = 0; c < ph.Length; c++) response.Cell(1, c + 1).Value = ph[c];
            for (var row = 2; row < r; row++)
                for (var c = 1; c <= 3; c++) response.Cell(row, c).Value = request.Cell(row, c).Value;
            Style(response, ph.Length);
            var readme = workbook.Worksheets.Add("README");
            string[][] lines =
            [
                ["Hybrid smart scenarios", "Seven testcases, one Web step each (How it runs = Hybrid load). Row 1 of each runs a real browser and records; rows 2 and 3 send its requests without a browser."],
                ["Before you run", $"Editor → Mock server… → open {MockConfigFile} from this folder → Run (port {port}). The Web steps need Chrome. To start the case numbers at 4711 again: Mock server → Databases → smartcases → Reset."],
                ["Local AI", "Testcase AI_ChooseValue needs Tools → Local AI = Smart linking to pass; with it off it shows the failure the AI fixes."],
                ["Expected failures", "Fail_SignIn, Fail_ServerError and Fail_Slow fail on purpose (rows 2 and 3): open the Run Summary → Why rows failed. Suggestions, Noise and MyChange fail on the first run until you use what the tool suggests (see each step's note)."],
                ["Site", $"{origin}{MockSmartSite.DefaultPath} links to the five sites; {origin}{MockSmartSite.DefaultPath}/report.asp lists every case with its sub cases."],
            ];
            for (var i = 0; i < lines.Length; i++) { readme.Cell(i + 1, 1).Value = lines[i][0]; readme.Cell(i + 1, 2).Value = lines[i][1]; }
            readme.Column(1).Width = 24; readme.Column(2).Width = 120;
            workbook.SaveAs(Path.Combine(folder, workbookName));
        }
        File.WriteAllText(Path.Combine(folder, "README.md"),
            "# Hybrid smart scenarios\n\n" +
            $"A mock server site (`{MockConfigFile}`, port {port}, database `smartcases`) and a workbook of seven testcases, each one Web step with **How it runs = Hybrid load** and three rows. Row 1 is the browser user (it records); rows 2 and 3 replay its requests. Each testcase makes one smart part of the hybrid load work:\n\n" +
            "| Testcase | The site | What to look at |\n|---|---|---|\n" +
            string.Concat(cases.Select(c => $"| {c.Case} | `/smart/{c.Variant}` | {c.Note.Replace("|", "/")} |\n")) +
            $"\n**Before you run:** editor → **Mock server…** → open `{MockConfigFile}` from this folder → **Run**. Chrome must be installed. Tools → Local AI decides testcase AI_ChooseValue.\n\n" +
            "**Again from the start:** Mock server → Databases → `smartcases` → Reset (case numbers from 4711), and Record again (or delete `Templates/*.hybrid.json`).\n");
        return Path.Combine(folder, workbookName);
    }

    private static MockServerConfig MockConfig(int port) => new()
    {
        Name = "SampleInstance", Port = port,
        Routes =
        [
            new() { Name = "Get order", Method = "GET", Path = "/orders/{id}", Response = new MockResponse { Body = "{\"id\":\"{{path.id}}\",\"status\":\"CREATED\",\"total\":59.9,\"customer\":{\"id\":\"C1\",\"city\":\"Berlin\"},\"lines\":[{\"sku\":\"SKU-1\",\"qty\":2},{\"sku\":\"SKU-2\",\"qty\":1}]}" } },
            new() { Name = "Create order", Method = "POST", Path = "/orders", Response = new MockResponse { Status = 201, Body = "{\"id\":\"O-NEW\",\"customer\":\"{{json.customer}}\",\"sku\":\"{{json.sku}}\",\"qty\":{{json.qty}},\"status\":\"CREATED\"}" } },
            new() { Name = "Echo", Method = "GET", Path = "/echo/{x}", Response = new MockResponse { Body = "{\"echo\":\"{{path.x}}\"}" } },
            new() { Name = "Items", Method = "GET", Path = "/items", Response = new MockResponse { Body = "{\"id\":\"A7\",\"count\":3,\"items\":[\"a\",\"b\",\"c\"]}" } },
            new() { Name = "SOAP: missing order", Method = "POST", Path = "/Orders.svc", Conditions = [new MockCondition { Source = "xml", Name = "GetOrder.OrderId", Op = "equals", Value = "NOPE" }],
                Response = new MockResponse { Status = 500, ContentType = "text/xml; charset=utf-8", Body = "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body><s:Fault><faultcode>s:Client</faultcode><faultstring>Order {{xml.GetOrder.OrderId}} not found</faultstring></s:Fault></s:Body></s:Envelope>" } },
            new() { Name = "SOAP: GetOrder", Method = "POST", Path = "/Orders.svc", Conditions = [new MockCondition { Source = "soap", Name = "operation", Op = "equals", Value = "GetOrder" }],
                Response = new MockResponse { ContentType = "text/xml; charset=utf-8", Body = "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body><GetOrderResponse xmlns=\"http://shop.example/\"><Id>{{xml.GetOrder.OrderId}}</Id><Status>SHIPPED</Status></GetOrderResponse></s:Body></s:Envelope>" } },
            new() { Name = "GraphQL: GetOrder", Method = "POST", Path = "/graphql", Conditions = [new MockCondition { Source = "graphql", Name = "operation", Op = "equals", Value = "GetOrder" }],
                Response = new MockResponse { Body = "{\"data\":{\"order\":{\"id\":\"{{json.variables.id}}\",\"status\":\"PAID\"}}}" } },
            new() { Name = "Poll", Method = "GET", Path = "/slow", Response = new MockResponse { Body = "{\"state\":\"DONE\"}", DelayMs = 150 } },
        ]
    };

    private static List<Step> Steps(string o)
    {
        var s = new List<Step>();
        // 1 HTTP
        s.Add(new(1, "Http", "GetOrder", "HTTP", "empty.json", o + "/orders/<From_request_orderid_r>", Expected: "200", Note: "HTTP GET. The URL takes the order id from this row's request data (<From_request_orderid_r>). Asserted by the response sheet."));
        s.Add(new(1, "Http", "CreateOrder", "HTTP", "order.json", o + "/orders", "POST", Expected: "201", Note: "HTTP POST with a template: order.json, where _customer_, _sku_ and _qty_ are filled from the request sheet. The mock server answers 201."));
        // 2 chaining
        s.Add(new(2, "Chaining", "Fetch", "HTTP", "empty.json", o + "/items", Config: "{\"outputs\":\"firstId=id,cnt=count\"}", Note: "Outputs: the stepconfig keeps values of this response as variables (_firstId_, _cnt_) for later steps."));
        s.Add(new(2, "Chaining", "UseOutput", "HTTP", "empty.json", o + "/echo/_firstId_?count=_cnt_", Note: "Uses the variables the previous step kept. Another way: <From_response_Fetch.id_r> reads straight from that step's response."));
        // 3 WCF
        s.Add(new(3, "Wcf", "GetOrderSoap", "WCF", "get-order.xml", o + "/Orders.svc", "POST", "xml", Config: "{\"SoapAction\":\"http://shop.example/IOrders/GetOrder\"}", Note: "WCF/SOAP. The template is the Body content; the runner wraps it in an envelope and sends the SOAPAction. Response fields are asserted as GetOrderResponse.Id and so on."));
        s.Add(new(3, "Wcf", "GetMissingSoap", "WCF", "get-order.xml", o + "/Orders.svc", "POST", "xml", Expected: "500", Config: "{\"SoapAction\":\"http://shop.example/IOrders/GetOrder\"}", Note: "A SOAP Fault is an expected result here (expectedstatus 500). Its own request column (GetMissingSoap.orderid = NOPE) makes the mock server answer with a fault; its text is asserted."));
        // 4 GraphQL
        s.Add(new(4, "GraphQl", "GetOrderGql", "GraphQL", "get-order.graphql", Url: o + "/graphql", Verb: "POST", Config: "{\"OperationName\":\"GetOrder\",\"Variables\":{\"id\":\"_orderid_\"}}", Note: "GraphQL. The query is the template Templates/get-order.graphql, variables come from the request sheet. Asserted as data.order.status."));
        // 5 SQL
        s.Add(new(5, "Sql", "OrdersOfCustomer", "SQL", "orders-of-customer.sql", Config: "{\"Provider\":\"Sqlite\",\"ConnectionString\":\"Data Source=Files/sample.db\",\"Parameters\":{\"c\":\"_customer_\"},\"Outputs\":{\"firstOrder\":\"id\"}}", Note: "SQL on SQLite (Files/sample.db). @c is a parameter filled from the request sheet; Outputs keeps the first order id as _firstOrder_. #count asserts the number of rows."));
        s.Add(new(5, "Sql", "UseDbValue", "HTTP", "empty.json", o + "/orders/_firstOrder_", Note: "Takes the value the SQL step kept and uses it in an HTTP call: the usual way to mix database data and API calls."));
        // 6 File
        s.Add(new(6, "File", "WriteText", "File", Config: "{\"Action\":\"Write\",\"Path\":\"Artifacts/sample-output.txt\",\"Content\":\"first line\\n\"}", Note: "File Write: creates Artifacts/sample-output.txt."));
        s.Add(new(6, "File", "AppendText", "File", Config: "{\"Action\":\"Append\",\"Path\":\"Artifacts/sample-output.txt\",\"Content\":\"second line\\n\"}", Note: "File Append: adds a line."));
        s.Add(new(6, "File", "ReadText", "File", Config: "{\"Action\":\"Read\",\"Path\":\"Artifacts/sample-output.txt\",\"OutputVariable\":\"textData\"}", Note: "File Read: puts the content in the variable _textData_."));
        s.Add(new(6, "File", "ReadJson", "File", Config: "{\"Action\":\"Json\",\"Path\":\"Files/payload.json\",\"OutputVariable\":\"customerId\",\"JsonPath\":\"$.customer.id\"}", Note: "File Json: reads one value of a JSON file with a JsonPath into _customerId_."));
        s.Add(new(6, "File", "InfoFile", "File", Config: "{\"Action\":\"Info\",\"Path\":\"Files/people.csv\"}", Note: "File Info: properties of any file (name, size, dates, hash, and rows/columns of a CSV). Read them as <From_response_InfoFile.sizeBytes_r>."));
        s.Add(new(6, "File", "ReadCsv", "File", Config: "{\"Action\":\"Read\",\"Path\":\"Files/people.csv\",\"ReturnAs\":\"rows\"}", Note: "File Read of a CSV as rows: {\"rows\":[{id,name,email}, ...]}. The same works for Excel; Word and PDF give text, paragraphs, tables or pages."));
        s.Add(new(6, "File", "WriteExcel", "File", Config: "{\"Action\":\"Write\",\"Path\":\"Artifacts/people.xlsx\",\"Content\":\"id,name\\n1,Ann\\n2,Bob\\n\",\"Sheet\":\"People\"}", Note: "File Write: the extension decides the format (.xlsx, .docx, .pdf, .csv). Here CSV text becomes an Excel sheet."));
        s.Add(new(6, "File", "UseFileValue", "HTTP", "empty.json", o + "/echo/_customerId_", Note: "Uses the value read from the file."));
        // 7 Script
        s.Add(new(7, "Script", "Calc", "Script", "calc.csx", Note: "C# script (the template Templates/calc.csx). The returned object is the response, so total and label can be asserted like any response field."));
        // 8 If
        s.Add(new(8, "If", "Fetch", "HTTP", "empty.json", o + "/items", Note: "Control steps: first an ordinary call whose response the If looks at."));
        s.Add(new(8, "If", "Check", "If", Condition: "<From_response_Fetch.count_r> gt 2", Note: "If: the steps with parent 'Check' run when the condition is true, the ones with parent 'Check:else' when it is false."));
        s.Add(new(8, "If", "ThenPath", "HTTP", "empty.json", o + "/echo/then", Parent: "Check", Note: "Runs: count is 3."));
        s.Add(new(8, "If", "ElsePath", "HTTP", "empty.json", o + "/echo/else", Parent: "Check:else", Note: "Skipped: this is the else branch."));
        // 9 loops
        s.Add(new(9, "Loops", "Fetch", "HTTP", "empty.json", o + "/items", Note: "An ordinary call first: the ForEach below loops over the array in its response."));
        s.Add(new(9, "Loops", "Count", "For", Config: "from=1;to=5;stopwhen=_i_ eq 3", Note: "For: _i_ runs 1..5 and stops after the round where _i_ is 3, so three child calls are sent."));
        s.Add(new(9, "Loops", "EachCount", "HTTP", "empty.json", o + "/echo/count-_i_", Parent: "Count", Note: "Child of the For loop (parent = Count)."));
        s.Add(new(9, "Loops", "Each", "ForEach", Config: "items=<From_response_Fetch.items_r>;var=item", Note: "ForEach over the array of the Fetch response (a, b, c)."));
        s.Add(new(9, "Loops", "EachItem", "HTTP", "empty.json", o + "/echo/item-_item_", Parent: "Each", Note: "Child of the ForEach: one call per item."));
        s.Add(new(9, "Loops", "EachPerson", "ForEach", Config: "file=people.csv;var=item", Note: "ForEach over the rows of a data file (CSV, Excel or JSON). Each round has _item.id_, _item.name_ and _item.email_."));
        s.Add(new(9, "Loops", "EchoPerson", "HTTP", "empty.json", o + "/echo/_item.name_", Parent: "EachPerson", Note: "Child of EachPerson: one call per row of people.csv."));
        s.Add(new(9, "Loops", "Wait", "While", Condition: "<From_response_Poll.state_r> ne DONE", Config: "max=5;delayms=50", Note: "While: repeats its children while the condition holds. The poll answers DONE on the first pass, so the loop ends after one round; max stops runaway loops."));
        s.Add(new(9, "Loops", "Poll", "HTTP", "empty.json", o + "/slow", Parent: "Wait", Note: "Child of the While loop."));
        // 10 manual
        s.Add(new(10, "Manual", "OrderToCheck", "HTTP", "empty.json", o + "/orders/O1", Expected: "200", Note: "Fetches the order the person is asked about. (A testcase needs at least one enabled step to run.)"));
        s.Add(new(10, "Manual", "AskPerson", "ActionManual", Config: "{\"Message\":\"_message_\"}", Enabled: false, Note: "ActionManual waits for a person to confirm something; the Message above is what the person sees. Disabled so unattended runs do not stop; enable it to try. Untick Stop on failure to carry on after a Fail."));
        return s;
    }

    internal static void WriteConfig(XLWorkbook w, List<Step> steps, int threads = 1, int timeout = 30)
    {
        var sheet = w.Worksheets.Add("config");
        for (var c = 0; c < Headers.Length; c++) sheet.Cell(1, c + 1).Value = Headers[c];
        var row = 2;
        foreach (var st in steps)
        {
            object[] values = [st.Index, st.Case, st.Name, st.Type, st.Template, st.Url, st.Verb, st.Content, threads, 1, 0, st.Expected, st.StopOnFailure, st.Enabled, timeout, "Test", st.Parent, st.Condition, st.Config, "application/json", "application/json", true, st.Note];
            for (var c = 0; c < values.Length; c++)
            {
                if (values[c] is string text && text.Length == 0) continue;
                sheet.Cell(row, c + 1).Value = XLCellValue.FromObject(values[c]);
            }
            row++;
        }
        Style(sheet, Headers.Length);
    }

    private static void WriteRequest(XLWorkbook w)
    {
        var s = w.Worksheets.Add("request");
        string[] h = ["testcaseindex", "testcase", "dataid", "orderid", "customer", "sku", "qty", "GetMissingSoap.orderid", "AskPerson.message"];
        for (var c = 0; c < h.Length; c++) s.Cell(1, c + 1).Value = h[c];
        object[][] rows =
        [
            [1, "Http", "H1", "O1", "C1", "SKU-1", 2], [1, "Http", "H2", "O2", "C2", "SKU-9", 5],
            [2, "Chaining", "C1", null!, null!, null!, null!],
            [3, "Wcf", "W1", "O42", null!, null!, null!, "NOPE"],
            [4, "GraphQl", "G1", "O7", null!, null!, null!],
            [5, "Sql", "S1", null!, "C1", null!, null!],
            [6, "File", "F1", null!, null!, null!, null!],
            [7, "Script", "X1", null!, null!, null!, null!],
            [8, "If", "I1", null!, null!, null!, null!],
            [9, "Loops", "L1", null!, null!, null!, null!],
            [10, "Manual", "M1", null!, null!, null!, null!, null!, "Open the order screen and check that order O1 shows CREATED, then press Pass or Fail."],
        ];
        for (var r = 0; r < rows.Length; r++)
            for (var c = 0; c < rows[r].Length; c++) if (rows[r][c] is { } v) s.Cell(r + 2, c + 1).Value = XLCellValue.FromObject(v);
        Style(s, h.Length);
    }

    private static void WriteResponse(XLWorkbook w)
    {
        var s = w.Worksheets.Add("response");
        string[] h =
        [
            "testcaseindex", "testcase", "dataid",
            "{eq}GetOrder.statusCode", "{eq}GetOrder.status", "{gte}GetOrder.lines.#count", "{eq}GetOrder.customer.city", "{eq}CreateOrder.statusCode", "{eq}CreateOrder.sku",
            "{eq}GetOrderSoap.GetOrderResponse.Status", "{eq}GetOrderSoap.GetOrderResponse.Id", "{eq}GetMissingSoap.statusCode", "{eq}GetMissingSoap.Fault.faultstring",
            "{eq}GetOrderGql.data.order.status", "{eq}GetOrderGql.data.order.id",
            "{eq}OrdersOfCustomer.#count", "{eq}Calc.total", "{eq}Calc.label"
        ];
        for (var c = 0; c < h.Length; c++) s.Cell(1, c + 1).Value = h[c];
        void Put(int row, params (string header, object value)[] cells)
        {
            foreach (var (header, value) in cells) s.Cell(row, Array.IndexOf(h, header) + 1).Value = XLCellValue.FromObject(value);
        }
        s.Cell(2, 1).Value = 1; s.Cell(2, 2).Value = "Http"; s.Cell(2, 3).Value = "H1";
        Put(2, ("{eq}GetOrder.statusCode", 200), ("{eq}GetOrder.status", "CREATED"), ("{gte}GetOrder.lines.#count", 2), ("{eq}GetOrder.customer.city", "Berlin"), ("{eq}CreateOrder.statusCode", 201), ("{eq}CreateOrder.sku", "SKU-1"));
        s.Cell(3, 1).Value = 1; s.Cell(3, 2).Value = "Http"; s.Cell(3, 3).Value = "H2";
        Put(3, ("{eq}GetOrder.statusCode", 200), ("{eq}GetOrder.status", "PAID {or} CREATED"), ("{gte}GetOrder.lines.#count", 2), ("{eq}GetOrder.customer.city", "Berlin"), ("{eq}CreateOrder.statusCode", 201), ("{eq}CreateOrder.sku", "SKU-9"));
        s.Cell(4, 1).Value = 3; s.Cell(4, 2).Value = "Wcf"; s.Cell(4, 3).Value = "W1";
        Put(4, ("{eq}GetOrderSoap.GetOrderResponse.Status", "SHIPPED"), ("{eq}GetOrderSoap.GetOrderResponse.Id", "O42"), ("{eq}GetMissingSoap.statusCode", 500), ("{eq}GetMissingSoap.Fault.faultstring", "Order NOPE not found"));
        s.Cell(5, 1).Value = 4; s.Cell(5, 2).Value = "GraphQl"; s.Cell(5, 3).Value = "G1";
        Put(5, ("{eq}GetOrderGql.data.order.status", "PAID"), ("{eq}GetOrderGql.data.order.id", "O7"));
        s.Cell(6, 1).Value = 5; s.Cell(6, 2).Value = "Sql"; s.Cell(6, 3).Value = "S1";
        Put(6, ("{eq}OrdersOfCustomer.#count", 2));
        s.Cell(7, 1).Value = 7; s.Cell(7, 2).Value = "Script"; s.Cell(7, 3).Value = "X1";
        Put(7, ("{eq}Calc.total", 42), ("{eq}Calc.label", "answer"));
        foreach (var (index, name, id) in new[] { (2, "Chaining", "C1"), (6, "File", "F1"), (8, "If", "I1"), (9, "Loops", "L1"), (10, "Manual", "M1") })
        {
            var row = s.LastRowUsed()!.RowNumber() + 1;
            s.Cell(row, 1).Value = index; s.Cell(row, 2).Value = name; s.Cell(row, 3).Value = id;
        }
        Style(s, h.Length);
    }

    private static void WriteReadme(XLWorkbook w, string origin)
    {
        var s = w.Worksheets.Add("README");
        string[][] rows =
        [
            ["Sample suite", "One working testcase per step type; read the note column of the config sheet."],
            ["Before you run", $"Start the mock server (editor: Mock server… > open {MockConfigFile} > Run). It listens on {origin}."],
            ["1 Http", "GET and POST, request data, templates, expected columns, #count"],
            ["2 Chaining", "Outputs and <From_response_…_r>"],
            ["3 Wcf", "SOAP envelope, SOAPAction, fault as expected result"],
            ["4 GraphQl", "Query file, variables, one /graphql path answering by operation"],
            ["5 Sql", "SQLite sample database, parameters, outputs"],
            ["6 File", "Write, Append, Read, Json, Info, Read as rows, Write Excel"],
            ["7 Script", "C# script returning an object"],
            ["8 If, 9 Loops", "If/else, For, ForEach (list, response or data file), While"],
            ["Expected values", "Row H2 of testcase 1 uses PAID {or} CREATED: several accepted values in one cell"],
            ["10 Manual", "ActionManual with a message (disabled)"],
        ];
        for (var r = 0; r < rows.Length; r++) { s.Cell(r + 1, 1).Value = rows[r][0]; s.Cell(r + 1, 2).Value = rows[r][1]; }
        s.Column(1).Width = 20; s.Column(2).Width = 110;
    }

    internal static void Style(IXLWorksheet sheet, int columns)
    {
        var header = sheet.Range(1, 1, 1, columns);
        header.Style.Font.Bold = true;
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#D9EAF7");
        sheet.SheetView.FreezeRows(1);
        sheet.Columns(1, columns).AdjustToContents(1, 30);
    }
}
