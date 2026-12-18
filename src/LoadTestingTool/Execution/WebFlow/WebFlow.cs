using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LoadTestingTool.Execution.WebFlow;

/// <summary>One value that is taken out of an answer so that a later request can use it as <c>{{name}}</c>.</summary>
/// <summary>A suggestion of the recording: the field, the browser's value, what it seems to be, and the formula each load user could send instead.</summary>
public sealed class HybridSuggestion
{
    public string Field { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string Why { get; set; } = string.Empty;
    public string Formula { get; set; } = string.Empty;
}

/// <summary>A path whose requests look like noise: how many there are and why.</summary>
public sealed class HybridNoise
{
    public string Path { get; set; } = string.Empty;
    public int Count { get; set; }
    public string Why { get; set; } = string.Empty;
}

public sealed class WebFlowExtract
{
    public string Name { get; set; } = string.Empty;
    /// <summary>body (a regular expression, its first group), json (a path such as <c>data.items[0].id</c>), header (the header's name) or url (a regular expression on the final address).</summary>
    public string From { get; set; } = "body";
    public string Pattern { get; set; } = string.Empty;
    /// <summary>The value the browser got in the recording: when the pattern finds nothing, the value is looked for at the same place in the answer.</summary>
    public string? Recorded { get; set; }
}

/// <summary>One recorded request. Text in the address, the headers and the body may hold <c>{{name}}</c>: a value taken out of an earlier answer, or a request column of the data row.</summary>
public sealed class WebFlowRequest
{
    public string Name { get; set; } = string.Empty;
    public string Method { get; set; } = "GET";
    public string Url { get; set; } = string.Empty;
    public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string? Body { get; set; }
    /// <summary>A multipart/form-data upload: its fields and files (replayed as a real multipart body, with a file of the row's own when it has one). Then Body is not used.</summary>
    public List<WebFlowPart>? Parts { get; set; }
    /// <summary>form, json or raw: how a value put into the body is written (url-encoded, JSON-escaped, as it is).</summary>
    public string BodyType { get; set; } = "raw";
    /// <summary>The status the answer must have; 0: any status below 400.</summary>
    public int ExpectStatus { get; set; }
    public List<WebFlowExtract> Extract { get; set; } = [];
    /// <summary>The recorded pause before this request.</summary>
    public int ThinkMs { get; set; }
    /// <summary>What the person did that sent this request ("Click button “Sign in”"): the requests of one action are one transaction with its own time.</summary>
    public string? Transaction { get; set; }
    /// <summary>A text the answer must hold (the recorded page's title): a sign-in or error page that comes back with 200 still fails. Empty: no such check.</summary>
    public string? ExpectText { get; set; }
    /// <summary>What the recording got (status, final address, the start of the answer), so a failed replay can be shown next to it.</summary>
    public int RecordedStatus { get; set; }
    public string? RecordedUrl { get; set; }
    public string? RecordedBody { get; set; }
}

public sealed class WebFlowDefinition
{
    public List<WebFlowRequest> Requests { get; set; } = [];
    /// <summary>For requests a Browser step made (hybrid load): the script they came from, so a changed script makes new ones.</summary>
    public string? Source { get; set; }
    /// <summary>What the recording suggests for values the load users would otherwise send as the browser sent them (a time stamp, a GUID, the Windows user …).</summary>
    public List<HybridSuggestion> Suggestions { get; set; } = [];
    /// <summary>Requests of the recording that look like noise for the load users (an empty page, a style file, a keep-alive call …), by path.</summary>
    public List<HybridNoise> Noise { get; set; } = [];
    /// <summary>Cookies the recording had that no answer set (page scripts made them); put into the session before the first request.</summary>
    public Dictionary<string, string> Cookies { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    public static WebFlowDefinition Parse(string json) => JsonSerializer.Deserialize<WebFlowDefinition>(json, Options) ?? new WebFlowDefinition();
    public string ToJson() => JsonSerializer.Serialize(this, Options);
}

/// <summary>The session of one data row: its cookies and its signed-in connections, shared by every WebFlow step of the row and by no other row.</summary>
public sealed class WebFlowSession
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<LoadTestingTool.Domain.ExecutionContext, WebFlowSession> Sessions = new();
    public HttpClient Client { get; }
    public System.Net.CookieContainer Jar { get; } = new();
    public bool CookiesAdded { get; set; }
    public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The workbook folder: where <c>{{$unique:customers.csv}}</c> finds its file (under Files).</summary>
    public string WorkspaceRoot { get; set; } = ".";
    /// <summary>Page resources (pictures, scripts, styles) already fetched in this session: a browser keeps them in its cache and does not fetch them again.</summary>
    public HashSet<string> Cached { get; } = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _unique = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The built-in values (name starts with $): <c>$guid</c>, <c>$timestamp</c> (milliseconds since 1970), <c>$unixtime</c> (seconds), <c>$now</c>
    /// (ISO 8601, UTC), <c>$today</c> (yyyy-MM-dd), <c>$random</c> (6 digits), and <c>$unique:file</c>: the next value of a file that no other user of
    /// any run has had (the same one for the whole data row). Null for other names.
    /// </summary>
    public string? BuiltIn(string name)
    {
        var n = name.Trim();
        if (!n.StartsWith('$')) return null;
        if (n.StartsWith("$unique:", StringComparison.OrdinalIgnoreCase))
        {
            var file = n[8..].Trim();
            lock (_unique) { if (!_unique.TryGetValue(file, out var value)) _unique[file] = value = UniqueValues.Next(WorkspaceRoot, file); return value; }
        }
        // {{$now:yyyyMMddHHmmss}}: the local time in a .NET format; {{$utcnow:…}} in UTC; {{$random:1000-9999}}: a whole number in that range
        if (n.StartsWith("$now:", StringComparison.OrdinalIgnoreCase)) return DateTime.Now.ToString(n[5..], System.Globalization.CultureInfo.InvariantCulture);
        if (n.StartsWith("$utcnow:", StringComparison.OrdinalIgnoreCase)) return DateTime.UtcNow.ToString(n[8..], System.Globalization.CultureInfo.InvariantCulture);
        if (n.StartsWith("$random:", StringComparison.OrdinalIgnoreCase))
        {
            var range = n[8..].Split('-', 2, StringSplitOptions.TrimEntries);
            if (range.Length == 2 && long.TryParse(range[0], out var low) && long.TryParse(range[1], out var high) && high >= low)
                return Random.Shared.NextInt64(low, high + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            throw new InvalidDataException($"{{{{{n}}}}}: give the range as low-high, for example $random:1000-9999.");
        }
        return n.ToLowerInvariant() switch
        {
            "$guid" => Guid.NewGuid().ToString(),
            "$timestamp" => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture),
            "$unixtime" => DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture),
            "$now" => DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture),
            "$today" => DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            "$random" => Random.Shared.Next(100000, 1000000).ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => throw new InvalidDataException($"{{{{{n}}}}} is not a built-in value: use $guid, $timestamp, $unixtime, $now, $now:format, $utcnow:format, $today, $random, $random:low-high or $unique:file."),
        };
    }

    private WebFlowSession(bool windowsSignIn, bool followRedirects, System.Net.ICredentials? account)
    {
        var handler = new SocketsHttpHandler
        {
            UseCookies = true, CookieContainer = Jar, AllowAutoRedirect = followRedirects, MaxAutomaticRedirections = 20,
            AutomaticDecompression = System.Net.DecompressionMethods.All, PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30), PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        if (windowsSignIn) handler.Credentials = account ?? System.Net.CredentialCache.DefaultCredentials;
        Client = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public static WebFlowSession For(LoadTestingTool.Domain.ExecutionContext context, bool windowsSignIn, bool followRedirects)
        => Sessions.GetValue(context, _ => new WebFlowSession(windowsSignIn, followRedirects, WindowsAccount(context.Snapshot())));

    /// <summary>
    /// The Windows account a data row signs in with: the columns WindowsUser (DOMAIN\user or user@domain) and WindowsPassword (keep it a secret,
    /// ${NAME}). Null when the row has none: the account that runs the test signs in.
    /// </summary>
    public static System.Net.NetworkCredential? WindowsAccount(IReadOnlyDictionary<string, object?> row)
    {
        string? Cell(string name) => row.FirstOrDefault(r => r.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value?.ToString();
        var user = Cell("WindowsUser");
        var password = Cell("WindowsPassword");
        if (string.IsNullOrWhiteSpace(user) || password is null) return null;
        var slash = user.IndexOf('\\');
        return slash > 0 ? new System.Net.NetworkCredential(user[(slash + 1)..], password, user[..slash]) : new System.Net.NetworkCredential(user, password);
    }

    /// <summary>What a {{= formula }} can use: the row's columns, and over them the values taken from the answers so far.</summary>
    private Dictionary<string, string> FormulaValuesOf(IReadOnlyDictionary<string, object?> row)
    {
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, cell) in row) if (cell is not null) all[key] = Convert.ToString(cell, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        lock (Values) foreach (var (key, value) in Values) all[key] = value;
        return all;
    }

    private static readonly Regex Placeholder = new(@"\{\{\s*([^{}]+?)\s*\}\}", RegexOptions.Compiled);

    /// <summary>Fills <c>{{name}}</c> from the values taken out of earlier answers, then from the data row's request columns. <paramref name="encoding"/>: url, json or raw.</summary>
    public string Fill(string text, IReadOnlyDictionary<string, object?> row, string encoding = "raw")
    {
        if (string.IsNullOrEmpty(text) || !text.Contains("{{", StringComparison.Ordinal)) return text;
        return Placeholder.Replace(text, m =>
        {
            var name = m.Groups[1].Value;
            string? value = name.StartsWith('=') ? WebFlowFormula.Evaluate(name[1..].Trim(), FormulaValuesOf(row)) : BuiltIn(name) ?? (Values.TryGetValue(name, out var taken) ? taken : row.TryGetValue(name, out var cell) && cell is not null ? Convert.ToString(cell, System.Globalization.CultureInfo.InvariantCulture) : null);
            if (value is null) throw new InvalidDataException($"No value for {{{{{name}}}}}: it is neither taken out of an earlier answer nor a request column of this row.");
            return encoding switch { "url" => Uri.EscapeDataString(value), "json" => JsonSerializer.Serialize(value)[1..^1], _ => value };
        });
    }
}

