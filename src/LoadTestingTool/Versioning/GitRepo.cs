using System.Diagnostics;
using System.Text;

namespace LoadTestingTool.Versioning;

public sealed record GitResult(int ExitCode, string Output, string Error)
{
    public bool Ok => ExitCode == 0;
    /// <summary>The error in words a person can act on (see <see cref="GitHints"/>).</summary>
    public string Explained => GitHints.Explain(string.IsNullOrWhiteSpace(Error) ? Output : Error);
}

/// <summary>One changed file: git's two-letter code ("M", "A", "D", "R", "??", "U") and the path relative to the folder.</summary>
public sealed record GitChange(string Code, string Path);

public sealed record GitStatus(bool IsRepo, string Branch, string Upstream, int Ahead, int Behind, string RemoteUrl, IReadOnlyList<GitChange> Changes, string Root)
{
    public static GitStatus None { get; } = new(false, string.Empty, string.Empty, 0, 0, string.Empty, [], string.Empty);
    public string Summary => !IsRepo ? "Not connected to git." :
        $"{(Branch.Length > 0 ? Branch : "(no branch)")}{(RemoteUrl.Length > 0 ? " · " + RemoteUrl : " · no remote yet")} · {(Changes.Count == 0 ? "no changes" : Changes.Count + " changed")}" +
        (Upstream.Length > 0 ? $" · {Ahead} to push, {Behind} to pull" : string.Empty);
}

/// <summary>
/// An instance folder as a git repository, through the <c>git</c> program installed on this PC. It uses the sign-in the person already has
/// (Git Credential Manager, Windows sign-in, an SSH key), so the same code serves Azure DevOps, GitHub and any other server. It never waits for a password in a console.
/// </summary>
public sealed class GitRepo(string folder)
{
    public string Folder { get; } = Path.GetFullPath(folder);
    public int TimeoutSeconds { get; set; } = 120;

    /// <summary>True when the git program can be started.</summary>
    public static async Task<bool> AvailableAsync()
    {
        try { return (await new GitRepo(Path.GetTempPath()).RunAsync("--version")).Ok; } catch (Exception) { return false; }
    }

    public async Task<GitResult> RunAsync(params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = Directory.Exists(Folder) ? Folder : Path.GetTempPath(), RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        start.ArgumentList.Add("-c"); start.ArgumentList.Add("core.quotepath=false");
        foreach (var a in args) start.ArgumentList.Add(a);
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";    // a missing password is an error here, not a console that waits for ever
        start.Environment["GCM_INTERACTIVE"] = "Auto";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("git could not be started.");
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(TimeoutSeconds));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { try { process.Kill(true); } catch (Exception) { } return new GitResult(-1, string.Empty, $"git did not finish in {TimeoutSeconds} seconds (is the server asking for a sign-in?)."); }
        return new GitResult(process.ExitCode, (await output).TrimEnd(), (await error).TrimEnd());
    }

    public async Task<GitStatus> StatusAsync()
    {
        var inside = await RunAsync("rev-parse", "--show-toplevel");
        if (!inside.Ok) return GitStatus.None;
        var raw = await RunAsync("status", "--porcelain=v2", "--branch", "--untracked-files=all");
        string branch = string.Empty, upstream = string.Empty; int ahead = 0, behind = 0; var changes = new List<GitChange>();
        foreach (var line in raw.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("# branch.head ", StringComparison.Ordinal)) { branch = line[14..].Trim(); if (branch == "(detached)") branch = string.Empty; }
            else if (line.StartsWith("# branch.upstream ", StringComparison.Ordinal)) upstream = line[18..].Trim();
            else if (line.StartsWith("# branch.ab ", StringComparison.Ordinal))
            {
                var parts = line[12..].Split(' ');
                if (parts.Length == 2) { int.TryParse(parts[0].TrimStart('+'), out ahead); int.TryParse(parts[1].TrimStart('-'), out behind); }
            }
            else if (line.StartsWith("? ", StringComparison.Ordinal)) changes.Add(new GitChange("??", line[2..]));
            else if (line.StartsWith("1 ", StringComparison.Ordinal)) { var p = line.Split(' ', 9); if (p.Length == 9) changes.Add(new GitChange(Code(p[1]), p[8])); }
            else if (line.StartsWith("2 ", StringComparison.Ordinal)) { var p = line.Split(' ', 10); if (p.Length == 10) changes.Add(new GitChange("R", p[9].Split('\t')[0])); }
            else if (line.StartsWith("u ", StringComparison.Ordinal)) { var p = line.Split(' ', 11); if (p.Length == 11) changes.Add(new GitChange("U", p[10])); }
        }
        var remote = await RunAsync("remote", "get-url", "origin");
        return new GitStatus(true, branch, upstream, ahead, behind, remote.Ok ? remote.Output : string.Empty, changes, inside.Output.Trim());
    }

    private static string Code(string xy) => xy.Contains('D') ? "D" : xy.Contains('A') ? "A" : "M";

    /// <summary>
    /// Connects the folder to a repository: git init when it is none, the remote "origin" set to <paramref name="url"/>. When the server already has the branch and this folder has no commit yet,
    /// the folder takes the server's history without touching its files (they show as changes, or as unchanged where they are the same).
    /// </summary>
    public async Task<(bool Ok, string Message)> ConnectAsync(string url, string branch)
    {
        url = url.Trim(); branch = string.IsNullOrWhiteSpace(branch) ? "main" : branch.Trim();
        if (url.Length == 0) return (false, "Type the address of the repository (https://dev.azure.com/... or https://github.com/...).");
        Directory.CreateDirectory(Folder);
        if (!(await RunAsync("rev-parse", "--show-toplevel")).Ok)
        {
            var init = await RunAsync("init", "-b", branch);
            if (!init.Ok) { init = await RunAsync("init"); if (init.Ok) await RunAsync("symbolic-ref", "HEAD", "refs/heads/" + branch); }
            if (!init.Ok) return (false, init.Explained);
        }
        var has = (await RunAsync("remote", "get-url", "origin")).Ok;
        var set = await RunAsync("remote", has ? "set-url" : "add", "origin", url);
        if (!set.Ok) return (false, set.Explained);
        var fetch = await RunAsync("fetch", "origin");
        if (!fetch.Ok) return (true, "Connected, but the server could not be reached yet: " + fetch.Explained);
        var remoteBranch = await RunAsync("rev-parse", "--verify", "--quiet", $"refs/remotes/origin/{branch}");
        var local = await RunAsync("rev-parse", "--verify", "--quiet", "HEAD");
        if (remoteBranch.Ok && !local.Ok)
        {
            var head = await RunAsync("symbolic-ref", "HEAD", "refs/heads/" + branch);
            var reset = await RunAsync("reset", "--mixed", $"origin/{branch}");
            if (!head.Ok || !reset.Ok) return (false, (head.Ok ? reset : head).Explained);
            await RunAsync("branch", "--set-upstream-to", $"origin/{branch}", branch);
            return (true, $"Connected. The history of {branch} is taken; your files were not changed. Look at the changes before you commit.");
        }
        return (true, remoteBranch.Ok ? "Connected." : $"Connected. The server has no branch {branch} yet: the first Push creates it.");
    }

    public async Task<GitResult> PullAsync() => await RunAsync("pull", "--ff-only");

    /// <summary>Stages everything that is not ignored and commits it. Returns the message to show.</summary>
    public async Task<(bool Ok, string Message)> CommitAsync(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return (false, "Type a commit message first.");
        var add = await RunAsync("add", "-A");
        if (!add.Ok) return (false, add.Explained);
        var staged = await RunAsync("diff", "--cached", "--name-only");
        if (staged.Ok && staged.Output.Length == 0) return (false, "Nothing to commit: no file changed (or every changed file is ignored).");
        var commit = await RunAsync("commit", "-m", message.Trim());
        return commit.Ok ? (true, $"Committed {staged.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length} file(s).") : (false, commit.Explained);
    }

    public async Task<GitResult> PushAsync() => await RunAsync("push", "-u", "origin", "HEAD");

    public async Task<IReadOnlyList<string>> LogAsync(int count = 15)
    {
        var log = await RunAsync("log", "-n", count.ToString(), "--pretty=format:%h  %ad  %an  %s", "--date=short");
        return log.Ok ? log.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries) : [];
    }

    /// <summary>Files git already tracks that the patterns now ignore (a pattern does not remove a file that is already tracked).</summary>
    public async Task<List<string>> TrackedIgnoredAsync(GitIgnoreRules rules)
    {
        var tracked = await RunAsync("ls-files");
        return tracked.Ok ? tracked.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(f => rules.IsIgnored(f)).ToList() : [];
    }

    /// <summary>Stops tracking files (they stay on the disk); the next commit removes them from the repository.</summary>
    public async Task<GitResult> UntrackAsync(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        if (list.Count == 0) return new GitResult(0, string.Empty, string.Empty);
        var args = new List<string> { "rm", "--cached", "-q", "--" }; args.AddRange(list);
        return await RunAsync(args.ToArray());
    }
}

