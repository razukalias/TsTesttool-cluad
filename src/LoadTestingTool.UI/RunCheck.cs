using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LoadTestingTool.Execution;
using LoadTestingTool.UI.DataEditor;

namespace LoadTestingTool.UI;

/// <summary>What to do with too many rows for this PC.</summary>
public enum RowsChoice { Safe, KeepAll }

/// <summary>What to do with more visible browser windows than are useful at once.</summary>
public enum WindowsChoice { Queue, Headless, OneByOne, All }

public sealed record RunCheckChoice(RowsChoice Rows, WindowsChoice Windows, bool FromNowOnAutomatic);

/// <summary>
/// The run check before a run starts: it reads the testcases the run will start, measures this PC and, when the setting is Ask and the run needs a choice
/// (more rows at a time than the PC can take, or more browser windows than are useful), asks what to do. The answer goes to the runner as command-line choices for this run only.
/// </summary>
public static class RunCheck
{
    public static IReadOnlyList<string> SettingChoices { get; } = ["Ask before a heavy run", "Automatic (safe choice, logged)", "Off (no limit, no guard)"];
    private static readonly string[] Modes = ["ask", "auto", "off"];

    /// <summary>ask (default), auto or off; kept with the app's own settings of this PC.</summary>
    public static string Mode
    {
        get { var mode = (EditorSettings.Load().RunSafety ?? "ask").Trim().ToLowerInvariant(); return Modes.Contains(mode) ? mode : "ask"; }
        set { var settings = EditorSettings.Load(); var mode = Modes.Contains(value) ? value : "ask"; if (settings.RunSafety == mode) return; settings.RunSafety = mode; settings.Save(); }
    }

    public static int ModeIndex { get => Array.IndexOf(Modes, Mode); set => Mode = Modes[Math.Clamp(value, 0, Modes.Length - 1)]; }

    /// <summary>The value of an override already chosen for this run (the last one wins), or null.</summary>
    private static string? Value(IReadOnlyList<(string Name, string Value)> overrides, string name) => overrides.LastOrDefault(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>The run as the runner will start it (testcases, steps, environments, rows), checked against this PC. Null when it cannot be worked out (the runner then checks alone).</summary>
    public static SafetyAdvice? Plan(InstanceInfo item, IReadOnlyList<(string Name, string Value)> overrides, IReadOnlyList<string> environments, PcInfo? pc = null)
    {
        try
        {
            var workbook = new LoadTestingTool.Excel.WorkbookReader().Read(item.WorkbookPath);
            var selection = Value(overrides, "--testcases") ?? item.TestcaseSelection;
            var indexes = new LoadTestingTool.Validation.TestcaseSelectionParser().Parse(string.IsNullOrWhiteSpace(selection) ? "0" : selection, workbook.Testcases.Select(t => t.TestcaseIndex));
            var steps = Value(overrides, "--steps") ?? item.StepSelectionJson;
            var work = new LoadTestingTool.Validation.RunSelectionPlanner().Build(workbook, indexes, string.IsNullOrWhiteSpace(steps) ? null : steps, item.EnvironmentSelection, Value(overrides, "--environments-json") ?? item.EnvironmentSelectionJson, environments);
            var mode = Value(overrides, "--rows-execution-mode") ?? item.RowsExecutionMode;
            var sequential = mode.Equals("sequential", StringComparison.OrdinalIgnoreCase) || mode.Equals("loop", StringComparison.OrdinalIgnoreCase);
            var together = bool.TryParse(Value(overrides, "--scenarios-parallel"), out var parallel) ? parallel : item.RunEnvironmentsParallel;
            var planned = work.Select(x => new PlannedWork(x.Testcase.Testcase, x.Environment ?? string.Empty, x.Testcase.Steps,
                workbook.RequestData.Values.Count(r => r.TestcaseIndex == x.Testcase.TestcaseIndex), item.Iterations, item.MaxParallelRows, sequential)).ToList();
            return planned.Count == 0 ? null : RunSafety.Plan(planned, together, pc ?? PcMeter.Measure(), PcProfile.Load());
        }
        catch (Exception) { return null; }
    }

    /// <summary>What a choice means for the runner, for this run only.</summary>
    public static List<(string Name, string Value)> Overrides(SafetyAdvice advice, RunCheckChoice choice)
    {
        List<(string, string)> args = [("--safety", "auto")];
        if (advice.TooMany) args.Add(("--safe-rows", choice.Rows == RowsChoice.Safe ? advice.SafeRows.ToString(System.Globalization.CultureInfo.InvariantCulture) : "0"));
        if (advice.TooManyWindows(RunSafety.DefaultWindowLimit))
            switch (choice.Windows)
            {
                case WindowsChoice.Headless: args.Add(("--browser-window", "headless")); break;
                case WindowsChoice.OneByOne: args.Add(("--rows-execution-mode", "sequential")); args.Add(("--scenarios-parallel", "false")); break;
                case WindowsChoice.All: args.Add(("--window-limit", "0")); break;
            }
        return args;
    }

    /// <summary>Replaces the window (tests): gets the advice, returns the choice or null for Cancel.</summary>
    internal static Func<SafetyAdvice, Task<RunCheckChoice?>>? AskOverride { get; set; }

    /// <summary>Runs the check for a launch: the extra command-line choices, or null when the person cancelled the run.</summary>
    public static async Task<List<(string Name, string Value)>?> BeforeLaunchAsync(Window owner, InstanceInfo item, IReadOnlyList<(string Name, string Value)> overrides, IReadOnlyList<string> environments)
    {
        var mode = Mode;
        if (mode == "off") return [("--safety", "off")];
        if (mode == "auto") return [("--safety", "auto")];
        var rowsMode = Value(overrides, "--rows-execution-mode") ?? item.RowsExecutionMode;
        var oneRow = rowsMode.Equals("sequential", StringComparison.OrdinalIgnoreCase) || rowsMode.Equals("loop", StringComparison.OrdinalIgnoreCase) || item.MaxParallelRows <= 1;
        var together = bool.TryParse(Value(overrides, "--scenarios-parallel"), out var parallel) ? parallel : item.RunEnvironmentsParallel;
        if (oneRow && !together) return [("--safety", "auto")];   // one row at a time: nothing to ask, and the workbook need not be read
        var advice = await Task.Run(() => Plan(item, overrides, environments));
        if (advice is null || !advice.NeedsChoice(RunSafety.DefaultWindowLimit)) return [("--safety", "auto")];
        var choice = AskOverride is { } ask ? await ask(advice) : await new RunCheckWindow(advice).ShowDialog<RunCheckChoice?>(owner);
        if (choice is null) return null;
        if (choice.FromNowOnAutomatic) Mode = "auto";
        return Overrides(advice, choice);
    }
}

/// <summary>The question of the run check: rows for this PC and browser windows, the recommended answers chosen.</summary>
public sealed class RunCheckWindow : Window
{
    public RunCheckWindow(SafetyAdvice advice)
    {
        Title = "Run check"; SizeToContent = SizeToContent.WidthAndHeight; WindowStartupLocation = WindowStartupLocation.CenterOwner; CanResize = false; Background = Palette.Brush("#0B1626");
        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 10, MaxWidth = 560 };
        TextBlock Text(string text, double size = 13, bool bold = false, double opacity = 1) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, Opacity = opacity };
        panel.Children.Add(Text($"This PC: {advice.Pc}", 12, opacity: 0.75));

