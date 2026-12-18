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
            var (changed, lostChanges) = WebFlowChanges.Apply(flow, options.RequestChanges);
            if (changed.Count > 0) result.Outputs["myChanges"] = changed.Count;
            if (lostChanges.Count > 0) result.Outputs["myChangesNotFound"] = string.Join(", ", lostChanges.Select(c => $"{c.Method} {c.Path} #{c.Nth}"));
            if (flow.Requests.Count == 0) throw new InvalidDataException("The WebFlow has no requests.");
            result.RequestText = string.Join(Environment.NewLine, flow.Requests.Select(r => $"{r.Method} {r.Url}"));
            result.LogBody = result.RequestText;
            var stop = !options.StopOnError.Equals("no", StringComparison.OrdinalIgnoreCase);
            var session = WebFlowSession.For(request.Context, !options.WindowsSignIn.Equals("no", StringComparison.OrdinalIgnoreCase), options.FollowRedirects.Equals("yes", StringComparison.OrdinalIgnoreCase));
            AddCookies(session, flow);
            session.WorkspaceRoot = request.WorkspaceRoot;
            var row = request.Context.Snapshot();
            var rows = new JsonArray();
            var aiExamples = new List<LocalAi.LinkExample>();
            var ok = true;
            var n = 0;
            var signIn = Numbers(options.SignInRequests, flow.Requests.Count);
            var signedInAgain = 0;
            string? transaction = null; long transactionMs = 0;
            var transactions = new JsonObject();
            void EndTransaction()
            {
                if (transaction is null) return;
                var limit = TransactionLog.LimitFor(transaction, options.Sla);
                transactions[transaction] = transactionMs;
                result.Outputs[$"tx.{transaction}.ms"] = transactionMs;
                TransactionLog.Add(transaction, transactionMs, limit);
                if (limit > 0) result.Checks.Add(new StepCheck($"Transaction “{transaction}” within {limit} ms", transactionMs <= limit, $"≤ {limit} ms", $"{transactionMs} ms", transactionMs <= limit ? string.Empty : $"“{transaction}” took {transactionMs} ms, the limit is {limit} ms"));
                transaction = null; transactionMs = 0;
            }
            foreach (var item in flow.Requests)
            {
                n++;
                var label = string.IsNullOrWhiteSpace(item.Name) ? $"{n} {item.Method} {ShortPath(item.Url)}" : item.Name;
                var line = new JsonObject { ["n"] = n, ["name"] = label, ["method"] = item.Method };
                if (!string.Equals(item.Transaction, transaction, StringComparison.Ordinal)) { EndTransaction(); transaction = string.IsNullOrWhiteSpace(item.Transaction) ? null : item.Transaction; }
                var outcome = await RunOneAsync(session, item, n, row, options, stop, true, request.CancellationToken);
                // the session ran out (401, or the site sent the user to its sign-in page): sign in again with the sign-in requests and send this one once more
                if (signIn.Count > 0 && !signIn.Contains(n) && Expired(outcome, item, options.SessionExpiredWhen))
                {
                    var again = true;
                    foreach (var k in signIn.Order())
                    {
                        var login = await RunOneAsync(session, flow.Requests[k - 1], k, row, options, true, false, request.CancellationToken);
                        if (login.Error is not null || !login.Good) { again = false; result.Checks.Add(new StepCheck($"Sign in again before {label}", false, string.Empty, login.Error ?? login.Problem, $"Signing in again failed at request {k}: {login.Error ?? login.Problem}")); break; }
                    }
                    if (again)
                    {
                        signedInAgain++;
                        result.Checks.Add(new StepCheck($"Signed in again before {label}", true, string.Empty, $"the session had run out ({outcome.Status} {ShortPath(outcome.Url)})", string.Empty));
                        outcome = await RunOneAsync(session, item, n, row, options, stop, false, request.CancellationToken);
                    }
                }
                transactionMs += outcome.Ms + outcome.ResourcesMs;
                if (outcome.ResourcesFetched > 0) { line["resources"] = outcome.ResourcesFetched; line["resourcesMs"] = outcome.ResourcesMs; }
                if (outcome.ResourcesFailed.Count > 0) result.Checks.Add(new StepCheck($"{label}: page resources", false, "all fetched", $"{outcome.ResourcesFailed.Count} of {outcome.ResourcesFetched} failed", string.Join(" | ", outcome.ResourcesFailed.Take(5))));
                if (outcome.Error is not null)
                {
                    line["error"] = outcome.Error;
                    result.Checks.Add(new StepCheck(label, false, string.Empty, string.Empty, $"{label}: {line["error"]}"));
                    ok = false;
                    rows.Add(line);
                    result.ErrorMessage = $"Request {n} ({item.Method} {ShortPath(item.Url)}): {line["error"]}";
                    if (stop) goto done;
                    continue;
                }
                if (outcome.Tries > 1) line["tries"] = outcome.Tries;
                line["url"] = outcome.Url; line["status"] = outcome.Status; line["ms"] = outcome.Ms; line["bytes"] = outcome.Bytes;
                result.Checks.Add(new StepCheck(label, outcome.Good, item.ExpectStatus > 0 ? item.ExpectStatus.ToString() : "below 400", outcome.Status.ToString(), outcome.Good ? string.Empty : outcome.Problem));
                result.StatusCode = outcome.Status;
                if (!outcome.Good)
                {
                    line["problem"] = outcome.Problem + AnswerStart(outcome.Body);
                    var comparison = WebFlowDiff.Write(request.WorkspaceRoot, request.Step.StepName, n, item, outcome.Status, outcome.Url, outcome.Body);
                    if (comparison is not null) line["comparison"] = comparison;
                    ok = false;
                    var failedText = $"Request {n} ({item.Method} {ShortPath(outcome.Url)}): {outcome.Problem}." + (comparison is null ? string.Empty : $" (comparison: {comparison})");
                    if (stop) { rows.Add(line); result.ErrorMessage = failedText; goto done; }
                    if (result.ErrorMessage.Length == 0) result.ErrorMessage = failedText;   // the run goes on, but the overview still names the first failure and its comparison file
                }
                aiExamples.AddRange(outcome.Examples);
                foreach (var (name, value, count, sure) in outcome.AiPicked)
                {
                    line["ai"] = (line["ai"]?.GetValue<string>() ?? string.Empty) + name + " ";
                    line["note"] = (line["note"]?.GetValue<string>() ?? string.Empty) + (line["note"] is null ? string.Empty : "  ") + $"The value {name} ({value}) was chosen by the local AI among {count} candidates (sure {sure:0.00}).";
                }
                foreach (var (name, value, better) in outcome.Placed)
                {
                    line["placed"] = (line["placed"]?.GetValue<string>() ?? string.Empty) + name + " ";
                    line["note"] = (line["note"]?.GetValue<string>() ?? string.Empty) + (line["note"] is null ? string.Empty : "  ") + $"The value {name} was found at the same place in the answer ({value}), not by its pattern" + (better is null ? "." : $"; a new pattern was made: {better.From} {better.Pattern}");
                    if (better is not null)
                    {
                        var repairs = result.Outputs.TryGetValue(RepairsKey, out var r) && r is JsonArray list ? list : new JsonArray();
                        repairs.Add(new JsonObject { ["request"] = item.Name, ["name"] = name, ["from"] = better.From, ["pattern"] = better.Pattern });
                        result.Outputs[RepairsKey] = repairs;
                    }
                }
                foreach (var (name, value) in outcome.Taken)
                {
                    if (value is not null) { result.Outputs[name] = value; continue; }
                    var take = item.Extract.First(x => x.Name == name);
                    line["missing"] = (line["missing"]?.GetValue<string>() ?? string.Empty) + name + " ";
                    line["problem"] = (line["problem"]?.GetValue<string>() ?? string.Empty) + (line["problem"] is null ? string.Empty : "  ") + $"The value {name} was not found in the answer." + AnswerStart(outcome.Body);
                    if (result.ErrorMessage.Length == 0) result.ErrorMessage = $"Request {n} ({item.Method} {ShortPath(outcome.Url)}): the value {name} was not found in the answer.";
                    result.Checks.Add(new StepCheck($"{label}: value {name}", false, take.Pattern, "not found", $"The value {name} was not found in the answer of {label}."));
                    ok = false;
                    if (stop) { rows.Add(line); goto done; }
                }
                result.StatusCode = outcome.Status;
                result.ResponseHeaders.Clear();
                foreach (var h in outcome.Headers) result.ResponseHeaders[h.Key] = h.Value;
                result.ResponseText = string.Empty;
                rows.Add(line);
            }
        done:
            EndTransaction();
            // the choices of a run that went right are examples the local AI learns from (Train on my runs)
            if (ok && aiExamples.Count > 0 && LocalAi.LocalAiSettings.Current is { Linking: true, KeepExamples: true }) LocalAi.LinkClassifier.Keep(session.WorkspaceRoot, aiExamples);
            if (transactions.Count > 0) result.Outputs["transactions"] = transactions.ToJsonString();
            if (signedInAgain > 0) result.Outputs["signedInAgain"] = signedInAgain;
            var body2 = new JsonObject { ["status"] = result.StatusCode, ["requests"] = rows, ["transactions"] = transactions.DeepClone() };
            foreach (var value in session.Values) body2[value.Key] = value.Value;
            result.ResponseText = body2.ToJsonString();
            result.Succeeded = ok;
            result.Actions = Actions(flow, rows);
            if (!ok && result.ErrorMessage.Length == 0) result.ErrorMessage = "A request did not get the expected answer.";
        }
        catch (Exception ex) { result.ErrorMessage = ex.Message; }
        result.DurationMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return result;
    }

    /// <summary>The requests of the flow as actions of the step: each one passed or failed (a wrong answer, an error, a value that could not be taken out), the rest after a stop did not run.</summary>
    private static List<StepAction> Actions(WebFlowDefinition flow, JsonArray rows)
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
            if (error.Length == 0) error = line["problem"]?.GetValue<string>() ?? string.Empty;
            if (error.Length == 0 && line["missing"] is not null) error = $"Could not take out: {line["missing"]!.GetValue<string>().Trim()}";
            var url = line["url"]?.GetValue<string>() ?? item.Url;
            var tried = line["tries"]?.GetValue<int>() ?? 1;
            list.Add(new StepAction(i + 1, item.Name, (status > 0 ? $"{item.Method} {url}  →  {status}" : shown) + (tried > 1 ? $"   (sent {tried} times)" : string.Empty), error.Length > 0 ? "failed" : "passed", ms, error));
        }
        return list;
    }

    /// <summary>The cookies the recording had that no answer set are put into the session (once), for the address of the first request.</summary>
    public static void AddCookies(WebFlowSession session, WebFlowDefinition flow)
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

    /// <summary>What one request of the flow did: what was sent, what came back, whether it was the expected answer, and the values taken out of the answer.</summary>
    /// <summary>The hidden output with the patterns made again from an answer ([{request, name, from, pattern}]): the hybrid load writes them into its file.</summary>
    public const string RepairsKey = "_repairedPatterns";

    public sealed class Outcome
    {
        public int Status { get; set; }
        public long Ms { get; set; }
        public string Url { get; set; } = string.Empty;
        public int Tries { get; set; } = 1;
        public long Bytes { get; set; }
        public Dictionary<string, string> Headers { get; set; } = [];
        public string Body { get; set; } = string.Empty;
        /// <summary>Values the pattern did not find and that were found at the same place in the answer (with a pattern that finds them, when one could be made).</summary>
        public List<(string Name, string Value, WebFlowExtract? Better)> Placed { get; } = [];
        /// <summary>Values the local AI chose among several candidates (the pattern's first match was another), and how sure it was.</summary>
        public List<(string Name, string Value, int Candidates, double Sure)> AiPicked { get; } = [];
        /// <summary>The choices among several candidates, kept as examples for the local AI when the whole run succeeds.</summary>
        public List<LocalAi.LinkExample> Examples { get; } = [];
        /// <summary>The request as it was sent (first line, headers, body), with the values filled in.</summary>
        public string Sent { get; set; } = string.Empty;
        public bool Good { get; set; }
        /// <summary>A wrong answer, in words (empty when the answer was the expected one).</summary>
        public string Problem { get; set; } = string.Empty;
        /// <summary>A connection error or a time-out (the request got no answer).</summary>
        public string? Error { get; set; }
        /// <summary>The values asked for: the name and what was found (null: not found).</summary>
        public List<(string Name, string? Value)> Taken { get; } = [];
        /// <summary>The page's pictures, scripts and styles fetched after it (setting PageResources), how long that took and which failed.</summary>
        public int ResourcesFetched { get; set; }
        public long ResourcesMs { get; set; }
        public List<string> ResourcesFailed { get; set; } = [];
    }

    /// <summary>"1-3, 5" → {1, 2, 3, 5} (only numbers of the flow's requests).</summary>
    public static HashSet<int> Numbers(string? text, int count)
    {
        var set = new HashSet<int>();
        foreach (var part in (text ?? string.Empty).Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            var range = part.Split('-');
            if (range.Length == 2 && int.TryParse(range[0], out var from) && int.TryParse(range[1], out var to)) { for (var i = from; i <= to; i++) if (i >= 1 && i <= count) set.Add(i); }
            else if (int.TryParse(part, out var one) && one >= 1 && one <= count) set.Add(one);
        }
        return set;
    }

    /// <summary>The session has run out: a status of the list came back, or the answer ended on an address with one of the words (a sign-in page) that the request's own address does not have.</summary>
    public static bool Expired(Outcome outcome, WebFlowRequest item, string? when)
    {
        if (outcome.Error is not null) return false;
        foreach (var part in (when ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(part, out var status)) { if (outcome.Status == status) return true; continue; }
            if (outcome.Url.Contains(part, StringComparison.OrdinalIgnoreCase) && !item.Url.Contains(part, StringComparison.OrdinalIgnoreCase)) return true;
            if (outcome.Headers.TryGetValue("Location", out var location) && location.Contains(part, StringComparison.OrdinalIgnoreCase) && !item.Url.Contains(part, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>
    /// The checks a recording gives for free: the page must show the title it had when it was recorded, and must not land on a sign-in page that the
    /// recording did not land on. Empty when the answer passes them.
    /// </summary>
    public static string AutoCheck(WebFlowRequest item, int status, string url, string body, string? expectFilled = null, bool redirectsFollowed = false)
    {
        // the recording was sent on to the next page after saving (302), the replay stayed on the form: the server did not take what was sent
        if (!redirectsFollowed && item.RecordedStatus is >= 300 and < 400 && status is >= 200 and < 300 && !item.Method.Equals("GET", StringComparison.OrdinalIgnoreCase))
            return $"the recording was sent on to the next page ({item.RecordedStatus}) after this {item.Method.ToUpperInvariant()}, the replay stayed on the page ({status}): the server probably did not accept what was sent"
                + (WebFlowHar.TitleOf(body) is { } stayed ? $" (its title is “{stayed}”)" : string.Empty);
        if (status >= 300) return string.Empty;
        var expected = expectFilled ?? item.ExpectText;
        if (!string.IsNullOrWhiteSpace(expected))
        {
            static string Flat(string text) => Regex.Replace(System.Net.WebUtility.HtmlDecode(text ?? string.Empty), @"\s+", " ").Trim();
            // numbers may differ: each user's own record has its own numbers in the title ("TSTRKK 2026/7937 Ärende" for the browser, "… 2026/7938 …" for a load user)
            static bool SameButNumbers(string page, string want) =>
                Regex.IsMatch(want, @"\p{L}") && Regex.IsMatch(page, string.Join(@"\d+", Regex.Split(want, @"\d+").Select(Regex.Escape)), RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));
            if (!Flat(body).Contains(Flat(expected), StringComparison.OrdinalIgnoreCase) && !SameButNumbers(Flat(body), Flat(expected)))
                return $"the page did not show “{expected}” as it did in the recording" + (WebFlowHar.TitleOf(body) is { } title ? $" (its title is “{title}”)" : string.Empty);
        }
        foreach (var word in new[] { "login", "signin", "sign-in", "logon" })
            if (url.Contains(word, StringComparison.OrdinalIgnoreCase) && !(item.RecordedUrl ?? item.Url).Contains(word, StringComparison.OrdinalIgnoreCase) && !item.Url.Contains(word, StringComparison.OrdinalIgnoreCase))
                return $"the answer is a sign-in page ({ShortPath(url)}), the recording was not";
        return string.Empty;
    }

    /// <summary>Sends one request of the flow in the session (pause before it, sending again when it failed, check of the answer, values taken out). Used by the step and by the step-through window.</summary>
    public static async Task<Outcome> RunOneAsync(WebFlowSession session, WebFlowRequest item, int number, IReadOnlyDictionary<string, object?> row, WebFlowStepOptions options, bool stopOnFailure, bool pauses, CancellationToken cancel)
    {
        var outcome = new Outcome { Url = item.Url };
        try
        {
            var pause = number == 1 || !pauses ? 0 : options.WaitBetweenMs > 0
                ? (options.WaitBetweenMaxMs > options.WaitBetweenMs ? Random.Shared.Next(options.WaitBetweenMs, options.WaitBetweenMaxMs + 1) : options.WaitBetweenMs)
                : options.Think.Equals("yes", StringComparison.OrdinalIgnoreCase) && item.ThinkMs > 0 ? Math.Min(item.ThinkMs, Math.Max(0, options.MaxThinkMs)) : 0;
            if (pause > 0) await Task.Delay(pause, cancel);
            var ((status, ms, headers, body, finalUrl), tries) = await SendRetryingAsync(session, item, row, options, cancel, text => outcome.Sent = text);
            outcome.Status = status; outcome.Ms = ms; outcome.Headers = headers; outcome.Body = body; outcome.Bytes = body.Length; outcome.Url = finalUrl; outcome.Tries = tries;
            outcome.Good = item.ExpectStatus > 0 ? status == item.ExpectStatus : status < 400;
            if (!outcome.Good) { outcome.Problem = $"{item.Method} {ShortPath(finalUrl)} answered {status}"; if (stopOnFailure) return outcome; }
            if (outcome.Good && !options.AutoChecks.Equals("no", StringComparison.OrdinalIgnoreCase) && AutoCheck(item, status, finalUrl, body, item.ExpectText?.Contains("{{", StringComparison.Ordinal) == true ? session.Fill(item.ExpectText, row) : null, options.FollowRedirects.Equals("yes", StringComparison.OrdinalIgnoreCase)) is { Length: > 0 } wrongPage)
            {
                outcome.Good = false; outcome.Problem = wrongPage;
                if (stopOnFailure) return outcome;
            }
            if (outcome.Good && options.PageResources.Equals("yes", StringComparison.OrdinalIgnoreCase) && (headers.TryGetValue("Content-Type", out var type) ? type.Contains("html", StringComparison.OrdinalIgnoreCase) : body.TrimStart().StartsWith('<')))
            {
                var (fetched, failed, resourcesMs) = await PageResources.FetchAsync(session, PageResources.Of(body, finalUrl), cancel);
                outcome.ResourcesFetched = fetched; outcome.ResourcesFailed = failed; outcome.ResourcesMs = resourcesMs;
            }
            foreach (var take in item.Extract)
            {
                var value = Take(take, body, headers, finalUrl);
                // local AI (Tools → Local AI): several places may hold the value; the classifier picks the one most like the browser's value and place
                List<LocalAi.LinkCandidate>? candidates = null;
                if (LocalAi.LocalAiSettings.Current.Linking && take.From == "body" && take.Recorded is { Length: > 0 } aiRecorded && item.RecordedBody is { Length: > 0 } aiRecordedBody)
                {
                    Regex? regex = null;
                    try { regex = new Regex(take.Pattern, RegexOptions.None, TimeSpan.FromSeconds(2)); } catch (ArgumentException) { }
                    candidates = WebFlowPosition.Candidates(aiRecordedBody, body, aiRecorded, regex);
                    if (candidates.Count >= 2)
                    {
                        var model = LocalAi.LinkClassifier.For(session.WorkspaceRoot);
                        foreach (var c in candidates) c.Score = model.Probability(c.F);
                        var best = candidates.MaxBy(c => c.Score)!;
                        if (best.Score >= 0.5 && best.Value != value) { value = best.Value; outcome.AiPicked.Add((take.Name, best.Value, candidates.Count, best.Score)); }
                    }
                }
                if (value is null && take.From is "body" or "json" && take.Recorded is { Length: > 0 } recordedValue && item.RecordedBody is { Length: > 0 } recordedBody
                    && WebFlowPosition.Find(recordedBody, body, recordedValue) is { } placed)
                {
                    // the pattern found nothing: the value at the same place in the answer; a pattern that finds it is made from this answer for next time
                    value = placed;
                    var mime = headers.TryGetValue("Content-Type", out var bodyType) ? bodyType : string.Empty;
                    var better = WebFlowHar.PatternFor(body, mime, placed);
                    if (better is not null && Take(better, body, headers, finalUrl) != placed) better = null;
                    outcome.Placed.Add((take.Name, placed, better));
                }
                if (value is not null) session.Values[take.Name] = value;
                outcome.Taken.Add((take.Name, value));
                if (value is not null && candidates is { Count: >= 2 }) outcome.Examples.Add(new LocalAi.LinkExample { Name = take.Name, Candidates = candidates, Right = value });
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancel.IsCancellationRequested)
        {
            outcome.Error = ex is OperationCanceledException ? "timed out" : ex.Message;
        }
        return outcome;
    }

    /// <summary>The request as it goes out (for the step-through window): the first line, the headers (the cookies of the session and an Authorization value shortened), a blank line and the body.</summary>
    private static string Describe(HttpRequestMessage message, string? body, WebFlowSession session)
    {
        var text = new StringBuilder($"{message.Method} {message.RequestUri}{Environment.NewLine}");
        foreach (var header in message.Headers.Concat(message.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>()))
        {
            var value = string.Join(", ", header.Value);
            if (header.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase) && value.Length > 14) value = value[..14] + "…";
            text.AppendLine($"{header.Key}: {value}");
        }
        try { var cookies = session.Jar.GetCookieHeader(message.RequestUri!); if (cookies.Length > 0) text.AppendLine($"Cookie: {cookies}"); } catch (Exception) { }
        if (body is not null) { text.AppendLine(); text.Append(body); }
        return text.ToString();
    }

    /// <summary>"  The answer began: …" (the first 200 characters, on one line): what the page returned instead of what was expected.</summary>
    private static string AnswerStart(string body)
    {
        var text = Regex.Replace(body ?? string.Empty, @"\s+", " ").Trim();
        return text.Length == 0 ? string.Empty : "  The answer began: " + (text.Length > 200 ? text[..200] + "…" : text);
    }

    /// <summary>Sends the request; when it fails (a connection error, a time-out, a wrong answer) it is sent again up to RetryCount times after RetryWaitMs. Returns the last answer and how many times it was sent. The last error is thrown.</summary>
    private static async Task<((int Status, long Ms, Dictionary<string, string> Headers, string Body, string FinalUrl) Answer, int Tries)> SendRetryingAsync(WebFlowSession session, WebFlowRequest item, IReadOnlyDictionary<string, object?> row, WebFlowStepOptions options, CancellationToken cancel, Action<string>? sent = null)
    {
        var retries = Math.Max(0, options.RetryCount);
        var anyFailure = options.RetryOn.Equals("any failure", StringComparison.OrdinalIgnoreCase) || options.RetryOn.Equals("any", StringComparison.OrdinalIgnoreCase);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var answer = await SendAsync(session, item, row, options, cancel, sent);
                var good = item.ExpectStatus > 0 ? answer.Status == item.ExpectStatus : answer.Status < 400;
                var transient = answer.Status >= 500 || answer.Status is 408 or 429;
                if (good || attempt > retries || !(anyFailure || transient)) return (answer, attempt);
            }
            catch (Exception ex) when (attempt <= retries && (ex is not OperationCanceledException || !cancel.IsCancellationRequested)) { /* a connection error or a time-out: once more */ }
            if (options.RetryWaitMs > 0) await Task.Delay(options.RetryWaitMs, cancel);
        }
    }

    private static async Task<(int Status, long Ms, Dictionary<string, string> Headers, string Body, string FinalUrl)> SendAsync(WebFlowSession session, WebFlowRequest item, IReadOnlyDictionary<string, object?> row, WebFlowStepOptions options, CancellationToken cancel, Action<string>? sent = null)
    {
        var url = FillUrl(session, item.Url, row);
        using var message = new HttpRequestMessage(new HttpMethod(item.Method.ToUpperInvariant()), url);
        string? contentType = null;
        string? sentBody = null;
        foreach (var header in item.Headers)
        {
            if (Skipped.Contains(header.Key) || header.Key.StartsWith(':') || header.Key.StartsWith("sec-", StringComparison.OrdinalIgnoreCase)) continue;
            var value = session.Fill(header.Value, row);
            if (header.Key.Equals("content-type", StringComparison.OrdinalIgnoreCase)) { contentType = value; continue; }
            if (header.Key.Equals("authorization", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(value, @"^\s*(Negotiate|NTLM)\b", RegexOptions.IgnoreCase)) continue;   // the sign-in is done by the connection
            message.Headers.TryAddWithoutValidation(header.Key, value);
        }
        if (item.Parts is { Count: > 0 } && item.Method is not ("GET" or "HEAD"))
        {
            message.Content = MultipartBody.Build(item.Parts, text => session.Fill(text, row), row, session.WorkspaceRoot, out var described);
            sentBody = described;
        }
        else if (item.Body is not null && item.Method is not ("GET" or "HEAD"))
        {
            var text = session.Fill(item.Body, row, item.BodyType.ToLowerInvariant() switch { "form" => "url", "json" => "json", _ => "raw" });
            sentBody = text;
            message.Content = new StringContent(text, Encoding.UTF8);
            message.Content.Headers.Remove("Content-Type");
            message.Content.Headers.TryAddWithoutValidation("Content-Type", contentType ?? (item.BodyType == "json" ? "application/json" : item.BodyType == "form" ? "application/x-www-form-urlencoded" : "text/plain; charset=utf-8"));
        }
        sent?.Invoke(Describe(message, sentBody, session));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, options.RequestTimeoutSeconds)));
        await RequestPacer.WaitAsync(timeout.Token);
        var clock = Stopwatch.GetTimestamp();
        using var response = await session.Client.SendAsync(message, HttpCompletionOption.ResponseContentRead, timeout.Token);
        var body = await AnswerText.ReadAsync(response.Content, timeout.Token);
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
            case "header":
            {
                // "Location" gives the whole header; "Location:id=(\d+)" a regular expression on it (its first group)
                var colon = take.Pattern.IndexOf(':');
                var name = colon > 0 ? take.Pattern[..colon] : take.Pattern;
                if (!headers.TryGetValue(name, out var h)) return null;
                if (colon <= 0) return h;
                var m = Regex.Match(h, take.Pattern[(colon + 1)..]);
                return m.Success ? (m.Groups.Count > 1 ? m.Groups[1].Value : m.Value) : null;
            }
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
