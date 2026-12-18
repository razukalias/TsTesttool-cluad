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
            if (server.Length == 0) throw new InvalidDataException("The Mail step needs a Server: the web address of Mailpit or MailHog (http://mail.test:8025) or an IMAP host (imap.example.com).");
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
            if (MailFetcher.IsTestServer(server, provider))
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
