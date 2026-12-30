using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using LoadTestingTool.Domain;

namespace LoadTestingTool.Execution;

/// <summary>The Program step: runs a program, a PowerShell script or a command line on the computer of the runner, waits for it and gives its exit code and what it wrote.</summary>
public sealed class ProgramStepExecutor : IStepExecutor
{
    public static readonly string[] Kinds = ["Program", "PowerShell", "Command"];
    private const int MaxText = 5_000_000;
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public StepType StepType => StepType.Program;

    /// <summary>The kind in its written form; empty is Program, null when it is none of them.</summary>
    public static string? KindOf(string kind) => kind.Trim().ToLowerInvariant() switch
    {
        "" or "program" or "exe" => "Program", "powershell" or "pwsh" or "ps1" => "PowerShell", "command" or "cmd" or "bat" or "shell" => "Command", _ => null,
    };

    public async Task<StepResult> ExecuteAsync(StepExecutionRequest request)
    {
        var started = Stopwatch.GetTimestamp();
        var result = new StepResult { StepType = StepType, StepName = request.Step.StepName };
        try { await RunAsync(request, result); }
        catch (OperationCanceledException) when (request.Stopped) { throw; }
        catch (Exception ex) { result.ErrorMessage = ex is OperationCanceledException ? "The step's time limit (timeout) was over, so the program was stopped." : ex.Message; }
        result.DurationMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return result;
    }

