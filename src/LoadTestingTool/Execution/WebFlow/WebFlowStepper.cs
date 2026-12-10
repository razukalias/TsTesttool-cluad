using System.Text.Json;
using LoadTestingTool.Domain;

namespace LoadTestingTool.Execution.WebFlow;

/// <summary>Sends the requests of a flow one at a time (for the "Step through" window): after each one the caller can see what was sent, what came back and which values were taken out, and then decides to go on. One session, as one user.</summary>
public sealed class WebFlowStepper
{
    private readonly WebFlowDefinition _flow;
    private readonly WebFlowSession _session;
    private readonly WebFlowStepOptions _options;
    private readonly IReadOnlyDictionary<string, object?> _row;

    public WebFlowStepper(string flowJson, IReadOnlyDictionary<string, object?> variables, string settingsJson)
    {
        _flow = WebFlowDefinition.Parse(flowJson);
        _options = StepConfig.Read<WebFlowStepOptions>(new RequestStep { StepType = StepType.WebFlow, StepConfig = string.IsNullOrWhiteSpace(settingsJson) ? "{}" : settingsJson });
        var context = new LoadTestingTool.Domain.ExecutionContext();
        foreach (var pair in variables) context.Set(pair.Key, pair.Value);
        _session = WebFlowSession.For(context, !_options.WindowsSignIn.Equals("no", StringComparison.OrdinalIgnoreCase), _options.FollowRedirects.Equals("yes", StringComparison.OrdinalIgnoreCase));
        WebFlowStepExecutor.AddCookies(_session, _flow);
        _row = context.Snapshot();
    }

    public int Count => _flow.Requests.Count;
    /// <summary>The number of the next request (0-based); equals Count when all were sent.</summary>
    public int Next { get; private set; }
    public bool Done => Next >= Count;
    public WebFlowRequest Peek => _flow.Requests[Next];

    /// <summary>Sends the next request (the wait between requests is skipped: the person decides when to go on).</summary>
    public async Task<(WebFlowRequest Request, WebFlowStepExecutor.Outcome Outcome)> SendNextAsync(CancellationToken cancel = default)
    {
        var item = _flow.Requests[Next];
        var outcome = await WebFlowStepExecutor.RunOneAsync(_session, item, Next + 1, _row, _options, stopOnFailure: false, pauses: false, cancel);
        Next++;
        return (item, outcome);
    }
}
