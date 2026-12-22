using System.Diagnostics;
using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

/// <summary>Per-action wait and retry: the step's Pause between actions and Retry a failed action, and an action's own numbers that replace them.</summary>
public class ActionTimingTests
{
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    [Fact]
    public void An_action_keeps_its_own_wait_and_retry_in_a_comment_and_gets_them_back()
    {
        var action = new RecordedAction("code", null, "await page.ClickAsync(\"#save\");", Name: "Save", Wait: 0, Retry: 2);
        var script = BrowserCode.Generate([action, new RecordedAction("code", null, "await page.ClickAsync(\"#next\");")]);
        Assert.Contains("// tst-action: wait=0 retry=2", script);
        var back = BrowserCode.ParseScript(script);
        Assert.Equal(0, back[0].Wait); Assert.Equal(2, back[0].Retry); Assert.Equal("Save", back[0].Name);
        Assert.Equal("await page.ClickAsync(\"#save\");", back[0].Value);
        Assert.Null(back[1].Wait); Assert.Null(back[1].Retry);   // the other uses the step's settings
        Assert.Equal((null, null), ActionSettings.Of("await page.ClickAsync(\"#x\");"));
        Assert.Equal((5000, (int?)null), ActionSettings.Of("// tst-action: wait=5000\nawait page.ClickAsync(\"#x\");"));
    }

    [Fact]
    public void Statements_are_wrapped_for_retry_and_others_are_left_alone()
    {
        Assert.Equal("await Try(3, -1, async () => { await page.ClickAsync(\"#a\"); });", ActionSettings.WithRetry("await page.ClickAsync(\"#a\");", 3, -1));
        Assert.Equal("// tst-name: Open\nvar popup = await Try(1, 2, async () => await page.RunAndWaitForPopupAsync(async () => { await page.ClickAsync(\"#b\"); }));",
            ActionSettings.WithRetry("// tst-name: Open\nvar popup = await page.RunAndWaitForPopupAsync(async () => { await page.ClickAsync(\"#b\"); });", 1, 2));
        Assert.Null(ActionSettings.WithRetry("if (x) { await page.ClickAsync(\"#a\"); }", 0, 1));
        Assert.Null(ActionSettings.WithRetry("var n = 3;", 0, 1));
    }

    [Fact]
    public void Only_failures_before_the_action_did_anything_are_tried_again()
    {
        Assert.True(ActionRetry.BeforeActing(new TimeoutException("Timeout 1000ms exceeded.\nCall log:\n  - waiting for Locator(\"#late\")")));
        Assert.True(ActionRetry.BeforeActing(new PlaywrightException("Element is not visible\n  - element is not visible\n  - retrying click action")));
        Assert.False(ActionRetry.BeforeActing(new TimeoutException("Timeout 1000ms exceeded while waiting for event \"Popup\"")));   // the click happened, the popup did not come
        Assert.False(ActionRetry.BeforeActing(new TimeoutException("  - performing click action\n  - waiting for scheduled navigations to finish")));
        Assert.False(ActionRetry.BeforeActing(new InvalidOperationException("the script's own error")));
        Assert.False(ActionRetry.BeforeActing(new OperationCanceledException()));
    }

