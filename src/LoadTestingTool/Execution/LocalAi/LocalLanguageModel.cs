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
        "You help a tester understand why rows of a load test failed. The tool replays a browser's recorded requests for many users " +
        "(a hybrid load). You get the tool's own finding (made by rules), the error text, and lines of the page the browser got compared with the page the users got. " +
        "Answer in plain English, at most 120 words, in two parts: 'Why:' one to three sentences on the most likely cause, naming the field, value or page text that shows it; " +
        "'Try:' one to three concrete steps in the tool (record again, a formula such as {{$guid}}, a column per row such as WindowsUser, Leave out these requests, a check that is too strict) " +
        "or on the server. If the lines do not show the cause, say so and say what to look at. Do not invent values that are not in the text.";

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

    /// <summary>The question for one group: the rules' finding, the error, and the differing page lines first, cut to <see cref="PageBudget"/>.</summary>
    public static string Question(FailureGroup group)
    {
        var text = new StringBuilder();
        text.AppendLine($"Failed rows: {group.Count} (for example {string.Join(", ", group.Rows.Take(3))})");
        text.AppendLine($"Step: {group.Step}");
        text.AppendLine($"Where: {group.Where}");
        text.AppendLine($"Finding of the rules: {group.Cause} (whose problem: {group.Whose})");
        text.AppendLine($"Suggestion of the rules: {group.Suggestion}");
        text.AppendLine("Error text: " + Cut(group.Example, 600));
        var lines = FailureExplainer.ComparisonLines(group.Comparison);
        if (lines.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("Page lines, browser | users (lines that differ come first, marked *):");
            var used = 0;
            foreach (var (browser, users, differs) in lines)
            {
                if (browser.Length == 0 && users.Length == 0) continue;
                var line = $"{(differs ? "* " : "  ")}{Cut(browser, 200)} | {Cut(users, 200)}";
                if (used + line.Length > PageBudget * 2) break;
                text.AppendLine(line);
                used += line.Length;
            }
        }
        return text.ToString();
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    private static string Chat(string address) => address.TrimEnd('/') + (address.TrimEnd('/').EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? string.Empty : "/v1") + "/chat/completions";
    private static string Models(string address) => address.TrimEnd('/') + (address.TrimEnd('/').EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? string.Empty : "/v1") + "/models";

    /// <summary>Asks the model to explain one group. Never throws: a server that is not running, refused or slow gives an answer with Ok false that says what to do.</summary>
    public static async Task<ModelAnswer> ExplainAsync(FailureGroup group, LocalAiSettings? settings = null, HttpMessageHandler? handler = null, CancellationToken cancel = default)
    {
        settings ??= LocalAiSettings.Current;
        if (!IsLocal(settings.ModelAddress, out var why)) return new(false, $"Not asked: {why}. Change the address in Tools → Local AI.");
        var body = new JsonObject
        {
            ["model"] = settings.ModelName,
            ["temperature"] = 0.2,
            ["max_tokens"] = 350,
            ["stream"] = false,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = Instructions },
                new JsonObject { ["role"] = "user", ["content"] = Question(group) },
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

    /// <summary>Test in Tools → Local AI: whether a server answers at the address and whether it has the model.</summary>
    public static async Task<ModelAnswer> CheckAsync(LocalAiSettings settings, HttpMessageHandler? handler = null, CancellationToken cancel = default)
    {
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
