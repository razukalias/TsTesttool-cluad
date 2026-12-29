using System.Text;
using System.Text.Json;
using LoadTestingTool.Domain;
using Microsoft.Playwright;

namespace LoadTestingTool.Execution;

/// <summary>How an element is found: the strategy and the text that goes with it (role + name, label, placeholder, test id, text or a CSS selector).</summary>
public sealed record RecordedLocator(string Strategy, string Value, string? Role = null, IReadOnlyList<string>? Frames = null, int? Index = null, int Tab = 0)
{
    /// <summary>What the locator methods are called on: the page, or <c>page.FrameLocator("iframe[name=\"pay\"]")…</c> for an element inside frames.</summary>
    public string Root => BrowserCode.PageVar(Tab) + (Frames is { Count: > 0 } ? string.Concat(Frames.Select(f => $".FrameLocator({BrowserCode.Literal(f)})")) : string.Empty);

    private const string Exact = "new() { Exact = true }";

    /// <summary>The Playwright C# that finds the element, e.g. <c>page.GetByRole(AriaRole.Button, new() { Name = "Login", Exact = true })</c>. The name must match whole (a link "Poltava" does not also find "Slaget vid Poltava"), and a position is added when the page has several identical elements.</summary>
    public string Code => Strategy switch
    {
        "role" => $"{Root}.GetByRole(AriaRole.{RoleName(Role)}{(Value.Length == 0 ? string.Empty : $", new() {{ Name = {BrowserCode.Literal(Value)}, Exact = true }}")})",
        "label" => $"{Root}.GetByLabel({BrowserCode.Literal(Value)}, {Exact})",
        "placeholder" => $"{Root}.GetByPlaceholder({BrowserCode.Literal(Value)}, {Exact})",
        "raw" => Value,   // a choice read back from a saved script: the finished expression
        "testid" => $"{Root}.GetByTestId({BrowserCode.Literal(Value)})",
        "text" => $"{Root}.GetByText({BrowserCode.Literal(Value)}, {Exact})",
        _ => $"{Root}.Locator({BrowserCode.Literal(Value)})",
    } + (Index is { } at && at > 0 ? $".Nth({at})" : Index == 0 ? ".First" : string.Empty);

    private static string RoleName(string? role)
    {
        var text = (role ?? "button").Trim();
        return text.Length == 0 ? "Button" : string.Concat(text.Split('-', ' ').Select(w => char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant()));
    }
}

/// <summary>One way to find a recorded element: the locator, a plain description ("name = qty") and how many elements on the page it matches (1 = unique).</summary>
public sealed record LocatorChoice(RecordedLocator Locator, string Label, int Count)
{
    public bool Unique => Count == 1;
    public string Text => $"{Label}   ·   " + (Count == 1 ? "1 match, unique" : Locator.Index is { } at ? $"{Count} matches, number {at + 1} used" : $"{Count} matches");
    public bool Same(RecordedLocator? other) => other is not null && other.Strategy == Locator.Strategy && other.Value == Locator.Value && (other.Role ?? "") == (Locator.Role ?? "");
}

/// <summary>What the person chose with ✦ in the page for the response column (<c>Output</c>) that judges a check: its rule, the expected value and whether every data row gets it.</summary>
public sealed record ColumnWish(string Verb, string Expected, bool EveryRow);

/// <summary>One step of a recording: <c>goto</c>, <c>click</c>, <c>fill</c>, <c>check</c>, <c>uncheck</c>, <c>select</c>, <c>press</c> or a check (<c>seetext</c>, <c>seeurl</c>, <c>seetitle</c>).</summary>
public sealed record RecordedAction(string Kind, RecordedLocator? Locator = null, string Value = "", string Column = "", string Extra = "", int Tab = 0, IReadOnlyList<LocatorChoice>? Choices = null, string Output = "", string Label = "", int Batch = 0, int Uid = 0, int PauseMs = 0, string Name = "", RecordedLocator? To = null, int? Wait = null, int? Retry = null, ActionSource? Source = null, ColumnWish? Wish = null)
{
    // Source: the statement of a saved script this action was read from. Wish: how a check sent to a response column with ✦ in the page wants that column.
    // Wait: the wait after this action instead of the step's Pause between actions (null = the step's; 0 = none). Retry: how many more tries when it fails before acting, instead of the step's Retry a failed action (null = the step's).
    // To: where a drag ends (Locator is where it starts; Value holds the spots inside both as fractions "x,y,x,y"); Name: what the person called the action (shown in the list, saved as a comment, named in an error); PauseMs: wait this long after the action (0 = none; the step setting "Pause between actions" comes on top); Output: the response column that judges this value (the script only reports it); Label: the element's name; Batch: how many fields were added together ("assert all fields of a form")
    /// <summary>This action with another way of finding the element (the frames and tab it was recorded in are kept).</summary>
    public RecordedAction WithChoice(LocatorChoice choice) => Locator is null ? this : this with { Locator = choice.Locator with { Frames = Locator.Frames, Tab = Locator.Tab } };

    /// <summary>The checks the toolbar in the recorded page adds (<c>expectvisible</c>, <c>expectvalue</c>, …): they take an element, and some a value.</summary>
    public static readonly string[] ExpectKinds = ["expectvisible", "expecthidden", "expectenabled", "expectdisabled", "expecteditable", "expectreadonly", "expectchecked", "expectunchecked", "expectempty", "expectvalue", "expecttext", "expectcontains", "expectattr", "expectcount", "expectitems", "expectvalues", "expectselected", "expecturlis", "expecttitleis", "expectmatch", "expectarea", "expectimage", "expectcolour"];

    /// <summary>Waits: until an element shows or goes away, until the address has changed, until the network is quiet (value: at most this many seconds) and a plain pause (value: milliseconds).</summary>
    public static readonly string[] WaitKinds = ["waitvisible", "waithidden", "waiturl", "waitidle", "pause", "withinvisible", "withingone", "withinidle"];

    /// <summary>True for a check whose expected value can come from a request column.</summary>
    public static bool TakesValue(string kind) => kind is "fill" or "upload" or "select" or "goto" or "seetext" or "seeurl" or "seetitle" or "expectvalue" or "expecttext" or "expectcontains" or "expectattr" or "expectcolour" or "expectitems" or "expectvalues" or "expectselected" or "expecturlis" or "expecttitleis" or "waiturl" or "pause" or "note" or "manual" or "expectmatch" or "expectarea" or "expectimage";

    private string Named(string text) => Name.Trim().Length > 0 ? $"{Name.Trim()}  ·  {text}" : text;

    private string ItemsIn(string target) => Extra.Length > 0 && Extra != ":scope > *" ? $"'{Extra}' in {target}" : target;

    /// <summary>A short description for the list: "Click button 'Login'".</summary>
    public string Describe() => Named(Output.Trim().Length > 0 && BrowserCode.ColumnVerb(Kind) is not null ? (Value.Length == 0 ? DescribeCore().Replace(" ''", string.Empty) : DescribeCore()) + $" → judged by response column {Output.Trim()}" : DescribeCore()) + (PauseMs > 0 ? $" · then pause {PauseMs} ms" : string.Empty);

    /// <summary>" (in frame X)" for an element inside frames, so a slow frame is named in the result.</summary>
    private string InFrame => Locator?.Frames is { Count: > 0 } frames ? " (in frame " + string.Join(" > ", frames.Select(f => System.Text.RegularExpressions.Regex.Match(f, "name=\"([^\"]+)\"") is { Success: true } m ? m.Groups[1].Value : f)) + ")" : string.Empty;

    private static string Words(RecordedLocator? locator) => locator is null ? string.Empty : locator.Strategy switch
    {
        "role" => $"{locator.Role} '{locator.Value}'", "label" => $"field '{locator.Value}'", "placeholder" => $"field '{locator.Value}'",
        "testid" => $"test id '{locator.Value}'", "text" => $"text '{locator.Value}'", _ => locator.Value,
    };

    private string DescribeCore()
    {
        var target = Words(Locator);
        var shown = Column.Length > 0 ? $"_{Column}_" : Kind == "upload" && BrowserCode.FilesIn(Value).Count > 1 ? string.Join(", ", BrowserCode.FilesIn(Value).Select(f => $"'{f[(f.LastIndexOfAny(['/', '\\']) + 1)..]}'")) : $"'{Value}'";
        return Kind switch
        {
            "dialog" => $"{(Extra == "dismiss" ? "Cancel" : "OK")} the pop-up \"{Value}\"", "drag" => $"Drag {target} to {(To is null ? "…" : Words(To))}", "goto" => $"Open {Value}", "click" => $"Click {target}", "fill" => $"Type {shown} in {target}", "upload" => Column.Length == 0 && BrowserCode.FilesIn(Value).Count > 1 ? $"Upload the files {shown} in {target}" : $"Upload the file {shown} in {target}", "check" => $"Tick {target}", "uncheck" => $"Untick {target}",
            "select" => $"Choose {shown} in {target}", "press" => $"Press {Value} in {target}",
            "expectvisible" => $"Check {target} is visible", "expecthidden" => $"Check {target} is not visible", "expectenabled" => $"Check {target} is enabled", "expectdisabled" => $"Check {target} is disabled",
            "expecteditable" => $"Check {target} is editable", "expectreadonly" => $"Check {target} is read-only", "expectchecked" => $"Check {target} is ticked", "expectunchecked" => $"Check {target} is not ticked",
            "expectempty" => $"Check {target} is empty", "expectvalue" => $"Check {target} has the value {shown}", "expecttext" => $"Check {target} has the text {shown}", "expectcontains" => $"Check {target} contains {shown}",
            "expectattr" => $"Check {target} has {Extra} = {shown}", "expectcolour" => $"Check {target} has a {shown} {(Extra == "color" ? "text colour" : Extra == "border-color" ? "border" : "background")}", "expectcount" => $"Check {(Extra.Length > 0 ? $"'{Extra}' in " : string.Empty)}{target} has {Value} matches", "expectitems" => $"Check the names of {ItemsIn(target)} are {shown}", "expectvalues" => $"Check the values of {ItemsIn(target)} are {shown}", "expectselected" => $"Check the selected of {ItemsIn(target)} is {shown}", "popup" => $"A new tab opened (tab {Value})",
            "waitvisible" => $"Wait until {target} is visible", "waithidden" => $"Wait until {target} is gone", "waiturl" => $"Wait until the address contains {shown}",
            "withinvisible" => $"Check {target}{InFrame} shows up within {Value} ms", "withingone" => $"Check {target}{InFrame} is gone within {Value} ms", "withinidle" => $"Check the network is quiet within {Value} ms",
            "waitidle" => $"Wait until the network is quiet (at most {(Value.Length == 0 ? "5" : Value)} s)", "pause" => $"Pause {(Column.Length > 0 ? $"for the value of column {Column}" : (Value.Length == 0 ? "1000" : Value) + " ms")}", "expecturlis" => $"Check the address is {shown}", "expecttitleis" => $"Check the title is {shown}",
            "note" => $"Note on {target}: {shown}", "manual" => $"Manual check on {target}: {shown}",
            "expectmatch" => $"Check the text of {target} matches /{Value}/", "expectarea" => $"Check the area {Extra.Split('|')[0]} of the page looks like the saved picture '{Value}'", "expectimage" when Locator is not null && Extra.Length == 0 => $"Check {target} looks like the picture '{Value}'", "expectimage" => $"Check the page shows the picture '{Value}' (anywhere, any size, changing values left out)",
            "code" => Value.Replace("\r", " ").Replace("\n", " ") is var flat && System.Text.RegularExpressions.Regex.Replace(flat, @"\s+", " ").Trim() is var one ? (one.Length > 150 ? one[..150] + "…" : one) : Value,
            "seetext" => $"Check the page shows '{Value}'", "seeurl" => $"Check the address contains '{Value}'", "seetitle" => $"Check the title contains '{Value}'",
            _ => Kind,
        };
    }
}

/// <summary>How the browser is started, shared by the recorder and the step: a visible or headless browser, the installed Chrome or Edge when a channel is set, and without the flags that announce "automated browser" to sites.</summary>
public static class BrowserLaunch
{
    /// <summary>
    /// What <c>default</c> (or an empty Browser) means: the browser installed on this computer, Edge first, then Chrome, then the Chromium that Playwright installs. The environment variable
    /// <c>TST_DEFAULT_BROWSER</c> (msedge, chrome, chromium, firefox or webkit) puts another one first. When the browser runs headless (hidden) it is Chrome first, then Edge. Any other value is returned as it is.
    /// </summary>
    public static string ResolveDefault(string? browser, bool headless = false)
    {
        var wanted = (browser ?? string.Empty).Trim().ToLowerInvariant();
        if (wanted.Length > 0 && wanted != "default") return wanted;
        var order = new List<string>();
        if (Environment.GetEnvironmentVariable("TST_DEFAULT_BROWSER")?.Trim().ToLowerInvariant() is { Length: > 0 } preferred) order.Add(preferred);
        // a hidden browser starts Chrome first: a company policy can forbid headless Edge ("Headless mode is disallowed by the system admin"), Chrome is not covered by it
        order.AddRange(headless ? ["chrome", "msedge"] : ["msedge", "chrome"]);
        foreach (var choice in order.Distinct())
            if (choice is "chromium" or "firefox" or "webkit" || IsInstalled(choice)) return choice;
        return "chromium";
    }

