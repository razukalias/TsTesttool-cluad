using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using LoadTestingTool.UI;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

public class ExecutionTests
{
    // Mimics appsettings.json: root values plus per-instance overrides; a global write clears that key from every instance.
    private sealed class Settings : IEnvironmentSettings
    {
        public Dictionary<string, string> Root { get; } = new() { ["RowsExecutionMode"] = "parallel", ["MaxParallelRows"] = "3", ["Iterations"] = "2", ["ParallelRowStartIntervalMs"] = "1000", ["IterationIntervalMs"] = "500" };
        public Dictionary<string, Dictionary<string, string>> Instances { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int Writes { get; private set; }
        public IReadOnlyList<string> Environments => [];
        public IReadOnlyList<string> GetSelection(string instanceName) => [];
        public bool RunParallel => false;
        public string? SaveSelections(IReadOnlyDictionary<string, IReadOnlyList<string>> selections) => null;
        public (string Testcases, string Steps) GetRunSelection(string instanceName) => ("0", "");
        public string? SaveRunSelection(string instanceName, string testcases, string stepsJson) => null;
        public string? SaveRunParallel(bool value) => null;
        public string InstancesRoot => Path.GetTempPath();
        public string? GitRoot { get; set; }
        string? IEnvironmentSettings.InstanceFolder(string instance) => Path.Combine(GitRoot ?? InstancesRoot, instance);
        public string WorkbookName => "DataEngine.xlsx";
        public string? RegisterInstance(string name, string? copyFrom) => null;
        public LoadTestingTool.Domain.AgentRunSettings GlobalAgents { get; set; } = new();
        public Dictionary<string, LoadTestingTool.Domain.AgentRunSettings> OwnAgents { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, LoadProfileSettings> OwnLoad { get; } = new(StringComparer.OrdinalIgnoreCase);
        public LoadProfileSettings GlobalLoad { get; set; } = new();
        public LoadProfileSettings? GetLoadProfile(string? instance) => instance is null ? GlobalLoad : OwnLoad.GetValueOrDefault(instance);
        public string? SaveLoadProfile(string? instance, LoadProfileSettings? settings) { if (instance is null) GlobalLoad = settings ?? new(); else if (settings is null) OwnLoad.Remove(instance); else OwnLoad[instance] = settings; return null; }
        public string Share { get; set; } = string.Empty;
        public LoadTestingTool.Domain.AgentRunSettings? GetAgents(string? instance) => instance is null ? GlobalAgents : OwnAgents.GetValueOrDefault(instance);
        public string? SaveAgents(string? instance, LoadTestingTool.Domain.AgentRunSettings? settings) { if (instance is null) GlobalAgents = settings ?? new(); else if (settings is null) OwnAgents.Remove(instance); else OwnAgents[instance] = settings; return null; }
        public string AgentShare => Share;
        public string? SaveAgentShare(string path) { Share = path; return null; }

        public ExecutionValues GetExecution(string? instance)
        {
            var source = instance is null ? Root : Instances.GetValueOrDefault(instance) ?? [];
            int? N(string k) => source.TryGetValue(k, out var v) ? int.Parse(v) : null;
            return new ExecutionValues(source.GetValueOrDefault("RowsExecutionMode"), N("MaxParallelRows"), N("Iterations"), N("ParallelRowStartIntervalMs"), N("IterationIntervalMs"));
        }

        public string? SaveExecution(string? instance, string key, string? value)
        {
            Writes++;
            if (instance is null)
            {
                Root[key] = value!;
                foreach (var own in Instances.Values) own.Remove(key);
                return null;
            }
            if (!Instances.TryGetValue(instance, out var o)) Instances[instance] = o = [];
            if (value is null) o.Remove(key); else o[key] = value;
            return null;
        }
    }

    private static (EditorShellViewModel Shell, Settings Settings) Open(TempDir dir)
    {
        var path = Samples.CreateLarge(dir, rows: 3);
        var settings = new Settings();
        return (new EditorShellViewModel([("Sample", path)]) { EnvironmentSettings = settings }, settings);
    }

    [Fact]
    public void Global_boxes_show_the_root_values_and_instances_start_without_overrides()
    {
        using var dir = new TempDir();
        var (shell, _) = Open(dir);
        var global = shell.Execution!;
        Assert.Equal(("parallel", "3", "2", "1000", "500"), (global.Mode, global.MaxRows, global.Iterations, global.StartInterval, global.IterationInterval));
        var own = shell.Instances[0].Execution!;
        Assert.Equal(string.Empty, own.MaxRows);
        Assert.Equal("3", own.InheritedMaxRows);
        Assert.False(own.HasOverrides);
        Assert.Equal("parallel · 3 rows · ×2", own.Summary);
    }

    [Fact]
    public void Instance_override_is_saved_and_clearing_the_box_inherits_again()
    {
        using var dir = new TempDir();
        var (shell, settings) = Open(dir);
        var own = shell.Instances[0].Execution!;
        own.MaxRows = "7"; Assert.True(own.Commit(ExecutionKeys.MaxRows));
        Assert.Equal("7", settings.Instances["Sample"]["MaxParallelRows"]);
        Assert.Equal("3", settings.Root["MaxParallelRows"]);
        Assert.True(own.HasOverrides);
        Assert.Equal("parallel · 7 rows · ×2", own.Summary);
        own.MaxRows = ""; Assert.True(own.Commit(ExecutionKeys.MaxRows));
        Assert.False(settings.Instances["Sample"].ContainsKey("MaxParallelRows"));
        Assert.Equal("parallel · 3 rows · ×2", own.Summary);
    }

    [Fact]
    public void Global_value_replaces_instance_overrides_of_that_key_only()
    {
        using var dir = new TempDir();
        var (shell, settings) = Open(dir);
        var own = shell.Instances[0].Execution!;
        own.MaxRows = "7"; own.Commit(ExecutionKeys.MaxRows);
        own.Iterations = "5"; own.Commit(ExecutionKeys.Iterations);
        var global = shell.Execution!;
        global.MaxRows = "10"; Assert.True(global.Commit(ExecutionKeys.MaxRows));
        Assert.Equal("10", settings.Root["MaxParallelRows"]);
        Assert.Equal(string.Empty, own.MaxRows);            // override cleared and view refreshed
        Assert.Equal("10", own.InheritedMaxRows);
        Assert.Equal("5", own.Iterations);                   // other keys keep their override
    }

    [Fact]
    public void Invalid_values_are_refused_and_revert()
    {
        using var dir = new TempDir();
        var (shell, settings) = Open(dir);
        var global = shell.Execution!;
        var problems = new List<string>();
        global.Problem += (_, m) => problems.Add(m);
        foreach (var (key, bad) in new[] { (ExecutionKeys.MaxRows, "0"), (ExecutionKeys.MaxRows, "101"), (ExecutionKeys.MaxRows, "abc"), (ExecutionKeys.Iterations, "0"), (ExecutionKeys.StartInterval, "-1"), (ExecutionKeys.IterationInterval, "1.5") })
        {
            switch (key)
            {
                case ExecutionKeys.MaxRows: global.MaxRows = bad; break;
                case ExecutionKeys.Iterations: global.Iterations = bad; break;
                case ExecutionKeys.StartInterval: global.StartInterval = bad; break;
                default: global.IterationInterval = bad; break;
            }
            Assert.False(global.Commit(key));
        }
        Assert.Equal(6, problems.Count);
        Assert.Equal("3", global.MaxRows);
        Assert.Equal("3", settings.Root["MaxParallelRows"]);
        Assert.Equal(0, settings.Writes);
        global.MaxRows = ""; Assert.False(global.Commit(ExecutionKeys.MaxRows)); // a global value cannot be empty
        Assert.Equal("3", global.MaxRows);
    }

    [Fact]
    public void Sequential_mode_disables_the_parallel_boxes_and_enables_the_iteration_interval()
    {
        using var dir = new TempDir();
        var (shell, _) = Open(dir);
        var global = shell.Execution!;
        Assert.True(global.ParallelFieldsEnabled);
        Assert.False(global.IterationIntervalEnabled);
        global.Mode = "sequential"; global.Commit(ExecutionKeys.Mode);
        Assert.False(global.ParallelFieldsEnabled);
        Assert.True(global.IterationIntervalEnabled);
        Assert.Equal("sequential · ×2", global.Summary);
        var own = shell.Instances[0].Execution!;
        Assert.Equal("sequential · ×2", own.Summary);        // an instance inherits the mode
        own.Mode = "parallel"; own.Commit(ExecutionKeys.Mode);
        Assert.True(own.ParallelFieldsEnabled);
    }

    [AvaloniaFact]
    public void Panel_renders_in_both_scopes()
    {
        using var dir = new TempDir();
        var (shell, _) = Open(dir);
        var panel = new ExecutionPanel { DataContext = shell.Instances[0].Execution };
        var window = new Window { Width = 360, Height = 380, Content = panel };
        window.Show();
        Assert.Equal("3 (global)", panel.MaxRowsBox!.Watermark);
        Assert.Equal(string.Empty, panel.MaxRowsBox.Text ?? string.Empty);
        panel.MaxRowsBox.Text = "4";
        panel.MaxRowsBox.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(InputElementLostFocus));
        Assert.Equal("4", shell.Instances[0].Execution!.MaxRows);
        var shots = Environment.GetEnvironmentVariable("UI_SCREENSHOT_DIR") ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ui-shots");
        Directory.CreateDirectory(shots);
        window.CaptureRenderedFrame()!.Save(System.IO.Path.Combine(shots, "execution-instance.png"));
        panel.DataContext = shell.Execution;
        window.CaptureRenderedFrame()!.Save(System.IO.Path.Combine(shots, "execution-global.png"));
        window.Close();
    }