    private static async Task RunAsync(StepExecutionRequest request, StepResult result)
    {
        var options = StepConfig.Read<ProgramStepOptions>(request.Step);
        var password = request.Context.Resolve(options.Password ?? string.Empty);
        if (SecretProtector.IsProtected(password)) password = new SecretProtector().Unprotect(password);
        Secrets.Register(password, "password of a Program step");
        string R(string? text) => InsertPassword(request.Context.Resolve(text ?? string.Empty));
        string InsertPassword(string text) => text.Contains(SqlConnectionStrings.PasswordMarker, StringComparison.Ordinal)
            ? password.Length > 0 ? text.Replace(SqlConnectionStrings.PasswordMarker, password, StringComparison.Ordinal) : throw new InvalidDataException("The step uses {password} but has no password. Press Set password… in the step settings.")
            : text;

        var kind = KindOf(R(options.Kind)) ?? throw new InvalidDataException($"Unknown Kind '{options.Kind}'. Use {string.Join(", ", Kinds)}.");
        var folder = R(options.WorkingFolder).Trim();
        folder = folder.Length == 0 ? Path.GetFullPath(request.WorkspaceRoot) : Path.GetFullPath(Path.Combine(request.WorkspaceRoot, folder));
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException($"The working folder '{folder}' does not exist.");
        var expected = ExitCodes(R(options.ExitCodes));
        var start = new ProcessStartInfo { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var (name, value) in options.Environment) if (name.Trim().Length > 0) start.Environment[name.Trim()] = R(value?.ToString());
        var arguments = R(options.Arguments).Trim('\r', '\n');
        var script = string.IsNullOrWhiteSpace(request.TemplateText) ? R(options.Script) : InsertPassword(request.TemplateText);
        string? temporary = null;
        try
        {
            var encoding = ConsoleEncoding();
            switch (kind)
            {
                case "Program":
                    var file = R(options.File).Trim().Trim('"');
                    if (file.Length == 0) throw new InvalidDataException("The step has no program to run: give File, for example C:\\Tools\\import.exe.");
                    var beside = Path.Combine(request.WorkspaceRoot, file);   // Tools/import.exe in the suite folder; a bare name such as git is looked for in the PATH
                    start.FileName = !Path.IsPathRooted(file) && File.Exists(beside) ? Path.GetFullPath(beside) : file;
                    if (Path.GetExtension(start.FileName).ToLowerInvariant() is ".ps1") throw new InvalidDataException("A .ps1 file is run with Kind = PowerShell: make it the step's Template, or call it in the script: & 'C:\\Tools\\job.ps1'.");
                    AddArguments(start, arguments);
                    break;
                case "PowerShell":
                    if (string.IsNullOrWhiteSpace(script)) throw new InvalidDataException("The step has no script: write it as the Template (a .ps1 file).");
                    temporary = Path.Combine(Path.GetTempPath(), $"ote-{Guid.NewGuid():N}.ps1");
                    await File.WriteAllTextAsync(temporary, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), request.CancellationToken);   // Windows PowerShell reads å, ä, ö only with this mark
                    start.FileName = PowerShellProgram(R(options.PowerShell));
                    foreach (var part in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass" }) start.ArgumentList.Add(part);
                    start.ArgumentList.Add("-Command");
                    // a command that fails ends the script (PowerShell itself would go on and end with 0); "exit 3" in the script gives 3
                    start.ArgumentList.Add($"$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); $OutputEncoding=[Console]::OutputEncoding; "
                        + $"& '{temporary.Replace("'", "''")}' {arguments.ReplaceLineEndings(" ")}; if ($?) {{ exit 0 }} elseif ($LASTEXITCODE) {{ exit $LASTEXITCODE }} else {{ exit 1 }}");
                    encoding = new UTF8Encoding(false);
                    break;
                default:
                    if (string.IsNullOrWhiteSpace(script)) throw new InvalidDataException("The step has no command: write it as the Template.");
                    temporary = Path.Combine(Path.GetTempPath(), $"ote-{Guid.NewGuid():N}{(OperatingSystem.IsWindows() ? ".cmd" : ".sh")}");
                    await File.WriteAllTextAsync(temporary, OperatingSystem.IsWindows() ? "@echo off\r\n" + script.ReplaceLineEndings("\r\n") : script.ReplaceLineEndings("\n"), encoding, request.CancellationToken);
                    start.FileName = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh";
                    if (OperatingSystem.IsWindows()) start.Arguments = $"/d /s /c \"\"{temporary}\" {arguments.ReplaceLineEndings(" ")}\"";
                    else { start.ArgumentList.Add(temporary); foreach (var part in SplitLine(arguments)) start.ArgumentList.Add(part); }
                    break;
            }
            start.StandardOutputEncoding = start.StandardErrorEncoding = encoding;
            start.StandardInputEncoding = encoding;
            result.LogMethod = kind.ToUpperInvariant();
            result.RequestText = kind == "Program" ? Secrets.Mask($"{start.FileName} {arguments}".Trim()) : Secrets.Mask(script);
            result.LogBody = result.RequestText;
            result.LogDetails["folder"] = folder;
            if (kind != "Program" && arguments.Length > 0) result.LogDetails["arguments"] = Secrets.Mask(arguments);

            using var process = new Process { StartInfo = start };
            try { process.Start(); }
            catch (System.ComponentModel.Win32Exception ex)
            {
                throw new InvalidDataException(kind == "PowerShell" ? $"PowerShell ({start.FileName}) could not be started: {ex.Message}" : $"The program '{start.FileName}' could not be started: {ex.Message}");
            }
            var output = ReadAsync(process.StandardOutput); var error = ReadAsync(process.StandardError);
            try
            {
                if (R(options.Input) is { Length: > 0 } input) await process.StandardInput.WriteAsync(input.AsMemory(), request.CancellationToken);
                process.StandardInput.Close();
            }
            catch (IOException) { /* it ended, or does not read what is typed */ }
            var seconds = Math.Max(1, options.TimeoutSeconds);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(request.CancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(seconds));
            var late = false;
            try { await process.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
                if (request.CancellationToken.IsCancellationRequested) throw;
                late = true;
            }
            // something it started may keep the output open after it ended: what came until now is enough
            await Task.WhenAny(Task.WhenAll(output.Done, error.Done), Task.Delay(late ? 1000 : 3000, CancellationToken.None));
            var said = output.Text(); var complained = error.Text();
            var answer = new JsonObject { ["exitCode"] = late ? null : process.ExitCode, ["output"] = said, ["error"] = complained };
            if (Parsed(said) is { } json) answer["json"] = json;
            result.ResponseText = answer.ToJsonString(Readable);
            result.Outputs["exitCode"] = late ? null : process.ExitCode;
            var last = Tail(complained.Length > 0 ? complained : said);
            if (late) throw new TimeoutException($"The {Word(kind)} was not ready after {seconds} s and was stopped." + (last.Length > 0 ? $" The last it wrote: {last}" : string.Empty));
            if (expected is not null && !expected.Contains(process.ExitCode))
                throw new InvalidDataException($"The {Word(kind)} ended with exit code {process.ExitCode} (expected {string.Join(" or ", expected)})." + (last.Length > 0 ? $" It wrote: {last}" : string.Empty));
            result.Succeeded = true;
        }
        finally { if (temporary is not null) try { File.Delete(temporary); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    private static string Word(string kind) => kind switch { "PowerShell" => "script", "Command" => "command", _ => "program" };

    /// <summary>One line is written as on a command line ("two words" in quotes); on several lines every line is one argument as it is, which is the safe way for values from the data.</summary>
    private static void AddArguments(ProcessStartInfo start, string arguments)
    {
        if (arguments.Contains('\n')) foreach (var line in arguments.Split('\n')) start.ArgumentList.Add(line.TrimEnd('\r'));
        else if (OperatingSystem.IsWindows()) start.Arguments = arguments;
        else foreach (var part in SplitLine(arguments)) start.ArgumentList.Add(part);
    }

    /// <summary>The words of a command line; "two words" is one.</summary>
    internal static List<string> SplitLine(string line)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        bool inside = false, any = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '\\' && i + 1 < line.Length && line[i + 1] == '"') { word.Append('"'); i++; any = true; }
            else if (line[i] == '"') { inside = !inside; any = true; }
            else if (char.IsWhiteSpace(line[i]) && !inside) { if (any) words.Add(word.ToString()); word.Clear(); any = false; }
            else { word.Append(line[i]); any = true; }
        }
        if (any) words.Add(word.ToString());
        return words;
    }

    /// <summary>The exit codes that count as good: empty is 0, "any" is null (every one), or a list such as 0,1,3.</summary>
    internal static HashSet<int>? ExitCodes(string text)
    {
        if (text.Trim().Length == 0) return [0];
        if (text.Trim().ToLowerInvariant() is "any" or "*") return null;
        var codes = new HashSet<int>();
        foreach (var part in text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            codes.Add(int.TryParse(part, out var code) ? code : throw new InvalidDataException($"'{text}' is not a list of exit codes. Write for example 0,1 or any."));
        return codes;
    }

    private static string PowerShellProgram(string choice) => choice.Trim().ToLowerInvariant() switch
    {
        "7" or "pwsh" => "pwsh", "windows" or "5" or "5.1" => "powershell.exe",
        "" or "auto" => OperatingSystem.IsWindows() ? "powershell.exe" : "pwsh",
        _ => throw new InvalidDataException($"Unknown PowerShell '{choice}'. Use windows (5.1) or 7."),
    };

    /// <summary>What console programs write in: the code page of the Windows console (850 in Sweden), UTF-8 elsewhere.</summary>
    private static Encoding ConsoleEncoding()
    {
        if (!OperatingSystem.IsWindows()) return new UTF8Encoding(false);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try { return Encoding.GetEncoding(System.Globalization.CultureInfo.InstalledUICulture.TextInfo.OEMCodePage is > 0 and var page ? page : 850); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return new UTF8Encoding(false); }
    }

    private sealed record Reader(Task Done, Func<string> Text);

    /// <summary>Reads until the end; what is more than the limit is read (so the program can go on) but not kept.</summary>
    private static Reader ReadAsync(StreamReader stream)
    {
        var text = new StringBuilder();
        var cut = false;
        var done = Task.Run(async () =>
        {
            var buffer = new char[8192];
            int count;
            try
            {
                while ((count = await stream.ReadAsync(buffer)) > 0)
                    lock (text) { var room = Math.Min(count, MaxText - text.Length); text.Append(buffer, 0, room); cut |= room < count; }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        });
        return new Reader(done, () => { lock (text) return text.ToString().TrimEnd('\r', '\n') + (cut ? "\n… (cut: more than 5 million characters)" : string.Empty); });
    }

    private static JsonNode? Parsed(string text)
    {
        var trimmed = text.TrimStart('\ufeff', ' ', '\r', '\n', '\t');
        if (!trimmed.StartsWith('{') && !trimmed.StartsWith('[')) return null;
        try { return JsonNode.Parse(trimmed); } catch (JsonException) { return null; }
    }

    private static string Tail(string text) { text = text.Trim(); return text.Length > 500 ? "…" + text[^500..] : text; }
}
