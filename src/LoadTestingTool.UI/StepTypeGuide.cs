using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace LoadTestingTool.UI;

/// <summary>How to fill in a step of each type: the fields that matter, what goes where, and a working example of the Step config.</summary>
public static class StepTypeGuide
{
    public sealed record Guide(string Title, string[] Steps, string? ExampleConfig, string? ExampleNote = null);

    private static readonly IReadOnlyDictionary<string, Guide> Guides = new Dictionary<string, Guide>(StringComparer.OrdinalIgnoreCase)
    {
        ["http"] = new("HTTP step",
        [
            "Verb: GET, POST, PUT, PATCH or DELETE. Target URL: the full address; it may hold _variable_ placeholders (a column of this step in the request sheet) and <From_response_Step.path> references to an earlier step.",
            "Template: the file in the Templates folder with the request body, e.g. create.json. Leave it empty for GET and DELETE. Its _name_ placeholders are filled from the data row.",
            "Body format (content type): application/json for JSON. Choose multipart/form-data to define form parts below.",
            "Expected status: the status the step must return, e.g. 201. Empty accepts any 2xx.",
            "Headers: extra request headers, a name and a value each, e.g. Authorization = Bearer _token_ (kept in the header_… columns of the config sheet).",
        ], null),

        ["wcf"] = new("WCF step (SOAP)",
        [
            "Target URL: the service endpoint, e.g. http://host/Orders.svc. The request is always POST.",
            "Template: an XML file in the Templates folder with the operation element, e.g. <GetOrder xmlns=\"http://tempuri.org/\"><OrderId>_orderId_</OrderId></GetOrder>. It is wrapped in a SOAP envelope for you; a template that already is an <Envelope> is sent as it is. _name_ placeholders are filled from the data row and escaped for XML.",
            "SOAP action: the operation's action (sent as the SOAPAction header for SOAP 1.1, as action= in the content type for 1.2). SOAP version: 1.1 (basicHttpBinding) or 1.2.",
            "User name / Password: optional, adds a WS-Security UsernameToken with a plain-text password to the header. Extra header XML goes in the SOAP header too.",
            "Expected response values: paths start at the body's first element, e.g. GetOrderResponse.Status or GetOrderResponse.Lines.Line[1].@sku; header elements are Header.<name>; a fault is Fault.faultstring (Fault.Reason.Text in SOAP 1.2). statusCode and response headers work as for HTTP.",
            "A SOAP fault fails the step with the fault text. For a negative test set Expected status to 500 and assert on Fault.faultstring.",
            "Only SOAP over HTTP(S) with basicHttp or wsHttp without message security is supported (no net.tcp, no WS-Security signing).",
        ], "{\n  \"SoapAction\": \"http://tempuri.org/IOrders/GetOrder\",\n  \"SoapVersion\": \"1.1\"\n}", "Use the Mock server window's SOAP button to get a service to call."),

        ["graphql"] = new("GraphQL step",
        [
            "Target URL: the GraphQL endpoint. Verb is normally POST.",
            "Query: use the Template, a Query file, or type it in the Query box. If several are set, the Query file wins over the Template, which wins over the Query box.",
            "Variables: a JSON object sent with the query. Use _*column*_ to read a request column as a typed value (numbers stay numbers).",
            "Operation name is only needed when the query holds several operations.",
        ], "{\n  \"OperationName\": \"GetUser\",\n  \"Inline\": \"query GetUser($id: ID!) { user(id: $id) { id name } }\",\n  \"Variables\": { \"id\": \"_*userId*_\" }\n}"),

        ["caseql"] = new("CaseQL step",
        [
            "Works like a GraphQL step: Target URL is the endpoint, the query comes from the Template, a Query file or the Query box.",
            "Variables is a JSON object and may use _*column*_ to read a request column.",
        ], "{\n  \"Inline\": \"query { cases { id status } }\",\n  \"Variables\": {}\n}"),

        ["sql"] = new("SQL step",
        [
            "Database and Connection string: SqlServer, PostgreSQL, Oracle, MySQL (MariaDB) or Sqlite, and the connection string with {password} where the password goes. Press Set password… once: the password is encrypted for this computer and user and decrypted in memory only when the step runs.",
            "Command type: Text for a normal statement, StoredProcedure to call a procedure.",
            "Command: the SQL text is the Template (Template tab). Write parameters as @name (Oracle: :name).",
            "Parameters: rows of a name and a value per @name; values may use _column_ placeholders.",
            "Outputs: copies result values into variables for later steps, as output name → variable name (a value of the first row, or rowsAffected for the number of changed rows).",
            "Result: a select gives its rows as a JSON array; an insert/update/delete gives {\"rowsAffected\": n}; several result sets give {\"resultSets\": [[…],[…]], \"rowsAffected\": n}.",
        ], "{\n  \"Provider\": \"SqlServer\",\n  \"ConnectionString\": \"Server=db1;Database=Shop;User Id=app;Password={password};TrustServerCertificate=true\",\n  \"CommandType\": \"Text\",\n  \"Parameters\": { \"id\": \"_userId_\" }\n}", "The Template holds the SQL: select Id, Email from Users where Id = @id. For a SQLite file use Provider Sqlite and Data Source=Files/my.db (no password needed; the Mock server window's Databases tab makes SQLite databases). Press Set password… to save the password encrypted: it can only be read on this computer by this user, so on another computer set it again."),

        ["file"] = new("File step",
        [
            "Action: Read (text), Json (one value of a JSON file), ReadBinary (a file reference that streams, nothing is loaded into memory), Info (the properties of any file: size, dates, type, SHA-256, and for images, Excel, Word, PDF, CSV and JSON more), Write, Append, WriteBinary or AppendBinary.",
            "File comes from: Fixed path = one file for every row. The data row = every row names its own file in the request column <Step>.file. A bare name (data.json) is read from the suite's Files folder; reading also works with a full path anywhere (C:\\Data\\a.pdf). Writing stays inside the workspace.",
            "Content: only for Write/Append (text) and WriteBinary/AppendBinary (Base64 or a file reference such as _payload_ where the column payload holds <From_response_ReadPdf.output_r>).",
            "Output: every File step answers to the constant name <Step>.output. Example: step ReadPdf (ReadBinary) -> later steps use <From_response_ReadPdf.output_r>; to check it, add the expected-value column {eq}ReadPdf.output in the response sheet (it is added when the step is created).",
            "Read of Excel, CSV, Word and PDF files: File = report.xlsx, Return as = rows gives {\"rows\":[…]}, one object per row (columns from the first row): <From_response_Sheet.rows[0].email_r> (Word: paragraphs[0].text, tables[0][1].city; PDF: pages[0].text; the whole list is Sheet.output). Options: Sheet (name or number), Cell range (A1:D20), First row has names, Delimiter, Max rows. csv = the sheet as CSV text. Word: text, paragraphs (with style), tables (rows of objects, first row = names) or markdown. PDF: text or pages ([{page, text}]). A Read of a .txt/.json/.csv file without Return as is plain text, as before.",
            "Write builds the file from its extension: report.xlsx (Excel), report.docx (Word), report.pdf, data.csv. Content can be rows - a JSON list of objects or {\"rows\":[…]}, for example <From_response_Rd.rows_r> from a Read step - or CSV text, or plain text (Word: '# Title' = heading, '- item' = bullet; PDF: one line per line, new pages as needed, Latin-1 characters). Excel: Sheet = the sheet name. Example: Read people.xlsx (Return as rows) -> Write people.csv with Content = _rows_ where the column rows = <From_response_Rd.rows_r>: Excel converted to CSV. Other files (.txt, .json, ...) are written as typed, as before. Writing stays inside the suite folder.",
            "Info: answers with JSON, so a later step reads one property: <From_response_Photo.image.width_r>, <From_response_Photo.sizeBytes_r>, <From_response_Report.sheets_r>, <From_response_Doc.pages_r>. Every file: name, extension, sizeBytes, created, modified, mimeType, sha256, kind. Images: image.width/height, exif.* (camera, date taken); GPS only when 'Include GPS position' is yes. Excel: sheets, sheetInfo (rows, columns). Word/PDF: title, author, pages. CSV/JSON: rows, columns. Example: Action Info, File photo.jpg, check {gte}image.width = 800.",
            "Sending a file with an HTTP step: give that step a request column, e.g. payload = <From_response_ReadPdf.output_r>, and write \"data\": \"_payload_\" in the template (JSON body: the file is streamed as Base64) or use the column as the Path of a multipart file part. No stars needed. The file must come from a File step of the same run.",
            "Example: ReadPdf (ReadBinary, File = invoice.pdf) -> Upload (HTTP POST, column payload = <From_response_ReadPdf.output_r>, template {\"name\":\"invoice\",\"data\":\"_payload_\"}) -> Archive (WriteBinary, File = Files/out/invoice.pdf, Content = _payload_).",
            "In any request cell you can also write <from_filepath>name (text), <from_filepath_base64>name, <from_filepath_binary>name (streams) or <from_filepath_json>data.json|$.user.id (one value of a JSON file) without a File step; the wizard's File menu inserts them.",
        ], "{\n  \"Action\": \"ReadBinary\",\n  \"Path\": \"invoice.pdf\"\n}", "Then use <From_response_<StepName>.output_r> in later steps. The older OutputVariable setting still works."),

        ["browser"] = new("Browser step",
        [
            "Drives a real browser (Chromium, Firefox or WebKit) with a Playwright C# script, for tests that need a page to click through.",
            "Record…: opens a browser; every click, typed text, tick and choice is listed as an action you can edit, reorder or give a request column, and the script is written for you. Passwords are never written into the script: they come from a request column named password.",
            "The script is the Template. page, context, browser and Runtime are ready to use; _column_ reads a request column; return a value to get <Step>.output. Screenshots of failures are saved in the Screenshots folder.",
            "Browsers must be installed on each computer that runs the step (Install browsers…, or  playwright install chromium  on a build machine).",
        ], "{\n  \"Browser\": \"chromium\",\n  \"Window\": \"headless\"\n}"),

        ["desktop"] = new("Desktop step",
        [
            "Drives a Windows program (WPF, WinForms, Win32, UWP, Electron…) with a C# script, through Windows UI Automation. It runs on Windows only.",
            "The script is the Template: Launch(path) starts the program, await Window(\"title\") picks its window, then await Click(\"id=btnOk\"), Fill(selector, text), Type, Select, Tick, ExpectText(selector, text), ExpectEnabled, WaitGone and Capture(name, value).",
            "A control is found by id= (automation id), name=, name~= (name contains), class=, type= (Button, Edit…) and index=; several parts are separated by ;  . Every wait looks again every 100 ms and fails after Wait (s) with what it waited for.",
            "Programs that draw their own screen: ExpectImage(name) compares with a saved picture (Baselines folder), ExpectImageAnywhere(name, selector) finds it anywhere in the window with the changing values left out, FindImage / ClickImage find and click a picture on the screen, ReadText / ExpectOcr / ReadImageText read text with OCR (whole picture, a region, or a picture file), FindText / ClickText / ExpectTextOnScreen find words on the screen, (needs tessdata/eng.traineddata).",
            "Smarter finding: several ways with || (id=a || label=User name || ocr=User) — a later way is used when an earlier one no longer fits, and the step says so; label= finds the input next to a text; @Screen.Control uses a name saved in Screens.json (Inspector… → Save to screen).",
            "More: Menu(\"File > Save as\"), TreeItem(\"A > B\"), Tab(\"Settings\"), Keys(\"Ctrl+S\"); grids: Table, Cell, SelectRow, ExpectCell, ExpectRowCount, ExpectTable(csv); waits: WaitIdle, WaitProgress, WaitChange, WaitEnabled, WaitWindowGone; Dialog rules ('Error => fail', 'Are you sure => Yes', a crash always fails); Attach(\"process\"), CloseRunning, CopyFile, ResetFolder, SetRegistry (System changes: allowed); ExpectFile, ExpectRegistry, ExpectEventLog, ExpectClipboard, ExpectExitCode; StartTimer / ExpectTime, ExpectWindowWithin, MemoryMb, CpuPercent, ExpectMemoryBelow; ExpectImage(name, ignore: \"x,y,w,h\").",
            "A failed ExpectText… is a FAIL row (expected, found) and the script goes on; anything else that goes wrong ends the step with a screenshot of the window.",
        ], "{\n  \"WaitSeconds\": 15,\n  \"Screenshot\": \"on failure\"\n}"),

        ["webflow"] = new("WebFlow step",
        [
            "Replays recorded HTTP requests of a web site one after the other as one user, without a browser. Meant for load tests of web sites.",
            "Record…: opens a browser, you click through the site, and the requests it sent are listed. Pictures, fonts, analytics and the Windows sign-in are hidden; tick the rest you want, edit them, and let Find values pick the values that travel from one answer to a later request (a token, an id).",
            "A request can use {{name}}: a value taken out of an earlier answer, or a request column of the data row (for example {{Search text}}).",
            "Every data row is one user: it has its own cookies and signs in with the Windows account of the runner (no password). The requests of the row, on every address, share that session.",
            "Each request is a pass/fail row. The response sheet can judge the last status (status), a request's status (requests[0].status) and the values taken out (csrf, orderId).",
        ], "{\n  \"RequestTimeoutSeconds\": 60,\n  \"StopOnError\": \"yes\"\n}"),

        ["script"] = new("Script step",
        [
            "Runs a C# script on this computer, with your rights. Only use suites from people you trust.",
            "Script: use the Template, a Script file in the workspace, or type the code in the Inline box. The file wins over the template, which wins over the inline code.",
            "Add variable…: adds a line such as  var orderId = \"_orderId_\";  at the top of the script. Pick a request column or a value of an earlier step and choose the C# name; the value always arrives as a string (quotes and line breaks are escaped for you). Use int.Parse(orderId) when you need a number.",
            "Output: the returned value is <Step>.output for later steps (<From_response_Calc.output_r>) and can be checked with the response column {eq}Calc.output. A returned object or list can be read by path, e.g. Calc.total.",
            "Example: var qty = \"_qty_\"; return int.Parse(qty) * 2;  with a request column Calc.qty = 21 gives Calc.output = 42.",
        ], "{\n  \"Inline\": \"var qty = \\\"_qty_\\\";\\nreturn int.Parse(qty) * 2;\"\n}"),

        ["if"] = new("If step",
        [
            "Runs the steps inside it only when the condition holds; the Else side runs when it does not.",
            "Condition: one or more comparisons, e.g. _status_ eq 200, \"<From_response_Login.role_r>\" ne admin, _country_ eq SE and not _skip_ eq yes. Build it row by row with Build condition…",
            "A value can come from the data row: the column Gate.who is written as _who_ in the condition.",
            "C# condition: start with cs: for full C#, e.g.  cs: <From_response_Login.statusCode_r> == \"200\" && _country_ == \"SE\".  The button Add variable… (visible for cs: conditions) puts  var country = \"_country_\";  in front and wraps the expression in return, so you can write  country == \"SE\"  afterwards.",
            "Output: <From_response_Gate.output_r> is true or false for later steps; the optional column {eq}Gate.output checks it (button Add output column). Example: an If inside a 1,000-round loop would write 1,000 rows; untick \"Write a result row\" (rows=no) when nothing checks the output.",
        ], null),

        ["for"] = new("For step",
        [
            "Repeats the steps inside it with a counter. From and To (or Count) say how many rounds; Step may be negative to count down; Variable name is the counter (default i, used as _i_).",
            "Examples: From 1, To 5 -> 1 2 3 4 5.   From 10, To 1, Step -3 -> 10 7 4 1.   Count 3 -> three rounds.   To = _rounds_ -> the column Loop.rounds of each data row decides.",
            "Stop when / Skip a round when: conditions such as i gte 3 (the variable name, or _i_) (like break / continue). Most rounds is capped by Max (default 10,000).",
            "Using the previous round: a step inside the loop may read a step further down in the same loop, e.g. Check reads <From_response_Save.id_r> where Save comes after it. Round 1 sees an empty value, from round 2 it is what Save returned the round before (no warning is given for this inside one loop).",
            "Output: <From_response_Loop.output_r> is the counter value and <From_response_Loop.index_r> the round counted from 0; the columns {eq}Loop.output / {eq}Loop.index check them every round (button Add output and index columns). Result rows can be switched off with Result rows = no.",
        ], "from=1;to=3;var=i"),

        ["call"] = new("Call step",
        [
            "Runs the steps of another testcase here, one after the other, in this row's own session: the cookies, the values taken from answers (<From_response_Login.token_r>) and the browser are shared with the steps around it. Write a login once as its own testcase and call it from every testcase that needs it.",
            "Testcase: the name of a testcase of this workbook (not this one). A testcase may call another one, up to 8 levels deep; a call back to a testcase that is already running is stopped.",
            "The called steps take their request columns from this row (the columns named Step.column, or shared columns): give the row what the called testcase's steps need, for example Login.user and Login.password. Their expected values come from the called testcase's own response sheet row with the same data id, when it has one.",
            "Untick the called testcase in the run list when you do not want it to run on its own as well.",
        ], "testcase=Login"),

        ["transaction"] = new("Transaction step",
        [
            "Groups the steps inside it into one named transaction with one time, like a business action in a load test (\"Open case\", \"Save case\"). It sends nothing itself.",
            "Name: what it is called in the report (empty = the step's name). Limit: the longest time it may take, 2000 (ms) or 2 s; when it takes longer the step fails. Empty: the time is only reported.",
            "The time is measured from the first step inside starting to the last one ending (waits included). It is summed per name in the run's transactions file with the average, the 95th percentile, the maximum and how many were over the limit.",
            "Output: <From_response_Open.output_r> is the time in milliseconds; the column {eq}Open.output (or {lt}) checks it. A step inside that fails ends the data row as usual.",
        ], "name=Open case;sla=2000"),

        ["foreach"] = new("ForEach step",
        [
            "Repeats the steps inside it once per item. Items can be a comma list (a,b,c), a JSON array, a reference to a response list (<From_response_List.ids_r>) or a request column (_ids_).",
            "The item is _item_ (change it with Variable name) and its position _index_ counted from 0.",
            "Examples: Items a,b,c -> three rounds.   Items <From_response_Search.ids_r> -> one round per id the search returned.   Skip a round when: _item_ empty.",
            "Output: <From_response_Each.output_r> is the item and <From_response_Each.index_r> its position.",
        ], "items=a,b,c;var=item"),

        ["while"] = new("While step",
        [
            "Repeats the steps inside it while the Condition holds, for example polling until a job is done. The condition is checked before every round.",
            "Most rounds (default 100) protects against endless loops; When the limit is reached = fail (default) or continue. Wait between rounds (ms) pauses, e.g. 2000 while polling. Most rounds can come from a column: _tries_.",
            "Example: Condition \"<From_response_Poll.state_r>\" ne DONE, Most rounds 10, Wait 2000 -> polls every 2 s, at most 10 times.",
            "Output: <From_response_Wait.output_r> is the round number and <From_response_Wait.index_r> the round from 0.",
        ], "max=10;delayms=2000"),

        ["poll"] = new("Poll step (wait until)",
        [
            "Repeats the steps inside it until the Condition holds, for example waiting for a job to finish or for a record to appear. The steps run at least once, then the condition is checked; when it does not hold yet the step waits and tries again.",
            "Most tries (default 30) and Wait between tries (default 1000 ms) say how long to wait; Whole wait timeout stops it after a time. When it gives up = fail (default) or continue.",
            "Example: Condition <From_response_Job.state_r> eq DONE, Most tries 20, Wait 2000 -> checks the job every 2 s, at most 20 times, then fails.",
            "Output: <From_response_Wait.output_r> is the try number. Put a Transaction around it to time the whole wait.",
        ], "max=20;delayms=2000"),

        ["mail"] = new("Mail step",
        [
            "Waits for a mail in a test mailbox and gives the later steps what is in it: a code (for a login or a sign-up) and a link (to confirm or reset). Only a mail that came after the step started counts.",
            "Kind: Mailpit/MailHog (Server = their web address, http://mail.test:8025), Graph (Microsoft 365: Tenant, Client id, Mailbox and the client secret as password; app registration with Mail.Read), IMAP (Server = host, user and password) or Smtp (Server = smtp://0.0.0.0:2525: a built-in receiver, point the system's SMTP at this PC). Mail to: the address the mail was sent to, for example _email_ of the data row. Subject contains and From contains narrow it down.",
            "Code pattern: a regular expression; the default takes six digits, and the first group is taken when the pattern has one (code is (\\w+)). Link pattern: empty = the first link, or the first one that matches (verify|confirm).",
            "Output: <From_response_Mail.code_r>, <From_response_Mail.link_r>, <From_response_Mail.subject_r>, <From_response_Mail.text_r>. Use the link in a following HTTP or Web step. Wait for the mail (s) defaults to 60; the step fails when no mail comes.",
        ], "server=http://mail.test:8025;to=_email_;subject=Welcome"),

        ["fileserver"] = new("SFTP / FTP / shared folder step",
        [
            "Kind: SFTP (files over SSH, the usual one), FTP, FTPS or Folder (a shared Windows folder such as \\\\server\\share\\drop). Server, User and Set password… say where and who; SFTP can use a private key file instead.",
            "upload puts a file there: Local file, or no local file and the content is the Template with the _column_ values filled in.",
            "wait stops until the file is there and no longer grows; read does the same and gives its text; download puts it in the suite's Files folder.",
            "Path: the name may have * and ?, for example out/order_*.xml: the newest that fits is taken. delete and list work on all that fit; delete is fine with none.",
            "Output: <From_response_Get.name_r>, .path, .size, .modified; read: .text, and .json… when it is JSON; download: .local, for a following File step. list: .count and .files[0].name.",
        ], "{\n  \"Kind\": \"SFTP\",\n  \"Server\": \"sftp.example.com\",\n  \"User\": \"test\",\n  \"Action\": \"read\",\n  \"Path\": \"out/order_*.json\",\n  \"WaitSeconds\": 60,\n  \"DeleteAfter\": \"yes\"\n}", "Waits up to a minute for the order's file, reads it and removes it from the server."),

        ["queue"] = new("Message queue step",
        [
            "Kind: RabbitMQ, Service Bus (Azure), Kafka or MSMQ. Server, User and Set password… say where and who; Queue is the queue or topic.",
            "send: the Template is the message, with the _column_ values filled in. Headers, key and correlation id are optional.",
            "wait: say what the message must have (order.id = _order_) and it waits for that one. The messages of others stay in the queue. Take it off the queue = no only looks.",
            "An exchange of RabbitMQ keeps nothing: put a step with the action listen before the step that causes the message. Kafka: the messages since the data row started are read, so listen is not needed.",
            "Output: <From_response_Got.body.order.id_r>, .text, .headers.tenant, .key, .correlationId; count: .count; send: .id (Kafka: .partition and .offset).",
        ], "{\n  \"Kind\": \"RabbitMQ\",\n  \"Server\": \"mq.example.com:5672\",\n  \"User\": \"test\",\n  \"Action\": \"wait\",\n  \"Queue\": \"orders.created\",\n  \"Match\": { \"order.id\": \"_order_\" },\n  \"WaitSeconds\": 30\n}", "Waits up to half a minute for the message of this row's order."),

        ["program"] = new("Program / PowerShell step",
        [
            "Runs something on the computer of the runner, without a window and with your rights, and waits until it is ready. Kind = Program (one program with arguments), PowerShell (the Template is a .ps1 script) or Command (the Template is what you would type in a command window).",
            "It passes when the exit code is good: 0, unless Good exit codes says something else. In PowerShell a command that fails ends the script and fails the step; exit 3 ends it with code 3.",
            "Values of the data row are _column_ in the arguments and in the script. For a value with spaces or quotes, write each argument on a line of its own.",
            "Output: <From_response_Job.output_r> is what it wrote, Job.error its error text and Job.exitCode the code. When it writes JSON, a value is read by name: {eq}Job.json.count (PowerShell: ConvertTo-Json).",
            "A password: press Set password… and write {password} where it goes. It is saved encrypted and never shown in the log.",
        ], "{\n  \"Kind\": \"Program\",\n  \"File\": \"Tools/import.exe\",\n  \"Arguments\": \"--file\\nInputs/_file_\\n--mode\\nfull\",\n  \"ExitCodes\": \"0,1\"\n}", "Four arguments, one per line. Exit code 1 (nothing to do) is good too."),

        ["websocket"] = new("WebSocket / SignalR step",
        [
            "A live connection that stays open for the later steps of the same data row and is closed when the row ends. Target URL: ws:// or wss:// for a WebSocket, http(s):// of the hub for SignalR (Kind = SignalR, ASP.NET Core).",
            "Ask and answer: one step with the message as Template. It connects, sends and waits for the next message.",
            "A push from the server: step 1 opens the connection (Action = open, or a hub method such as JoinGroup), step 2 does something with an HTTP or Web step, step 3 has Action = wait and no Target URL. What came in between is kept, so nothing is missed.",
            "Message must have: which message to wait for, for example orderId = _order_. Other messages are left for later steps. Expect = no message checks that nothing comes.",
            "SignalR: Hub method to call, with the arguments as a JSON list in the Template: [ \"_group_\" ]. Its answer is <Step>.result. Wait for event: the name the hub sends.",
            "Output: a JSON message is the answer itself: <From_response_Ping.text_r>, {eq}Ping.text. A SignalR event is event and arguments: {eq}OrderCreated.arguments[0].status.",
        ], "{\n  \"Kind\": \"SignalR\",\n  \"Action\": \"wait\",\n  \"Event\": \"OrderCreated\",\n  \"Match\": { \"orderId\": \"_order_\" },\n  \"WaitSeconds\": 20\n}", "Waits for the push of this row's order on the connection an earlier step opened."),

        ["actionmanual"] = new("Action manual step",
        [
            "Pauses the row until a person confirms the manual action in the Action Manual tab of the Overview.",
            "Message: the text a person sees when the run stops here. It may use _column_ values and <From_response_Step.path_r>. Example: Approve order _orderId_ for <From_response_Create.customer.name_r>, then press Pass. If it is empty, the ManualInfo column of the data sheet is shown (as before).",
            "Wait before (ms or message): a message here also works (older workbooks).",
            "Manual timeout (min): how long to wait before the step fails. Default 15.",
            "Stop on failure (ticked by default, like every step): when the person presses Fail, or the time runs out, the row stops (inside a loop the loop stops too). Untick it to carry on with the next round / step.",
        ], "{\"Message\":\"Approve the payment of _amount_ in the bank portal, then press Pass.\"}"),
    };