    private static Task<StepResult> Run(string script, string settings, string window = "headless") => new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest
    {
        Step = new RequestStep { StepName = "Web1", StepType = StepType.Browser, StepConfig = $$"""{"Channel":"chrome","Window":"{{window}}","Screenshot":"never",{{settings}}}""" },
        Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), TemplateText = script, CancellationToken = CancellationToken.None,
    });

    private const string Late = "await page.SetContentAsync(\"<button id=now>now</button><script>setTimeout(() => document.body.insertAdjacentHTML('beforeend', '<button id=late>late</button>'), 2000)</script>\");\n";

    [Fact]
    public async Task The_pause_between_actions_is_replaced_by_an_actions_own_wait()
    {
        if (!HasChrome) return;
        const string script = "await page.SetContentAsync(\"<button id=a>a</button>\");\n// tst-action: wait=0\nawait page.ClickAsync(\"#a\");\nawait page.ClickAsync(\"#a\");\nawait page.ClickAsync(\"#a\");";
        var withOwn = Stopwatch.StartNew();
        var result = await Run(script, "\"SlowMoMs\":1200");
        withOwn.Stop();
        Assert.True(result.Succeeded, result.ErrorMessage);
        var actions = result.Actions;
        Assert.True(actions[0].Ms >= 1150, $"after action 1 the step's 1200 ms: {actions[0].Ms}");
        Assert.True(actions[1].Ms < 600, $"action 2 has its own wait 0: {actions[1].Ms}");
        Assert.True(actions[2].Ms >= 1150, $"action 3 the step's again: {actions[2].Ms}");
    }

    [Fact]
    public async Task A_late_button_passes_with_retries_and_fails_without()
    {
        if (!HasChrome) return;
        var script = Late + "await page.ClickAsync(\"#late\");";
        var without = await Run(script, "\"TimeoutSeconds\":1");
        Assert.False(without.Succeeded);
        var with = await Run(script, "\"TimeoutSeconds\":1,\"RetryActions\":3,\"RetryActionWaitMs\":400");
        Assert.True(with.Succeeded, with.ErrorMessage);
        Assert.Contains("Action 2 passed on try", with.Outputs["actionRetries"]?.ToString());
        var ownZero = await Run(Late + "// tst-action: retry=0\nawait page.ClickAsync(\"#late\");", "\"TimeoutSeconds\":1,\"RetryActions\":3,\"RetryActionWaitMs\":400");
        Assert.False(ownZero.Succeeded);   // the action's own 0 wins over the step's 3
        var ownThree = await Run(Late + "// tst-action: retry=3\nawait page.ClickAsync(\"#late\");", "\"TimeoutSeconds\":1,\"RetryActionWaitMs\":400");
        Assert.True(ownThree.Succeeded, ownThree.ErrorMessage);   // the action's own 3 with the step's 0
    }

    [Fact]
    public async Task A_visible_run_retries_and_waits_too()
    {
        if (!HasChrome || Environment.GetEnvironmentVariable("DISPLAY") is null) return;
        var result = await Run(Late + "await page.ClickAsync(\"#late\");", "\"TimeoutSeconds\":1,\"StepWaitSeconds\":1,\"RetryActions\":3,\"RetryActionWaitMs\":400,\"SlowMoMs\":300", window: "visible");
        Assert.True(result.Succeeded, result.ErrorMessage + " | " + string.Join(" ; ", result.Outputs.Select(o => o.Key + "=" + o.Value)) + " | " + string.Join(" ; ", result.Actions.Select(a => a.Number + ":" + a.Status + ":" + a.Error)));
        Assert.Contains("passed on try", result.Outputs["actionRetries"]?.ToString());
    }
}

/// <summary>Show actions now: the run's picture switch starts and stops pictures while it runs.</summary>
[Collection("RunGuard")]
public class PictureSwitchTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("switch").FullName;
    public void Dispose() { Environment.SetEnvironmentVariable(ActionPictures.SwitchVariable, null); Environment.SetEnvironmentVariable(ActionPictures.EnvironmentVariable, null); PictureSwitch.Reset(); }

    [Fact]
    public void Pictures_start_when_the_switch_goes_on_and_stop_when_it_goes_off()
    {
        var run = Path.Combine(_dir, "run1");
        var file = Path.Combine(_dir, "run1.switch");
        Environment.SetEnvironmentVariable(ActionPictures.SwitchVariable, file);
        PictureSwitch.Write(file, false, run); PictureSwitch.Reset();
        var pictures = ActionPictures.Open("R1", "Desk1")!;
        Assert.NotNull(pictures);   // a run with a switch can always start pictures
        pictures.StepStarted();
        pictures.Save([1, 2, 3], 1, "", "Click(\"OK\")", "", false);
        Assert.False(Directory.Exists(Path.Combine(run, "R1")));   // off: nothing saved
        PictureSwitch.Write(file, true, run); PictureSwitch.Reset();
        pictures.Save([1, 2, 3], 2, "", "Click(\"OK\")", "", false);
        var index = File.ReadAllText(Path.Combine(run, "R1", "index.ndjson"));
        Assert.Contains("\"kind\":\"row\"", index);
        Assert.Contains("\"kind\":\"step\"", index);   // the step is announced when pictures start in the middle of it
        Assert.Single(Directory.GetFiles(Path.Combine(run, "R1"), "*.png"));
        PictureSwitch.Write(file, false, run); PictureSwitch.Reset();
        pictures.Save([1, 2, 3], 3, "", "Click(\"OK\")", "", false);
        Assert.Single(Directory.GetFiles(Path.Combine(run, "R1"), "*.png"));   // paused again
    }

    [Fact]
    public void Without_a_switch_and_without_a_folder_there_is_no_recording()
    {
        Environment.SetEnvironmentVariable(ActionPictures.SwitchVariable, null);
        Assert.Null(ActionPictures.Open("R1", "Web1"));
        Assert.Equal((true, "C:\\runs\\1"), PictureSwitch.Parse("on|C:\\runs\\1"));
        Assert.Null(PictureSwitch.Parse("garbage"));
    }
}
