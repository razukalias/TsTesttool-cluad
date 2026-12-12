using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>
/// The row-execution boxes for one scope (global or one instance's overrides). Built in code so the same panel serves both flyouts.
/// Boxes carry Tag "exec" so the tree's rename handlers leave them alone.
/// </summary>
public sealed class ExecutionPanel : UserControl
{
    public ExecutionPanel() { DataContextChanged += (_, _) => Build(); }

    public TextBox? MaxRowsBox { get; private set; }
    public TextBox? IterationsBox { get; private set; }
    public TextBox? StartIntervalBox { get; private set; }
    public TextBox? IterationIntervalBox { get; private set; }
    public ComboBox? ModeBox { get; private set; }

    private void Build()
    {
        if (DataContext is not ExecutionSettings vm) { Content = null; return; }
        var global = vm.IsGlobal;
        var stack = new StackPanel { Spacing = 6, Width = 300 };
        stack.Children.Add(new TextBlock { Text = global ? "ROW EXECUTION · ALL INSTANCES" : $"ROW EXECUTION · {vm.Instance}", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Palette.Brush("#8EA4BC") });

        ModeBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Tag = "exec" };
        var items = global ? new[] { "parallel", "sequential" } : new[] { "(use global)", "parallel", "sequential" };
        foreach (var item in items) ModeBox.Items.Add(item);
        ModeBox.SelectedItem = vm.Mode.Length == 0 ? "(use global)" : vm.Mode;
        ModeBox.SelectionChanged += (_, _) =>
        {
            var picked = ModeBox.SelectedItem as string ?? string.Empty;
            var text = picked == "(use global)" ? string.Empty : picked;
            if (text == vm.Mode) return;
            vm.Mode = text;
            vm.Commit(ExecutionKeys.Mode);
        };
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ExecutionSettings.Mode)) ModeBox.SelectedItem = vm.Mode.Length == 0 ? "(use global)" : vm.Mode;
        };
        stack.Children.Add(Row("Rows run", ModeBox, global ? null : () => vm.InheritedMode, "parallel = several rows/iterations at once; sequential = one after another"));

        MaxRowsBox = Box(vm, ExecutionKeys.MaxRows, nameof(ExecutionSettings.MaxRows), nameof(ExecutionSettings.ParallelFieldsEnabled), true, global ? null : vm.InheritedMaxRows);
        stack.Children.Add(Row("Max parallel rows", MaxRowsBox, null, "How many row/iteration executions run at the same time (1–100). Only used in parallel mode; it is not multiplied by Iterations."));

        IterationsBox = Box(vm, ExecutionKeys.Iterations, nameof(ExecutionSettings.Iterations), null, false, global ? null : vm.InheritedIterations);
        stack.Children.Add(Row("Iterations", IterationsBox, null, "How many times each selected row runs. Adds work, not concurrency."));

        StartIntervalBox = Box(vm, ExecutionKeys.StartInterval, nameof(ExecutionSettings.StartInterval), nameof(ExecutionSettings.ParallelFieldsEnabled), true, global ? null : vm.InheritedStartInterval);
        stack.Children.Add(Row("Row start interval (ms)", StartIntervalBox, null, "Staggers the first start of each parallel worker (worker 2 starts one interval after worker 1, …). Only used in parallel mode."));

        IterationIntervalBox = Box(vm, ExecutionKeys.IterationInterval, nameof(ExecutionSettings.IterationInterval), nameof(ExecutionSettings.IterationIntervalEnabled), true, global ? null : vm.InheritedIterationInterval);
        stack.Children.Add(Row("Iteration interval (ms)", IterationIntervalBox, null, "Wait between the iterations of a row. Only used in sequential mode."));

        stack.Children.Add(new TextBlock { Text = vm.Hint, FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = Palette.Brush("#6F87A1") });
        Content = stack;
    }

    private static TextBox Box(ExecutionSettings vm, string key, string property, string? enabledProperty, bool numeric, string? inherited)
    {
        var box = new TextBox { Tag = "exec", MinHeight = 28, Padding = new Thickness(6, 3), Watermark = string.IsNullOrEmpty(inherited) ? null : $"{inherited} (global)" };
        box.Bind(TextBox.TextProperty, new Binding(property, BindingMode.TwoWay) { Source = vm, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        if (enabledProperty is not null) box.Bind(IsEnabledProperty, new Binding(enabledProperty) { Source = vm });
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { vm.Commit(key); e.Handled = true; } };
        box.LostFocus += (_, _) => vm.Commit(key);
        return box;
    }

    private static Control Row(string label, Control input, Func<string>? _, string tip)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("140,*") };
        grid.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 });
        Grid.SetColumn(input, 1);
        grid.Children.Add(input);
        ToolTip.SetTip(grid, tip);
        return grid;
    }
}

