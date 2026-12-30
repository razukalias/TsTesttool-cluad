# Step settings (every setting of every step type)

Every setting a step type has in the step form, with the name it has in the **StepConfig** cell (the JSON the form writes), its default and what it does. The step form shows the same help next to each field. This page is the reference; how to use a step type is in [Step types](step-types.md).

> **Tip:** you rarely type StepConfig by hand: the step form writes it. The key names matter when you edit the workbook in Excel, compare two workbooks, or generate steps from another tool.

## ActionManual

| In the form | StepConfig key | Default | Choices / meaning |
|---|---|---|---|
| Message | `Message` | – | What the person sees when the run stops here. May use _column_ values and <From_response_Step.path_r>. Example: Approve order _orderId_ for <From_response_Create.customer.name_r> in the test system, then press Pass. Empty = the ManualInfo column of the data sheet. |

## GraphQL and CaseQL

| In the form | StepConfig key | Default | Choices / meaning |
|---|---|---|---|
| Operation name | `OperationName` | – | The operation to run when the query document has several (`query A {…} query B {…}`). Empty: the only one. |
| Variables | `Variables` | – | Name and value rows sent as the GraphQL `variables`. A value may be `_column_` or a `<From_response_Step.path_r>` reference. |
| Query file (older workbooks) | `Source` | – | Only shown when an older workbook has it (new steps keep this in the Template or the connection string). Overrides the template. |
| Query (older workbooks) | `Inline` | – | Only shown when an older workbook has it (new steps keep this in the Template or the connection string). Used when no template is set. |

## WCF (SOAP)

| In the form | StepConfig key | Default | Choices / meaning |
|---|---|---|---|
| SOAP action | `SoapAction` | – | e.g. http://tempuri.org/IOrders/GetOrder |
| SOAP version | `SoapVersion` | – | `1.1` · `1.2`.  |
| User name | `Username` | – | Optional. Adds a WS-Security UsernameToken. Can use _column_ placeholders. |
| Extra header XML | `HeaderXml` | – | Optional. Put inside the SOAP header. |

## SQL

| In the form | StepConfig key | Default | Choices / meaning |
|---|---|---|---|
| Database | `Provider` | `SqlServer` | `SqlServer` · `PostgreSQL` · `Oracle` · `MySQL` (MariaDB too) · `Sqlite`. |
| Connection string | `ConnectionString` | – | e.g. Server=db1;Database=Shop;User Id=app;Password={password};TrustServerCertificate=true   or   Data Source=Files/sample.db. {password} marks where the saved password goes. |
| Connection profile (older workbooks) | `ConnectionProfile` | – | Only shown when an older workbook has it (new steps keep this in the Template or the connection string). A profile name from appsettings.json; used when there is no connection string. |
| Command type | `CommandType` | `Text` | `Text` · `StoredProcedure`.  |
| Procedure | `Procedure` | – | The name of the stored procedure (Command type `StoredProcedure`). |
| Parameters | `Parameters` | – | Name and value; the value may be _column_ or a <From_response_Step.path_r> reference. |
| Outputs | `Outputs` | – | Output name → variable to keep from the result |
| Command (older workbooks) | `CommandText` | – | Only shown when an older workbook has it (new steps keep this in the Template or the connection string).  |
| Command file (older workbooks) | `Source` | – | Only shown when an older workbook has it (new steps keep this in the Template or the connection string). Overrides the template. |

## File