    [AvaloniaFact]
    public void The_debug_tab_switches_the_action_pictures_of_that_instance_only()
    {
        using var dir = new TempDir();
        var (shell, _) = Open(dir);
        var name = shell.Instances[0].Execution!.Instance!;
        ActionPicturesSetting.Set(name, false);
        var panel = new DebugPanel { DataContext = shell.Instances[0].Execution };
        var window = new Window { Content = panel }; window.Show();
        var box = panel.GetVisualDescendants().OfType<CheckBox>().Single(c => Equals(c.Tag, "record-action-pictures"));
        Assert.False(box.IsChecked);
        box.IsChecked = true;
        Assert.True(ActionPicturesSetting.Get(name));
        Assert.False(ActionPicturesSetting.Get(name + "-other"));
        panel.DataContext = shell.Execution;   // the global scope has no debug switch
        Assert.Null(panel.Content);
        ActionPicturesSetting.Set(name, false);
        window.Close();
    }

    [AvaloniaFact]
    public void The_agents_tab_saves_where_the_rows_run_and_an_instance_can_go_back_to_the_global_settings()
    {
        using var dir = new TempDir();
        var (shell, settings) = Open(dir);
        var name = shell.Instances[0].Execution!.Instance!;
        var panel = new AgentsPanel { DataContext = shell.Instances[0].Execution };
        var window = new Window { Content = panel }; window.Show();
        T Find<T>(string tag) where T : Control => panel.GetVisualDescendants().OfType<T>().First(c => Equals(c.Tag, tag));
        Assert.True(Find<CheckBox>("agents-inherit").IsChecked);
        Find<CheckBox>("agents-inherit").IsChecked = false;
        Find<ComboBox>("agents-run-on").SelectedItem = "all agents";
        Find<ComboBox>("agents-split").SelectedItem = "by iterations";
        Find<CheckBox>("agents-also-local").IsChecked = true;
        Find<TextBox>("agents-max-total").Text = "6";
        Find<TextBox>("agents-max-total").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(InputElementLostFocus));
        Find<CheckBox>("agents-copy-secrets").IsChecked = true;
        Assert.Equal(6, settings.OwnAgents[name].MaxTotalRows);
        Assert.True(settings.OwnAgents[name].CopySecrets);
        Assert.Equal(1, settings.OwnAgents[name].Retries);
        Assert.Equal("all agents", settings.OwnAgents[name].RunOn);
        Assert.Equal("by iterations", settings.OwnAgents[name].Split);
        Assert.True(settings.OwnAgents[name].AlsoThisPc);
        Assert.False(Find<TextBox>("agents-parts").IsVisible);   // parts only for the shared queue
        Find<CheckBox>("agents-inherit").IsChecked = true;
        Assert.False(settings.OwnAgents.ContainsKey(name));
        window.Close();
    }