        var rowsSafe = new RadioButton { GroupName = "rows", IsChecked = true, Tag = "run-check-rows-safe", Content = $"Use {advice.SafeRows} rows at a time (recommended)" };
        var rowsKeep = new RadioButton { GroupName = "rows", Tag = "run-check-rows-keep", Content = $"Keep {advice.Wanted} anyway (the guard still holds new rows back if the PC gets full)" };
        if (advice.TooMany)
        {
            panel.Children.Add(Text($"⚠ This run wants {advice.Wanted} rows at a time with {advice.HeaviestStep} {RunSafety.Describe(advice.Heaviest)}, about {advice.MbPerRow:0} MB a row. Safe for this PC: {advice.SafeRows}.", 14, bold: true));
            panel.Children.Add(rowsSafe); panel.Children.Add(rowsKeep);
        }

        var limit = RunSafety.DefaultWindowLimit;
        var winQueue = new RadioButton { GroupName = "win", IsChecked = true, Tag = "run-check-win-queue", Content = $"Up to {limit} windows at a time, the other rows wait their turn (recommended)" };
        var winHeadless = new RadioButton { GroupName = "win", Tag = "run-check-win-headless", Content = "Run the browsers headless, in parallel (this run only, settings unchanged)" };
        var winOne = new RadioButton { GroupName = "win", Tag = "run-check-win-sequential", Content = "Run the rows one by one" };
        var winAll = new RadioButton { GroupName = "win", Tag = "run-check-win-all", Content = $"Open all {advice.VisibleWindows} windows" };
        if (advice.TooManyWindows(limit))
        {
            panel.Children.Add(Text($"⚠ {string.Join(", ", advice.VisibleSteps)} (Window = visible) would open {advice.VisibleWindows} browser windows at the same time.", 14, bold: true));
            panel.Children.Add(winQueue); panel.Children.Add(winHeadless); panel.Children.Add(winOne); panel.Children.Add(winAll);
        }
        if (advice.QueuedSteps.Count > 0)
            panel.Children.Add(Text($"{string.Join(", ", advice.QueuedSteps)} (Desktop or Step through) run one row at a time on their own; the other steps of the rows still run in parallel.", 12, opacity: 0.75));
        panel.Children.Add(Text("To change the rows for good: MaxParallelRows, Row execution mode and Testcase order in the instance's execution settings.", 11, opacity: 0.6));

        var remember = new CheckBox { IsChecked = true, Tag = "run-check-auto", Content = "From now on pick the recommended choice without asking (Run safety: Automatic)" };
        panel.Children.Add(remember);
        var start = new Button { Content = "Start run", Classes = { "accent" }, Tag = "run-check-start" };
        var cancel = new Button { Content = "Cancel", Tag = "run-check-cancel", Margin = new Thickness(0, 0, 8, 0) };
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, start } });
        start.Click += (_, _) => Close(new RunCheckChoice(
            rowsKeep.IsChecked == true ? RowsChoice.KeepAll : RowsChoice.Safe,
            winHeadless.IsChecked == true ? WindowsChoice.Headless : winOne.IsChecked == true ? WindowsChoice.OneByOne : winAll.IsChecked == true ? WindowsChoice.All : WindowsChoice.Queue,
            remember.IsChecked == true));
        cancel.Click += (_, _) => Close(null);
        Content = panel;
    }
}
