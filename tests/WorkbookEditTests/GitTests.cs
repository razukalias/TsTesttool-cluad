using LoadTestingTool.Versioning;
using Xunit;

namespace WorkbookEditTests;

public class GitIgnoreRulesTests
{
    private static bool Ignored(string[] patterns, string path, bool dir = false) => new GitIgnoreRules(patterns).IsIgnored(path, dir);

    [Theory]
    [InlineData("*.log", "run.log", true)]
    [InlineData("*.log", "Logs/deep/run.log", true)]
    [InlineData("*.log", "run.txt", false)]
    [InlineData("Results/", "Results/a.json", true)]
    [InlineData("Results/", "Sub/Results/a.json", true)]
    [InlineData("/Results/", "Sub/Results/a.json", false)]
    [InlineData("Files/*.tmp", "Files/x.tmp", true)]
    [InlineData("Files/*.tmp", "Files/sub/x.tmp", false)]
    [InlineData("Files/*.tmp", "Other/Files/x.tmp", false)]
    [InlineData("**/Screenshots/", "a/b/Screenshots/1.png", true)]
    [InlineData("**/Screenshots/", "Screenshots/1.png", true)]
    [InlineData("Files/**", "Files/a/b.txt", true)]
    [InlineData("Files/**/*.csv", "Files/a/b/c.csv", true)]
    [InlineData("Files/**/*.csv", "Files/c.csv", true)]
    [InlineData("data?.csv", "data1.csv", true)]
    [InlineData("data?.csv", "data12.csv", false)]
    [InlineData("[ab].txt", "a.txt", true)]
    [InlineData("[!ab].txt", "a.txt", false)]
    [InlineData("~$*", "~$book.xlsx", true)]
    [InlineData("RESULTS/", "results/a.json", true)]
    public void Patterns_follow_the_gitignore_rules(string pattern, string path, bool expected) => Assert.Equal(expected, Ignored([pattern], path));

    [Fact]
    public void A_folder_pattern_does_not_ignore_a_file_with_that_name()
    {
        Assert.False(Ignored(["build/"], "build"));
        Assert.True(Ignored(["build/"], "build", dir: true));
    }

    [Fact]
    public void The_last_pattern_that_fits_decides_and_an_exception_takes_a_file_back()
    {
        string[] patterns = ["*.tmp", "!keep.tmp"];
        Assert.True(Ignored(patterns, "a.tmp")); Assert.False(Ignored(patterns, "keep.tmp")); Assert.False(Ignored(patterns, "Files/keep.tmp"));
        Assert.True(Ignored(["*.tmp", "!keep.tmp", "keep.tmp"], "keep.tmp"));   // the last pattern wins
    }

    [Fact]
    public void A_file_inside_an_ignored_folder_cannot_be_taken_back_and_comments_and_blanks_are_skipped()
    {
        string[] patterns = ["# comment", "", "Results/", "!Results/keep.json"];
        Assert.True(Ignored(patterns, "Results/keep.json"));
        Assert.Equal(2, new GitIgnoreRules(patterns).Count);
        Assert.True(Ignored(["Results/"], "Results\\a.json"));
    }
}

public class ProductNamesTests
{
    [Theory]
    [InlineData("../Runner/LoadTestingTool.exe", "../Runner/OmniTestEngine.Runner.exe")]
    [InlineData(@"C:\Tool\UI\LoadTestingTool.UI.exe", @"C:\Tool\UI\OmniTestEngine.exe")]
    [InlineData("LoadTestingTool.dll", "OmniTestEngine.Runner.dll")]
    [InlineData(@"C:\LoadTestingTool\calc.exe", @"C:\LoadTestingTool\calc.exe")]
    [InlineData("notepad", "notepad")]
    public void A_program_under_its_earlier_name_is_found_under_the_new_one(string saved, string expected) => Assert.Equal(expected, LoadTestingTool.ProductNames.Current(saved));

    [Fact]
    public void An_old_file_that_is_still_there_is_used()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try { var old = Path.Combine(folder, "LoadTestingTool.exe"); File.WriteAllText(old, ""); Assert.Equal(old, LoadTestingTool.ProductNames.Current(old)); }
        finally { Directory.Delete(folder, true); }
    }
}