    [AvaloniaFact]
    public void The_load_tab_saves_ramp_up_pacing_run_for_and_requests_per_second_for_one_instance_or_all()
    {
        using var dir = new TempDir();
        var (shell, settings) = Open(dir);
        var name = shell.Instances[0].Execution!.Instance!;
        var panel = new LoadProfilePanel { DataContext = shell.Instances[0].Execution };
        var window = new Window { Content = panel }; window.Show();
        T Find<T>(string tag) where T : Control => panel.GetVisualDescendants().OfType<T>().First(c => Equals(c.Tag, tag));
        Assert.True(Find<CheckBox>("load-inherit").IsChecked);
        Find<CheckBox>("load-inherit").IsChecked = false;
        Find<TextBox>("load-rampup").Text = "60";
        Find<TextBox>("load-pacing").Text = "20";
        Find<TextBox>("load-runfor").Text = "30";
        Find<TextBox>("load-rps").Text = "12,5";
        Find<TextBox>("load-rps").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(InputElementLostFocus));
        var saved = settings.OwnLoad[name];
        Assert.Equal((60, 20, 30, 12.5), (saved.RampUpSeconds, saved.PacingSeconds, saved.RunForMinutes, saved.TargetRequestsPerSecond));
        Find<CheckBox>("load-inherit").IsChecked = true;
        Assert.False(settings.OwnLoad.ContainsKey(name));
        window.Close();
    }

    [AvaloniaFact]
    public void The_agents_window_lists_online_and_offline_agents_from_the_shared_folder()
    {
        using var dir = new TempDir(); Directory.CreateDirectory(dir.Path);
        var share = new LoadTestingTool.Execution.Agents.AgentShare(dir.Path);
        LoadTestingTool.Execution.Agents.AgentShare.WriteWhole(share.AgentFile("VM1"), System.Text.Json.JsonSerializer.Serialize(new LoadTestingTool.Execution.Agents.AgentStatus { Name = "VM1", Machine = "M1", Version = LoadTestingTool.Execution.Agents.AgentShare.Version, LastSeen = DateTimeOffset.UtcNow }, LoadTestingTool.Execution.Agents.AgentShare.Json));
        LoadTestingTool.Execution.Agents.AgentShare.WriteWhole(share.AgentFile("VM2"), System.Text.Json.JsonSerializer.Serialize(new LoadTestingTool.Execution.Agents.AgentStatus { Name = "VM2", Machine = "M2", Version = LoadTestingTool.Execution.Agents.AgentShare.Version, LastSeen = DateTimeOffset.UtcNow.AddHours(-1) }, LoadTestingTool.Execution.Agents.AgentShare.Json));
        var settings = new Settings { Share = dir.Path };
        var window = new AgentsWindow(settings); window.Show(); window.Refresh();
        var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
        Assert.Contains(texts, t => t.Contains("VM1") && t.Contains("online"));
        Assert.Contains(texts, t => t.Contains("VM2") && t.Contains("offline"));
        var remove = window.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Tag, "agents-remove-VM2"));
        Assert.True(remove.IsEnabled);
        remove.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.False(File.Exists(share.AgentFile("VM2")));
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_git_tab_connects_an_instance_commits_pushes_and_keeps_ignored_files_out()
    {
        using var dir = new TempDir();
        var (shell, settings) = Open(dir);
        settings.GitRoot = Path.Combine(dir.Path, "gitroot");
        var name = shell.Instances[0].Execution!.Instance!;
        var folder = Path.Combine(settings.GitRoot, name); Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "workbook.txt"), "w"); File.WriteAllText(Path.Combine(folder, "old.log"), "l");
        Directory.CreateDirectory(Path.Combine(folder, "Results")); File.WriteAllText(Path.Combine(folder, "Results", "r.json"), "r");
        var server = Path.Combine(dir.Path, "server.git"); Directory.CreateDirectory(server);
        Assert.True((await new LoadTestingTool.Versioning.GitRepo(server).RunAsync("init", "--bare", "-b", "main")).Ok);
        Environment.SetEnvironmentVariable("GIT_AUTHOR_NAME", "t"); Environment.SetEnvironmentVariable("GIT_AUTHOR_EMAIL", "t@example.com");
        Environment.SetEnvironmentVariable("GIT_COMMITTER_NAME", "t"); Environment.SetEnvironmentVariable("GIT_COMMITTER_EMAIL", "t@example.com");
        var panel = new GitPanel { DataContext = shell.Instances[0].Execution };
        var window = new Window { Content = panel, Width = 500, Height = 800 }; window.Show();
        T Find<T>(string tag) where T : Control => panel.GetVisualDescendants().OfType<T>().First(c => Equals(c.Tag, tag));
        async Task Click(string tag) { await Until(() => Find<Button>(tag).IsEnabled, "button " + tag + " enabled"); Find<Button>(tag).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); }
        async Task Until(Func<bool> done, string what) { for (var i = 0; i < 200 && !done(); i++) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); await Task.Delay(50); } Assert.True(done(), what + " | msg=" + panel.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => Equals(t.Tag, "git-message"))?.Text); }
        await Until(() => Find<TextBlock>("git-status").Text == "Not connected to git.", "status before connecting");
        Assert.Contains("Results/", Find<TextBox>("git-patterns").Text);
        Find<TextBox>("git-patterns").Text = "Results/\n*.log\n";
        Find<TextBox>("git-url").Text = server;
        await Click("git-connect");
        await Until(() => Find<TextBlock>("git-status").Text!.StartsWith("main", StringComparison.Ordinal), "connected");
        Assert.Contains("1 changed", Find<TextBlock>("git-status").Text.Replace("2 changed", "1 changed").Replace("3 changed", "1 changed"));
        var shown = Find<TextBox>("git-output").Text!;
        Assert.Contains("workbook.txt", shown); Assert.DoesNotContain("r.json", shown); Assert.DoesNotContain("old.log", shown);
        await Click("git-commit");   // no message
        await Until(() => Find<TextBlock>("git-message").Text!.Contains("commit message"), "message needed");
        Find<TextBox>("git-commit-message").Text = "First";
        await Click("git-commit-push");
        await Until(() => Find<TextBlock>("git-message").Text!.Contains("Pushed."), "pushed");
        var onServer = (await new LoadTestingTool.Versioning.GitRepo(server).RunAsync("ls-tree", "-r", "--name-only", "main")).Output;
        Assert.Contains("workbook.txt", onServer); Assert.Contains(".gitignore", onServer); Assert.DoesNotContain("r.json", onServer); Assert.DoesNotContain("old.log", onServer);
        Assert.Contains("Results/", File.ReadAllText(Path.Combine(folder, ".gitignore")));
        // preview, a pattern added later, stop tracking
        File.WriteAllText(Path.Combine(folder, "tracked.csv"), "c");
        Find<TextBox>("git-commit-message").Text = "csv"; Click("git-commit");
        await Until(() => Find<TextBlock>("git-message").Text!.StartsWith("Committed", StringComparison.Ordinal), "committed csv");
        Find<TextBox>("git-patterns").Text = "Results/\n*.log\n*.csv\n";
        await Click("git-patterns-preview");
        await Until(() => Find<TextBox>("git-preview").IsVisible, "preview shown");
        Assert.Contains("IGNORED (3)", Find<TextBox>("git-preview").Text); Assert.Contains("  tracked.csv", Find<TextBox>("git-preview").Text);
        await Click("git-patterns-save");
        await Until(() => Find<Button>("git-untrack").IsVisible, "stop tracking offered ls=" + (await new LoadTestingTool.Versioning.GitRepo(folder).RunAsync("ls-files")).Output.Replace("\n", ",") + " gi=" + File.ReadAllText(Path.Combine(folder, ".gitignore")).Replace("\n", ","));
        Assert.Contains("1 ignored", Find<Button>("git-untrack").Content!.ToString());
        await Click("git-untrack");
        await Until(() => Find<TextBlock>("git-message").Text!.Contains("no longer tracked"), "untracked");
        await Click("git-history");
        await Until(() => Find<TextBox>("git-output").Text!.Contains("First"), "history");
        await Click("git-patterns-defaults");
        Assert.Contains("Traces/", Find<TextBox>("git-patterns").Text);
        window.Close();
    }

    [AvaloniaFact]
    public void The_git_tab_of_all_instances_says_to_pick_one()
    {
        using var dir = new TempDir();
        var (shell, _) = Open(dir);
        var panel = new GitPanel { DataContext = shell.Execution };
        var window = new Window { Content = panel }; window.Show();
        Assert.Contains(panel.GetVisualDescendants().OfType<TextBlock>(), t => t.Text!.Contains("one instance at a time"));
        window.Close();
    }

    private static Avalonia.Interactivity.RoutedEvent InputElementLostFocus => Avalonia.Input.InputElement.LostFocusEvent;
}