| In the form | StepConfig key | Default | Choices / meaning |
|---|---|---|---|
| Action | `Action` | `Read` | `Read` · `Json` · `Info` · `ReadBinary` · `Write` · `Append` · `WriteBinary` · `AppendBinary`. Read and Json read text, Info reads the file's properties (size, dates, photo data), ReadBinary reads any file, Write/Append write text (or a new Excel, Word or PDF file by its extension), WriteBinary/AppendBinary write bytes. See [File step](file-step.md). |
| File | `Path` | – | The file. Relative paths start at the workbook folder; may use `_column_`. |
| Content | `Content` | – | What Write and Append put in the file. May use `_column_` and references. |
| JSON path | `JsonPath` | – | For Read or Json: take one value of the JSON file, e.g. $.items[0].id |
| Text encoding | `TextEncoding` | – | Empty = UTF-8. Choose iso-8859-1 or windows-1252 for old Western files, utf-16 for files saved as Unicode by Windows tools, utf-8-bom to write a byte order mark. |
| Include GPS position | `Gps` | – | `no` · `yes`. Info of a photo: `yes` adds its GPS position. Off by default, so a location does not end up in reports. |
| Return as | `ReturnAs` | – | `(empty)` · `rows` · `csv` · `text` · `paragraphs` · `tables` · `markdown` · `pages`. Read of Excel/CSV: rows (JSON list of objects, default for Excel), csv, text. Word: text (default), paragraphs, tables, markdown. PDF: text (default), pages. Empty = plain text for text files. |
| Sheet (Excel) | `Sheet` | – | Read: name or number, empty = first sheet. Write: the name of the new sheet (default Sheet1) |
| Cell range (Excel) | `Range` | – | For example A1:D20; empty = all used cells |
| First row has names | `Header` | `yes` | `yes` · `no`.  |
| Delimiter (CSV) | `Delimiter` | – | Empty = found by itself |
| Max rows | `MaxRows` | `10000` | Default 10000; a bigger sheet fails with a message (use a ForEach with Skip/Take instead) |
| Output variable | `OutputVariable` | `fileContent` | The name the result is kept under (`<Step>.<name>` in later steps). |
| Output mode | `OutputMode` | `Reference` | `Reference` · `Value` · `Base64`. ReadBinary: `Reference` keeps a small note of the file (path, size, SHA-256, content type) and the bytes are read only when a later step sends them, so large files stay out of memory and history; `Base64` puts the whole content in the output as Base64 text (needed when a later step must have the text itself). `Value` is the same as Reference for binary files. |
| Content type | `ContentType` | `application/octet-stream` | The content type written into the file reference (used when a later HTTP step uploads the file). |
| Max bytes | `MaxBytes` | `52428800` | ReadBinary, WriteBinary and AppendBinary refuse a file bigger than this (bytes; default 50 MB, 0 = no limit), so a wrong path cannot load a huge file into memory. |

## Mail

| In the form | StepConfig key | Default | Choices / meaning |
|---|---|---|---|
| Server | `Server` | – | The web address of Mailpit or MailHog (`http://mail.test:8025`), an IMAP host (`imap.example.com`) or the built-in receiver (`smtp://0.0.0.0:2525`). Not needed for Graph. |
| Kind | `Provider` | empty | `Mailpit`, `MailHog`, `Graph` (Microsoft 365), `Imap` or `Smtp` (the built-in receiver). Empty: a server that starts with `http` is a test mail server, `smtp://` the built-in receiver, any other is IMAP. |
| Tenant | `Tenant` | – | Graph only: the directory (tenant) id or domain. |
| Client id | `ClientId` | – | Graph only: the application (client) id of the app registration; the client secret is the password. |
| Mailbox | `Mailbox` | empty | Graph only: the mailbox to read; empty = the `To` address. |
| – | `LoginUrl`, `GraphUrl` | Microsoft's | Graph only, for tests: another sign-in and Graph address. |
| Mail to | `To` | empty | The mail's recipient contains this text (empty = any mail). May use `_column_`. |
| From contains | `From` | empty | The sender contains this text. |
| Subject contains | `Subject` | empty | The subject contains this text. |
| Code pattern | `Pattern` | `\b\d{6}\b` | A regular expression; the first group is taken when it has one. Empty = no code. |
| Link pattern | `LinkPattern` | empty | The first link that matches; empty = the first link of the mail. |
| Wait for the mail (s) | `WaitSeconds` | `60` | How long to wait before the step fails. |
| Fail when there is no code | `RequireCode` | `false` | `true` fails the step when the mail has nothing that matches the code pattern. |
| IMAP user | `User` | – | IMAP only. |
| Password / client secret | `Password` | – | IMAP password or Graph client secret; saved encrypted with Set password…. |
| IMAP port | `Port` | `993` | IMAP only (SSL). |
| – | `ToleranceSeconds` | `30` | A mail that came this many seconds before the step started still counts (clocks differ). |

## SFTP, FTP and shared folder

| In the form | StepConfig key | Default | Choices / meaning |
|---|---|---|---|
| Kind | `Kind` | `SFTP` | `SFTP` · `FTP` · `FTPS` · `FTPS implicit` · `Folder`. |
| Action | `Action` | `wait` | `wait` · `upload` · `download` · `read` · `list` · `move` · `delete`. |
| Server | `Server` | – | The name of the server; for `Folder` the folder. |
| Port | `Port` | empty | Empty = SFTP 22, FTP and FTPS 21, FTPS implicit 990. |
| User | `User` | – | Not needed for `Folder`; empty with FTP = anonymous. |
| Password | `Password` | – | Saved encrypted with Set password…; with a private key it is the passphrase of the key. |
| Private key file | `PrivateKey` | empty | SFTP: a full path, or a path in the suite folder. |
| Host key | `HostKey` | empty | SFTP: the fingerprint the server must have (`SHA256:…`); empty = not checked. |
| Certificate | `Certificate` | `trusted` | FTPS: `trusted` · `any`. |
| Path on the server | `Path` | – | The name may have `*` and `?`. |
| Local file | `Local` | empty | upload: the file to send (empty = the Template). download: where it goes (empty = `Files/`). |
| Move to | `MoveTo` | empty | move: a folder with `/` at the end, or a new path. |
| Wait for the file (s) | `WaitSeconds` | `30` | wait, read, download and move; `0` = it must be there now. |
| Delete it on the server afterwards | `DeleteAfter` | `no` | download and read: `no` · `yes`. |
| Make the folder when it is not there | `MakeFolder` | `no` | upload: `no` · `yes`. |
| Send under a temporary name first | `SafeName` | `no` | upload: `no` · `yes`. |
| Text encoding | `TextEncoding` | empty | read, and upload of the Template; empty = UTF-8. |

