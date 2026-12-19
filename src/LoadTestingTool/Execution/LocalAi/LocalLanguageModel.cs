using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LoadTestingTool.Execution.LocalAi;

/// <summary>What a language model said about one group of failed rows, or why it could not say anything.</summary>
public sealed record ModelAnswer(bool Ok, string Text);

/// <summary>
/// Explain in words: asks a small language model (Phi-4-mini by default) that runs on this PC, or on a machine in your own network, through the
/// OpenAI-style chat address that Ollama, Foundry Local and LM Studio all offer. The address must be this PC or a private network address: a
/// public address is refused before anything is sent, so the pages of a run never leave your network. Nothing here runs unless the person
/// presses Explain in words with "Smart linking + explanations" on.
/// </summary>
public static class LocalLanguageModel
{
    public const string DefaultAddress = "http://localhost:11434/v1";
    public const string DefaultModel = "phi4-mini";

    /// <summary>How much of each side of the comparison goes into the question (a small model on a CPU reads about 1,000 words in some seconds).</summary>
    internal const int PageBudget = 2400;

    /// <summary>How long one explanation may take: a 3.8B model on a laptop CPU writes about 5–15 words a second.</summary>
    public static TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(180);

    internal const string Instructions =
        "You help a tester understand why rows of a test failed. The tool gives you its own finding, the error, and either the text the users' page showed " +
        "where the browser's page differed, or what a check expected and what the page had (often Swedish). Reply in exactly this form and nothing more:\n" +
        "Why: one or two sentences on the cause, based on that text (translate it in your head if it is Swedish) and the finding\n" +
        "Try: one to three short, concrete steps in the test or on the server\n" +
        "Only use facts from the input. Do not repeat yourself.";

    /// <summary>Whether the address is this PC or a private network (10.x, 172.16–31.x, 192.168.x, 169.254.x, fc00::/7, a single-word name); everything else is refused.</summary>
    public static bool IsLocal(string address, out string reason)
    {
        reason = string.Empty;
        if (!Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            reason = "the address is not an http:// address";
            return false;
        }
        if (uri.IsLoopback) return true;
        if (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip)) { if (IsPrivate(ip)) return true; }
        else if (!uri.Host.Contains('.') || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
            return true;   // a machine name in the own network (no dots, or a local suffix)
        reason = $"{uri.Host} is not this PC or an address in your own network: the pages of a run must not leave it";
        return false;
    }

    private static bool IsPrivate(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetworkV6) return ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    /// <summary>
    /// The question for one group: the rules' finding, the error, and what the users' page showed where the browser's differed (the tool finds that
    /// text itself, so the small model only has to translate and explain it). Short on purpose: a CPU reads a long question slowly.
    /// </summary>
    public static string Question(FailureGroup group)
    {
        var text = new StringBuilder();
        text.AppendLine($"Failed rows: {group.Count}");
        text.AppendLine($"Step: {group.Step}");
        text.AppendLine($"Where: {group.Where}");
        text.AppendLine($"Finding of the rules: {group.Cause} (whose problem: {group.Whose})");
        text.AppendLine("Error text: " + Cut(group.Example, 500));
        if (group.Checks.Count > 0)
        {
            text.AppendLine("The check expected → what the page had, for the first rows:");
            foreach (var (expected, found) in group.Checks.Take(3)) text.AppendLine($"- expected \"{Cut(expected, 200)}\" → found \"{Cut(found, 200)}\"");
            group.UsersText = group.Checks[0].Found;
            return text.ToString();
        }
        var differing = FailureExplainer.ComparisonLines(group.Comparison).Where(l => l.Differs && (l.Browser.Length > 0 || l.Users.Length > 0)).ToList();
        var users = new List<string>();
        var browser = new List<string>();
        var used = 0;
        foreach (var (b, u, _) in differing)
        {
            var extra = Extra(b, u);
            var gone = Extra(u, b);
            if (used + extra.Length + gone.Length > PageBudget) break;
            if (extra.Length > 0) users.Add(Cut(extra, 300));
            if (gone.Length > 0) browser.Add(Cut(gone, 300));
            used += extra.Length + gone.Length;
        }
        text.AppendLine("The users' page showed (the browser's did not): " + (users.Count > 0 ? string.Join(" / ", users.Distinct()) : "(no comparison)"));
        group.UsersText = users.Count > 0 ? string.Join(" / ", users.Distinct()) : null;
        if (browser.Count > 0) text.AppendLine("Browser's page instead: " + string.Join(" / ", browser.Distinct()));
        return text.ToString();
    }