/// <summary>The "Debug" tab of an instance's run settings: switches that help to see what a run does. Session only, per instance.</summary>
public sealed class DebugPanel : UserControl
{
    public DebugPanel() { DataContextChanged += (_, _) => Build(); }

    private void Build()
    {
        if (DataContext is not ExecutionSettings { IsGlobal: false } vm) { Content = null; return; }
        var instance = vm.Instance ?? string.Empty;
        var record = new CheckBox { Content = ActionPicturesSetting.Text, IsChecked = ActionPicturesSetting.Get(instance), Tag = "record-action-pictures" };
        record.IsCheckedChanged += (_, _) => ActionPicturesSetting.Set(instance, record.IsChecked == true);
        ToolTip.SetTip(record, ActionPicturesSetting.Tip);
        Content = new StackPanel
        {
            Spacing = 6, Margin = new Thickness(0, 8, 0, 0),
            Children =
            {
                new TextBlock { Text = $"DEBUG · {instance}", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Palette.Brush("#8EA4BC") },
                record,
                new TextBlock { Text = "When this instance runs, hidden Browser steps and Desktop steps save a picture before every action (red border round the element) and a window opens to browse them. It slows the run and fills the disk: use few rows. Lasts until the app is closed.", FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = Palette.Brush("#6F87A1") },
            },
        };
    }
}

/// <summary>The "Agents" tab of the run settings: whether the rows run on this PC or are shared out over agents (other computers), and how.</summary>
public sealed class AgentsPanel : UserControl
{
    public AgentsPanel() { DataContextChanged += (_, _) => Build(); }

    internal static readonly string[] RunOnChoices = ["this pc", "all agents", "chosen agents"];
    internal static readonly string[] SplitChoices = ["shared queue", "by rows", "by iterations"];

    private void Build()
    {
        if (DataContext is not ExecutionSettings vm) { Content = null; return; }
        var settings = vm.Settings;
        var instance = vm.Instance;
        var own = settings.GetAgents(instance);
        var inherit = instance is not null && own is null;
        var current = own ?? settings.GetAgents(null) ?? new LoadTestingTool.Domain.AgentRunSettings();
        var stack = new StackPanel { Spacing = 6, Width = 300, Margin = new Thickness(0, 8, 0, 0) };
        stack.Children.Add(new TextBlock { Text = instance is null ? "AGENTS · ALL INSTANCES" : $"AGENTS · {instance}", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Palette.Brush("#8EA4BC") });
        var useGlobal = new CheckBox { Content = "Use the settings of all instances", IsChecked = inherit, Tag = "agents-inherit", IsVisible = instance is not null, FontSize = 12 };
        var runOn = new ComboBox { ItemsSource = RunOnChoices, SelectedItem = RunOnChoices.FirstOrDefault(c => c.Equals(current.RunOn, StringComparison.OrdinalIgnoreCase)) ?? "this pc", HorizontalAlignment = HorizontalAlignment.Stretch, Tag = "agents-run-on" };
        var names = new WrapPanel { Tag = "agents-names" };
        var split = new ComboBox { ItemsSource = SplitChoices, SelectedItem = SplitChoices.FirstOrDefault(c => c.Equals(current.Split, StringComparison.OrdinalIgnoreCase)) ?? "shared queue", HorizontalAlignment = HorizontalAlignment.Stretch, Tag = "agents-split" };
        var parts = new TextBox { Text = current.Parts > 0 ? current.Parts.ToString() : string.Empty, Watermark = "auto (2 × agents)", Tag = "agents-parts", MinHeight = 28, Padding = new Thickness(6, 3) };
        var local = new CheckBox { Content = "Also run rows on this PC", IsChecked = current.AlsoThisPc, Tag = "agents-also-local", FontSize = 12 };
        var maxTotal = new TextBox { Text = current.MaxTotalRows > 0 ? current.MaxTotalRows.ToString() : string.Empty, Watermark = "no limit", Tag = "agents-max-total", MinHeight = 28, Padding = new Thickness(6, 3) };
        var retries = new TextBox { Text = current.Retries.ToString(), Tag = "agents-retries", MinHeight = 28, Padding = new Thickness(6, 3) };
        var secrets = new CheckBox { Content = "Copy passwords in the settings to the share", IsChecked = current.CopySecrets, Tag = "agents-copy-secrets", FontSize = 12 };
        ToolTip.SetTip(secrets, "Off (recommended): passwords, keys and tokens written in the settings file are replaced by ${TST_SECRET_…}; the run says which names to set on the agent computers. On: they are copied to the shared folder as plain text.");
        var message = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = Palette.Brush("#6F87A1"), Tag = "agents-message" };
        var known = new List<string>();
        if (settings.AgentShare is { Length: > 0 } shareRoot)
            try { known.AddRange(new LoadTestingTool.Execution.Agents.AgentShare(shareRoot).Agents(all: true).Select(a => a.Online ? a.Name : a.Name + " (offline)")); } catch (Exception) { }
        foreach (var n in current.Names.Where(n => !known.Any(k => k.StartsWith(n, StringComparison.OrdinalIgnoreCase)))) known.Add(n);
        var boxes = known.Select(k => new CheckBox { Content = k, IsChecked = current.Names.Any(n => k.Split(" (")[0].Equals(n, StringComparison.OrdinalIgnoreCase)), Margin = new Thickness(0, 0, 8, 0), FontSize = 12 }).ToList();
        foreach (var b in boxes) names.Children.Add(b);
        if (boxes.Count == 0) names.Children.Add(new TextBlock { Text = settings.AgentShare.Length == 0 ? "No shared folder yet (Tools → Agents…)." : "No agent has spoken in the shared folder yet.", FontSize = 11, Foreground = Palette.Brush("#6F87A1") });