## Message queues

| In the form | StepConfig key | Default | Choices / meaning |
|---|---|---|---|
| Kind | `Kind` | `RabbitMQ` | `RabbitMQ` · `Service Bus` · `Kafka` · `MSMQ` · `Example`. |
| Action | `Action` | `wait` | `wait` · `send` · `listen` · `count` · `clear`. |
| Server | `Server` | – | RabbitMQ and Kafka `name:port`; Service Bus a connection string or the namespace; MSMQ the computer (empty = this one). |
| Virtual host | `VirtualHost` | `/` | RabbitMQ. |
| User | `User` | – | RabbitMQ: empty = `guest`. |
| Sign-in | `SignIn` | `PLAIN` | Kafka with a user: `PLAIN` · `SCRAM-SHA-256` · `SCRAM-SHA-512`. |
| TLS | `Tls` | `no` | RabbitMQ and Kafka: `no` · `yes` · `any certificate`. Service Bus is always encrypted. |
| Password | `Password` | – | Saved encrypted with Set password…; `{password}` in a Service Bus connection string. |
| Queue / Topic | `Queue` | – | Service Bus dead letters: `orders/$deadletterqueue`. MSMQ: `orders` = `private$\orders`. |
| Subscription | `Subscription` | empty | Service Bus topic: where to read. |
| Session | `Session` | empty | Service Bus with sessions. |
| Exchange | `Exchange` | empty | RabbitMQ, in place of a queue. |
| Routing key / Key | `Key` | empty | RabbitMQ with an exchange (listen: `*` and `#` on a topic exchange); Kafka: the key of the message sent. |
| Message must have | `Match` | – | wait: path = value; every one must fit. |
| Message contains | `Contains` | empty | wait: a text in the message; capitals do not matter. |
| Number of messages | `Messages` | `1` | wait: with 2 or more the answer has `count` and `messages`. |
| Expect | `Expect` | `message` | `message` · `no message`. |
| Wait at most (s) | `WaitSeconds` | `30` | wait. |
| Take it off the queue | `Remove` | `yes` | wait: `yes` · `no`. |
| Read from | `From` | `row` | Kafka: `row` (since the data row started) · `start`. |
| Headers | `Properties` | – | send; not MSMQ. |
| Content type | `ContentType` | empty | send: empty = seen from the message. |
| Correlation id | `CorrelationId` | empty | send; Kafka: the header `correlation-id`. |
| Reply to | `ReplyTo` | empty | send: RabbitMQ and Service Bus. |
| Subject | `Subject` | empty | send: Service Bus subject, MSMQ label, RabbitMQ type. |
| Transactional queue | `Transactional` | `auto` | MSMQ, send: `auto` · `yes` · `no`; for a queue on another computer say which. |
| Message (when there is no Template) | `Message` | – | send. |

## Program and PowerShell

| In the form | StepConfig key | Default | Choices / meaning |
|---|---|---|---|
| Kind | `Kind` | `Program` | `Program` · `PowerShell` · `Command`. |
| Program | `File` | – | Kind Program: a full path, a path in the suite folder, or a name in the PATH. |
| Arguments | `Arguments` | empty | One line: as in a command window. Several lines: each line is one argument (Program only). |
| Script | `Script` | empty | PowerShell and Command: the script when the step has no Template. |
| Working folder | `WorkingFolder` | empty | Empty = the suite folder. |
| Good exit codes | `ExitCodes` | `0` | A list (`0,1`) or `any`. |
| Stop it after (s) | `TimeoutSeconds` | `120` | The program and what it started is stopped then. Keep it below the step's Timeout. |
| Typed input | `Input` | empty | Text for a program that asks for something. |
| Environment variables | `Environment` | empty | Name and value rows, for the program only. |
| PowerShell version | `PowerShell` | `windows` | `windows` (5.1) · `7` (must be installed). |
| Password | `Password` | – | Put in at `{password}`; saved encrypted with Set password…. |