    /// <summary>What <paramref name="after"/> has that <paramref name="before"/> does not: the text added at its end or start, else its words not in <paramref name="before"/>.</summary>
    internal static string Extra(string before, string after)
    {
        if (after.Length == 0) return string.Empty;
        if (before.Length == 0) return after;
        if (after.StartsWith(before, StringComparison.Ordinal)) return after[before.Length..].Trim();
        if (after.EndsWith(before, StringComparison.Ordinal)) return after[..^before.Length].Trim();
        var known = before.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        return string.Join(' ', after.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !known.Contains(w)));
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    private static string Chat(string address) => address.TrimEnd('/') + (address.TrimEnd('/').EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? string.Empty : "/v1") + "/chat/completions";
    private static string Models(string address) => address.TrimEnd('/') + (address.TrimEnd('/').EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? string.Empty : "/v1") + "/models";

    /// <summary>Asks the model to explain one group. Never throws: a server that is not running, refused or slow gives an answer with Ok false that says what to do.</summary>
    public static async Task<ModelAnswer> ExplainAsync(FailureGroup group, LocalAiSettings? settings = null, HttpMessageHandler? handler = null, CancellationToken cancel = default)
    {
        settings ??= LocalAiSettings.Current;
        var answer = await AskAsync(Instructions, Question(group), 350, settings, cancel, handler).ConfigureAwait(false);
        // the page's own words, as they are: a small model translating them can get them wrong
        var shown = group.Checks.Count > 0 ? "The page had" : "The users' page said";
        return answer.Ok && group.UsersText is { Length: > 0 } said ? answer with { Text = $"{shown}: \"{Cut(said, 300)}\"\n{answer.Text}" } : answer;
    }

