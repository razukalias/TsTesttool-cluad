using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace LoadTestingTool.MockServer;

/// <summary>A response header, as a name and a value (the value may contain {{templates}}).</summary>
public sealed class MockHeader
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
}

/// <summary>
/// An extra rule a request must meet for a route to apply. Source says where the value comes from:
/// query, header, cookie (Name: the cookie), path (Name: a {value} of the path pattern), method (the HTTP verb), body (the whole body),
/// json (a path such as order.lines[0].sku in a JSON body), xml (a path such as GetOrder.Id in an XML or SOAP body),
/// graphql (Name: operation, type or field), soap (Name: operation, action or version) or state (Name: a scenario; its current state).
/// Op compares it: equals, notequals, contains, notcontains, startswith, endswith, regex, gt, ge, lt, le (numbers or dates),
/// between (Value "10..20"), in / notin (Value "A,B,C"), exists, notexists.
/// Conditions with the same Group are alternatives (at least one must hold); conditions without a group must all hold.
/// </summary>
public sealed class MockCondition
{
    public string Source { get; set; } = "query";
    public string Name { get; set; } = "";
    public string Op { get; set; } = "equals";
    public string Value { get; set; } = "";
    /// <summary>Compare text without regard to upper/lower case (contains always ignores case).</summary>
    public bool IgnoreCase { get; set; }
    /// <summary>Empty: this condition must hold. A name: one of the conditions with that name must hold ("or").</summary>
    public string Group { get; set; } = "";
}

/// <summary>After a route answers, a scenario moves to a new state (for example "cart" → "has-items"); a "state" condition tests it.</summary>
public sealed class MockStateChange
{
    public string Scenario { get; set; } = "";
    public string State { get; set; } = "";
}

/// <summary>
/// The route works with a SQLite database before it answers: Sql runs with Parameters (name → template, for example id → {{path.id}};
/// every path value is also a parameter by its own name). Its rows fill {{row}}, {{row.column}}, {{rows}} and {{rowcount}};
/// {{affected}} and {{lastid}} tell what an insert, update or delete did. Database is a file in the server's folder (Databases/shop.db).
/// </summary>
public sealed class MockDataAction
{
    public string Database { get; set; } = "";
    public string Sql { get; set; } = "";
    public Dictionary<string, string> Parameters { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Above 0: when the SQL finds or changes nothing, answer this status with <see cref="NotFoundBody"/> instead.</summary>
    public int NotFoundStatus { get; set; }
    public string NotFoundBody { get; set; } = "";
}

/// <summary>A message the server sends by itself to every client connected to Path (a WS or SIGNALR route). Path, Event and Body may use {{templates}} of the request that caused it.</summary>
public sealed class MockPush
{
    public string Path { get; set; } = "";
    /// <summary>SignalR: the name of the event; Body is its argument, or a JSON list of them.</summary>
    public string Event { get; set; } = "";
    public string Body { get; set; } = "";
    public int DelayMs { get; set; }
}

/// <summary>What the server sends back. Body and header values may use {{templates}}; BodyFile (inside the config folder) replaces Body.</summary>
public sealed class MockResponse
{
    public int Status { get; set; } = 200;
    public string ContentType { get; set; } = "application/json";
    public List<MockHeader> Headers { get; set; } = [];
    public string Body { get; set; } = "";
    public string BodyFile { get; set; } = "";
    /// <summary>Response time: wait this long (ms) before answering.</summary>
    public int DelayMs { get; set; }
    /// <summary>When above DelayMs, each answer waits a random time between DelayMs and this (ms), like a real service.</summary>
    public int DelayMaxMs { get; set; }
}

/// <summary>One route: the first enabled route whose method, path and conditions all fit the request answers it.</summary>
public sealed class MockRoute
{
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>A verb (GET, POST, PUT, PATCH, DELETE, HEAD, OPTIONS or any token) or ANY.</summary>
    public string Method { get; set; } = "ANY";
    /// <summary>/orders/{id} takes a segment as a named value, * one segment, and a trailing /** the rest of the path.</summary>
    public string Path { get; set; } = "/";
    public List<MockCondition> Conditions { get; set; } = [];
    public MockResponse Response { get; set; } = new();
    /// <summary>Chance (0-100) that a request fails instead of getting the response.</summary>
    public int FailurePercent { get; set; }
    /// <summary>A failure closes the connection instead of answering 500.</summary>
    public bool DropConnection { get; set; }
    /// <summary>Answers for the 1st, 2nd, 3rd … request this route gets; after the last one, <see cref="Response"/> (or the list again with <see cref="SequenceLoop"/>).</summary>
    public List<MockResponse> Sequence { get; set; } = [];
    public bool SequenceLoop { get; set; }
    /// <summary>Scenario states set after this route has answered.</summary>
    public List<MockStateChange> SetState { get; set; } = [];
    /// <summary>Optional SQL against a mock database, run before the answer is made.</summary>
    public MockDataAction? Data { get; set; }
    /// <summary>Optional message to everybody connected to a WS or SIGNALR route, sent after this route has answered.</summary>
    public MockPush? Push { get; set; }