/// <summary>
/// Test data that each user gets only once (a customer number, an order to cancel): the values are the lines of a file in the workbook's Files folder
/// (the first column of a .csv, a header line is skipped when it is not like the values); a position file in Files/.used says how far the runs have come.
/// It is locked while it is read and written, so parallel rows and several runners on this computer never get the same value.
/// </summary>
public static class UniqueValues
{
    public static string Next(string workspaceRoot, string name)
    {
        var folder = Path.Combine(workspaceRoot, "Files");
        var file = new[] { name, name + ".csv", name + ".txt" }.Select(n => Path.IsPathRooted(n) ? n : Path.Combine(folder, n)).FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException($"{{{{$unique:{name}}}}}: there is no file {name} (or {name}.csv, {name}.txt) in {folder}.");
        var values = Values(file);
        var used = Path.Combine(Path.GetDirectoryName(file)!, ".used");
        Directory.CreateDirectory(used);
        var position = Path.Combine(used, Path.GetFileName(file) + ".pos");
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(position, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                using var reader = new StreamReader(stream, leaveOpen: true);
                var at = int.TryParse(reader.ReadToEnd().Trim(), out var n) ? n : 0;
                if (at >= values.Count) throw new InvalidDataException($"All {values.Count} values of {Path.GetFileName(file)} are used. Add values, or delete {position} to start from the first one again.");
                stream.SetLength(0);
                using var writer = new StreamWriter(stream);
                writer.Write((at + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
                return values[at];
            }
            catch (IOException) when (attempt < 200) { Thread.Sleep(10 + Random.Shared.Next(20)); }   // another row or runner has it just now
        }
    }

    public static List<string> Values(string file)
    {
        var lines = File.ReadAllLines(file).Select(l => l.Split([',', ';', '\t'])[0].Trim().Trim('"')).Where(l => l.Length > 0).ToList();
        // a header ("CustomerNo") above numbers or codes is not a value
        if (lines.Count > 1 && !lines[0].Any(char.IsDigit) && lines.Skip(1).Take(5).All(l => l.Any(char.IsDigit))) lines.RemoveAt(0);
        return lines;
    }
}
