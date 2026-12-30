using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LoadTestingTool.Domain;

namespace LoadTestingTool.Execution.Desktop;

/// <summary>What the runner asks an agent to do: run this script with these settings, with these variables.</summary>
public sealed class AgentRunRequest
{
    public string StepName { get; set; } = string.Empty;
    public string Script { get; set; } = string.Empty;
    public string StepConfig { get; set; } = "{}";
    public Dictionary<string, string?> Variables { get; set; } = [];
}

/// <summary>What an agent sends back: the outcome of the script, its checks and values, and the picture (PNG) taken when the step wanted one.</summary>
public sealed class AgentRunResponse
{
    public bool Succeeded { get; set; }
    public string ErrorMessage { get; set; } = string.Empty;
    public string ResponseText { get; set; } = string.Empty;
    public long DurationMs { get; set; }
    public List<StepCheck> Checks { get; set; } = [];
    public Dictionary<string, string?> Outputs { get; set; } = [];
    public string ScreenshotPng { get; set; } = string.Empty;   // base64
}

/// <summary>A computer (VM or test PC) that runs the Desktop steps instead of the runner: where it is and the key it wants.</summary>
public sealed record AgentEntry(string Name, string Url, string Key);

public static class DesktopAgents
{
    public const string FileName = "agents.json";

    /// <summary>The agents the runner knows: agents.json in the workbook folder, then next to the program. [{"name":"vm1","url":"http://10.0.0.5:7710","key":"…"}]</summary>
    public static IReadOnlyList<AgentEntry> Load(string workspaceRoot)
    {
        var list = new List<AgentEntry>();
        foreach (var folder in new[] { workspaceRoot, AppContext.BaseDirectory })
        {
            var path = Path.Combine(folder, FileName);
            if (!File.Exists(path)) continue;
            try
            {
                foreach (var node in JsonNode.Parse(File.ReadAllText(path)) as JsonArray ?? [])
                {
                    var name = node?["name"]?.ToString() ?? string.Empty; var url = node?["url"]?.ToString() ?? string.Empty;
                    if (name.Length > 0 && url.Length > 0 && !list.Any(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) list.Add(new AgentEntry(name, url.TrimEnd('/'), node?["key"]?.ToString() ?? string.Empty));
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException) { throw new InvalidDataException($"{path} cannot be read: {ex.Message}"); }
        }
        return list;
    }

    public static AgentEntry Find(string workspaceRoot, string name)
        => Load(workspaceRoot).FirstOrDefault(a => a.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))
           ?? throw new InvalidOperationException($"Run on '{name}': no agent with that name in {FileName} (looked in {workspaceRoot} and the program folder). Known agents: {string.Join(", ", Load(workspaceRoot).Select(a => a.Name).DefaultIfEmpty("none"))}.");
}

/// <summary>The runner's side: sends the step to the agent and turns the answer into a step result.</summary>
public static class DesktopAgentClient
{
    public static async Task<AgentRunResponse> RunAsync(AgentEntry agent, AgentRunRequest request, int timeoutSeconds, CancellationToken cancel)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(Math.Max(30, timeoutSeconds + 30)) };
        using var message = new HttpRequestMessage(HttpMethod.Post, agent.Url + "/run") { Content = JsonContent.Create(request) };
        message.Headers.Add("X-Agent-Key", agent.Key);
        try
        {
            using var response = await http.SendAsync(message, cancel);
            if (response.StatusCode == HttpStatusCode.Unauthorized) throw new InvalidOperationException($"Agent '{agent.Name}' refused the key (check the key in {DesktopAgents.FileName}).");
            var text = await response.Content.ReadAsStringAsync(cancel);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Agent '{agent.Name}' answered {(int)response.StatusCode}: {text}");
            return JsonSerializer.Deserialize<AgentRunResponse>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidOperationException($"Agent '{agent.Name}' sent an empty answer.");
        }
        catch (HttpRequestException ex) { throw new InvalidOperationException($"Agent '{agent.Name}' at {agent.Url} cannot be reached: {ex.Message}. Is the agent running (OmniTestEngine.Runner --desktop-agent) and the port open?"); }
        catch (TaskCanceledException) when (!cancel.IsCancellationRequested) { throw new TimeoutException($"Agent '{agent.Name}' did not answer in time."); }
    }

    /// <summary>Checks that an agent is there and the key fits; returns its name and system.</summary>
    public static async Task<string> PingAsync(AgentEntry agent, CancellationToken cancel)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        using var message = new HttpRequestMessage(HttpMethod.Get, agent.Url + "/ping");
        message.Headers.Add("X-Agent-Key", agent.Key);
        using var response = await http.SendAsync(message, cancel);
        if (response.StatusCode == HttpStatusCode.Unauthorized) throw new InvalidOperationException("The agent refused the key.");
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancel);
    }
}