    public string Title => string.IsNullOrWhiteSpace(Name) ? $"{Method} {Path}" : Name;
}

public sealed class MockServerConfig
{
    public string Name { get; set; } = "Mock server";
    public int Port { get; set; } = 8099;
    /// <summary>False: only this computer (127.0.0.1) can connect. True: every network address (Windows may need administrator rights).</summary>
    public bool AllInterfaces { get; set; }
    /// <summary>Put in front of every route path, for example /api/v1.</summary>
    public string BasePath { get; set; } = "";
    public List<MockRoute> Routes { get; set; } = [];
    /// <summary>The answer when no route fits.</summary>
    public MockResponse Fallback { get; set; } = new() { Status = 404, Body = "{\"error\":\"No route matched {{method}} {{path}}\"}" };
    public int LogLimit { get; set; } = 2000;
    /// <summary>Added to every answer's own delay (ms): a slow network for the whole server.</summary>
    public int ExtraDelayMs { get; set; }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = JsonIgnoreCondition.Never };

    public string ToJson() => JsonSerializer.Serialize(this, Options);
    public static MockServerConfig FromJson(string json) => JsonSerializer.Deserialize<MockServerConfig>(json, Options) ?? new MockServerConfig();
    /// <summary>Reads the server file (the settings) and the routes folder next to it (<see cref="MockRouteFolder.FolderFor"/>); a file without such a folder keeps the routes written in it.</summary>
    public static MockServerConfig Load(string path)
    {
        var config = FromJson(File.ReadAllText(path));
        var folder = MockRouteFolder.FolderFor(path);
        if (Directory.Exists(folder)) config.Routes = MockRouteFolder.Read(folder);
        return config;
    }

