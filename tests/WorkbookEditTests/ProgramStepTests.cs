using System.Text.Json;
using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Xunit;
using ExecutionContext = LoadTestingTool.Domain.ExecutionContext;

namespace WorkbookEditTests;

/// <summary>The Program step with real programs (sh, and PowerShell 7 when it is there).</summary>
public class ProgramStepTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("program-").FullName;
    public void Dispose() => Directory.Delete(_root, true);
    private static bool HasPowerShell => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Any(p => File.Exists(Path.Combine(p, OperatingSystem.IsWindows() ? "powershell.exe" : "pwsh")));

    private async Task<StepResult> Run(object config, string template = "", CancellationToken token = default)
        => await new ProgramStepExecutor().ExecuteAsync(new StepExecutionRequest { Step = new RequestStep { StepName = "Job", StepType = StepType.Program, StepConfig = JsonSerializer.Serialize(config) }, Context = new ExecutionContext(), WorkspaceRoot = _root, TemplateText = template, CancellationToken = token });
    private static JsonElement Json(StepResult r) => JsonDocument.Parse(r.ResponseText).RootElement;

    [Fact]
    public async Task A_program_gets_its_arguments_unchanged_and_its_output_and_code_are_read()
    {
        if (OperatingSystem.IsWindows()) return;
        File.WriteAllText(Path.Combine(_root, "show.sh"), "#!/bin/sh\nfor a in \"$@\"; do echo \"[$a]\"; done\necho \"$GREETING å\"\npwd\ncat\necho oops >&2\nexit 3\n");
        File.SetUnixFileMode(Path.Combine(_root, "show.sh"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var bad = await Run(new { File = "show.sh", Arguments = "a \"b c\" \"\"" });
        Assert.False(bad.Succeeded); Assert.Contains("exit code 3 (expected 0)", bad.ErrorMessage); Assert.Contains("oops", bad.ErrorMessage);
        Assert.StartsWith("[a]\n[b c]\n[]\n", Json(bad).GetProperty("output").GetString());
        var good = await Run(new { Kind = "Program", File = "show.sh", Arguments = "it's; rm -rf \"x\" $HOME\n--last", ExitCodes = "0, 3", Input = "typed\n", Environment = new { GREETING = "hej" } });
        Assert.True(good.Succeeded, good.ErrorMessage);
        Assert.Equal($"[it's; rm -rf \"x\" $HOME]\n[--last]\nhej å\n{_root}\ntyped", Json(good).GetProperty("output").GetString());
        Assert.Equal("oops", Json(good).GetProperty("error").GetString()); Assert.Equal(3, Json(good).GetProperty("exitCode").GetInt32());
        Assert.Contains("could not be started", (await Run(new { File = "no-such-program" })).ErrorMessage);
        Assert.Contains("no program to run", (await Run(new { Kind = "Program" })).ErrorMessage);
        Assert.Contains("not a list of exit codes", (await Run(new { File = "show.sh", ExitCodes = "good" })).ErrorMessage);
    }

    [Fact]
    public async Task A_program_that_takes_too_long_is_stopped_with_what_it_started()
    {
        if (OperatingSystem.IsWindows()) return;
        var mark = Path.Combine(_root, "alive.txt");
        var late = await Run(new { Kind = "Command", TimeoutSeconds = 1 }, $"echo working\n(sleep 3; touch '{mark}') &\nsleep 30\n");
        Assert.False(late.Succeeded); Assert.Contains("not ready after 1 s", late.ErrorMessage); Assert.Contains("working", late.ErrorMessage); Assert.True(late.DurationMs < 6000);
        await Task.Delay(3500);
        Assert.False(File.Exists(mark));
        using var stop = new CancellationTokenSource(500);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(new { Kind = "Command" }, "sleep 30", stop.Token));   // Stop is not a failure of the step
        var background = await Run(new { Kind = "Command" }, "sleep 20 &\necho started\n");   // what it leaves running does not hold the step
        Assert.True(background.Succeeded, background.ErrorMessage); Assert.True(background.DurationMs < 8000); Assert.Equal("started", Json(background).GetProperty("output").GetString());
    }

    [Fact]
    public async Task PowerShell_gives_json_exit_codes_and_real_errors()
    {
        if (!HasPowerShell) return;
        var ok = await Run(new { Kind = "PowerShell", Arguments = "-Name 'Åsa Öberg' -Count 2" }, "param([string] $Name, [int] $Count)\n@{ name = $Name; count = $Count + 1 } | ConvertTo-Json\n");
        Assert.True(ok.Succeeded, ok.ErrorMessage);
        Assert.Equal("Åsa Öberg", Json(ok).GetProperty("json").GetProperty("name").GetString()); Assert.Equal(3, Json(ok).GetProperty("json").GetProperty("count").GetInt32());
        var code = await Run(new { Kind = "powershell", ExitCodes = "any" }, "Write-Output 'x'; exit 7");
        Assert.True(code.Succeeded); Assert.Equal(7, Json(code).GetProperty("exitCode").GetInt32());
        var failed = await Run(new { Kind = "PowerShell" }, "Get-Item 'no-such-file-here'\nWrite-Output 'went on'");
        Assert.False(failed.Succeeded); Assert.Contains("exit code 1", failed.ErrorMessage); Assert.Contains("no-such-file-here", failed.ErrorMessage); Assert.DoesNotContain("went on", failed.ResponseText);
        var fine = await Run(new { Kind = "PowerShell" }, OperatingSystem.IsWindows() ? "cmd /c exit 5\n'done'" : "sh -c 'exit 5'\n'done'");   // a program inside that ends with another code does not decide
        Assert.True(fine.Succeeded, fine.ErrorMessage);
    }

    [Fact]
    public async Task The_password_is_used_but_never_shown()
    {
        if (OperatingSystem.IsWindows()) return;
        var run = await Run(new { Kind = "Command", Password = "S3cret-Value-91", Environment = new { PW = "{password}" } }, "test \"$PW\" = '{password}' && echo same\n");
        Assert.True(run.Succeeded, run.ErrorMessage); Assert.Equal("same", Json(run).GetProperty("output").GetString());
        Assert.DoesNotContain("S3cret", run.RequestText + run.LogBody);
        Assert.Contains("has no password", (await Run(new { Kind = "Command" }, "echo {password}")).ErrorMessage);
    }

    [Fact]
    public void A_command_line_is_split_like_a_shell_does() => Assert.Equal(["a", "b c", "", "d\"e", "f"], ProgramStepExecutor.SplitLine("a \"b c\" \"\" d\\\"e  f "));
}
