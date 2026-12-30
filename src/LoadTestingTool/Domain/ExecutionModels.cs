using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LoadTestingTool.Domain;

public enum StepType { Http, GraphQL, CaseQL, Sql, File, Script, ActionManual, If, While, For, ForEach, Wcf, Browser, Desktop, WebFlow, Transaction, Call, Poll, Mail, WebSocket, Program, FileServer, Queue }
public enum ExecutionStage { Setup, Test, Teardown }
public enum VariableScope { Step, Iteration, VirtualUser, Testcase, Run }

public sealed class ExecutionContext
{
    /// <summary>When the data row started; a Kafka queue step reads from here.</summary>
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
    private readonly ConcurrentDictionary<VariableScope, ConcurrentDictionary<string, object?>> _values = new();

    public ExecutionContext()
    {
        foreach (var scope in Enum.GetValues<VariableScope>())
            _values[scope] = new ConcurrentDictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
    }

    public void Set(string name, object? value, VariableScope scope = VariableScope.Iteration)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Variable name is required.", nameof(name));
        _values[scope][name] = value;
    }

    public bool TryGet(string name, out object? value)
    {
        foreach (var scope in new[] { VariableScope.Step, VariableScope.Iteration, VariableScope.VirtualUser, VariableScope.Testcase, VariableScope.Run })
            if (_values[scope].TryGetValue(name, out value)) return true;
        value = null;
        return false;
    }

    private static readonly Regex UnderscoreName = new(@"_([\p{L}\p{N}._-]+)_", RegexOptions.Compiled);

    public string Resolve(string value)
    {
        return LoadTestingTool.Execution.InsertedValues.Replace(UnderscoreName, value ?? string.Empty, match =>
        {
            if (!TryGet(match.Groups[1].Value, out var resolved))
                throw new InvalidDataException($"Missing execution variable '{match.Groups[1].Value}'.");
            return LoadTestingTool.Execution.InsertedValues.Add(Convert.ToString(resolved, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
        });
    }

    public string ResolveUrl(string value)
    {
        var resolved = Regex.Replace(value ?? string.Empty, @"\{env\}", _ =>
        {
            if (!TryGet("env", out var environment))
                throw new InvalidDataException("Missing execution variable 'env'.");
            return Convert.ToString(environment, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        }, RegexOptions.IgnoreCase);
        return Resolve(resolved);
    }

    public IReadOnlyDictionary<string, object?> Snapshot()
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var scope in new[] { VariableScope.Run, VariableScope.Testcase, VariableScope.VirtualUser, VariableScope.Iteration, VariableScope.Step })
            foreach (var pair in _values[scope]) result[pair.Key] = pair.Value;
        return result;
    }
}

public sealed class StepResult
{
    public string StepId { get; init; } = Guid.NewGuid().ToString("N");
    public StepType StepType { get; init; }
    public string StepName { get; init; } = string.Empty;
    public bool Succeeded { get; set; }
    public long DurationMs { get; set; }
    public int StatusCode { get; set; }
    public string RequestText { get; set; } = string.Empty;
    public string ResponseText { get; set; } = string.Empty;