## WebSocket and SignalR

| In the form | StepConfig key | Default | Choices / meaning |
|---|---|---|---|
| Kind | `Kind` | `WebSocket` | `WebSocket` · `SignalR` (an ASP.NET Core hub). A step that uses an open connection need not say it again. |
| Action | `Action` | `send and wait` | `send and wait` · `open` · `send` · `wait` · `close`. |
| Connection name | `Connection` | empty (= main) | Steps of one data row with the same name use the same connection. |
| Hub method to call | `Method` | empty | SignalR: the method; the Template holds its arguments as a JSON list. |
| Wait for event | `Event` | empty | SignalR: only a message of this event fits. |
| Message must have | `Match` | empty | Path and value rows, `{ "orderId": "_order_" }`: only a message with all of them fits. Lists: `lines[0].sku`. |
| Message contains | `Contains` | empty | Only a message with this text anywhere fits (upper and lower case are the same). |
| Number of messages | `Messages` | `1` | With 2 or more the answer is `{"count":2,"messages":[…]}`. |
| Expect | `Expect` | `message` | `message` · `no message` (passes when nothing that fits comes within the wait). |
| Wait at most (s) | `WaitSeconds` | `30` | For the message, and for the answer of a hub method. Keep it below the step's Timeout. |
| Sub-protocol | `SubProtocol` | empty | WebSocket: only when the server asks for one; several with a comma. |
| Message | `Message` | empty | What to send when the step has no Template. |

## Call

| In the form | StepConfig key | Default | Choices / meaning |
|---|---|---|---|
| Testcase to call | `Testcase` | – | The name of a testcase of this workbook (not this one) whose steps are run here, in this row's own session. |

## Script

| In the form | StepConfig key | Default | Choices / meaning |
|---|---|---|---|
| Script file (older workbooks) | `Source` | – | Only shown when an older workbook has it (new steps keep this in the Template or the connection string).  |
| Inline script (older workbooks) | `Inline` | – | Only shown when an older workbook has it (new steps keep this in the Template or the connection string). Used when no template is set. Ctrl+Space or a dot suggests C#. |

## Desktop

| Tab | In the form | StepConfig key | Default | Choices / meaning |
|---|---|---|---|---|
| Program | Run on | `RunOn` | `this pc` | this pc: the program runs on the computer of the runner, sharing its mouse, keyboard and screen. An agent name (from agents.json next to the workbook): the script runs on that VM or test PC, which keeps its own mouse, keyboard and screen; start it there with  OmniTestEngine.Runner --desktop-agent --port 7710 --key SECRET |
| Program | Window | `Window` | `normal` | `normal` · `hidden desktop`. normal: the program opens on your screen and the step uses your mouse and keyboard. hidden desktop: the program opens on a second, invisible Windows desktop, so you can keep working (Windows only). Click, Fill, Select, Tick, reading text and checks work there; MouseClick, DoubleClick, RightClick, Type and the picture or text search on the screen cannot, and the step says so before it starts. Pictures are taken of the window itself. |
| Program | Wait for a window or control (s) | `WaitSeconds` | `15` | Default 15. Nothing sleeps a fixed time: every wait looks again every 100 ms and fails with what it waited for. |
| Program | Whole script within (s) | `TimeoutSeconds` | `120` | Default 120. |
| Program | Close started programs at the end | `CloseAtEnd` | `yes` | `yes` · `no`.  |
| Program | Dialog rules | `DialogRules` | – | One rule per line for windows that pop up while the step runs: 'Are you sure => Yes' presses Yes, 'Error => fail' fails the step with what the window says. /regex/ works too. A crash box of the program ('has stopped working') always fails the step, with its picture and the Windows event log entry. |
| Program | System changes | `SystemChanges` | `not allowed` | `not allowed` · `allowed`. allowed: CloseRunning, CopyFile, ResetFolder, SetRegistry and DeleteRegistry may change this computer (to start the program clean). Not allowed: they refuse. |
| Program | Repair a control that looks changed | `RepairSimilar` | `yes` | `yes` · `no`. yes (default): when no way of a selector finds the control after a short wait, the control of the window that looks most like it is used (a button renamed from "Log in" to "Login", an id from btnSave to btnSaveData), but only when it is the same kind of control and clearly the best. The step passes with a Locator healed row. no: the step fails and names the closest controls. |
| Program | Save a repaired selector | `Heal` | `suggest` | `suggest` · `update` · `no`. suggest (default): a selector that was repaired, or that only a later way found, is written into a copy of the script (name.healed.cs) and the result shows an Update the script button. update: the script itself is changed (the old one is kept in .backup); a saved screen (@Login.User) is changed in Screens.json. no: nothing is written. Not for a script that is Inline. |
| Program | Names like _x_ in the template | `UnderscoreVariables` | `auto` | `auto` · `replace` · `ignore`. auto: a Browser, Desktop or Script step replaces _name_ by the request column of that name and leaves every other _name_ as text; a WebFlow replaces none (a recording holds many names like __VIEWSTATE). replace: the names that are request columns are replaced (WebFlow too). ignore: nothing is replaced, every _name_ stays text. |
| Program | Inline script (older workbooks) | `Inline` | – | Only shown when an older workbook has it (new steps keep this in the Template or the connection string). Used when no template is set. |
| Screenshot | Screenshot | `Screenshot` | `on failure` | `on failure` · `always` · `never`. A picture of the window (or of the screen) kept in the Screenshots folder. |
| Screenshot | Viewport | `Viewport` | `none` | `none` · `frame`. frame: every window the script picks is put at the same place and size, inside a frame window when the step runs from the editor, so the picture is the same every run. none: the program keeps its own place. |
| Screenshot | Viewport width (px) | `ViewportWidth` | `1024` | Default 1024. |
| Screenshot | Viewport height (px) | `ViewportHeight` | `768` | Default 768. |

