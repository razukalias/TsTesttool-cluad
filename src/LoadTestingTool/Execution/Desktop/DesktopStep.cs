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
                return await RunOnAgentAsync(request, options, code, result, started);
            if (HiddenDesktop.Wanted(options) && !HiddenDesktop.Inside)
            {
                var needs = HiddenDesktop.NeedsScreen(code);
                if (needs.Count > 0) throw new InvalidOperationException(HiddenDesktop.NeedsScreenMessage(needs));
                if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("A hidden desktop is a Windows feature.");
                return await RunOnAgentAsync(request, options, code, result, started, await HiddenDesktop.AgentAsync(request.CancellationToken));
            }
            if (HiddenDesktop.Inside) options.Viewport = "none";   // no frame window on a desktop nobody sees
            var script = CSharpScriptStepExecutor.ExpandRuntimePlaceholders(code);
            var traced = new List<StepAction>();
            var recording = ActionPictures.Open(request.RowLabel, request.Step.StepName);   // debug: a picture before every action
            (script, traced) = ActionTrace.Prepare(script, script, recording is not null);
            driver = DesktopDrivers.Factory();
            globals = new DesktopGlobals(driver, new ScriptRuntime(request.Context, null), request.CancellationToken)
            {
                TimeoutMs = Math.Max(1, options.WaitSeconds) * 1000, BaselineFolder = Path.Combine(request.WorkspaceRoot, "Baselines"), ScreensFolder = request.WorkspaceRoot,
                SystemChangesAllowed = options.SystemChanges.Trim().Equals("allowed", StringComparison.OrdinalIgnoreCase),
                RepairSimilar = !options.RepairSimilar.Trim().Equals("no", StringComparison.OrdinalIgnoreCase),
            };
            globals.AddDialogRules(options.DialogRules);
            if (recording is not null)
            {
                recording.StepStarted();
                var g = globals;
                globals.PictureHook = i =>
                {
                    var action = i >= 0 && i < traced.Count ? traced[i] : null;
                    var png = g.PictureWithBorder(action?.Code ?? string.Empty);
                    if (png is not null) recording.Save(png, action?.Number ?? i + 1, action?.Name ?? string.Empty, action?.Code ?? string.Empty, g.CurrentWindow?.Title ?? string.Empty, false);
                    return Task.CompletedTask;
                };
            }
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
                await Task.Delay(Math.Min(400, globals.PollMs * 3), CancellationToken.None);   // a dialog that the last action opened
                if (globals.DialogFailure is { } dialog) throw new DesktopDialogException(dialog);
                result.Outputs["result"] = value;
                result.Checks.AddRange(globals.Checks);
                foreach (var captured in globals.Captured) result.Outputs[captured.Key] = captured.Value;
                var body = new System.Text.Json.Nodes.JsonObject();
                if (value is not null) body["result"] = JsonSerializer.SerializeToNode(value);
                foreach (var captured in globals.Captured) body[captured.Key] = captured.Value is null ? null : JsonSerializer.SerializeToNode(captured.Value);
                result.ResponseText = body.ToJsonString();
                if (globals.CurrentWindow is { } window) { try { result.Outputs["window"] = window.Title; } catch (Exception) { } }
                result.Succeeded = true;
                if (globals.HealedNotes.Count > 0)
                {
                    result.Outputs["healed"] = globals.HealedNotes.ToList();
                    var fromTemplate = string.IsNullOrWhiteSpace(options.Source) && string.IsNullOrWhiteSpace(options.Inline);
                    var note = fromTemplate && !string.IsNullOrWhiteSpace(request.TemplatePath) ? BrowserHealing.Write(request.TemplatePath, globals.Healed, options.Heal) : null;
                    // on an agent there is no template file: the pairs go back to the PC that has it (see RunOnAgentAsync)
                    if (fromTemplate && string.IsNullOrWhiteSpace(request.TemplatePath) && globals.Healed.Count > 0)
                        result.Outputs[HealedKey] = System.Text.Json.JsonSerializer.Serialize(globals.Healed.Select(h => new[] { h.From, h.To }));
                    if (globals.HealedScreens.Count > 0)
                    {
                        if (options.Heal.Trim().Equals("update", StringComparison.OrdinalIgnoreCase))
                        {
                            foreach (var (screen, control, ways) in globals.HealedScreens) globals.Screens.Save(screen, control, ways);
                            note = (note is null ? string.Empty : note + " ") + $"({DesktopScreens.FileName} was updated)";
                        }
                        else if (!options.Heal.Trim().Equals("no", StringComparison.OrdinalIgnoreCase))
                            note = (note is null ? string.Empty : note + " ") + $"(change it in {DesktopScreens.FileName}, or set Heal to update)";
                    }
                    result.Checks.Add(new StepCheck($"Locator healed ({globals.HealedNotes.Count})", true, string.Empty, string.Join(" | ", globals.HealedNotes) + (note is null ? string.Empty : " " + note), note ?? string.Empty));
                }
                if (traced.Count > 0) result.Actions = ActionTrace.Build(traced, globals.Marks, true, string.Empty);
                if (options.Screenshot.Equals("always", StringComparison.OrdinalIgnoreCase)) result.Outputs["screenshot"] = await TakeScreenshotAsync(globals, request, result.StepName);
                if (recording is not null) { var png = globals.PictureWithBorder(string.Empty); if (png is not null) recording.Save(png, traced.Count + 1, "end", string.Empty, globals.CurrentWindow?.Title ?? string.Empty, true); recording.StepEnded(true); }
            }
            catch (Exception ex)
            {
                result.Checks.AddRange(globals.Checks);
                foreach (var captured in globals.Captured) result.Outputs[captured.Key] = captured.Value;
                if (!options.Screenshot.Equals("never", StringComparison.OrdinalIgnoreCase) && !request.CancellationToken.IsCancellationRequested)
                    result.Outputs["screenshot"] = await TakeScreenshotAsync(globals, request, result.StepName);
                if (traced.Count > 0 && ex is not CompilationErrorException) result.Actions = ActionTrace.Build(traced, globals.Marks, false, ex is OperationCanceledException && !request.CancellationToken.IsCancellationRequested ? $"The step took longer than {seconds} s." : ex.Message);
                if (recording is not null)
                {
                    var failed = traced.FirstOrDefault(a => a.Number - 1 == globals.Marks.Snapshot().LastOrDefault().Index);
                    var png = globals.PictureWithBorder(failed?.Code ?? string.Empty);
                    if (png is not null) recording.Save(png, failed?.Number ?? traced.Count + 1, "failed", failed?.Code ?? string.Empty, globals.CurrentWindow?.Title ?? string.Empty, true);
                    recording.StepEnded(false, ex.Message.Length > 300 ? ex.Message[..300] : ex.Message);
                }
                result.ErrorMessage = (ex is CompilationErrorException ? string.Empty : ActionTrace.FailedLabel(result.Actions)) + (ex is OperationCanceledException && !request.CancellationToken.IsCancellationRequested ? $"The step took longer than {seconds} s." : ex is CompilationErrorException ? ex.Message : ex.Message);
            }
            finally
            {
                if (globals.FallbacksUsed.Count > 0) result.Outputs["fallbacksUsed"] = string.Join(" | ", globals.FallbacksUsed);
                if (globals.DialogsHandled.Count > 0) result.Outputs["dialogsAnswered"] = string.Join(" | ", globals.DialogsHandled);
                if (options.CloseAtEnd.Equals("yes", StringComparison.OrdinalIgnoreCase)) foreach (var process in globals.Started) { try { process.Dispose(); } catch (Exception) { } }
            }
        }
        catch (Exception ex) { result.ErrorMessage = ex.Message; }
        finally { try { viewport?.Dispose(); } catch (Exception) { } try { driver?.Dispose(); } catch (Exception) { } }
        result.DurationMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return result;
    }

    /// <summary>Sends the script to the agent named in Run on and turns its answer into this step's result.</summary>
    /// <summary>The output an agent uses to hand the selectors it healed back to the PC that has the template (never shown as a value).</summary>
    private const string HealedKey = "_healed";

    private static async Task<StepResult> RunOnAgentAsync(StepExecutionRequest request, DesktopStepOptions options, string code, StepResult result, long started, AgentEntry? known = null)
    {
        var agent = known ?? DesktopAgents.Find(request.WorkspaceRoot, options.RunOn);
        result.LogMethod = $"Desktop (agent {agent.Name})";
        var variables = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in request.Context.Snapshot()) variables[pair.Key] = pair.Value switch { null => null, string s => s, _ => Convert.ToString(pair.Value, System.Globalization.CultureInfo.InvariantCulture) };
        try
        {
            var answer = await DesktopAgentClient.RunAsync(agent, new AgentRunRequest { StepName = request.Step.StepName, Script = code, StepConfig = request.Step.StepConfig ?? "{}", Variables = variables }, options.TimeoutSeconds, request.CancellationToken);
            result.Succeeded = answer.Succeeded; result.ErrorMessage = answer.ErrorMessage; result.ResponseText = answer.ResponseText;
            result.Checks.AddRange(answer.Checks);
            foreach (var output in answer.Outputs) result.Outputs[output.Key] = output.Value;
            // the agent healed selectors: this PC has the template, so this PC writes the healed script
            if (result.Outputs.Remove(HealedKey, out var healedJson) && healedJson is string json && !string.IsNullOrWhiteSpace(request.TemplatePath))
            {
                var pairs = (System.Text.Json.JsonSerializer.Deserialize<string[][]>(json) ?? []).Where(p => p.Length == 2).Select(p => (From: p[0], To: p[1])).ToList();
                if (BrowserHealing.Write(request.TemplatePath, pairs, options.Heal) is { } note)
                    for (var i = 0; i < result.Checks.Count; i++)
                        if (result.Checks[i].Name.StartsWith("Locator healed", StringComparison.Ordinal))
                            result.Checks[i] = result.Checks[i] with { Actual = result.Checks[i].Actual + " " + note, Message = note };
            }
            if (answer.ScreenshotPng.Length > 0)
            {
                var folder = Path.Combine(request.WorkspaceRoot, "Screenshots"); Directory.CreateDirectory(folder);
                var file = Path.Combine(folder, $"{string.Concat(request.Step.StepName.Select(c => char.IsLetterOrDigit(c) ? c : '_'))}-{agent.Name}-{DateTime.Now:yyyyMMdd-HHmmss}.png");
                await File.WriteAllBytesAsync(file, Convert.FromBase64String(answer.ScreenshotPng));
                result.Outputs["screenshot"] = file;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or InvalidDataException) { result.ErrorMessage = ex.Message; }
        result.DurationMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return result;
    }

    private static async Task<string> TakeScreenshotAsync(DesktopGlobals globals, StepExecutionRequest request, string step)
    {
        try { return await globals.Screenshot(Path.Combine(request.WorkspaceRoot, "Screenshots"), null, step); }
        catch (Exception) { return string.Empty; }
    }
}