    /// <summary>Writes the settings to the file and every route as files in the routes folder next to it: the payload as json, html, xml … in a folder per path segment.</summary>
    public void Save(string path)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        var settings = System.Text.Json.Nodes.JsonNode.Parse(ToJson())!.AsObject();
        settings.Remove("Routes");
        File.WriteAllText(path, settings.ToJsonString(Options));
        MockRouteFolder.Write(MockRouteFolder.FolderFor(path), Routes);
    }

    private static readonly Regex Token = new("^[!#$%&'*+.^_`|~0-9A-Za-z-]+$", RegexOptions.Compiled);
    public static readonly string[] Sources = ["query", "header", "cookie", "path", "method", "body", "json", "xml", "graphql", "soap", "state"];
    public static readonly string[] Ops = ["equals", "notequals", "contains", "notcontains", "startswith", "endswith", "regex", "gt", "ge", "lt", "le", "between", "in", "notin", "exists", "notexists"];
    /// <summary>Operators that compare numbers (or dates) instead of text.</summary>
    public static readonly string[] NumberOps = ["gt", "ge", "lt", "le", "between"];

    /// <summary>Everything wrong with the setup, in plain words; empty when the server can start.</summary>
    public List<string> Validate()
    {
        var problems = new List<string>();
        if (Port is < 1 or > 65535) problems.Add($"Port {Port} must be between 1 and 65535.");
        if (BasePath.Length > 0 && !BasePath.StartsWith('/')) problems.Add("The base path must start with /.");
        if (ExtraDelayMs < 0) problems.Add("The extra latency cannot be negative.");
        CheckResponse(Fallback, "The no-match response", problems);
        for (var i = 0; i < Routes.Count; i++)
        {
            var route = Routes[i];
            var label = $"Route {i + 1} ({route.Title})";
            if (string.IsNullOrWhiteSpace(route.Method) || (!route.Method.Equals("ANY", StringComparison.OrdinalIgnoreCase) && !Token.IsMatch(route.Method))) problems.Add($"{label}: '{route.Method}' is not an HTTP method.");
            var compiled = route.Path.StartsWith('/') ? MockPath.Compile(route.Path) : null;
            if (!route.Path.StartsWith('/')) problems.Add($"{label}: the path must start with /.");
            else if (compiled is null) problems.Add($"{label}: the path '{route.Path}' is not valid ({{name}} names may use letters, digits and _; ** only at the end).");
            if (route.FailurePercent is < 0 or > 100) problems.Add($"{label}: the failure chance must be 0-100.");
            foreach (var condition in route.Conditions)
            {
                var source = condition.Source.Trim().ToLowerInvariant();
                var op = condition.Op.Trim().ToLowerInvariant();
                if (!Sources.Contains(source)) { problems.Add($"{label}: condition source '{condition.Source}' must be one of {string.Join(", ", Sources)}."); continue; }
                if (source == "graphql" && condition.Name.Trim().Length > 0 && !MockGraphQl.Parts.Contains(condition.Name.Trim(), StringComparer.OrdinalIgnoreCase)) problems.Add($"{label}: a graphql condition tests operation, type or field (not '{condition.Name}').");
                if (source == "soap" && condition.Name.Trim().Length > 0 && !MockSoap.Parts.Contains(condition.Name.Trim(), StringComparer.OrdinalIgnoreCase)) problems.Add($"{label}: a soap condition tests operation, action or version (not '{condition.Name}').");
                if (source is "query" or "header" or "cookie" or "path" or "json" or "xml" or "state" && condition.Name.Trim().Length == 0) problems.Add($"{label}: a {source} condition needs a name (which {(source == "state" ? "scenario" : source == "path" ? "path value" : source + " value")}).");
                if (source == "path" && compiled is not null && condition.Name.Trim().Length > 0 && !compiled.GetGroupNames().Contains(condition.Name.Trim(), StringComparer.OrdinalIgnoreCase)) problems.Add($"{label}: the path '{route.Path}' has no {{{condition.Name.Trim()}}} value to test.");
                if (!Ops.Contains(op)) { problems.Add($"{label}: condition '{condition.Op}' must be one of {string.Join(", ", Ops)}."); continue; }
                if (op == "regex")
                {
                    try { _ = new Regex(condition.Value); } catch (ArgumentException) { problems.Add($"{label}: '{condition.Value}' is not a valid regular expression."); }
                }
                else if (op == "between")
                {
                    if (MockCompare.Range(condition.Value) is null) problems.Add($"{label}: 'between' needs two numbers or dates such as 10..20 (got '{condition.Value}').");
                }
                else if (NumberOps.Contains(op) && !MockCompare.IsComparable(condition.Value)) problems.Add($"{label}: '{condition.Op}' compares numbers or dates; '{condition.Value}' is neither.");
                else if (op is "in" or "notin" && MockCompare.List(condition.Value).Count == 0) problems.Add($"{label}: '{condition.Op}' needs a list such as A,B,C.");
            }
            for (var n = 0; n < route.Sequence.Count; n++) CheckResponse(route.Sequence[n], $"{label}, answer {n + 1} of the sequence", problems);
            foreach (var change in route.SetState) if (string.IsNullOrWhiteSpace(change.Scenario)) problems.Add($"{label}: a state change has no scenario name.");
            if (route.Data is { } data)
            {
                if (string.IsNullOrWhiteSpace(data.Database)) problems.Add($"{label}: the database action has no database file.");
                if (string.IsNullOrWhiteSpace(data.Sql)) problems.Add($"{label}: the database action has no SQL.");
                if (data.NotFoundStatus != 0 && data.NotFoundStatus is < 100 or > 599) problems.Add($"{label}: the not-found status {data.NotFoundStatus} must be 100-599 (or 0 for none).");
            }
            CheckResponse(route.Response, label, problems);
        }
        return problems;
    }

    private static void CheckResponse(MockResponse response, string label, List<string> problems)
    {
        if (response.Status is < 100 or > 599) problems.Add($"{label}: status {response.Status} must be 100-599.");
        if (response.DelayMs < 0 || response.DelayMaxMs < 0) problems.Add($"{label}: the delay cannot be negative.");
        else if (response.DelayMaxMs > 0 && response.DelayMaxMs < response.DelayMs) problems.Add($"{label}: the longest delay ({response.DelayMaxMs} ms) is shorter than the shortest ({response.DelayMs} ms).");
        foreach (var header in response.Headers) if (string.IsNullOrWhiteSpace(header.Name)) problems.Add($"{label}: a response header has no name.");
    }
}

