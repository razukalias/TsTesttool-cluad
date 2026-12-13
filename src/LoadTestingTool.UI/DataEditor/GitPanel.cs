using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LoadTestingTool.Versioning;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>
/// The "Git" tab of the run settings: connects the instance folder to a repository (Azure DevOps, GitHub or any git server), shows what changed, pulls, commits and pushes,
/// and edits the ignore patterns (what is left out of git, and out of the copy sent to the agents) with a preview.
/// </summary>
public sealed class GitPanel : UserControl
{
    public GitPanel() { DataContextChanged += (_, _) => Build(); }

    internal static string TargetPage => "git";

    private void Build()
    {
        if (DataContext is not ExecutionSettings vm) { Content = null; return; }
        var instance = vm.Instance;
        var stack = new StackPanel { Spacing = 6, Width = 380, Margin = new Thickness(0, 8, 0, 0) };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        head.Children.Add(new TextBlock { Text = instance is null ? "GIT" : $"GIT · {instance}", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Palette.Brush("#8EA4BC"), VerticalAlignment = VerticalAlignment.Center });
        var help = LoadTestingTool.UI.Manual.ManualHelp.IconButton(() => TopLevel.GetTopLevel(this) as Window, () => TargetPage, "Open the manual: connecting an instance to Azure DevOps or GitHub, and the ignore patterns");
        Grid.SetColumn(help, 1); head.Children.Add(help);
        stack.Children.Add(head);
        var folder = instance is null ? null : vm.Settings.InstanceFolder(instance);
        if (instance is null || folder is null)
        {
            stack.Children.Add(new TextBlock { Text = "Git is set up for one instance at a time. Open the settings of an instance (✎ next to its name).", TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Palette.Brush("#8EA4BC") });
            Content = stack; return;
        }

        var repo = new GitRepo(folder);
        var status = new TextBlock { Tag = "git-status", TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        var message = new TextBlock { Tag = "git-message", TextWrapping = TextWrapping.Wrap, FontSize = 11, Foreground = Palette.Brush("#8EA4BC") };
        var url = new TextBox { Tag = "git-url", Watermark = "https://dev.azure.com/org/project/_git/repo  or  https://github.com/you/repo.git", MinHeight = 28, FontSize = 12 };
        var branch = new TextBox { Tag = "git-branch", Text = "main", MinHeight = 28, FontSize = 12, Width = 110 };
        var connect = Button("git-connect", "Connect", "Connects this instance folder to the repository (git init when it is none) and takes the server's history without touching your files.");
        var refresh = Button("git-refresh", "Refresh", "Reads the state again and fetches what is new on the server.");
        var pull = Button("git-pull", "Pull", "Takes what others pushed (only when it can be added to your history without a merge).");
        var push = Button("git-push", "Push", "Sends your commits to the server.");
        var commitMessage = new TextBox { Tag = "git-commit-message", Watermark = "Commit message", MinHeight = 28, FontSize = 12 };
        var commit = Button("git-commit", "Commit", "Commits every changed file that is not ignored.");
        var commitPush = Button("git-commit-push", "Commit and push", "Commits, then sends it to the server.");
        var history = Button("git-history", "History", "Shows the last commits.");
        var output = new TextBox { Tag = "git-output", IsReadOnly = true, AcceptsReturn = true, MinHeight = 90, MaxHeight = 150, FontFamily = new FontFamily("Consolas,Menlo,monospace"), FontSize = 11, TextWrapping = TextWrapping.NoWrap };
        var patterns = new TextBox { Tag = "git-patterns", AcceptsReturn = true, MinHeight = 120, MaxHeight = 200, FontFamily = new FontFamily("Consolas,Menlo,monospace"), FontSize = 12, TextWrapping = TextWrapping.NoWrap };
        var save = Button("git-patterns-save", "Save patterns", "Writes the patterns into the .gitignore of the instance (your own lines in it stay). The next commit and the next copy to the agents use them.");
        var preview = Button("git-patterns-preview", "Preview", "Lists which files of the instance these patterns ignore and which they keep.");
        var defaults = Button("git-patterns-defaults", "Defaults", "Puts the standard patterns back (results, logs, history, traces, pictures, backups, temporary files).");
        var previewBox = new TextBox { Tag = "git-preview", IsReadOnly = true, AcceptsReturn = true, MinHeight = 90, MaxHeight = 180, FontFamily = new FontFamily("Consolas,Menlo,monospace"), FontSize = 11, TextWrapping = TextWrapping.NoWrap, IsVisible = false };
        var untrack = Button("git-untrack", "Stop tracking", "A pattern does not remove a file that git already tracks. This removes them from git (the files stay on the disk); the next commit records it.");
        untrack.IsVisible = false;

        var buttons = new Control[] { connect, refresh, pull, push, commit, commitPush, history, save, preview, defaults, untrack };
        async Task Busy(Func<Task> work)
        {
            foreach (var b in buttons) b.IsEnabled = false;
            try { await work(); }
            catch (Exception ex) { message.Text = ex.Message; }
            finally { foreach (var b in buttons) b.IsEnabled = true; }
        }
        List<string> Patterns() => (patterns.Text ?? string.Empty).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();

        async Task Reload(bool fetch = false)
        {
            if (!await GitRepo.AvailableAsync()) { status.Text = "git is not installed on this PC (or not found). Install Git for Windows, then open this tab again."; return; }
            if (fetch && (await repo.StatusAsync()).RemoteUrl.Length > 0) { var f = await repo.RunAsync("fetch", "origin"); if (!f.Ok) message.Text = f.Explained; }
            var state = await repo.StatusAsync();
            status.Text = state.Summary;
            if (state.IsRepo && state.RemoteUrl.Length > 0 && url.Text is null or "") url.Text = state.RemoteUrl;
            if (state.IsRepo && state.Branch.Length > 0 && branch.Text == "main") branch.Text = state.Branch;
            output.Text = state.IsRepo ? string.Join('\n', state.Changes.Select(c => $"{c.Code,-2} {c.Path}")) : string.Empty;
            untrack.IsVisible = false;
            if (state.IsRepo)
            {
                var tracked = await repo.TrackedIgnoredAsync(new GitIgnoreRules(Patterns()));
                untrack.IsVisible = tracked.Count > 0; untrack.Content = $"Stop tracking {tracked.Count} ignored file(s)"; untrack.Tag = "git-untrack";
                untrack.DataContext = tracked;
            }
        }

        patterns.Text = string.Join('\n', GitIgnoreFile.ReadPatterns(folder) ?? GitIgnoreFile.Defaults.ToList());
        connect.Click += async (_, _) => await Busy(async () =>
        {
            var (ok, text) = await repo.ConnectAsync(url.Text ?? string.Empty, branch.Text ?? "main");
            if (ok && GitIgnoreFile.ReadPatterns(folder) is null) GitIgnoreFile.WritePatterns(folder, Patterns());   // the ignore patterns go in before the first commit
            message.Text = text; await Reload();
        });
        refresh.Click += async (_, _) => await Busy(async () => { message.Text = string.Empty; await Reload(fetch: true); });
        pull.Click += async (_, _) => await Busy(async () => { var r = await repo.PullAsync(); message.Text = r.Ok ? (r.Output.Contains("Already up to date", StringComparison.OrdinalIgnoreCase) ? "Already up to date." : "Pulled.") : r.Explained; await Reload(); });
        push.Click += async (_, _) => await Busy(async () => { var r = await repo.PushAsync(); message.Text = r.Ok ? "Pushed." : r.Explained; await Reload(); });
        commit.Click += async (_, _) => await Busy(async () => { SavePatterns(); var (_, text) = await repo.CommitAsync(commitMessage.Text ?? string.Empty); message.Text = text; if (text.StartsWith("Committed", StringComparison.Ordinal)) commitMessage.Text = string.Empty; await Reload(); });
        commitPush.Click += async (_, _) => await Busy(async () =>
        {
            SavePatterns();
            var (ok, text) = await repo.CommitAsync(commitMessage.Text ?? string.Empty);
            if (!ok) { message.Text = text; await Reload(); return; }
            commitMessage.Text = string.Empty;
            var r = await repo.PushAsync(); message.Text = r.Ok ? text + " Pushed." : text + " Not pushed: " + r.Explained; await Reload();
        });
        history.Click += async (_, _) => await Busy(async () => { var log = await repo.LogAsync(); output.Text = log.Count == 0 ? "No commits yet." : string.Join('\n', log); });
        void SavePatterns() { if (GitIgnoreFile.ReadPatterns(folder) is not { } saved || !saved.SequenceEqual(Patterns())) GitIgnoreFile.WritePatterns(folder, Patterns()); }
        save.Click += async (_, _) => await Busy(async () => { GitIgnoreFile.WritePatterns(folder, Patterns()); message.Text = "Saved in the .gitignore of the instance."; await Reload(); });
        preview.Click += (_, _) =>
        {
            var (ignored, kept) = GitIgnoreFile.Preview(folder, Patterns());
            string Lines(List<string> list) => string.Join('\n', list.Take(40).Select(f => "  " + f)) + (list.Count > 40 ? $"\n  … and {list.Count - 40} more" : string.Empty);
            previewBox.Text = $"IGNORED ({ignored.Count})\n{Lines(ignored)}\n\nKEPT ({kept.Count})\n{Lines(kept)}";
            previewBox.IsVisible = true;
        };
        defaults.Click += (_, _) => { patterns.Text = string.Join('\n', GitIgnoreFile.Defaults); message.Text = "The standard patterns are in the box. Save patterns to use them."; };
        untrack.Click += async (_, _) => await Busy(async () =>
        {
            var files = untrack.DataContext as List<string> ?? [];
            var r = await repo.UntrackAsync(files); message.Text = r.Ok ? $"{files.Count} file(s) are no longer tracked. Commit to record it." : r.Explained; await Reload();
        });

        Control Row(params Control[] items) { var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 }; foreach (var i in items) p.Children.Add(i); return p; }
        Control Label(string text) => new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Palette.Brush("#8EA4BC"), Margin = new Thickness(0, 6, 0, 0) };
        stack.Children.Add(status);
        stack.Children.Add(Label("REPOSITORY"));
        stack.Children.Add(url);
        stack.Children.Add(Row(new TextBlock { Text = "Branch", VerticalAlignment = VerticalAlignment.Center, FontSize = 12 }, branch, connect, refresh));
        stack.Children.Add(Label("CHANGES"));
        stack.Children.Add(output);
        stack.Children.Add(commitMessage);
        stack.Children.Add(Row(pull, commit, push, commitPush, history));
        stack.Children.Add(Label("IGNORE PATTERNS (one per line, like .gitignore)"));
        stack.Children.Add(patterns);
        stack.Children.Add(Row(save, preview, defaults));
        stack.Children.Add(previewBox);
        stack.Children.Add(untrack);
        stack.Children.Add(message);
        stack.Children.Add(new TextBlock { Text = "The same patterns decide which files are not sent to the agents. Sign-in to the server is the one you already use with git (Git Credential Manager, Windows sign-in, an SSH key).", FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = Palette.Brush("#6F87A1") });
        Content = new ScrollViewer { Content = stack, MaxHeight = 620, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        _ = Reload();

        Button Button(string tag, string text, string tip)
        {
            var b = new Button { Content = text, Tag = tag, MinHeight = 26, Padding = new Thickness(8, 2), FontSize = 12 };
            ToolTip.SetTip(b, tip); return b;
        }
    }
}
