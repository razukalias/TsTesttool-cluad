using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace LoadTestingTool.UI.CentralRerun;

/// <summary>Tools ▾ › Re-run rules…: the user's defaults for which steps a failed row runs again and with which data. Saved per user; every row can still be changed by hand.</summary>
public sealed class RerunRulesWindow : Window
{
    private readonly ComboBox _failed = Box("failed-rule", "Old data (same values as the failed run)", "Fresh data (new values)");
    private readonly ComboBox _after = Box("after-rule", "Fresh data", "Old data", "Do not run");
    private readonly ComboBox _before = Box("before-rule", "Do not run — old values are put back", "Run with old data", "Run with fresh data");
    private readonly ComboBox _unknown = Box("unknown-rule", "Run every step with fresh data", "Run every step with old data");
    private readonly TextBlock _status = new() { FontSize = 12, Opacity = 0.85, TextWrapping = TextWrapping.Wrap };

    public RerunRulesWindow()
    {
        Title = "Re-run rules"; Width = 640; Height = 520; MinWidth = 520; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Palette.Brush("#0B1626");
        Fill(RerunRules.Current);
        var save = new Button { Content = "Save", Classes = { "primary" }, MinHeight = 34, MinWidth = 90, Tag = "rules-save" };
        var defaults = new Button { Content = "Use the defaults", MinHeight = 34, Tag = "rules-defaults" };
        var close = new Button { Content = "Close", MinHeight = 34 };
        save.Click += (_, _) => { Read().Save(); _status.Text = "Saved. The Re-run center and the Re-run… window use these choices from now on."; };
        defaults.Click += (_, _) => { Fill(RerunRules.Defaults); _status.Text = "Defaults shown — press Save to keep them."; };
        close.Click += (_, _) => Close();
        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(20) };
        panel.Children.Add(DashboardStyle.Text("When a failed row runs again", 18, true, DashboardStyle.Brush("#E3EDF9")));
        panel.Children.Add(Note("These are the starting choices for every failed row. The first failed step of a row splits its steps into before, the failed step itself, and after. You can still change each step of each row by hand."));
        Add(panel, "The step that failed", _failed, "Old data runs it again with exactly the values it had (best for reproducing the failure).");
        Add(panel, "Steps after the failed step", _after, "They never ran properly, so fresh values are usually right.");
        Add(panel, "Steps before the failed step", _before, "Not run: their old values are put back so the later steps still see them.");
        Add(panel, "A row where the failed step is unknown", _unknown, "For example when the history has no step results.");
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { save, defaults, close } });
        panel.Children.Add(_status);
        Content = new ScrollViewer { Content = panel };
    }

    private void Fill(RerunRules rules)
    {
        _failed.SelectedIndex = (int)rules.FailedStep; _after.SelectedIndex = (int)rules.After;
        _before.SelectedIndex = (int)rules.Before; _unknown.SelectedIndex = (int)rules.Unknown;
    }

    private RerunRules Read() => new((FailedStepRule)_failed.SelectedIndex, (AfterStepsRule)_after.SelectedIndex, (BeforeStepsRule)_before.SelectedIndex, (UnknownStepRule)_unknown.SelectedIndex);

    private static ComboBox Box(string tag, params string[] choices)
    {
        var box = new ComboBox { Tag = tag, MinWidth = 380, MinHeight = 32 };
        foreach (var c in choices) box.Items.Add(c);
        return box;
    }

    private static TextBlock Note(string text) { var n = DashboardStyle.Text(text, 12, false, DashboardStyle.Muted); n.TextWrapping = TextWrapping.Wrap; return n; }

    private static void Add(StackPanel panel, string title, ComboBox box, string help)
    {
        panel.Children.Add(DashboardStyle.Text(title, 13, true, DashboardStyle.Brush("#72B7FF")));
        panel.Children.Add(box);
        panel.Children.Add(Note(help));
    }
}
