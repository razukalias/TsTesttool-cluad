using System.Collections.Specialized;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Avalonia.Threading;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>
/// The settings that only one step type has, kept in the step's StepConfig JSON: GraphQL query and variables, SQL command, file
/// action, script source, or the parts of a multipart HTTP body. Other keys already in the JSON are left alone.
/// </summary>
public sealed class StepTypeSection : UserControl
{
    /// <summary>What an empty choice box shows for settings that have a default (nothing is written until the person picks).</summary>
    private static readonly Dictionary<string, string> ComboDefaults = new(StringComparer.OrdinalIgnoreCase) { ["Browser"] = "default", ["Window"] = "headless", ["Screenshot"] = "onfailure", ["StepThrough"] = "no", ["Diagnostics"] = "no", ["UnderscoreVariables"] = "auto", ["RetryOn"] = "errors", ["Trace"] = "no", ["LiteBrowser"] = "no", ["LiteResources"] = "no", ["PageErrors"] = "report", ["Heal"] = "suggest", ["RepairSimilar"] = "yes", ["MeasureSpeed"] = "no", ["Accessibility"] = "no", ["PageResources"] = "no", ["AutoChecks"] = "yes", ["OneUserOnly"] = "no", ["HybridLoad"] = "no", ["HybridPageResources"] = "no", ["HybridStart"] = "last run", ["HybridKeep"] = "no" };
    /// <summary>"" and the names of the Browser steps before this one (in the same testcase) that share their browser.</summary>
    private string[] SharingStepNames()
    {
        var names = new List<string> { string.Empty };
        if (_step.Editor is not { } editor) return [.. names];
        foreach (var other in editor.StepRows)
        {
            if (ReferenceEquals(other, _step)) break;   // only steps before this one
            if (!other.Value("steptype").Trim().Equals("browser", StringComparison.OrdinalIgnoreCase)) continue;
            try { if (System.Text.Json.Nodes.JsonNode.Parse(other.Value("stepconfig")) is System.Text.Json.Nodes.JsonObject c && string.Equals(c["ShareBrowser"]?.ToString(), "yes", StringComparison.OrdinalIgnoreCase)) names.Add(other.CurrentName); }
            catch (System.Text.Json.JsonException) { }
        }
        return [.. names];
    }