/// <summary>Points the URLs of an instance at a mock server.</summary>
public static class MockUrls
{
    private static readonly Regex Absolute = new(@"^(?<scheme>(?:http|ws)s?://)(?<host>[^/?#<>\s]+)(?<rest>.*)$", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly string[] Local = ["127.0.0.1", "localhost", "[::1]", "0.0.0.0"];

    /// <summary>The origin (scheme://host:port) of an absolute http(s) or ws(s) URL (a live address gives its web origin), or null (placeholders such as &lt;From_…&gt; in the host part give null).</summary>
    public static string? OriginOf(string url)
    {
        var m = Absolute.Match(url.Trim());
        return m.Success ? (Http(m.Groups["scheme"].Value) + m.Groups["host"].Value).ToLowerInvariant() : null;
    }

    /// <summary>The web address behind a live one: ws:// is http://, wss:// is https://.</summary>
    private static string Http(string scheme) => scheme.ToLowerInvariant() switch { "ws://" => "http://", "wss://" => "https://", _ => scheme };

    public static bool IsLocal(string origin)
    {
        var host = origin[(origin.IndexOf("://", StringComparison.Ordinal) + 3)..];
        var colon = host.StartsWith('[') ? host.IndexOf("]:", StringComparison.Ordinal) + 1 : host.IndexOf(':');
        if (colon > 0) host = host[..colon];
        return Local.Contains(host, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The URL with its origin replaced by <paramref name="origin"/>, or null when it stays as it is (not absolute, or another host and remote ones are not wanted).</summary>
    public static string? Repoint(string url, string origin, bool includeRemote)
    {
        var m = Absolute.Match(url.Trim());
        if (!m.Success) return null;
        var current = (m.Groups["scheme"].Value + m.Groups["host"].Value);
        if (!includeRemote && !IsLocal(current)) return null;
        var live = m.Groups["scheme"].Value.StartsWith("ws", StringComparison.OrdinalIgnoreCase);
        var fresh = (live && origin.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? "ws" + origin[4..] : origin).TrimEnd('/') + m.Groups["rest"].Value;
        return fresh == url.Trim() ? null : fresh;
    }
}
