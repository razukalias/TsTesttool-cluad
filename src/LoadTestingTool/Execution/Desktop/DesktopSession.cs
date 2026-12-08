using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using LoadTestingTool.Domain;

namespace LoadTestingTool.Execution.Desktop;

/// <summary>What one action did: it worked, a check failed, or it could not be done.</summary>
public sealed record DesktopActionResult(bool Ok, string Message, IReadOnlyList<StepCheck> FailedChecks)
{
    public static readonly DesktopActionResult Done = new(true, string.Empty, []);
}

/// <summary>
/// Runs a Desktop script one action at a time, for the step-through of the recorder: the actions share the program, the window and the variables
/// (every action goes on from the one before it, like the lines of the whole script). Nothing is closed when the session ends unless <see cref="CloseStarted"/> is called.
/// </summary>
public sealed class DesktopSession : IDisposable
{
    private readonly DesktopGlobals _globals;
    private readonly CancellationTokenSource _cancel = new();
    private ScriptState<object?>? _state;

    public DesktopSession(IDesktopDriver driver, int timeoutMs = 15000, Dictionary<string, string?>? variables = null, IDesktopViewport? viewport = null, string? baselineFolder = null)
    {
        var context = new Domain.ExecutionContext();
        foreach (var pair in variables ?? []) context.Set(pair.Key, pair.Value);
        _globals = new DesktopGlobals(driver, new ScriptRuntime(context, null), _cancel.Token) { TimeoutMs = Math.Max(1, timeoutMs) };
        if (baselineFolder is not null) _globals.BaselineFolder = baselineFolder;
        if (viewport is not null) _globals.Viewport = viewport;
    }

    public DesktopGlobals Globals => _globals;

    /// <summary>Runs one action (any lines of script). A check that fails is reported but is not an error of the session; an exception leaves the session as it was.</summary>
    public async Task<DesktopActionResult> RunAsync(string code, CancellationToken cancel = default)
    {
        var before = _globals.Checks.Count;
        var options = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly)
            .AddImports("System", "System.Linq", "System.Collections.Generic", "System.Threading.Tasks", "System.Text.RegularExpressions", "LoadTestingTool.Domain", "LoadTestingTool.Execution.Desktop");
        var script = CSharpScriptStepExecutor.ExpandRuntimePlaceholders(code);
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_cancel.Token, cancel);
            _state = _state is null
                ? await CSharpScript.RunAsync<object?>(script, options, _globals, typeof(DesktopGlobals), linked.Token)
                : await _state.ContinueWithAsync<object?>(script, options, linked.Token);
        }
        catch (CompilationErrorException ex) { return new DesktopActionResult(false, ex.Message, []); }
        catch (OperationCanceledException) { return new DesktopActionResult(false, "Stopped.", []); }
        catch (Exception ex) { return new DesktopActionResult(false, ex.Message, _globals.Checks.Skip(before).Where(c => !c.Passed).ToList()); }
        var failed = _globals.Checks.Skip(before).Where(c => !c.Passed).ToList();
        return failed.Count == 0 ? DesktopActionResult.Done : new DesktopActionResult(false, string.Join("; ", failed.Select(c => $"{c.Name}: expected {c.Expected}, found {c.Actual}")), failed);
    }

    /// <summary>Closes the programs the actions started.</summary>
    public void CloseStarted() { foreach (var process in _globals.Started) { try { process.Dispose(); } catch (Exception) { } } }

    public void Dispose() { _cancel.Cancel(); _cancel.Dispose(); }
}
