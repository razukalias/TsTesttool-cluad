using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LoadTestingTool.Domain;

namespace LoadTestingTool.Execution.WebFlow;

/// <summary>
/// The WebFlow step: replays recorded HTTP requests one after the other as one user (cookies and the Windows sign-in are kept between them, per data row).
/// The answer of every request can give values to the later ones. Each request is a pass/fail row; the response sheet can judge the last status, each request's status and the values taken out.
/// </summary>
public sealed class WebFlowStepExecutor : IStepExecutor
{
    public StepType StepType => StepType.WebFlow;
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase) { "host", "content-length", "cookie", "connection", "transfer-encoding", "accept-encoding", "proxy-connection", "upgrade-insecure-requests" };
    private const int MaxBodyChars = 4_000_000;

    public async Task<StepResult> ExecuteAsync(StepExecutionRequest request)
    {
        var started = Stopwatch.GetTimestamp();
        var result = new StepResult { StepType = StepType, StepName = request.Step.StepName, LogMethod = "WebFlow" };
        try
        {
            var options = StepConfig.Read<WebFlowStepOptions>(request.Step);
            var json = string.IsNullOrWhiteSpace(request.TemplateText) ? options.Inline : request.TemplateText;
            if (!string.IsNullOrWhiteSpace(options.Source)) json = await File.ReadAllTextAsync(WorkspaceGuard.Resolve(request.WorkspaceRoot, options.Source), request.CancellationToken);
            if (string.IsNullOrWhiteSpace(json)) throw new InvalidDataException("A WebFlow step needs the recorded requests (the Template, a .json file, or Inline in the step settings).");
            var flow = WebFlowDefinition.Parse(json);
            if (flow.Requests.Count == 0) throw new InvalidDataException("The WebFlow has no requests.");
            result.RequestText = string.Join(Environment.NewLine, flow.Requests.Select(r => $"{r.Method} {r.Url}"));
            result.LogBody = result.RequestText;
            var stop = !options.StopOnError.Equals("no", StringComparison.OrdinalIgnoreCase);
            var session = WebFlowSession.For(request.Context, !options.WindowsSignIn.Equals("no", StringComparison.OrdinalIgnoreCase), options.FollowRedirects.Equals("yes", StringComparison.OrdinalIgnoreCase));
            AddCookies(session, flow);
            var row = request.Context.Snapshot();
            var rows = new JsonArray();
            var ok = true;
            var n = 0;
            foreach (var item in flow.Requests)
            {
                n++;
                var label = string.IsNullOrWhiteSpace(item.Name) ? $"{n} {item.Method} {ShortPath(item.Url)}" : item.Name;
                var line = new JsonObject { ["n"] = n, ["name"] = label, ["method"] = item.Method };
                try
                {
                    var pause = n == 1 ? 0 : options.WaitBetweenMs > 0
                        ? (options.WaitBetweenMaxMs > options.WaitBetweenMs ? Random.Shared.Next(options.WaitBetweenMs, options.WaitBetweenMaxMs + 1) : options.WaitBetweenMs)
                        : options.Think.Equals("yes", StringComparison.OrdinalIgnoreCase) && item.ThinkMs > 0 ? Math.Min(item.ThinkMs, Math.Max(0, options.MaxThinkMs)) : 0;
                    if (pause > 0) await Task.Delay(pause, request.CancellationToken);
                    var ((status, ms, headers, body, finalUrl), tries) = await SendRetryingAsync(session, item, row, options, request.CancellationToken);
                    if (tries > 1) line["tries"] = tries;
                    line["url"] = finalUrl; line["status"] = status; line["ms"] = ms; line["bytes"] = body.Length;
                    var good = item.ExpectStatus > 0 ? status == item.ExpectStatus : status < 400;
                    result.Checks.Add(new StepCheck(label, good, item.ExpectStatus > 0 ? item.ExpectStatus.ToString() : "below 400", status.ToString(), good ? string.Empty : $"{item.Method} {ShortPath(finalUrl)} answered {status}"));
                    result.StatusCode = status;
                    if (!good) { ok = false; if (stop) { rows.Add(line); result.ErrorMessage = $"Request {n} ({item.Method} {ShortPath(finalUrl)}) answered {status}."; goto done; } }
                    foreach (var take in item.Extract)
                    {
                        var value = Take(take, body, headers, finalUrl);
                        if (value is null) { line["missing"] = (line["missing"]?.GetValue<string>() ?? string.Empty) + take.Name + " "; if (result.ErrorMessage.Length == 0) result.ErrorMessage = $"Request {n} ({item.Method} {ShortPath(finalUrl)}): the value {take.Name} was not found in the answer."; result.Checks.Add(new StepCheck($"{label}: value {take.Name}", false, take.Pattern, "not found", $"The value {take.Name} was not found in the answer of {label}.")); ok = false; if (stop) { rows.Add(line); goto done; } }
                        else { session.Values[take.Name] = value; result.Outputs[take.Name] = value; }
                    }
                    result.StatusCode = status;
                    result.ResponseHeaders.Clear();
                    foreach (var h in headers) result.ResponseHeaders[h.Key] = h.Value;
                    result.ResponseText = string.Empty;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !request.CancellationToken.IsCancellationRequested)
                {
                    line["error"] = ex is OperationCanceledException ? "timed out" : ex.Message;
                    result.Checks.Add(new StepCheck(label, false, string.Empty, string.Empty, $"{label}: {line["error"]}"));
                    ok = false;
                    rows.Add(line);
                    result.ErrorMessage = $"Request {n} ({item.Method} {ShortPath(item.Url)}): {line["error"]}";
                    if (stop) goto done;
                    continue;
                }
                rows.Add(line);
            }
        done:
            var body2 = new JsonObject { ["status"] = result.StatusCode, ["requests"] = rows };
            foreach (var value in session.Values) body2[value.Key] = value.Value;
            result.ResponseText = body2.ToJsonString();
            result.Succeeded = ok;
            result.Actions = Actions(flow, rows, result.Checks);
            if (!ok && result.ErrorMessage.Length == 0) result.ErrorMessage = "A request did not get the expected answer.";
        }
        catch (Exception ex) { result.ErrorMessage = ex.Message; }
        result.DurationMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return result;
    }

    /// <summary>The requests of the flow as actions of the step: each one passed or failed (a wrong answer, an error, a value that could not be taken out), the rest after a stop did not run.</summary>
    private static List<StepAction> Actions(WebFlowDefinition flow, JsonArray rows, IReadOnlyList<StepCheck> checks)
    {
        var list = new List<StepAction>();
        for (var i = 0; i < flow.Requests.Count; i++)
        {
            var item = flow.Requests[i];
            var shown = $"{item.Method} {item.Url}";
            if (i >= rows.Count) { list.Add(new StepAction(i + 1, item.Name, shown, "notrun", 0, string.Empty)); continue; }
            var line = rows[i]!.AsObject();
            var status = line["status"]?.GetValue<int>() ?? 0;
            var ms = line["ms"]?.GetValue<long>() ?? 0;
            var error = line["error"]?.GetValue<string>() ?? string.Empty;
            var check = i < checks.Count ? checks[i] : null;
            if (error.Length == 0 && check is { Passed: false }) error = check.Message;
            if (error.Length == 0 && line["missing"] is not null) error = $"Could not take out: {line["missing"]!.GetValue<string>().Trim()}";
            var url = line["url"]?.GetValue<string>() ?? item.Url;
            var tried = line["tries"]?.GetValue<int>() ?? 1;
            list.Add(new StepAction(i + 1, item.Name, (status > 0 ? $"{item.Method} {url}  →  {status}" : shown) + (tried > 1 ? $"   (sent {tried} times)" : string.Empty), error.Length > 0 ? "failed" : "passed", ms, error));
        }
        return list;
    }

    /// <summary>The cookies the recording had that no answer set are put into the session (once), for the address of the first request.</summary>
    private static void AddCookies(WebFlowSession session, WebFlowDefinition flow)
    {
        if (session.CookiesAdded || flow.Cookies.Count == 0 || flow.Requests.Count == 0) return;
        session.CookiesAdded = true;
        if (!Uri.TryCreate(flow.Requests[0].Url, UriKind.Absolute, out var first)) return;
        foreach (var cookie in flow.Cookies)
        {
            try { if (session.Jar.GetCookies(first)[cookie.Key] is null) session.Jar.Add(first, new System.Net.Cookie(cookie.Key, cookie.Value, "/", first.Host)); }
            catch (System.Net.CookieException) { /* a name the cookie jar refuses */ }
        }
    }

    /// <summary>Sends the request; when it fails (a connection error, a time-out, a wrong answer) it is sent again up to RetryCount times after RetryWaitMs. Returns the last answer and how many times it was sent. The last error is thrown.</summary>
    private static async Task<((int Status, long Ms, Dictionary<string, string> Headers, string Body, string FinalUrl) Answer, int Tries)> SendRetryingAsync(WebFlowSession session, WebFlowRequest item, IReadOnlyDictionary<string, object?> row, WebFlowStepOptions options, CancellationToken cancel)
    {
        var retries = Math.Max(0, options.RetryCount);
        var anyFailure = options.RetryOn.Equals("any failure", StringComparison.OrdinalIgnoreCase) || options.RetryOn.Equals("any", StringComparison.OrdinalIgnoreCase);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var answer = await SendAsync(session, item, row, options, cancel);
                var good = item.ExpectStatus > 0 ? answer.Status == item.ExpectStatus : answer.Status < 400;
                var transient = answer.Status >= 500 || answer.Status is 408 or 429;
                if (good || attempt > retries || !(anyFailure || transient)) return (answer, attempt);
            }
            catch (Exception ex) when (attempt <= retries && (ex is not OperationCanceledException || !cancel.IsCancellationRequested)) { /* a connection error or a time-out: once more */ }
            if (options.RetryWaitMs > 0) await Task.Delay(options.RetryWaitMs, cancel);
        }
    }

    private static async Task<(int Status, long Ms, Dictionary<string, string> Headers, string Body, string FinalUrl)> SendAsync(WebFlowSession session, WebFlowRequest item, IReadOnlyDictionary<string, object?> row, WebFlowStepOptions options, CancellationToken cancel)
    {
        var url = FillUrl(session, item.Url, row);
        using var message = new HttpRequestMessage(new HttpMethod(item.Method.ToUpperInvariant()), url);
        string? contentType = null;
        foreach (var header in item.Headers)
        {
            if (Skipped.Contains(header.Key) || header.Key.StartsWith(':') || header.Key.StartsWith("sec-", StringComparison.OrdinalIgnoreCase)) continue;
            var value = session.Fill(header.Value, row);
            if (header.Key.Equals("content-type", StringComparison.OrdinalIgnoreCase)) { contentType = value; continue; }
            if (header.Key.Equals("authorization", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(value, @"^\s*(Negotiate|NTLM)\b", RegexOptions.IgnoreCase)) continue;   // the sign-in is done by the connection
            message.Headers.TryAddWithoutValidation(header.Key, value);
        }
        if (item.Body is not null && item.Method is not ("GET" or "HEAD"))
        {
            var text = session.Fill(item.Body, row, item.BodyType.ToLowerInvariant() switch { "form" => "url", "json" => "json", _ => "raw" });
            message.Content = new StringContent(text, Encoding.UTF8);
            message.Content.Headers.Remove("Content-Type");
            message.Content.Headers.TryAddWithoutValidation("Content-Type", contentType ?? (item.BodyType == "json" ? "application/json" : item.BodyType == "form" ? "application/x-www-form-urlencoded" : "text/plain; charset=utf-8"));
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, options.RequestTimeoutSeconds)));
        var clock = Stopwatch.GetTimestamp();
        using var response = await session.Client.SendAsync(message, HttpCompletionOption.ResponseContentRead, timeout.Token);
        var body = await response.Content.ReadAsStringAsync(timeout.Token);
        var ms = (long)Stopwatch.GetElapsedTime(clock).TotalMilliseconds;
        if (body.Length > MaxBodyChars) body = body[..MaxBodyChars];
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in response.Headers.Concat(response.Content.Headers)) headers[h.Key] = string.Join(", ", h.Value);
        return ((int)response.StatusCode, ms, headers, body, response.RequestMessage?.RequestUri?.ToString() ?? url);
    }

    /// <summary>{{name}} in the path is written as it is; in the query it is url-encoded.</summary>
    private static string FillUrl(WebFlowSession session, string url, IReadOnlyDictionary<string, object?> row)
    {
        var q = url.IndexOf('?');
        return q < 0 ? session.Fill(url, row, "url") : session.Fill(url[..q], row, "url") + "?" + session.Fill(url[(q + 1)..], row, "url");
    }

    private static string ShortPath(string url) { try { var u = new Uri(url, UriKind.RelativeOrAbsolute); return u.IsAbsoluteUri ? u.PathAndQuery : url; } catch (Exception) { return url; } }

    /// <summary>The value an extraction finds in an answer; null when it is not there.</summary>
    public static string? Take(WebFlowExtract take, string body, IReadOnlyDictionary<string, string> headers, string finalUrl)
    {
        switch (take.From.ToLowerInvariant())
        {
            case "header": return headers.TryGetValue(take.Pattern, out var h) ? h : null;
            case "url": { var m = Regex.Match(finalUrl, take.Pattern); return m.Success ? (m.Groups.Count > 1 ? m.Groups[1].Value : m.Value) : null; }
            case "json":
                try { return JsonPath(JsonNode.Parse(body), take.Pattern); } catch (JsonException) { return null; }
            default: { var m = Regex.Match(body, take.Pattern, RegexOptions.Singleline); return m.Success ? (m.Groups.Count > 1 ? m.Groups[1].Value : m.Value) : null; }
        }
    }

    /// <summary>A path such as <c>data.items[0].id</c>.</summary>
    public static string? JsonPath(JsonNode? node, string path)
    {
        foreach (Match part in Regex.Matches(path, @"([^.\[\]]+)|\[(\d+)\]"))
        {
            if (node is null) return null;
            if (part.Groups[2].Success) node = node is JsonArray a && int.Parse(part.Groups[2].Value) < a.Count ? a[int.Parse(part.Groups[2].Value)] : null;
            else node = node is JsonObject o && o.TryGetPropertyValue(part.Groups[1].Value, out var child) ? child : null;
        }
        return node switch { null => null, JsonValue v => v.ToString(), _ => node.ToJsonString() };
    }
}