    /// <summary>Asks the model one question (built in or the server, as chosen in Tools → Local AI). Never throws: Ok false with what to do.</summary>
    public static async Task<ModelAnswer> AskAsync(string system, string question, int maxTokens, LocalAiSettings? settings = null, CancellationToken cancel = default, HttpMessageHandler? handler = null)
    {
        settings ??= LocalAiSettings.Current;
        if (settings.Source == ModelSource.BuiltIn) return await BuiltInAsync(system, question, maxTokens, cancel).ConfigureAwait(false);
        if (!IsLocal(settings.ModelAddress, out var why)) return new(false, $"Not asked: {why}. Change the address in Tools → Local AI.");
        var body = new JsonObject
        {
            ["model"] = settings.ModelName,
            ["temperature"] = 0.2,
            ["max_tokens"] = maxTokens,
            ["stream"] = false,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = question },
            },
        };
        using var client = Client(handler);
        try
        {
            using var response = await client.PostAsync(Chat(settings.ModelAddress), JsonContent.Create(body), cancel).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return new(false, (int)response.StatusCode == 404 && text.Contains("model", StringComparison.OrdinalIgnoreCase)
                    ? $"The server has no model \"{settings.ModelName}\". With Ollama: ollama pull {settings.ModelName}. Or change the model name in Tools → Local AI."
                    : $"The model server answered {(int)response.StatusCode}: {Cut(text, 200)}");
            using var json = JsonDocument.Parse(text);
            var answer = json.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()?.Trim() ?? string.Empty;
            // some models think aloud first in <think> … </think>: only the answer is shown
            answer = System.Text.RegularExpressions.Regex.Replace(answer, @"<think>.*?</think>", string.Empty, System.Text.RegularExpressions.RegexOptions.Singleline).Trim();
            return answer.Length == 0 ? new(false, "The model gave an empty answer.") : new(true, answer);
        }
        catch (TaskCanceledException) when (!cancel.IsCancellationRequested)
        {
            return new(false, $"The model took longer than {Timeout.TotalSeconds:0} s. A smaller model or a faster PC helps; the rules' finding above still holds.");
        }
        catch (HttpRequestException ex)
        {
            return new(false, $"No model server answered at {settings.ModelAddress} ({ex.Message}). Start one on this PC, for example: install Ollama and run  ollama pull {DefaultModel}  (it then listens on {DefaultAddress}).");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            return new(false, "The server's answer was not an OpenAI-style chat answer: is the address the /v1 address of Ollama, Foundry Local or LM Studio?");
        }
    }

    private static async Task<ModelAnswer> BuiltInAsync(string system, string question, int maxTokens, CancellationToken cancel)
    {
        if (!BuiltInModel.IsInstalled) return new(false, $"The built-in model is not installed: Tools → Local AI → Install ({BuiltInModel.Size(BuiltInModel.TotalBytes)}, once). Or choose a model server there.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(Timeout);
        try
        {
            var answer = await BuiltInEngine.AnswerAsync(system, question, maxTokens, limit.Token).ConfigureAwait(false);
            return answer.Length == 0 ? new(false, "The model gave an empty answer.") : new(true, answer);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            return new(false, $"The model took longer than {Timeout.TotalSeconds:0} s. The rules' finding above still holds.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // a broken or half-copied model, too little memory, or a PC the runtime does not support: say so, never crash the window
            return new(false, "The built-in model could not run: " + ex.Message + (ex is OutOfMemoryException ? " (it needs about 5 GB of free memory)" : " — Uninstall and Install it again in Tools → Local AI if this stays."));
        }
    }

    /// <summary>Test in Tools → Local AI: whether the model answers (built in: a short question, timed; server: whether it has the model).</summary>
    public static async Task<ModelAnswer> CheckAsync(LocalAiSettings settings, HttpMessageHandler? handler = null, CancellationToken cancel = default)
    {
        if (settings.Source == ModelSource.BuiltIn)
        {
            if (!BuiltInModel.IsInstalled) return new(false, "The built-in model is not installed yet: press Install.");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var reply = await BuiltInEngine.AnswerAsync("Answer with one word.", "Say OK.", 8, cancel).ConfigureAwait(false);
                return new(true, $"The built-in model answers (\"{Cut(reply, 40)}\") in {watch.Elapsed.TotalSeconds:0.0} s, loading included.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { return new(false, "The built-in model could not run: " + ex.Message); }
        }
        if (!IsLocal(settings.ModelAddress, out var why)) return new(false, $"Refused: {why}.");
        using var client = Client(handler, TimeSpan.FromSeconds(10));
        try
        {
            var text = await client.GetStringAsync(Models(settings.ModelAddress), cancel).ConfigureAwait(false);
            using var json = JsonDocument.Parse(text);
            var names = json.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
                ? data.EnumerateArray().Select(m => m.TryGetProperty("id", out var id) ? id.GetString() ?? string.Empty : string.Empty).Where(n => n.Length > 0).ToList()
                : [];
            var has = names.Any(n => n.Equals(settings.ModelName, StringComparison.OrdinalIgnoreCase) || n.StartsWith(settings.ModelName + ":", StringComparison.OrdinalIgnoreCase));
            return has
                ? new(true, $"Found: the server at {settings.ModelAddress} has {settings.ModelName}.")
                : new(false, $"The server answers but has no \"{settings.ModelName}\"" + (names.Count > 0 ? $" (it has {string.Join(", ", names.Take(6))})" : string.Empty) + $". With Ollama: ollama pull {settings.ModelName}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new(false, $"No model server answered at {settings.ModelAddress}. Install Ollama and run  ollama pull {DefaultModel}, or start Foundry Local / LM Studio and paste its address.");
        }
        catch (JsonException)
        {
            return new(false, "Something answered, but not like an OpenAI-style model server.");
        }
    }

    private static HttpClient Client(HttpMessageHandler? handler, TimeSpan? timeout = null)
    {
        // never through a proxy: the address is in the own network, and a proxy could carry the pages out of it
        var client = handler is null ? new HttpClient(new HttpClientHandler { UseProxy = false }) : new HttpClient(handler, disposeHandler: false);
        client.Timeout = timeout ?? Timeout;
        return client;
    }
}