/// <summary>Git's error texts in words a person can act on.</summary>
public static class GitHints
{
    public static string Explain(string error)
    {
        var text = error?.Trim() ?? string.Empty;
        if (text.Length == 0) return "git gave no answer.";
        string? hint = null;
        if (Has(text, "could not read Username") || Has(text, "Authentication failed") || Has(text, "terminal prompts disabled") || Has(text, "HTTP 401") || Has(text, "returned error: 401") || Has(text, "403"))
            hint = "Not signed in to the server. Sign in once outside this program (run `git fetch` in a console in the instance folder, or sign in to Git Credential Manager), or use a personal access token as the password. Then try again.";
        else if (Has(text, "Permission denied (publickey)")) hint = "The server did not accept your SSH key. Check the key is added to your account, or use the https address.";
        else if (Has(text, "Could not resolve host") || Has(text, "unable to access") && Has(text, "connect")) hint = "The server cannot be reached. Check the address, the network and any VPN.";
        else if (Has(text, "not a git repository")) hint = "This folder is not connected to git yet. Use Connect first.";
        else if (Has(text, "Please tell me who you are") || Has(text, "unable to auto-detect email")) hint = "git does not know your name. Run once: git config --global user.name \"Your Name\" and git config --global user.email you@example.com.";
        else if (Has(text, "Not possible to fast-forward") || Has(text, "non-fast-forward") || Has(text, "fetch first") || Has(text, "divergent"))
            hint = "Someone else changed the same branch. Pull first. If both of you changed the same workbook, git cannot merge it (an .xlsx is a binary file): keep one version, then copy the other changes in by hand.";
        else if (Has(text, "CONFLICT") || Has(text, "unmerged")) hint = "A file was changed on both sides. Choose which version to keep (git checkout --ours/--theirs <file>), then commit.";
        else if (Has(text, "index.lock")) hint = "Another git program is working in this folder (or one was stopped half way). Close it, or delete .git/index.lock if no git program runs.";
        else if (Has(text, "repository not found") || Has(text, "does not appear to be a git repository") || Has(text, "not found")) hint = "The repository was not found at this address. Check the address and that your account may read it.";
        return hint is null ? text : hint + "\n(" + First(text) + ")";
    }

    private static bool Has(string text, string part) => text.Contains(part, StringComparison.OrdinalIgnoreCase);
    private static string First(string text) => text.Split('\n')[0].Trim();
}