    public static Guide? For(string type) => Guides.TryGetValue((type ?? string.Empty).Trim(), out var guide) ? guide : null;

    /// <summary>
    /// The "Open example" link of a step type: opens Example instances with this type ticked. Null when the type has no example; hidden where no instance can be added
    /// (a table opened in its own window).
    /// </summary>
    public static Control? ExampleLink(string type)
    {
        var name = (type ?? string.Empty).Trim() is var t && t.Equals("Browser", StringComparison.OrdinalIgnoreCase) ? "Web" : t;
        if (LoadTestingTool.MockServer.StepExamples.All.FirstOrDefault(e => e.Type.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } example) return null;
        var link = new Button
        {
            Content = "Open example", Tag = "open-example", Padding = new Thickness(4, 0), Margin = new Thickness(8, 0, 0, 0), MinHeight = 0, MinWidth = 0, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Foreground = Palette.Brush("#6FA8DC"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        ToolTip.SetTip(link, $"Add a small working {example.Label} example to the tree: {example.Learn}");
        link.AttachedToVisualTree += (_, _) => link.IsVisible = TopLevel.GetTopLevel(link) is LoadTestingTool.UI.DataEditor.DataEditorWindow { CanAddExamples: true };
        link.Click += async (_, _) => { if (TopLevel.GetTopLevel(link) is LoadTestingTool.UI.DataEditor.DataEditorWindow window) await window.AddExampleAsync(example.Type); };
        return link;
    }

    /// <summary>
    /// A small ⓘ button for a step type's settings header: a flyout with the steps to fill it in and, where the type has a Step config, a working example.
    /// "Use this example" fills the Step config, but only while it is empty (it never overwrites what is there).
    /// </summary>
    public static Control? Icon(string type, Func<string> currentConfig, Action<string> useExample)
    {
        if (For(type) is not { } guide) return null;
        var body = new StackPanel { Spacing = 6, MaxWidth = 430 };
        body.Children.Add(new TextBlock { Text = $"How to fill a {guide.Title.ToLowerInvariant()}", FontWeight = FontWeight.Bold });
        for (var i = 0; i < guide.Steps.Length; i++)
            body.Children.Add(new TextBlock { Text = $"{i + 1}.  {guide.Steps[i]}", TextWrapping = TextWrapping.Wrap, FontSize = 12 });
        if (guide.ExampleConfig is { } example)
        {
            body.Children.Add(new TextBlock { Text = "Example Step config", FontSize = 11, Opacity = 0.7, Margin = new Thickness(0, 6, 0, 0) });
            body.Children.Add(new Border { Background = Palette.Brush("#0E1B2B"), CornerRadius = new CornerRadius(4), Padding = new Thickness(8),
                Child = new TextBlock { Text = example, FontFamily = new FontFamily("Consolas,Menlo,monospace"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap } });
            if (guide.ExampleNote is { } note) body.Children.Add(new TextBlock { Text = note, FontSize = 11, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
            var use = new Button { Content = "Use this example", Tag = "use-example", HorizontalAlignment = HorizontalAlignment.Left };
            var status = new TextBlock { FontSize = 11, Opacity = 0.8, TextWrapping = TextWrapping.Wrap };
            use.Click += (_, _) =>
            {
                if (currentConfig().Trim().Length > 0) { status.Text = "Step config already has content, so it was left alone. Clear it first to use the example."; return; }
                useExample(example);
                status.Text = "Step config filled in. Change the values to match your step.";
            };
            body.Children.Add(use);
            body.Children.Add(status);
        }
        var more = new Button { Content = "Open in the manual", Tag = "type-manual", HorizontalAlignment = HorizontalAlignment.Left };
        more.Click += (_, _) =>
        {
            var name = guide.Title.Replace(" step", string.Empty).Replace("Action manual", "ActionManual");
            var page = name is "If" or "For" or "ForEach" or "While" or "Transaction" or "Poll" ? "loops-and-conditions" : "step-types";
            LoadTestingTool.UI.Manual.ManualWindow.Open(TopLevel.GetTopLevel(more) as Window, page + "#" + LoadTestingTool.UI.Manual.ManualLibrary.Slug(name));
        };
        body.Children.Add(more);
        var button = new Button
        {
            Content = "ⓘ", Tag = "type-guide", Padding = new Thickness(4, 0), Margin = new Thickness(6, 0, 0, 0), MinHeight = 0, MinWidth = 0, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Foreground = Palette.Brush("#6FA8DC"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        ToolTip.SetTip(button, $"How to fill a {guide.Title.ToLowerInvariant()}");
        button.Flyout = new Flyout { Content = new ScrollViewer { Content = body, MaxHeight = 520 } };
        Avalonia.Automation.AutomationProperties.SetName(button, "How to fill this step type");
        return button;
    }
}
