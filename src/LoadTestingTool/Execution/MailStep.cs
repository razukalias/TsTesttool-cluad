using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LoadTestingTool.Domain;

namespace LoadTestingTool.Execution;

/// <summary>A mail as the Mail step sees it.</summary>
public sealed record FetchedMail(string Subject, string From, string To, DateTimeOffset Date, string Text);

/// <summary>Finds a mail in a test mailbox: Mailpit or MailHog (their web address) or IMAP.</summary>
public static class MailFetcher
{
    /// <summary>Mailpit and MailHog are told apart by the address: <c>http(s)://…</c> is a test mail server, anything else is an IMAP host.</summary>
    public static bool IsTestServer(string server, string provider) =>
        provider.Trim().ToLowerInvariant() is "mailpit" or "mailhog" or "http" || (provider.Trim().Length == 0 && server.TrimStart().StartsWith("http", StringComparison.OrdinalIgnoreCase));

    /// <summary>Does the mail pass the filters of the step (To, From and Subject contain the given text; empty = any)?</summary>
    public static bool Matches(FetchedMail mail, string to, string from, string subject, DateTimeOffset since) =>
        mail.Date >= since
        && (to.Length == 0 || mail.To.Contains(to, StringComparison.OrdinalIgnoreCase))
        && (from.Length == 0 || mail.From.Contains(from, StringComparison.OrdinalIgnoreCase))
        && (subject.Length == 0 || mail.Subject.Contains(subject, StringComparison.OrdinalIgnoreCase));

    /// <summary>The mails a Mailpit or MailHog server holds for an address, newest first.</summary>
    public static async Task<IReadOnlyList<FetchedMail>> TestServerMailsAsync(HttpClient http, string serverUrl, string to, CancellationToken token)
    {
        var root = serverUrl.TrimEnd('/');
        var found = new List<FetchedMail>();
        try
        {
            // Mailpit: /api/v1/search (a search by address); MailHog: /api/v2/search
            var mailpit = JsonNode.Parse(await http.GetStringAsync(to.Length > 0 ? $"{root}/api/v1/search?query={Uri.EscapeDataString("to:" + to)}" : $"{root}/api/v1/messages", token));
            foreach (var m in mailpit?["messages"]?.AsArray() ?? [])
            {
                var full = JsonNode.Parse(await http.GetStringAsync($"{root}/api/v1/message/{m?["ID"]}", token));
                var addresses = string.Join(", ", (full?["To"]?.AsArray() ?? []).Select(a => a?["Address"]?.ToString() ?? string.Empty));
                found.Add(new FetchedMail(full?["Subject"]?.ToString() ?? string.Empty, full?["From"]?["Address"]?.ToString() ?? string.Empty, addresses,
                    DateTimeOffset.TryParse(full?["Date"]?.ToString() ?? m?["Created"]?.ToString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var date) ? date : DateTimeOffset.MinValue,
                    full?["Text"]?.ToString() is { Length: > 0 } text ? text : full?["HTML"]?.ToString() ?? string.Empty));
            }
        }
        catch (HttpRequestException)
        {
            var mailhog = JsonNode.Parse(await http.GetStringAsync($"{root}/api/v2/search?kind=to&query={Uri.EscapeDataString(to)}", token));
            foreach (var m in mailhog?["items"]?.AsArray() ?? [])
            {
                string Header(string name) => m?["Content"]?["Headers"]?[name]?.AsArray().FirstOrDefault()?.ToString() ?? string.Empty;
                found.Add(new FetchedMail(Header("Subject"), Header("From"), Header("To"),
                    DateTimeOffset.TryParse(m?["Created"]?.ToString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var date) ? date : DateTimeOffset.MinValue,
                    m?["Content"]?["Body"]?.ToString() ?? string.Empty));
            }
        }
        return found.OrderByDescending(m => m.Date).ToList();
    }