public class GitIgnoreFileTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "gitignore-" + Guid.NewGuid().ToString("N"));
    public GitIgnoreFileTests() => Directory.CreateDirectory(_folder);

    [Fact]
    public void The_block_of_an_earlier_version_is_read_and_replaced_not_doubled()
    {
        File.WriteAllText(GitIgnoreFile.PathIn(_folder), "mine.txt\n# >>> TsTestTool ignore patterns (edit them in the Git tab) >>>\nLogs/\n# <<< TsTestTool ignore patterns <<<\nafter.txt\n");
        Assert.Equal(["Logs/"], GitIgnoreFile.ReadPatterns(_folder));
        GitIgnoreFile.WritePatterns(_folder, ["Results/"]);
        Assert.Equal($"mine.txt\n{GitIgnoreFile.Begin}\nResults/\n{GitIgnoreFile.End}\nafter.txt\n", File.ReadAllText(GitIgnoreFile.PathIn(_folder)));
    }
    public void Dispose() { try { Directory.Delete(_folder, true); } catch (IOException) { } }

    [Fact]
    public void The_managed_block_is_written_replaced_and_read_and_the_lines_of_the_person_stay()
    {
        Assert.Null(GitIgnoreFile.ReadPatterns(_folder)); Assert.Null(GitIgnoreFile.RulesFor(_folder));
        File.WriteAllText(GitIgnoreFile.PathIn(_folder), "my-own.txt\nsecret/\n");
        GitIgnoreFile.WritePatterns(_folder, ["Results/", " *.log ", ""]);
        Assert.Equal(["Results/", "*.log"], GitIgnoreFile.ReadPatterns(_folder));
        GitIgnoreFile.WritePatterns(_folder, ["Traces/"]);
        var text = File.ReadAllText(GitIgnoreFile.PathIn(_folder));
        Assert.Equal(["Traces/"], GitIgnoreFile.ReadPatterns(_folder));
        Assert.Contains("my-own.txt", text); Assert.Contains("secret/", text); Assert.DoesNotContain("Results/", text);
        Assert.Single(text.Split('\n'), l => l.Trim() == GitIgnoreFile.Begin);
        var rules = GitIgnoreFile.RulesFor(_folder)!;   // the person's own lines count too
        Assert.True(rules.IsIgnored("secret/a.txt")); Assert.True(rules.IsIgnored("Traces/t.zip")); Assert.False(rules.IsIgnored("Results/a.json"));
    }

    [Fact]
    public void Preview_lists_what_is_ignored_and_what_is_kept()
    {
        foreach (var f in new[] { "workbook.xlsx", "Templates/a.json", "Results/r.json", "Logs/x.log", "Files/in.csv", "Files/in.tmp", ".git/config" })
        { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_folder, f))!); File.WriteAllText(Path.Combine(_folder, f), "x"); }
        var (ignored, kept) = GitIgnoreFile.Preview(_folder, GitIgnoreFile.Defaults);
        Assert.Equal(["Files/in.tmp", "Logs/x.log", "Results/r.json"], ignored);
        Assert.Equal(["Files/in.csv", "Templates/a.json", "workbook.xlsx"], kept);
    }
}