        var loading = true;
        void Refresh()
        {
            var off = useGlobal.IsChecked == true;
            var agents = !string.Equals(runOn.SelectedItem as string, "this pc", StringComparison.OrdinalIgnoreCase);
            runOn.IsEnabled = !off; names.IsEnabled = !off; split.IsEnabled = !off && agents; parts.IsEnabled = !off && agents; local.IsEnabled = !off && agents;
            maxTotal.IsEnabled = !off && agents; retries.IsEnabled = !off && agents; secrets.IsEnabled = !off && agents;
            names.IsVisible = string.Equals(runOn.SelectedItem as string, "chosen agents", StringComparison.OrdinalIgnoreCase);
            parts.IsVisible = string.Equals(split.SelectedItem as string, "shared queue", StringComparison.OrdinalIgnoreCase);
        }
        void Save()
        {
            if (loading) return;
            Refresh();
            LoadTestingTool.Domain.AgentRunSettings? value = null;
            if (useGlobal.IsChecked != true)
            {
                var count = int.TryParse(parts.Text, out var p) ? Math.Clamp(p, 0, 1000) : 0;
                value = new LoadTestingTool.Domain.AgentRunSettings
                {
                    RunOn = runOn.SelectedItem as string ?? "this pc", Split = split.SelectedItem as string ?? "shared queue", Parts = count, AlsoThisPc = local.IsChecked == true,
                    MaxTotalRows = int.TryParse(maxTotal.Text, out var mt) ? Math.Clamp(mt, 0, 10000) : 0, Retries = int.TryParse(retries.Text, out var rt) ? Math.Clamp(rt, 0, 5) : 1, CopySecrets = secrets.IsChecked == true,
                    Names = boxes.Where(b => b.IsChecked == true).Select(b => (b.Content as string ?? string.Empty).Split(" (")[0]).Where(n => n.Length > 0).ToList(),
                };
            }
            message.Text = settings.SaveAgents(instance, value) ?? "Saved.";
        }
        useGlobal.IsCheckedChanged += (_, _) => Save();
        runOn.SelectionChanged += (_, _) => Save();
        split.SelectionChanged += (_, _) => Save();
        local.IsCheckedChanged += (_, _) => Save();
        foreach (var b in boxes) b.IsCheckedChanged += (_, _) => Save();
        parts.LostFocus += (_, _) => Save();
        maxTotal.LostFocus += (_, _) => Save();
        retries.LostFocus += (_, _) => Save();
        secrets.IsCheckedChanged += (_, _) => Save();
        parts.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Save(); e.Handled = true; } };

        Control Row(string label, Control input, string tip)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*") };
            grid.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 });
            Grid.SetColumn(input, 1); grid.Children.Add(input);
            ToolTip.SetTip(grid, tip);
            return grid;
        }
        stack.Children.Add(useGlobal);
        stack.Children.Add(Row("Run on", runOn, "this pc: everything runs here. all agents: the rows go to every agent that is online in the shared folder. chosen agents: only to the ticked ones."));
        stack.Children.Add(names);
        stack.Children.Add(Row("Split", split, "shared queue: the run is cut into parts and a free agent takes the next one (a fast agent does more). by rows: each agent its own rows with all their iterations. by iterations: each agent its own iterations of every row. In sequential mode the iterations of a row always stay together."));
        stack.Children.Add(Row("Parts", parts, "How many parts the shared queue has. Empty: twice the number of agents."));
        stack.Children.Add(local);
        stack.Children.Add(Row("Max whole run", maxTotal, "At most this many rows at the same time over all agents together; each part gets an even share (10 over 3 agents: 3 each). Empty: each agent uses Max parallel rows."));
        stack.Children.Add(Row("Give again", retries, "When an agent goes away, its part is given to another agent at most this many times (0: never). Its steps are then shown once, from the new agent."));
        stack.Children.Add(secrets);
        stack.Children.Add(new TextBlock { Text = "Max parallel rows (Rows tab) counts per agent. Each agent writes its own events, results and log; the run shows them together, with the agent on every step.", FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = Palette.Brush("#6F87A1") });
        stack.Children.Add(message);
        Refresh();
        loading = false;
        Content = stack;
    }
}