## WebFlow

The Web step in the mode **Requests only** (stored as a WebFlow step). The tabs are Recording, Requests and Timing and checks.

| Tab | In the form | StepConfig key | Default | Choices / meaning |
|---|---|---|---|---|
| Requests | Each request within (s) | `RequestTimeoutSeconds` | `60` | Default 60. |
| Requests | Stop at the first failure | `StopOnError` | `yes` | `yes` · `no`. yes: the flow ends at the first request that does not get the expected answer or does not give a value a later request needs. |
| Requests | Windows sign-in | `WindowsSignIn` | `yes` | `yes` · `no`. yes: the Windows account of the runner signs in when the site asks (Negotiate/NTLM). Needs Windows, signed in to the domain. |
| Requests | Follow redirects | `FollowRedirects` | `no` | `no` · `yes`. no: the recording holds every redirect hop, so the hops are sent as recorded. yes: the client follows a redirect itself (use it for a flow written by hand). |
| Requests | Names like _x_ in the template | `UnderscoreVariables` | `auto` | `auto` · `replace` · `ignore`. auto: a Browser, Desktop or Script step replaces _name_ by the request column of that name and leaves every other _name_ as text; a WebFlow replaces none (a recording holds many names like __VIEWSTATE). replace: the names that are request columns are replaced (WebFlow too). ignore: nothing is replaced, every _name_ stays text. |
| Requests | Inline requests (older workbooks) | `Inline` | – | Only shown when an older workbook has it (new steps keep this in the Template or the connection string). Used when no template is set. |
| Timing | Keep the recorded pauses | `Think` | `no` | `no` · `yes`. yes: the pauses between the recorded requests are kept, up to the limit below (a more realistic load). |
| Timing | Longest pause (ms) | `MaxThinkMs` | `3000` | Default 3000. |
| Timing | Wait between requests (ms) | `WaitBetweenMs` | – | 0 = none. A pause before every request except the first. When it is set it is used instead of the recorded pauses. |
| Timing | … up to (ms) | `WaitBetweenMaxMs` | – | Larger than the wait above: the pause is a random time between the two, so that many users do not send in step. |
| Timing | Send a failed request again (times) | `RetryCount` | – | 0 = never. A request that failed is sent again this many times before the step fails. Careful with requests that change something on the server (POST, PUT, DELETE): a request that reached the server but got a 5xx answer may have been done. |
| Timing | Wait before sending again (ms) | `RetryWaitMs` | `1000` | Default 1000. |
| Timing | Send again when | `RetryOn` | `errors` | `errors` · `any failure`. errors: a connection error, a time-out, 408, 429 or a 5xx answer. any failure: also an answer that is not the expected one. |
| Timing | Fetch the page's pictures, scripts and styles | `PageResources` | `no` | `no` · `yes`. yes: after each page, what it names (img, script, stylesheet) is fetched too, six at a time and each once per user, like a browser with its cache. The server gets the real load and the transaction times include it. A resource that fails is a FAIL row |
| Timing | Transaction limits | `Sla` | – | One per line: Sign in < 2000 (ms, or 2 s), * 5000 for every other transaction. A transaction is what one action of the recording sent (Click button “Sign in”); each gets its time (tx.Sign in.ms) and a PASS/FAIL row; the report adds count, average, p95 and how often it was over the limit |
| Requests | Check the page like the recording | `AutoChecks` | `yes` | `yes` · `no`. yes: a page must show the title it had in the recording, and must not end on a sign-in page that the recording did not. A sign-in or error page that comes back with 200 then fails |
| Requests | Requests that sign in | `SignInRequests` | – | For example 1-3. When the session runs out (see below), these requests are sent again and then the request once more, so a long run goes on |
| Requests | The session has run out when | `SessionExpiredWhen` | `401, 440, login, signin` | Statuses and words of the address, commas between. Default: 401, 440, login, signin |