/// <summary>
/// The agent: runs on the VM or test PC, listens on a port and runs the Desktop scripts it is sent on its own desktop. One script at a time (there is one mouse, keyboard and screen).
/// Started with <c>OmniTestEngine.Runner --desktop-agent --port 7710 --key SECRET</c>.
/// </summary>
public sealed class DesktopAgentServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly string _key; private readonly string _name;
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;

    public int Port { get; }

    public DesktopAgentServer(int port, string key, string? name = null, bool anyHost = true)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("An agent needs a key.", nameof(key));
        Port = port; _key = key; _name = name ?? Environment.MachineName;
        _listener.Prefixes.Add(anyHost ? $"http://+:{port}/" : $"http://127.0.0.1:{port}/");
    }

    public void Start()
    {
        try { _listener.Start(); }
        catch (HttpListenerException ex) { throw new InvalidOperationException($"The agent cannot listen on port {Port}: {ex.Message}. Run it as administrator once, or allow it: netsh http add urlacl url=http://+:{Port}/ user=Everyone", ex); }
        _loop = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            catch (Exception) when (_stop.IsCancellationRequested) { return; }
            catch (HttpListenerException) { return; }
            _ = Task.Run(() => HandleAsync(context));
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        try
        {
            if (!string.Equals(context.Request.Headers["X-Agent-Key"], _key, StringComparison.Ordinal)) { await ReplyAsync(context, 401, "{\"error\":\"key\"}"); return; }
            var path = context.Request.Url?.AbsolutePath ?? "/";
            if (context.Request.HttpMethod == "GET" && path == "/ping") { await ReplyAsync(context, 200, JsonSerializer.Serialize(new { name = _name, os = System.Runtime.InteropServices.RuntimeInformation.OSDescription })); return; }
            if (context.Request.HttpMethod == "POST" && path == "/run")
            {
                AgentRunRequest request;
                using (var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8)) request = JsonSerializer.Deserialize<AgentRunRequest>(await reader.ReadToEndAsync(), new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? new AgentRunRequest();
                await _one.WaitAsync(_stop.Token);
                try { await ReplyAsync(context, 200, JsonSerializer.Serialize(await RunAsync(request, _stop.Token), new JsonSerializerOptions(JsonSerializerDefaults.Web))); }
                finally { _one.Release(); }
                return;
            }
            await ReplyAsync(context, 404, "{\"error\":\"not found\"}");
        }
        catch (Exception ex) { try { await ReplyAsync(context, 500, JsonSerializer.Serialize(new { error = ex.Message })); } catch (Exception) { } }
    }

    /// <summary>Runs a script here, the way the step would on this PC.</summary>
    public static async Task<AgentRunResponse> RunAsync(AgentRunRequest request, CancellationToken cancel)
    {
        var config = (JsonNode.Parse(string.IsNullOrWhiteSpace(request.StepConfig) ? "{}" : request.StepConfig) as JsonObject) ?? new JsonObject();
        config["RunOn"] = "this pc";
        var context = new Domain.ExecutionContext();
        foreach (var pair in request.Variables) context.Set(pair.Key, pair.Value);
        var root = Path.Combine(Path.GetTempPath(), "tst-agent-" + Guid.NewGuid().ToString("N"));
        try
        {
            var result = await new DesktopStepExecutor().ExecuteAsync(new StepExecutionRequest
            {
                Step = new RequestStep { StepName = request.StepName, StepType = StepType.Desktop, StepConfig = config.ToJsonString() },
                Context = context, WorkspaceRoot = root, TemplateText = request.Script, CancellationToken = cancel,
            });
            var response = new AgentRunResponse { Succeeded = result.Succeeded, ErrorMessage = result.ErrorMessage, ResponseText = result.ResponseText, DurationMs = result.DurationMs, Checks = result.Checks };
            foreach (var output in result.Outputs)
            {
                if (output.Key == "screenshot") { if (output.Value is string file && File.Exists(file)) response.ScreenshotPng = Convert.ToBase64String(File.ReadAllBytes(file)); continue; }
                response.Outputs[output.Key] = output.Value switch { null => null, string s => s, _ => JsonSerializer.Serialize(output.Value) };
            }
            return response;
        }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch (Exception) { } }
    }

    private static async Task ReplyAsync(HttpListenerContext context, int status, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        context.Response.StatusCode = status; context.Response.ContentType = "application/json"; context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes);
        context.Response.Close();
    }

    public void Dispose() { _stop.Cancel(); try { _listener.Close(); } catch (Exception) { } try { _loop?.Wait(500); } catch (Exception) { } }
}
