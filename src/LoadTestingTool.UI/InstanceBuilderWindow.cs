using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using ClosedXML.Excel;
using System.Text.Json;

namespace LoadTestingTool.UI;

public sealed class InstanceBuilderWindow : Window
{
    private readonly TextBox _name = new() { Text = "DataEngine_" };
    private readonly string _defaultRoot;
    private readonly string _workbookName;
    private readonly ComboBox _template = new() { ItemsSource = new[] { LoadTestingTool.MockServer.SampleInstance.SimpleTemplateName, LoadTestingTool.MockServer.SampleInstance.TemplateName, LoadTestingTool.MockServer.SampleInstance.SharedBrowserTemplateName, LoadTestingTool.MockServer.SampleInstance.SmartTemplateName }, SelectedIndex = 0 };
    private readonly TextBox _message = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly Button _create;
    public string? CreatedFolder { get; private set; }

    /// <summary>The central settings file; the sample instance registers its SQLite connection profile there.</summary>
    public string? SettingsFile { get; set; }

    public InstanceBuilderWindow(string defaultRoot, string workbookName = "DataEngine.xlsx")
    {
        _defaultRoot = Path.GetFullPath(defaultRoot);
        _workbookName = Path.GetFileName(string.IsNullOrWhiteSpace(workbookName) ? "DataEngine.xlsx" : workbookName);
        Title = "Create DataEngine instance";
        Width = 900; Height = 680; MinWidth = 760; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var suffix = 1;
        while (Directory.Exists(Path.Combine(defaultRoot, _name.Text))) _name.Text = $"DataEngine_{suffix++}";
        _name.TextChanged += (_, _) =>
        {
            Validate();
        };
        _create = DashboardStyle.Action("Create instance", Create, "primary");
        var form = new StackPanel { Spacing = 12 };
        form.Children.Add(DashboardStyle.Text("Create DataEngine instance", 22, true));
        form.Children.Add(DashboardStyle.Text("Generate a valid workbook, folders, examples, and a README sheet. You can edit the generated instance in the guided editor afterward.", 12, false, DashboardStyle.Muted));
        form.Children.Add(Field("Instance name", _name));
        form.Children.Add(Field("Template", _template));
        var preview = new Border { Background = DashboardStyle.Panel, BorderBrush = DashboardStyle.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(14), Child = new StackPanel { Spacing = 8, Children =
        {
            DashboardStyle.Text("Generated structure", 14, true),
            DashboardStyle.Text(_workbookName, 12),
            DashboardStyle.Text("  config — testcase and step definitions", 12, false, DashboardStyle.Muted),
            DashboardStyle.Text("  request — data rows and step variables", 12, false, DashboardStyle.Muted),
            DashboardStyle.Text("  response — assertion columns and extraction", 12, false, DashboardStyle.Muted),
            DashboardStyle.Text("  README — examples, functions, verbs and rules", 12, false, DashboardStyle.Muted),
            DashboardStyle.Text("Folders: Templates, Queries, Scripts, Inputs, Artifacts, History, Logs, Results", 12, false, DashboardStyle.Muted)
        } } };
        form.Children.Add(preview);
        _message.Foreground = DashboardStyle.Red; form.Children.Add(_message);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { DashboardStyle.Action("Cancel", () => Close(null)), _create } };
        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Margin = new Thickness(24) };
        root.Children.Add(new ScrollViewer { Content = form }); Grid.SetRow(buttons, 1); root.Children.Add(buttons); Content = root;
        Validate();
    }

    private static Control Field(string label, Control control) => new StackPanel { Spacing = 5, Children = { DashboardStyle.Text(label, 12, false, DashboardStyle.Muted), control } };
    private void Validate()
    {
        var name = _name.Text?.Trim() ?? "";
        var validName = name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
        _message.Text = string.IsNullOrWhiteSpace(name) ? "Enter an instance name." : !validName ? "Instance name contains invalid filename characters." : "";
        _create.IsEnabled = string.IsNullOrWhiteSpace(_message.Text);
    }
    private void Create()
    {
        try
        {
            var name = _name.Text!.Trim();
            var folder = Path.GetFullPath(Path.Combine(_defaultRoot, name));
            if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) throw new InvalidOperationException("The target folder already exists and is not empty.");
            DataEditor.InstanceOperations.EnsureFolders(folder);
            if (_template.SelectedItem as string == LoadTestingTool.MockServer.SampleInstance.TemplateName)
                LoadTestingTool.MockServer.SampleInstance.Build(folder, _workbookName, settingsFile: SettingsFile);
            else if (_template.SelectedItem as string == LoadTestingTool.MockServer.SampleInstance.SmartTemplateName)
                LoadTestingTool.MockServer.SampleInstance.BuildSmartScenarios(folder, _workbookName);
            else if (_template.SelectedItem as string == LoadTestingTool.MockServer.SampleInstance.SharedBrowserTemplateName)
                LoadTestingTool.MockServer.SampleInstance.BuildSharedBrowser(folder, _workbookName);
            else
                LoadTestingTool.MockServer.SampleInstance.BuildSimple(folder, _workbookName);
            CreatedFolder = folder; Close();
            return;
        }
        catch (Exception ex) { _message.Text = $"Could not create instance: {ex.Message}"; _create.IsEnabled = false; }
    }
}