## Browser

The Web step in the browser modes (stored as a Browser step): Real browser, Lite browser, Hybrid load, One user only, Record requests. The hybrid load users also use the WebFlow keys `Think`, `MaxThinkMs`, `WaitBetweenMs`, `WaitBetweenMaxMs`, `RetryCount`, `RetryWaitMs` and `RetryOn` (tab Timing and checks).

| Tab | In the form | StepConfig key | Default | Choices / meaning |
|---|---|---|---|---|
| Browser | Browser | `Browser` | `default` | `default` · `msedge` · `chrome` · `chromium` · `firefox` · `webkit`. default: Edge if it is installed, else Chrome, else the browser Playwright installs (TST_DEFAULT_BROWSER puts another one first). msedge and chrome use the browser installed on this computer (no separate channel setting is needed) |
| Browser | Window | `Window` | `headless` | `headless` · `visible`. headless runs without a window; visible shows the browser while the step runs |
| Browser | Timeout (seconds) | `TimeoutSeconds` | `60` | Each page action (click, fill, wait) must be done within this time. |
| Browser | Pause between actions (ms) | `SlowMoMs` | – | 0 = none. The wait after every action (the runner waits itself, so it is one wait per action, also headless). An action's own **Wait** in the recorder replaces it for that action (0 = none there). The step's time limit grows by these waits. |
| Browser | Wait for the page to settle after each action | `SettleAfterActions` | `off` (`on` for new recordings) | `off` · `on`. on: after each action the step waits until the page is quiet: no request of its own open for a moment (analytics, chat, live updates and requests open longer than 5 s do not count), no change to its elements for 300 ms and its frames loaded. A fast page does not wait at all; a busy one only as long as it is busy. An action's own **Wait** replaces it. Pause between actions still comes after it. |
| Browser | Settle at most (ms) | `SettleMaxMs` | `3000` | The longest wait for the page to settle after an action; then the step goes on, and the result's *notSettled* output says which actions and why (still open requests, still changing, a frame loading). |
| Browser | Retry a failed action (times) | `RetryActions` | `0` | 0 = never. An action that fails before it did anything (not there, covered, not ready; a check that does not hold yet) is tried again this many times. One that may have acted already (it was clicked, a popup or download was awaited) is not. An action's own **Retry** in the recorder replaces it. The step's time limit grows with the tries. |
| Browser | Wait before retrying (ms) | `RetryActionWaitMs` | `1000` | The pause before an action is tried again. |
| Browser | Settle before reading the page (s) | `SettleSeconds` | – | 0 = off. Waits up to this long for the network to go quiet before the page text is read for the result |
| Browser | Share this browser with later steps | `ShareBrowser` | `no` | `no` · `yes`. yes: the browser, its page and window stay open when this step has run, so a later Browser step of the same row can carry on in it (choose this step there). It is closed when the row ends, when a step closes it, or when nobody used it for the minutes below. If this step fails it is closed |
| Browser | Close it when idle for (minutes) | `ShareMinutes` | `10` | Default 10 |
| Browser | Work in the browser of step | `UseBrowserOf` | – | Choose an earlier Browser step that shares its browser: this step then works in that open browser (same page and window) and starts none of its own, so the browser settings of this step do not apply. Empty: this step starts its own browser |
| Browser | Close that browser after this step | `CloseSharedBrowser` | `no` | `no` · `yes`.  |
| Browser | Save the login as | `SaveLogin` | – | A name. When the script has run, the browser's login (cookies, local storage) is kept in memory under it while the program is open. May use _column_ (one login per user). Not written to a file |
| Browser | Start with the login saved as | `UseLogin` | – | Choose a login another Browser step saves (the list), or type a name (a name with _column_ parts too). It is the name an earlier step (or row) saved the login under: the browser starts logged in, so the script does not log in again. Not found: it starts clean (the result's login output says so) |
| Browser | Page size | `Viewport` | `auto` | `auto` · `fill the window` · `fixed size`. fill the window: the page follows the browser window (it opens maximized). fixed size: the width and height below. auto: the window when visible, unless a size other than 1280 x 720 is set; headless always has a fixed size |
| Browser | Popup windows | `PopupWindows` | `enlarge` | `enlarge` · `as opened`. Visible runs where the page follows the window: a popup a site opens small (`window.open` with a size, or `resizeTo`) is made at least as big as the window that opened it, and the page cannot make it small again, so buttons that only show or fit in a bigger window can be clicked (the result's *popupWindow* output says when it happened). as opened: the size the site asks for. Headless and a fixed size do not need it. |
| Browser | Viewport width | `ViewportWidth` | `1280` | The page width with a fixed size (default 1280). |
| Browser | Viewport height | `ViewportHeight` | `720` | The page height with a fixed size (default 720). |
| Browser | Pretend to be a device | `Device` | – | A phone or tablet: iPhone 13, Pixel 7, iPad Mini, Galaxy S9+ … (Playwright's device names). The page gets its screen size, touch and user agent. Empty: a normal desktop browser |
| Browser | Run on these screens | `Sizes` | – | The script runs once per screen: 1366x768, 390x844, iPhone 13, iPad Mini (commas between). Every check row and the error name the screen; the step passes when all pass |
| Browser | Run in these browsers | `Browsers` | – | The script runs once per browser: chrome, msedge, firefox, webkit (commas between); together with the screens, every combination |
| Browser | Measure page speed at the end | `MeasureSpeed` | `no` | `no` · `yes`. yes: when the script has run, how fast the page in view loaded: speed.ttfbMs (first byte), speed.fcpMs (first paint), speed.loadMs, speed.lcpMs (main content shown) and speed.cls (how much the page jumped), as outputs a response column can judge. In the script: await PageSpeed("home", maxLoadMs: 3000) |
| Browser | Save what the browser sends as a WebFlow | `SaveAsWebFlow` | – | A file name such as checkout-load.json: everything the browser sends while the step runs is written to Templates as WebFlow requests (pictures, analytics and other noise left out, values that travel from answer to request already connected). Choose that file as the template of a WebFlow step for a load test of the same flow |
| Browser | Hybrid load | `HybridLoad` | `no` | `no` · `yes`. yes: a load test in this one step. The first data row runs the real browser every round (it measures and checks); every other row sends the same requests the browser sent, without a browser, with its own row values (its own user name …). The first run's load rows wait until the browser has done one round; later runs start at once with the requests saved next to the template, until the script changes |
| Browser | Load users fetch pictures, scripts and styles | `HybridPageResources` | `no` | `no` · `yes`. yes: the load users also fetch what each page names (six at a time, once per user), so the server gets the real load |
| Browser | Transaction limits | `HybridSla` | – | One per line: Sign in < 2000 (ms, or 2 s), * 5000 for every other one. A transaction is what one action of the script sent (its name). Every load user gets a PASS/FAIL row; the report adds count, average and p95 |
| Browser | Browser users | `HybridBrowserUsers` | `1` | How many rows run a real browser. 1 (default): only the first row. 5: the first row plus 4 lite browsers that run the page scripts like a person (fresh values the script makes); the other rows send the requests |
| Browser | Formulas for values the page makes | `HybridFormulas` | – | One per line, field = formula, for values the page's script computes: ts = {{$now:yyyyMMddHHmmss}}, nr = {{$random:1000-9999}}, check = {{= Md5(parentId) }}. Every load user works out its own |
| Browser | Leave out these requests | `HybridLeaveOut` | – | One path per line, `*` for any text: `/asp/emptypage.asp`, `*.css`, `/asp/keepalive*`. The load users of a hybrid load do not send them; a request a value is taken from, and a POST or other change (a save, an upload), is never left out. The suggestions after a recording offer the paths that look like noise (**Use**, **Use all**). |
| Requests | Start load users with | `HybridStart` | `last run` | `last run` · `new recording`. last run: when the script has not changed, the load users of a hybrid load start at once with last run's requests (this run's recording is used next time). new recording: they wait until row 1 has recorded this run; use it when the site or this program changed. |
| Requests | Keep this recording | `HybridKeep` | `no` | `no` · `yes`. yes: the browser user does not record again and the load users always use the saved requests as they are (with my changes, formulas and left-out requests). **Record again** turns it off. |
| Requests | View requests… (my changes) | `RequestChanges` | – | Written by **View requests…**: my changes to the recorded requests (turned off, another address or body, another pattern for a value it takes, other checks), as a JSON list. They are kept in the step, not in the recording, and put on every new recording, matched by method, path and which one it is. Also a key of a Requests only (WebFlow) step. |
| – | (kept when the mode changes) | `WebScript` | – | Written by **How it runs**: the script of the step while it runs as Requests only, so choosing a browser mode again brings it back. |
| – | (kept when the mode changes) | `WebRequests` | – | Written by **How it runs**: the requests file of the step while it runs in a browser mode, so choosing Requests only again brings it back. |
| Browser | Lite browser | `LiteBrowser` | `no` | `no` · `yes`. yes: every row runs the script in a real browser (the page scripts run: AJAX, values they make, popups), but many rows share one headless Chrome, each its own user, and pictures, fonts, styles and media are not loaded. 20–50 users on one PC; use agents for more |
| Browser | Users per browser | `LiteUsersPerChrome` | `25` | Lite browser: how many rows share one browser process (default 25); more rows start another |
| Browser | Load pictures and styles | `LiteResources` | `no` | `no` · `yes`. Lite browser: yes loads pictures, fonts, styles and media too, for a site that needs them to work |
| Browser | Sites that sign in with Windows | `WindowsSignInSites` | – | Windows integrated sign-in (Kerberos, NTLM) for these sites, commas between: *.corp.local, intranet. Empty: the browser's own rules (your company's policy) and the program's WindowsSignInSites setting. Load users of a hybrid load and WebFlow steps sign in with the account that runs the test, or with the columns WindowsUser and WindowsPassword of their row |
| Browser | One user only | `OneUserOnly` | `no` | `no` · `yes`. yes: only one data row of the run (the first that gets here) runs this step, in every iteration; the other rows skip it. A hybrid load test: WebFlow steps of all rows make the load, this one real browser measures the pages (with Measure page speed) meanwhile |
| Browser | Check accessibility at the end | `Accessibility` | `no` | `no` · `critical` · `serious` · `moderate` · `minor`. When the script has run, the page is checked with axe-core by the WCAG 2.1 A and AA rules (labels, alternative texts, contrast, headings …). Every problem of this level or worse is a FAIL row. In the script: await CheckAccessibility("checkout") |
| Debug | Names like _x_ in the template | `UnderscoreVariables` | `auto` | `auto` · `replace` · `ignore`. auto: a Browser, Desktop or Script step replaces _name_ by the request column of that name and leaves every other _name_ as text; a WebFlow replaces none (a recording holds many names like __VIEWSTATE). replace: the names that are request columns are replaced (WebFlow too). ignore: nothing is replaced, every _name_ stays text. |
| Debug | Step through (debug) | `StepThrough` | `no` | `no` · `yes` · `asserts only`. asserts only: the run goes at its own speed and waits (Next) only at the checks, showing ✓/✗ and the values next to the element. yes: the actions wait in a panel in the page and run one at a time (Next, Run to end, Skip, Stop); a failing action stops so you can fix its locator. Opens a window even when Window is left out, but not when Window is set to headless: headless wins and the step runs at its own speed. Set back to no before unattended runs |
| Debug | Wait for an element while stepping (s) | `StepWaitSeconds` | `10` | Default 10, 0 = the Timeout of the step. While stepping through, an action waits this long for its element, so a wrong locator fails soon and you can Retry, Edit or Pick. The panel shows how long an action has been working |
| Debug | Diagnostic log | `Diagnostics` | `no` | `no` · `on failure`. on failure: a failed run saves a snapshot in the Logs folder next to the workbook: every page and frame (address, text, HTML), the browser console, failed requests and screenshots. Step through always takes one when an action fails and has a Snapshot button. Password values are left out |
| Debug | Screenshot | `Screenshot` | `onfailure` | `onfailure` · `always` · `never`. When a picture of the page is kept in the Screenshots folder. |
| Debug | Trace | `Trace` | `no` | `no` · `on failure` · `always`. A Playwright trace: every action with the page before and after it, the network, the console and the timing, in a .zip in the Traces folder. A failed step gets an Open trace button in the overview, which replays it in the trace viewer. Not taken while stepping through |
| Debug | Errors in the page | `PageErrors` | `report` | `report` · `fail` · `ignore`. JavaScript errors, errors in the browser console, answers with status 400 or more, and requests that got no answer, while the step runs. report: listed in a row that passes. fail: the step fails. ignore: not looked at |
| Debug | Page errors that do not count | `IgnorePageErrors` | – | One per line: a part of the text (analytics.example.com) or /a pattern/. A missing favicon never counts |
| Debug | When another saved way found the element | `Heal` | `suggest` | `suggest` · `update` · `no`. The chosen locator found nothing and another way saved with the recording worked. suggest: the script with that way is written next to the template (name.healed.cs) and the overview offers Update the script. update: the template is changed at once (the old one goes to .backup). no: nothing is written |

## HTTP

An HTTP step needs no StepConfig: its settings are columns of the config sheet (Verb, Target URL, Content type, Expected status, Timeout, headers …), see [Config columns](config-columns.md). With the content type `multipart/form-data` the form shows the **parts** (`+ Text field`, `+ File`): each part is written to StepConfig as `Parts`.