    /// <summary>The names other Browser steps save a login under ("Save the login as"), in the order of the steps: what "Start with the login saved as" can use. A name may hold _column_ parts, which are kept as written.</summary>
    internal string[] SavedLoginNames()
    {
        var names = new List<string>();
        if (_step.Editor is not { } editor) return [];
        foreach (var other in editor.StepRows)
        {
            if (ReferenceEquals(other, _step) || !other.Value("steptype").Trim().Equals("browser", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if (System.Text.Json.Nodes.JsonNode.Parse(other.Value("stepconfig")) is System.Text.Json.Nodes.JsonObject c && c["SaveLogin"]?.ToString().Trim() is { Length: > 0 } login && !names.Contains(login, StringComparer.OrdinalIgnoreCase)) names.Add(login);
            }
            catch (System.Text.Json.JsonException) { }
        }
        return [.. names];
    }

    private enum Kind { Text, Multi, Combo, Json, Number, Path, Pairs, Suggest }
    private sealed record Spec(string Key, string Label, Kind Kind, string[]? Options = null, string? Hint = null, Func<JsonObject, bool>? Visible = null, string Folder = "Files", bool CSharp = false);

    private static readonly IBrush Muted = Palette.Brush("#8EA4BC");
    private static readonly IBrush Line = Palette.Brush("#22364F");
    private static readonly string[] ContentTypes = ["text/plain", "application/octet-stream", "application/pdf", "image/png", "image/jpeg", "application/json", "application/xml", "text/csv"];

    private readonly StepRowViewModel _step;
    private readonly StackPanel _body = new() { Spacing = 8 };
    private readonly List<Action> _cleanup = [];
    private JsonObject _config = new();
    private string _lastWritten = string.Empty;
    private bool _raw;

    /// <summary>True: for a Browser step only the Recording / Browser / Debug tabs (the step form shows them in a tab of its own).</summary>
    private readonly bool _browserTabsOnly;

    public StepTypeSection(StepRowViewModel step, bool browserTabsOnly = false)
    {
        _step = step;
        _browserTabsOnly = browserTabsOnly;
        Content = _body;
        Rebuild();
        NotifyCollectionChangedEventHandler follow = (_, e) =>
        {
            if (e.Action != NotifyCollectionChangedAction.Replace) return;
            var typeCell = _step.CellOf("steptype"); var contentCell = _step.CellOf("contenttype"); var configCell = _step.CellOf("stepconfig");
            if (e.NewStartingIndex == typeCell || e.NewStartingIndex == contentCell || (e.NewStartingIndex == configCell && _step.Value("stepconfig") != _lastWritten)) Dispatcher.UIThread.Post(Rebuild);
        };
        _step.Cells.CollectionChanged += follow;
        DetachedFromVisualTree += (_, _) => _step.Cells.CollectionChanged -= follow;
    }

    public static bool HasSettings(string type) => type.Trim().ToLowerInvariant() is "http" or "wcf" or "graphql" or "caseql" or "sql" or "file" or "script" or "browser" or "desktop" or "webflow" or "actionmanual" or "call" or "mail" or "websocket" or "program" or "fileserver" or "queue";

    public static string Describe(string type) => type.Trim().ToLowerInvariant() switch
    {
        "graphql" or "caseql" => "The query comes from the Template, a query file, or the inline text below. Variables are a JSON object and may use _*column*_ to read a request column.",
        "sql" => "The command comes from the Template. The connection is the Connection string of this step, with the saved password put in at {password}.",
        "queue" => "Messages of RabbitMQ, Azure Service Bus, Kafka and MSMQ. To send, the Template is the message. To wait, say what the message must have: every other message stays in the queue for whoever it is for.",
        "fileserver" => "Files on an SFTP or FTP server, or in a shared Windows folder: put one there, wait until one comes, fetch or read it, list, move and delete. When the name has a *, the newest file that fits is taken.",
        "websocket" => "A live connection: a WebSocket, or a SignalR hub (ASP.NET Core). It stays open until the data row ends, so one step can open it, an ordinary step can do something, and a later step can wait for the message the server pushes. The Template is the message to send (SignalR: the arguments of the hub method as a JSON list).",
        "file" => "Reads or writes a file inside the workspace and stores the result in an output variable for later steps.",
        "script" => "Runs a C# script on this computer, with your rights.",
        "program" => "Runs a program, a PowerShell script or a command line on the computer of the runner, with your rights and without a window, waits until it is ready and gives its exit code and what it wrote.",
        "desktop" => "Drives a Windows program (WPF, WinForms, Win32, UWP, Electron…) through Windows UI Automation with a C# script (the Template): Launch, Window, Click, Fill, Type, ExpectText… Runs on Windows only.",
        "webflow" or "browser" => "A web page or flow: a real browser with a Playwright C# script, or the requests it sends without a browser (for load). How it runs picks which; Record… writes the script or the requests for you.",
        "wcf" => "A SOAP call to a WCF (or any SOAP) service over HTTP. The Template is the request body (one element such as <GetOrder xmlns=\"…\">…</GetOrder>) or a whole <Envelope>; it is put in an envelope for you. Faults fail the step.",
        "http" => "Sends the Template as the request body. For multipart/form-data, define the form parts here.",
        "actionmanual" => "Pauses the run until someone confirms the manual action; the wait limit is in the step settings.",
        _ => string.Empty
    };

    /// <summary>The heading in the step types page that explains this step type's settings, e.g. <c>step-types#sql</c>.</summary>
    /// <summary>Where the manual explains one setting of a step type: its row in the table of the Step settings page (the type's section, then the key).</summary>
    public static string SettingTarget(string type, string key) => LoadTestingTool.UI.Manual.ManualWindow.Target("step-settings#" + type.ToLowerInvariant() switch
    {
        "graphql" or "caseql" => "graphql-and-caseql",
        "wcf" => "wcf-soap",
        "websocket" => "websocket-and-signalr",
        "program" => "program-and-powershell",
        "fileserver" => "sftp-ftp-and-shared-folder",
        "queue" => "message-queues",
        var other => other,
    }, "`" + key + "`");

    public static string ManualTarget(string type) => "step-types#" + type switch
    {
        "wcf" => "wcf-soap", "graphql" => "graphql", "caseql" => "caseql", "sql" => "sql", "file" => "file", "script" => "script", "browser" => "browser", "desktop" => "desktop", "webflow" => "webflow", "actionmanual" => "actionmanual", "websocket" => "websocket-and-signalr", "program" => "program-and-powershell", "fileserver" => "sftp-ftp-and-shared-folder", "queue" => "message-queues", _ => "http",
    };

    private static string? FileServerKind(System.Text.Json.Nodes.JsonObject c) => LoadTestingTool.Execution.FileServerStepExecutor.KindOf(c["Kind"]?.ToString() ?? string.Empty);
    private static bool FileServerIsRemote(System.Text.Json.Nodes.JsonObject c) => FileServerKind(c) != "Folder";
    private static bool FileServerAction(System.Text.Json.Nodes.JsonObject c, params string[] actions) => actions.Contains(LoadTestingTool.Execution.FileServerStepExecutor.ActionOf(c["Action"]?.ToString() ?? string.Empty));
    private static string? QueueKind(System.Text.Json.Nodes.JsonObject c) => LoadTestingTool.Execution.QueueStepExecutor.KindOf(c["Kind"]?.ToString() ?? string.Empty);
    private static bool QueueIs(System.Text.Json.Nodes.JsonObject c, params string[] kinds) => kinds.Contains(QueueKind(c));
    private static bool QueueDoes(System.Text.Json.Nodes.JsonObject c, params string[] actions) => actions.Contains(LoadTestingTool.Execution.QueueStepExecutor.ActionOf(c["Action"]?.ToString() ?? string.Empty));
    private static bool ProgramIs(System.Text.Json.Nodes.JsonObject c, string kind) => LoadTestingTool.Execution.ProgramStepExecutor.KindOf(c["Kind"]?.ToString() ?? string.Empty) == kind;
    private static bool LiveSignalR(System.Text.Json.Nodes.JsonObject c) => LoadTestingTool.Execution.WebSocketStepExecutor.IsSignalR(c["Kind"]?.ToString() ?? string.Empty);
    private static bool LiveIs(System.Text.Json.Nodes.JsonObject c, params string[] actions) => actions.Contains(LoadTestingTool.Execution.WebSocketStepExecutor.ActionOf(c["Action"]?.ToString() ?? string.Empty));
    private static bool LiveWaits(System.Text.Json.Nodes.JsonObject c) => LiveIs(c, "wait", "send and wait");
    private static bool IsGraph(System.Text.Json.Nodes.JsonObject c) => string.Equals(c["Provider"]?.ToString(), "Graph", StringComparison.OrdinalIgnoreCase);
    private static bool IsImap(System.Text.Json.Nodes.JsonObject c)
    {
        var kind = c["Provider"]?.ToString() ?? string.Empty; var server = c["Server"]?.ToString()?.TrimStart() ?? string.Empty;
        return kind.Equals("Imap", StringComparison.OrdinalIgnoreCase) || (kind.Length == 0 && server.Length > 0 && !server.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !server.StartsWith("smtp", StringComparison.OrdinalIgnoreCase));
    }

    private string Type => _step.Value("steptype").Trim().ToLowerInvariant();

    private void Rebuild()
    {
        foreach (var undo in _cleanup) undo();
        _cleanup.Clear();
        _body.Children.Clear();
        var text = _step.Value("stepconfig").Trim();
        _lastWritten = _step.Value("stepconfig");
        _raw = false;
        try { _config = text.Length == 0 ? new JsonObject() : JsonNode.Parse(text) as JsonObject ?? throw new JsonException("not an object"); }
        catch (JsonException)
        {
            _raw = true;
            _config = new JsonObject();
            _body.Children.Add(Note("This step's StepConfig is not a JSON object (it may use the key=value form), so it can only be edited as text below."));
            return;
        }

        var type = Type;
        var description = Describe(type);
        var typeHelp = LoadTestingTool.UI.Manual.ManualHelp.IconButton(() => TopLevel.GetTopLevel(this) as Window, () => ManualTarget(Type), "Open the manual: what this step type does, its settings, examples and use cases");
        typeHelp.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        if (!(_browserTabsOnly && type is "browser" or "webflow" or "desktop")) _body.Children.Add(new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 4, Children = { typeHelp, new TextBlock { Text = "About this step type", FontSize = 11, Foreground = Muted, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center } } });
        if (description.Length > 0 && !(_browserTabsOnly && type is "browser" or "webflow" or "desktop")) _body.Children.Add(Note(description));
        if (type == "http") _body.Children.Add(ContentTypeField());
        if (type is "http" or "wcf" or "graphql" or "caseql" or "websocket") _body.Children.Add(AuthField());
        switch (type)
        {
            case "call":
                _body.Children.Add(Note("Runs the steps of another testcase here, in this row's own session (its cookies, values and browser), so a login is written once. The steps inside it read their request columns from this row: give the row the columns the called testcase's steps use (Step.column, or shared columns), and read its answers in later steps as <From_response_Step.path_r>."));
                AddAll(new Spec("Testcase", "Testcase to call", Kind.Text, Hint: "The name of a testcase of this workbook (not this one). Example: Login"));
                break;
            case "mail":
                _body.Children.Add(Note("Waits for a mail in a test mailbox and gives the later steps its code and link: <From_response_Step.code_r>, <From_response_Step.link_r>, <From_response_Step.subject_r>, <From_response_Step.text_r>. Only a mail that came after the step started counts. Kind: a test mail server (Mailpit, MailHog), a Microsoft 365 mailbox (Graph), an IMAP mailbox, or the built-in receiver (Smtp)."));
                AddAll(new Spec("Provider", "Kind", Kind.Combo, ["", "Mailpit", "MailHog", "Graph", "Imap", "Smtp"], Hint: "Empty = a server that starts with http is Mailpit/MailHog, smtp:// is the built-in receiver, any other is IMAP."),
                    new Spec("Server", "Server", Kind.Text, Hint: "http://mail.test:8025 (Mailpit or MailHog), imap.example.com (IMAP, SSL) or smtp://0.0.0.0:2525 (the built-in receiver: point the system's SMTP at this PC and port).", Visible: c => !IsGraph(c)),
                    new Spec("Tenant", "Tenant (directory id)", Kind.Text, Hint: "Microsoft 365: the directory (tenant) id or domain, e.g. contoso.onmicrosoft.com", Visible: IsGraph),
                    new Spec("ClientId", "Client id (application id)", Kind.Text, Hint: "The app registration that may read the mailbox (Mail.Read, application permission). The client secret is the password below.", Visible: IsGraph),
                    new Spec("Mailbox", "Mailbox", Kind.Text, Hint: "The address of the mailbox to read. Empty = the 'Mail to' address.", Visible: IsGraph),
                    new Spec("To", "Mail to", Kind.Text, Hint: "The address the mail was sent to, e.g. _email_. Empty = any mail."),
                    new Spec("Subject", "Subject contains", Kind.Text), new Spec("From", "From contains", Kind.Text),
                    new Spec("Pattern", "Code pattern", Kind.Text, Hint: @"A regular expression for the code; the first group is taken when it has one. Default six digits (\b\d{6}\b). Example: code is (\w+)"),
                    new Spec("LinkPattern", "Link pattern", Kind.Text, Hint: "Empty = the first link of the mail. Example: verify|confirm = the first link that has one of these words."),
                    new Spec("WaitSeconds", "Wait for the mail (s)", Kind.Text, Hint: "Default 60."),
                    new Spec("RequireCode", "Fail when there is no code", Kind.Combo, ["false", "true"]),
                    new Spec("User", "IMAP user", Kind.Text, Visible: IsImap),
                    new Spec("Port", "IMAP port", Kind.Text, Hint: "Default 993.", Visible: IsImap));
                _body.Children.Add(PasswordField("Mailbox password / client secret", "IMAP: the password of the user. Graph: the client secret of the app registration. Not needed for the other kinds."));
                break;
            case "fileserver":
                AddAll(new Spec("Kind", "Kind", Kind.Combo, LoadTestingTool.Execution.FileServerStepExecutor.Kinds, Hint: "SFTP: files over SSH (port 22), the usual one. FTP: without encryption. FTPS: FTP with TLS (port 21), FTPS implicit: the older way (port 990). Folder: a shared Windows folder."),
                    new Spec("Action", "Action", Kind.Combo, ["wait", .. LoadTestingTool.Execution.FileServerStepExecutor.Actions.Where(a => a != "wait")], Hint: "wait: until the file is there and no longer grows. download: to the suite folder. read: its text is the answer. upload: a local file, or the Template as the content. list, move, delete."),
                    new Spec("Server", "Server", Kind.Text, Hint: "SFTP and FTP: the name, for example sftp.example.com. Folder: the folder, for example \\\\server\\share\\drop; it is opened with your own Windows rights."),
                    new Spec("Port", "Port", Kind.Number, Hint: "Empty = the usual one: SFTP 22, FTP and FTPS 21, FTPS implicit 990.", Visible: FileServerIsRemote),
                    new Spec("User", "User", Kind.Text, Visible: FileServerIsRemote),
                    new Spec("PrivateKey", "Private key file", Kind.Text, Hint: "SFTP, instead of a password: the key file (a full path is best, so it is not in the suite folder). The password below is then the passphrase of the key.", Visible: c => FileServerKind(c) == "SFTP"),
                    new Spec("HostKey", "Host key", Kind.Text, Hint: "Optional: the fingerprint the server must have, SHA256:…. Empty = every server is accepted. The step's log shows the fingerprint (host key), so you can copy it from there.", Visible: c => FileServerKind(c) == "SFTP"),
                    new Spec("Certificate", "Certificate", Kind.Combo, ["trusted", "any"], Hint: "any: also accept a certificate this computer does not trust. Only for a test server.", Visible: c => FileServerKind(c)?.StartsWith("FTPS") == true));
                if (FileServerIsRemote(_config)) _body.Children.Add(PasswordField("Password", "The password of the user (or the passphrase of the private key)."));
                AddAll(new Spec("Path", "Path on the server", Kind.Text, Hint: "For example out/order_*_id_*.xml. The name may have * and ?; the newest file that fits is taken (list and delete: all of them)."),
                    new Spec("Local", "Local file", Kind.Text, Hint: "upload: a file of the suite's Files folder or a full path; empty = the Template is the content. download: where it goes in the suite folder; empty = Files/ with the same name.", Visible: c => FileServerAction(c, "upload", "download")),
                    new Spec("MoveTo", "Move to", Kind.Text, Hint: "A folder with / at the end (done/) or a new path.", Visible: c => FileServerAction(c, "move")),
                    new Spec("WaitSeconds", "Wait for the file (s)", Kind.Number, Hint: "Default 30. 0 = it must be there now. Keep it below the step's Timeout.", Visible: c => !FileServerAction(c, "upload", "list", "delete")),
                    new Spec("DeleteAfter", "Delete it on the server afterwards", Kind.Combo, ["no", "yes"], Visible: c => FileServerAction(c, "download", "read")),
                    new Spec("MakeFolder", "Make the folder when it is not there", Kind.Combo, ["no", "yes"], Visible: c => FileServerAction(c, "upload")),
                    new Spec("SafeName", "Send under a temporary name first", Kind.Combo, ["no", "yes"], Hint: "yes: it is sent as name.part and gets its name when it is whole, so a program that watches the folder never takes half a file.", Visible: c => FileServerAction(c, "upload")),
                    new Spec("TextEncoding", "Text encoding", Kind.Combo, LoadTestingTool.Execution.FileEncodings.Choices.ToArray(), Hint: "Empty = UTF-8.", Visible: c => FileServerAction(c, "read", "upload")));
                break;
            case "queue":
                AddAll(new Spec("Kind", "Kind", Kind.Combo, LoadTestingTool.Execution.QueueStepExecutor.Kinds, Hint: "The kind of server. Example is a queue in the memory of the runner, to try the step without a server."),
                    new Spec("Action", "Action", Kind.Combo, LoadTestingTool.Execution.QueueStepExecutor.Actions, Hint: "wait: for the message that fits. send: the Template is the message. listen (RabbitMQ exchange, Kafka): keeps the messages from now on; put it before the step that causes the message. count: how many there are. clear: throws all away; not for a queue others use."),
                    new Spec("Server", "Server", Kind.Text, Hint: "RabbitMQ: mq.example.com:5672. Kafka: kafka1.example.com:9092 (several with a comma). Service Bus: the connection string with {password} in place of the key (Endpoint=sb://shop.servicebus.windows.net/;SharedAccessKeyName=test;SharedAccessKey={password}), or only shop.servicebus.windows.net. MSMQ: the computer; empty = this one.", Visible: c => !QueueIs(c, "Example")),
                    new Spec("VirtualHost", "Virtual host", Kind.Text, Hint: "Empty = /", Visible: c => QueueIs(c, "RabbitMQ")),
                    new Spec("User", "User", Kind.Text, Hint: "RabbitMQ: empty = guest. Kafka: empty = no sign-in. Service Bus without a connection string: the name of the key; empty = the Azure sign-in of this computer.", Visible: c => !QueueIs(c, "MSMQ", "Example")),
                    new Spec("SignIn", "Sign-in", Kind.Combo, LoadTestingTool.Execution.QueueStepExecutor.SignIns, Hint: "What the Kafka server wants (SASL). Only with a User.", Visible: c => QueueIs(c, "Kafka")),
                    new Spec("Tls", "TLS", Kind.Combo, LoadTestingTool.Execution.QueueStepExecutor.TlsChoices, Hint: "yes: an encrypted connection (RabbitMQ port 5671, Kafka often 9093). any certificate: also one this computer does not trust; only for a test server.", Visible: c => QueueIs(c, "RabbitMQ", "Kafka")));
                if (!QueueIs(_config, "MSMQ", "Example")) _body.Children.Add(PasswordField("Password", "The password of the user, or the key of Service Bus: it is put in at {password} of the connection string."));
                AddAll(new Spec("Queue", QueueIs(_config, "Kafka") ? "Topic" : QueueIs(_config, "Service Bus") ? "Queue or topic" : "Queue", Kind.Text, Hint: "Service Bus: the dead letters are orders/$deadletterqueue. MSMQ: orders is the private queue private$\\orders."),
                    new Spec("Subscription", "Subscription", Kind.Text, Hint: "Only for a topic: the subscription to read from.", Visible: c => QueueIs(c, "Service Bus") && !QueueDoes(c, "send")),
                    new Spec("Session", "Session", Kind.Text, Hint: "Only for a queue or subscription with sessions.", Visible: c => QueueIs(c, "Service Bus")),
                    new Spec("Exchange", "Exchange", Kind.Text, Hint: "In place of a queue. An exchange keeps nothing: to wait, put a step with the action listen, and the same exchange and routing key, before the step that causes the message.", Visible: c => QueueIs(c, "RabbitMQ") && !QueueDoes(c, "count", "clear")),
                    new Spec("Key", QueueIs(_config, "Kafka") ? "Key" : "Routing key", Kind.Text, Hint: "RabbitMQ: only with an exchange; to listen on a topic exchange it may have * and #. Kafka: the key of the message, usually the id of the order.", Visible: c => QueueIs(c, "RabbitMQ") && !QueueDoes(c, "count", "clear") || QueueIs(c, "Kafka") && QueueDoes(c, "send")),
                    new Spec("Match", "Message must have", Kind.Pairs, Hint: "A path in the message (JSON or XML) and the value it must have, for example order.id = _order_. Also headers.NAME, key, correlationId and subject.", Visible: c => QueueDoes(c, "wait")),
                    new Spec("Contains", "Message contains", Kind.Text, Hint: "A text anywhere in the message.", Visible: c => QueueDoes(c, "wait")),
                    new Spec("Messages", "Number of messages", Kind.Number, Hint: "Default 1. With 2 or more the answer is {\"count\":2,\"messages\":[…]}.", Visible: c => QueueDoes(c, "wait")),
                    new Spec("Expect", "Expect", Kind.Combo, ["message", "no message"], Hint: "no message: the step passes when nothing that fits comes within the wait.", Visible: c => QueueDoes(c, "wait")),
                    new Spec("WaitSeconds", "Wait at most (s)", Kind.Number, Hint: "Default 30. 0 = it must be there now. Keep it below the step's Timeout.", Visible: c => QueueDoes(c, "wait")),
                    new Spec("Remove", "Take it off the queue", Kind.Combo, ["yes", "no"], Hint: "no: only look; it stays for the program it is for.", Visible: c => QueueDoes(c, "wait") && !QueueIs(c, "Kafka")),
                    new Spec("From", "Read from", Kind.Combo, ["row", "start"], Hint: "row: the messages since the data row started. start: everything the topic still has.", Visible: c => QueueIs(c, "Kafka") && QueueDoes(c, "wait")),
                    new Spec("Properties", "Headers", Kind.Pairs, Hint: "Name and value (Service Bus: application properties).", Visible: c => QueueDoes(c, "send") && !QueueIs(c, "MSMQ")),
                    new Spec("ContentType", "Content type", Kind.Text, Hint: "Empty = seen from the message: application/json, application/xml or text/plain.", Visible: c => QueueDoes(c, "send") && !QueueIs(c, "MSMQ")),
                    new Spec("CorrelationId", "Correlation id", Kind.Text, Visible: c => QueueDoes(c, "send") && !QueueIs(c, "MSMQ")),
                    new Spec("ReplyTo", "Reply to", Kind.Text, Hint: "The queue the answer must go to.", Visible: c => QueueDoes(c, "send") && QueueIs(c, "RabbitMQ", "Service Bus", "Example")),
                    new Spec("Subject", "Subject", Kind.Text, Hint: "Service Bus: the subject (label). MSMQ: the label. RabbitMQ: the type.", Visible: c => QueueDoes(c, "send") && !QueueIs(c, "Kafka")),
                    new Spec("Transactional", "Transactional queue", Kind.Combo, ["auto", "yes", "no"], Hint: "auto asks a queue of this computer. For a queue on another computer say yes or no: with the wrong one MSMQ throws the message away without a word.", Visible: c => QueueIs(c, "MSMQ") && QueueDoes(c, "send")),
                    new Spec("Message", "Message (when there is no Template)", Kind.Multi, Visible: c => c.ContainsKey("Message") && QueueDoes(c, "send")));
                break;
            case "program":
                AddAll(new Spec("Kind", "Kind", Kind.Combo, LoadTestingTool.Execution.ProgramStepExecutor.Kinds, Hint: "Program: one program with arguments. PowerShell: the Template is a .ps1 script. Command: the Template is what you would type in a command window (cmd)."),
                    new Spec("File", "Program", Kind.Text, Hint: "A full path (C:\\Tools\\import.exe), a path in the suite folder (Tools/import.exe) or a name that is in the PATH (git).", Visible: c => ProgramIs(c, "Program")),
                    new Spec("Script", "Script (when there is no Template)", Kind.Multi, Visible: c => c.ContainsKey("Script") && !ProgramIs(c, "Program")),
                    new Spec("Arguments", "Arguments", Kind.Multi, Hint: "One line: as in a command window, with quotes around a value with spaces: --file \"_name_\". Several lines (Program only): every line is one argument exactly as it is, without quotes; the safe way for values from the data."),
                    new Spec("WorkingFolder", "Working folder", Kind.Text, Hint: "Empty = the suite folder."),
                    new Spec("ExitCodes", "Good exit codes", Kind.Text, Hint: "Default 0. A list such as 0,1 or any."),
                    new Spec("TimeoutSeconds", "Stop it after (s)", Kind.Number, Hint: "Default 120. The program and everything it started is stopped then, and the step fails. Keep it below the step's Timeout."),
                    new Spec("Input", "Typed input", Kind.Multi, Hint: "Text for a program that asks for something. Most programs do not need it."),
                    new Spec("Environment", "Environment variables", Kind.Pairs, Hint: "Name and value, for the program only. In PowerShell: $env:NAME"),
                    new Spec("PowerShell", "PowerShell version", Kind.Combo, ["windows", "7"], Hint: "windows (default): Windows PowerShell 5.1, which every Windows has. 7: PowerShell 7 (pwsh), when it is installed.", Visible: c => ProgramIs(c, "PowerShell")));
                _body.Children.Add(PasswordField("Password", "Optional. Written as {password} in the arguments, the script, the input or an environment variable."));
                break;
            case "websocket":
                AddAll(new Spec("Kind", "Kind", Kind.Combo, ["WebSocket", "SignalR"], Hint: "SignalR: an ASP.NET Core hub; the Target URL is the address of the hub, e.g. https://shop.test/hubs/orders."),
                    new Spec("Action", "Action", Kind.Combo, LoadTestingTool.Execution.WebSocketStepExecutor.Actions, Hint: "send and wait (default): sends the Template, when there is one, and waits for a message. open: only connects. wait: waits for a message the server sends by itself. Every action except close opens the connection first when it is not open and the step has a Target URL."),
                    new Spec("Connection", "Connection name", Kind.Text, Hint: "Empty = main. Steps of the same data row with the same name use the same connection; a later step needs no Target URL. Give two names to be two users at once.", Visible: _ => true),
                    new Spec("Method", "Hub method to call", Kind.Text, Hint: "For example JoinGroup. The Template holds its arguments as a JSON list: [ \"_group_\", 5 ]", Visible: c => LiveSignalR(c) && !LiveIs(c, "wait", "close")),
                    new Spec("Event", "Wait for event", Kind.Text, Hint: "The name of the event the hub sends, for example OrderCreated. Empty = any.", Visible: c => LiveSignalR(c) && LiveWaits(c)),
                    new Spec("Match", "Message must have", Kind.Pairs, Hint: "A path in the message and the value it must have, for example orderId = _order_. Other messages are left for later steps. SignalR: the path is looked for in the first argument.", Visible: LiveWaits),
                    new Spec("Contains", "Message contains", Kind.Text, Hint: "A text anywhere in the message.", Visible: LiveWaits),
                    new Spec("Messages", "Number of messages", Kind.Number, Hint: "Default 1. With 2 or more the answer is {\"count\":2,\"messages\":[…]}.", Visible: LiveWaits),
                    new Spec("Expect", "Expect", Kind.Combo, ["message", "no message"], Hint: "no message: the step passes when nothing that fits comes within the wait, for example when another user must not be told.", Visible: LiveWaits),
                    new Spec("WaitSeconds", "Wait at most (s)", Kind.Number, Hint: "Default 30. Also how long a hub method may take to answer. Keep it below the step's Timeout.", Visible: c => !LiveIs(c, "close", "open") || LiveSignalR(c)),
                    new Spec("SubProtocol", "Sub-protocol", Kind.Text, Hint: "Only when the server asks for one, for example graphql-transport-ws.", Visible: c => !LiveSignalR(c) && !LiveIs(c, "close")),
                    new Spec("Message", "Message (when there is no Template)", Kind.Multi, Visible: c => c.ContainsKey("Message")));
                break;
            case "actionmanual":
                AddAll(new Spec("Message", "Message", Kind.Multi, Hint: "What the person sees when the run stops here. May use _column_ values and <From_response_Step.path_r>. Example: Approve order _orderId_ for <From_response_Create.customer.name_r> in the test system, then press Pass. Empty = the ManualInfo column of the data sheet."));
                break;
            case "graphql" or "caseql":
                _body.Children.Add(Note("The query is the Template (Template tab). Variables are name and value rows; a value may be _column_ or a <From_response_Step.path_r> reference."));
                AddAll(new Spec("OperationName", "Operation name", Kind.Text), new Spec("Variables", "Variables", Kind.Pairs),
                    new Spec("Source", "Query file (older workbooks)", Kind.Path, Hint: "Overrides the template.", Folder: "Queries", Visible: c => c.ContainsKey("Source")),
                    new Spec("Inline", "Query (older workbooks)", Kind.Multi, Hint: "Used when no template is set.", Visible: c => c.ContainsKey("Inline")));
                break;
            case "wcf":
                _body.Children.Add(WsdlButton());
                AddAll(new Spec("SoapAction", "SOAP action", Kind.Text, Hint: "e.g. http://tempuri.org/IOrders/GetOrder"), new Spec("SoapVersion", "SOAP version", Kind.Combo, ["1.1", "1.2"]),
                    new Spec("Username", "User name", Kind.Text, Hint: "Optional. Adds a WS-Security UsernameToken. Can use _column_ placeholders."), 
                    new Spec("HeaderXml", "Extra header XML", Kind.Multi, Hint: "Optional. Put inside the SOAP header."));
                _body.Children.Add(PasswordField("WS-Security password", "The password of the user name above (WS-Security UsernameToken)."));
                break;
            case "sql":
                _body.Children.Add(Note("The SQL is the Template (Template tab); use @name for the parameters below (Oracle: :name). A stored procedure only needs its name."));
                AddAll(new Spec("Provider", "Database", Kind.Combo, LoadTestingTool.Execution.SqlProviders.All, Hint: "PostgreSQL, Oracle and MySQL (MariaDB too) need nothing installed on this computer."),
                    new Spec("ConnectionString", "Connection string", Kind.Multi, Hint: "SqlServer: Server=db1;Database=Shop;User Id=app;Password={password};TrustServerCertificate=true. PostgreSQL: Host=db1;Database=shop;Username=app;Password={password}. Oracle: Data Source=db1:1521/SERVICE;User Id=app;Password={password}. MySQL: Server=db1;Database=shop;User ID=app;Password={password}. Sqlite: Data Source=Files/sample.db. {password} marks where the saved password goes."));
                _body.Children.Add(PasswordField());
                AddAll(new Spec("ConnectionProfile", "Connection profile (older workbooks)", Kind.Text, Hint: "A profile name from appsettings.json; used when there is no connection string.", Visible: c => c.ContainsKey("ConnectionProfile")),
                    new Spec("CommandType", "Command type", Kind.Combo, ["Text", "StoredProcedure"]),
                    new Spec("Procedure", "Procedure", Kind.Text, Visible: IsProcedure), new Spec("Parameters", "Parameters", Kind.Pairs, Hint: "Name and value; the value may be _column_ or a <From_response_Step.path_r> reference."),
                    new Spec("Outputs", "Outputs", Kind.Pairs, Hint: "Output name → variable to keep from the result"),
                    new Spec("CommandText", "Command (older workbooks)", Kind.Multi, Visible: c => c.ContainsKey("CommandText") && !IsProcedure(c)),
                    new Spec("Source", "Command file (older workbooks)", Kind.Path, Hint: "Overrides the template.", Folder: "Queries", Visible: c => c.ContainsKey("Source")));
                break;
            case "file":
                AddAll(new Spec("Action", "Action", Kind.Combo, ["Read", "Json", "Info", "ReadBinary", "Write", "Append", "WriteBinary", "AppendBinary"]));
                _body.Children.Add(FileSourceField());
                AddAll(new Spec("Path", "File", Kind.Path),
                    new Spec("Content", "Content", Kind.Multi, Visible: c => Writes(c)), new Spec("JsonPath", "JSON path", Kind.Text, Hint: "For Read or Json: take one value of the JSON file, e.g. $.items[0].id", Visible: c => Is(c, "Action", "Json") || Is(c, "Action", "Read")), new Spec("TextEncoding", "Text encoding", Kind.Combo, LoadTestingTool.Execution.FileEncodings.Choices.ToArray(), Hint: "Empty = UTF-8. Choose iso-8859-1 or windows-1252 for old Western files, utf-16 for files saved as Unicode by Windows tools, utf-8-bom to write a byte order mark.", Visible: c => Is(c, "Action", "Read") || Is(c, "Action", "Json") || Is(c, "Action", "Write") || Is(c, "Action", "Append")), new Spec("Gps", "Include GPS position", Kind.Combo, ["no", "yes"], Visible: c => Is(c, "Action", "Info")),
                    new Spec("ReturnAs", "Return as", Kind.Combo, ["", "rows", "csv", "text", "paragraphs", "tables", "markdown", "pages"], Hint: "Read of Excel/CSV: rows (JSON list of objects, default for Excel), csv, text. Word: text (default), paragraphs, tables, markdown. PDF: text (default), pages. Empty = plain text for text files.", Visible: c => Is(c, "Action", "Read")),
                    new Spec("Sheet", "Sheet (Excel)", Kind.Text, Hint: "Read: name or number, empty = first sheet. Write: the name of the new sheet (default Sheet1)", Visible: c => Is(c, "Action", "Read") || Is(c, "Action", "Write")),
                    new Spec("Range", "Cell range (Excel)", Kind.Text, Hint: "For example A1:D20; empty = all used cells", Visible: c => Is(c, "Action", "Read")),
                    new Spec("Header", "First row has names", Kind.Combo, ["yes", "no"], Visible: c => Is(c, "Action", "Read")),
                    new Spec("Delimiter", "Delimiter (CSV)", Kind.Text, Hint: "Empty = found by itself", Visible: c => Is(c, "Action", "Read")),
                    new Spec("MaxRows", "Max rows", Kind.Number, Hint: "Default 10000; a bigger sheet fails with a message (use a ForEach with Skip/Take instead)", Visible: c => Is(c, "Action", "Read")),
                    new Spec("OutputVariable", "Output variable", Kind.Text), new Spec("OutputMode", "Output mode", Kind.Combo, ["Reference", "Value", "Base64"]),
                    new Spec("ContentType", "Content type", Kind.Combo, ContentTypes), new Spec("MaxBytes", "Max bytes", Kind.Number));
                break;
            case "script":
                _body.Children.Add(Note("The C# code is the Template (Template tab). Edit script… opens it with suggestions, Validate and Add variable."));
                _body.Children.Add(ScriptTemplateButton());
                AddAll(new Spec("Source", "Script file (older workbooks)", Kind.Path, Folder: "Scripts", Visible: c => c.ContainsKey("Source")),
                    new Spec("Inline", "Inline script (older workbooks)", Kind.Multi, Hint: "Used when no template is set. Ctrl+Space or a dot suggests C#.", CSharp: true, Visible: c => c.ContainsKey("Inline")));
                break;
            case "desktop":
            {
                var recordPanel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
                var programPanel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
                var picturePanel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
                recordPanel.Children.Add(Note("The C# script is the Template (Template tab); Edit script… opens it with suggestions and Validate. Launch(path) starts the program, Window(\"title\") picks its window, then Click(\"id=btnOk\"), Fill, Type, Select, ExpectText(...), WaitGone(...). A control is found by id=, name=, name~= (contains), class=, type= and index=; every wait stops after Wait (s) and says what it waited for."));
                recordPanel.Children.Add(new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children = { DesktopRecordButton(), DesktopInspectorButton(), SapImportButton(), ScriptTemplateButton(desktop: true) } });
                AddAll(programPanel,
                    new Spec("RunOn", "Run on", Kind.Combo, DesktopRunOnChoices(), Hint: "this pc: the program runs on the computer of the runner, sharing its mouse, keyboard and screen. An agent name (from agents.json next to the workbook): the script runs on that VM or test PC, which keeps its own mouse, keyboard and screen; start it there with  OmniTestEngine.Runner --desktop-agent --port 7710 --key SECRET"),
                    new Spec("Window", "Window", Kind.Combo, ["normal", "hidden desktop"], Hint: "normal: the program opens on your screen and the step uses your mouse and keyboard. hidden desktop: the program opens on a second, invisible Windows desktop, so you can keep working (Windows only). Click, Fill, Select, Tick, reading text and checks work there; MouseClick, DoubleClick, RightClick, Type and the picture or text search on the screen cannot, and the step says so before it starts. Pictures are taken of the window itself."),
                    new Spec("WaitSeconds", "Wait for a window or control (s)", Kind.Number, Hint: "Default 15. Nothing sleeps a fixed time: every wait looks again every 100 ms and fails with what it waited for."),
                    new Spec("TimeoutSeconds", "Whole script within (s)", Kind.Number, Hint: "Default 120."),
                    new Spec("CloseAtEnd", "Close started programs at the end", Kind.Combo, ["yes", "no"]),
                    new Spec("DialogRules", "Dialog rules", Kind.Multi, Hint: "One rule per line for windows that pop up while the step runs: 'Are you sure => Yes' presses Yes, 'Error => fail' fails the step with what the window says. /regex/ works too. A crash box of the program ('has stopped working') always fails the step, with its picture and the Windows event log entry."),
                    new Spec("SystemChanges", "System changes", Kind.Combo, ["not allowed", "allowed"], Hint: "allowed: CloseRunning, CopyFile, ResetFolder, SetRegistry and DeleteRegistry may change this computer (to start the program clean). Not allowed: they refuse."),
                    new Spec("RepairSimilar", "Repair a control that looks changed", Kind.Combo, ["yes", "no"], Hint: "yes (default): when no way of a selector finds the control after a short wait, the control of the window that looks most like it is used (a button renamed from \"Log in\" to \"Login\", an id from btnSave to btnSaveData), but only when it is the same kind of control and clearly the best. The step passes with a Locator healed row. no: the step fails and names the closest controls."),
                    new Spec("Heal", "Save a repaired selector", Kind.Combo, ["suggest", "update", "no"], Hint: "suggest (default): a selector that was repaired, or that only a later way found, is written into a copy of the script (name.healed.cs) and the result shows an Update the script button. update: the script itself is changed (the old one is kept in .backup); a saved screen (@Login.User) is changed in Screens.json. no: nothing is written. Not for a script that is Inline."),
                    new Spec("UnderscoreVariables", "Names like _x_ in the template", Kind.Combo, ["auto", "replace", "ignore"], Hint: "auto: a Browser, Desktop or Script step replaces _name_ by the request column of that name and leaves every other _name_ as text; a WebFlow replaces none (a recording holds many names like __VIEWSTATE). replace: the names that are request columns are replaced (WebFlow too). ignore: nothing is replaced, every _name_ stays text."),
                    new Spec("Inline", "Inline script (older workbooks)", Kind.Multi, Hint: "Used when no template is set.", CSharp: true, Visible: c => c.ContainsKey("Inline")));
                AddAll(picturePanel,
                    new Spec("Screenshot", "Screenshot", Kind.Combo, ["on failure", "always", "never"], Hint: "A picture of the window (or of the screen) kept in the Screenshots folder."),
                    new Spec("Viewport", "Viewport", Kind.Combo, ["none", "frame"], Hint: "frame: every window the script picks is put at the same place and size, inside a frame window when the step runs from the editor, so the picture is the same every run. none: the program keeps its own place."),
                    new Spec("ViewportWidth", "Viewport width (px)", Kind.Number, Hint: "Default 1024.", Visible: c => string.Equals(c["Viewport"]?.ToString(), "frame", StringComparison.OrdinalIgnoreCase)),
                    new Spec("ViewportHeight", "Viewport height (px)", Kind.Number, Hint: "Default 768.", Visible: c => string.Equals(c["Viewport"]?.ToString(), "frame", StringComparison.OrdinalIgnoreCase)));
                _body.Children.Add(new TabControl { Tag = "desktop-tabs", Items = { new TabItem { Header = "Recording", Tag = "tab-recording", Content = recordPanel }, new TabItem { Header = "Program", Tag = "tab-program", Content = programPanel }, new TabItem { Header = "Screenshot", Tag = "tab-screenshot", Content = picturePanel } } });
                break;
            }
            case "webflow" or "browser":
                BuildWeb();
                break;
            case "http" when string.Equals(_step.Value("contenttype").Trim(), "multipart/form-data", StringComparison.OrdinalIgnoreCase):
                _body.Children.Add(BuildParts());
                break;
        }
    }

    private static readonly string[] BodyTypes = ["application/json", "application/xml", "text/plain", "application/graphql", "application/x-www-form-urlencoded", "multipart/form-data", "application/octet-stream"];

    /// <summary>The body format; choosing multipart/form-data brings up the parts below.</summary>
    private Control ContentTypeField()
    {
        var current = _step.Value("contenttype").Trim();
        var options = BodyTypes.ToList();
        if (current.Length > 0 && !options.Contains(current, StringComparer.OrdinalIgnoreCase)) options.Add(current);
        var combo = new ComboBox { ItemsSource = options, HorizontalAlignment = HorizontalAlignment.Stretch, SelectedItem = options.FirstOrDefault(o => string.Equals(o, current, StringComparison.OrdinalIgnoreCase)) };
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is string chosen && !string.Equals(chosen, _step.Value("contenttype"), StringComparison.Ordinal)) _step.Write("contenttype", chosen); };
        return new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "Body format (content type)", FontSize = 12, Foreground = Muted }, combo } };
    }

    /// <summary>Which authentication profile the step uses: the instance's default, none, or one of the profiles (instance or global). Saved as "auth" in the step settings.</summary>
    private Control AuthField()
    {
        var names = _step.Editor?.AuthProfileNames?.Invoke() ?? [];
        var current = _config["auth"] is JsonValue ? _config["auth"]!.ToString() : string.Empty;
        var options = new List<string> { "default", "none" }; options.AddRange(names);
        var inline = _config["auth"] is JsonObject;
        if (inline) options.Add("(written in the settings)");
        else if (current.Length > 0 && !options.Contains(current, StringComparer.OrdinalIgnoreCase)) options.Add(current);
        var shown = inline ? "(written in the settings)" : options.FirstOrDefault(o => string.Equals(o, current.Length == 0 ? "default" : current, StringComparison.OrdinalIgnoreCase)) ?? "default";
        var combo = new ComboBox { ItemsSource = options, SelectedItem = shown, HorizontalAlignment = HorizontalAlignment.Stretch, Tag = "step-auth" };
        var error = new TextBlock { IsVisible = false };
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is not string chosen || chosen == "(written in the settings)") return;
            Commit(new Spec("auth", "Authentication", Kind.Text), chosen.Equals("default", StringComparison.OrdinalIgnoreCase) ? string.Empty : chosen, error);
        };
        return new StackPanel { Spacing = 4, Children =
        {
            new TextBlock { Text = "Authentication", FontSize = 12, Foreground = Muted }, combo,
            new TextBlock { Text = names.Count == 0 ? "default = the suite's default profile (none defined yet: right-click the suite > Authentication…). none = send no credentials." : "default = the suite's default profile, none = send no credentials, or one of the profiles (right-click the suite > Authentication… to change them).", FontSize = 11, Foreground = Muted, TextWrapping = TextWrapping.Wrap },
        } };
    }

    /// <summary>A setting's value, or the default shown when it is empty.</summary>
    private string Val(string key, string fallback) => _config[key]?.ToString() is { Length: > 0 } v ? v : fallback;

    /// <summary>A part of a long form: a header with a summary line (shown when closed), and the fields inside.</summary>
    private Control Section(string title, Func<string> summary, bool open, params Spec[] specs)
    {
        var body = new StackPanel { Spacing = 10, Margin = new Thickness(0, 8, 0, 4) };
        AddAll(body, specs);
        var changed = specs.Any(Changed);
        open = open || changed;   // a section with changed settings opens by itself
        var summaryText = new TextBlock { Text = summary(), FontSize = 12, Foreground = Muted, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), IsVisible = !open };
        var head = new DockPanel { LastChildFill = true };
        var titleText = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(titleText, Dock.Left); head.Children.Add(titleText);
        if (changed) { var dot = ChangedDot(); DockPanel.SetDock(dot, Dock.Right); head.Children.Add(dot); }
        head.Children.Add(summaryText);
        var expander = new Expander { Header = head, IsExpanded = open, Content = body, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Tag = "section-" + title };
        expander.PropertyChanged += (_, e) => { if (e.Property == Expander.IsExpandedProperty) summaryText.IsVisible = !expander.IsExpanded; };
        return expander;
    }

    /// <summary>The Web step's ways to run (one choice): the first five are a Browser step with its keys, Requests only is a WebFlow step.</summary>
    internal static readonly (string Name, string Explain)[] WebModes =
    [
        ("Real browser", "Every row runs the script in its own browser."),
        ("Lite browser", "Every row runs the script in a real browser, many rows share one hidden Chrome without pictures and styles: 20–50 users on one PC."),
        ("Hybrid load", "Row 1 runs the real browser and records; the next rows (Browser users) run lite browsers; all other rows send the browser's requests without a browser."),
        ("One user only", "Only one row of the run (the first that gets here) runs this step; the others skip it."),
        ("Record requests", "The browser runs as usual and everything it sends is saved as a requests file, for Requests only or another step."),
        ("Requests only", "No browser: every row sends the recorded requests (the Template is a .json file), with its own cookies and values."),
    ];

    /// <summary>The mode this Web step runs in, read from its type and settings.</summary>
    internal string WebMode => Type == "webflow" ? "Requests only" : Is(_config, "HybridLoad", "yes") ? "Hybrid load" : Is(_config, "LiteBrowser", "yes") ? "Lite browser" : Is(_config, "OneUserOnly", "yes") ? "One user only" : Val("SaveAsWebFlow", "").Length > 0 ? "Record requests" : "Real browser";

    /// <summary>The tab that was open, so a change that rebuilds the form does not jump back to the first tab.</summary>
    private string? _webTab;

    private static StackPanel TabPanel() => new() { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };

    /// <summary>The Web step (Browser and WebFlow in one): How it runs at the top, and the tabs of that mode.</summary>
    private void BuildWeb()
    {
        var mode = WebMode;
        _body.Children.Add(WebModeBar(mode));
        var tabs = new List<TabItem>();
        void Tab(string header, string tag, Control content) => tabs.Add(new TabItem { Header = header, Tag = tag, Content = content });
        if (mode == "Requests only")
        {
            var record = TabPanel();
            record.Children.Add(Note("The recorded requests are the Template (a .json file). Record… opens a browser and lists what it sends; Edit requests… changes the list. {{name}} in a request is a value taken out of an earlier answer or a request column."));
            record.Children.Add(new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children = { WebFlowRecordButton(false), WebFlowRecordButton(true) } });
            Tab("Recording", "tab-recording", record);
            Tab("Requests", "tab-requests", RequestsOnlyPanel());
            Tab("Timing and checks", "tab-timing", TimingPanel(hybrid: false));
        }
        else
        {
            var script = TabPanel();
            script.Children.Add(Note("The Playwright C# script is the Template. Record… opens a browser and writes it from your clicks; Edit script… changes it. In the script, page, context, browser and Runtime are ready; _column_ reads a request column."));
            script.Children.Add(BrowserButtons());
            Tab("Script", "tab-recording", script);
            if (mode == "Hybrid load") Tab("Requests", "tab-requests", HybridRequestsPanel());
            if (mode == "Record requests") Tab("Requests", "tab-requests", RecordRequestsPanel());
            Tab("Browser", "tab-browser", BrowserPanel(mode));
            if (mode == "Hybrid load") Tab("Timing and checks", "tab-timing", TimingPanel(hybrid: true));
            Tab("Debug", "tab-debug", DebugPanel());
        }
        var control = new TabControl { Tag = mode == "Requests only" ? "webflow-tabs" : "browser-tabs" };
        foreach (var tab in tabs) control.Items.Add(tab);
        var again = tabs.FindIndex(t => Equals(t.Tag, _webTab));
        control.SelectedIndex = again < 0 ? 0 : again;
        control.SelectionChanged += (_, _) => { if (control.SelectedItem is TabItem t) _webTab = t.Tag as string; };
        _body.Children.Add(control);
    }

    /// <summary>"How it runs": one drop-down for the mode, its explanation, and a badge (Web · Hybrid load).</summary>
    private Control WebModeBar(string mode)
    {
        var combo = new ComboBox { ItemsSource = WebModes.Select(m => m.Name).ToList(), SelectedItem = mode, Tag = "web-mode", HorizontalAlignment = HorizontalAlignment.Stretch };
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is string chosen && chosen != mode) SetWebMode(chosen); };
        var head = new DockPanel();
        var badge = new Border { Classes = { "badge" }, Padding = new Thickness(8, 2), CornerRadius = new CornerRadius(8), Background = Palette.Brush("#1B3358"), VerticalAlignment = VerticalAlignment.Center, Child = new TextBlock { Text = "Web · " + mode, FontSize = 12, Foreground = Palette.Brush("#7DB4FF"), Tag = "web-badge" } };
        DockPanel.SetDock(badge, Dock.Right); head.Children.Add(badge);
        head.Children.Add(new TextBlock { Text = "How it runs", FontWeight = FontWeight.SemiBold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        var panel = new StackPanel { Spacing = 6, Children =
        {
            head, combo,
            new TextBlock { Text = WebModes.First(m => m.Name == mode).Explain, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Muted, Tag = "run-mode-explain" },
        } };
        return new Border { Classes = { "card" }, Padding = new Thickness(12), Child = panel, Tag = "web-mode-card" };
    }

    /// <summary>
    /// Changes the mode. Between the browser modes only the keys change; to Requests only the step becomes a WebFlow step whose Template is the
    /// recorded requests (the script is kept in WebScript), and back again (the requests file is kept in WebRequests).
    /// </summary>
    internal void SetWebMode(string chosen)
    {
        if (chosen == "Requests only")
        {
            if (Type == "webflow") return;
            var script = _step.Value("templetsource").Trim();
            if (script.Length > 0) _config["WebScript"] = script;
            var requests = Val("WebRequests", "");
            if (requests.Length == 0) requests = Val("SaveAsWebFlow", "");
            if (requests.Length == 0 && HybridFile() is { } hybrid && System.IO.File.Exists(hybrid) && TemplatesFolder() is { } templates) requests = System.IO.Path.GetRelativePath(templates, hybrid).Replace('\\', '/');
            Save();
            _step.Write("templetsource", requests);
            _step.Write("steptype", "WebFlow");
        }
        else
        {
            if (Type == "webflow")
            {
                var requests = _step.Value("templetsource").Trim();
                if (requests.Length > 0) _config["WebRequests"] = requests;
                Save();
                _step.Write("templetsource", Val("WebScript", ""));
                _step.Write("steptype", "Browser");
            }
            SetRunMode(chosen);
        }
        Dispatcher.UIThread.Post(Rebuild);
    }

    private Control BrowserPanel(string mode)
    {
        var panel = TabPanel();
        panel.Children.Add(Section("Browser and window", () => $"{Val("Browser", "default")} · {Val("Window", "headless")} · timeout {Val("TimeoutSeconds", "60")} s", true,
                new Spec("Browser", "Browser", Kind.Combo, ["default", "msedge", "chrome", "chromium", "firefox", "webkit"], Hint: "default: Edge if it is installed, else Chrome, else the browser Playwright installs (TST_DEFAULT_BROWSER puts another one first). msedge and chrome use the browser installed on this computer (no separate channel setting is needed)"),
                new Spec("Window", "Window", Kind.Combo, ["headless", "visible"], Hint: "headless runs without a window; visible shows the browser while the step runs"),
                new Spec("TimeoutSeconds", "Timeout (seconds)", Kind.Number, Hint: "Default 60. The longest the whole script may take"),
                new Spec("SlowMoMs", "Pause between actions (ms)", Kind.Number, Hint: "0 = none. The wait after every action; an action's own Wait (in the recorder) replaces it for that action."),
                new Spec("SettleAfterActions", "Wait for the page to settle after each action", Kind.Combo, ["off", "on"], Hint: "on: after each action wait until the page is quiet (no requests of its own open, no changes, frames loaded), only as long as it is busy. An action's own Wait replaces it. New recordings start with on."),
                new Spec("SettleMaxMs", "Settle at most (ms)", Kind.Number, Hint: "Default 3000. A page that never goes quiet waits this long, then the step goes on (the result's notSettled says where).", Visible: c => (c["SettleAfterActions"]?.ToString() ?? "").Trim().Equals("on", StringComparison.OrdinalIgnoreCase)),
                new Spec("RetryActions", "Retry a failed action (times)", Kind.Number, Hint: "0 = never. An action that fails before it did anything (not there, covered, not ready) is tried again this many times. An action's own Retry (in the recorder) replaces it."),
                new Spec("RetryActionWaitMs", "Wait before retrying (ms)", Kind.Number, Hint: "Default 1000.", Visible: c => int.TryParse(c["RetryActions"]?.ToString(), out var n) && n > 0),
                new Spec("SettleSeconds", "Settle before reading the page (s)", Kind.Number, Hint: "0 = off. Waits up to this long for the network to go quiet before the page text is read for the result"),
                new Spec("MeasureSpeed", "Measure page speed at the end", Kind.Combo, ["no", "yes"], Hint: "yes: when the script has run, how fast the page in view loaded: speed.ttfbMs (first byte), speed.fcpMs (first paint), speed.loadMs, speed.lcpMs (main content shown) and speed.cls (how much the page jumped), as outputs a response column can judge. In the script: await PageSpeed(\"home\", maxLoadMs: 3000)"),
                new Spec("Accessibility", "Check accessibility at the end", Kind.Combo, ["no", "critical", "serious", "moderate", "minor"], Hint: "When the script has run, the page is checked with axe-core by the WCAG 2.1 A and AA rules (labels, alternative texts, contrast, headings …). Every problem of this level or worse is a FAIL row. In the script: await CheckAccessibility(\"checkout\")")));
        if (mode == "Lite browser")
            panel.Children.Add(Section("Lite browser", () => $"{Val("LiteUsersPerChrome", "25")} users per browser · " + (Is(_config, "LiteResources", "yes") ? "loads pictures and styles" : "no pictures or styles"), true,
                new Spec("LiteUsersPerChrome", "Users per browser", Kind.Number, Hint: "Default 25. How many rows share one browser process; more rows start another", Visible: c => Is(c, "LiteBrowser", "yes")),
                new Spec("LiteResources", "Load pictures and styles", Kind.Combo, ["no", "yes"], Hint: "Lite browser: yes loads pictures, fonts, styles and media too, for a site that needs them to work", Visible: c => Is(c, "LiteBrowser", "yes"))));
        if (mode == "One user only") panel.Children.Add(Note("Only the first row that gets here runs this step; the other rows skip it (they pass). Use it for a step that sets something up once, with a Requests only step for the load."));
        panel.Children.Add(Section("Sharing, logins and Windows sign-in", () => string.Join(" · ", new[] { Is(_config, "ShareBrowser", "yes") ? "shared with later steps" : Val("UseBrowserOf", "") is { Length: > 0 } of ? "in the browser of " + of : "own browser", Val("UseLogin", "") is { Length: > 0 } login ? "login " + login : "no saved login", Val("WindowsSignInSites", "") is { Length: > 0 } sites ? "Windows sign-in: " + sites : "" }.Where(x => x.Length > 0)), false,
                new Spec("ShareBrowser", "Share this browser with later steps", Kind.Combo, ["no", "yes"], Hint: "yes: the browser, its page and window stay open when this step has run, so a later Browser step of the same row can carry on in it (choose this step there). It is closed when the row ends, when a step closes it, or when nobody used it for the minutes below. If this step fails it is closed"),
                new Spec("ShareMinutes", "Close it when idle for (minutes)", Kind.Number, Hint: "Default 10", Visible: c => Is(c, "ShareBrowser", "yes")),
                new Spec("UseBrowserOf", "Work in the browser of step", Kind.Combo, SharingStepNames(), Hint: "Choose an earlier Browser step that shares its browser: this step then works in that open browser (same page and window) and starts none of its own, so the browser settings of this step do not apply. Empty: this step starts its own browser"),
                new Spec("CloseSharedBrowser", "Close that browser after this step", Kind.Combo, ["no", "yes"], Visible: c => !string.IsNullOrWhiteSpace(c["UseBrowserOf"]?.ToString())),
                new Spec("SaveLogin", "Save the login as", Kind.Text, Hint: "A name. When the script has run, the browser's login (cookies, local storage) is kept in memory under it while the program is open. May use _column_ (one login per user). Not written to a file"),
                new Spec("UseLogin", "Start with the login saved as", Kind.Suggest, SavedLoginNames(), Hint: "Choose a login another Browser step saves (the list), or type a name (a name with _column_ parts too). It is the name an earlier step (or row) saved the login under: the browser starts logged in, so the script does not log in again. Not found: it starts clean (the result's login output says so)"),
                new Spec("WindowsSignInSites", "Sites that sign in with Windows", Kind.Text, Hint: "Windows integrated sign-in (Kerberos, NTLM) for these sites, commas between: *.corp.local, intranet. Empty: the browser's own rules (your company's policy) and the program's WindowsSignInSites setting. Load users of a hybrid load and WebFlow steps sign in with the account that runs the test, or with the columns WindowsUser and WindowsPassword of their row")));
        panel.Children.Add(Section("Page size, devices and other browsers", () => string.Join(" · ", new[] { "size " + Val("Viewport", "auto"), Val("Device", "") is { Length: > 0 } d ? d : "", Val("Sizes", "") is { Length: > 0 } z ? "screens: " + z : "", Val("Browsers", "") is { Length: > 0 } b ? "browsers: " + b : "" }.Where(x => x.Length > 0)), false,
                new Spec("Viewport", "Page size", Kind.Combo, ["auto", "fill the window", "fixed size"], Hint: "fill the window: the page follows the browser window (it opens maximized). fixed size: the width and height below. auto: the window when visible, unless a size other than 1280 x 720 is set; headless always has a fixed size"),
                new Spec("PopupWindows", "Popup windows", Kind.Combo, ["enlarge", "as opened"], Hint: "Visible runs: a popup a site opens small (an upload or picker window) is made as big as the window that opened it, so its buttons can be clicked. as opened: the size the site asks for."),
                new Spec("ViewportWidth", "Viewport width", Kind.Number),
                new Spec("ViewportHeight", "Viewport height", Kind.Number),
                new Spec("Device", "Pretend to be a device", Kind.Text, Hint: "A phone or tablet: iPhone 13, Pixel 7, iPad Mini, Galaxy S9+ … (Playwright's device names). The page gets its screen size, touch and user agent. Empty: a normal desktop browser"),
                new Spec("Sizes", "Run on these screens", Kind.Text, Hint: "The script runs once per screen: 1366x768, 390x844, iPhone 13, iPad Mini (commas between). Every check row and the error name the screen; the step passes when all pass"),
                new Spec("Browsers", "Run in these browsers", Kind.Text, Hint: "The script runs once per browser: chrome, msedge, firefox, webkit (commas between); together with the screens, every combination")));
        return panel;
    }

    private Control DebugPanel()
    {
        var panel = TabPanel();
        AddAll(panel,
                new Spec("UnderscoreVariables", "Names like _x_ in the template", Kind.Combo, ["auto", "replace", "ignore"], Hint: "auto: a Browser, Desktop or Script step replaces _name_ by the request column of that name and leaves every other _name_ as text; a WebFlow replaces none (a recording holds many names like __VIEWSTATE). replace: the names that are request columns are replaced (WebFlow too). ignore: nothing is replaced, every _name_ stays text."),
                new Spec("StepThrough", "Step through (debug)", Kind.Combo, ["no", "yes", "asserts only"], Hint: "asserts only: the run goes at its own speed and waits (Next) only at the checks, showing ✓/✗ and the values next to the element. yes: the actions wait in a panel in the page and run one at a time (Next, Run to end, Skip, Stop); a failing action stops so you can fix its locator. Opens a window even when Window is left out, but not when Window is set to headless: headless wins and the step runs at its own speed. Set back to no before unattended runs"),
                new Spec("StepWaitSeconds", "Wait for an element while stepping (s)", Kind.Number, Hint: "Default 10, 0 = the Timeout of the step. While stepping through, an action waits this long for its element, so a wrong locator fails soon and you can Retry, Edit or Pick. The panel shows how long an action has been working"),
                new Spec("Diagnostics", "Diagnostic log", Kind.Combo, ["no", "on failure"], Hint: "on failure: a failed run saves a snapshot in the Logs folder next to the workbook: every page and frame (address, text, HTML), the browser console, failed requests and screenshots. Step through always takes one when an action fails and has a Snapshot button. Password values are left out"),
                new Spec("Screenshot", "Screenshot", Kind.Combo, ["onfailure", "always", "never"]),
                new Spec("Trace", "Trace", Kind.Combo, ["no", "on failure", "always"], Hint: "A Playwright trace: every action with the page before and after it, the network, the console and the timing, in a .zip in the Traces folder. A failed step gets an Open trace button in the overview, which replays it in the trace viewer. Not taken while stepping through"),
                new Spec("PageErrors", "Errors in the page", Kind.Combo, ["report", "fail", "ignore"], Hint: "JavaScript errors, errors in the browser console, answers with status 400 or more, and requests that got no answer, while the step runs. report: listed in a row that passes. fail: the step fails. ignore: not looked at"),
                new Spec("IgnorePageErrors", "Page errors that do not count", Kind.Multi, Hint: "One per line: a part of the text (analytics.example.com) or /a pattern/. A missing favicon never counts", Visible: c => !Is(c, "PageErrors", "ignore")),
                new Spec("Heal", "When another saved way found the element", Kind.Combo, ["suggest", "update", "no"], Hint: "The chosen locator found nothing and another way saved with the recording worked. suggest: the script with that way is written next to the template (name.healed.cs) and the overview offers Update the script. update: the template is changed at once (the old one goes to .backup). no: nothing is written"));
        return panel;
    }

    /// <summary>Pauses and sending again: the WebFlow keys, used by Requests only and by the load users of a hybrid load.</summary>
    private Control TimingPanel(bool hybrid)
    {
        var panel = TabPanel();
        if (hybrid) panel.Children.Add(Note("For the load users (the rows that send the requests). The browser user runs at the speed of its script."));
        panel.Children.Add(Section("Pauses", () => string.Join(" · ", new[] { Is(_config, "Think", "yes") ? "recorded pauses (up to " + Val("MaxThinkMs", "3000") + " ms)" : "no recorded pauses", Val("WaitBetweenMs", "") is { Length: > 0 } w ? "wait " + w + (Val("WaitBetweenMaxMs", "") is { Length: > 0 } m ? "–" + m : "") + " ms" : "" }.Where(x => x.Length > 0)), true,
                new Spec("Think", "Keep the recorded pauses", Kind.Combo, ["no", "yes"], Hint: "yes: the pauses between the recorded requests are kept, up to the limit below (a more realistic load)."),
                new Spec("MaxThinkMs", "Longest pause (ms)", Kind.Number, Hint: "Default 3000.", Visible: c => string.Equals(c["Think"]?.ToString(), "yes", StringComparison.OrdinalIgnoreCase)),
                new Spec("WaitBetweenMs", "Wait between requests (ms)", Kind.Number, Hint: "0 = none. A pause before every request except the first. When it is set it is used instead of the recorded pauses."),
                new Spec("WaitBetweenMaxMs", "… up to (ms)", Kind.Number, Hint: "Larger than the wait above: the pause is a random time between the two, so that many users do not send in step.", Visible: c => !string.IsNullOrWhiteSpace(c["WaitBetweenMs"]?.ToString()))));
        panel.Children.Add(Section("Sending a failed request again", () => Val("RetryCount", "0") is "0" ? "never" : $"{Val("RetryCount", "0")} times, {Val("RetryWaitMs", "1000")} ms apart, on {Val("RetryOn", "errors")}", false,
                new Spec("RetryCount", "Send a failed request again (times)", Kind.Number, Hint: "0 = never. A request that failed is sent again this many times before the step fails. Careful with requests that change something on the server (POST, PUT, DELETE): a request that reached the server but got a 5xx answer may have been done."),
                new Spec("RetryWaitMs", "Wait before sending again (ms)", Kind.Number, Hint: "Default 1000.", Visible: c => !string.IsNullOrWhiteSpace(c["RetryCount"]?.ToString())),
                new Spec("RetryOn", "Send again when", Kind.Combo, ["errors", "any failure"], Hint: "errors: a connection error, a time-out, 408, 429 or a 5xx answer. any failure: also an answer that is not the expected one.", Visible: c => !string.IsNullOrWhiteSpace(c["RetryCount"]?.ToString()))));
        if (hybrid)
            panel.Children.Add(Section("Page resources and transaction limits", () => string.Join(" · ", new[] { Is(_config, "HybridPageResources", "yes") ? "fetches pictures, scripts, styles" : "pages only", Val("HybridSla", "").Length > 0 ? "limits set" : "no limits" }), false,
                new Spec("HybridPageResources", "Load users fetch pictures, scripts and styles", Kind.Combo, ["no", "yes"], Hint: "yes: the load users also fetch what each page names (six at a time, once per user), so the server gets the real load", Visible: c => Is(c, "HybridLoad", "yes")),
                new Spec("HybridSla", "Transaction limits", Kind.Multi, Hint: "One per line: Sign in < 2000 (ms, or 2 s), * 5000 for every other one. A transaction is what one action of the script sent (its name). Every load user gets a PASS/FAIL row; the report adds count, average and p95", Visible: c => Is(c, "HybridLoad", "yes"))));
        else
            panel.Children.Add(Section("Page resources and transaction limits", () => string.Join(" · ", new[] { Is(_config, "PageResources", "yes") ? "fetches pictures, scripts, styles" : "pages only", Val("Sla", "").Length > 0 ? "limits set" : "no limits" }), false,
                new Spec("PageResources", "Fetch the page's pictures, scripts and styles", Kind.Combo, ["no", "yes"], Hint: "yes: after each page, what it names (img, script, stylesheet) is fetched too, six at a time and each once per user, like a browser with its cache. The server gets the real load and the transaction times include it. A resource that fails is a FAIL row"),
                new Spec("Sla", "Transaction limits", Kind.Multi, Hint: "One per line: Sign in < 2000 (ms, or 2 s), * 5000 for every other transaction. A transaction is what one action of the recording sent (Click button “Sign in”); each gets its time (tx.Sign in.ms) and a PASS/FAIL row; the report adds count, average, p95 and how often it was over the limit")));
        return panel;
    }

    private Control RequestsOnlyPanel()
    {
        var panel = TabPanel();
        var template = _step.Value("templetsource").Trim();
        panel.Children.Add(RecordingCard(template.Length > 0 && TemplatesFolder() is { } t ? System.IO.Path.Combine(t, template) : null, hybrid: false, editable: true));
        AddAll(panel,
                new Spec("RequestTimeoutSeconds", "Each request within (s)", Kind.Number, Hint: "Default 60."),
                new Spec("StopOnError", "Stop at the first failure", Kind.Combo, ["yes", "no"], Hint: "yes: the flow ends at the first request that does not get the expected answer or does not give a value a later request needs."),
                new Spec("WindowsSignIn", "Windows sign-in", Kind.Combo, ["yes", "no"], Hint: "yes: the Windows account of the runner signs in when the site asks (Negotiate/NTLM). Needs Windows, signed in to the domain."),
                new Spec("FollowRedirects", "Follow redirects", Kind.Combo, ["no", "yes"], Hint: "no: the recording holds every redirect hop, so the hops are sent as recorded. yes: the client follows a redirect itself (use it for a flow written by hand)."),
                new Spec("UnderscoreVariables", "Names like _x_ in the template", Kind.Combo, ["auto", "replace", "ignore"], Hint: "auto: a Browser, Desktop or Script step replaces _name_ by the request column of that name and leaves every other _name_ as text; a WebFlow replaces none (a recording holds many names like __VIEWSTATE). replace: the names that are request columns are replaced (WebFlow too). ignore: nothing is replaced, every _name_ stays text."),
                new Spec("Inline", "Inline requests (older workbooks)", Kind.Multi, Hint: "Used when no template is set.", Visible: c => c.ContainsKey("Inline")),
                new Spec("AutoChecks", "Check the page like the recording", Kind.Combo, ["yes", "no"], Hint: "yes: a page must show the title it had in the recording, and must not end on a sign-in page that the recording did not. A sign-in or error page that comes back with 200 then fails"),
                new Spec("SignInRequests", "Requests that sign in", Kind.Text, Hint: "For example 1-3. When the session runs out (see below), these requests are sent again and then the request once more, so a long run goes on"),
                new Spec("SessionExpiredWhen", "The session has run out when", Kind.Text, Hint: "Statuses and words of the address, commas between. Default: 401, 440, login, signin", Visible: c => !string.IsNullOrWhiteSpace(c["SignInRequests"]?.ToString())));
        return panel;
    }

    private Control RecordRequestsPanel()
    {
        var panel = TabPanel();
        AddAll(panel, new Spec("SaveAsWebFlow", "Save what the browser sends as a WebFlow", Kind.Text, Hint: "A file name such as checkout-load.json: everything the browser sends while the step runs is written to Templates as WebFlow requests (pictures, analytics and other noise left out, values that travel from answer to request already connected). Choose that file as the template of a WebFlow step for a load test of the same flow"));
        var file = Val("SaveAsWebFlow", "");
        panel.Children.Add(RecordingCard(file.Length > 0 && TemplatesFolder() is { } t ? System.IO.Path.Combine(t, file) : null, hybrid: false, editable: false));
        return panel;
    }

    private Control HybridRequestsPanel()
    {
        var panel = TabPanel();
        panel.Children.Add(RecordingCard(HybridFile(), hybrid: true, editable: true));
        var formulas = new Spec("HybridFormulas", "Formulas for values the page makes", Kind.Multi, Hint: "One per line, field = formula, for values the page's script computes: ts = {{$now:yyyyMMddHHmmss}}, nr = {{$random:1000-9999}}, check = {{= Md5(parentId) }}. Every load user works out its own", Visible: c => Is(c, "HybridLoad", "yes"));
        var leaveOut = new Spec("HybridLeaveOut", "Leave out these requests", Kind.Multi, Hint: "One path per line, * for any text: /asp/emptypage.asp, *.css, /asp/keepalive*. The load users do not send them (GET only: a save or upload is never left out, nor a request a value is taken from)", Visible: c => Is(c, "HybridLoad", "yes"));
        panel.Children.Add(Section("Load users", () => string.Join(" · ", new[] { $"{Val("HybridBrowserUsers", "1")} browser user(s)", Is(_config, "HybridKeep", "yes") ? "recording kept" : "start with " + Val("HybridStart", "last run"), Val("HybridFormulas", "").Length > 0 ? "formulas" : "", Val("HybridLeaveOut", "").Length > 0 ? "some left out" : "" }.Where(x => x.Length > 0)), true,
                new Spec("HybridBrowserUsers", "Browser users", Kind.Number, Hint: "Default 1. How many rows run a real browser: 1 is only the first row. 5: the first row plus 4 lite browsers that run the page scripts like a person (fresh values the script makes); the other rows send the requests", Visible: c => Is(c, "HybridLoad", "yes")),
                new Spec("HybridStart", "Start load users with", Kind.Combo, ["last run", "new recording"], Hint: "last run (default): when the script has not changed, the load users start at once with the requests of the last run, and this run's recording is used next time. new recording: they wait until row 1 has recorded this run (use it when the site or this program changed)", Visible: c => !Is(c, "HybridKeep", "yes")),
                new Spec("HybridKeep", "Keep this recording", Kind.Combo, ["no", "yes"], Hint: "yes: the browser user does not record again; the load users always use the saved requests as they are (with my changes, formulas and left-out requests). Record again or no makes a new one"),
                formulas, leaveOut));
        if (SuggestionsPanel(formulas, leaveOut) is { } suggestions) panel.Children.Add(suggestions);
        return panel;
    }

    /// <summary>The Templates folder of the workbook.</summary>
    internal string? TemplatesFolder() => _step.Editor is { } editor ? System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(editor.WorkbookPath)) ?? ".", "Templates") : null;

    /// <summary>
    /// The recorded requests of this step: when and how many, my changes, View requests… (a list with a filter, and edits kept as my changes) and,
    /// for a hybrid load, Record again (the saved file is deleted, so the next run records a new one).
    /// </summary>
    private Control RecordingCard(string? file, bool hybrid, bool editable)
    {
        var exists = file is not null && System.IO.File.Exists(file);
        var changes = LoadTestingTool.Execution.WebFlow.WebFlowChanges.Parse(Val("RequestChanges", ""));
        string info;
        if (!exists) info = hybrid ? "Not recorded yet: the first run records it (row 1)." : file is null ? "No requests file chosen yet." : "The file is not there yet: it is written when the step runs.";
        else
        {
            var count = 0;
            try { count = LoadTestingTool.Execution.WebFlow.WebFlowDefinition.Parse(System.IO.File.ReadAllText(file!)).Requests.Count; }
            catch (Exception ex) when (ex is System.IO.IOException or JsonException) { }
            info = $"Recorded {System.IO.File.GetLastWriteTime(file!):d MMM HH:mm} · {count} requests" + (changes.Count > 0 ? $" · {changes.Count} my change(s)" : string.Empty);
        }
        var view = new Button { Content = "View requests…", Tag = "web-view-requests", IsEnabled = exists };
        ToolTip.SetTip(view, editable ? "The recorded requests with a filter; turn a request off, change its address, body or a value it takes. Your changes are kept in the step and put on every new recording." : "The recorded requests with a filter (to change them, use the file in a Requests only step).");
        view.Click += (_, _) =>
        {
            var owner = TopLevel.GetTopLevel(this) as Window;
            var window = new RequestViewerWindow(file!, _step.CurrentName, TemplatesFolder() is { } t ? System.IO.Path.GetDirectoryName(t) ?? "." : ".", Val("RequestChanges", ""), editable ? json =>
            {
                Commit(new Spec("RequestChanges", "My changes", Kind.Text), json, new TextBlock());
                Dispatcher.UIThread.Post(Rebuild);
            } : null);
            if (owner is not null) window.Show(owner); else window.Show();
        };
        var buttons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children = { view } };
        if (hybrid)
        {
            var again = new Button { Content = "Record again", Tag = "web-record-again", IsEnabled = exists };
            ToolTip.SetTip(again, "Deletes the saved requests, so the next run records new ones (row 1 first, the load users wait for it). Your changes stay.");
            again.Click += (_, _) =>
            {
                try { System.IO.File.Delete(file!); } catch (System.IO.IOException) { }
                if (Is(_config, "HybridKeep", "yes")) Commit(new Spec("HybridKeep", "Keep", Kind.Combo), "no", new TextBlock());
                Dispatcher.UIThread.Post(Rebuild);
            };
            buttons.Children.Add(again);
        }
        var panel = new StackPanel { Spacing = 6, Children =
        {
            new TextBlock { Text = "Recorded requests", FontWeight = FontWeight.SemiBold, FontSize = 13 },
            new TextBlock { Text = info, FontSize = 12, Foreground = Muted, TextWrapping = TextWrapping.Wrap, Tag = "web-recording-info" },
            buttons,
        } };
        return new Border { Classes = { "card" }, Padding = new Thickness(12), Child = panel, Tag = "web-recording-card" };
    }
    /// <summary>The .hybrid.json of this step (next to its script, or Templates/&lt;step&gt;.hybrid.json), as the run saves it.</summary>
    internal string? HybridFile()
    {
        if (_step.Editor is not { } editor) return null;
        var templates = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(editor.WorkbookPath)) ?? ".", "Templates");
        var script = _step.Value("templetsource").Trim();
        return script.Length > 0
            ? System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.Combine(templates, script)) ?? templates, System.IO.Path.GetFileNameWithoutExtension(script) + ".hybrid.json")
            : System.IO.Path.Combine(templates, string.Concat(_step.CurrentName.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_')) + ".hybrid.json");
    }

    /// <summary>"Suggestions from the last recording": values the load users would send as the browser sent them, each with a Use button that adds its formula.</summary>
    private Control? SuggestionsPanel(Spec formulasSpec, Spec? leaveOutSpec)
    {
        var file = HybridFile();
        if (file is null || !System.IO.File.Exists(file)) return null;
        List<LoadTestingTool.Execution.WebFlow.HybridSuggestion> suggestions;
        List<LoadTestingTool.Execution.WebFlow.HybridNoise> noise;
        LoadTestingTool.Execution.WebFlow.WebFlowDefinition saved;
        try { saved = LoadTestingTool.Execution.WebFlow.WebFlowDefinition.Parse(System.IO.File.ReadAllText(file)); suggestions = saved.Suggestions; noise = saved.Noise; }
        catch (Exception ex) when (ex is System.IO.IOException or System.Text.Json.JsonException) { return null; }
        var root = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(_step.Editor!.WorkbookPath)) ?? ".";
        var learn = LoadTestingTool.Execution.LocalAi.LocalAiSettings.Current.LearnNoise;
        if (learn) noise = LoadTestingTool.Execution.LocalAi.NoiseLearning.Apply(saved, noise, LoadTestingTool.Execution.LocalAi.NoiseLearning.Load(root),
            Val("HybridLeaveOut", string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var formulas = Val("HybridFormulas", string.Empty);
        var have = formulas.Split('\n').Select(l => l.Split('=')[0].Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var open = suggestions.Where(x => !have.Contains(x.Field)).ToList();
        var leftOut = Val("HybridLeaveOut", string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var noisy = leaveOutSpec is null ? [] : noise.Where(n => !leftOut.Any(p => LoadTestingTool.Execution.HybridNoiseFinder.Matches(p, n.Path))).ToList();
        if (open.Count + noisy.Count == 0) return null;
        var panel = new StackPanel { Spacing = 6, Tag = "hybrid-suggestions", Margin = new Thickness(0, 6, 0, 0) };
        panel.Children.Add(new TextBlock { Text = $"Suggestions from the last recording ({open.Count + noisy.Count})", FontWeight = FontWeight.SemiBold, FontSize = 13 });
        void LeaveOut(IEnumerable<string> paths)
        {
            var chosen = paths.ToList();
            LoadTestingTool.Execution.LocalAi.NoiseLearning.Remember(root, noisy.Where(n => chosen.Contains(n.Path, StringComparer.OrdinalIgnoreCase)), used: true);
            paths = chosen;
            var now = Val("HybridLeaveOut", string.Empty).TrimEnd();
            Commit(leaveOutSpec!, (now.Length > 0 ? now + "\n" : string.Empty) + string.Join("\n", paths), new TextBlock());
            Dispatcher.UIThread.Post(Rebuild);
        }
        if (noisy.Count > 0)
        {
            var all = new Button { Content = "Use all", Tag = "hybrid-noise-use-all", VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(all, "Adds every path below to Leave out these requests.");
            all.Click += (_, _) => LeaveOut(noisy.Select(n => n.Path));
            var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            head.Children.Add(new TextBlock { Text = $"{noisy.Sum(n => n.Count)} request(s) look like noise for the load users", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(all, 1); head.Children.Add(all);
            panel.Children.Add(head);
            foreach (var n in noisy.Take(12))
            {
                var use = new Button { Content = "Use", Tag = "hybrid-noise-use-" + n.Path, VerticalAlignment = VerticalAlignment.Center };
                ToolTip.SetTip(use, $"Adds {n.Path} to Leave out these requests.");
                use.Click += (_, _) => LeaveOut([n.Path]);
                var keepIt = new Button { Content = "Keep", Tag = "hybrid-noise-keep-" + n.Path, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
                ToolTip.SetTip(keepIt, "Not noise: the load users keep sending it. The tool remembers this for the suite and stops suggesting it.");
                keepIt.Click += (_, _) => { LoadTestingTool.Execution.LocalAi.NoiseLearning.Remember(root, [n], used: false); Dispatcher.UIThread.Post(Rebuild); };
                var buttons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { use, keepIt } };
                var text = new StackPanel { Spacing = 1, Children =
                {
                    new TextBlock { Text = $"{n.Path}  ×{n.Count}", FontFamily = new FontFamily("Consolas"), FontSize = 12 },
                    new TextBlock { Text = n.Why, FontSize = 11, Foreground = Muted, TextWrapping = TextWrapping.Wrap },
                } };
                var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                line.Children.Add(text); Grid.SetColumn(buttons, 1); line.Children.Add(buttons);
                panel.Children.Add(line);
            }
        }
        foreach (var suggestion in open)
        {
            var use = new Button { Content = "Use", Tag = "hybrid-suggestion-use-" + suggestion.Field, VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(use, $"Adds \"{suggestion.Field} = {suggestion.Formula}\" to the formulas.");
            use.Click += (_, _) =>
            {
                var now = Val("HybridFormulas", string.Empty).TrimEnd();
                Commit(formulasSpec, (now.Length > 0 ? now + "\n" : string.Empty) + $"{suggestion.Field} = {suggestion.Formula}", new TextBlock());
                Dispatcher.UIThread.Post(Rebuild);
            };
            var text = new StackPanel { Spacing = 1, Children =
            {
                new TextBlock { Text = $"{suggestion.Field} = {suggestion.Formula}", FontFamily = new FontFamily("Consolas"), FontSize = 12 },
                new TextBlock { Text = $"was {suggestion.Value}: {suggestion.Why}", FontSize = 11, Foreground = Muted, TextWrapping = TextWrapping.Wrap },
            } };
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            line.Children.Add(text); Grid.SetColumn(use, 1); line.Children.Add(use);
            panel.Children.Add(line);
        }
        return new Border { Classes = { "card" }, Padding = new Thickness(12), Child = panel };
    }

    private void SetRunMode(string mode)
    {
        var none = new TextBlock();
        if (mode == "Normal") mode = "Real browser";
        if (mode == "Record WebFlow") mode = "Record requests";
        Commit(new Spec("HybridLoad", "Hybrid load", Kind.Combo), mode == "Hybrid load" ? "yes" : "no", none);
        Commit(new Spec("LiteBrowser", "Lite browser", Kind.Combo), mode == "Lite browser" ? "yes" : "no", none);
        Commit(new Spec("OneUserOnly", "One user only", Kind.Combo), mode == "One user only" ? "yes" : "no", none);
        if (mode != "Record requests" && Val("SaveAsWebFlow", "").Length > 0) Commit(new Spec("SaveAsWebFlow", "Save as WebFlow", Kind.Text), string.Empty, none);
        if (mode == "Record requests" && Val("SaveAsWebFlow", "").Length == 0) Commit(new Spec("SaveAsWebFlow", "Save as WebFlow", Kind.Text), _step.CurrentName + "-load.json", none);
        Dispatcher.UIThread.Post(Rebuild);
    }

    /// <summary>The value a setting has when it is not written: a yes/no is no, a listed default, else nothing.</summary>
    private static string DefaultOf(Spec spec) => ComboDefaults.TryGetValue(spec.Key, out var d) ? d : IsYesNo(spec) ? "no" : string.Empty;
    private static bool IsYesNo(Spec spec) => spec.Kind == Kind.Combo && spec.Options is { Length: 2 } o && o.Contains("no") && o.Contains("yes");
    private bool Changed(Spec spec) => _config[spec.Key] is { } v && v.ToString() is { Length: > 0 } text && !string.Equals(text, DefaultOf(spec), StringComparison.OrdinalIgnoreCase);
    private static Control ChangedDot() { var dot = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Background = Palette.Brush("#F5C26B"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) }; ToolTip.SetTip(dot, "Changed from the default"); return dot; }

    /// <summary>The short text inside an empty single-line box: "default 10" when the hint says so, a short hint as it is; a long hint stays behind the ⓘ.</summary>
    private static string? ShortHint(Spec spec)
    {
        if (spec.Hint is not { Length: > 0 } hint) return null;
        if (spec.Kind is Kind.Multi or Kind.Json) return hint;
        var m = System.Text.RegularExpressions.Regex.Match(hint, @"^Default (\S+?)[,.;]?(\s|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (m.Success) return "default " + m.Groups[1].Value;
        var lead = System.Text.RegularExpressions.Regex.Match(hint, @"^(\d+ = [^.;,]+)");
        if (lead.Success && lead.Value.Length <= 40) return lead.Value;
        return hint.Length <= 48 ? hint : null;
    }

    private static bool Is(JsonObject c, string key, string value) => string.Equals(c[key]?.ToString(), value, StringComparison.OrdinalIgnoreCase);
    private static bool IsProcedure(JsonObject c) => Is(c, "CommandType", "StoredProcedure");
    private static bool Writes(JsonObject c) => (c["Action"]?.ToString() ?? "").StartsWith("Write", StringComparison.OrdinalIgnoreCase) || (c["Action"]?.ToString() ?? "").StartsWith("Append", StringComparison.OrdinalIgnoreCase);

    private void AddAll(params Spec[] specs) => AddAll(_body, specs);

    private void AddAll(Panel target, params Spec[] specs)
    {
        foreach (var spec in specs)
            if (spec.Visible is null || spec.Visible(_config)) target.Children.Add(Field(spec));
    }

    // ---- generic fields ------------------------------------------------------------------------

    private Control Field(Spec spec)
    {
        var current = _config[spec.Key];
        var text = current is null ? string.Empty : spec.Kind == Kind.Json ? current.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) : current.ToString();
        var error = new TextBlock { FontSize = 11, Foreground = Palette.Brush("#FF7A7A"), TextWrapping = TextWrapping.Wrap, IsVisible = false };
        Control input;
        if (IsYesNo(spec))
        {
            // yes/no: a switch on the label's line
            var on = string.Equals(text.Length == 0 ? DefaultOf(spec) : text, "yes", StringComparison.OrdinalIgnoreCase);
            var toggle = new ToggleSwitch { IsChecked = on, Tag = "switch-" + spec.Key, VerticalAlignment = VerticalAlignment.Center, MinWidth = 0 };
            toggle.IsCheckedChanged += (_, _) => Commit(spec, toggle.IsChecked == true ? "yes" : "no", error);
            var switchLabel = new TextBlock { Text = spec.Label, FontSize = 12, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            var switchHelp = (spec.Hint is { Length: > 0 } h ? h + " " : string.Empty) + $"The \"{spec.Key}\" key of the step config.";
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var labelled = new StackPanel { Orientation = Orientation.Horizontal, Children = { StepFieldHelp.Labelled(switchLabel, switchHelp, SettingTarget(Type, spec.Key)) } };
            if (Changed(spec)) labelled.Children.Add(ChangedDot());
            line.Children.Add(labelled); Grid.SetColumn(toggle, 1); line.Children.Add(toggle);
            return new StackPanel { Spacing = 2, Children = { line, error } };
        }
        switch (spec.Kind)
        {
            case Kind.Combo:
                var options = spec.Options!.ToList();
                if (text.Length > 0 && !options.Contains(text, StringComparer.OrdinalIgnoreCase)) options.Add(text);
                var combo = new ComboBox { ItemsSource = options, HorizontalAlignment = HorizontalAlignment.Stretch, SelectedItem = options.FirstOrDefault(o => string.Equals(o, text.Length == 0 && ComboDefaults.TryGetValue(spec.Key, out var shown) ? (options.Contains(shown, StringComparer.OrdinalIgnoreCase) ? shown : options.FirstOrDefault()) : text, StringComparison.OrdinalIgnoreCase)) };
                combo.SelectionChanged += (_, _) =>
                {
                    if (combo.SelectedItem is not string chosen) return;
                    Commit(spec, chosen, error);
                    if (spec.Key is "CommandType" or "Action") Dispatcher.UIThread.Post(Rebuild);
                };
                input = combo;
                break;
            case Kind.Suggest:
                var suggest = new AutoCompleteBox { Text = text, ItemsSource = spec.Options, MinimumPrefixLength = 0, FilterMode = AutoCompleteFilterMode.Contains, HorizontalAlignment = HorizontalAlignment.Stretch, Watermark = "choose a saved login or type a name" };
                suggest.LostFocus += (_, _) => Commit(spec, suggest.Text ?? string.Empty, error);
                suggest.DropDownClosed += (_, _) => Commit(spec, suggest.Text ?? string.Empty, error);
                suggest.GotFocus += (_, _) => Dispatcher.UIThread.Post(() => { if (string.IsNullOrEmpty(suggest.Text)) suggest.IsDropDownOpen = true; });
                input = suggest;
                break;
            case Kind.Pairs:
                input = PairsField(spec, error);
                break;
            default:
                var box = new TextBox
                {
                    Text = text, HorizontalAlignment = HorizontalAlignment.Stretch, Watermark = ShortHint(spec),
                    AcceptsReturn = spec.Kind is Kind.Multi or Kind.Json, TextWrapping = spec.Kind is Kind.Multi or Kind.Json ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    MinHeight = spec.Kind is Kind.Multi or Kind.Json ? 70 : 0, FontFamily = spec.Kind is Kind.Multi or Kind.Json ? new FontFamily("Consolas,Menlo,monospace") : FontFamily.Default,
                };
                box.LostFocus += (_, _) => Commit(spec, box.Text ?? string.Empty, error);
                if (spec.Kind is not (Kind.Multi or Kind.Json))
                    box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(spec, box.Text ?? string.Empty, error); e.Handled = true; } };
                if (spec.Kind == Kind.Path)
                {
                    var browse = new Button { Content = "Browse…", Margin = new Thickness(6, 0, 0, 0) };
                    browse.Click += async (_, _) => { if (await PickFileAsync(spec.Folder, spec.Key == "Path") is { } picked) { box.Text = picked; Commit(spec, picked, error); } };
                    var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                    row.Children.Add(box); Grid.SetColumn(browse, 1); row.Children.Add(browse);
                    input = row;
                }
                else if (spec.CSharp)
                {
                    // a script: C# suggestions (members after a dot, names, keywords, signatures) and the compiler's first error while typing paused
                    var assist = new ScriptAssist(box, LoadTestingTool.Editing.ScriptKind.Template, () => _step.Editor?.MenuSources().RequestHeaders ?? [], "step-script-suggestions");
                    assist.Idle += async () =>
                    {
                        var code = box.Text ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(code)) { error.IsVisible = false; return; }
                        var found = await Task.Run(() => LoadTestingTool.Editing.ScriptTemplates.Validate(code, Type.Trim().Equals("browser", StringComparison.OrdinalIgnoreCase), Type.Trim().Equals("desktop", StringComparison.OrdinalIgnoreCase)));
                        if (!string.Equals(code, box.Text ?? string.Empty, StringComparison.Ordinal)) return;
                        var first = found.FirstOrDefault(d => d.IsError);
                        error.Text = first is null ? string.Empty : $"line {first.Line}, column {first.Column}: {first.Message}";
                        error.IsVisible = first is not null;
                    };
                    var addVariable = new Button { Content = "Add variable…", HorizontalAlignment = HorizontalAlignment.Left, Tag = "script-add-variable" };
                    ToolTip.SetTip(addVariable, "Adds a line like  var orderId = \"_orderId_\";  at the top of the script, filled from a request column or a value of an earlier step");
                    addVariable.Click += async (_, _) =>
                    {
                        if (_step.Editor is not { } editor || TopLevel.GetTopLevel(this) is not Window owner) return;
                        var sources = editor.MenuSources();
                        var chosen = await new ScriptVariableWindow(sources.RequestHeaders, editor.ReferenceTargets(_step.CurrentName), box.Text ?? string.Empty).ShowDialog<(string Name, string Placeholder)?>(owner);
                        if (chosen is not { } pick) return;
                        box.Text = LoadTestingTool.Editing.ScriptVariableLines.AddToTop(box.Text, pick.Name, pick.Placeholder);
                        Commit(spec, box.Text, error);
                    };
                    input = new StackPanel { Spacing = 4, Children = { addVariable, box, assist.Signature, assist.Suggestions } };
                }
                else input = WithTools(spec, box, error);
                break;
        }
        var stack = new StackPanel { Spacing = 4 };
        var label = new TextBlock { Text = spec.Label, FontSize = 12, Foreground = Muted, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        var help = (spec.Hint is { Length: > 0 } hint ? hint + " " : string.Empty) + $"The \"{spec.Key}\" key of the step config.";
        var labelLine = new StackPanel { Orientation = Orientation.Horizontal, Children = { StepFieldHelp.Labelled(label, help, SettingTarget(Type, spec.Key)) } };
        if (Changed(spec)) labelLine.Children.Add(ChangedDot());
        stack.Children.Add(labelLine);
        stack.Children.Add(input);
        stack.Children.Add(error);
        return stack;
    }

    /// <summary>The value picker (and for the ActionManual message the request column) next to a text field that may hold a reference.</summary>
    private Control WithTools(Spec spec, TextBox box, TextBlock error)
    {
        var pickable = spec.Key is "Message" or "Content" or "SoapAction" or "Username" or "Password" or "OperationName" or "Procedure" or "Path";
        var sheets = spec.Key == "Sheet";
        if (!pickable && !sheets && !(spec.Key == "Message")) return box;
        var tools = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal };
        if (pickable && _step.Editor is { } source)
        {
            var pick = new Button { Content = "ƒx", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 2), Tag = "type-insert-value" };
            ToolTip.SetTip(pick, "Insert a value from a step: a status code, response field or header of another step, a data column or a generated value");
            pick.Click += async (_, _) =>
            {
                if (TopLevel.GetTopLevel(this) is not Window owner) return;
                var chosen = await new ResponseValuePicker(source, _step.CurrentName).ShowDialog<string?>(owner);
                if (chosen is null) return;
                var text = box.Text ?? string.Empty;
                var start = Math.Clamp(Math.Min(box.SelectionStart, box.SelectionEnd), 0, text.Length);
                var end = Math.Clamp(Math.Max(box.SelectionStart, box.SelectionEnd), start, text.Length);
                box.Text = text[..start] + chosen + text[end..];
                box.CaretIndex = start + chosen.Length;
                Commit(spec, box.Text, error);
            };
            tools.Children.Add(pick);
        }
        if (spec.Key == "Message" && Type == "actionmanual")
        {
            var column = new Button { Content = "Column", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 2), Tag = "message-column" };
            ToolTip.SetTip(column, $"Take the message from the data row: adds the request column {_step.CurrentName}.message and puts _message_ here, so each row can ask something different");
            column.Click += (_, _) =>
            {
                _step.Editor?.AddControlColumn(_step.CurrentName, "message");
                box.Text = "_message_";
                Commit(spec, "_message_", error);
            };
            tools.Children.Add(column);
        }
        if (sheets && _step.Editor is { } sheetSource)
        {
            var list = new Button { Content = "▾", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 2), Tag = "sheet-list" };
            ToolTip.SetTip(list, "Choose one of the sheets of the file named above");
            var menu = new MenuFlyout();
            list.Click += (_, _) =>
            {
                menu.Items.Clear();
                var path = _config["Path"]?.ToString() ?? string.Empty;
                try
                {
                    var root = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(sheetSource.WorkbookPath)) ?? ".";
                    var info = path.Length == 0 || path.Contains('_') && path.StartsWith('_') ? null : LoadTestingTool.Execution.RowSources.Inspect(root, path, new LoadTestingTool.Execution.RowSourceOptions());
                    if (info is null || info.Sheets.Count == 0) { menu.Items.Add(new MenuItem { Header = "No sheets found: name an Excel file first", IsEnabled = false }); return; }
                    foreach (var sheet in info.Sheets)
                    {
                        var item = new MenuItem { Header = sheet };
                        item.Click += (_, _) => { box.Text = sheet; Commit(spec, sheet, error); };
                        menu.Items.Add(item);
                    }
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException) { menu.Items.Add(new MenuItem { Header = ex.Message, IsEnabled = false }); }
            };
            list.Flyout = menu;
            tools.Children.Add(list);
        }
        if (tools.Children.Count == 0) return box;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(box);
        Grid.SetColumn(tools, 1);
        grid.Children.Add(tools);
        return grid;
    }

    /// <summary>A JSON object of name → value as rows (name, value with a value picker, ✕) and ＋ Add; "Text" of the Step config shows the JSON.</summary>
    private Control PairsField(Spec spec, TextBlock error)
    {
        var rows = new StackPanel { Spacing = 4, Tag = "pairs-" + spec.Key };
        var list = new List<(TextBox Name, TextBox Value)>();
        var current = _config[spec.Key] as JsonObject;
        void Save()
        {
            var json = new JsonObject();
            foreach (var (name, value) in list)
            {
                var key = (name.Text ?? string.Empty).Trim();
                if (key.Length == 0) continue;
                var text = value.Text ?? string.Empty;
                JsonNode? node = text;
                var trimmed = text.Trim();
                if (trimmed.StartsWith('{') || trimmed.StartsWith('[') || trimmed is "true" or "false" or "null" || (long.TryParse(trimmed, out _) && !(trimmed.Length > 1 && trimmed[0] == '0')))
                { try { node = JsonNode.Parse(trimmed); } catch (JsonException) { node = text; } }
                json[key] = node;
            }
            Commit(spec, json.Count == 0 ? string.Empty : json.ToJsonString(), error);
        }
        void AddRow(string name, string value)
        {
            var nameBox = new TextBox { Text = name, Watermark = "Name", Tag = "pair-name", HorizontalAlignment = HorizontalAlignment.Stretch };
            var valueBox = new TextBox { Text = value, Watermark = "Value", Tag = "pair-value", HorizontalAlignment = HorizontalAlignment.Stretch };
            list.Add((nameBox, valueBox));
            nameBox.LostFocus += (_, _) => Save();
            valueBox.LostFocus += (_, _) => Save();
            var remove = new Button { Content = "✕", Margin = new Thickness(6, 0, 0, 0), Tag = "pair-remove" };
            var tools = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal };
            if (_step.Editor is { } source)
            {
                var pick = new Button { Content = "ƒx", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 2), Tag = "pair-insert-value" };
                ToolTip.SetTip(pick, "Insert a value from a step, a data column or a generated value");
                pick.Click += async (_, _) =>
                {
                    if (TopLevel.GetTopLevel(this) is not Window owner) return;
                    var chosen = await new ResponseValuePicker(source, _step.CurrentName).ShowDialog<string?>(owner);
                    if (chosen is null) return;
                    var text = valueBox.Text ?? string.Empty;
                    var start = Math.Clamp(Math.Min(valueBox.SelectionStart, valueBox.SelectionEnd), 0, text.Length);
                    var end = Math.Clamp(Math.Max(valueBox.SelectionStart, valueBox.SelectionEnd), start, text.Length);
                    valueBox.Text = text[..start] + chosen + text[end..];
                    Save();
                };
                tools.Children.Add(pick);
            }
            tools.Children.Add(remove);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*,Auto") };
            Grid.SetColumn(valueBox, 1); Grid.SetColumn(tools, 2);
            row.Children.Add(nameBox); row.Children.Add(valueBox); row.Children.Add(tools);
            remove.Click += (_, _) => { list.Remove((nameBox, valueBox)); rows.Children.Remove(row); Save(); };
            rows.Children.Add(row);
        }
        foreach (var pair in current ?? []) AddRow(pair.Key, pair.Value is null ? "null" : pair.Value is JsonValue v && v.TryGetValue<string>(out var str) ? str : pair.Value.ToJsonString());
        var add = new Button { Content = "＋ Add", HorizontalAlignment = HorizontalAlignment.Left, Tag = "pair-add-" + spec.Key };
        add.Click += (_, _) => AddRow(string.Empty, string.Empty);
        return new StackPanel { Spacing = 4, Children = { rows, add } };
    }

    private void Commit(Spec spec, string text, TextBlock error)
    {
        error.IsVisible = false;
        if (text.Trim().Length == 0) _config.Remove(spec.Key);
        else if (spec.Kind is Kind.Json or Kind.Pairs)
        {
            try { _config[spec.Key] = JsonNode.Parse(text) is JsonObject parsed ? parsed : throw new JsonException("must be a JSON object, for example {\"name\": \"value\"}"); }
            catch (JsonException ex) { error.Text = $"Not saved: {ex.Message}"; error.IsVisible = true; return; }
        }
        else if (spec.Kind == Kind.Number)
        {
            if (!long.TryParse(text.Trim(), out var number)) { error.Text = "Not saved: enter a whole number."; error.IsVisible = true; return; }
            _config[spec.Key] = number;
        }
        else _config[spec.Key] = text;
        Save();
    }

    /// <summary>"Fixed path" or "The data row": the second sets the file to <c>_file_</c> and gives the step a request column <c>Step.file</c>, one file per data row.</summary>
    private Control FileSourceField()
    {
        bool FromRow() => string.Equals(_config["Path"]?.ToString()?.Trim(), "_file_", StringComparison.OrdinalIgnoreCase);
        var combo = new ComboBox { ItemsSource = new[] { "Fixed path", "The data row" }, SelectedIndex = FromRow() ? 1 : 0, HorizontalAlignment = HorizontalAlignment.Stretch, Tag = "file-source" };
        combo.SelectionChanged += (_, _) =>
        {
            var wantRow = combo.SelectedIndex == 1;
            if (wantRow == FromRow()) return;
            if (wantRow) { _config["Path"] = "_file_"; _step.Editor?.AddFileColumn(_step.CurrentName); }
            else { _config.Remove("Path"); _step.Editor?.RemoveFileColumnIfEmpty(_step.CurrentName); }
            Save();
            Rebuild();
        };
        var note = Note("Fixed path: one file for every row. The data row: each row of the request sheet names its own file in the column " + _step.CurrentName + ".file (a bare name is read from the suite's Files folder).");
        return new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "File comes from", FontSize = 12, Foreground = Muted }, combo, note } };
    }

    /// <summary>The SQL password: never shown, saved encrypted for this computer and user (<c>enc:v1:…</c>) and decrypted in memory when the step runs.</summary>
    private Control PasswordField(string title = "SQL password", string help = "The password for the {password} marker of the connection string.")
    {
        var saved = _config["Password"]?.ToString() ?? string.Empty;
        var status = new TextBlock { FontSize = 12, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Foreground = Muted, Tag = "password-status",
            Text = saved.Length == 0 ? "No password saved" : saved.Length > 2 && saved[0] == '_' && saved[^1] == '_' ? "Taken from the data column " + saved : LoadTestingTool.Execution.SecretProtector.IsProtected(saved) ? "•••••••• saved (encrypted for this computer and user)" : "A plain-text password is in the step: press Set password… to encrypt it" };
        var set = new Button { Content = saved.Length == 0 ? "Set password…" : "Change password…", Tag = "password-set", Margin = new Thickness(8, 0, 0, 0) };
        var clear = new Button { Content = "Remove", Tag = "password-clear", Margin = new Thickness(6, 0, 0, 0), IsVisible = saved.Length > 0 };
        ToolTip.SetTip(set, "Type the password once; it is encrypted before it is written to the workbook, and decrypted in memory only when the step runs");
        set.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            var typed = await PasswordPromptWindow.AskAsync(owner, title);
            if (typed is null) return;
            _config["Password"] = typed.Length == 0 ? null : new LoadTestingTool.Execution.SecretProtector().Protect(typed);
            if (typed.Length == 0) _config.Remove("Password");
            Save();
            Rebuild();
        };
        clear.Click += (_, _) => { _config.Remove("Password"); Save(); Rebuild(); };
        var label = new TextBlock { Text = "Password", FontSize = 12, Foreground = Muted };
        return new StackPanel { Spacing = 4, Children = { StepFieldHelp.Labelled(label, help + " Saved encrypted (enc:v1:…) with a key that stays on this computer for this user, so the workbook alone cannot reveal it. On another computer or user, set it again.", ManualTarget(Type)), new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Children = { status, set, clear } } } };
    }

    private Control ScriptTemplateButton(bool browser = false, bool desktop = false)
    {
        var button = new Button { Content = "Edit script…", HorizontalAlignment = HorizontalAlignment.Left, Tag = "script-edit-template" };
        ToolTip.SetTip(button, "Open this step's script template with C# suggestions, Validate and Add variable; a new template is created when the step has none");
        button.Click += async (_, _) =>
        {
            if (_step.Editor is not { } editor || TopLevel.GetTopLevel(this) is not Window owner) return;
            var root = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(editor.WorkbookPath)) ?? ".";
            var current = _step.Value("templetsource").Trim();
            var existing = current.EndsWith(".csx", StringComparison.OrdinalIgnoreCase) ? current[..^4] : null;
            var saved = await ScriptTemplateWindow.OpenAsync(owner, root, "Templates", existing, editor.MenuSources().RequestHeaders, browser, desktop);
            if (saved is not null) _step.Write("templetsource", saved.EndsWith(".csx", StringComparison.OrdinalIgnoreCase) ? saved : saved + ".csx");
        };
        return button;
    }

    private string[] DesktopRunOnChoices()
    {
        var names = new List<string> { "this pc" };
        try
        {
            if (_step.Editor is { } editor) names.AddRange(LoadTestingTool.Execution.Desktop.DesktopAgents.Load(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(editor.WorkbookPath)) ?? ".").Select(a => a.Name));
        }
        catch (Exception) { /* a broken agents.json is reported when the step runs */ }
        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private Control WebFlowRecordButton(bool existing)
    {
        var button = new Button { Content = existing ? "✎ Edit requests…" : "● Record…", Tag = existing ? "webflow-edit" : "webflow-record" };
        ToolTip.SetTip(button, existing ? "Open the recorded requests of this step: tick, edit, bind values to request columns, find values that travel between requests, and try one run." : "Open a browser, click through the site and get the requests it sends listed.");
        button.Click += async (_, _) =>
        {
            if (_step.Editor is not { } editor || TopLevel.GetTopLevel(this) is not Window owner) return;
            var root = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(editor.WorkbookPath)) ?? ".";
            var folder = System.IO.Path.Combine(root, "Templates");
            var current = _step.Value("templetsource").Trim();
            var currentPath = current.Length > 0 ? System.IO.Path.Combine(folder, current) : string.Empty;
            var old = currentPath.Length > 0 && System.IO.File.Exists(currentPath) ? System.IO.File.ReadAllText(currentPath) : null;
            var stepName = _step.CurrentName;
            var workbook = new WebFlowRecorderWorkbook
            {
                RequestColumns = () => editor.RequestColumnsOf(stepName),
                EnsureRequestColumn = (name, value) => editor.EnsureRequestColumn(stepName, name, value),
                Variables = () => editor.FirstRowVariables(stepName),
                Settings = () => _config.ToJsonString(),
            };
            var window = new WebFlowRecorderWindow(existing ? old : null, workbook, startRecording: !existing);
            var flow = await window.ShowDialog<string?>(owner);
            if (string.IsNullOrWhiteSpace(flow)) return;
            System.IO.Directory.CreateDirectory(folder);
            var name = old is not null && current.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? current : $"{(stepName is { Length: > 0 } n ? n : "webflow")}-flow.json";
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, name), flow);
            _step.Write("templetsource", name);
        };
        return button;
    }

    /// <summary>Turns a recording made with SAP GUI's own "Script Recording and Playback" (.vbs) into Desktop actions and opens them in the recorder, to check and use.</summary>
    private Control SapImportButton()
    {
        var import = new Button { Content = "Import SAP recording…", Tag = "desktop-sap-import" };
        ToolTip.SetTip(import, "SAP GUI → Customize Local Layout (Alt+F12) → Script Recording and Playback records your clicks as a .vbs file. This turns it into actions (sap=… selectors, SapTransaction, Fill, Click, SapKey) and opens them in the recorder.");
        import.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "SAP GUI recording", AllowMultiple = false, FileTypeFilter = [new FilePickerFileType("SAP GUI script") { Patterns = ["*.vbs", "*.txt"] }] });
            if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
            var actions = LoadTestingTool.Execution.Desktop.SapRecording.ToActions(await System.IO.File.ReadAllTextAsync(path));
            if (actions.Length == 0) { import.Content = "Import SAP recording… (nothing found in that file)"; return; }
            DesktopRecordFromScript = "await SapConnect();\n" + actions;
            if (this.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => Equals(b.Tag, "desktop-record")) is { } record) record.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        };
        return import;
    }

    /// <summary>Set by the SAP import: the recorder opens with this script added after the step's own.</summary>
    private string? DesktopRecordFromScript { get; set; }

    private Control DesktopInspectorButton()
    {
        var inspect = new Button { Content = "🔍 Inspector…", Tag = "desktop-inspector" };
        ToolTip.SetTip(inspect, "See what Windows shows of a program: its type, its controls as a tree, their properties; build and test a selector, and save it as a named screen control (@Screen.Control).");
        inspect.Click += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            var root = _step.Editor is { } editor ? System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(editor.WorkbookPath)) ?? "." : ".";
            try { new LoadTestingTool.UI.DesktopInspectorWindow(LoadTestingTool.Execution.Desktop.DesktopDrivers.Factory, root).Show(owner); }
            catch (Exception ex) { inspect.Content = "Inspector: " + ex.Message; }
        };
        return inspect;
    }

    private Control DesktopRecordButton()
    {
        var record = new Button { Content = "● Record…", Tag = "desktop-record" };
        ToolTip.SetTip(record, "Start the program (or use one that is open), click through it by hand and get the script written for you. Windows only.");
        record.Click += async (_, _) =>
        {
            if (_step.Editor is not { } editor || TopLevel.GetTopLevel(this) is not Window owner) return;
            var root = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(editor.WorkbookPath)) ?? ".";
            var folder = System.IO.Path.Combine(root, "Templates");
            var current = _step.Value("templetsource").Trim();
            var currentPath = current.Length > 0 ? System.IO.Path.Combine(folder, current) : string.Empty;
            var old = currentPath.Length > 0 && System.IO.File.Exists(currentPath) ? System.IO.File.ReadAllText(currentPath) : null;
            var stepName = _step.CurrentName;
            var workbook = new DesktopRecorderWorkbook
            {
                RequestColumns = () => editor.RequestColumnsOf(stepName),
                EnsureRequestColumn = (name, value) => editor.EnsureRequestColumn(stepName, name, value),
                Variables = () => editor.FirstRowVariables(stepName),
                ResponsePaths = () => editor.ResponsePathsOf(stepName),
                EnsureAssertColumn = (verb, path, expected) => editor.EnsureAssertColumn(stepName, verb, path, expected),
                Folder = root,
            };
            if (DesktopRecordFromScript is { } imported) { old = (string.IsNullOrWhiteSpace(old) ? string.Empty : old!.TrimEnd() + "\n") + imported; DesktopRecordFromScript = null; }
            var code = await new DesktopRecorderWindow(old, null, workbook).ShowDialog<string?>(owner);
            if (string.IsNullOrWhiteSpace(code)) return;
            System.IO.Directory.CreateDirectory(folder);
            var name = old is not null ? current : $"{(_step.CurrentName is { Length: > 0 } n ? n : "desktop")}-recorded.csx";
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, name), code);
            _step.Write("templetsource", name);
        };
        return record;
    }

    private Control BrowserButtons()
    {
        var record = new Button { Content = "● Record…", Tag = "browser-record" };
        ToolTip.SetTip(record, "Open a browser, do the steps by hand and get the script written for you; typed values can come from request columns");
        var editRecording = new Button { Content = "✎ Edit recording…", Tag = "browser-edit-recording" };
        ToolTip.SetTip(editRecording, "Open this step's script as a list of actions: change, cut or reorder them, and go on recording after any action; asserts are added where you stop");
        async Task OpenRecorderAsync(bool existing)
        {
            if (_step.Editor is not { } editor || TopLevel.GetTopLevel(this) is not Window owner) return;
            var root = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(editor.WorkbookPath)) ?? ".";
            var folder = System.IO.Path.Combine(root, "Templates");
            var current = _step.Value("templetsource").Trim();
            var currentPath = current.Length > 0 ? System.IO.Path.Combine(folder, current) : string.Empty;
            string? old = existing && currentPath.Length > 0 && System.IO.File.Exists(currentPath) ? System.IO.File.ReadAllText(currentPath) : null;
            var window = new BrowserRecorderWindow(null, _config["Browser"]?.ToString() ?? "default", null, old);
            window.ReplayPauseMs = int.TryParse(_config["SlowMoMs"]?.ToString(), out var pause) && pause >= 0 ? pause : 0;   // the global wait the actions' own waits replace
            if (int.TryParse(_config["RetryActions"]?.ToString(), out var retries) && retries > 0) window.RetryActions = retries;
            var stepName = _step.CurrentName;
            // asserts can be judged by a column of the response sheet: this is how the recorder reaches the sheet and the cell wizard
            window.Workbook = new RecorderWorkbook
            {
                Step = stepName,
                ResponsePaths = () => editor.ResponsePathsOf(stepName),
                EnsureColumn = (verb, path, expected) => editor.EnsureAssertColumn(stepName, verb, path, expected),
                EnsureColumnEveryRow = (verb, path, expected) => editor.EnsureAssertColumn(stepName, verb, path, expected, everyRow: true),
                OpenWizard = (anchor, path) => DataEditorWindow.OpenExpectedWizard(editor, anchor, stepName, path),
                RequestColumns = () => editor.RequestColumnsOf(stepName),
                EnsureRequestColumn = (name, value) => editor.EnsureRequestColumn(stepName, name, value),
                EnsureColumnWith = (verb, path, expected, every) => editor.EnsureAssertColumn(stepName, verb, path, expected, every),
                RemoveColumn = path => editor.RemoveResponseColumn(stepName, path),
                ResponseValue = path => editor.FirstRowResponse(stepName, path),
                RequestValue = name => editor.FirstRowVariables(stepName).GetValueOrDefault(name),
            };
            var before = editor.UndoMark();
            var code = await window.ShowDialog<string?>(owner);
            if (string.IsNullOrWhiteSpace(code)) { editor.UndoBackTo(before, "The recording was cancelled: the columns it added are gone."); return; }
            // the step runs in the same browser the script was recorded in
            _config["Browser"] = window.Choice;   // chrome and msedge mean the browser installed on this computer: no separate Channel
            var parts = window.Parts;
            var original = (Share: (_config["ShareBrowser"]?.ToString() ?? "").Trim().Equals("yes", StringComparison.OrdinalIgnoreCase),
                            Close: (_config["CloseSharedBrowser"]?.ToString() ?? "").Trim().Equals("yes", StringComparison.OrdinalIgnoreCase),
                            Borrows: (_config["UseBrowserOf"]?.ToString() ?? "").Trim().Length > 0);
            if (parts.Count > 1) { _config["ShareBrowser"] = "yes"; _config.Remove("CloseSharedBrowser"); }   // the parts after this one go on in this browser
            if (old is null && !_config.ContainsKey("SettleAfterActions")) _config["SettleAfterActions"] = "on";   // a new recording lets the page settle after each action (steps made before keep off)
            Save();
            System.IO.Directory.CreateDirectory(folder);
            // an edited recording goes back to its own file; a new one gets a file named after the step
            var name = old is not null ? current : $"{(_step.CurrentName is { Length: > 0 } n ? n : "browser")}-recorded.csx";
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, name), code);
            _step.Write("templetsource", name);
            if (parts.Count > 1) CreateSplitSteps(editor, folder, stepName, parts, original, window.FillEveryRow, _config, window.CreatedColumns);
        }
        record.Click += async (_, _) => await OpenRecorderAsync(false);
        editRecording.Click += async (_, _) => await OpenRecorderAsync(true);
        var edit = ScriptTemplateButton(browser: true);
        var install = new Button { Content = "Install browsers…", Tag = "browser-install" };
        ToolTip.SetTip(install, "Download Chromium for Playwright (once per computer, about 150 MB); other browsers: use the recorder's Install button");
        install.Click += async (_, _) => { install.IsEnabled = false; await Task.Run(() => { try { LoadTestingTool.Execution.BrowserInstaller.Install("chromium"); } catch { } }); install.IsEnabled = true; };
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { record, editRecording, edit, install } };
    }

    /// <summary>The parts of a recording that was cut with ✂ become Browser steps after this one: each works in the browser of the step before it (and shares it on), the last one closes it; their asserts get their columns in their own step.</summary>
    internal static void CreateSplitSteps(DataEditorViewModel editor, string folder, string firstStep, IReadOnlyList<RecordedPart> parts, (bool Share, bool Close, bool Borrows) original, bool everyRow, System.Text.Json.Nodes.JsonObject baseConfig, IReadOnlyCollection<string>? createdColumns = null)
    {
        var previous = firstStep;
        for (var i = 1; i < parts.Count; i++)
        {
            var name = editor.AddStepOfType("Browser", afterStep: previous);
            if (name is null) return;
            if (parts[i].Name.Trim().Length > 0 && !editor.StepNameTaken(parts[i].Name.Trim())) { editor.RenameStepNamed(name, parts[i].Name.Trim()); name = parts[i].Name.Trim(); }
            var config = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(baseConfig.ToJsonString())!;
            config.Remove("ShareBrowser"); config.Remove("CloseSharedBrowser");
            config["UseBrowserOf"] = previous;
            var last = i == parts.Count - 1;
            if (!last || original.Share) config["ShareBrowser"] = "yes";
            else if (original.Close || !original.Borrows) config["CloseSharedBrowser"] = "yes";
            var file = $"{name}-recorded.csx";
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, file), parts[i].Code);
            if (editor.StepRows.FirstOrDefault(r => string.Equals(r.CurrentName, name, StringComparison.OrdinalIgnoreCase)) is { } row)
            {
                row.Write("templetsource", file);
                row.Write("stepconfig", config.ToJsonString());
            }
            foreach (var action in parts[i].Actions)
                if (action.Output.Length > 0 && LoadTestingTool.Execution.BrowserCode.ColumnVerb(action.Kind) is { } verb)
                    if (createdColumns is null || !createdColumns.Contains(action.Output, StringComparer.OrdinalIgnoreCase) || !editor.MoveResponseColumn(firstStep, name, action.Output))
                        editor.EnsureAssertColumn(name, verb, action.Output, LoadTestingTool.Execution.BrowserCode.ExpectedFor(action), everyRow);
            previous = name;
        }
    }

    private Control WsdlButton()
    {
        var button = new Button { Content = "Import from WSDL…", Tag = "wsdl-import" };
        ToolTip.SetTip(button, "Read a WSDL (URL or file) and fill this step from one of its operations: the request template, SOAP action, version and address");
        button.Click += (_, _) =>
            new WsdlImportWindow("Import a WCF step from a WSDL", "Use this operation", false, (_, chosen) => ApplyWsdl(chosen[0])).Show(TopLevel.GetTopLevel(this) as Window ?? throw new InvalidOperationException());
        return button;
    }

    /// <summary>Fills the step from a WSDL operation: the request template becomes a new file in Templates, the address, SOAP action and version are set.</summary>
    public void ApplyWsdl(LoadTestingTool.Editing.WsdlOperation operation)
    {
        if (_step.Editor is { } editor)
        {
            var folder = editor.TemplatesFolder;
            Directory.CreateDirectory(folder);
            var stem = string.Concat(operation.Name.Where(c => char.IsLetterOrDigit(c) || c is '_' or '-')); if (stem.Length == 0) stem = "Soap";
            var relative = stem + ".xml"; var n = 1;
            while (File.Exists(TemplateEditorWindow.ResolveInside(folder, relative))) relative = $"{stem}_{++n}.xml";
            File.WriteAllText(TemplateEditorWindow.ResolveInside(folder, relative), operation.Template);
            _step.Write("templetsource", relative);
        }
        if (operation.Endpoint.Length > 0) _step.Write("targeturl", operation.Endpoint);
        if (operation.SoapAction.Length > 0) _config["SoapAction"] = operation.SoapAction; else _config.Remove("SoapAction");
        _config["SoapVersion"] = operation.SoapVersion;
        Save();
        Rebuild();
    }

    private void Save()
    {
        var json = _config.Count == 0 ? (_step.Value("stepconfig").Trim().Length == 0 ? string.Empty : "{}") : _config.ToJsonString();
        _lastWritten = json;
        _step.Write("stepconfig", json);
    }

    // ---- multipart -----------------------------------------------------------------------------

    private sealed class PartControls
    {
        public ComboBox Type { get; } = new() { ItemsSource = new[] { "Text", "File" }, MinWidth = 80 };
        public TextBox Name { get; } = new() { Watermark = "Form field name" };
        public ComboBox Source { get; } = new() { ItemsSource = new[] { "Fixed value", "Request column" } };
        public TextBox Value { get; } = new();
        public TextBox FileName { get; } = new() { Watermark = "File name sent (optional)" };
        public TextBox ContentType { get; } = new() { Watermark = "Content type, e.g. application/pdf" };
    }

    private static readonly Regex Token = new(@"^_\*(.+)\*_$", RegexOptions.Compiled);

    private Control BuildParts()
    {
        var panel = new StackPanel { Spacing = 8 };
        var rows = new List<PartControls>();
        var list = new StackPanel { Spacing = 8 };

        void Write()
        {
            var parts = new JsonArray();
            foreach (var row in rows)
            {
                var isFile = row.Type.SelectedItem?.ToString() == "File";
                var column = row.Source.SelectedItem?.ToString() == "Request column";
                var value = (row.Value.Text ?? string.Empty).Trim();
                var token = column ? $"_*{value}*_" : row.Value.Text ?? string.Empty;
                var part = new JsonObject { ["Name"] = (row.Name.Text ?? string.Empty).Trim(), ["Type"] = isFile ? "file" : "text" };
                if (isFile)
                {
                    part["Path"] = token;
                    if (!string.IsNullOrWhiteSpace(row.FileName.Text)) part["FileName"] = column ? $"_*{row.FileName.Text.Trim()}*_" : row.FileName.Text.Trim();
                    part["ContentType"] = string.IsNullOrWhiteSpace(row.ContentType.Text) ? "application/octet-stream" : row.ContentType.Text!.Trim();
                }
                else part["Value"] = token;
                parts.Add(part);
            }
            if (parts.Count == 0) _config.Remove("Parts"); else _config["Parts"] = parts;
            Save();
        }

        void AddRow(JsonObject? existing, string kind)
        {
            var row = new PartControls();
            var isFile = existing is null ? kind == "File" : string.Equals(existing["Type"]?.ToString(), "file", StringComparison.OrdinalIgnoreCase);
            var raw = existing is null ? string.Empty : (isFile ? existing["Path"] : existing["Value"])?.ToString() ?? string.Empty;
            var match = Token.Match(raw);
            row.Type.SelectedItem = isFile ? "File" : "Text";
            row.Name.Text = existing?["Name"]?.ToString() ?? string.Empty;
            row.Source.SelectedItem = match.Success ? "Request column" : "Fixed value";
            row.Value.Text = match.Success ? match.Groups[1].Value : raw;
            row.Value.Watermark = isFile ? "Path, e.g. Files/sample.pdf" : "Value";
            var fileName = existing?["FileName"]?.ToString() ?? string.Empty;
            row.FileName.Text = Token.Match(fileName) is { Success: true } fm ? fm.Groups[1].Value : fileName;
            row.ContentType.Text = existing?["ContentType"]?.ToString() ?? "application/octet-stream";
            rows.Add(row);

            var browse = new Button { Content = "Browse…", IsVisible = isFile, Margin = new Thickness(6, 0, 0, 0) };
            browse.Click += async (_, _) =>
            {
                if (await PickFileAsync("Files") is not { } picked) return;
                row.Source.SelectedItem = "Fixed value"; row.Value.Text = picked;
                if (string.IsNullOrWhiteSpace(row.FileName.Text)) row.FileName.Text = System.IO.Path.GetFileName(picked);
                Write();
            };
            var remove = new Button { Content = "✕", Margin = new Thickness(6, 0, 0, 0) };
            ToolTip.SetTip(remove, "Remove this part");

            var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            row.Type.Margin = new Thickness(0, 0, 6, 0);
            top.Children.Add(row.Type); Grid.SetColumn(row.Name, 1); top.Children.Add(row.Name); Grid.SetColumn(remove, 2); top.Children.Add(remove);
            var middle = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            row.Source.Margin = new Thickness(0, 0, 6, 0);
            middle.Children.Add(row.Source); Grid.SetColumn(row.Value, 1); middle.Children.Add(row.Value); Grid.SetColumn(browse, 2); middle.Children.Add(browse);
            var file = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), IsVisible = isFile };
            row.ContentType.Margin = new Thickness(6, 0, 0, 0);
            file.Children.Add(row.FileName); Grid.SetColumn(row.ContentType, 1); file.Children.Add(row.ContentType);
            row.ContentType.HorizontalAlignment = HorizontalAlignment.Stretch;

            var card = new Border { BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(8), Child = new StackPanel { Spacing = 6, Children = { top, middle, file } } };
            row.Type.SelectionChanged += (_, _) =>
            {
                var nowFile = row.Type.SelectedItem?.ToString() == "File";
                browse.IsVisible = nowFile; file.IsVisible = nowFile;
                row.Value.Watermark = nowFile ? "Path, e.g. Files/sample.pdf" : "Value";
                Write();
            };
            row.Name.LostFocus += (_, _) => Write();
            row.Value.LostFocus += (_, _) => Write();
            row.FileName.LostFocus += (_, _) => Write();
            row.Source.SelectionChanged += (_, _) => Write();
            row.ContentType.LostFocus += (_, _) => Write();
            remove.Click += (_, _) => { rows.Remove(row); list.Children.Remove(card); Write(); };
            list.Children.Add(card);
        }

        if (_config["Parts"] is JsonArray existing)
            foreach (var part in existing.OfType<JsonObject>()) AddRow(part, string.Empty);

        var addText = new Button { Content = "＋ Text field" };
        var addFile = new Button { Content = "＋ File", Margin = new Thickness(6, 0, 0, 0) };
        addText.Click += (_, _) => AddRow(null, "Text");
        addFile.Click += (_, _) => AddRow(null, "File");
        panel.Children.Add(new TextBlock { Text = "MULTIPART FORM PARTS", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Muted });
        panel.Children.Add(Note("Each part is a text field or a file. Use \"Request column\" to take the value, or the file path, from a column of the Data tab. Files are sent as bytes and never written to the logs."));
        panel.Children.Add(list);
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { addText, addFile } });
        return panel;
    }

    // ---- helpers -------------------------------------------------------------------------------

    /// <summary>Opens the picker in the instance's folder for this kind of file (Files, Queries or Scripts); the path comes back relative to the instance, copying a file from elsewhere in first.</summary>
    private async Task<string?> PickFileAsync(string folderName, bool openPath = false)
    {
        var provider = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (provider is null) return null;
        var instance = _step.Editor is { } editor ? System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(editor.WorkbookPath)) : null;
        Avalonia.Platform.Storage.IStorageFolder? start = null;
        if (instance is not null)
        {
            var folder = System.IO.Path.Combine(instance, folderName);
            Directory.CreateDirectory(folder);
            start = await provider.TryGetFolderFromPathAsync(folder);
        }
        var files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose a file", SuggestedStartLocation = start, AllowMultiple = false });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return null;
        if (instance is null) return path.Replace('\\', '/');
        try
        {
            // The File step reads from anywhere: a file outside the instance keeps its full path (writing still stays inside the workspace).
            var inside = System.IO.Path.GetFullPath(path).StartsWith(System.IO.Path.GetFullPath(instance).TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            if (openPath && !inside) { _step.Editor?.Notify("The file is outside this suite, so the step keeps its full path. Reading works from anywhere; writing is limited to the workspace.", false); return System.IO.Path.GetFullPath(path).Replace('\\', '/'); }
            var (relative, note) = PickedFile.PrepareForStep(instance, path, folderName);
            if (note is not null) _step.Editor?.Notify(note, false);
            return relative;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _step.Editor?.Notify($"Could not use that file: {ex.Message}", true); return null; }
    }

    private static TextBlock Note(string text) => new() { Text = text, FontSize = 11, Foreground = Muted, TextWrapping = TextWrapping.Wrap };
}