    /// <summary>The mails of one Microsoft 365 mailbox (Microsoft Graph) received since a time, newest first. Signs in as the app registration (client credentials).</summary>
    public static async Task<IReadOnlyList<FetchedMail>> GraphMailsAsync(HttpClient http, MailStepOptions o, string secret, string mailbox, DateTimeOffset since, CancellationToken token)
    {
        using var login = await http.PostAsync($"{o.LoginUrl.TrimEnd('/')}/{Uri.EscapeDataString(o.Tenant)}/oauth2/v2.0/token", new FormUrlEncodedContent(new Dictionary<string, string>
        { ["client_id"] = o.ClientId, ["client_secret"] = secret, ["scope"] = "https://graph.microsoft.com/.default", ["grant_type"] = "client_credentials" }), token);
        var tokenText = await login.Content.ReadAsStringAsync(token);
        if (!login.IsSuccessStatusCode) throw new InvalidDataException("Microsoft 365 sign-in failed: " + (JsonNode.Parse(tokenText)?["error_description"]?.ToString() ?? login.StatusCode.ToString()).Split('\r', '\n')[0]);
        var bearer = JsonNode.Parse(tokenText)?["access_token"]?.ToString() ?? throw new InvalidDataException("Microsoft 365 sign-in gave no access token.");
        var from = Uri.EscapeDataString(since.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture));
        using var message = new HttpRequestMessage(HttpMethod.Get, $"{o.GraphUrl.TrimEnd('/')}/v1.0/users/{Uri.EscapeDataString(mailbox)}/messages?$filter=receivedDateTime ge {from}&$orderby=receivedDateTime desc&$top=50&$select=subject,from,toRecipients,receivedDateTime,body".Replace(" ", "%20"));
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
        using var response = await http.SendAsync(message, token);
        var text = await response.Content.ReadAsStringAsync(token);
        if (!response.IsSuccessStatusCode) throw new InvalidDataException($"Microsoft Graph refused the mailbox '{mailbox}' ({(int)response.StatusCode}): " + (JsonNode.Parse(text)?["error"]?["message"]?.ToString() ?? text));
        var found = new List<FetchedMail>();
        foreach (var m in JsonNode.Parse(text)?["value"]?.AsArray() ?? [])
            found.Add(new FetchedMail(m?["subject"]?.ToString() ?? string.Empty, m?["from"]?["emailAddress"]?["address"]?.ToString() ?? string.Empty,
                string.Join(", ", (m?["toRecipients"]?.AsArray() ?? []).Select(r => r?["emailAddress"]?["address"]?.ToString() ?? string.Empty)),
                DateTimeOffset.TryParse(m?["receivedDateTime"]?.ToString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var date) ? date : DateTimeOffset.MinValue,
                m?["body"]?["content"]?.ToString() ?? string.Empty));
        return found;
    }

    /// <summary>The first match of a pattern in a mail body (HTML tags left out); the first group when the pattern has one. Empty pattern = none.</summary>
    public static string Find(string body, string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return string.Empty;
        var text = WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(body ?? string.Empty, "<[^>]+>", " "), @"\s+", " "));
        var m = Regex.Match(text, pattern);
        return !m.Success ? string.Empty : m.Groups.Count > 1 && m.Groups[1].Success ? m.Groups[1].Value : m.Value;
    }

    /// <summary>The first link of a mail (an href of an HTML mail, else an address in the text); with a pattern, the first link that matches it.</summary>
    public static string FindLink(string body, string pattern)
    {
        var text = WebUtility.HtmlDecode(body ?? string.Empty);
        var links = Regex.Matches(text, "href\\s*=\\s*[\"'](https?://[^\"']+)[\"']", RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value)
            .Concat(Regex.Matches(text, @"https?://[^\s""'<>)\]]+").Select(m => m.Value.TrimEnd('.', ',', ';')))
            .Distinct();
        return links.FirstOrDefault(l => string.IsNullOrWhiteSpace(pattern) || Regex.IsMatch(l, pattern)) ?? string.Empty;
    }
}