public class GitRepoTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gitrepo-" + Guid.NewGuid().ToString("N"));
    public GitRepoTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(_root, true); } catch (IOException) { } }

    private static async Task<GitRepo> Person(string folder, string name)
    {
        Directory.CreateDirectory(folder);
        var repo = new GitRepo(folder);
        Environment.SetEnvironmentVariable("GIT_AUTHOR_NAME", name); Environment.SetEnvironmentVariable("GIT_AUTHOR_EMAIL", name + "@example.com");
        Environment.SetEnvironmentVariable("GIT_COMMITTER_NAME", name); Environment.SetEnvironmentVariable("GIT_COMMITTER_EMAIL", name + "@example.com");
        await Task.CompletedTask; return repo;
    }

    private async Task<string> Server()
    {
        var bare = Path.Combine(_root, "server.git"); Directory.CreateDirectory(bare);
        Assert.True((await new GitRepo(bare).RunAsync("init", "--bare", "-b", "main")).Ok);
        return bare;
    }

    [Fact]
    public async Task Git_is_found_and_a_folder_that_is_no_repository_says_so()
    {
        Assert.True(await GitRepo.AvailableAsync());
        var status = await new GitRepo(_root).StatusAsync();
        Assert.False(status.IsRepo); Assert.Equal("Not connected to git.", status.Summary);
    }

    [Fact]
    public async Task Connect_commit_push_then_another_person_clones_edits_and_the_first_pulls()
    {
        var server = await Server();
        var anna = await Person(Path.Combine(_root, "anna"), "anna");
        File.WriteAllText(Path.Combine(anna.Folder, "Template.json"), "{}");
        Directory.CreateDirectory(Path.Combine(anna.Folder, "Results")); File.WriteAllText(Path.Combine(anna.Folder, "Results", "r.json"), "result");
        File.WriteAllText(Path.Combine(anna.Folder, "debug.log"), "log");
        GitIgnoreFile.WritePatterns(anna.Folder, ["Results/", "*.log"]);
        var (connected, message) = await anna.ConnectAsync(server, "main");
        Assert.True(connected, message);
        var before = await anna.StatusAsync();
        Assert.True(before.IsRepo); Assert.Equal("main", before.Branch);
        Assert.Contains(before.Changes, c => c.Path == "Template.json"); Assert.DoesNotContain(before.Changes, c => c.Path.StartsWith("Results", StringComparison.Ordinal) || c.Path.EndsWith(".log", StringComparison.Ordinal));
        Assert.False((await anna.CommitAsync("  ")).Ok);
        var commit = await anna.CommitAsync("First version");
        Assert.True(commit.Ok, commit.Message);
        Assert.True((await anna.PushAsync()).Ok);
        var tracked = (await anna.RunAsync("ls-files")).Output;
        Assert.Contains("Template.json", tracked); Assert.Contains(".gitignore", tracked); Assert.DoesNotContain("r.json", tracked); Assert.DoesNotContain("debug.log", tracked);
        Assert.Equal("Nothing to commit: no file changed (or every changed file is ignored).", (await anna.CommitAsync("again")).Message);
        var pushed = await anna.StatusAsync();
        Assert.Equal((0, 0), (pushed.Ahead, pushed.Behind)); Assert.Empty(pushed.Changes);

        var bo = await Person(Path.Combine(_root, "bo"), "bo");   // a second person on an existing folder with the same file
        File.WriteAllText(Path.Combine(bo.Folder, "Template.json"), "{}");
        var (joined, joinMessage) = await bo.ConnectAsync(server, "main");
        Assert.True(joined, joinMessage); Assert.Contains("history of main is taken", joinMessage);
        Assert.Empty((await bo.StatusAsync()).Changes.Where(c => c.Path == "Template.json"));
        File.WriteAllText(Path.Combine(bo.Folder, "Template.json"), "{\"changed\":true}");
        Assert.True((await bo.CommitAsync("Bo changed it")).Ok); Assert.True((await bo.PushAsync()).Ok);

        var behind = await anna.RunAsync("fetch"); Assert.True(behind.Ok);
        Assert.Equal(1, (await anna.StatusAsync()).Behind);
        Assert.True((await anna.PullAsync()).Ok);
        Assert.Equal("{\"changed\":true}", File.ReadAllText(Path.Combine(anna.Folder, "Template.json")));
        var log = await anna.LogAsync();
        Assert.Contains(log, l => l.EndsWith("Bo changed it", StringComparison.Ordinal)); Assert.Contains(log, l => l.EndsWith("First version", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_pattern_added_later_does_not_untrack_a_file_until_it_is_told_to()
    {
        var server = await Server();
        var anna = await Person(Path.Combine(_root, "anna2"), "anna");
        File.WriteAllText(Path.Combine(anna.Folder, "keep.json"), "1"); File.WriteAllText(Path.Combine(anna.Folder, "old.log"), "2");
        Assert.True((await anna.ConnectAsync(server, "main")).Ok);
        Assert.True((await anna.CommitAsync("start")).Ok);
        GitIgnoreFile.WritePatterns(anna.Folder, ["*.log"]);
        var rules = new GitIgnoreRules(["*.log"]);
        Assert.Equal(["old.log"], await anna.TrackedIgnoredAsync(rules));
        Assert.True((await anna.UntrackAsync(["old.log"])).Ok);
        Assert.True(File.Exists(Path.Combine(anna.Folder, "old.log")));
        Assert.True((await anna.CommitAsync("stop tracking logs")).Ok);
        Assert.Empty(await anna.TrackedIgnoredAsync(rules));
        Assert.DoesNotContain("old.log", (await anna.RunAsync("ls-files")).Output);
    }

    [Fact]
    public async Task A_wrong_address_and_a_push_that_was_refused_are_explained()
    {
        var anna = await Person(Path.Combine(_root, "anna3"), "anna");
        File.WriteAllText(Path.Combine(anna.Folder, "a.txt"), "1");
        var (ok, message) = await anna.ConnectAsync(Path.Combine(_root, "nowhere.git"), "main");
        Assert.True(ok); Assert.Contains("could not be reached", message);
        Assert.False((await anna.ConnectAsync("  ", "main")).Ok);
        Assert.True((await anna.CommitAsync("x")).Ok);
        Assert.False((await anna.PushAsync()).Ok);
        Assert.Contains("repository was not found", (await anna.PushAsync()).Explained);
        Assert.Contains("Not signed in", GitHints.Explain("fatal: could not read Username for 'https://dev.azure.com': terminal prompts disabled"));
        Assert.Contains("Pull first", GitHints.Explain("! [rejected] main -> main (fetch first)"));
        Assert.Contains("git does not know your name", GitHints.Explain("*** Please tell me who you are."));
        Assert.Equal("something odd", GitHints.Explain("something odd"));
    }
}

/// <summary>The ignore patterns of the Git tab also say what is not sent to the agents.</summary>
public class GitAgentCopyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gitcopy-" + Guid.NewGuid().ToString("N"));
    public GitAgentCopyTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private (string Run, string Log) Copy(string[]? patterns)
    {
        var instance = Path.Combine(_root, "Inst");
        foreach (var f in new[] { "workbook.xlsx", "Templates/a.json", "Files/in.csv", "Files/big.dat", "Screens/x.png", "notes.tmp" })
        { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(instance, f))!); File.WriteAllText(Path.Combine(instance, f), "x"); }
        if (patterns is not null) GitIgnoreFile.WritePatterns(instance, patterns);
        var run = Path.Combine(_root, "run" + Guid.NewGuid().ToString("N")[..4]);
        var log = new StringWriter();
        using var events = new LoadTestingTool.Reporting.LiveEventWriter(Path.Combine(_root, "events"), "i", "r");
        new LoadTestingTool.Execution.Agents.AgentCoordinator(new LoadTestingTool.Domain.AppConfig { InstanceFolder = instance, InstanceId = "Inst", TemplatesFolder = Path.Combine(instance, "Templates") }, "r", _root, events, log)
        { WorkbookPath = Path.Combine(instance, "workbook.xlsx") }.CopyWorkspace(run);
        return (Path.Combine(run, "Instances", "Inst"), log.ToString());
    }

    [Fact]
    public void Without_a_git_ignore_everything_is_sent_as_before()
    {
        var (copy, log) = Copy(null);
        Assert.True(File.Exists(Path.Combine(copy, "Files", "big.dat"))); Assert.True(File.Exists(Path.Combine(copy, "notes.tmp"))); Assert.DoesNotContain("Not sent", log);
    }

    [Fact]
    public void Files_that_match_a_pattern_are_not_sent_the_workbook_always_is_and_the_log_says_how_many()
    {
        var (copy, log) = Copy(["*.dat", "Screens/", "*.tmp", "*.xlsx"]);
        Assert.False(File.Exists(Path.Combine(copy, "Files", "big.dat"))); Assert.False(Directory.Exists(Path.Combine(copy, "Screens"))); Assert.False(File.Exists(Path.Combine(copy, "notes.tmp")));
        Assert.True(File.Exists(Path.Combine(copy, "Files", "in.csv"))); Assert.True(File.Exists(Path.Combine(copy, "Templates", "a.json")));
        Assert.True(File.Exists(Path.Combine(copy, "workbook.xlsx")));
        Assert.False(File.Exists(Path.Combine(copy, ".gitignore")));
        Assert.Contains("Not sent to the agents (3 file(s))", log);
    }
}
