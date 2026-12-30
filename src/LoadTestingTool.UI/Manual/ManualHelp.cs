using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace LoadTestingTool.UI.Manual;

/// <summary>
/// The round ? icon on top of every window: one click opens the manual at the part that explains that window, and at the part for the tab you are on.
/// One place maps windows (and their tabs) to manual pages, so a new window only needs a line here.
/// </summary>
public static class ManualHelp
{
    /// <summary>Window class name → manual target (<c>page</c> or <c>page#heading</c>).</summary>
    public static readonly IReadOnlyDictionary<string, string> Windows = new Dictionary<string, string>
    {
        ["MainWindow"] = "dashboard",
        ["DataEditorWindow"] = "data-editor",
        ["MockServerWindow"] = "mock-server",
        ["MockRouteWizardWindow"] = "mock-server#9-the-route-wizard",
        ["MockTableWindow"] = "mock-server#8-the-databases-tab",
        ["TemplateEditorWindow"] = "template-editor",
        ["AuthenticationWindow"] = "authentication",
        ["ImportWindow"] = "dialogs#import-rows-or-columns",
        ["AddColumnsWindow"] = "dialogs#template-and-response-add-columns",
        ["ConditionBuilderWindow"] = "dialogs#condition-builder",
        ["RerunWindow"] = "rerun",
        ["CentralRerunWindow"] = "rerun",
        ["HistoryLogsWindow"] = "history-reports-and-storage#choosing-what-is-kept-history-logs",
        ["HistoryWorkspaceWindow"] = "more-windows#history-explorer",
        ["HistoryComparisonWindow"] = "more-windows#history-comparison",
        ["StorageCleanupWindow"] = "more-windows#storage-cleanup",
        ["BackupsWindow"] = "more-windows#backups",
        ["InstanceBuilderWindow"] = "instances",
        ["SuiteTidyWindow"] = "instances#tidy-up-names-and-folders",
        ["ExampleInstancesWindow"] = "instances#example-suites",
        ["StepDetailsWindow"] = "running-and-results",
        ["TestcaseWizardWindow"] = "data-editor#the-tree",
        ["WsdlImportWindow"] = "more-windows#wsdl-import",
        ["ScriptPartWindow"] = "more-windows#script-part-a-script-inside-a-cell",
        ["ScriptTemplateWindow"] = "more-windows#script-template",
        ["ScriptVariableWindow"] = "more-windows#add-variable-to-the-script",
        ["SpreadsheetPreviewWindow"] = "request-and-response-sheets",
        ["ResponseValuePicker"] = "references-and-functions",
    };

    /// <summary>Per window, a tab header (start of its text) → manual target for that tab.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Tabs = new Dictionary<string, IReadOnlyDictionary<string, string>>
    {
        ["MainWindow"] = new Dictionary<string, string>
        {
            ["Overview"] = "dashboard#overview", ["Action Manual"] = "dashboard#action-manual", ["Run Summary"] = "dashboard#run-summary", ["Assertions"] = "dashboard#assertions",
            ["Bugs"] = "dashboard#bugs", ["Environments"] = "dashboard#environments", ["Artifacts"] = "dashboard#artifacts",
        },
        ["MockServerWindow"] = new Dictionary<string, string>
        {
            ["Routes"] = "mock-server#2-how-a-request-finds-its-route", ["Databases"] = "mock-server#8-the-databases-tab", ["Monitor"] = "mock-server#10-the-monitor-and-why-didnt-it-match",
        },
        ["AddColumnsWindow"] = new Dictionary<string, string>
        {
            ["Request"] = "dialogs#template-and-response-add-columns", ["Response header"] = "dialogs#template-and-response-add-columns", ["Response"] = "dialogs#template-and-response-add-columns",
        },
        ["HistoryWorkspaceWindow"] = new Dictionary<string, string>(),
    };

    /// <summary>The icon button itself, for places that want one in their own layout.</summary>
    public static Button IconButton(Func<Window?> owner, Func<string?> target, string tip = "Open the user manual at this part")
    {
        var button = new Button
        {
            Content = "?", Width = 22, Height = 22, Padding = new Thickness(0), MinHeight = 0, MinWidth = 0, CornerRadius = new CornerRadius(11), Background = Palette.Brush("#2B5C8F"), Foreground = Brushes.White,
            BorderThickness = new Thickness(0), FontSize = 13, FontWeight = FontWeight.Bold, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Tag = "manual-help", VerticalAlignment = VerticalAlignment.Center, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        ToolTip.SetTip(button, tip);
        Avalonia.Automation.AutomationProperties.SetName(button, "User manual");
        button.Click += (_, _) => ManualWindow.Open(owner(), target());
        return button;
    }

    /// <summary>The manual target for what the window shows now: its tab when it has one that is mapped, otherwise the window's page.</summary>
    public static string? TargetFor(Window window)
    {
        var name = window.GetType().Name;
        if (Tabs.TryGetValue(name, out var tabs) && tabs.Count > 0)
            foreach (var control in window.GetVisualDescendants().OfType<TabControl>().Where(t => t.IsEffectivelyVisible))
                if (control.SelectedItem is TabItem { Header: var header } && header?.ToString() is { Length: > 0 } text)
                {
                    var found = tabs.FirstOrDefault(p => text.StartsWith(p.Key, StringComparison.OrdinalIgnoreCase));
                    if (found.Key is not null) return found.Value;
                }
        return Windows.GetValueOrDefault(name);
    }

    private static bool _registered;

    /// <summary>Puts the icon bar on every window that has a manual page, once, when it opens.</summary>
    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => Install(window), RoutingStrategies.Direct);
    }

    internal static void Install(Window window)
    {
        if (!Windows.ContainsKey(window.GetType().Name) || window.Content is not Control content) return;
        if (content is DockPanel { Tag: "manual-bar-host" }) return;
        var button = IconButton(() => window, () => TargetFor(window));
        var help = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 4, Children =
        {
            new TextBlock { Text = "User manual", FontSize = 11, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center }, button,
        } };
        var line = new Panel { Children = { help } };
        if (window is DataEditor.DataEditorWindow) line.Children.Add(AppBrand.Label());   // the main window shows whose it is; the others only have the icon in their title bar
        var bar = new Border { Height = 28, Padding = new Thickness(10, 0, 8, 0), Child = line };
        window.Content = null;
        var host = new DockPanel { Tag = "manual-bar-host", LastChildFill = true };
        DockPanel.SetDock(bar, Dock.Top);
        host.Children.Add(bar);
        host.Children.Add(content);
        window.Content = host;
    }
}
