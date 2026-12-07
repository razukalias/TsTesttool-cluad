using System.Diagnostics;
using System.Text.Json;
using LoadTestingTool.Domain;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;

namespace LoadTestingTool.Execution.Desktop;

/// <summary>
/// The Desktop step: runs a C# script that drives a Windows program through UI Automation (<see cref="DesktopGlobals"/>): start the program, find windows and controls, click, type, wait, check.
/// A failed check is a FAIL row and the script goes on; anything else that goes wrong ends the step, with a screenshot.
/// </summary>
public sealed class DesktopStepExecutor : IStepExecutor
{
    public StepType StepType => StepType.Desktop;

    public async Task<StepResult> ExecuteAsync(StepExecutionRequest request)
    {
        var started = Stopwatch.GetTimestamp();
        var result = new StepResult { StepType = StepType, StepName = request.Step.StepName };
        DesktopGlobals? globals = null;
        IDesktopViewport? viewport = null;
        IDesktopDriver? driver = null;
        var options = new DesktopStepOptions();
        try
        {
            options = StepConfig.Read<DesktopStepOptions>(request.Step);
            var code = string.IsNullOrWhiteSpace(request.TemplateText) ? options.Inline : request.TemplateText;
            if (!string.IsNullOrWhiteSpace(options.Source)) code = await File.ReadAllTextAsync(WorkspaceGuard.Resolve(request.WorkspaceRoot, options.Source), request.CancellationToken);
            if (string.IsNullOrWhiteSpace(code)) throw new InvalidDataException("A Desktop step needs a script (the Template, or Inline in the step settings).");
            result.RequestText = code;
            result.LogMethod = "Desktop (this PC)";
            result.LogBody = code;
            if (!options.RunOn.Trim().Equals("this pc", StringComparison.OrdinalIgnoreCase) && options.RunOn.Trim().Length > 0)
                throw new NotSupportedException($"Run on '{options.RunOn}': running on an agent is not available yet. Use 'this pc'.");
            var script = CSharpScriptStepExecutor.ExpandRuntimePlaceholders(code);
            driver = DesktopDrivers.Factory();
            globals = new DesktopGlobals(driver, new ScriptRuntime(request.Context, null), request.CancellationToken) { TimeoutMs = Math.Max(1, options.WaitSeconds) * 1000 };
            if (options.Viewport.Trim().Equals("frame", StringComparison.OrdinalIgnoreCase))
            {
                var w = Math.Clamp(options.ViewportWidth, 200, 7680); var h = Math.Clamp(options.ViewportHeight, 150, 4320);
                viewport = DesktopViewports.Factory(request.Step.StepName, w, h) ?? new DesktopViewports.FixedViewport(w, h);
                globals.Viewport = viewport;
            }
            var seconds = Math.Max(1, options.TimeoutSeconds);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(request.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
            var scriptOptions = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly)
                .AddImports("System", "System.Linq", "System.Collections.Generic", "System.Threading.Tasks", "System.Text.RegularExpressions", "LoadTestingTool.Domain", "LoadTestingTool.Execution.Desktop");
            try
            {
                var value = await CSharpScript.EvaluateAsync<object?>(script, scriptOptions, globals, typeof(DesktopGlobals), timeout.Token);
                result.Outputs["result"] = value;
                result.Checks.AddRange(globals.Checks);
                foreach (var captured in globals.Captured) result.Outputs[captured.Key] = captured.Value;
                var body = new System.Text.Json.Nodes.JsonObject();
                if (value is not null) body["result"] = JsonSerializer.SerializeToNode(value);
                foreach (var captured in globals.Captured) body[captured.Key] = captured.Value is null ? null : JsonSerializer.SerializeToNode(captured.Value);
                result.ResponseText = body.ToJsonString();
                if (globals.CurrentWindow is { } window) { try { result.Outputs["window"] = window.Title; } catch (Exception) { } }
                result.Succeeded = true;
                if (options.Screenshot.Equals("always", StringComparison.OrdinalIgnoreCase)) result.Outputs["screenshot"] = await TakeScreenshotAsync(globals, request, result.StepName);
            }
            catch (Exception ex)
            {
                result.Checks.AddRange(globals.Checks);
                foreach (var captured in globals.Captured) result.Outputs[captured.Key] = captured.Value;
                if (!options.Screenshot.Equals("never", StringComparison.OrdinalIgnoreCase) && !request.CancellationToken.IsCancellationRequested)
                    result.Outputs["screenshot"] = await TakeScreenshotAsync(globals, request, result.StepName);
                result.ErrorMessage = (ex is OperationCanceledException && !request.CancellationToken.IsCancellationRequested ? $"The step took longer than {seconds} s." : ex is CompilationErrorException ? ex.Message : ex.Message);
            }
            finally
            {
                if (options.CloseAtEnd.Equals("yes", StringComparison.OrdinalIgnoreCase)) foreach (var process in globals.Started) { try { process.Dispose(); } catch (Exception) { } }
            }
        }
        catch (Exception ex) { result.ErrorMessage = ex.Message; }
        finally { try { viewport?.Dispose(); } catch (Exception) { } try { driver?.Dispose(); } catch (Exception) { } }
        result.DurationMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return result;
    }

    private static async Task<string> TakeScreenshotAsync(DesktopGlobals globals, StepExecutionRequest request, string step)
    {
        try { return await globals.Screenshot(Path.Combine(request.WorkspaceRoot, "Screenshots"), null, step); }
        catch (Exception) { return string.Empty; }
    }
}