    /// <summary>The HTTP response headers (HTTP-based steps), addressable as Step.responseHeader.Name in assertions and references.</summary>
    public Dictionary<string, string> ResponseHeaders { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string ErrorMessage { get; set; } = string.Empty;

    /// <summary>For the log: the verb or action the step performed (POST, StoredProc, readbinary, ...).</summary>
    public string LogMethod { get; set; } = string.Empty;

    /// <summary>For the log: the main text the step sent (GraphQL query, SQL command, script code, file content).</summary>
    public string LogBody { get; set; } = string.Empty;

    /// <summary>For the log: the other things the step used, by name (GraphQL variables, SQL parameters, file path). Values are single-line text.</summary>
    public Dictionary<string, string> LogDetails { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, object?> Outputs { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The checks a script reported (a Browser step's recorded asserts); each becomes a pass/fail row in the response.</summary>
    public List<LoadTestingTool.Execution.StepCheck> Checks { get; } = [];

    /// <summary>The actions of a Browser or Desktop script and how each went (passed, failed, not run); shown in the step's details.</summary>
    public List<LoadTestingTool.Execution.StepAction> Actions { get; set; } = [];
    public Dictionary<string, string> Metadata { get; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class StepExecutionRequest
{
    public required RequestStep Step { get; init; }
    public required ExecutionContext Context { get; init; }
    public required string WorkspaceRoot { get; init; }
    public string TemplateText { get; init; } = string.Empty;
    /// <summary>The template file the text came from (empty when there is none); a step-through run can save its changes back to it.</summary>
    public string TemplatePath { get; init; } = string.Empty;
    /// <summary>The run's Templates folder (empty when unknown); a step with no script looks there for a recording it could use.</summary>
    public string TemplatesFolder { get; init; } = string.Empty;
    public required CancellationToken CancellationToken { get; init; }
    /// <summary>The run's own token: cancelled only by Stop. <see cref="CancellationToken"/> also ends when the step's time limit is over. Not set: they are the same.</summary>
    public CancellationToken? StopToken { get; init; }
    /// <summary>Somebody pressed Stop (not: the step took too long).</summary>
    public bool Stopped => (StopToken ?? CancellationToken).IsCancellationRequested;
    /// <summary>Which testcase and data row the step runs for ("Login · row 3"); the Browser step's panel shows it. Empty when unknown.</summary>
    public string RowLabel { get; init; } = string.Empty;
    /// <summary>The environment the row runs in (empty: the default one).</summary>
    public string Environment { get; init; } = string.Empty;
    /// <summary>Judges one value a Browser step reads for a response column (its name, the value) against the row's cell, the way the run judges it at the end; null when no filled cell judges it. Only for what a person sees while it runs: the result rows come from the run itself.</summary>
    public Func<string, object?, Task<ColumnVerdict?>>? JudgeColumn { get; init; }
}

/// <summary>What a response column says about a value: <see cref="Passed"/> is null for a known bug (a difference that does not fail the test).</summary>
public sealed record ColumnVerdict(bool? Passed, string Text, string Expected, string Actual);

public interface IStepExecutor
{
    StepType StepType { get; }
    Task<StepResult> ExecuteAsync(StepExecutionRequest request);
}

public sealed class FeatureConfig
{
    public string WorkspaceRoot { get; set; } = ".";
    public string TemplatesFolder { get; set; } = "Templates";
    public Dictionary<string, SqlConnectionProfile> Connections { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Logs in for the steps that use authentication; null when the run has no profiles.</summary>
    public LoadTestingTool.Execution.AuthManager? Auth { get; set; }
}

public sealed class SqlConnectionProfile
{
    public string ConnectionString { get; set; } = string.Empty;
    public bool UseIntegratedSecurity { get; set; } = true;
    /// <summary>SqlServer (the default) or Sqlite. A Sqlite connection string is like <c>Data Source=Files/sample.db</c>; a relative file is looked for from the instance folder, and the file must exist.</summary>
    public string Provider { get; set; } = "SqlServer";
}

public sealed class GraphQlStepOptions
{
    public string? Source { get; set; }
    public string? Inline { get; set; }
    public string? OperationName { get; set; }
    public Dictionary<string, object?> Variables { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class FileStepOptions
{
    public string Action { get; set; } = "Read";
    public string Path { get; set; } = string.Empty;
    public string? Content { get; set; }
    public string OutputVariable { get; set; } = "fileContent";
    public string? JsonPath { get; set; }
    public string Encoding { get; set; } = "Base64";
    /// <summary>The text encoding of Read, Json, Write and Append: utf-8 (default), utf-8-bom, utf-16, utf-16be, iso-8859-1, windows-1252, ascii.</summary>
    public string TextEncoding { get; set; } = string.Empty;
    public string OutputMode { get; set; } = "Reference";
    public long MaxBytes { get; set; } = 52428800;
    public string ContentType { get; set; } = "application/octet-stream";
    /// <summary>info: yes adds the GPS position of a photo (off by default so it does not end up in reports).</summary>
    public string? Gps { get; set; }
    /// <summary>read: the shape of an Excel, CSV, Word or PDF file: rows (default for Excel), csv, text, paragraphs, tables, markdown, pages.</summary>
    public string ReturnAs { get; set; } = string.Empty;
    public string Sheet { get; set; } = string.Empty;
    public string Header { get; set; } = "yes";
    public string Range { get; set; } = string.Empty;
    public string Delimiter { get; set; } = string.Empty;
    public int MaxRows { get; set; } = 10000;
}

public sealed class BinaryFileReference
{
    public string Path { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public string Sha256 { get; init; } = string.Empty;
    public string ContentType { get; init; } = "application/octet-stream";
    public override string ToString() => $"[binary file: {SizeBytes} bytes, sha256={Sha256}]";
}

public sealed class SqlStepOptions
{
    /// <summary>Older workbooks name a profile of appsettings.json; new steps carry their own ConnectionString.</summary>
    public string ConnectionProfile { get; set; } = string.Empty;
    /// <summary>SqlServer (default), PostgreSQL, Oracle, MySQL or Sqlite.</summary>
    public string Provider { get; set; } = "SqlServer";
    /// <summary>The connection string; <c>{password}</c> marks where the Password goes.</summary>
    public string ConnectionString { get; set; } = string.Empty;
    /// <summary>The password as <c>enc:v1:…</c> (set with Set password…) or, for a throw-away database, plain text.</summary>
    public string? Password { get; set; }
    public string CommandType { get; set; } = "Text";
    public string? Source { get; set; }
    public string? CommandText { get; set; }
    public string? Procedure { get; set; }
    public Dictionary<string, object?> Parameters { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Outputs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>The Desktop step: a C# script (the template, or Inline) that drives a Windows program through UI Automation.</summary>
/// <summary>The WebFlow step: a recorded list of HTTP requests (the template, a .json file) replayed one after the other with one session (cookies, Windows sign-in) per data row.</summary>
/// <summary>The step setting <c>UnderscoreVariables</c> of a WebFlow, Browser, Desktop or Script step: whether <c>_name_</c> in the step's template is replaced by a request column.</summary>
public sealed class UnderscoreOption
{
    /// <summary>auto: WebFlow leaves every _name_ as it is, Browser/Desktop/Script replace the names that are variables and leave the others as text. replace: the names that are variables are replaced (WebFlow too). ignore: nothing is replaced.</summary>
    public string UnderscoreVariables { get; set; } = "auto";
}

public sealed class WebFlowStepOptions
{
    public string Inline { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    /// <summary>Each request must be answered within this time.</summary>
    public int RequestTimeoutSeconds { get; set; } = 60;
    /// <summary>yes: the flow ends at the first request that does not get the expected answer; no: it goes on.</summary>
    public string StopOnError { get; set; } = "yes";
    /// <summary>yes: the pauses between the recorded requests are kept (up to MaxThinkMs each); no: the requests follow each other at once.</summary>
    public string Think { get; set; } = "no";
    public int MaxThinkMs { get; set; } = 3000;
    /// <summary>A fixed pause before every request except the first (ms); 0 = none. When it is set it is used instead of the recorded pauses.</summary>
    public int WaitBetweenMs { get; set; }
    /// <summary>When larger than WaitBetweenMs, the pause is a random time between the two (ms), so users do not all send in step.</summary>
    public int WaitBetweenMaxMs { get; set; }
    /// <summary>How many more times a request that failed is sent again (0 = never).</summary>
    public int RetryCount { get; set; }
    /// <summary>The pause before a request is sent again (ms).</summary>
    public int RetryWaitMs { get; set; } = 1000;
    /// <summary>errors: only a connection error, a time-out, 408, 429 or a 5xx answer is sent again; any failure: also an answer that is not the expected one.</summary>
    public string RetryOn { get; set; } = "errors";
    /// <summary>yes: the runner's Windows account signs in (Negotiate/NTLM) when the site asks.</summary>
    public string WindowsSignIn { get; set; } = "yes";
    /// <summary>no: the recorded redirects are sent as recorded (the recording holds every hop); yes: a redirect is followed by the client.</summary>
    public string FollowRedirects { get; set; } = "no";
    /// <summary>yes (default): a page must show the title it had in the recording, and must not end on a sign-in page the recording did not; no: only the status counts.</summary>
    public string AutoChecks { get; set; } = "yes";
    /// <summary>yes: after each page, its pictures, scripts and style files are fetched too (six at a time, each once per user, like a browser with its cache). no (default): only the recorded requests.</summary>
    public string PageResources { get; set; } = "no";
    /// <summary>The limits of the transactions, one per line: "Sign in &lt; 2000" (ms, or 2 s), "* 5000" for every other one. Each transaction is a PASS/FAIL row.</summary>
    public string Sla { get; set; } = string.Empty;
    /// <summary>The requests that sign in ("1-3"): when the session has run out, they are sent again and the request is sent once more.</summary>
    public string SignInRequests { get; set; } = string.Empty;
    /// <summary>When the session has run out: statuses and words of the address, commas between (default "401, 440, login, signin").</summary>
    public string SessionExpiredWhen { get; set; } = "401, 440, login, signin";
    /// <summary>My changes to the recorded requests (JSON list, made in View requests), matched by method and path.</summary>
    public string RequestChanges { get; set; } = string.Empty;
}

public sealed class DesktopStepOptions
{
    public string Inline { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    /// <summary>"this pc": the program runs on the computer of the runner. (Later: the name of an agent on a VM or test PC.)</summary>
    public string RunOn { get; set; } = "this pc";
    /// <summary>How long a window or control is waited for before the step fails.</summary>
    public int WaitSeconds { get; set; } = 15;
    /// <summary>The whole script must be done within this time.</summary>
    public int TimeoutSeconds { get; set; } = 120;
    /// <summary>on failure, always, never: a picture of the window (or screen).</summary>
    public string Screenshot { get; set; } = "on failure";
    /// <summary>frame: the program is put at a fixed place and size, inside a frame window when the editor shows one (the same picture every run). none: the program keeps its own place.</summary>
    public string Viewport { get; set; } = "none";
    public int ViewportWidth { get; set; } = 1024;
    public int ViewportHeight { get; set; } = 768;
    /// <summary>yes: the programs the script started are closed when the step ends.</summary>
    public string CloseAtEnd { get; set; } = "yes";
    /// <summary>Rules for windows that pop up, one per line: "Are you sure => Yes" presses Yes, "Error => fail" fails the step. A crash box always fails it.</summary>
    public string DialogRules { get; set; } = string.Empty;
    /// <summary>"allowed": CloseRunning, CopyFile, ResetFolder, SetRegistry and DeleteRegistry may change this computer; otherwise they refuse.</summary>
    public string SystemChanges { get; set; } = "not allowed";
    /// <summary>yes (default): when no way of a selector finds the control, the control that looks most like it is taken (a button renamed "Log in" → "Login"); no: the step fails and names the closest controls.</summary>
    public string RepairSimilar { get; set; } = "yes";
    /// <summary>suggest (default): a selector that was repaired, or that only a later way found, is written to a copy of the script (name.healed.cs) with an Update the script button; update: the script itself is changed (the old one is kept in .backup); no: nothing is written.</summary>
    public string Heal { get; set; } = "suggest";
    /// <summary>normal: the program opens on your screen. hidden desktop: on a second, invisible Windows desktop (the step does not take the screen, mouse or keyboard; mouse and key actions cannot run there).</summary>
    public string Window { get; set; } = "normal";
}

/// <summary>The Browser step: a Playwright C# script (the template, or Inline) run in a browser of its own. The script sees <c>page</c>, <c>context</c>, <c>browser</c> and <c>Runtime</c>.</summary>
public sealed class BrowserStepOptions
{
    /// <summary>chromium, firefox, webkit, or chrome / msedge for the browser installed on this computer.</summary>
    public string Browser { get; set; } = "default";
    /// <summary>yes: the actions wait in a panel in the page and run one at a time (needs a visible window); for the person at the keyboard, not for unattended runs.</summary>
    public string StepThrough { get; set; } = "no";

    /// <summary>no, or "on failure": a failed run saves a snapshot (pages, frames, text, HTML, console, failed requests, screenshots) in the Logs folder.</summary>
    public string Diagnostics { get; set; } = "no";
    /// <summary>headless (default, no window) or visible (the browser window shows while the step runs).</summary>
    public string Window { get; set; } = "headless";
    /// <summary>A browser channel such as chrome or msedge (an installed browser); empty uses the one Playwright installs.</summary>
    public string? Channel { get; set; }
    /// <summary>Start the browser without the flags that announce "automated browser" to sites (default on).</summary>
    public bool NaturalBrowser { get; set; } = true;
    public int TimeoutSeconds { get; set; } = 60;
    /// <summary>Pause this many milliseconds between the browser's actions (0 = none): a first aid for pages that are not ready when the script is.</summary>
    public int SlowMoMs { get; set; }
    /// <summary>"on": after each action wait until the page is quiet (no open requests of its own, no changes, frames loaded), only as long as it is busy, at most <see cref="SettleMaxMs"/>; an action's own Wait replaces it. "off" (default for steps made before): no such wait.</summary>
    public string SettleAfterActions { get; set; } = "off";
    /// <summary>The most the page is waited for after an action (ms).</summary>
    public int SettleMaxMs { get; set; } = 3000;
    /// <summary>How many more times an action is tried when it fails before it did anything (element not there, covered, not ready; a check that does not hold yet). 0 = never. An action's own Retry (in the recorder) wins.</summary>
    public int RetryActions { get; set; }
    /// <summary>The wait before an action is tried again (ms).</summary>
    public int RetryActionWaitMs { get; set; } = 1000;
    /// <summary>When above 0, wait up to this many seconds for the network to go quiet before the page text is read for the step's result.</summary>
    public int SettleSeconds { get; set; }
    /// <summary>onfailure (default), always or never.</summary>
    public string Screenshot { get; set; } = "onfailure";
    /// <summary>auto (default), "fill the window" or "fixed size": whether the page follows the browser window or has the width and height below.</summary>
    public string Viewport { get; set; } = "auto";
    public int ViewportWidth { get; set; } = 1280;
    public int ViewportHeight { get; set; } = 720;
    /// <summary>Visible browser whose page follows the window: "enlarge" (default) makes a popup window that opens small at least as big as the window that opened it,
    /// and the page's own resizeTo does nothing, so buttons outside a small popup can be clicked; "as opened" keeps the size the site asks for.</summary>
    public string PopupWindows { get; set; } = "enlarge";
    /// <summary>"yes": the browser stays open when this step has run, for later Browser steps of the same testcase row that choose this step in UseBrowserOf.</summary>
    public string ShareBrowser { get; set; } = "no";
    /// <summary>The name of an earlier Browser step that shares its browser: this step works in that open browser (same page, same window) and starts none of its own.</summary>
    public string? UseBrowserOf { get; set; }
    /// <summary>"yes": after this step the shared browser it works in is closed.</summary>
    public string CloseSharedBrowser { get; set; } = "no";
    /// <summary>A shared browser nobody has used for this many minutes is closed.</summary>
    public int ShareMinutes { get; set; } = 10;
    /// <summary>A name: when the script has run, the browser's login (cookies and storage) is kept in memory under it, for steps and rows that start with it (until the program is closed). May use _column_ values (one login per user).</summary>
    public string? SaveLogin { get; set; }
    /// <summary>A name: the browser starts with the login saved under it by an earlier step (or row) of this run, so the script does not log in again. Not found: it starts clean.</summary>
    public string? UseLogin { get; set; }
    /// <summary>While stepping through, an action waits this many seconds for its element (0 = the Timeout of the step): a wrong locator then fails quickly and Retry / Edit / Pick follow.</summary>
    public int StepWaitSeconds { get; set; } = 10;
    /// <summary>no (default), "on failure" or always: a Playwright trace of the step (every action with the page before and after, network, console) in the Traces folder.</summary>
    public string Trace { get; set; } = "no";
    /// <summary>What to do with errors inside the page (JavaScript errors, console errors, 4xx/5xx answers, requests without an answer): report (default), fail or ignore.</summary>
    public string PageErrors { get; set; } = "report";
    /// <summary>Page errors that do not count, one per line: a part of the text or /a pattern/ (a missing favicon never counts).</summary>
    public string IgnorePageErrors { get; set; } = string.Empty;
    /// <summary>When another saved way had to find an element: suggest (default: the healed script is written next to the template for "Update the script"), update (the template is changed at once) or no.</summary>
    public string Heal { get; set; } = "suggest";
    /// <summary>yes: when the script has run, how fast the page in view loaded is measured (PageSpeed) and reported as outputs.</summary>
    public string MeasureSpeed { get; set; } = "no";
    /// <summary>no (default), or the lowest level that counts (critical, serious, moderate, minor): when the script has run, the page is checked for accessibility problems.</summary>
    public string Accessibility { get; set; } = "no";
    /// <summary>A phone or tablet the browser pretends to be (a Playwright device name such as "iPhone 13" or "Pixel 7"): its screen size, touch and user agent.</summary>
    public string Device { get; set; } = string.Empty;
    /// <summary>Run the script once per size: "1366x768, iPhone 13, iPad Mini" (width x height, or a device name), commas or new lines between them.</summary>
    public string Sizes { get; set; } = string.Empty;
    /// <summary>Run the script once per browser: "chrome, msedge, firefox".</summary>
    public string Browsers { get; set; } = string.Empty;
    /// <summary>A file name (in Templates): everything the browser sends while the step runs is saved there as WebFlow requests, values that travel already connected, for a load test of the same flow.</summary>
    public string SaveAsWebFlow { get; set; } = string.Empty;
    /// <summary>yes: only one data row of the run (the first that gets here) runs this step; the others skip it. One real browser user measures the pages while the other rows (WebFlow steps) make the load.</summary>
    public string OneUserOnly { get; set; } = "no";
    /// <summary>
    /// yes: a hybrid load test in one step. The first data row runs the real browser (every round: it measures and checks); every other row sends
    /// the same requests the browser sent, as a WebFlow, with its own row values: many users, no browsers.
    /// </summary>
    public string HybridLoad { get; set; } = "no";
    /// <summary>Hybrid load: the load users also fetch the pages' pictures, scripts and styles (yes/no).</summary>
    public string HybridPageResources { get; set; } = "no";
    /// <summary>Hybrid load: the limits of the transactions (the browser's actions), one per line: "Sign in &lt; 2000", "* 5000".</summary>
    public string HybridSla { get; set; } = string.Empty;
    /// <summary>Hybrid load: how many rows run a real browser (1 = only the first row; 5 = the first row plus 4 lite browsers that run the script, the rest send its requests).</summary>
    public int HybridBrowserUsers { get; set; } = 1;
    /// <summary>Hybrid load: values the page's script makes, given a formula for every load user, one per line: "ts = {{$now:yyyyMMddHHmmss}}", "token = {{= Md5(parentId) }}".</summary>
    public string HybridFormulas { get; set; } = string.Empty;
    /// <summary>Hybrid load: requests the load users leave out, one path per line ("/asp/emptypage.asp", "*.css", "/asp/keepalive*"); a request a value is taken from is never left out.</summary>
    public string HybridLeaveOut { get; set; } = string.Empty;
    /// <summary>Hybrid load: "last run" (default) lets the load users start at once with last run's requests when the script is the same; "new recording" makes them wait for this run's recording.</summary>
    public string HybridStart { get; set; } = "last run";
    /// <summary>Hybrid load: yes keeps the saved requests as they are: the browser user does not record again and the load users always use the file.</summary>
    public string HybridKeep { get; set; } = "no";
    /// <summary>My changes to the recorded requests (JSON list, made in View requests): applied again after every recording, matched by method and path.</summary>
    public string RequestChanges { get; set; } = string.Empty;
    /// <summary>
    /// yes: a lite browser. Every row runs the script in a real browser, so the page's scripts run, but many rows share one headless Chrome (each its own
    /// user: cookies, storage), pictures, fonts, styles and media are not loaded, and there are no action pictures or traces. 20–50 users on one PC.
    /// </summary>
    public string LiteBrowser { get; set; } = "no";
    /// <summary>Lite browser: how many rows share one browser process before another one starts.</summary>
    public int LiteUsersPerChrome { get; set; } = 25;
    /// <summary>Lite browser: load pictures, fonts, styles and media too (yes/no); a site that needs them to work.</summary>
    public string LiteResources { get; set; } = "no";
    /// <summary>The sites that may sign in with the Windows account (integrated authentication), commas between: *.corp.local, intranet. Empty: the browser's own rules (company policy).</summary>
    public string WindowsSignInSites { get; set; } = string.Empty;
    /// <summary>Filled by the hybrid load (not a setting): what the browser sent and when its actions started, for the load users' requests.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public LoadTestingTool.Execution.HybridCapture? Capture { get; set; }
    public string? Source { get; set; }
    public string? Inline { get; set; }
}

public sealed class ScriptStepOptions
{
    public string? Source { get; set; }
    public string? Inline { get; set; }
}

/// <summary>The Mail step: waits for a mail in a test mailbox and gives its subject, text, a code and a link to the later steps.</summary>
public sealed class MailStepOptions
{
    /// <summary>The web address of Mailpit or MailHog (http://mail.test:8025), or the IMAP host (imap.example.com).</summary>
    public string Server { get; set; } = string.Empty;
    /// <summary>Mailpit, MailHog, Graph (Microsoft 365), Imap or Smtp (the built-in receiver); empty = http… is a test mail server, smtp://… the built-in receiver, any other IMAP.</summary>
    public string Provider { get; set; } = string.Empty;
    /// <summary>Graph only: the directory (tenant) id or domain of the Microsoft 365 organisation.</summary>
    public string Tenant { get; set; } = string.Empty;
    /// <summary>Graph only: the application (client) id of the app registration; the client secret is the Password.</summary>
    public string ClientId { get; set; } = string.Empty;
    /// <summary>Graph only: the mailbox to read (its address); empty = the To address.</summary>
    public string Mailbox { get; set; } = string.Empty;
    /// <summary>Graph only, for tests: the sign-in address and the Graph address (defaults: login.microsoftonline.com and graph.microsoft.com).</summary>
    public string LoginUrl { get; set; } = "https://login.microsoftonline.com";
    public string GraphUrl { get; set; } = "https://graph.microsoft.com";
    /// <summary>IMAP only: the port (993, SSL).</summary>
    public int Port { get; set; } = 993;
    /// <summary>IMAP only: the mailbox user.</summary>
    public string User { get; set; } = string.Empty;
    /// <summary>IMAP only: the password as <c>enc:v1:…</c> (Set password…) or a throw-away mailbox password.</summary>
    public string? Password { get; set; }
    /// <summary>The mail must be to this address (contains; empty = any).</summary>
    public string To { get; set; } = string.Empty;
    /// <summary>The mail must be from this sender (contains).</summary>
    public string From { get; set; } = string.Empty;
    /// <summary>The mail must have this text in its subject.</summary>
    public string Subject { get; set; } = string.Empty;
    /// <summary>What to take from the text: the first match (the first group when the pattern has one). Default: 6 digits. Empty = no code.</summary>
    public string Pattern { get; set; } = @"\b\d{6}\b";
    /// <summary>Which link to take: empty = the first link of the mail; a pattern = the first link that matches it.</summary>
    public string LinkPattern { get; set; } = string.Empty;
    /// <summary>How long to wait for the mail.</summary>
    public int WaitSeconds { get; set; } = 60;
    /// <summary>A mail that came this many seconds before the step started still counts (clocks differ).</summary>
    public int ToleranceSeconds { get; set; } = 30;
    /// <summary>True: the step fails when the mail has nothing that matches the pattern.</summary>
    public bool RequireCode { get; set; }
}

/// <summary>The WebSocket step: a WebSocket or SignalR connection that stays open for the later steps of the data row. The address is the step's Target URL, the message its Template.</summary>
public sealed class WebSocketStepOptions
{
    /// <summary>WebSocket (the default) or SignalR (ASP.NET Core).</summary>
    public string Kind { get; set; } = "WebSocket";
    /// <summary>send and wait (the default), open, send, wait or close. Every action except close opens the connection first when it is not open and the step has an address.</summary>
    public string Action { get; set; } = "send and wait";
    /// <summary>The name of the connection within the data row; steps with the same name use the same one. Empty = main.</summary>
    public string Connection { get; set; } = string.Empty;
    /// <summary>What to send when the step has no Template.</summary>
    public string? Message { get; set; }
    /// <summary>SignalR: the hub method to call; the message holds its arguments as a JSON list.</summary>
    public string Method { get; set; } = string.Empty;
    /// <summary>WebSocket: the sub-protocol the server wants (several with a comma).</summary>
    public string SubProtocol { get; set; } = string.Empty;
    /// <summary>SignalR: wait for a message of this event.</summary>
    public string Event { get; set; } = string.Empty;
    /// <summary>Wait for a message that has this text.</summary>
    public string Contains { get; set; } = string.Empty;
    /// <summary>Wait for a message in which each of these paths has this value (orderId → 17).</summary>
    public Dictionary<string, object?> Match { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>How many messages that fit to wait for.</summary>
    public int Messages { get; set; } = 1;
    /// <summary>How long to wait.</summary>
    public int WaitSeconds { get; set; } = 30;
    /// <summary>message (the default) or no message: the step passes when none that fits comes within the wait.</summary>
    public string Expect { get; set; } = "message";
}

/// <summary>The Program step: runs a program, a PowerShell script or a command line (the Template) and gives its exit code and output.</summary>
public sealed class ProgramStepOptions
{
    /// <summary>Program (the default), PowerShell or Command.</summary>
    public string Kind { get; set; } = "Program";
    /// <summary>Program: the file to run; a path in the suite folder, a full path, or a name that is in the PATH.</summary>
    public string File { get; set; } = string.Empty;
    /// <summary>One line: as on a command line. Several lines: every line is one argument.</summary>
    public string Arguments { get; set; } = string.Empty;
    /// <summary>PowerShell and Command: the script when the step has no Template.</summary>
    public string? Script { get; set; }
    /// <summary>Where it runs; empty = the suite folder.</summary>
    public string WorkingFolder { get; set; } = string.Empty;
    /// <summary>The exit codes that are good: 0 (the default), a list (0,1) or any.</summary>
    public string ExitCodes { get; set; } = "0";
    /// <summary>The program is stopped after this time.</summary>
    public int TimeoutSeconds { get; set; } = 120;
    /// <summary>Text typed into the program (its standard input).</summary>
    public string Input { get; set; } = string.Empty;
    /// <summary>Environment variables for the program.</summary>
    public Dictionary<string, object?> Environment { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>PowerShell: windows (5.1, the default on Windows) or 7.</summary>
    public string PowerShell { get; set; } = string.Empty;
    /// <summary>Put in at {password} in the arguments, the script, the input and the environment variables; saved encrypted.</summary>
    public string? Password { get; set; }
}

/// <summary>The Queue step: messages of RabbitMQ, Azure Service Bus, Kafka and MSMQ.</summary>
public sealed class QueueStepOptions
{
    /// <summary>RabbitMQ (the default), Service Bus, Kafka, MSMQ, or Example (a queue in the memory of the runner, to try things without a server).</summary>
    public string Kind { get; set; } = "RabbitMQ";
    /// <summary>wait (the default), send, listen, count or clear.</summary>
    public string Action { get; set; } = "wait";
    /// <summary>RabbitMQ and Kafka: name:port; Service Bus: a connection string or the name of the namespace; MSMQ: the computer, empty = this one.</summary>
    public string Server { get; set; } = string.Empty;
    /// <summary>RabbitMQ: the virtual host; empty = /.</summary>
    public string VirtualHost { get; set; } = string.Empty;
    public string User { get; set; } = string.Empty;
    /// <summary>Saved encrypted; in a Service Bus connection string {password} marks where it goes.</summary>
    public string? Password { get; set; }
    /// <summary>RabbitMQ and Kafka: no (the default), yes, or any certificate.</summary>
    public string Tls { get; set; } = "no";
    /// <summary>Kafka with a user: PLAIN (the default), SCRAM-SHA-256 or SCRAM-SHA-512.</summary>
    public string SignIn { get; set; } = "PLAIN";
    /// <summary>The queue, or the topic (Kafka, Service Bus).</summary>
    public string Queue { get; set; } = string.Empty;
    /// <summary>Service Bus: the subscription of the topic to read from.</summary>
    public string Subscription { get; set; } = string.Empty;
    /// <summary>RabbitMQ: send to, or listen to, an exchange in place of a queue.</summary>
    public string Exchange { get; set; } = string.Empty;
    /// <summary>RabbitMQ: the routing key of the exchange; Kafka: the key of the message.</summary>
    public string Key { get; set; } = string.Empty;
    /// <summary>Service Bus: the session, for a queue or subscription that has sessions.</summary>
    public string Session { get; set; } = string.Empty;
    /// <summary>What to send when the step has no Template.</summary>
    public string? Message { get; set; }
    /// <summary>send: the headers (application properties) of the message.</summary>
    public Dictionary<string, object?> Properties { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string ContentType { get; set; } = string.Empty;
    /// <summary>send: the correlation id; not for Kafka and MSMQ.</summary>
    public string CorrelationId { get; set; } = string.Empty;
    /// <summary>send: the queue the answer must go to; RabbitMQ and Service Bus.</summary>
    public string ReplyTo { get; set; } = string.Empty;
    /// <summary>send: Service Bus the subject, MSMQ the label, RabbitMQ the type.</summary>
    public string Subject { get; set; } = string.Empty;
    /// <summary>Wait for a message in which each of these paths has this value (orderId → 17, headers.tenant → A).</summary>
    public Dictionary<string, object?> Match { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Wait for a message that has this text.</summary>
    public string Contains { get; set; } = string.Empty;
    /// <summary>How many messages that fit to wait for.</summary>
    public int Messages { get; set; } = 1;
    /// <summary>message (the default) or no message.</summary>
    public string Expect { get; set; } = "message";
    public int WaitSeconds { get; set; } = 30;
    /// <summary>wait: yes (the default) takes the message off the queue, no leaves it there. Kafka never removes one.</summary>
    public string Remove { get; set; } = "yes";
    /// <summary>Kafka: row (the default: messages since the data row started) or start (all the topic still has).</summary>
    public string From { get; set; } = "row";
    /// <summary>MSMQ, send: is the queue transactional? auto (the default) asks a queue of this computer; for another computer say yes or no.</summary>
    public string Transactional { get; set; } = "auto";
}

/// <summary>The FileServer step: files on an SFTP or FTP server or in a shared folder.</summary>
public sealed class FileServerStepOptions
{
    /// <summary>SFTP (the default), FTP, FTPS (TLS), FTPS implicit or Folder (a shared Windows folder).</summary>
    public string Kind { get; set; } = "SFTP";
    /// <summary>wait (the default), upload, download, read, list, move or delete.</summary>
    public string Action { get; set; } = "wait";
    /// <summary>The name of the server; for Folder the folder itself (\\server\share\drop).</summary>
    public string Server { get; set; } = string.Empty;
    /// <summary>0 = the usual one (SFTP 22, FTP 21, FTPS implicit 990).</summary>
    public int Port { get; set; }
    public string User { get; set; } = string.Empty;
    /// <summary>Saved encrypted; with a private key it is the passphrase of the key.</summary>
    public string? Password { get; set; }
    /// <summary>SFTP: a private key file (a full path, or a path in the suite folder).</summary>
    public string PrivateKey { get; set; } = string.Empty;
    /// <summary>SFTP: the fingerprint the server must have (SHA256:…); empty = not checked, the log shows it.</summary>
    public string HostKey { get; set; } = string.Empty;
    /// <summary>FTPS: trusted (the default) or any (a test server with a certificate of its own).</summary>
    public string Certificate { get; set; } = "trusted";
    /// <summary>The path on the server; the name may have * and ?: the newest file that fits is taken.</summary>
    public string Path { get; set; } = string.Empty;
    /// <summary>upload: the file to send (empty = the Template is the content). download: where it goes in the suite folder (empty = Files/).</summary>
    public string Local { get; set; } = string.Empty;
    /// <summary>move: a folder (done/) or a new path.</summary>
    public string MoveTo { get; set; } = string.Empty;
    /// <summary>wait, download, read and move: how long to wait for the file.</summary>
    public int WaitSeconds { get; set; } = 30;
    /// <summary>download and read: yes deletes the file on the server afterwards.</summary>
    public string DeleteAfter { get; set; } = "no";
    /// <summary>upload: yes makes the folder when it is not there.</summary>
    public string MakeFolder { get; set; } = "no";
    /// <summary>upload: yes sends it as name.part and gives it its name when it is whole.</summary>
    public string SafeName { get; set; } = "no";
    /// <summary>read, and upload of the Template: the text encoding; empty = UTF-8.</summary>
    public string TextEncoding { get; set; } = string.Empty;
}

/// <summary>The Call step: runs the steps of another testcase here, in this row's own session (its cookies, values and browser), so a login is written once.</summary>
public sealed class CallStepOptions
{
    /// <summary>The name of the testcase whose steps are run (one of the testcases of this workbook, not this one).</summary>
    public string Testcase { get; set; } = string.Empty;
}

public sealed class MultipartPart
{
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = "text";
    public string? Value { get; set; }
    public string? Path { get; set; }
    public string? FileName { get; set; }
    public string ContentType { get; set; } = "application/octet-stream";
}

public sealed class MultipartStepOptions
{
    public List<MultipartPart> Parts { get; set; } = [];
}

public static class StepTypeParser
{
    public static StepType Parse(string? value) => string.IsNullOrWhiteSpace(value) ? StepType.Http : value.Trim().ToLowerInvariant() switch
    {
        "http" or "rest" => StepType.Http,
        "wcf" or "soap" or "wcf-service" => StepType.Wcf,
        "graphql" or "graph-ql" => StepType.GraphQL,
        "caseql" or "case-ql" => StepType.CaseQL,
        "sql" or "sqlserver" or "sql-server" => StepType.Sql,
        "file" or "fileio" or "file-io" => StepType.File,
        "script" or "csharp" or "c#" => StepType.Script,
        "browser" or "playwright" or "web" => StepType.Browser,
        "desktop" or "windows" or "winui" or "gui" => StepType.Desktop,
        "webflow" or "web-flow" or "web flow" or "protocol" or "webload" or "web-load" => StepType.WebFlow,
        "actionmanual" or "manual" or "manualhandling" or "manual-action" => StepType.ActionManual,
        "if" => StepType.If,
        "while" => StepType.While,
        "mail" or "email" or "inbox" => StepType.Mail,
        "websocket" or "web-socket" or "web socket" or "signalr" or "ws" => StepType.WebSocket,
        "program" or "powershell" or "command" or "exe" or "cmd" => StepType.Program,
        "queue" or "messagequeue" or "message-queue" or "rabbitmq" or "kafka" or "servicebus" or "msmq" => StepType.Queue,
        "fileserver" or "file-server" or "sftp" or "ftp" or "ftps" => StepType.FileServer,
        "poll" or "waituntil" or "wait until" or "wait-until" or "until" => StepType.Poll,
        "for" or "vfor" => StepType.For,
        "foreach" or "for-each" => StepType.ForEach,
        "transaction" or "group" or "timer" => StepType.Transaction,
        "call" or "include" or "subflow" or "sub-flow" or "run testcase" => StepType.Call,
        _ => throw new InvalidDataException($"Unsupported StepType '{value}'.")
    };
}

public static class ExecutionStageParser
{
    public static ExecutionStage Parse(string? value) => string.IsNullOrWhiteSpace(value) ? ExecutionStage.Test : value.Trim().ToLowerInvariant() switch
    {
        "setup" => ExecutionStage.Setup,
        "test" or "measure" => ExecutionStage.Test,
        "teardown" or "cleanup" => ExecutionStage.Teardown,
        _ => throw new InvalidDataException($"Unsupported Stage '{value}'.")
    };
}

public static class StepConfig
{
    private static readonly AsyncLocal<IReadOnlyDictionary<string, string>?> CurrentVariables = new();

    /// <summary>
    /// While the scope is open, the settings of a step may hold <c>_column_</c> placeholders (for example <c>"Password": "_pw_"</c>): they are filled from the row's variables
    /// when the settings are read. Only names that are variables are replaced, so text such as <c>Get_Order_Details</c> is left alone. The logs print the settings as written,
    /// with the placeholder, never the value.
    /// </summary>
    public static IDisposable UseVariables(IReadOnlyDictionary<string, string> variables)
    {
        var previous = CurrentVariables.Value;
        CurrentVariables.Value = variables;
        return new Scope(() => CurrentVariables.Value = previous);
    }

    private sealed class Scope(Action restore) : IDisposable { public void Dispose() => restore(); }

    /// <summary>Replaces <c>_name_</c> by the variable's value (escaped for JSON when the settings are JSON); unknown names stay as they are.</summary>
    private static readonly System.Text.RegularExpressions.Regex Placeholder = new(LoadTestingTool.Execution.TemplateRenderer.PlaceholderPattern, System.Text.RegularExpressions.RegexOptions.Compiled);

    public static string Fill(string config, IReadOnlyDictionary<string, string>? variables)
    {
        if (variables is null || variables.Count == 0 || config.IndexOf('_') < 0) return config;
        var json = config.TrimStart().StartsWith('{');
        return LoadTestingTool.Execution.InsertedValues.Replace(Placeholder, config, match =>
        {
            var name = match.Value.Trim('_', '*');
            if (!variables.TryGetValue(name, out var value)) return match.Value;
            LoadTestingTool.Execution.InsertedValues.Add(value);
            if (!json) return value;
            // A placeholder between quotes inside a script ("_x_" written as \"_x_\" in the JSON) sits in a C# string: escape the value for C# first.
            var before = config.AsSpan(0, match.Index); var after = config.AsSpan(match.Index + match.Length);
            var quoted = (before.EndsWith("\\\"") && after.StartsWith("\\\"")) || (before.EndsWith("\\u0022", StringComparison.OrdinalIgnoreCase) && after.StartsWith("\\u0022", StringComparison.OrdinalIgnoreCase));
            return JsonEncodedText.Encode(quoted ? LoadTestingTool.Editing.ScriptVariableLines.EscapeForString(value) : value, System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString();
        });
    }

    private static readonly System.Text.RegularExpressions.Regex SecretJson = new("(?<key>\"(?:password|pwd|passwd|secret|token|apikey|api_key|clientsecret)\"\\s*:\\s*\")(?<value>[^\"]*)(?<end>\")", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex SecretPairs = new("(?<key>\\b(?:password|pwd|passwd|secret|token|apikey|api_key|clientsecret)\\s*=\\s*)(?<value>[^;]*)", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>The settings for a log or the history: the value of a password, secret or token setting becomes ***, unless it is a <c>_column_</c> placeholder (which shows nothing secret).</summary>
    public static string Mask(string? config)
    {
        if (string.IsNullOrEmpty(config)) return config ?? string.Empty;
        string Keep(System.Text.RegularExpressions.Match m, string replacement) => System.Text.RegularExpressions.Regex.IsMatch(m.Groups["value"].Value, "^_" + "(?:\\*[^_]+\\*|[^_]+)" + "_$") ? m.Value : replacement;
        config = SecretJson.Replace(config, m => Keep(m, m.Groups["key"].Value + "***" + m.Groups["end"].Value));
        return SecretPairs.Replace(config, m => Keep(m, m.Groups["key"].Value + "***"));
    }

    /// <summary>For one run (--browser-window headless, chosen in the run check): every Browser step uses this Window, whatever its settings say. Null: the settings decide.</summary>
    public static string? ForceBrowserWindow { get; set; }

    private static string WithWindow(string raw, string window)
    {
        try
        {
            if (JsonNode.Parse(raw) is not JsonObject node) return raw;
            foreach (var key in node.Select(p => p.Key).Where(k => k.Equals("Window", StringComparison.OrdinalIgnoreCase)).ToList()) node.Remove(key);
            node["Window"] = window;
            return node.ToJsonString();
        }
        catch (JsonException) { return raw; }
    }

    public static JsonDocument Parse(RequestStep step)
    {
        var configText = Fill(LoadTestingTool.Execution.GeneratedTokens.Resolve(step.StepConfig), CurrentVariables.Value);   // random numbers, GUIDs and dates are made now; _column_ values are filled
        var raw = string.IsNullOrWhiteSpace(configText) ? "{}" : configText.Trim();
        if (!raw.StartsWith("{"))
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var separator = part.IndexOf('=');
                if (separator <= 0) throw new InvalidDataException($"Invalid StepConfig entry '{part}'. Expected key=value.");
                values[part[..separator].Trim()] = part[(separator + 1)..].Trim();
            }
            raw = JsonSerializer.Serialize(values);
        }
        if (step.StepType == StepType.Browser && ForceBrowserWindow is { Length: > 0 } window) raw = WithWindow(raw, window);
        try { return JsonDocument.Parse(raw); }
        catch (JsonException ex) { throw new InvalidDataException($"Invalid StepConfig for '{step.StepName}': {ex.Message}", ex); }
    }

    /// <summary>Numbers and true/false may be written as text: the short form (waitSeconds=20;requireCode=true) and a filled-in _column_ always are.</summary>
    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString, Converters = { new TextBoolean() } };

    private sealed class TextBoolean : System.Text.Json.Serialization.JsonConverter<bool>
    {
        public override bool Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.TokenType switch
        {
            JsonTokenType.True => true, JsonTokenType.False => false,
            JsonTokenType.String when reader.GetString()!.Trim().ToLowerInvariant() is var text && text is "true" or "yes" or "1" => true,
            JsonTokenType.String when reader.GetString()!.Trim().ToLowerInvariant() is "false" or "no" or "0" or "" => false,
            _ => throw new JsonException("Expected true or false."),
        };
        public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) => writer.WriteBooleanValue(value);
    }

    public static T Read<T>(RequestStep step)
    {
        return Read<T>(step, null);
    }

    public static T Read<T>(RequestStep step, string? templateText)
    {
        using var document = Parse(step);
        var config = JsonNode.Parse(document.RootElement.GetRawText()) as JsonObject ?? new JsonObject();
        if (!string.IsNullOrWhiteSpace(templateText))
        {
            var template = JsonNode.Parse(templateText) as JsonObject ?? throw new InvalidDataException($"Template for '{step.StepName}' must contain a JSON object.");
            foreach (var property in config) template[property.Key] = property.Value?.DeepClone();
            config = template;
        }
        return JsonSerializer.Deserialize<T>(config.ToJsonString(), ReadOptions)
            ?? throw new InvalidDataException($"StepConfig for '{step.StepName}' is empty.");
    }
}

public static class WorkspaceGuard
{
    public static string Resolve(string root, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException("File path is required.");
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(root, path));
        if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException($"Path '{path}' is outside the configured workspace.");
        return fullPath;
    }
}

public static class StepJson
{
    public static object? ToObject(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => value.EnumerateObject().ToDictionary(x => x.Name, x => ToObject(x.Value), StringComparer.OrdinalIgnoreCase),
        JsonValueKind.Array => value.EnumerateArray().Select(ToObject).ToList(),
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number when value.TryGetInt64(out var i) => i,
        JsonValueKind.Number when value.TryGetDecimal(out var d) => d,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null
    };
}

public static class StepExecutionResultMapper
{
    public static void PublishOutputs(StepResult result, ExecutionContext context)
    {
        foreach (var output in result.Outputs) context.Set(output.Key, output.Value, VariableScope.Iteration);
    }
}

public sealed class StepExecutorRegistry
{
    private readonly IReadOnlyDictionary<StepType, IStepExecutor> _executors;
    public StepExecutorRegistry(IEnumerable<IStepExecutor> executors) => _executors = executors.ToDictionary(x => x.StepType);
    public IStepExecutor Get(StepType type) => _executors.TryGetValue(type, out var executor) ? executor : throw new InvalidOperationException($"No executor registered for step type '{type}'.");
}

public sealed class ExecutionPipeline
{
    private readonly StepExecutorRegistry _registry;
    public ExecutionPipeline(StepExecutorRegistry registry) => _registry = registry;
    public Task<StepResult> ExecuteAsync(StepExecutionRequest request) => _registry.Get(request.Step.StepType).ExecuteAsync(request);
}

public sealed class ScriptRuntime
{
    private readonly ExecutionContext _context;
    public ScriptRuntime(ExecutionContext context, object? response) { _context = context; Response = response; }
    public object? Response { get; }
    public object? Get(string name)
    {
        if (!_context.TryGet(name, out var value)) return null;
        if (value is string text && (text.TrimStart().StartsWith("{") || text.TrimStart().StartsWith("[")))
        {
            try
            {
                using var document = JsonDocument.Parse(text);
                return StepJson.ToObject(document.RootElement);
            }
            catch (JsonException) { /* Keep non-JSON strings unchanged. */ }
        }
        return value;
    }
    public void Set(string name, object? value) => _context.Set(name, value, VariableScope.Iteration);
    /// <summary>Every variable of the run as it is now (the data row's columns among them).</summary>
    public IReadOnlyDictionary<string, object?> Values() => _context.Snapshot();
    /// <summary>The variable as text (empty when it does not exist), ready for <c>FillAsync(Runtime.Text("customer"))</c>.</summary>
    public string Text(string name) => Get(name)?.ToString() ?? string.Empty;
    public void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    public Action<string>? Logger { get; set; }
    public void Log(string message) => Logger?.Invoke(message);
}

public sealed class ScriptGlobals
{
    public required ScriptRuntime Runtime { get; init; }
    public object? _data_ { get; init; }
    public object? _data1_ { get; init; }
}

public static class JsonPath
{
    public static object? Select(JsonElement root, string path)
    {
        var current = root;
        foreach (var part in path.Trim().TrimStart('$', '.').Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(part, out current)) return null;
        }
        return StepJson.ToObject(current);
    }
}

public static class StepTypeExtensions
{
    public static string WireName(this StepType type) => type switch
    {
        StepType.GraphQL => "GraphQL",
        StepType.Wcf => "WCF",
        StepType.CaseQL => "CaseQL",
        StepType.Sql => "SQL",
        StepType.File => "File",
        StepType.Script => "Script",
        StepType.Browser => "Browser",
        StepType.Desktop => "Desktop",
        StepType.WebFlow => "WebFlow",
        StepType.ActionManual => "ActionManual",
        StepType.If => "If",
        StepType.While => "While",
        StepType.Mail => "Mail",
        StepType.WebSocket => "WebSocket",
        StepType.Program => "Program",
        StepType.FileServer => "FileServer",
        StepType.Queue => "Queue",
        StepType.Poll => "Poll",
        StepType.For => "For",
        StepType.ForEach => "ForEach",
        StepType.Transaction => "Transaction",
        StepType.Call => "Call",
        _ => "HTTP"
    };

    /// <summary>If, While, For, ForEach and Transaction hold other steps and send nothing themselves.</summary>
    /// <summary>HTTP and WCF steps are sent from a template to a target URL and answered with a status, headers and a body.</summary>
    public static bool IsHttpLike(this StepType type) => type is StepType.Http or StepType.Wcf;

    public static bool IsControl(this StepType type) => type is StepType.If or StepType.While or StepType.For or StepType.ForEach or StepType.Transaction or StepType.Poll;
}

public static class ExecutionStageExtensions
{
    public static string WireName(this ExecutionStage stage) => stage.ToString();
}