public sealed class MailStepExecutor : IStepExecutor
{
    /// <summary>The built-in receivers a workbook's Mail steps need, started when the run starts so they are listening before the system sends its mail.</summary>
    public static void StartReceivers(WorkbookModel workbook)
    {
        foreach (var step in workbook.Testcases.SelectMany(t => t.Steps))
        {
            if (step.StepType != StepType.Mail) continue;
            try
            {
                var options = StepConfig.Read<MailStepOptions>(step);
                if (SmtpSink.Parse(options.Server) is { } smtp) SmtpSink.Ensure(smtp.Address, smtp.Port);
            }
            catch (Exception) { /* the step reports its own problem when it runs */ }
        }
    }

    public StepType StepType => StepType.Mail;

    public async Task<StepResult> ExecuteAsync(StepExecutionRequest request)
    {
        var started = Stopwatch.GetTimestamp();
        var result = new StepResult { StepType = StepType, StepName = request.Step.StepName };
        try
        {
            var options = StepConfig.Read<MailStepOptions>(request.Step);
            string R(string text) => request.Context.Resolve(text ?? string.Empty);
            var server = R(options.Server).Trim();
            if (server.Length == 0 && !options.Provider.Trim().Equals("Graph", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The Mail step needs a Server: the web address of Mailpit or MailHog (http://mail.test:8025) or an IMAP host (imap.example.com).");
            var provider = R(options.Provider);
            var to = R(options.To).Trim(); var from = R(options.From).Trim(); var subject = R(options.Subject).Trim();
            var pattern = R(options.Pattern); var linkPattern = R(options.LinkPattern);
            var wait = Math.Max(0, options.WaitSeconds);
            // only a mail that came after the step started (a little before it, for clocks that differ): not the code of an earlier run
            var since = DateTimeOffset.UtcNow.AddSeconds(-Math.Max(0, options.ToleranceSeconds));
            result.RequestText = JsonSerializer.Serialize(new { server, to, from, subject, pattern, waitSeconds = wait });
            result.LogMethod = MailFetcher.IsTestServer(server, provider) ? "TEST SERVER" : "IMAP";
            result.LogDetails["server"] = server; result.LogDetails["to"] = to;
            var deadline = DateTimeOffset.UtcNow.AddSeconds(wait);
            FetchedMail? mail = null;
            if (provider.Trim().Equals("graph", StringComparison.OrdinalIgnoreCase))
            {
                if (options.Tenant.Trim().Length == 0 || options.ClientId.Trim().Length == 0) throw new InvalidDataException("A Mail step of kind Graph needs a Tenant, a ClientId and the client secret (Set password…).");
                var secret = R(options.Password ?? string.Empty); if (SecretProtector.IsProtected(secret)) secret = new SecretProtector().Unprotect(secret);
                var mailbox = R(options.Mailbox).Trim().Length > 0 ? R(options.Mailbox).Trim() : to;
                if (mailbox.Length == 0) throw new InvalidDataException("A Mail step of kind Graph needs a Mailbox (or a 'To' address) to read.");
                result.LogMethod = "GRAPH"; options.GraphUrl = R(options.GraphUrl); options.LoginUrl = R(options.LoginUrl);
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                while (true)
                {
                    mail = (await MailFetcher.GraphMailsAsync(http, options, secret, mailbox, since, request.CancellationToken)).FirstOrDefault(m => MailFetcher.Matches(m, to, from, subject, since));
                    if (mail is not null || DateTimeOffset.UtcNow >= deadline) break;
                    await Task.Delay(3000, request.CancellationToken);
                }
            }
            else if (SmtpSink.Parse(server) is { } smtp || provider.Trim().Equals("smtp", StringComparison.OrdinalIgnoreCase))
            {
                var (address, port) = SmtpSink.Parse(server) ?? (System.Net.IPAddress.Any, 2525);
                var sink = SmtpSink.Ensure(address, port);   // normally already listening since the run started
                result.LogMethod = "SMTP RECEIVER";
                while (true)
                {
                    mail = sink.Mails.FirstOrDefault(m => MailFetcher.Matches(m, to, from, subject, since));
                    if (mail is not null || DateTimeOffset.UtcNow >= deadline) break;
                    await Task.Delay(500, request.CancellationToken);
                }
            }
            else if (MailFetcher.IsTestServer(server, provider))
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                while (true)
                {
                    mail = (await MailFetcher.TestServerMailsAsync(http, server, to, request.CancellationToken)).FirstOrDefault(m => MailFetcher.Matches(m, to, from, subject, since));
                    if (mail is not null || DateTimeOffset.UtcNow >= deadline) break;
                    await Task.Delay(2000, request.CancellationToken);
                }
            }
            else mail = await ImapAsync(options, request, server, R(options.User), R(options.Password ?? string.Empty), to, from, subject, since, deadline);
            if (mail is null) throw new TimeoutException($"No mail{(to.Length > 0 ? " to " + to : string.Empty)}{(subject.Length > 0 ? " with '" + subject + "' in its subject" : string.Empty)} came within {wait} s.");
            var code = MailFetcher.Find(mail.Text, pattern);
            if (options.RequireCode && pattern.Length > 0 && code.Length == 0) throw new InvalidDataException($"The mail '{mail.Subject}' has nothing that matches '{pattern}'.");
            var link = MailFetcher.FindLink(mail.Text, linkPattern);
            var text = Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(mail.Text ?? string.Empty, "<[^>]+>", " ")), @"\s+", " ").Trim();
            result.ResponseText = JsonSerializer.Serialize(new { subject = mail.Subject, from = mail.From, to = mail.To, date = mail.Date.ToString("o"), code, link, text });
            result.Outputs["code"] = code; result.Outputs["link"] = link; result.Outputs["subject"] = mail.Subject; result.Outputs["text"] = text;
            result.Succeeded = true;
        }
        catch (Exception ex) { result.ErrorMessage = ex.Message; }
        result.DurationMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return result;
    }

