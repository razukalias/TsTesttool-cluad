using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LoadTestingTool.Execution.WebFlow;

/// <summary>One value that is taken out of an answer so that a later request can use it as <c>{{name}}</c>.</summary>
public sealed class WebFlowExtract
{
    public string Name { get; set; } = string.Empty;
    /// <summary>body (a regular expression, its first group), json (a path such as <c>data.items[0].id</c>), header (the header's name) or url (a regular expression on the final address).</summary>
    public string From { get; set; } = "body";
    public string Pattern { get; set; } = string.Empty;
}

/// <summary>One recorded request. Text in the address, the headers and the body may hold <c>{{name}}</c>: a value taken out of an earlier answer, or a request column of the data row.</summary>
public sealed class WebFlowRequest
{
    public string Name { get; set; } = string.Empty;
    public string Method { get; set; } = "GET";
    public string Url { get; set; } = string.Empty;
    public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string? Body { get; set; }
    /// <summary>form, json or raw: how a value put into the body is written (url-encoded, JSON-escaped, as it is).</summary>
    public string BodyType { get; set; } = "raw";
    /// <summary>The status the answer must have; 0: any status below 400.</summary>
    public int ExpectStatus { get; set; }
    public List<WebFlowExtract> Extract { get; set; } = [];
    /// <summary>The recorded pause before this request.</summary>
    public int ThinkMs { get; set; }
}

public sealed class WebFlowDefinition
{
    public List<WebFlowRequest> Requests { get; set; } = [];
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

    private WebFlowSession(bool windowsSignIn, bool followRedirects)
    {
        var handler = new SocketsHttpHandler
        {
            UseCookies = true, CookieContainer = Jar, AllowAutoRedirect = followRedirects, MaxAutomaticRedirections = 20,
            AutomaticDecompression = System.Net.DecompressionMethods.All, PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30), PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        if (windowsSignIn) handler.Credentials = System.Net.CredentialCache.DefaultCredentials;
        Client = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public static WebFlowSession For(LoadTestingTool.Domain.ExecutionContext context, bool windowsSignIn, bool followRedirects)
        => Sessions.GetValue(context, _ => new WebFlowSession(windowsSignIn, followRedirects));

    private static readonly Regex Placeholder = new(@"\{\{\s*([^{}]+?)\s*\}\}", RegexOptions.Compiled);

    /// <summary>Fills <c>{{name}}</c> from the values taken out of earlier answers, then from the data row's request columns. <paramref name="encoding"/>: url, json or raw.</summary>
    public string Fill(string text, IReadOnlyDictionary<string, object?> row, string encoding = "raw")
    {
        if (string.IsNullOrEmpty(text) || !text.Contains("{{", StringComparison.Ordinal)) return text;
        return Placeholder.Replace(text, m =>
        {
            var name = m.Groups[1].Value;
            string? value = Values.TryGetValue(name, out var taken) ? taken : row.TryGetValue(name, out var cell) && cell is not null ? Convert.ToString(cell, System.Globalization.CultureInfo.InvariantCulture) : null;
            if (value is null) throw new InvalidDataException($"No value for {{{{{name}}}}}: it is neither taken out of an earlier answer nor a request column of this row.");
            return encoding switch { "url" => Uri.EscapeDataString(value), "json" => JsonSerializer.Serialize(value)[1..^1], _ => value };
        });
    }
}