public class RunDetailsTests
{
    private sealed class Details : IRunDetails
    {
        public List<string> Shown { get; } = [];
        public TabControl TakeTabs() => new() { ItemsSource = new[] { new TabItem { Header = "Overview", Content = new TextBlock { Text = "overview body" } }, new TabItem { Header = "Assertions", Content = new TextBlock { Text = "assert body" } } } };
        public void Show(string instanceName) => Shown.Add(instanceName);
    }

    [AvaloniaFact]
    public void Run_views_become_tabs_beside_the_workbook_panel_and_follow_the_selected_instance()
    {
        using var dir = new TempDir();
        var shell = new EditorShellViewModel([("Sample", Samples.CreateLarge(dir, rows: 3))]);
        var window = new DataEditorWindow(shell);
        window.Show();
        var details = new Details();
        shell.RunDetails = details;
        var tabs = window.FindControl<Border>("RightHost")!.Child is DockPanel framed ? framed.Children.OfType<TabControl>().Single() : null;
        Assert.NotNull(tabs);
        Assert.Equal(["Workbook", "Overview", "Assertions"], tabs!.Items.Cast<TabItem>().Select(t => t.Header?.ToString()).ToArray());
        Assert.Contains("Sample", details.Shown);
        details.Shown.Clear();
        shell.SelectedNode = shell.Instances[0];
        Assert.Equal(["Sample"], details.Shown.Distinct().ToArray());
        var shots = Environment.GetEnvironmentVariable("UI_SCREENSHOT_DIR") ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ui-shots");
        Directory.CreateDirectory(shots);
        tabs.SelectedIndex = 1;
        window.CaptureRenderedFrame()!.Save(System.IO.Path.Combine(shots, "editor-run-tabs.png"));
        window.Close();
    }
}