    private static async Task<FetchedMail?> ImapAsync(MailStepOptions options, StepExecutionRequest request, string host, string user, string password, string to, string from, string subject, DateTimeOffset since, DateTimeOffset deadline)
    {
        var secret = new SecretProtector();
        if (SecretProtector.IsProtected(password)) password = secret.Unprotect(password);
        using var client = new MailKit.Net.Imap.ImapClient();
        await client.ConnectAsync(host, options.Port, MailKit.Security.SecureSocketOptions.Auto, request.CancellationToken);
        await client.AuthenticateAsync(user, password, request.CancellationToken);
        var inbox = client.Inbox;
        await inbox.OpenAsync(MailKit.FolderAccess.ReadOnly, request.CancellationToken);
        try
        {
            while (true)
            {
                MailKit.Search.SearchQuery query = MailKit.Search.SearchQuery.DeliveredAfter(since.UtcDateTime.Date.AddDays(-1));
                if (to.Length > 0) query = query.And(MailKit.Search.SearchQuery.ToContains(to));
                if (from.Length > 0) query = query.And(MailKit.Search.SearchQuery.FromContains(from));
                if (subject.Length > 0) query = query.And(MailKit.Search.SearchQuery.SubjectContains(subject));
                foreach (var id in (await inbox.SearchAsync(query, request.CancellationToken)).Reverse())
                {
                    var message = await inbox.GetMessageAsync(id, request.CancellationToken);
                    var found = new FetchedMail(message.Subject ?? string.Empty, message.From.ToString(), message.To.ToString(), message.Date, message.TextBody ?? message.HtmlBody ?? string.Empty);
                    if (found.Date >= since) return found;
                }
                if (DateTimeOffset.UtcNow >= deadline) return null;
                await Task.Delay(3000, request.CancellationToken);
                await inbox.CheckAsync(request.CancellationToken);
            }
        }
        finally { await client.DisconnectAsync(true, CancellationToken.None); }
    }
}