/// <summary>The "Load" tab of the run settings: how a load test runs over time (ramp-up, pacing, run for a time, requests per second).</summary>
public sealed class LoadProfilePanel : UserControl
{
    public LoadProfilePanel() { DataContextChanged += (_, _) => Build(); }

    private void Build()
    {
        if (DataContext is not ExecutionSettings vm) { Content = null; return; }
        var settings = vm.Settings;
        var instance = vm.Instance;
        var own = settings.GetLoadProfile(instance);
        var current = own ?? settings.GetLoadProfile(null) ?? new LoadProfileSettings();
        var stack = new StackPanel { Spacing = 6, Width = 300, Margin = new Thickness(0, 8, 0, 0) };
        stack.Children.Add(new TextBlock { Text = instance is null ? "LOAD PROFILE · ALL INSTANCES" : $"LOAD PROFILE · {instance}", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Palette.Brush("#8EA4BC") });
        var useGlobal = new CheckBox { Content = "Use the settings of all instances", IsChecked = instance is not null && own is null, Tag = "load-inherit", IsVisible = instance is not null, FontSize = 12 };
        TextBox Box(string tag, double value, string empty) => new() { Text = value > 0 ? value.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty, Watermark = empty, Tag = tag, MinHeight = 28, Padding = new Thickness(6, 3) };
        var ramp = Box("load-rampup", current.RampUpSeconds, "off");
        var pacing = Box("load-pacing", current.PacingSeconds, "off");
        var runFor = Box("load-runfor", current.RunForMinutes, "off (Iterations)");
        var rps = Box("load-rps", current.TargetRequestsPerSecond, "no limit");
        var message = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = Palette.Brush("#6F87A1"), Tag = "load-message" };
        Control Row(string label, Control input, string tip)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("160,*") };
            grid.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 });
            Grid.SetColumn(input, 1); grid.Children.Add(input);
            ToolTip.SetTip(grid, tip);
            return grid;
        }
        var fields = new StackPanel { Spacing = 6, IsEnabled = useGlobal.IsChecked != true, Children =
        {
            Row("Ramp-up (seconds)", ramp, "The parallel rows start spread over this time instead of all at once: with 50 rows and 100 s, one more starts every 2 seconds. Replaces the row start interval."),
            Row("Pacing (seconds)", pacing, "One iteration of a row takes at least this long; the rest is waited. A user then does a fixed number of rounds per hour, however fast the system answers."),
            Row("Run for (minutes)", runFor, "The rows start new iterations until the time is up (Iterations, when above 1, is the most). For a soak or a timed load test."),
            Row("Requests per second", rps, "At most this many HTTP requests per second, all HTTP, WCF, GraphQL and WebFlow steps together (per testcase and environment). Empty: no limit."),
        } };
        void Save()
        {
            int Int(TextBox b) => int.TryParse(b.Text, out var v) && v > 0 ? v : 0;
            var value = useGlobal.IsChecked == true ? null : new LoadProfileSettings
            {
                RampUpSeconds = Int(ramp), PacingSeconds = Int(pacing), RunForMinutes = Int(runFor),
                TargetRequestsPerSecond = double.TryParse((rps.Text ?? string.Empty).Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var r) && r > 0 ? r : 0,
            };
            message.Text = settings.SaveLoadProfile(instance, value) ?? "Saved. The next run uses it.";
        }
        useGlobal.IsCheckedChanged += (_, _) => { fields.IsEnabled = useGlobal.IsChecked != true; Save(); };
        foreach (var box in new[] { ramp, pacing, runFor, rps }) { box.LostFocus += (_, _) => Save(); box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Save(); }; }
        stack.Children.Add(useGlobal);
        stack.Children.Add(fields);
        stack.Children.Add(new TextBlock { Text = "Every row and iteration is one user round. Ramp-up and pacing work with Max parallel rows (Rows tab); the WebFlow transactions with their limits are in the report.", FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = Palette.Brush("#6F87A1") });
        stack.Children.Add(message);
        Content = stack;
    }
}