    /// <summary>Whether Edge (<c>msedge</c>) or Chrome (<c>chrome</c>) is installed on this computer (in the places the installers use).</summary>
    public static bool IsInstalled(string channel)
    {
        static string Folder(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var paths = channel switch
        {
            "msedge" => new[]
            {
                Path.Combine(Folder(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe"), Path.Combine(Folder(Environment.SpecialFolder.ProgramFiles), "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Edge", "Application", "msedge.exe"),
                "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge", "/opt/microsoft/msedge/msedge", "/usr/bin/microsoft-edge",
            },
            "chrome" => new[]
            {
                Path.Combine(Folder(Environment.SpecialFolder.ProgramFiles), "Google", "Chrome", "Application", "chrome.exe"), Path.Combine(Folder(Environment.SpecialFolder.ProgramFilesX86), "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData), "Google", "Chrome", "Application", "chrome.exe"),
                "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome", "/opt/google/chrome/chrome", "/usr/bin/google-chrome",
            },
            _ => [],
        };
        return paths.Any(File.Exists);
    }

    public static IBrowserType TypeFor(IPlaywright playwright, string browser, bool headless = false) => ResolveDefault(browser, headless) switch { "firefox" => playwright.Firefox, "webkit" => playwright.Webkit, _ => playwright.Chromium };

    /// <summary>True when the page gets a fixed size (Viewport width x height); false when it follows the browser window. "auto": fixed for headless runs and when a size other than the 1280 x 720 default was set, otherwise the window.</summary>
    public static bool FixedViewport(string viewport, bool headless, int width, int height) => viewport.Trim().ToLowerInvariant() switch
    {
        "fixed size" => true,
        "fill the window" => headless,   // headless has no window to fill
        _ => headless || width != 1280 || height != 720,
    };

    public static BrowserTypeLaunchOptions Options(string browser, bool headless, string? channel, bool natural, int slowMoMs = 0, bool maximized = false)
    {
        browser = ResolveDefault(browser, headless);
        // "chrome" and "msedge" in the Browser box mean the browser installed on this computer (Chromium with that channel); a Channel written in the settings wins
        var installed = browser.Trim().ToLowerInvariant() is "chrome" or "msedge" ? browser.Trim().ToLowerInvariant() : null;
        var options = new BrowserTypeLaunchOptions { Headless = headless, Channel = string.IsNullOrWhiteSpace(channel) ? installed : channel.Trim() };
        if (slowMoMs > 0) options.SlowMo = slowMoMs;
        // Chromium refuses to start its sandbox for root (containers, CI agents): run without it there
        if (OperatingSystem.IsLinux() && Environment.UserName == "root") options.ChromiumSandbox = false;
        if (natural && browser.Trim().ToLowerInvariant() is not ("firefox" or "webkit"))
        {
            options.Args = ["--disable-blink-features=AutomationControlled"];
            options.IgnoreDefaultArgs = ["--enable-automation"];
        }
        if (maximized && !headless && browser.Trim().ToLowerInvariant() is not ("firefox" or "webkit")) options.Args = [.. options.Args ?? [], "--start-maximized"];
        AddWindowsSignIn(options, browser, WindowsSignInSites);
        return options;
    }

    /// <summary>The sites every browser of this program may sign in to with the Windows account (setting WindowsSignInSites); a Browser step can name its own.</summary>
    public static string WindowsSignInSites { get; set; } = string.Empty;

    /// <summary>
    /// Windows integrated sign-in (Negotiate/Kerberos, NTLM) for the sites named: Chrome and Edge get <c>--auth-server-allowlist</c>, Firefox its
    /// trusted-sites settings. A browser started by a program does not always count a site as "intranet" the way your own browser does, unless a
    /// company policy says so; this says it.
    /// </summary>
    public static void AddWindowsSignIn(BrowserTypeLaunchOptions options, string browser, string? sites)
    {
        var list = string.Join(",", (sites ?? string.Empty).Split([',', ';', '\n', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (list.Length == 0) return;
        if (ResolveDefault(browser).Trim().ToLowerInvariant() == "firefox")
        {
            var trusted = string.Join(",", list.Split(',').Select(s => s.TrimStart('*')));
            options.FirefoxUserPrefs = new Dictionary<string, object>(options.FirefoxUserPrefs ?? new Dictionary<string, object>()) { ["network.negotiate-auth.trusted-uris"] = trusted, ["network.automatic-ntlm-auth.trusted-uris"] = trusted };
            return;
        }
        options.Args = [.. (options.Args ?? []).Where(a => !a.StartsWith("--auth-server-allowlist=", StringComparison.Ordinal)), "--auth-server-allowlist=" + list];
    }
}

/// <summary>Turns recorded actions into the Playwright C# a Browser step runs. A value taken from a request column becomes <c>Runtime.Text("column")</c>.</summary>
public static class BrowserCode
{
    /// <summary>A CSS selector for the iframe element (or the frame element of an old-style frameset) that holds a frame: by its name, else by the start of its address.</summary>
    public static string FrameSelector(string name, string url)
    {
        if (name.Trim().Length > 0) return $":is(iframe,frame)[name=\"{name.Replace("\"", "\\\"")}\"]";
        var clean = url.Split('?', '#')[0];
        return clean.Length == 0 || clean.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ? ":is(iframe,frame)" : $":is(iframe,frame)[src*=\"{clean[(clean.IndexOf("//", StringComparison.Ordinal) is var i and >= 0 ? i + 2 : 0)..].Replace("\"", "")}\"]";
    }

    public static string Literal(string value)
    {
        var text = new StringBuilder("\"");
        foreach (var c in value)
            text.Append(c switch { '\\' => "\\\\", '"' => "\\\"", '\n' => "\\n", '\r' => "\\r", '\t' => "\\t", _ when c < ' ' => $"\\u{(int)c:x4}", _ => c.ToString() });
        return text.Append('"').ToString();
    }

    /// <summary>The paths of an upload: several files are kept in one value, separated by |.</summary>
    public static IReadOnlyList<string> FilesIn(string value) => value.Split(['|', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>What SetInputFilesAsync gets: one path, a list of paths, or (from a data column) Files(…), which splits the cell at | so a cell can hold several files.</summary>
    private static string FilesCode(RecordedAction a)
    {
        if (a.Column.Trim().Length > 0) return $"Files({ValueOf(a)})";
        var files = FilesIn(a.Value);
        return files.Count > 1 ? "new[] { " + string.Join(", ", files.Select(Literal)) + " }" : Literal(a.Value.Trim());
    }

    private static string ValueOf(RecordedAction a) => a.Column.Trim().Length > 0 ? $"Runtime.Text({Literal(a.Column.Trim())})" : Literal(a.Value);

    /// <summary>True for the recorded checks (expect…, see…): the lines that can report a pass or fail row instead of stopping the script.</summary>
    /// <summary>The checks that compare a value: they can be judged by a response column instead of by the script (the verb the column's header gets).</summary>
    public static string? ColumnVerb(string kind) => kind switch
    {
        _ when IsBoolean(kind) => "eq",
        "expectvalue" or "expecttext" or "expectattr" or "expectcolour" or "expectcount" or "expectitems" or "expectvalues" or "expectselected" or "expecturlis" or "expecttitleis" => "eq",
        "expectcontains" or "seetext" or "seeurl" or "seetitle" => "contains",
        _ => null,
    };

    /// <summary>The yes/no checks (visible, enabled, ticked…): as a response column they report true or false and the column's cell holds the expected one.</summary>
    public static bool IsBoolean(string kind) => kind is "expectvisible" or "expecthidden" or "expectenabled" or "expectdisabled" or "expecteditable" or "expectreadonly" or "expectchecked" or "expectunchecked" or "expectempty";

    /// <summary>What a response column should hold for this check: the recorded value, or true for a yes/no check.</summary>
    public static string ExpectedFor(RecordedAction a) => IsBoolean(a.Kind) ? "true" : a.Value;

    /// <summary>The line that reports what the page shows (instead of checking it) under the name of a response column.</summary>
    private static string CaptureLine(RecordedAction a, string loc, string pv)
    {
        var read = a.Kind switch
        {
            "expectvisible" => $"await {loc}.IsVisibleAsync()",
            "expecthidden" => $"await {loc}.IsHiddenAsync()",
            "expectenabled" => $"await {loc}.IsEnabledAsync()",
            "expectdisabled" => $"await {loc}.IsDisabledAsync()",
            "expecteditable" => $"await {loc}.IsEditableAsync()",
            "expectreadonly" => $"!(await {loc}.IsEditableAsync())",
            "expectchecked" => $"await {loc}.IsCheckedAsync()",
            "expectunchecked" => $"!(await {loc}.IsCheckedAsync())",
            "expectempty" => $"(await {loc}.EvaluateAsync<string>(\"e => ((e.value !== undefined ? e.value : e.textContent) ?? '').trim()\")).Length == 0",
            "expectvalue" => $"await {loc}.InputValueAsync()",
            "expecttext" or "expectcontains" => $"await {loc}.InnerTextAsync()",
            "expectattr" => $"await {loc}.GetAttributeAsync({Literal(a.Extra)})",
            "expectcolour" => $"(await Colour({loc}, {Literal(a.Extra)})).Split(' ')[0]",
            "expectcount" => $"await {(a.Extra.Length > 0 ? $"{loc}.Locator({Literal(a.Extra)})" : loc)}.CountAsync()",
            "expectitems" or "expectvalues" or "expectselected" => $"await Items({loc}, {Literal(a.Extra)}, {Literal(ItemsWhat(a.Kind))})",
            "expecturlis" or "seeurl" => $"{pv}.Url",
            "expecttitleis" or "seetitle" => $"await {pv}.TitleAsync()",
            _ => $"await {pv}.Locator(\"body\").InnerTextAsync()",   // seetext
        };
        // the element comes along so a person watching the run sees what was read next to it (not for the page address or title)
        var element = a.Kind is "expecturlis" or "seeurl" or "expecttitleis" or "seetitle" or "seetext" ? string.Empty : ", " + (a.Kind == "expectcount" && a.Extra.Length > 0 ? loc : loc);
        return $"await Capture({Literal(a.Output.Trim())}, {read}{element});";
    }

    /// <summary>What a list check reads: the names, the values or the selected ones (see <c>BrowserGlobals.Items</c>).</summary>
    private static string ItemsWhat(string kind) => kind switch { "expectvalues" => "values", "expectselected" => "selected", _ => "names" };

    private static int LimitMs(RecordedAction a) => int.TryParse(a.Value, out var ms) && ms > 0 ? ms : 2000;

    public static bool IsCheck(string kind) => kind.StartsWith("expect", StringComparison.Ordinal) || kind.StartsWith("see", StringComparison.Ordinal);

    /// <summary>The line of an action; with <paramref name="checks"/> a check becomes <c>await Check("name", async () =&gt; …)</c>: a failure is a FAIL row in the response and the script goes on.</summary>
    /// <summary>The four numbers of a drag (where in the first element it starts, where in the second it ends, as fractions of their size) as the arguments of <c>Drag</c>; a missing one is the middle.</summary>
    private static string DragSpots(string value)
    {
        // a value up to 1 is a fraction of the element, a bigger one is pixels from its top left corner
        var parts = value.Split(',').Select(p => double.TryParse(p, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? Math.Max(0, d) : 0.5).ToList();
        while (parts.Count < 4) parts.Add(0.5);
        return string.Join(", ", parts.Take(4).Select(d => d.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)));
    }

    public static string Line(RecordedAction a, bool checks)
    {
        // read from a saved script: as long as nothing about it changed, its line stays exactly as it was written (and a changed one keeps the comments above it)
        if (a.Source is { } source)
        {
            var now = Line(a with { Source = null }, source.Checked);
            var code = now == source.Made ? source.Code : now;
            return source.Lead.Length == 0 ? code : source.Lead + Environment.NewLine + code;
        }
        var line = Line(a);
        return checks && IsCheck(a.Kind) && a.Output.Trim().Length == 0 ? $"await Check({Literal(a.Describe())}, async () => {line.TrimEnd(';')}{(a.Locator is { } on ? ", " + on.Code : string.Empty)});" : line;
    }

    public static string Line(RecordedAction a)
    {
        var pv = PageVar(a.Tab);
        var loc = a.Locator?.Code ?? pv + ".Locator(\"body\")";
        if (a.Output.Trim().Length > 0 && ColumnVerb(a.Kind) is not null) return CaptureLine(a, loc, pv);
        return a.Kind switch
        {
            "code" => a.Value,
            "goto" => $"await {pv}.GotoAsync({ValueOf(a)});",
            "dialog" => a.Extra == "dismiss" ? "AnswerDialog(false);" : "AnswerDialog(true);",
            "click" => $"await {loc}.ClickAsync();",
            "drag" => $"await Drag({loc}, {a.To?.Code ?? loc}, {DragSpots(a.Value)});",
            "fill" => $"await {loc}.FillAsync({ValueOf(a)});",
            "upload" => $"await {loc}.SetInputFilesAsync({FilesCode(a)});",
            "check" => $"await {loc}.CheckAsync();",
            "uncheck" => $"await {loc}.UncheckAsync();",
            "select" => $"await {loc}.SelectOptionAsync({ValueOf(a)});",
            "press" => $"await {loc}.PressAsync({Literal(a.Value)});",
            "withinvisible" => $"await Timed({Literal(a.Describe())}, {LimitMs(a)}, async () => await {loc}.WaitForAsync(), {loc});",
            "withingone" => $"await Timed({Literal(a.Describe())}, {LimitMs(a)}, async () => await {loc}.WaitForAsync(new() {{ State = WaitForSelectorState.Hidden }}), {loc});",
            "withinidle" => $"await Timed({Literal(a.Describe())}, {LimitMs(a)}, async () => await {pv}.WaitForLoadStateAsync(LoadState.NetworkIdle));",
            "waitvisible" => $"await {loc}.WaitForAsync();",
            "waithidden" => $"await {loc}.WaitForAsync(new() {{ State = WaitForSelectorState.Hidden }});",
            "waiturl" => $"await {pv}.WaitForURLAsync(new Regex(Regex.Escape({ValueOf(a)})));",
            "waitidle" => $"try {{ await {pv}.WaitForLoadStateAsync(LoadState.NetworkIdle, new() {{ Timeout = {(int.TryParse(a.Value, out var secs) && secs > 0 ? secs : 5) * 1000} }}); }} catch (TimeoutException) {{ }}",
            "pause" => a.Column.Length > 0 ? $"await Task.Delay(int.Parse(Runtime.Text({Literal(a.Column)})));" : $"await Task.Delay({(int.TryParse(a.Value, out var ms) && ms > 0 ? ms : 1000)});",
            "note" => $"await Note({loc}, {ValueOf(a)});",
            "manual" => $"await Manual({loc}, {ValueOf(a)});",
            "expectvisible" => $"await Assertions.Expect({loc}).ToBeVisibleAsync();",
            "expecthidden" => $"await Assertions.Expect({loc}).ToBeHiddenAsync();",
            "expectenabled" => $"await Assertions.Expect({loc}).ToBeEnabledAsync();",
            "expectdisabled" => $"await Assertions.Expect({loc}).ToBeDisabledAsync();",
            "expecteditable" => $"await Assertions.Expect({loc}).ToBeEditableAsync();",
            "expectreadonly" => $"await Assertions.Expect({loc}).ToBeEditableAsync(new() {{ Editable = false }});",
            "expectchecked" => $"await Assertions.Expect({loc}).ToBeCheckedAsync();",
            "expectunchecked" => $"await Assertions.Expect({loc}).ToBeCheckedAsync(new() {{ Checked = false }});",
            "expectempty" => $"await Assertions.Expect({loc}).ToBeEmptyAsync();",
            "expectvalue" => $"await Assertions.Expect({loc}).ToHaveValueAsync({ValueOf(a)});",
            "expecttext" => $"await Assertions.Expect({loc}).ToHaveTextAsync({ValueOf(a)});",
            "expectmatch" => $"await Assertions.Expect({loc}).ToHaveTextAsync(new Regex({ValueOf(a)}));",
            "expectarea" => $"await ExpectArea({pv}, {Literal(a.Value)}, {Literal(a.Extra)});",
            "expectimage" => a.Locator is null ? $"await ExpectImage({pv}, {Literal(a.Value)}, {Literal(a.Extra)});" : $"await ExpectImage({pv}, {Literal(a.Value)}, {Literal(a.Extra)}, {loc});",
            "expectcontains" => $"await Assertions.Expect({loc}).ToContainTextAsync({ValueOf(a)});",
            "expectattr" => $"await Assertions.Expect({loc}).ToHaveAttributeAsync({Literal(a.Extra)}, {ValueOf(a)});",
            "expectcolour" => $"await ExpectColour({loc}, {ValueOf(a)}, {Literal(a.Extra)});",
            "expectcount" => $"await Assertions.Expect({(a.Extra.Length > 0 ? $"{loc}.Locator({Literal(a.Extra)})" : loc)}).ToHaveCountAsync({(int.TryParse(a.Value, out var count) ? count : 0)});",
            "expectitems" or "expectvalues" or "expectselected" => $"await ExpectItems({loc}, {Literal(a.Extra)}, {Literal(ItemsWhat(a.Kind))}, {ValueOf(a)});",
            "expecturlis" => $"await Assertions.Expect({pv}).ToHaveURLAsync({ValueOf(a)});",
            "expecttitleis" => $"await Assertions.Expect({pv}).ToHaveTitleAsync({ValueOf(a)});",
            "seetext" => $"await Assertions.Expect({pv}.GetByText({ValueOf(a)})).ToBeVisibleAsync();",
            "seeurl" => $"await Assertions.Expect({pv}).ToHaveURLAsync(new Regex(Regex.Escape({ValueOf(a)})));",
            "seetitle" => $"await Assertions.Expect({pv}).ToHaveTitleAsync(new Regex(Regex.Escape({ValueOf(a)})));",
            _ => $"// {a.Kind}",
        };
    }

    /// <summary>The variable of a tab in the generated script: <c>page</c> for the first, <c>page2</c>, <c>page3</c>… for tabs and popups that opened later.</summary>
    /// <summary>
    /// Reads a script back into actions, one per top-level statement, so an old recording can be edited: each statement is kept as it is (kind <c>code</c>), nothing is lost
    /// or rewritten; the list can then be reordered, edited, cut, added to, and recorded into.
    /// </summary>
    public static List<RecordedAction> ParseScript(string code)
    {
        var actions = new List<RecordedAction>();
        if (string.IsNullOrWhiteSpace(code)) return actions;
        var (usings, items) = BrowserStepThrough.Split(code);
        foreach (var u in usings.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) actions.Add(new RecordedAction("code", null, u));
        foreach (var item in items) actions.AddRange(ParseStatement(item.Code, actions.Count > 0 ? actions[^1] : null));
        // a comment after the last statement belongs to no statement: it stays as a line of its own
        if (BrowserStepThrough.Ending(code) is { Length: > 0 } ending) actions.Add(new RecordedAction("code", null, ending));
        return actions;
    }

    /// <summary>
    /// One statement of a script as the action(s) it stands for: a line the recorder writes becomes that action again (a click that opened a tab becomes the click and the tab), any other
    /// line stays code. <paramref name="before"/> is the action above it.
    /// </summary>
    public static List<RecordedAction> ParseStatement(string text, RecordedAction? before = null)
    {
        var (withoutChoices, choices) = SplitChoices(text);
        var (withoutName, name) = SplitName(withoutChoices);
        var (statement, wait, retry) = ActionSettings.Split(withoutName);
        if (BrowserScriptReader.Read(statement, out var opened) is { } read)
        {
            var action = Remade(read with { Choices = Structured(choices, read.Locator), Name = name, Wait = wait, Retry = retry });
            List<RecordedAction> both = opened == 0 ? [action] : [action, new RecordedAction("popup", null, opened.ToString(System.Globalization.CultureInfo.InvariantCulture), Tab: action.Tab)];
            // a click that opened a tab is written back around the click: only when that gives the same line
            if (opened == 0 || string.Concat(GenerateMapped(both, action.Source!.Checked).Select(l => l.Code)).Trim() == statement.Trim()) return both;
        }
        else if (BrowserScriptReader.OpenedByItself(statement) is { } tab && before is not { Kind: "click" or "press", Tab: 0 }) return [new RecordedAction("popup", null, tab.ToString(System.Globalization.CultureInfo.InvariantCulture))];
        return [new RecordedAction("code", null, statement, Choices: choices, Name: name, Wait: wait, Retry: retry)];
    }

    /// <summary>What the action writes now counts as what it was read as (its name is part of the title of a check).</summary>
    private static RecordedAction Remade(RecordedAction a) => a with { Source = a.Source! with { Made = Line(a with { Source = null }, a.Source!.Checked) } };

    /// <summary>The saved ways to find an element, as locators again (they are kept in the script as finished expressions).</summary>
    private static IReadOnlyList<LocatorChoice>? Structured(IReadOnlyList<LocatorChoice>? choices, RecordedLocator? own) => own is null ? choices : choices?.Select(c => BrowserScriptReader.Locator(c.Locator.Value) is { } l && Equal(l, own) ? c with { Locator = l } : c).ToList();
    private static bool Equal(RecordedLocator a, RecordedLocator b) => a.Root == b.Root;

    private const string ChoicesMarker = "// tst-choices:";

    /// <summary>The ways to find the element that were saved above a statement (a comment line), and the statement without that line.</summary>
    public static (string Statement, IReadOnlyList<LocatorChoice>? Choices) SplitChoices(string statement)
    {
        var lines = statement.Split('\n').ToList();
        var at = lines.FindIndex(l => l.TrimStart().StartsWith(ChoicesMarker, StringComparison.Ordinal));
        if (at < 0) return (statement, null);
        var json = lines[at].Trim()[ChoicesMarker.Length..];
        lines.RemoveAt(at);
        var rest = string.Join("\n", lines).Trim();
        try
        {
            var found = new List<LocatorChoice>();
            using var doc = JsonDocument.Parse(json);
            foreach (var e in doc.RootElement.EnumerateArray())
                if (e.TryGetProperty("c", out var c) && c.GetString() is { Length: > 0 } expression)
                    found.Add(new LocatorChoice(new RecordedLocator("raw", expression), e.TryGetProperty("l", out var l) ? l.GetString() ?? expression : expression, e.TryGetProperty("n", out var n) && n.TryGetInt32(out var count) ? Math.Max(1, count) : 1));
            return (rest, found.Count > 1 ? found : null);
        }
        catch (JsonException) { return (rest, null); }
    }

    private const string NameMarker = "// tst-name:";

    /// <summary>The name saved above a statement (a comment line), and the statement without that line.</summary>
    public static (string Statement, string Name) SplitName(string statement)
    {
        var lines = statement.Split('\n').ToList();
        var at = lines.FindIndex(l => l.TrimStart().StartsWith(NameMarker, StringComparison.Ordinal));
        if (at < 0) return (statement, string.Empty);
        var name = lines[at].Trim()[NameMarker.Length..].Trim();
        lines.RemoveAt(at);
        return (string.Join("\n", lines).Trim(), name);
    }

    /// <summary>The comment lines above an action's statement: its name and the other ways to find its element (null when there are none).</summary>
    public static string? Comments(RecordedAction a)
    {
        var name = a.Name.Replace('\r', ' ').Replace('\n', ' ').Trim();
        var lines = new List<string>();
        if (name.Length > 0) lines.Add(NameMarker + " " + name);
        if (ChoicesComment(a) is { } choices) lines.Add(choices);
        if (ActionSettings.Line(a.Wait, a.Retry) is { } own) lines.Add(own);   // the action's own wait and retry
        return lines.Count == 0 ? null : string.Join(Environment.NewLine, lines);
    }

    /// <summary>Puts <c>At("name");</c> before every statement that has a name, so a run that fails there says which action it was (not used when stepping: the panel shows the action).</summary>
    public static string WithActionNames(string script)
    {
        if (!script.Contains(NameMarker, StringComparison.Ordinal)) return script;
        foreach (var item in BrowserStepThrough.Split(script).Items)
        {
            var name = SplitName(item.Code).Name;
            if (name.Length > 0) script = script.Replace(item.Code, $"At({Literal(name)});{Environment.NewLine}{item.Code}");
        }
        return script;
    }

    /// <summary>The comment line that saves the ways to find an action's element (so they are still there when the recording is edited later), or null.</summary>
    public static string? ChoicesComment(RecordedAction a)
    {
        if (a.Choices is not { Count: > 1 } choices) return null;
        var expressions = a.Kind == "code"
            ? choices.Select(c => (c.Locator.Value, c.Label, c.Count))
            : a.Locator is { } own ? choices.Select(c => ((c.Locator with { Frames = own.Frames, Tab = own.Tab }).Code, c.Label, c.Count)) : null;
        if (expressions is null) return null;
        var list = expressions.Take(12).Select(x => new { c = x.Item1, l = x.Label, n = x.Count }).ToList();
        return ChoicesMarker + " " + JsonSerializer.Serialize(list, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    /// <summary>
    /// Makes a statement that saved other ways to find its element try them when the chosen one finds nothing: <c>page.Locator("#a").ClickAsync()</c> becomes
    /// <c>await Found(await Pick(page.Locator("#a"), page.GetByRole(…))).ClickAsync()</c>. Only ways that matched exactly one element when recorded and look in the same frame are used, the chosen one always first.
    /// Statements that wait for an element to go away or count elements are left alone (finding nothing is their right answer). Returns the statement unchanged when there is nothing to try.
    /// </summary>
    public static string WithFallbacks(string code)
    {
        if (!code.Contains(ChoicesMarker, StringComparison.Ordinal)) return code;
        var (statement, choices) = SplitChoices(code);
        if (choices is null || statement.Contains("Hidden", StringComparison.Ordinal) || statement.Contains("ToHaveCountAsync", StringComparison.Ordinal) || statement.Contains("CountAsync", StringComparison.Ordinal)) return code;
        var primary = BrowserStepThrough.LocatorExpression(statement);
        if (primary is null || !choices.Any(c => c.Locator.Value == primary && c.Count == 1)) return code;   // changed by hand, or not one element: leave it as it is
        var root = RootOf(primary);
        var others = choices.Where(c => c.Count == 1 && c.Locator.Value != primary && RootOf(c.Locator.Value) == root).Select(c => c.Locator.Value).Distinct().Take(3).ToList();
        // each way with its script text, so the way that had to be used can heal the template
        return others.Count == 0 ? code : statement.Replace(primary, $"Found(await Pick({primary}, {Literal(primary)}, {string.Join(", ", others.Select(o => $"({Literal(o)}, {o})"))}))");
    }

    private static string RootOf(string expression) => System.Text.RegularExpressions.Regex.Match(expression, @"^page\d*(?:\.FrameLocator\((?:""(?:[^""\\]|\\.)*"")\))*").Value;

    /// <summary>The statement with the element found another way: every place the old expression stands is replaced.</summary>
    public static string ApplyChoice(string statement, LocatorChoice choice)
    {
        var current = BrowserStepThrough.LocatorExpression(statement);
        return current is null ? statement : statement.Replace(current, choice.Locator.Value);
    }

    public static string PageVar(int tab) => tab <= 0 ? "page" : "page" + (tab + 1);

    public static string Generate(IEnumerable<RecordedAction> actions, bool checks = false)
    {
        var lines = GenerateMapped(actions, checks);
        return lines.Count == 0 ? "// Nothing recorded yet." : string.Join(Environment.NewLine, lines.Select(l => (l.Comment is null ? string.Empty : l.Comment + Environment.NewLine) + l.Code));
    }

    /// <summary>The actions of a recording cut into steps at its "split" markers: (the name the marker gives, the actions after it); the first part has no name.</summary>
    public static List<(string Name, List<RecordedAction> Actions)> Parts(IEnumerable<RecordedAction> actions)
    {
        var parts = new List<(string Name, List<RecordedAction> Actions)> { (string.Empty, []) };
        foreach (var a in actions)
        {
            if (a.Kind == "split") parts.Add((a.Value, []));
            else parts[^1].Actions.Add(a);
        }
        return parts;
    }

    /// <summary>The script of one part of a recording. A part after the first goes on in the browser the step before left: it starts by taking the tabs (<c>page2</c> …) that were opened there, as far as it uses them.</summary>
    public static string GeneratePart(IReadOnlyList<RecordedAction> actions, bool checks, bool continued)
    {
        var body = Generate(actions, checks);
        if (!continued || actions.Count == 0) return body;
        var defined = actions.Where(a => a.Kind == "popup").Select(a => int.TryParse(a.Value, out var n) ? n : 1).ToHashSet();
        var used = actions.SelectMany(a => new[] { a.Tab, a.Locator?.Tab ?? 0 }).Where(t => t > 0).Distinct().Where(t => !defined.Contains(t)).OrderBy(t => t).ToList();
        if (used.Count == 0) return body;
        return string.Join(Environment.NewLine, used.Select(t => $"var {PageVar(t)} = Tab({t});")) + Environment.NewLine + body;
    }

    /// <summary>The script as statements, each with the number of the action it belongs to (a popup is joined to the click that opened it) and the comment that saves the ways to find its element.</summary>
    public static List<(string Code, int Action, string? Comment)> GenerateMapped(IEnumerable<RecordedAction> actions, bool checks = false)
    {
        var lines = new List<(string Code, int Action, string? Comment)>();
        RecordedAction? previous = null;
        var index = -1;
        foreach (var a in actions)
        {
            index++;
            if (a.Kind == "split") continue;   // where the recording becomes the next step: no line of its own
            if (a.Kind == "popup")
            {
                // the click (or key) that opened the tab waits for it; a tab that opened by itself is picked up by its position
                var tab = PageVar(int.TryParse(a.Value, out var n) ? n : 1);
                if (lines.Count > 0 && previous is { Kind: "click" or "press" } && previous.Tab == a.Tab)
                    lines[^1] = ($"var {tab} = await {PageVar(a.Tab)}.RunAndWaitForPopupAsync(async () => {{ {lines[^1].Code} }});", lines[^1].Action, lines[^1].Comment);
                else lines.Add(($"var {tab} = context.Pages[{a.Value}];", index, null));
            }
            else lines.Add((Line(a, checks), index, Comments(a)));
            if (a.PauseMs > 0) lines.Add(($"await Task.Delay({a.PauseMs});", index, null));   // the pause after this action
            previous = a;
        }
        return lines;
    }

    /// <summary>Reads what the page script reports: <c>{"kind":"click","strategy":"role","role":"button","value":"Login"}</c>.</summary>
    public static RecordedAction? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string Get(string name) => root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? string.Empty : string.Empty;
            var kind = Get("kind");
            if (kind.Length == 0) return null;
            int? index = root.TryGetProperty("index", out var at) && at.ValueKind == JsonValueKind.Number && at.TryGetInt32(out var n) ? n : null;
            var locator = Get("strategy").Length == 0 ? null : new RecordedLocator(Get("strategy"), Get("value"), Get("role").Length == 0 ? null : Get("role"), null, index);
            var choices = new List<LocatorChoice>();
            if (root.TryGetProperty("alts", out var alts) && alts.ValueKind == JsonValueKind.Array)
                foreach (var alt in alts.EnumerateArray())
                {
                    string A(string name) => alt.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? string.Empty : string.Empty;
                    int N(string name) => alt.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var v) ? v : 0;
                    var count = Math.Max(1, N("count"));
                    choices.Add(new LocatorChoice(new RecordedLocator(A("strategy"), A("value"), A("role").Length == 0 ? null : A("role"), null, count > 1 ? N("index") : null), A("label"), count));
                }
            // a password is never written into the script: its value is read from a request column (named password) when the step runs
            int batch = root.TryGetProperty("batch", out var bt) && bt.ValueKind == JsonValueKind.Number && bt.TryGetInt32(out var bn) ? bn : 0;
            return new RecordedAction(kind, locator, Get("secret") == "true" ? string.Empty : Get("text"), Get("secret") == "true" ? "password" : string.Empty, Get("extra"), 0, choices.Count > 1 ? choices : null, Get("output").Trim(), Get("label"), batch, root.TryGetProperty("uid", out var ud) && ud.ValueKind == JsonValueKind.Number && ud.TryGetInt32(out var un) ? un : 0, 0, Get("name").Trim(), Get("tstrategy").Length == 0 ? null : new RecordedLocator(Get("tstrategy"), Get("tvalue"), Get("trole").Length == 0 ? null : Get("trole"), null, root.TryGetProperty("tindex", out var ti) && ti.ValueKind == JsonValueKind.Number && ti.TryGetInt32(out var tix) ? tix : null), Wish: Get("output").Trim().Length == 0 ? null : new ColumnWish(Get("verb"), Get("expected"), Get("everyRow") == "true"));
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>One statement of the replay and the action of the list it belongs to.</summary>
public sealed record ReplayStep(string Code, int Action, int? Wait = null);

/// <summary>How a replay ended: it finished, or it stopped before <see cref="At"/> (the action's number, from 0) because that action failed (<see cref="Error"/>) or the person pressed Stop.</summary>
public sealed record ReplayOutcome(bool Finished, int At, string? Error, bool ByPerson, bool Paused = false);

/// <summary>
/// Opens a visible browser and reports what the person does in it as <see cref="RecordedAction"/>s: clicks, typing, ticking, choosing and Enter. A small script in every page
/// works out the best locator (test id, role and name, label, placeholder, id, then a CSS path).
/// </summary>
public sealed class BrowserRecorder : IAsyncDisposable
{
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private IBrowserContext? _context;
    private string? _lastFill;
    private string? _pendingFile;   // the chosen files, separated by |
    /// <summary>Asks the person which file to upload (the recorder window shows its own file box in place of the browser's, which would not tell the path). Null: cancelled.</summary>
    public Func<bool, Task<IReadOnlyList<string>?>>? AskFile { get; set; }
    private readonly List<IPage> _tabs = [];

    private int TabOf(IPage page) { lock (_tabs) { var i = _tabs.IndexOf(page); return i < 0 ? 0 : i; } }
    private bool _stopping;
    private volatile bool _replaying;

    /// <summary>The browser context while recording (for tests).</summary>
    internal IBrowserContext? Context => _context;

    /// <summary>Reports an action, except while an earlier part of the script is being replayed (that is not new recording).</summary>
    private bool _paused;

    /// <summary>Recording is paused (the person pressed Pause in the toolbar to look at the page without recording what they do) or goes on.</summary>
    public event Action<bool>? PausedChanged;

    /// <summary>True while recording is paused.</summary>
    public bool Paused => _paused;

    private void Emit(RecordedAction action) { if (_paused && action.Kind is not ("pick" or "remove")) return; if (!_replaying || action.Kind == "pick") { _lastActionTick = Environment.TickCount64; Recorded?.Invoke(action); } }

    // ---- address changes the person makes outside the page (typed in the address bar, back, forward)
    /// <summary>Record an address typed in the address bar (and back / forward) as an "Open …" action, in the tab it happened in.</summary>
    public bool RecordAddressChanges { get; set; } = true;
    /// <summary>How long after a recorded action a new address counts as its consequence (a click that loads a page, a redirect) and is not recorded again (ms).</summary>
    public int AddressQuietMs { get; set; } = 2500;
    private long _lastActionTick = Environment.TickCount64;
    private volatile bool _ownNavigation;
    private readonly Dictionary<IPage, string> _lastAddress = [];

    private static string WithoutFragment(string url) { var i = url.IndexOf('#'); return i < 0 ? url : url[..i]; }

    private void HookAddress(IPage page)
    {
        page.FrameNavigated += async (_, frame) =>
        {
            if (frame.ParentFrame is not null) return;
            var url = frame.Url ?? string.Empty;
            if (url.Length == 0 || url.StartsWith("about:", StringComparison.OrdinalIgnoreCase) || url.StartsWith("chrome-error:", StringComparison.OrdinalIgnoreCase)) return;
            string? before; bool seen;
            lock (_lastAddress) { seen = _lastAddress.TryGetValue(page, out before); _lastAddress[page] = url; }
            if (!RecordAddressChanges || _replaying || _ownNavigation) return;
            if (seen && string.Equals(WithoutFragment(before!), WithoutFragment(url), StringComparison.Ordinal)) return;   // only a #fragment or the same address again
            if (Environment.TickCount64 - _lastActionTick < AddressQuietMs) return;   // the result of what was just recorded (a click, a redirect)
            if (!seen && TabOf(page) > 0)
            {
                // the first address of a tab: one a page opened (a link, window.open) is covered by "a new tab opened"; one the person typed into a new tab is recorded
                try { if (await page.OpenerAsync() is not null) return; } catch (PlaywrightException) { return; }
            }
            Emit(new RecordedAction("goto", null, url, Tab: TabOf(page)));
        };
    }

    /// <summary>Raised for each action, on a background thread.</summary>
    public event Action<RecordedAction>? Recorded;
    /// <summary>Raised when the person closes the browser window.</summary>
    public event Action? Closed;

    /// <summary>"chrome" and "msedge" mean the installed browser (Chromium with that channel); anything else is a Playwright browser.</summary>
    public static (string Browser, string? Channel) Resolve(string choice) => BrowserLaunch.ResolveDefault(choice) switch { "chrome" => ("chromium", "chrome"), "msedge" => ("chromium", "msedge"), var other => (other.Length == 0 ? "chromium" : other, null) };

    /// <summary>The action the page script reported, with the chain of iframes (outermost first) it happened in.</summary>
    public static RecordedAction? ActionFromFrame(IFrame? from, string json, Func<IPage, int>? tabOf = null)
    {
        if (BrowserCode.Parse(json) is not { } parsed) return null;
        var tab = from is not null && tabOf is not null ? tabOf(from.Page) : 0;
        if (tab > 0) parsed = parsed with { Tab = tab, Locator = parsed.Locator is { } l ? l with { Tab = tab } : null, To = parsed.To is { } t ? t with { Tab = tab } : null };
        var frames = new List<string>();
        for (var frame = from; frame is { ParentFrame: not null }; frame = frame.ParentFrame) frames.Insert(0, BrowserCode.FrameSelector(frame.Name, frame.Url));
        return frames.Count > 0 && parsed.Locator is { } found ? parsed with { Locator = found with { Frames = frames }, To = parsed.To is { } end ? end with { Frames = frames } : null } : parsed;
    }

    /// <summary>Sets up a browser context for recording: the page script in every page and frame, the report channel, and tracking of new tabs and popup windows.</summary>
    /// <summary>A button or field of the panel in the page was used: the command (<c>retry</c>, <c>skip</c>, <c>stop</c>, <c>recordhere</c>, <c>rest</c>, <c>edit</c>, <c>pickfor</c>, <c>delete</c> …) and its data as JSON.</summary>
    public event Action<string, string>? PanelCommand;

    /// <summary>The replay is about to do the action with this number.</summary>
    public event Action<int>? ReplayAt;

    private string _panelJson = string.Empty;

    /// <summary>
    /// Shows the panel in every open page (and in every page that loads later): the actions with where the replay is, and the buttons that fit. <paramref name="json"/> is what the page script draws
    /// (<c>{"mode":"running|stopped|recording","message":…,"rows":[…]}</c>); an empty text takes the panel away.
    /// </summary>
    public async Task SetPanelAsync(string json)
    {
        _panelJson = json;
        List<IPage> pages; lock (_tabs) pages = [.. _tabs];
        foreach (var page in pages) await PushPanelAsync(page);
    }

    private async Task PushPanelAsync(IPage page)
    {
        if (page.IsClosed) return;
        try { await page.EvaluateAsync("s => { window.__tstPanelState = s; if (window.__tstPanel) window.__tstPanel.set(s); }", _panelJson); }
        catch (Exception ex) when (ex is PlaywrightException or ObjectDisposedException) { }   // a page that is loading or closing gets it when it has loaded
    }

    /// <summary>The person takes over at the action where the replay stopped: recorded actions are kept again; what the replay did so far stays, so the rest can be replayed later.</summary>
    public void TakeOver() => _replaying = false;

    /// <summary>Whether the page asks for a name before each action (the checkbox on the toolbar); a page that opens later starts the same way.</summary>
    public bool NameEach { get; private set; }

    private async Task SetNamingAsync(bool on)
    {
        NameEach = on;
        if (_context is { } context) try { await context.AddInitScriptAsync($"window.__tstNameEach = {(on ? "true" : "false")};"); } catch (Exception ex) when (ex is PlaywrightException or ObjectDisposedException) { }
    }

    public async Task AttachAsync(IBrowserContext context, bool pickOnly = false)
    {
        _context ??= context;
        await context.ExposeBindingAsync("__tstRecord", async (BindingSource source, string json) =>
        {
            if (ActionFromFrame(source.Frame, json, TabOf) is not { } action) return;
            // the name box asked for a name before a click: the page asks for that click now, as the person would make it (the page itself cannot make a click that counts as one)
            if (action.Kind == "performclick")
            {
                var at = action.Value.Split(',');
                if (source.Page is { } clicked && at.Length == 2 && double.TryParse(at[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var cx) && double.TryParse(at[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var cy))
                    _ = Task.Run(async () => { try { await clicked.Mouse.ClickAsync((float)cx, (float)cy); } catch (Exception ex) when (ex is PlaywrightException or ObjectDisposedException) { } });
                return;
            }
            if (action.Kind == "pausemode") { _paused = action.Value == "on"; PausedChanged?.Invoke(_paused); return; }
            if (action.Kind == "upload") { action = action with { Value = _pendingFile ?? string.Empty }; _pendingFile = null; }
            if (action.Kind == "namemode") { await SetNamingAsync(action.Value == "on"); return; }
            if (action.Kind == "panel") { PanelCommand?.Invoke(action.Value, action.Extra); return; }
            // typing then Enter reports the same fill twice (the Enter and the later change): keep one
            var key = action.Kind == "fill" ? BrowserCode.Line(action) : null;
            if (key is not null && key == _lastFill) return;
            if (action.Kind != "press") _lastFill = key;
            Emit(action);
        });
        // pickOnly: the page script only serves to pick a locator (its toolbar stays hidden; the step-through panel starts the picking)
        if (pickOnly) await context.AddInitScriptAsync("window.__tstPickOnly = true;");
        await context.AddInitScriptAsync(RecorderScript);
        // a pop-up (alert, confirm, prompt): OK is pressed for the person and it becomes an action before the click that opened it, where OK can be changed to Cancel
        if (!pickOnly)
            BrowserDialogs.Install(context, (dialog, accepted) =>
            {
                if (_replaying) return;
                var seen = new RecordedAction("dialog", null, dialog.Message, Extra: "accept", Label: dialog.Type);
                _ = Task.Delay(300).ContinueWith(_ => Emit(seen));   // the click that opened it is reported first
            });
        // a link or script that opens a tab or a popup window (also one without an address bar): it is recorded in too, and the script waits for it
        // a page that opens or loads while recording is paused starts paused too (its toolbar shows it)
        void KeepPaused(IPage p) => p.DOMContentLoaded += async (_, loaded) => { if (_paused) { try { await loaded.EvaluateAsync("() => window.__tstHook && window.__tstHook.setMode('pause')"); } catch (PlaywrightException) { } } };
        context.Page += (_, opened) => KeepPaused(opened);
        // a page that wants a file (a "Choose file" button, or a script that clicks the field): the browser's own box would hide the path, so the person is asked here and the file is set in the field
        if (!pickOnly)
            context.Page += (_, opened) => opened.FileChooser += async (_, chooser) =>
            {
                if (_replaying || AskFile is null) return;   // a replay sets the files itself; the browser's box stays closed while this handler exists
                try
                {
                    // the field says whether it takes several files (<input type=file multiple>); then the box lets the person choose several
                    var paths = (await AskFile(chooser.IsMultiple))?.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
                    if (paths is null || paths.Count == 0) return;
                    if (!chooser.IsMultiple && paths.Count > 1) paths = [paths[0]];
                    _pendingFile = string.Join("|", paths);
                    await chooser.SetFilesAsync(paths);
                }
                catch (Exception ex) when (ex is PlaywrightException or ObjectDisposedException or IOException) { _pendingFile = null; }
            };
        context.Page += async (_, opened) =>
        {
            int index;
            lock (_tabs) { _tabs.Add(opened); index = _tabs.Count - 1; }
            if (!pickOnly) { HookAddress(opened); opened.DOMContentLoaded += async (_, p) => { if (_panelJson.Length > 0) await PushPanelAsync(p); }; }
            if (index == 0) return;   // the first page is the start, not a popup
            IPage? opener = null;
            try { opener = await opened.OpenerAsync(); } catch (PlaywrightException) { }
            var from = opener is null ? 0 : TabOf(opener);
            Emit(new RecordedAction("popup", null, index.ToString(), Tab: from));
        };
    }

    /// <summary>
    /// Opens the browser and starts recording. With <paramref name="replay"/> (the script of the actions before the point where recording goes on) the browser first
    /// does those actions, unrecorded, so the page is in the state it had at that point.
    /// </summary>
    public async Task StartAsync(string url, string browserName = "chromium", string? channel = null, string? replay = null)
    {
        var page = await LaunchAsync(browserName, channel);
        if (!string.IsNullOrWhiteSpace(replay)) { await ReplayAsync(_context!, _browser!, page, replay); return; }
        if (url.Trim().Length > 0)
        {
            Emit(new RecordedAction("goto", null, url.Trim()));
            _ownNavigation = true;
            try { await page.GotoAsync(url.Trim()); } finally { _ownNavigation = false; }
            FirstPage = await ReadPageAsync();
        }
    }

    /// <summary>The page as recording began (its menus and headers are left out of the suggested checks).</summary>
    public LocalAi.RecordedPage? FirstPage { get; private set; }

    /// <summary>
    /// The address, title and visible text of the tab used last, with the text of every frame (an old frameset page keeps its content in frames).
    /// Null when the browser is gone. Used for the checks suggested after a recording.
    /// </summary>
    public async Task<LocalAi.RecordedPage?> ReadPageAsync(int maxChars = 20000)
    {
        IPage? page;
        lock (_tabs) page = _tabs.LastOrDefault(p => !p.IsClosed);
        page ??= _replayPage is { IsClosed: false } replayed ? replayed : null;
        if (page is null) return null;
        try
        {
            var text = new System.Text.StringBuilder();
            foreach (var frame in page.Frames)
            {
                try
                {
                    var part = await frame.EvaluateAsync<string>("() => document.body ? document.body.innerText : ''").WaitAsync(TimeSpan.FromSeconds(3));
                    if (!string.IsNullOrWhiteSpace(part)) text.AppendLine(part);
                }
                catch (Exception ex) when (ex is PlaywrightException or TimeoutException) { }   // a frame that is loading or gone
                if (text.Length > maxChars) break;
            }
            return new LocalAi.RecordedPage(page.Url, await page.TitleAsync().WaitAsync(TimeSpan.FromSeconds(3)), text.Length > maxChars ? text.ToString(0, maxChars) : text.ToString());
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException) { return null; }
    }

    /// <summary>Between the actions of a replay (ms): a page needs a moment, as it does when a person clicks.</summary>
    public int ReplayPauseMs { get; set; } = 300;

    private Microsoft.CodeAnalysis.Scripting.ScriptState<object?>? _replayState;
    private Task? _replayRunning;
    private TaskCompletionSource? _replayStop;
    private IPage? _replayPage;

    /// <summary>
    /// Opens the browser and does the actions of <paramref name="steps"/> one after the other, unrecorded, with a pause between them. It stops where an action fails or when
    /// <see cref="StopReplay"/> is called: the outcome says where, and <see cref="ResumeReplayAsync"/> goes on from there (with the action's code changed, say). Recording only begins once the replay has finished.
    /// </summary>
    public async Task<ReplayOutcome> StartAsync(string url, string browserName, string? channel, IReadOnlyList<ReplayStep> steps)
    {
        var page = await LaunchAsync(browserName, channel);
        _replayPage = page;
        if (steps.Count == 0)
        {
            if (url.Trim().Length > 0)
            {
                Emit(new RecordedAction("goto", null, url.Trim()));
                _ownNavigation = true;
                try { await page.GotoAsync(url.Trim()); } finally { _ownNavigation = false; }
                FirstPage = await ReadPageAsync();
            }
            return new ReplayOutcome(true, 0, null, false);
        }
        return await ResumeReplayAsync(steps, 0);
    }

    public void UseBrowser(IBrowser browser, IPage page) { _browser = browser; _replayPage = page; _context ??= page.Context; _diagnostics ??= BrowserDiagnostics.Attach(page.Context); }

    /// <summary>Asks a running replay to stop; it stops before the next action, or at once when the current one is waiting.</summary>
    public void StopReplay() => _replayStop?.TrySetResult();

    /// <summary>Step by step: the replay stops before every action after the one it starts with, and goes on when told (Next).</summary>
    public bool StepByStep { get; set; }

    private BrowserDiagnostics? _diagnostics;

    /// <summary>Saves a snapshot of everything the browser shows now (pages, frames, text, HTML, console, failed requests, screenshots) under <paramref name="root"/>/Logs and returns the folder (empty when there is no browser).</summary>
    public async Task<string> SnapshotAsync(string root, string title, string? note = null)
    {
        if (_context is null || _diagnostics is null) return string.Empty;
        try { return await _diagnostics.CaptureAsync(_context, _replayPage, root, "Recording", title, null, null, note is null ? null : [note], null); }
        catch (Exception ex) when (ex is PlaywrightException or IOException) { return string.Empty; }
    }

    /// <summary>Goes on with the replay from the action numbered <paramref name="fromAction"/> (the statements of earlier actions are not repeated).</summary>
    public async Task<ReplayOutcome> ResumeReplayAsync(IReadOnlyList<ReplayStep> steps, int fromAction)
    {
        if (_context is null || _browser is null || _replayPage is null) throw new InvalidOperationException("The browser is not open.");
        if (_replayRunning is { } before) { try { await before; } catch (Exception) { } }   // an action that was left waiting when Stop came: let it end first
        _replaying = true;
        _replayStop = new TaskCompletionSource();
        _context.SetDefaultTimeout(8000);
        var options = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly)
            .AddReferences(ScriptMetadataReferences.Create(typeof(IPage).Assembly))
            .AddImports("System", "System.Linq", "System.Collections.Generic", "System.Threading.Tasks", "System.Text.RegularExpressions", "LoadTestingTool.Domain", "Microsoft.Playwright");
        var globals = new BrowserGlobals { Runtime = new ScriptRuntime(new LoadTestingTool.Domain.ExecutionContext(), null), page = _replayPage, context = _context, browser = _browser };
        var at = steps.ToList().FindIndex(x => x.Action >= fromAction);
        if (at < 0) at = steps.Count;
        var firstAction = at < steps.Count ? steps[at].Action : -1;
        for (; at < steps.Count; at++)
        {
            if (StepByStep && steps[at].Action != firstAction && (at == 0 || steps[at - 1].Action != steps[at].Action)) return new ReplayOutcome(false, steps[at].Action, null, false, true);
            if (_replayStop.Task.IsCompleted) return new ReplayOutcome(false, steps[at].Action, null, true);
            ReplayAt?.Invoke(steps[at].Action);
            var code = CSharpScriptStepExecutor.ExpandRuntimePlaceholders(steps[at].Code);
            var previous = _replayState;
            var run = previous is null
                ? Microsoft.CodeAnalysis.CSharp.Scripting.CSharpScript.RunAsync<object?>(code, options, globals, typeof(BrowserGlobals))
                : previous.ContinueWithAsync<object?>(code, options);
            _replayRunning = run;
            try
            {
                if (await Task.WhenAny(run, _replayStop.Task) != run) return new ReplayOutcome(false, steps[at].Action, null, true);
                _replayState = await run;
            }
            catch (Exception ex) { return new ReplayOutcome(false, steps[at].Action, string.Join(" ", ex.Message.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l != "Call log:").Take(2)), false); }
            var lastOfAction = at == steps.Count - 1 || steps[at + 1].Action != steps[at].Action;
            var pause = lastOfAction && steps[at].Wait is { } own ? own : ReplayPauseMs;   // the action's own wait replaces the step's pause
            if (pause > 0 && at < steps.Count - 1) await Task.WhenAny(Task.Delay(pause), _replayStop.Task);   // an action's own pause is a line of its own (Task.Delay) and runs with the rest
        }
        _context.SetDefaultTimeout(30000);
        _replayState = null; _replaying = false;
        return new ReplayOutcome(true, steps.Count, null, false);
    }

    private async Task<IPage> LaunchAsync(string browserName, string? channel)
    {
        _playwright = await Playwright.CreateAsync();
        _browser = await BrowserLaunch.TypeFor(_playwright, browserName).LaunchAsync(BrowserLaunch.Options(browserName, false, channel, true));
        _context = await _browser.NewContextAsync(new BrowserNewContextOptions { ViewportSize = ViewportSize.NoViewport });
        await BrowserPopups.WatchAsync(_context);   // a small popup opens big enough to use, as it will when the step runs
        await AttachAsync(_context);
        _diagnostics = BrowserDiagnostics.Attach(_context);
        _browser.Disconnected += (_, _) => { if (!_stopping) Closed?.Invoke(); };
        var page = await _context.NewPageAsync();
        lock (_tabs) { if (!_tabs.Contains(page)) _tabs.Add(page); }
        return page;
    }

    /// <summary>
    /// Tries one recorded action on the page as it is now. Without <paramref name="run"/> it only looks: how many elements the locator finds and what the first one is (nothing on the
    /// page changes). With it the action is done for real (not recorded). The answer is one line for the action list.
    /// </summary>
    public async Task<string> TestAsync(RecordedAction action, bool run)
    {
        if (_context is null) return "Start recording first: the test needs the open browser.";
        IPage? page; lock (_tabs) page = action.Tab >= 0 && action.Tab < _tabs.Count ? _tabs[action.Tab] : _tabs.FirstOrDefault();
        if (page is null || page.IsClosed) return "The page of this action is not open.";
        if (action.Kind == "code") return "A line of script cannot be tried one by one; use ● to go on after it.";
        _replaying = true;
        try
        {
            var options = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly)
                .AddReferences(ScriptMetadataReferences.Create(typeof(IPage).Assembly))
                .AddImports("System", "System.Linq", "System.Collections.Generic", "System.Threading.Tasks", "System.Text.RegularExpressions", "LoadTestingTool.Domain", "Microsoft.Playwright");
            var globals = new BrowserGlobals { Runtime = new ScriptRuntime(new LoadTestingTool.Domain.ExecutionContext(), null), page = page, context = _context, browser = _browser! };
            var here = action with { Tab = 0, Locator = action.Locator is null ? null : action.Locator with { Tab = 0 } };
            if (!run)
            {
                if (here.Locator is null) return "This action has no element to find.";
                var code = $"var l = {(here.Locator with { Index = null }).Code}; var n = await l.CountAsync(); var d = n > 0 ? await l.First.EvaluateAsync<string>(\"e => e.tagName.toLowerCase() + (e.id ? '#' + e.id : '') + ' \\\"' + (e.innerText || e.value || e.title || '').trim().replace(/\\\\s+/g, ' ').slice(0, 40) + '\\\"'\") : \"\"; return n + \"|\" + d;";
                var answer = await Microsoft.CodeAnalysis.CSharp.Scripting.CSharpScript.EvaluateAsync<string>(code, options, globals, typeof(BrowserGlobals));
                var parts = answer.Split('|', 2);
                var count = int.Parse(parts[0]);
                var used = here.Locator.Index is { } at && at > 0 ? $" (number {at + 1} is used)" : string.Empty;
                return count switch
                {
                    0 => "✗ Finds nothing on this page.",
                    1 => $"✓ Finds 1 element: {parts[1]}",
                    _ => $"⚠ Finds {count} elements{used}; the first is {parts[1]}",
                };
            }
            _context.SetDefaultTimeout(5000);
            await Microsoft.CodeAnalysis.CSharp.Scripting.CSharpScript.EvaluateAsync<object?>(BrowserCode.Line(here), options, globals, typeof(BrowserGlobals));
            return "✓ Done.";
        }
        catch (Exception ex) { return "✗ " + (ex.Message.Split('\n')[0].Trim()); }
        finally { _replaying = false; }
    }

    /// <summary>Runs the script of earlier actions in the page, without recording it; one that fails is reported with what failed.</summary>
    public async Task ReplayAsync(IBrowserContext context, IBrowser browser, IPage page, string replay)
    {
        _replaying = true;
        try
        {
            var options = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly)
                .AddReferences(ScriptMetadataReferences.Create(typeof(IPage).Assembly))
                .AddImports("System", "System.Linq", "System.Collections.Generic", "System.Threading.Tasks", "System.Text.RegularExpressions", "LoadTestingTool.Domain", "Microsoft.Playwright");
            var globals = new BrowserGlobals { Runtime = new ScriptRuntime(new LoadTestingTool.Domain.ExecutionContext(), null), page = page, context = context, browser = browser };
            context.SetDefaultTimeout(15000);
            await Microsoft.CodeAnalysis.CSharp.Scripting.CSharpScript.EvaluateAsync<object?>(CSharpScriptStepExecutor.ExpandRuntimePlaceholders(replay), options, globals, typeof(BrowserGlobals));
        }
        catch (Exception ex) { throw new InvalidOperationException("The actions before this point could not be replayed: " + ex.Message, ex); }
        finally { _replaying = false; }
    }

    public async ValueTask DisposeAsync()
    {
        _stopping = true;
        try { if (_browser is not null) await _browser.CloseAsync(); } catch (PlaywrightException) { }
        _playwright?.Dispose();
    }

    /// <summary>Runs in every page and frame of the recorded browser.</summary>
    public const string RecorderScript = """
        (function tstRecorder() {
          // once per document (a frame's first, empty document hands its window to the page that loads into it: the page needs its own instance)
          if (document.__tstRecorderOn) return; document.__tstRecorderOn = true; const myDoc = document;
          // the script can run while a frame still holds its first, empty document, which the page then replaces: an instance whose document has gone starts a new one on the document that is there now
          setInterval(() => { if (document !== myDoc && !document.__tstRecorderOn) tstRecorder(); }, 100);
          // naming: what the person typed in the name box waits (pending) for the action that follows on that element; checkName is the name typed into an assert popup
          let nameEach = !!window.__tstNameEach, pending = null, lastEl = null, checkName = '';
          const related = (a, b) => a === b || a.contains(b) || b.contains(a) || (a.control && a.control === b) || (b.control && b.control === a);
          const send = o => {
            try {
              if (pending && Date.now() - pending.at > 120000) pending = null;
              if (pending && lastEl && !o.name && ['click', 'fill', 'select', 'check', 'uncheck', 'press'].includes(o.kind) && related(pending.el, lastEl)) { o.name = pending.name; if (o.kind !== 'press') pending = null; }
              if (checkName && o.uid && o.kind !== 'remove' && !o.name) o.name = checkName;
              lastEl = null;
              window.__tstRecord(JSON.stringify(o));
            } catch (e) {}
          };
          const clean = t => (t || '').replace(/\s+/g, ' ').trim();
          const roleOf = el => {
            const explicit = el.getAttribute('role'); if (explicit) return explicit;
            const tag = el.tagName.toLowerCase(), type = (el.getAttribute('type') || 'text').toLowerCase();
            if (tag === 'a' && el.hasAttribute('href')) return 'link';
            if (tag === 'button' || (tag === 'input' && ['button','submit','reset'].includes(type))) return 'button';
            if (tag === 'input' && type === 'checkbox') return 'checkbox';
            if (tag === 'input' && type === 'radio') return 'radio';
            if (tag === 'select') return 'combobox';
            if (tag === 'textarea' || (tag === 'input' && !['hidden','file','image','range','color'].includes(type))) return 'textbox';
            if (/^h[1-6]$/.test(tag)) return 'heading';
            return '';
          };
          const labelOf = el => {
            if (el.getAttribute('aria-label')) return clean(el.getAttribute('aria-label'));
            if (el.id) { const l = (el.getRootNode() || document).querySelector('label[for="' + CSS.escape(el.id) + '"]'); if (l) return clean(l.innerText); }
            const wrap = el.closest('label'); if (wrap) return clean(wrap.innerText);
            return '';
          };
          // up to four levels; a path leaves a shadow root through its host (a space, because ">" does not cross it)
          const cssPath = el => {
            let out = '', sep = '';
            for (let n = el, depth = 0; n && n.nodeType === 1 && depth < 4; depth++) {
              const stop = n.id && !/\d{3,}/.test(n.id);
              let part = stop ? '#' + CSS.escape(n.id) : n.tagName.toLowerCase();
              if (!stop) { const same = n.parentElement ? [...n.parentElement.children].filter(c => c.tagName === n.tagName) : []; if (same.length > 1) part += ':nth-of-type(' + (same.indexOf(n) + 1) + ')'; }
              out = part + sep + out;
              if (stop) break;
              if (n.parentElement) { n = n.parentElement; sep = ' > '; }
              else { const r = n.getRootNode(); n = r instanceof ShadowRoot ? r.host : null; sep = ' '; }
            }
            return out;
          };
          let nameMemo = new Map();
          const nameOf = el => { if (nameMemo.has(el)) return nameMemo.get(el); const n = clean(el.getAttribute('aria-label') || labelOf(el) || el.innerText || el.value || el.title); nameMemo.set(el, n); return n; };
          const testAttr = el => { for (const attr of ['data-testid','data-test','data-qa','data-cy']) { const v = el.getAttribute(attr); if (v) return { attr, v }; } return null; };
          // the page and every open shadow root in it: locators of the recorded script look through open shadow roots too
          // (what was found is kept for the moment a locator is worked out: a big page would otherwise be scanned again for every candidate)
          let rootsMemo = null;
          const roots = () => { if (rootsMemo) return rootsMemo; const out = [document]; for (let i = 0; i < out.length; i++) for (const e of out[i].querySelectorAll('*')) if (e.shadowRoot) out.push(e.shadowRoot); rootsMemo = out; setTimeout(() => { rootsMemo = null; nameMemo = new Map(); }, 0); return out; };
          const all = sel => roots().flatMap(r => [...r.querySelectorAll(sel)]);
          // every element the candidate would find, so a name that appears twice gets a position
          const found = c => {
            try {
              // "a part inside the node that has this title" (the way a node of a diagram editor is found when its ids are new at every start); Playwright reads the same selector at replay
              const owned = c.strategy === 'css' && /^(.*?):has\(:text-is\("((?:[^"\\]|\\.)*)"\)\) (.+)$/.exec(c.value);
              if (owned) { const t = owned[2].replace(/\\(.)/g, '$1'); return all(owned[1]).filter(o => [...o.querySelectorAll('*')].some(n => n.children.length === 0 && clean(n.textContent) === t)).flatMap(o => [...o.querySelectorAll(owned[3])]); }
              if (c.strategy === 'testid') return all('[data-testid],[data-test],[data-qa],[data-cy]').filter(e => (testAttr(e) || {}).v === c.value);
              if (c.strategy === 'role') return all('a,button,input,select,textarea,h1,h2,h3,h4,h5,h6,[role]').filter(e => roleOf(e) === c.role && nameOf(e) === c.value);
              if (c.strategy === 'label') return all('input,select,textarea').filter(e => labelOf(e) === c.value);
              if (c.strategy === 'placeholder') return all('[placeholder]').filter(e => e.placeholder === c.value);
              if (c.strategy === 'text') return all('body *').filter(e => e.children.length === 0 && clean(e.innerText) === c.value);
              return all(c.value);
            } catch (e) { return []; }
          };
          // a value that looks made up by a framework or a build (a run of digits, a hash, a uuid, :r1:, css-1x9f3a): it changes with the next release, so it is not trusted
          const generated = v => /\d{3,}/.test(v) || /^[0-9a-f]{8}-[0-9a-f]{4}-/i.test(v) || /^:[a-z0-9]+:$/i.test(v) || /^(css|sc|jss|mui|radix|ember|ext-gen|j_id|yui_)[-_]?[a-z0-9]{4,}/i.test(v) || /(?:^|[-_])(?=[a-z0-9]{6,}(?:$|[-_]))(?=[a-z0-9]*[a-z]\d[a-z])[a-z0-9]+/i.test(v);
          // what tells this element apart by an attribute that is meant to stay (a field's name, an aria-label, a data-* of the application), as css; the unique ones win later
          // the attributes of an element that say which one it is (name, aria-label, data-* such as a node id and a handle id), as [name, value]
          const identAttrs = el => {
            const names = ['name', 'aria-label', 'formcontrolname', ...[...el.attributes].map(a => a.name).filter(n => n.startsWith('data-') && !['data-testid', 'data-test', 'data-qa', 'data-cy'].includes(n) && !/(reactid|reactroot|radix|state|index|key|rowid|selected|dragging|hover|active|focus)/.test(n))];
            const out = [];
            for (const n of names) { const v = el.getAttribute(n); if (!v || v.length > 60 || generated(v)) continue; out.push([n, v]); }
            return out;
          };
          const attrSel = ([n, v]) => '[' + n + '="' + v.replace(/\\/g, '\\\\').replace(/"/g, '\\"') + '"]';
          const stableAttrs = el => {
            const tag = el.tagName.toLowerCase();
            return identAttrs(el).map(a => ({ strategy: 'css', value: tag + attrSel(a) }));
          };
          const locate = el => {
            const role = roleOf(el);
            const candidates = [];
            const t = testAttr(el); if (t) candidates.push({ strategy: 'testid', value: t.v });
            // a stable id comes first (one that looks generated is left for later, or never)
            if (el.id && !generated(el.id)) candidates.push({ strategy: 'css', value: '#' + CSS.escape(el.id) });
            // the name a button or link shows is the best way to find it, unless it changes by itself (a counter, a date, a long text): then an attribute that stays is tried first
            let nameLate = null;
            if (['button','link','heading','checkbox','radio'].includes(role)) {
              const name = nameOf(el);
              if (name && name.length <= 80) { const c = { strategy: 'role', role, value: name }; if (/\d/.test(name) && stableAttrs(el).length > 0) nameLate = c; else candidates.push(c); }
            }
            if (['textbox','combobox','checkbox','radio'].includes(role)) {
              const label = labelOf(el); if (label) candidates.push({ strategy: 'label', value: label });
              if (el.placeholder) candidates.push({ strategy: 'placeholder', value: el.placeholder });
            }
            for (const c of stableAttrs(el)) candidates.push(c);
            // a connection point of a node editor looks like every other one: all its identifying attributes together (node id + handle id), then the same inside the node that owns it
            // (these come before the position in the page, which changes when the editor reorders its nodes)
            {
              const tag = el.tagName.toLowerCase(), ia = identAttrs(el), classes = [...el.classList].filter(c => c.length <= 40 && !/\d{3,}/.test(c)).slice(0, 2);
              if (ia.length > 1) candidates.push({ strategy: 'css', value: tag + ia.map(attrSel).join('') });
              const mine = ia.length > 0 ? ia.map(attrSel).join('') : classes.map(c => '.' + CSS.escape(c)).join('');
              let owners = 0;
              for (let up = el.parentElement, depth = 0; up && up !== document.body && up !== document.documentElement && depth < 10 && owners < 3; up = up.parentElement, depth++) {
                const ua = identAttrs(up), anchor = up.id && !generated(up.id) ? '#' + CSS.escape(up.id) : ua.length ? attrSel(ua[0]) : null;
                if (!anchor) continue;
                owners++;
                if (mine) candidates.push({ strategy: 'css', value: anchor + ' ' + tag + mine });
              }
            }
            // a node of a diagram editor whose ids are new at every start (Blazor.Diagrams gives every node and port a new GUID): the node is found by the title it shows, the part (a port) by its classes inside it
            {
              const tag = el.tagName.toLowerCase();
              const cls = n => [...n.classList].filter(c => c.length <= 40 && !/\d{3,}/.test(c) && !/^(selected|active|hover|hovered|focus|focused|dragging|locked|disabled|has-|is-)/i.test(c)).slice(0, 3).map(c => '.' + CSS.escape(c)).join('');
              const mine = cls(el);
              if (mine) {
                for (let up = el.parentElement, depth = 0; up && up !== document.body && up !== document.documentElement && depth < 6; up = up.parentElement, depth++) {
                  const r = up.getBoundingClientRect(); if (r.width > 700 || r.height > 700) break;
                  const leaf = [...up.querySelectorAll('*')].find(n => n !== el && n.children.length === 0 && clean(n.textContent).length > 0 && clean(n.textContent).length <= 40);
                  const ocls = cls(up); if (!leaf || !ocls) continue;
                  candidates.push({ strategy: 'css', value: up.tagName.toLowerCase() + ocls + ':has(:text-is(' + JSON.stringify(clean(leaf.textContent)) + ')) ' + tag + mine });
                  break;
                }
              }
            }
            if (nameLate) candidates.push(nameLate);
            if (!role) { const text = clean(el.innerText); if (text && text.length <= 60 && el.children.length === 0) candidates.push({ strategy: 'text', value: text }); }
            candidates.push({ strategy: 'css', value: cssPath(el) });
            let fallback = null;
            for (const c of candidates) {
              const list = found(c);
              if (list.length === 1 && list[0] === el) return c;
              if (!fallback && list.length > 1 && list.includes(el)) fallback = { ...c, index: list.indexOf(el) };
            }
            return fallback || candidates[candidates.length - 1];
          };
          // every way to find this element that works, with how many elements on the page each one matches: the person can pick the attribute to use
          const alternatives = el => {
            const out = [], seen = new Set(), tag = el.tagName.toLowerCase();
            const q = v => '"' + String(v).replace(/\\/g, '\\\\').replace(/"/g, '\\"') + '"';
            const add = (label, c) => {
              const key = c.strategy + '|' + (c.role || '') + '|' + c.value; if (seen.has(key)) return; seen.add(key);
              const list = found(c); if (!list.includes(el)) return;
              out.push({ label, strategy: c.strategy, role: c.role || '', value: c.value, count: list.length, index: list.indexOf(el) });
            };
            const t = testAttr(el); if (t) add(t.attr + ' = ' + t.v, { strategy: 'testid', value: t.v });
            if (el.id) add('id = ' + el.id, { strategy: 'css', value: '#' + CSS.escape(el.id) });
            const role = roleOf(el);
            if (role) { const n = nameOf(el); if (n && n.length <= 80) add('role ' + role + ' named "' + n + '"', { strategy: 'role', role, value: n }); }
            if (['INPUT', 'SELECT', 'TEXTAREA'].includes(el.tagName)) { const l = labelOf(el); if (l) add('label "' + l + '"', { strategy: 'label', value: l }); }
            if (el.placeholder) add('placeholder "' + el.placeholder + '"', { strategy: 'placeholder', value: el.placeholder });
            const type = (el.getAttribute('type') || '').toLowerCase();
            // every attribute that can tell elements apart (also onclick, src, action …), not the ones that only style or lay out
            const skip = ['style', 'class', 'value', 'tabindex', 'width', 'height', 'border', 'align', 'valign', 'bgcolor', 'nowrap', 'colspan', 'rowspan', 'cellpadding', 'cellspacing', 'checked', 'selected', 'disabled', 'readonly', 'autofocus', 'draggable', 'spellcheck', 'hidden', 'size', 'maxlength', 'autocomplete'];
            const names = [...el.attributes].map(a => a.name).filter(n => !skip.includes(n) || (n === 'value' && ['button', 'submit', 'reset', 'checkbox', 'radio'].includes(type)));
            for (const n of names) {
              const v = el.getAttribute(n); if (!v || v.length > 120) continue;
              if (n === 'id') add('id = ' + v, { strategy: 'css', value: '#' + CSS.escape(v) });
              else add(n + ' = ' + v, { strategy: 'css', value: tag + '[' + n + '=' + q(v) + ']' });
            }
            const stable = names.filter(n => ['name', 'type', 'title', 'alt', 'aria-label', 'href', 'role', 'placeholder', 'onclick'].includes(n) && el.getAttribute(n) && el.getAttribute(n).length <= 80);
            if (stable.length > 1) add(stable.join(' + '), { strategy: 'css', value: tag + stable.map(n => '[' + n + '=' + q(el.getAttribute(n)) + ']').join('') });
            const classes = [...el.classList].filter(c => c.length <= 40 && !/\d{3,}/.test(c));
            if (classes.length > 1) add('class .' + classes.join('.'), { strategy: 'css', value: tag + classes.map(c => '.' + CSS.escape(c)).join('') });
            for (const c of classes.slice(0, 3)) add('class .' + c, { strategy: 'css', value: tag + '.' + CSS.escape(c) });
            if (!role) { const text = clean(el.innerText); if (text && text.length <= 60 && el.children.length === 0) add('text "' + text + '"', { strategy: 'text', value: text }); }
            // inside a container: the nearest ancestors that can be found by themselves (a stable id, a test attribute, a name), then this element's own tag, class or attribute below it
            const ident = identAttrs(el);
            if (ident.length > 1) add(ident.map(a => a[0]).join(' + ') + ' (' + ident.map(a => a[1]).join(', ') + ')', { strategy: 'css', value: tag + ident.map(attrSel).join('') });
            const own = [...ident.map(a => [a[0] + ' = ' + a[1], tag + attrSel(a)]), ...stable.map(n => [n + ' = ' + el.getAttribute(n), tag + '[' + n + '=' + q(el.getAttribute(n)) + ']']), ...classes.slice(0, 2).map(c => ['class .' + c, tag + '.' + CSS.escape(c)])];
            let up = el.parentElement, depth = 0;
            while (up && up !== document.documentElement && depth < 8 && out.length < 60) {
              depth++;
              const anchors = [];
              if (up.id && !/\d{3,}/.test(up.id)) anchors.push(['#' + up.id, '#' + CSS.escape(up.id)]);
              const ut = testAttr(up); if (ut) anchors.push([ut.attr + ' ' + ut.v, '[' + ut.attr + '=' + q(ut.v) + ']']);
              const un = up.getAttribute('name'); if (un && !up.id) anchors.push(['name ' + un, up.tagName.toLowerCase() + '[name=' + q(un) + ']']);
              for (const a of identAttrs(up).filter(a => a[0] !== 'name').slice(0, 2)) anchors.push([a[0] + ' ' + a[1], attrSel(a)]);
              for (const [name, sel] of anchors) {
                add('inside ' + name + ': ' + tag, { strategy: 'css', value: sel + ' ' + tag });
                for (const [what, part] of own) add('inside ' + name + ': ' + what, { strategy: 'css', value: sel + ' ' + part });
                if (el.parentElement === up) add('directly inside ' + name + ': ' + tag, { strategy: 'css', value: sel + ' > ' + tag });
              }
              up = up.parentElement;
            }
            add('position in the page (CSS path)', { strategy: 'css', value: cssPath(el) });
            return out.sort((a, b) => (a.count === 1 ? 0 : 1) - (b.count === 1 ? 0 : 1) || a.count - b.count).slice(0, 30);
          };
          const withAlts = el => { lastEl = el; return { ...locate(el), alts: alternatives(el) }; };
          // ---- assert toolbar: Record / Assert / Pick locator / Page, shown in the top page; the frames follow its mode through messages
          const IS_TOP = window.top === window;
          let mode = 'record', ui = null, hotEl = null, popOpen = false;
          // an old frameset page cannot draw anything of its own: then the biggest frame of the set carries the toolbar (it tells the top its size, the top answers which frame is the one)
          let barHere = false, framesetTop = false, barWinner = null, barArea = 0;
          // the top page carries the bar and the popups, floating over every frame (a frameset that cannot draw falls back to the biggest frame)
          let topHosting = false, topFailed = false, remoteId = null; const remote = {};
          const toTop = m => { if (m === 'naming-toggle' && IS_TOP) { setNaming(!nameEach); return; } if (IS_TOP) setMode(m); else { try { window.top.postMessage({ __tst: 'setmode', mode: m }, '*'); } catch (e) {} } };
          const mk = (tag, css, text) => { const n = document.createElement(tag); if (css) n.style.cssText = css; if (text !== undefined) n.textContent = text; return n; };
          const kids = () => [...document.querySelectorAll('iframe,frame')].map(f => f.contentWindow).filter(Boolean);
          // only one element is framed at a time, whichever frame of the page the mouse is in: the others are told; while a check popup is open for one frame, the rest draw nothing
          const myId = Math.random().toString(36).slice(2); let otherPop = false;
          const tellHot = pop => { const m = { __tst: 'hot', id: myId, pop }; if (IS_TOP) onHot(m); else { try { window.top.postMessage(m, '*'); } catch (e) {} } };
          const onHot = m => {
            if (m.id !== myId) { if (m.pop !== false) { if (m.pop) { popOpen = false; remoteId = null; } if (!popOpen) hideBox(); } if (m.pop !== undefined) otherPop = m.pop; }
            else if (m.pop !== undefined) otherPop = false;
            kids().forEach(w => { try { w.postMessage(m, '*'); } catch (e) {} });
          };
          // the response columns the step has (null: there is no workbook, so a check cannot go to a column)
          let colsNow = null;
          const setCols = c => { colsNow = c; if (!topHosting) kids().forEach(w => { try { w.postMessage({ __tst: 'cols', cols: c }, '*'); } catch (e) {} }); };
          const hideBox = () => { if (ui) { ui.box.style.display = 'none'; ui.tag.style.display = 'none'; } hotEl = null; };
          const closePop = () => { if (popOpen) tellHot(false); if (ui) ui.pop.style.display = 'none'; popOpen = false; if (remoteId) { remoteId = null; try { window.parent.postMessage({ __tst: 'popclose' }, '*'); } catch (e) {} } };
          const syncBar = () => { if (ui && ui.nameButton) { ui.nameButton.style.background = nameEach ? '#81c995' : 'transparent'; ui.nameButton.style.color = nameEach ? '#202124' : '#e8eaed'; } if (ui && ui.buttons) for (const [m, b] of Object.entries(ui.buttons)) { b.style.background = m === mode ? '#8ab4f8' : 'transparent'; b.style.color = m === mode ? '#202124' : '#e8eaed'; } };
          const setNaming = on => { nameEach = on; syncBar(); send({ kind: 'namemode', text: on ? 'on' : 'off' }); kids().forEach(w => { try { w.postMessage({ __tst: 'naming', on }, '*'); } catch (e) {} }); };
          const setMode = m => { const was = mode; mode = m; if ((m === 'pause') !== (was === 'pause') && IS_TOP) send({ kind: 'pausemode', text: m === 'pause' ? 'on' : 'off' }); closePop(); endArea(); hideBox(); otherPop = false; syncBar(); kids().forEach(w => { try { w.postMessage({ __tst: 'mode', mode: m }, '*'); } catch (e) {} }); };
          const finish = () => { if (IS_TOP) setMode('record'); else { try { window.top.postMessage({ __tst: 'done' }, '*'); } catch (e) {} } };
          window.addEventListener('message', e => {
            if (document !== myDoc) return;   // (an instance of a document the window has left)
            const d = e.data; if (!d || typeof d !== 'object' || !d.__tst) return;
            if (d.__tst === 'naming' && e.source === window.parent) { nameEach = !!d.on; kids().forEach(w => { try { w.postMessage({ __tst: 'naming', on: nameEach }, '*'); } catch (e) {} }); }
            else if (d.__tst === 'mode' && e.source === window.parent) setMode(d.mode);
            else if (d.__tst === 'hot' && (IS_TOP || e.source === window.parent)) onHot(d);
            else if (d.__tst === 'cols' && e.source === window.parent) setCols(d.cols);
            else if (d.__tst === 'done' && IS_TOP) setMode('record');
            else if (d.__tst === 'setmode' && IS_TOP) setMode(d.mode);
            else if (d.__tst === 'tophost' && e.source === window.parent) { topHosting = !!d.on; kids().forEach(w => { try { w.postMessage(d, '*'); } catch (x) {} }); }
            else if (d.__tst === 'pop') {
              // a popup asked for by a frame: it goes up, with the frame's place added, and is drawn by the top page
              const f = [...document.querySelectorAll('iframe,frame')].find(x => x.contentWindow === e.source); if (!f) return;
              const fr = f.getBoundingClientRect(), r = d.rect ? { left: d.rect.left + fr.left + f.clientLeft, top: d.rect.top + fr.top + f.clientTop, right: d.rect.right + fr.left + f.clientLeft, bottom: d.rect.bottom + fr.top + f.clientTop } : null;
              remote[d.id] = e.source;
              if (IS_TOP) { if (ensureUi()) { renderSpec(d.spec, a => { try { e.source.postMessage({ __tst: 'popans', id: d.id, a }, '*'); } catch (x) {} }); placePop(r); } }
              else { try { window.parent.postMessage({ __tst: 'pop', id: d.id, spec: d.spec, rect: r }, '*'); } catch (x) {} }
            }
            else if (d.__tst === 'popans' && e.source === window.parent) { const t = remote[d.id]; if (typeof t === 'function') t(d.a); else if (t) { try { t.postMessage(d, '*'); } catch (x) {} } }
            else if (d.__tst === 'popclose') { if (IS_TOP) { if (ui) ui.pop.style.display = 'none'; popOpen = false; } else { try { window.parent.postMessage(d, '*'); } catch (x) {} } }
            else if (d.__tst === 'area' && IS_TOP && framesetTop && !topHosting) {
              if (d.area >= barArea || e.source === barWinner) { barWinner = e.source; barArea = d.area; try { e.source.postMessage({ __tst: 'bar', on: true }, '*'); } catch (x) {} }
            }
            else if (d.__tst === 'bar' && e.source === window.top && !IS_TOP && d.on) { barHere = true; ensureUi(); buildBar(); }
            else if (d.__tst === 'hello') { try { e.source.postMessage({ __tst: 'mode', mode }, '*'); e.source.postMessage({ __tst: 'tophost', on: topHosting }, '*'); if (!topHosting) e.source.postMessage({ __tst: 'cols', cols: colsNow }, '*'); } catch (x) {} }
          }, true);
          if (!IS_TOP) { try { window.parent.postMessage({ __tst: 'hello' }, '*'); } catch (e) {} }
          const setTop = on => { topHosting = on; kids().forEach(w => { try { w.postMessage({ __tst: 'tophost', on }, '*'); } catch (x) {} }); };
          // a frameset page: does a floating bar really show on it (is it what the mouse would hit)? If not, the biggest frame carries it as before
          const verifyTop = () => {
            if (topHosting || topFailed || !framesetTop) return;
            try {
              if (!ensureUi() || !ui.bar) return;
              const r = ui.bar.getBoundingClientRect(); if (r.width < 10) return;
              const hit = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
              if (hit === ui.host) setTop(true); else { topFailed = true; ui.bar.style.display = 'none'; }
            } catch (e) {}   // (too early: the next announcement tries again)
          };
          const announce = () => {
            if (IS_TOP) {
              if (document.body && document.body.tagName === 'FRAMESET') { framesetTop = true; verifyTop(); }
              else if (!topHosting) setTop(true);
              return;
            }
            if (document.body && document.body.tagName === 'BODY' && !window.__tstPickOnly) { try { window.top.postMessage({ __tst: 'area', area: innerWidth * innerHeight }, '*'); } catch (e) {} }
          };
          const announceLater = () => { announce(); setTimeout(announce, 300); setTimeout(announce, 1200); };
          if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', announceLater, true); else announceLater();
          // a floating piece of the toolbar or a popup is moved by its handle; a cover over the page keeps the mouse while it passes over frames
          const drag = (node, handle) => {
            handle.onmousedown = e => {
              if (e.button) return; e.preventDefault(); e.stopPropagation();
              const r = node.getBoundingClientRect(), dx = e.clientX - r.left, dy = e.clientY - r.top;
              node.style.transform = 'none'; node.style.right = ''; node.style.bottom = ''; node.style.left = r.left + 'px'; node.style.top = r.top + 'px';
              const cover = mk('div', 'position:fixed;left:0;top:0;width:100vw;height:100vh;cursor:move;z-index:1'); ui.root.append(cover);
              cover.onmousemove = ev => { node.style.left = Math.max(0, Math.min(innerWidth - 40, ev.clientX - dx)) + 'px'; node.style.top = Math.max(0, Math.min(innerHeight - 24, ev.clientY - dy)) + 'px'; };
              cover.onmouseup = () => cover.remove();
            };
          };
          const ensureUi = () => {
            if (ui) { if (!ui.host.isConnected && document.documentElement) document.documentElement.appendChild(ui.host); return ui; }
            if (!document.documentElement) return null;
            const host = mk('div', 'all:initial;position:fixed;top:0;left:0;width:0;height:0;z-index:2147483647');
            const root = host.attachShadow({ mode: 'closed' });
            const font = 'font:12px/1.4 system-ui,Segoe UI,sans-serif;';
            const box = mk('div', 'position:fixed;display:none;pointer-events:none;border:2px solid #2a6df4;background:rgba(42,109,244,.10);border-radius:3px;box-sizing:border-box');
            const tag = mk('div', 'position:fixed;display:none;pointer-events:none;background:#2a6df4;color:#fff;padding:1px 6px;border-radius:3px;white-space:nowrap;' + font);
            const pop = mk('div', 'position:fixed;display:none;background:#fff;color:#1a1a1a;border:1px solid #c9c9c9;border-radius:8px;padding:8px;min-width:260px;max-width:420px;box-shadow:0 4px 16px rgba(0,0,0,.25);' + font);
            root.append(box, tag, pop);
            ui = { host, box, tag, pop, buttons: null, bar: null, root };
            if (IS_TOP || barHere) buildBar();
            document.documentElement.appendChild(host);
            return ui;
          };
          const buildBar = () => {
            if (!ui || ui.bar) return;
            const root = ui.root, font = 'font:12px/1.4 system-ui,Segoe UI,sans-serif;';
            {
              const bar = mk('div', 'position:fixed;top:8px;left:50%;transform:translateX(-50%);display:flex;flex-wrap:wrap;max-width:calc(100vw - 16px);box-sizing:border-box;gap:2px;align-items:center;background:#202124;border-radius:20px;padding:4px;box-shadow:0 2px 10px rgba(0,0,0,.35);' + font);
              const grip = mk('div', 'cursor:move;color:#9aa0a6;padding:5px 6px;user-select:none', '⠿'); grip.title = 'Drag the toolbar anywhere'; bar.append(grip); drag(bar, grip);
              ui.buttons = {};
              const item = (m, label) => { const b = mk('div', 'cursor:pointer;color:#e8eaed;padding:5px 10px;border-radius:16px;user-select:none;white-space:nowrap', label); b.onclick = () => { if (m === 'page') { toTop('record'); showPagePop(); } else toTop(m); }; if (m !== 'page') ui.buttons[m] = b; bar.append(b); return b; };
              item('record', '● Record'); item('pause', '⏸ Pause'); item('assert', '✓ Assert'); item('wait', '⏱ Wait'); item('pick', '⌖ Pick locator'); item('page', '🌐 Page');
              const nameBtn = mk('div', 'cursor:pointer;padding:5px 10px;border-radius:16px;user-select:none;white-space:nowrap', '✎ Name each'); nameBtn.title = 'Ask for a name before each action (the click happens after you press Save)';
              nameBtn.onclick = () => toTop('naming-toggle'); ui.nameButton = nameBtn; bar.append(nameBtn);
              const flip = mk('div', 'cursor:pointer;color:#9aa0a6;padding:5px 8px;border-radius:16px;user-select:none', '⇅'); flip.title = 'Move the toolbar to the other edge';
              flip.onclick = () => { if (bar.style.top) { bar.style.top = ''; bar.style.bottom = '8px'; } else { bar.style.bottom = ''; bar.style.top = '8px'; } };
              bar.append(flip); root.append(bar); ui.bar = bar;
              if (window.__tstPickOnly) bar.style.display = 'none';
              syncBar();
            }
          };
          // the panel of the replay (Edit recording): the actions with where the replay is, and what can be done now; the recorder window shows the same list and drives the same replay
          let panelState = null, panelEl = null, panelEdit = -1, panelCollapsed = false;
          let deleteRestArmed = false;
          const panelCmd = (cmd, arg) => send({ kind: 'panel', text: cmd, extra: arg === undefined ? '' : JSON.stringify(arg) });
          const panelIcon = { done: ['✓', '#188038'], current: ['▶', '#1a73e8'], failed: ['✗', '#d93025'], stopped: ['■', '#e37400'], pending: ['○', '#9aa0a6'] };
          const renderPanel = () => {
            if (!IS_TOP) return;
            if (!panelState) { if (panelEl) panelEl.style.display = 'none'; return; }
            if (!ensureUi()) { setTimeout(renderPanel, 50); return; }
            const s = panelState, font = 'font:12px/1.4 system-ui,Segoe UI,sans-serif;';
            const btn = (label, bg, fn, title) => { const b = mk('div', 'cursor:pointer;padding:4px 10px;border-radius:14px;user-select:none;white-space:nowrap;color:#fff;background:' + bg, label); if (title) b.title = title; b.onclick = fn; return b; };
            if (!panelEl) { panelEl = mk('div', 'position:fixed;right:8px;bottom:8px;width:380px;max-width:calc(100vw - 16px);max-height:70vh;display:flex;flex-direction:column;background:#fff;color:#1a1a1a;border:1px solid #c9c9c9;border-radius:10px;box-shadow:0 2px 12px rgba(0,0,0,.3);' + font); ui.root.append(panelEl); }
            panelEl.style.display = 'flex'; panelEl.textContent = '';
            const head = mk('div', 'display:flex;align-items:center;gap:6px;padding:6px 10px;background:#202124;color:#e8eaed;border-radius:9px 9px 0 0;cursor:move;user-select:none;flex:none');
            const fold = mk('span', 'cursor:pointer;padding:0 4px', panelCollapsed ? '▸' : '▾'); fold.title = 'Fold the panel';
            fold.onmousedown = ev => ev.stopPropagation(); fold.onclick = ev => { ev.stopPropagation(); panelCollapsed = !panelCollapsed; renderPanel(); };
            head.append(mk('span', 'flex:1;font-weight:600', s.mode === 'recording' ? 'Recording · actions' : 'Edit recording · replay'), fold); drag(panelEl, head); panelEl.append(head);
            if (panelCollapsed) return;
            const body = mk('div', 'padding:8px;overflow:auto;display:flex;flex-direction:column;gap:6px;min-height:0');
            if (s.message) body.append(mk('div', 'color:#333;white-space:normal', s.message));
            const buttons = mk('div', 'display:flex;flex-wrap:wrap;gap:4px');
            if (s.mode === 'running') buttons.append(btn('■ Stop replay', '#d93025', () => panelCmd('stop')));
            if (s.mode === 'stopped' && s.paused) buttons.append(btn('Next ▶', '#188038', () => panelCmd('next'), 'Do this action, then wait again'), btn('Run all', '#1a73e8', () => panelCmd('runall'), 'Do all the actions that are left without stopping'));
            if (s.mode !== 'running') buttons.append(btn('📷 Snapshot', '#5f6368', () => panelCmd('snapshot'), 'Save everything the browser shows now (text, HTML, console, screenshots) to a folder'));
            if (s.mode === 'stopped') buttons.append(btn('↻ Retry', '#1a73e8', () => panelCmd('retry'), 'Do this action again (after fixing it)'), btn('Skip', '#5f6368', () => panelCmd('skip'), 'Go on without this action'), btn('● Record from here', '#188038', () => panelCmd('recordhere'), 'Record new actions before this one: click through the page yourself'), btn('● Record here, delete the rest', '#d93025', () => panelCmd('recordhere', { drop: true }), 'Record from here and remove this action and all the ones after it'));
            if (s.mode === 'recording' && s.canReplayRest) buttons.append(btn('▶ Replay the rest', '#1a73e8', () => panelCmd('rest'), 'Do the actions that come after what you recorded'));
            if (s.mode === 'recording' && s.restCount > 0) buttons.append(btn(deleteRestArmed ? 'Click again: delete ' + s.restCount + ' action' + (s.restCount === 1 ? '' : 's') : '🗑 Delete the rest (' + s.restCount + ')', '#d93025', () => { if (deleteRestArmed) { deleteRestArmed = false; panelCmd('deleterest'); } else { deleteRestArmed = true; renderPanel(); } }, 'Remove the actions that come after the point you are recording at, so the recording goes on from here (press twice)'));
            if (buttons.childNodes.length) body.append(buttons);
            const list = mk('div', 'display:flex;flex-direction:column;gap:2px;overflow:auto;min-height:0;max-height:42vh');
            let focusRow = null;
            (s.rows || []).forEach(r => {
              const [icon, color] = panelIcon[r.s] || panelIcon.pending;
              const row = mk('div', 'display:flex;align-items:center;gap:6px;padding:2px 4px;border-radius:4px;' + (r.s === 'current' || r.s === 'failed' || r.s === 'stopped' ? 'background:#f1f3f4;' : ''));
              const pill = (text, fg, bg, tip) => { const p = mk('span', 'flex:none;font-size:10px;line-height:14px;padding:0 5px;border-radius:7px;white-space:nowrap;color:' + fg + ';background:' + bg, text); if (tip) p.title = tip; return p; };
              row.append(mk('span', 'width:14px;text-align:center;font-weight:700;color:' + color, icon), r.k === 'check' ? pill('✓ check', '#0d652d', '#e6f4ea', 'An assertion: it checks something on the page') : r.k === 'note' ? pill('note', '#8a5a00', '#fef7e0', 'A note or a manual check') : pill('action', '#5f6368', '#eceff1', 'An action: it does something on the page'), r.col ? pill('▦ ' + r.col, '#174ea6', '#e8f0fe', 'Judged by the response column ' + r.col) : mk('span', 'display:none'), mk('span', 'flex:1;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;color:' + (r.s === 'pending' ? '#5f6368' : '#1a1a1a'), r.t));
              if (r.s === 'current' || r.s === 'failed' || r.s === 'stopped') focusRow = row;
              row.title = r.t;
              if (s.mode !== 'running' && r.edit) {
                const tool = (label, title, fn) => { const t = mk('span', 'cursor:pointer;padding:0 3px;color:#5f6368;user-select:none', label); t.title = title; t.onclick = fn; return t; };
                row.append(tool('✎', 'Rename, or change the value', () => { panelEdit = panelEdit === r.i ? -1 : r.i; renderPanel(); }));
                if (r.pick) row.append(tool('⌖', 'Pick another element on the page for this action', () => { panelCmd('pickfor', { i: r.i }); toTop('pick'); }));
                row.append(tool('✕', 'Remove this action', () => panelCmd('delete', { i: r.i })));
              }
              list.append(row);
              if (panelEdit === r.i && s.mode !== 'running') {
                const form = mk('div', 'display:flex;flex-direction:column;gap:3px;padding:4px 4px 6px 24px');
                const field = (label, value) => { const w = mk('div', ''); w.append(mk('div', 'color:#555;font-size:11px', label)); const i = mk('input', 'width:100%;height:24px;box-sizing:border-box;border:1px solid #c9c9c9;border-radius:5px;padding:0 6px;font:12px system-ui;background:#fff;color:#1a1a1a'); i.value = value || ''; i.onkeydown = e => { e.stopPropagation(); if (e.key === 'Enter') save(); if (e.key === 'Escape') { panelEdit = -1; renderPanel(); } }; w.append(i); form.append(w); return i; };
                const nameIn = field('Name', r.n), valueIn = r.value ? field('Value', r.v) : null;
                let judgeSel = null, colIn = null;
                if (r.colable) {
                  const w = mk('div', ''); w.append(mk('div', 'color:#555;font-size:11px', 'The expected value is judged by'));
                  judgeSel = mk('select', 'width:100%;height:24px;box-sizing:border-box;border:1px solid #c9c9c9;border-radius:5px;font:12px system-ui;background:#fff;color:#1a1a1a');
                  [['script', 'the script'], ['new', 'a new response column'], ['existing', 'an existing response column']].forEach(([v, t]) => { const o = mk('option', '', t); o.value = v; judgeSel.append(o); });
                  judgeSel.value = r.col ? 'existing' : 'script';
                  colIn = mk('input', 'width:100%;height:24px;box-sizing:border-box;border:1px solid #c9c9c9;border-radius:5px;padding:0 6px;font:12px system-ui;background:#fff;color:#1a1a1a;margin-top:3px'); colIn.value = r.col || ''; colIn.placeholder = 'response column (Step.name)';
                  const listId = 'tstcols'; const dl = mk('datalist', ''); dl.id = listId; (s.cols || []).forEach(c => { const o = mk('option', ''); o.value = c; dl.append(o); }); colIn.setAttribute('list', listId);
                  colIn.onkeydown = e => e.stopPropagation();
                  const show = () => { colIn.style.display = judgeSel.value === 'existing' ? '' : 'none'; };
                  judgeSel.onchange = show; show(); w.append(judgeSel, colIn, dl); form.append(w);
                }
                const save = () => { panelCmd('edit', { i: r.i, name: nameIn.value, value: valueIn ? valueIn.value : null, judge: judgeSel ? judgeSel.value : null, col: colIn ? colIn.value : null }); panelEdit = -1; };
                form.append(btn('Save', '#1a73e8', save)); list.append(form);
              }
            });
            body.append(list); panelEl.append(body);
            if (focusRow) setTimeout(() => { try { focusRow.scrollIntoView({ block: 'nearest' }); } catch (e) {} }, 0);
          };
          window.__tstPanel = { set: json => { try { const next = json ? JSON.parse(json) : null; if (next && !panelState) panelCollapsed = next.mode === 'recording' && !(next.rows || []).some(r => r.s === 'done'); panelState = next; setCols(next && next.cols ? next.cols : null); } catch (e) { panelState = null; } renderPanel(); } };
          if (window.__tstPanelState) window.__tstPanel.set(window.__tstPanelState);
          window.__tstHook = { setMode: m => setMode(m), ui: () => ui, panel: () => panelEl, mode: () => mode, state: () => ({ framesetTop, topHosting, topFailed, barHere, sameDoc: myDoc === document, ready: document.readyState }) };
          const boot = () => { if (!IS_TOP) return; if (!ensureUi()) setTimeout(boot, 25); };
          boot();
          // a page that rewrites its own document (document.open/write, a popup that fills a blank window) throws the bar away: it is put back at once, and every half second as a safety net
          if (IS_TOP) {
            const keep = () => { if (!window.__tstPickOnly || ui) ensureUi(); };
            try { new MutationObserver(() => { if (ui && !ui.host.isConnected) keep(); }).observe(document, { childList: true, subtree: false }); } catch (e) {}
            setInterval(keep, 500);
          }
          // how well the locator the recorder would use holds: green a test id, a stable id or a role with its name; amber a label, placeholder, text or attribute; red a position or an index
          const quality = el => {
            const c = locate(el), n = found(c).length;
            const how = c.strategy === 'role' ? c.role + ' "' + c.value + '"' : c.strategy === 'css' ? c.value : c.strategy + ' "' + c.value + '"';
            const fragile = c.index !== undefined || n !== 1 || (c.strategy === 'css' && !/^#[^ >.:\[]+$/.test(c.value) && (/:nth-|>/.test(c.value) || c.value === cssPath(el)));
            const level = fragile ? 'fragile' : (c.strategy === 'testid' || c.strategy === 'role' || (c.strategy === 'css' && /^#/.test(c.value))) ? 'stable' : 'fair';
            return { how: how.length > 70 ? how.slice(0, 70) + '…' : how, n, level };
          };
          const qualityColor = { stable: '#1e8e3e', fair: '#c77700', fragile: '#c5221f' };
          const showBox = el => {
            if (!ensureUi()) return;
            const r = el.getBoundingClientRect();
            Object.assign(ui.box.style, { display: 'block', left: r.left + 'px', top: r.top + 'px', width: r.width + 'px', height: r.height + 'px' });
            const role = roleOf(el), name = nameOf(el).slice(0, 40);
            let q = null; try { q = quality(el); } catch (e) {}
            ui.tag.textContent = (role || el.tagName.toLowerCase()) + (name ? ' "' + name + '"' : '') + (q ? '  ·  ' + q.how + '  ' + (q.n === 1 ? '✓ unique' : 'matches ' + q.n) : '') + (mode === 'assert' ? '   —   click: checks · drag: picture of an area' : '');
            ui.tag.style.background = q ? qualityColor[q.level] : '#2a6df4';
            ui.box.style.borderColor = q ? qualityColor[q.level] : '#2a6df4';
            ui.tag.title = '↑ ↓ ← → other element · Enter or P pick it without clicking · Shift+click several · drag an area · / search · Ctrl+click a label itself';
            Object.assign(ui.tag.style, { display: 'block', left: Math.max(0, r.left) + 'px', top: Math.max(0, r.top - 20) + 'px', maxWidth: '90vw', overflow: 'hidden', textOverflow: 'ellipsis' });
          };
          const placePop = rect => {
            const p = ui.pop; p.style.display = 'block'; popOpen = true;
            const w = p.offsetWidth, h = p.offsetHeight;
            let left = rect ? rect.left : (innerWidth - w) / 2, top = rect ? rect.bottom + 8 : 56;
            if (top + h > innerHeight - 6) top = Math.max(6, (rect ? rect.top : innerHeight) - h - 8);
            p.style.left = Math.max(6, Math.min(left, innerWidth - w - 6)) + 'px'; p.style.top = Math.max(6, top) + 'px';
          };
          // ✦: the check goes to a response column of the step: which one, by what rule, what is expected, and in which rows
          const COLUMN_KINDS = ['expectvisible','expecthidden','expectenabled','expectdisabled','expecteditable','expectreadonly','expectchecked','expectunchecked','expectempty','expectvalue','expecttext','expectcontains','expectattr','expectcolour','expectcount','expectitems','expectvalues','expectselected','expecturlis','expecttitleis','seetext','seeurl','seetitle'];
          const isYesNo = k => COLUMN_KINDS.indexOf(k) >= 0 && COLUMN_KINDS.indexOf(k) <= 8;
          const columnName = (el, o) => {
            if (!COLUMN_KINDS.includes(o.kind)) return undefined;
            const base = el ? clean(el.id || el.getAttribute('name') || labelOf(el) || nameOf(el) || el.tagName.toLowerCase()).slice(0, 40) : '';
            const what = { expectattr: o.extra, expectcolour: 'colour', expectcount: 'count', expectitems: 'names', expectvalues: 'values', expectselected: 'selected', expecturlis: 'address', seeurl: 'address', expecttitleis: 'title', seetitle: 'title', seetext: 'page text' }[o.kind] || (isYesNo(o.kind) ? o.kind.replace('expect', '').replace('unchecked', 'not ticked').replace('checked', 'ticked') : '');
            return (base + ' ' + what).replace(/[.{}<>|]+/g, ' ').replace(/\s+/g, ' ').trim() || 'value';
          };
          const freeColumn = (wanted, also) => { const taken = (colsNow || []).concat(also || []).map(c => c.toLowerCase()); let n = wanted; for (let i = 2; taken.includes(n.toLowerCase()); i++) n = wanted + ' ' + i; return n; };
          let everyRow = false;
          const FIELD = 'height:26px;box-sizing:border-box;border:1px solid #c9c9c9;border-radius:5px;padding:0 6px;font:12px system-ui;background:#fff;color:#1a1a1a;';
          const starButton = title => { const b = mk('div', 'cursor:pointer;color:#174ea6;background:#e8f0fe;padding:4px 8px;border-radius:5px;line-height:18px;flex:none', '✦'); b.title = title; b.dataset.tst = 'star'; return b; };
          const everyTick = () => { const l = mk('label', 'display:flex;gap:6px;align-items:center;cursor:pointer;margin-top:4px'); const cb = mk('input'); cb.type = 'checkbox'; cb.checked = everyRow; cb.dataset.tst = 'every'; cb.onchange = () => { everyRow = cb.checked; }; l.append(cb, mk('span', '', 'Put it in every row (off: only the first row)')); return l; };
          const columnList = () => { const dl = mk('datalist'); dl.id = 'tst-columns'; (colsNow || []).forEach(c => { const o = mk('option'); o.value = c; dl.append(o); }); return dl; };
          const columnForm = (o, current, done) => {
            const form = mk('div', 'margin:4px 0 6px;padding:8px;border:1px solid #c6d7f7;border-radius:6px;background:#f8fafe;display:grid;grid-template-columns:auto 1fr;gap:5px 8px;align-items:center'); form.dataset.tst = 'column-form';
            const keys = n => { n.onkeydown = e => { e.stopPropagation(); if (e.key === 'Enter') add.onclick(); if (e.key === 'Escape') { form.remove(); } }; return n; };
            const name = keys(mk('input', FIELD)); name.value = freeColumn(o.col); name.setAttribute('list', 'tst-columns'); name.dataset.tst = 'column-name';
            const rule = mk('select', FIELD); rule.dataset.tst = 'column-rule';
            [['eq', 'equals'], ['contains', 'contains'], ['startswith', 'starts with'], ['endswith', 'ends with'], ['in', 'is one of (a|b|c)'], ['regex', 'matches the pattern'], ['ne', 'is not'], ['notempty', 'is not empty']].forEach(([v, t]) => { const x = mk('option', '', t); x.value = v; rule.append(x); });
            rule.value = ['expectcontains', 'seetext', 'seeurl', 'seetitle'].includes(o.kind) ? 'contains' : 'eq';
            const expected = keys(mk('input', FIELD)); expected.value = isYesNo(o.kind) ? 'true' : current(); expected.dataset.tst = 'column-expected';
            const note = mk('div', 'grid-column:1/3;color:#666;font-size:11px');
            const sync = () => {
              const there = (colsNow || []).some(c => c.toLowerCase() === name.value.trim().toLowerCase());
              rule.disabled = there; expected.disabled = !there && rule.value === 'notempty';
              note.textContent = there ? 'This column exists: it keeps its own rule, and a value already in it stays.' : isYesNo(o.kind) ? 'The column holds true or false.' : 'A new column of the response sheet.';
            };
            name.oninput = sync; rule.onchange = sync; sync();
            const add = mk('div', 'grid-column:1/3;justify-self:end;cursor:pointer;background:#2a6df4;color:#fff;padding:4px 12px;border-radius:5px', 'Add to column'); add.dataset.tst = 'column-add';
            add.onclick = () => { const n = name.value.replace(/[.{}<>|]+/g, ' ').trim(); if (!n) { name.focus(); return; } done({ name: n, verb: rule.value, expected: expected.disabled ? '' : expected.value, every: everyRow }); };
            const every = everyTick(); every.style.gridColumn = '1/3';
            form.append(mk('span', '', 'Column'), name, mk('span', '', 'Rule'), rule, mk('span', '', 'Expected'), expected, every, note, add, columnList());
            return form;
          };
          const sentColumn = c => c ? { output: c.name, verb: c.verb || '', expected: c.expected, everyRow: c.every ? 'true' : 'false' } : {};
          // one option: a button, or a row with an editable expected value and an Add button
          const optionRow = (o, done) => {
            if (colsNow && o.col) {
              const plain = optionRow({ ...o, col: undefined }, done), star = starButton('Put this check in a response column of the step: choose the column, the rule and the expected value');
              const input = plain.querySelector('input'), wrap = mk('div', ''); let form = null;
              star.onclick = () => { if (form && form.isConnected) { form.remove(); return; } form = columnForm(o, () => input ? input.value : '', c => done(o, input ? input.value : '', c)); wrap.append(form); const n = form.querySelector('input'); n.focus(); n.select(); if (ui.pop.getBoundingClientRect().bottom > innerHeight - 6) ui.pop.style.top = Math.max(6, innerHeight - ui.pop.offsetHeight - 6) + 'px'; };
              if (input) { input.parentNode.append(star); wrap.append(plain); }
              else { const line = mk('div', 'display:flex;gap:6px;align-items:center;padding-right:6px'); plain.style.flex = '1'; line.append(plain, star); wrap.append(line); }
              return wrap;
            }
            if (o.val === undefined) { const b = mk('div', 'cursor:pointer;padding:5px 6px;border-radius:5px', o.label); b.onmouseenter = () => b.style.background = '#eef3fe'; b.onmouseleave = () => b.style.background = ''; b.onclick = () => done(o, ''); return b; }
            const row = mk('div', 'padding:3px 6px'); row.append(mk('div', 'color:#555;font-size:11px', o.label));
            const line = mk('div', 'display:flex;gap:6px;margin-top:2px');
            const input = mk('input', 'flex:1;height:26px;box-sizing:border-box;border:1px solid #c9c9c9;border-radius:5px;padding:0 6px;font:12px system-ui;background:#fff;color:#1a1a1a'); input.value = o.val;
            const add = mk('div', 'cursor:pointer;background:#2a6df4;color:#fff;padding:4px 10px;border-radius:5px;line-height:18px', o.btn || 'Add');
            add.onclick = () => done(o, input.value); input.onkeydown = e => { e.stopPropagation(); if (e.key === 'Enter') done(o, input.value); if (e.key === 'Escape') finish(); };
            line.append(input, add); row.append(line); return row;
          };
          // what a popup holds is described as data (rows), so a frame can have the top page draw it; the answer comes back as data too
          const fieldsRows = (r, answer) => {
            const box = mk('div', ''); const on = r.items.map(() => true);
            const list = mk('div', 'max-height:260px;overflow:auto');
            const count = mk('div', 'cursor:pointer;background:#2a6df4;color:#fff;padding:5px 12px;border-radius:5px;text-align:center;margin-top:6px', 'Add ' + r.items.length + ' checks');
            r.items.forEach((x, i) => {
              const row = mk('label', 'display:flex;gap:6px;align-items:center;padding:2px 4px;cursor:pointer');
              const cb = mk('input'); cb.type = 'checkbox'; cb.checked = true; cb.onchange = () => { on[i] = cb.checked; count.textContent = 'Add ' + on.filter(Boolean).length + ' checks'; };
              row.append(cb, mk('span', 'color:#444', x.label + ': '), mk('span', 'color:#000;font-weight:600', x.shown === '' ? '(empty)' : x.shown)); list.append(row);
            });
            const chosen = () => on.map((v, i) => v ? i : -1).filter(i => i >= 0);
            count.onclick = () => answer({ fields: chosen() });
            box.append(list, count);
            if (colsNow && r.items.length && r.items.every(x => x.col)) {
              // ✦: every ticked field in a response column of its own; the names are shown first and can be changed
              const star = mk('div', 'cursor:pointer;color:#174ea6;background:#e8f0fe;padding:5px 12px;border-radius:5px;text-align:center;margin-top:6px', '✦ Put them in columns…'); star.dataset.tst = 'star';
              star.onclick = () => {
                star.remove(); count.remove();
                const names = [], used = [];
                [...list.children].forEach((row, i) => { const n = mk('input', FIELD + 'width:150px;margin-left:auto;flex:none'); n.value = freeColumn(r.items[i].col, used); used.push(n.value); n.setAttribute('list', 'tst-columns'); n.dataset.tst = 'column-name'; n.onkeydown = e => { e.stopPropagation(); if (e.key === 'Escape') finish(); }; n.onclick = e => e.preventDefault(); names.push(n); row.append(n); });
                const add = mk('div', 'cursor:pointer;background:#2a6df4;color:#fff;padding:5px 12px;border-radius:5px;text-align:center;margin-top:6px', 'Add to columns'); add.dataset.tst = 'column-add';
                const say = () => { add.textContent = 'Add ' + chosen().length + ' to columns'; }; say(); list.addEventListener('change', say);
                add.onclick = () => answer({ fields: chosen(), cols: chosen().map(i => ({ name: names[i].value.replace(/[.{}<>|]+/g, ' ').trim() || r.items[i].col, every: everyRow })) });
                box.append(everyTick(), add, columnList());
              };
              box.append(star);
            }
            return box;
          };
          const addedRows = (r, answer) => {
            const box = mk('div', 'margin-top:6px;border-top:1px solid #ddd;padding-top:4px'); box.dataset.tst = 'added'; box.append(mk('div', 'color:#666;font-size:11px', 'Added (' + r.items.length + ')'));
            r.items.forEach(a => {
              const row = mk('div', 'display:flex;align-items:center;gap:6px;font-size:12px;color:#1a1a1a');
              const x = mk('button', 'cursor:pointer;border:none;background:transparent;color:#b00020;font-size:13px;padding:0 4px', '✕'); x.title = 'Remove this one';
              x.onclick = e => { e.stopPropagation(); answer({ remove: a.uid }); };
              row.append(mk('span', '', '✓ ' + a.text), x); box.append(row);
            });
            return box;
          };
          const renderSpec = (spec, answer0) => {
            ui.pop.textContent = '';
            let nameBox = null;
            const answer = a => answer0(nameBox ? { ...a, name: nameBox.value.trim() } : a);
            const head = mk('div', 'color:#666;font-size:11px;margin-bottom:4px;cursor:move;user-select:none', '⠿ ' + spec.title); ui.pop.append(head); drag(ui.pop, head);
            spec.rows.forEach(r => {
              if (r.t === 'opt') ui.pop.append(optionRow(r, (o, v, col) => answer({ i: r.i, v, col })));
              else if (r.t === 'fields') ui.pop.append(fieldsRows(r, answer));
              else if (r.t === 'added') ui.pop.append(addedRows(r, answer));
              else if (r.t === 'text') ui.pop.append(mk('div', 'font-family:monospace;font-size:11px;word-break:break-all', r.text));
              else if (r.t === 'name') {
                const row = mk('div', 'padding:3px 6px;border-bottom:1px solid #e3e3e3;margin-bottom:3px'); row.append(mk('div', 'color:#555;font-size:11px', 'Name for the check you add (optional)'));
                nameBox = mk('input', 'width:100%;height:26px;box-sizing:border-box;border:1px solid #c9c9c9;border-radius:5px;padding:0 6px;font:12px system-ui;background:#fff;color:#1a1a1a;margin-top:2px');
                nameBox.onkeydown = e => { e.stopPropagation(); if (e.key === 'Escape') finish(); }; row.append(nameBox); ui.pop.append(row);
              }
            });
          };
          const showSpec = (spec, rect, onAnswer) => {
            if (!IS_TOP && topHosting) {
              const id = Math.random().toString(36).slice(2); remote[id] = onAnswer; remoteId = id; popOpen = true;
              try { window.parent.postMessage({ __tst: 'pop', id, spec, rect: rect ? { left: rect.left, top: rect.top, right: rect.right, bottom: rect.bottom } : null }, '*'); } catch (e) {}
              return;
            }
            if (!ensureUi()) return;
            renderSpec(spec, onAnswer); placePop(rect);
          };
          const showPop = (title, options, rect, done, extra, onExtra, el) => {
            const rows = options.map((o, i) => ({ t: 'opt', i, label: o.label, val: o.val, kind: o.kind, col: o.kind ? columnName(el, o) : undefined }));
            if (nameEach) rows.unshift({ t: 'name' });
            showSpec({ title, rows: rows.concat(extra || []) }, rect, a => { if (a.i !== undefined) { checkName = a.name || ''; try { done(options[a.i], a.v, a.col); } finally { checkName = ''; } } else if (onExtra) onExtra(a); });
          };
          // lists: what the items of a drop-down, list, menu, radio group or table column are called, what values they have, which one is selected
          const itemName = e => { const t = clean(e.innerText ?? e.textContent ?? ''); if (t) return t; const l = e.labels && e.labels[0]; return clean((l && l.innerText) || e.getAttribute('aria-label') || e.value || ''); };
          const itemValue = e => typeof e.value === 'string' ? e.value : (e.getAttribute('value') ?? e.getAttribute('data-value') ?? e.id ?? '');
          const itemSelected = e => e.selected === true || e.checked === true || e.getAttribute('aria-selected') === 'true' || e.getAttribute('aria-checked') === 'true' || e.getAttribute('aria-current') === 'true';
          const itemsOf = (el, sel, what) => { let list; try { list = [...el.querySelectorAll(sel)]; } catch (e) { return ''; } if (what === 'selected') list = list.filter(itemSelected); return list.map(what === 'values' ? itemValue : itemName).join('|'); };
          const listSelectorOf = el => {
            const role = roleOf(el);
            if (role === 'listbox') return '[role=option]';
            if (role === 'menu' || role === 'menubar') return '[role=menuitem], [role=menuitemcheckbox], [role=menuitemradio]';
            if (role === 'radiogroup' || el.querySelector('input[type=radio], [role=radio]')) return 'input[type=radio], [role=radio]';
            if (role === 'tablist') return '[role=tab]';
            if (role === 'tree') return '[role=treeitem]';
            return '';
          };
          const addList = (out, el, sel) => {
            const names = itemsOf(el, sel, 'names'); if (!names) return;
            const values = itemsOf(el, sel, 'values'), selected = itemsOf(el, sel, 'selected');
            out.push({ label: 'Item names (all, in order)', kind: 'expectitems', val: names, extra: sel });
            if (values && values !== names) out.push({ label: 'Item values (all, in order)', kind: 'expectvalues', val: values, extra: sel });
            const canSelect = el.querySelector(sel) && [...el.querySelectorAll(sel)].some(e => e.selected !== undefined || e.checked !== undefined || e.hasAttribute('aria-selected') || e.hasAttribute('aria-checked'));
            if (canSelect) out.push({ label: 'Selected item(s)' + (selected ? '' : ' (none now)'), kind: 'expectselected', val: selected, extra: sel });
            out.push({ label: 'All of the above (names, values, number, selected)', kind: 'itemsall', val: '', extra: sel });
          };
          const addTable = (out, el) => {
            const head = el.tHead ? [...el.tHead.querySelectorAll('th, td')] : [...(el.rows[0] ? el.rows[0].cells : [])];
            const headSel = el.tHead ? 'thead th, thead td' : 'tr:first-child > *';
            if (head.length) out.push({ label: 'Column titles', kind: 'expectitems', val: head.map(itemName).join('|'), extra: headSel });
            head.slice(0, 12).forEach((h, i) => {
              const sel = (el.tHead ? 'tbody tr > :nth-child(' : 'tr:not(:first-child) > :nth-child(') + (i + 1) + ')';
              const names = itemsOf(el, sel, 'names');
              if (names) out.push({ label: 'Column "' + itemName(h).slice(0, 25) + '": all cells', kind: 'expectitems', val: names, extra: sel });
            });
          };
          const optionsFor = el => {
            const role = roleOf(el), tag = el.tagName.toLowerCase(), type = (el.getAttribute('type') || '').toLowerCase();
            const out = [], add = (label, kind, val, extra) => out.push({ label, kind, val, extra: extra || '' });
            const text = clean(el.innerText), picked = clean(String(window.getSelection()));
            add('Is visible', 'expectvisible');
            add('Picture of this element (it must look like this again). Name:', 'expectimage', columnName(el, { kind: 'expectvalue' }).replace(/[^\p{L}\p{N}_-]+/gu, '-').replace(/^-+|-+$/g, '').slice(0, 40) || 'picture');
            if (el.closest('form') || el.querySelector('input,select,textarea')) add('Assert all fields of this form (with their values now)', 'formfields');
            add('Note on this element (shown next to it when the step runs)', 'note', '');
            add('Manual check: a person answers pass or fail when the step runs', 'manual', 'Is this right?');
            if ((tag === 'input' && !['checkbox','radio','button','submit','reset','image','file'].includes(type)) || tag === 'textarea') {
              add('Value equals', 'expectvalue', el.value);
              if (el.value === '') add('Is empty', 'expectempty');
              { const locked = el.readOnly || el.matches(':disabled'); add(locked ? 'Is read-only' : 'Is editable', locked ? 'expectreadonly' : 'expecteditable'); }   // a disabled field cannot be typed into either
              if (el.placeholder) add('Placeholder equals', 'expectattr', el.placeholder, 'placeholder');
            } else if (tag === 'select') {
              add('Selected value equals', 'expectvalue', el.value);
              add('Number of options', 'expectcount', String(el.options.length), 'option');
              addList(out, el, 'option');
            } else if (role === 'checkbox' || role === 'radio') {
              add(el.checked ? 'Is ticked' : 'Is not ticked', el.checked ? 'expectchecked' : 'expectunchecked');
            } else if (tag === 'img') {
              if (el.getAttribute('alt')) add('Alt text equals', 'expectattr', el.getAttribute('alt'), 'alt');
              add('Source equals', 'expectattr', el.getAttribute('src') || '', 'src');
            } else if (tag === 'input') {
              if (el.value) add('Button text equals', 'expectvalue', el.value);
            } else {
              if (text) { add('Text equals', 'expecttext', text.slice(0, 300)); add('Text contains', 'expectcontains', picked || text.slice(0, 60)); }
              // a text with numbers that change (an order number, an amount, a date): the same shape, any digits
              if (text && /\d/.test(text) && text.length <= 80) {
                add('Looks like it (any digits)', 'expectmatch', '^' + text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&').replace(/\d+/g, m => '\\d{' + m.length + '}') + '$');
                if (/^[\s\d.,'’+\-%€$£]+$/.test(text)) add('Is a number', 'expectmatch', '^\\s*[-+]?[\\d\\s.,\'’]+\\s*%?$');
              }
              if (tag === 'a' && el.getAttribute('href') !== null) add('Link target equals', 'expectattr', el.getAttribute('href'), 'href');
              if (tag === 'ul' || tag === 'ol') { add('Number of items', 'expectcount', String(el.children.length), ':scope > li'); addList(out, el, ':scope > li'); }
              if (tag === 'table') { add('Number of rows', 'expectcount', String(el.rows.length), 'tr'); addTable(out, el); }
              const group = listSelectorOf(el); if (group && tag !== 'ul' && tag !== 'ol') addList(out, el, group);
            }
            if (['input','textarea','select','button'].includes(tag) || role === 'button') add(el.matches(':disabled') ? 'Is disabled' : 'Is enabled', el.matches(':disabled') ? 'expectdisabled' : 'expectenabled');
            // its colour, by the word a person uses (the check takes any shade of it): its own background, and a coloured text
            {
              const rgbOf = v => { const m = /rgba?\(([\d.]+)[\s,]+([\d.]+)[\s,]+([\d.]+)(?:[\s,/]+([\d.]+))?/.exec(v || ''); return m ? { r: +m[1], g: +m[2], b: +m[3], a: m[4] === undefined ? 1 : +m[4] } : null; };
              const family = c => {
                const r = c.r / 255, g = c.g / 255, b = c.b / 255, max = Math.max(r, g, b), min = Math.min(r, g, b), l = (max + min) / 2, d = max - min;
                const s = d === 0 ? 0 : d / (1 - Math.abs(2 * l - 1));
                if (l < 0.12) return 'black'; if (l > 0.96) return 'white'; if (s < 0.15 || d < 0.03) return 'grey';
                let h = max === r ? 60 * (((g - b) / d) % 6) : max === g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4); if (h < 0) h += 360;
                if (h >= 10 && h < 45 && l < 0.42 && s < 0.75) return 'brown';
                return h < 15 || h >= 345 ? 'red' : h < 45 ? 'orange' : h < 70 ? 'yellow' : h < 165 ? 'green' : h < 195 ? 'cyan' : h < 255 ? 'blue' : h < 300 ? 'purple' : 'pink';
              };
              const st = getComputedStyle(el);
              const bg = rgbOf(st.backgroundColor);
              if (bg && bg.a > 0.3) add('Background is ' + family(bg) + ' (any shade)', 'expectcolour', family(bg), 'background-color');
              const fg = rgbOf(st.color);
              if (fg && text && !['black', 'grey', 'white'].includes(family(fg))) add('Text colour is ' + family(fg) + ' (any shade)', 'expectcolour', family(fg), 'color');
            }
            // what a container holds: how many links, buttons, images … are inside, and how many items sit directly in it
            if (!['input', 'textarea', 'select', 'option'].includes(tag)) {
              const kinds = [['links', 'a'], ['buttons', 'button, [role=button], input[type=button], input[type=submit]'], ['images', 'img'], ['fields', 'input:not([type=hidden]), select, textarea'], ['list items', 'li'], ['rows', 'tr'], ['headings', 'h1, h2, h3, h4, h5, h6']];
              for (const [name, sel] of kinds) {
                if ((name === 'list items' && (tag === 'ul' || tag === 'ol')) || (name === 'rows' && tag === 'table')) continue;   // those have their own entry above
                const n = el.querySelectorAll(sel).length;
                if (n > 0) add('Number of ' + name + ' inside', 'expectcount', String(n), sel);
              }
              if (el.children.length > 0 && tag !== 'ul' && tag !== 'ol') add('Number of items directly inside', 'expectcount', String(el.children.length), ':scope > *');
              add('Number of matches of a selector inside (type it here)', 'countselector', '');
            }
            return out;
          };
          // waits: an element that must show or go away (a spinner), and the page-level ones in the Page popup
          const waitOptionsFor = el => [{ label: 'Wait until it is visible', kind: 'waitvisible' }, { label: 'Wait until it is gone', kind: 'waithidden' }, { label: 'Must be visible within (milliseconds)', kind: 'withinvisible', val: '2000' }, { label: 'Must be gone within (milliseconds)', kind: 'withingone', val: '2000' }];
          const showPagePop = () => {
            const options = [
              { label: 'Address contains', kind: 'seeurl', val: location.pathname + location.search },
              { label: 'Address equals', kind: 'expecturlis', val: location.href },
              { label: 'Title contains', kind: 'seetitle', val: document.title },
              { label: 'Title equals', kind: 'expecttitleis', val: document.title },
              { label: 'Wait until the address contains', kind: 'waiturl', val: location.pathname },
              { label: 'Wait until the network is quiet (seconds, at most)', kind: 'waitidle', val: '5' },
              { label: 'Pause (milliseconds)', kind: 'pause', val: '1000' },
              { label: 'Network must be quiet within (milliseconds)', kind: 'withinidle', val: '3000' },
            ];
            showPop('Check the page', options, null, (o, v, col) => { send({ kind: o.kind, text: v, ...sentColumn(col) }); closePop(); });
          };
          // over a label its field is meant (Ctrl+click: the label itself)
          const target = (el, keepLabel) => { try { const t = el.closest('a[href], button, input, select, textarea, label, [role=button], [role=link], [role=checkbox], [role=tab], summary') || el; return !keepLabel && t.tagName === 'LABEL' && t.control ? t.control : t; } catch (e) { return el; } };
          // every field of a form with the value it has now: a tick-list, then one check per ticked field
          const fieldsOf = root => [...root.querySelectorAll('input,select,textarea')].filter(f => {
            const type = (f.getAttribute('type') || '').toLowerCase();
            return !['hidden', 'submit', 'button', 'reset', 'image', 'password', 'file'].includes(type) && f.offsetParent !== null;
          });
          const fieldInfo = f => {
            const tag = f.tagName.toLowerCase(), type = (f.getAttribute('type') || '').toLowerCase();
            const label = clean(labelOf(f) || f.getAttribute('aria-label') || f.placeholder || f.name || f.id || tag).slice(0, 40);
            if (type === 'checkbox' || type === 'radio') return { label, kind: f.checked ? 'expectchecked' : 'expectunchecked', text: '', shown: f.checked ? 'ticked' : 'not ticked' };
            if (tag === 'select') { const o = f.options[f.selectedIndex]; return { label, kind: 'expectvalue', text: f.value, shown: o ? clean(o.text) : f.value }; }
            return { label, kind: 'expectvalue', text: f.value, shown: f.value };
          };
          const fieldColumn = f => columnName(f, { kind: 'expectvalue' });
          const fieldSent = (cols, n, info) => cols ? sentColumn({ name: cols[n].name, verb: 'eq', expected: isYesNo(info.kind) ? 'true' : info.text, every: cols[n].every }) : {};
          const showFormFields = root => {
            const fields = fieldsOf(root).map(f => ({ f, info: fieldInfo(f) }));
            showSpec({ title: fields.length ? 'Untick the fields that should not be checked' : 'This form has no fields to check', rows: [{ t: 'fields', items: fields.map(x => ({ label: x.info.label, shown: x.info.shown, col: fieldColumn(x.f) })) }] }, root.getBoundingClientRect(), a => {
              if (!a.fields) return;
              const chosen = a.fields.map(i => fields[i]);
              chosen.forEach((x, n) => send({ kind: x.info.kind, ...withAlts(x.f), text: x.info.text, label: x.info.label, batch: chosen.length, ...fieldSent(a.cols, n, x.info) }));
              closePop(); hideBox(); finish();
            });
          };
          // a note or manual check just added stays drawn next to its element (until the page changes)
          const noteMarks = [];
          const markNote = (el, text, kind) => {
            if (!ensureUi()) return;
            const n = mk('div', 'position:fixed;max-width:260px;background:#fff8d6;color:#1a1a1a;border:1px solid #d4b106;border-radius:6px;padding:3px 7px;pointer-events:none;font:12px/1.4 system-ui,Segoe UI,sans-serif', (kind === 'manual' ? '☐ ' : '📝 ') + text);
            ui.root.append(n); noteMarks.push({ el, n });
          };
          setInterval(() => { for (const m of noteMarks.splice(0)) { if (!m.el.isConnected) { m.n.remove(); continue; } const r = m.el.getBoundingClientRect(); m.n.style.left = Math.max(0, r.left) + 'px'; m.n.style.top = Math.max(0, r.top - m.n.offsetHeight - 4) + 'px'; noteMarks.push(m); } }, 300);
          // the checks offered for an element, with a way up to the element around it (an item was clicked, the list is wanted)
          const openFor = el => {
            tellHot(true); showBox(el);
            const options = mode === 'wait' ? waitOptionsFor(el) : optionsFor(el);
            const parent = el.parentElement;
            if (parent && !['BODY', 'HTML'].includes(parent.tagName)) options.push({ label: 'Select the parent element (' + (roleOf(parent) || parent.tagName.toLowerCase()) + ')', up: parent });
            const table = el.closest('table'); if (table && el !== table && mode !== 'wait') options.push({ label: 'Select the whole table (for its columns and rows)', up: table });
            showPop((mode === 'wait' ? 'Wait for ' : 'Check ') + (roleOf(el) || el.tagName.toLowerCase()) + (nameOf(el) ? ' "' + nameOf(el).slice(0, 40) + '"' : ''), options, el.getBoundingClientRect(), (o, v, col) => {
              if (o.up) { openFor(o.up); return; }
              if (o.kind === 'countselector') {
                let n; try { n = el.querySelectorAll(v).length; } catch (e) { return; }   // not a selector: the popup stays open
                const uid = ++uidN; added.push({ uid, text: 'Count of ' + v.slice(0, 30) + ' = ' + n }); send({ kind: 'expectcount', ...withAlts(el), text: String(n), extra: v, label: nameOf(el).slice(0, 40), uid }); openFor(el); return;
              }
              if (o.kind === 'itemsall') {
                const sel = o.extra, all = [['expectitems', 'names'], ['expectvalues', 'values'], ['expectselected', 'selected']];
                for (const [kind, what] of all) { const val = itemsOf(el, sel, what); if (what === 'values' && val === itemsOf(el, sel, 'names')) continue; if (what === 'selected' && !val) continue; const uid = ++uidN; added.push({ uid, text: 'Item ' + what + ': ' + val.slice(0, 30) }); send({ kind, ...withAlts(el), text: val, extra: sel, label: nameOf(el).slice(0, 40), uid }); }
                const n = el.querySelectorAll(sel).length; const uid = ++uidN; added.push({ uid, text: 'Count of items = ' + n }); send({ kind: 'expectcount', ...withAlts(el), text: String(n), extra: sel, label: nameOf(el).slice(0, 40), uid });
                openFor(el); return;
              }
              if (o.kind === 'formfields') { showFormFields(el.closest('form') || el); return; }
              // the popup stays open: more can be added to this element, and what was added is listed below with a way to take it back
              if (o.kind === 'expectimage' && !String(v).trim()) return;   // a picture needs a name
              const uid = ++uidN; added.push({ uid, text: o.label.replace(/\s*\(.*$/, '').slice(0, 50) + (v ? ': ' + String(v).slice(0, 30) : '') + (col ? ' → column ' + col.name : '') });
              send({ kind: o.kind, ...withAlts(el), text: v, extra: o.extra, label: nameOf(el).slice(0, 40), uid, ...sentColumn(col) }); if (col && colsNow && !colsNow.includes(col.name)) colsNow = colsNow.concat(col.name); if (o.kind === 'note' || o.kind === 'manual') markNote(el, v, o.kind);
              openFor(el);
            }, added.length ? [{ t: 'added', items: added.map(a => ({ uid: a.uid, text: a.text })) }] : [], a => {
              // ✕ in the list of what was added: the recorder window drops that action
              if (a.remove === undefined) return;
              const at = added.findIndex(x => x.uid === a.remove); if (at >= 0) added.splice(at, 1);
              send({ kind: 'remove', uid: a.remove }); openFor(el);
            }, el);
          };
          const added = []; let uidN = Math.floor(Math.random() * 1e6) * 1000;
          const fromUi = e => ui && e.target === ui.host;
          // naming: what a click would do waits until the name is given; then the page is asked to make the same click for real
          let allowClick = false;
          const pagePoint = (x, y) => { try { let w = window; while (w !== w.top) { const f = w.frameElement; if (!f) return null; const r = f.getBoundingClientRect(); x += r.left + f.clientLeft; y += r.top + f.clientTop; w = w.parent; } return { x, y }; } catch (e) { return null; } };
          const defaultName = el => {
            const tag = el.tagName, type = (el.getAttribute('type') || '').toLowerCase(), label = labelOf(el) || el.getAttribute('aria-label') || el.placeholder || el.getAttribute('name') || '';
            const shown = nameOf(el).slice(0, 40);
            if (tag === 'SELECT') return 'Choose ' + (label || el.id || 'an option');
            if (tag === 'INPUT' && (type === 'checkbox' || type === 'radio')) return 'Tick ' + (label || shown || el.id);
            if (tag === 'TEXTAREA' || (tag === 'INPUT' && !['button', 'submit', 'reset', 'image'].includes(type))) return 'Fill ' + (label || el.id || tag.toLowerCase());
            return 'Click ' + (shown || el.getAttribute('title') || tag.toLowerCase());
          };
          const performClick = (target, x, y) => {
            allowClick = true; setTimeout(() => { allowClick = false; }, 1500);
            const p = pagePoint(x, y);
            if (p) send({ kind: 'performclick', text: p.x + ',' + p.y }); else target.click();
          };
          const askName = (target, x, y) => {
            const rect = target.getBoundingClientRect();
            showSpec({ title: 'Name this action (the click happens after Save, Esc cancels)', rows: [{ t: 'opt', i: 0, label: 'Name', val: defaultName(target), btn: 'Save' }, { t: 'opt', i: 1, label: 'No name, just do the click' }] }, rect, a => {
              closePop();
              const name = a.i === 0 ? String(a.v || '').trim() : '';
              pending = name ? { el: target, name, at: Date.now() } : null;
              performClick(target, x, y);
            });
          };
          ['mousedown','mouseup','pointerdown','pointerup','click','dblclick','contextmenu','auxclick','touchstart'].forEach(t => document.addEventListener(t, e => {
            if (mode === 'record' && nameEach && !fromUi(e)) {
              const raw = e.composedPath()[0]; if (!(raw instanceof Element)) return;
              const target = clickable(raw);
              if (target === document.documentElement || target === document.body) return;
              if (allowClick) { if (t === 'click') allowClick = false; return; }
              e.preventDefault(); e.stopImmediatePropagation();
              if (t === 'click' && !popOpen) { const r = target.getBoundingClientRect(); askName(target, e.detail === 0 ? r.left + r.width / 2 : e.clientX, e.detail === 0 ? r.top + r.height / 2 : e.clientY); }
              return;
            }
            if (mode === 'record' || mode === 'pause' || fromUi(e)) return;
            if (t === 'pointerdown') areaDown(e); else if (t === 'pointerup') areaUp(e);   // a dragged area (this listener stops the page from seeing the press)
            e.preventDefault(); e.stopImmediatePropagation();
            // a disabled field (or one in a disabled fieldset) gets no mousedown, mouseup or click from the browser, only the pointer events: its pick is taken on pointerup
            if (t === 'pointerup' && e.button === 0 && !areaSuppress && !areaRect) {
              const raw = e.composedPath()[0];
              if (raw instanceof Element && raw.matches(':disabled')) {
                const el = target(raw, e.ctrlKey);
                if (e.shiftKey && mode === 'assert') toggleMulti(el); else act(el);
                return;
              }
            }
            if (t !== 'click') return;
            if (areaSuppress || areaRect) { areaSuppress = false; return; }   // the end of a dragged area (or a click while its popup is open), not a click on an element
            const raw = e.composedPath()[0]; if (!(raw instanceof Element)) return;
            const el = target(raw, e.ctrlKey);
            if (e.shiftKey && mode === 'assert') { toggleMulti(el); return; }
            act(el);
          }, true));
          // what a click (or Enter / P on the framed element) does in the check, wait and pick modes
          const act = el => {
            if (mode === 'pick') {
              const l = withAlts(el); send({ kind: 'pick', ...l });
              if (window.__tstPickOnly) { finish(); return; }   // the step-through panel shows the choices: back to normal at once
              showSpec({ title: 'Locator copied to the recorder window', rows: [{ t: 'text', text: l.strategy + ': ' + (l.role ? l.role + ' ' : '') + l.value + (l.index !== undefined ? ' [' + l.index + ']' : '') }] }, el.getBoundingClientRect(), () => {});
              setTimeout(() => { closePop(); finish(); }, 2200);
              return;
            }
            // after the click has finished: during it the browser has already flipped a checkbox it is about to put back
            setTimeout(() => openFor(el), 0);
          };
          // ---- several elements at once (Shift+click, then Enter): one check each, as they are now
          const multi = [];
          const toggleMulti = el => {
            const at = multi.findIndex(m => m.el === el);
            if (at >= 0) { multi[at].n.remove(); multi.splice(at, 1); }
            else if (ensureUi()) { const n = mk('div', 'position:fixed;pointer-events:none;border:3px solid #00bcd4;border-radius:3px;box-sizing:border-box'); ui.root.append(n); multi.push({ el, n }); }
            placeMulti();
          };
          const placeMulti = () => { for (const m of multi) { const r = m.el.getBoundingClientRect(); Object.assign(m.n.style, { left: r.left + 'px', top: r.top + 'px', width: r.width + 'px', height: r.height + 'px' }); } if (ui && multi.length) { ui.tag.textContent = multi.length + ' picked · Enter: check them all as they are now · Shift+click: add or remove'; Object.assign(ui.tag.style, { display: 'block', left: '8px', top: '56px', background: '#00838f' }); } };
          setInterval(() => { if (multi.length) placeMulti(); }, 400);
          const clearMulti = () => { multi.splice(0).forEach(m => m.n.remove()); };
          const showMany = () => {
            const items = multi.map(m => {
              const el = m.el;
              if (['INPUT', 'SELECT', 'TEXTAREA'].includes(el.tagName)) return { el, info: fieldInfo(el) };
              const text = clean(el.innerText).slice(0, 300);
              return { el, info: { label: clean(nameOf(el) || el.tagName.toLowerCase()).slice(0, 40), kind: text ? 'expecttext' : 'expectvisible', text, shown: text || 'visible' } };
            });
            const box = multi[0].el.getBoundingClientRect();
            showSpec({ title: 'Untick what should not be checked', rows: [{ t: 'fields', items: items.map(x => ({ label: x.info.label, shown: x.info.shown, col: fieldColumn(x.el) })) }] }, box, a => {
              if (!a.fields) return;
              const chosen = a.fields.map(i => items[i]);
              chosen.forEach((x, n) => send({ kind: x.info.kind, ...withAlts(x.el), text: x.info.text, label: x.info.label, batch: chosen.length, ...fieldSent(a.cols, n, x.info) }));
              closePop(); clearMulti(); hideBox(); finish();
            });
          };
          // ---- an area of the page (drag in the check mode): a picture check of it; Alt+drag inside marks parts that change by themselves (a clock), left out of the comparison
          let areaFrom = null, areaSuppress = false, areaRect = null, areaBox = null, ignoreFrom = null;
          const areaIgnore = [];
          const rectOf = (a, b) => ({ x: Math.round(Math.min(a.x, b.x)), y: Math.round(Math.min(a.y, b.y)), w: Math.round(Math.abs(a.x - b.x)), h: Math.round(Math.abs(a.y - b.y)) });
          const drawRect = (n, r) => Object.assign(n.style, { left: r.x + 'px', top: r.y + 'px', width: r.w + 'px', height: r.h + 'px' });
          const areaDown = e => {
            if (mode !== 'assert' || fromUi(e) || e.button !== 0) return;
            if (areaRect && e.altKey) { ignoreFrom = { x: e.clientX, y: e.clientY }; e.preventDefault(); return; }
            if (popOpen) return;
            areaFrom = { x: e.clientX, y: e.clientY, moved: false };
          };
          document.addEventListener('pointermove', e => {
            if (!areaFrom || mode !== 'assert') return;
            if (!areaFrom.moved && Math.hypot(e.clientX - areaFrom.x, e.clientY - areaFrom.y) > 8) areaFrom.moved = true;
            if (areaFrom.moved && ensureUi()) {
              if (!areaBox) { areaBox = mk('div', 'position:fixed;pointer-events:none;border:2px dashed #f9a825;background:rgba(249,168,37,.12);box-sizing:border-box'); ui.root.append(areaBox); }
              drawRect(areaBox, rectOf(areaFrom, { x: e.clientX, y: e.clientY })); hideBoxOnly();
            }
          }, true);
          const areaUp = e => {
            if (ignoreFrom && areaRect) {
              const r = rectOf(ignoreFrom, { x: e.clientX, y: e.clientY }); ignoreFrom = null;
              areaSuppress = true; setTimeout(() => { areaSuppress = false; }, 400);
              const x = Math.max(r.x, areaRect.x), y = Math.max(r.y, areaRect.y), w = Math.min(r.x + r.w, areaRect.x + areaRect.w) - x, h = Math.min(r.y + r.h, areaRect.y + areaRect.h) - y;
              if (w > 2 && h > 2) { const n = mk('div', 'position:fixed;pointer-events:none;background:rgba(0,0,0,.45);border:1px solid #888'); drawRect(n, { x, y, w, h }); ui.root.append(n); areaIgnore.push({ x: x - areaRect.x, y: y - areaRect.y, w, h, n }); showArea(); }
              return;
            }
            const a = areaFrom; areaFrom = null;
            if (!a || !a.moved || mode !== 'assert') return;
            areaSuppress = true; setTimeout(() => { areaSuppress = false; }, 400);
            areaRect = rectOf(a, { x: e.clientX, y: e.clientY });
            if (areaRect.w < 4 || areaRect.h < 4) { endArea(); return; }
            showArea();
          };
          const hideBoxOnly = () => { if (ui) { ui.box.style.display = 'none'; ui.tag.style.display = 'none'; } };
          const endArea = () => { areaRect = null; if (areaBox) { areaBox.remove(); areaBox = null; } areaIgnore.splice(0).forEach(i => i.n.remove()); };
          // the smallest element that holds the whole area (not the page itself), starting from the element in its middle
          const holderOf = r => {
            let el = document.elementFromPoint(r.x + r.w / 2, r.y + r.h / 2);
            while (el && el !== document.body && el !== document.documentElement) {
              const b = el.getBoundingClientRect();
              if (!(ui && ui.root && ui.root.contains(el)) && b.left <= r.x + 1 && b.top <= r.y + 1 && b.right >= r.x + r.w - 1 && b.bottom >= r.y + r.h - 1) return el;
              el = el.parentElement;
            }
            return null;
          };
          const showArea = () => {
            const r = areaRect;
            showSpec({ title: 'Picture check of the area ' + r.x + ',' + r.y + ' ' + r.w + '×' + r.h + (areaIgnore.length ? ' (' + areaIgnore.length + ' part(s) left out)' : ' — Alt+drag inside it: a part to leave out'), rows: [{ t: 'opt', i: 0, label: 'Find it anywhere (any size; values that change are left out and checked as text). Name:', val: 'area', btn: 'Add check' }, { t: 'opt', i: 2, label: 'Same place, same pixels (strict). Name:', val: 'area', btn: 'Add check' }, { t: 'opt', i: 1, label: 'Cancel' }] },
              { left: r.x, top: r.y, right: r.x + r.w, bottom: r.y + r.h }, ans => {
                if (ans.i === 0 || ans.i === 2) {
                  const ignores = areaIgnore.length ? '|' + areaIgnore.map(i => i.x + ',' + i.y + ',' + i.w + ',' + i.h).join('; ') : '';
                  // Find it anywhere: the smallest element round the area (a form, a panel) is where it is searched, and the area is kept relative to it (so it works in a frame too)
                  const holder = ans.i === 0 ? holderOf(r) : null;
                  const hb = holder ? holder.getBoundingClientRect() : null;
                  const extra = (hb ? Math.round(r.x - hb.left) + ',' + Math.round(r.y - hb.top) : r.x + ',' + r.y) + ',' + r.w + ',' + r.h + ignores;
                  const uid = ++uidN; added.push({ uid, text: 'Area picture ' + String(ans.v || 'area').slice(0, 30) });
                  send({ kind: ans.i === 0 ? 'expectimage' : 'expectarea', text: String(ans.v || 'area').trim() || 'area', extra, uid, ...(holder ? withAlts(holder) : {}) });
                }
                closePop(); endArea(); finish();
              });
          };
          // ---- search the page (/): the elements whose text or attributes hold the words light up; Enter takes the first
          let searchBox = null; const searchMarks = [];
          const clearSearch = () => { searchMarks.splice(0).forEach(n => n.remove()); };
          const openSearch = () => {
            if (!ensureUi()) return;
            if (!searchBox) {
              searchBox = mk('input', 'position:fixed;top:56px;left:50%;transform:translateX(-50%);width:300px;height:28px;box-sizing:border-box;border:2px solid #9c27b0;border-radius:6px;padding:0 8px;font:13px system-ui;background:#fff;color:#1a1a1a');
              searchBox.placeholder = 'search the page … (Enter: check the first, Esc: close)';
              searchBox.addEventListener('input', () => {
                clearSearch(); const q = searchBox.value.trim().toLowerCase(); if (q.length < 2) return;
                const hits = all('body *').filter(el => el.children.length === 0 || ['INPUT', 'SELECT', 'TEXTAREA', 'BUTTON', 'A'].includes(el.tagName)).filter(el => {
                  const words = [clean(el.innerText), el.value, el.id, el.getAttribute('name'), el.getAttribute('aria-label'), el.getAttribute('placeholder'), el.getAttribute('title')].filter(Boolean).join(' ').toLowerCase();
                  return words.includes(q);
                }).slice(0, 80);
                for (const el of hits) { const r = el.getBoundingClientRect(); if (!r.width && !r.height) continue; const n = mk('div', 'position:fixed;pointer-events:none;border:2px solid #9c27b0;background:rgba(156,39,176,.12);box-sizing:border-box'); drawRect(n, { x: r.left, y: r.top, w: r.width, h: r.height }); n.__el = el; ui.root.append(n); searchMarks.push(n); }
              });
              searchBox.addEventListener('keydown', e => {
                e.stopPropagation();
                if (e.key === 'Escape') { searchBox.remove(); searchBox = null; clearSearch(); }
                if (e.key === 'Enter' && searchMarks[0]) { const el = searchMarks[0].__el; searchBox.remove(); searchBox = null; clearSearch(); hotEl = el; showBox(el); act(el); }
              });
            }
            ui.root.append(searchBox); searchBox.focus();   // at once: a letter typed right after the slash belongs in the box
          };
          document.addEventListener('mousemove', e => {
            if ((mode !== 'assert' && mode !== 'pick' && mode !== 'wait') || popOpen || otherPop || fromUi(e)) return;
            const raw = e.composedPath()[0]; if (!(raw instanceof Element)) return;
            const el = target(raw, e.ctrlKey); if (el !== hotEl) { hotEl = el; tellHot(); showBox(el); }
          }, true);
          document.addEventListener('keydown', e => {
            if (mode === 'record' || mode === 'pause' || searchBox) return;   // the search box handles its own keys
            if (e.key === 'Escape') { e.preventDefault(); if (areaRect) { closePop(); endArea(); return; } clearMulti(); closePop(); hideBox(); finish(); return; }
            if (popOpen || fromUi(e) || e.ctrlKey || e.altKey || e.metaKey) return;
            const tag = (e.composedPath()[0] || {}).tagName; if (['INPUT', 'TEXTAREA', 'SELECT'].includes(tag) && e.key !== 'Enter') return;
            // the keyboard walks from the framed element (a hover menu stays open: nothing is clicked)
            const step = { ArrowUp: el => el.parentElement, ArrowDown: el => el.firstElementChild, ArrowLeft: el => el.previousElementSibling, ArrowRight: el => el.nextElementSibling }[e.key];
            if (step && hotEl) { const next = step(hotEl); if (next && next !== document.body && next !== document.documentElement && !(ui && next === ui.host)) { hotEl = next; showBox(next); } e.preventDefault(); e.stopImmediatePropagation(); return; }
            if (e.key === 'Enter' && mode === 'assert' && multi.length) { e.preventDefault(); e.stopImmediatePropagation(); showMany(); return; }
            if ((e.key === 'Enter' || e.key === 'p' || e.key === 'P') && hotEl) { e.preventDefault(); e.stopImmediatePropagation(); act(hotEl); return; }
            if (e.key === '/') { e.preventDefault(); e.stopImmediatePropagation(); openSearch(); }
          }, true);
          const clickable = el => el.closest('a[href], button, input[type=button], input[type=submit], input[type=reset], [role=button], [role=link], [role=menuitem], [role=tab], summary') || el;
          const isField = el => ['INPUT','TEXTAREA','SELECT'].includes(el.tagName);
          document.addEventListener('click', e => {
            if (mode !== 'record' || fromUi(e)) return;
            if (dragSuppress) { dragSuppress = false; return; }
            const el = e.composedPath()[0]; if (!(el instanceof Element)) return;
            const target = clickable(el);
            if (target === document.documentElement || target === document.body) return;   // a click on an empty area is no action worth recording
            if (target.tagName === 'SELECT' || target.tagName === 'OPTION' || (target.tagName === 'TEXTAREA')) return;
            if (target.tagName === 'INPUT' && !['button','submit','reset','image'].includes((target.type || '').toLowerCase())) return;   // fields are recorded by what is typed or ticked
            send({ kind: 'click', ...withAlts(target) });
          }, true);
          // a drag: press on one element, move, release on another (a node moved on its canvas, a line drawn from one connection point to the next): one action; the click that
          // the browser still sends after a drag that began and ended on one element is left out
          let dragFrom = null, dragSuppress = false;
          // pointer events, not mouse events: a diagram editor that handles pointerdown itself (and stops it) gets no mouse events for that press, but the pointer events are always sent
          document.addEventListener('pointerdown', e => {
            dragFrom = null;
            if (mode !== 'record' || fromUi(e) || e.button !== 0) return;
            const raw = e.composedPath()[0]; if (!(raw instanceof Element)) return;
            if (raw === document.documentElement || raw === document.body || ['INPUT', 'TEXTAREA', 'SELECT', 'OPTION'].includes(raw.tagName)) return;
            dragFrom = { x: e.clientX, y: e.clientY, el: raw, moved: false };
          }, true);
          document.addEventListener('pointermove', e => { if (dragFrom && !dragFrom.moved && Math.hypot(e.clientX - dragFrom.x, e.clientY - dragFrom.y) > 8) dragFrom.moved = true; }, true);
          // where in the element: the middle of a small one (a connection point: the spot is the dot, not where the mouse happened to be), pixels from the top left corner of a big one
          // (a canvas: a fraction of it moves when the window has another size), a fraction of the rest
          const spot = (el, x, y) => {
            const r = el.getBoundingClientRect();
            const axis = (size, pos) => !size ? '0.5' : size <= 30 ? '0.500' : size >= 400 ? String(Math.max(2, Math.round(pos))) : Math.max(0, Math.min(1, pos / size)).toFixed(3);
            return [axis(r.width, x - r.left), axis(r.height, y - r.top)];
          };
          const sendDrag = (from, fx, fy, end, ex, ey) => {
            dragSuppress = true; setTimeout(() => { dragSuppress = false; }, 300);
            const to = locate(end);
            send({ kind: 'drag', ...withAlts(from), tstrategy: to.strategy, trole: to.role || '', tvalue: to.value, ...(to.index !== undefined ? { tindex: to.index } : {}), text: [...spot(from, fx, fy), ...spot(end, ex, ey)].join(',') });
          };
          document.addEventListener('pointerup', e => {
            const d = dragFrom; dragFrom = null;
            if (!d || !d.moved || mode !== 'record' || fromUi(e) || e.button !== 0) return;
            let end = document.elementFromPoint(e.clientX, e.clientY);
            while (end && end.shadowRoot) { const inner = end.shadowRoot.elementFromPoint(e.clientX, e.clientY); if (!inner || inner === end) break; end = inner; }
            if (!end || (ui && end === ui.host)) return;
            if (String(window.getSelection()).length > 0 && (end === d.el || d.el.contains(end))) return;   // text marked with the mouse (it starts and ends in the same element) is no drag
            sendDrag(d.el, d.x, d.y, end, e.clientX, e.clientY);
          }, true);
          // a page that uses the browser's own drag and drop (an item of a palette that has draggable="true"): the browser then sends no mouse-move and no mouse-up, only dragstart and drop,
          // so these two make the same one action
          let nativeDrag = null;
          document.addEventListener('dragstart', e => {
            dragFrom = null;   // the mouse-up that would have ended this drag never comes
            nativeDrag = null;
            if (mode !== 'record' || fromUi(e)) return;
            const el = e.composedPath()[0]; if (!(el instanceof Element)) return;
            nativeDrag = { el, x: e.clientX, y: e.clientY };
          }, true);
          document.addEventListener('drop', e => {
            const d = nativeDrag; nativeDrag = null;
            if (!d || mode !== 'record' || fromUi(e)) return;
            const end = e.composedPath()[0]; if (!(end instanceof Element) || (ui && end === ui.host)) return;
            sendDrag(d.el, d.x, d.y, end, e.clientX, e.clientY);
          }, true);
          document.addEventListener('dragend', () => { nativeDrag = null; }, true);
          const onChange = e => {
            if (fromUi(e)) return;
            const el = e.composedPath()[0]; if (!(el instanceof Element) || !isField(el)) return;
            const type = (el.type || '').toLowerCase();
            if (el.tagName === 'SELECT') send({ kind: 'select', ...withAlts(el), text: el.selectedOptions[0] ? (el.selectedOptions[0].label || el.value) : el.value });
            else if (type === 'checkbox') send({ kind: el.checked ? 'check' : 'uncheck', ...withAlts(el) });
            else if (type === 'radio') send({ kind: 'check', ...withAlts(el) });
            else if (type === 'file') send({ kind: 'upload', ...withAlts(el), text: '' });   // the file itself is known to the recorder (the file box it showed), the page only sees the name
            else send({ kind: 'fill', ...withAlts(el), text: type === 'password' ? '' : el.value, secret: type === 'password' ? 'true' : '' });
          };
          document.addEventListener('change', onChange, true);
          // a "change" does not leave a shadow root, so every open one (now or created later) is listened to itself
          roots().forEach(r => { if (r !== document) r.addEventListener('change', onChange, true); });
          try {
            const attachShadow = Element.prototype.attachShadow;
            Element.prototype.attachShadow = function (init) { const r = attachShadow.call(this, init); if (init && init.mode === 'open') r.addEventListener('change', onChange, true); return r; };
          } catch (e) {}
          // Alt+A: add a check that the page shows the text selected on it
          document.addEventListener('keydown', e => {
            if (e.altKey && (e.key === 'a' || e.key === 'A')) {
              const picked = clean(String(window.getSelection())); if (picked) { send({ kind: 'seetext', text: picked }); e.preventDefault(); }
            }
          }, true);
          document.addEventListener('keydown', e => {
            if (mode !== 'record' || fromUi(e)) return;
            const el = e.composedPath()[0]; if (!(el instanceof Element)) return;
            if (e.key === 'Enter' && isField(el) && el.tagName !== 'TEXTAREA' && ['text','password','email','search','tel','url','number'].includes((el.type || 'text').toLowerCase())) {
              const secret = (el.type || '').toLowerCase() === 'password';
              send({ kind: 'fill', ...withAlts(el), text: secret ? '' : el.value, secret: secret ? 'true' : '' });
              send({ kind: 'press', ...withAlts(el), text: 'Enter' });
            }
          }, true);
        })();
        """;
}
