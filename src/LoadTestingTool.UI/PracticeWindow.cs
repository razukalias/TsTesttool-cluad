using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;

namespace LoadTestingTool.UI;

/// <summary>The program the Desktop example drives (started with <c>--practice-window</c>): a name, a tick box, a list and Save, which shows what was saved. Nothing is stored.</summary>
public sealed class PracticeWindow : Window
{
    public const string Argument = "--practice-window";

    /// <summary>How to start it: this program with <see cref="Argument"/> (through dotnet when it was started that way).</summary>
    public static LoadTestingTool.MockServer.PracticeProgram Program
    {
        get
        {
            var path = Environment.ProcessPath ?? ProductNames.Editor + ".exe";
            var own = Path.Combine(AppContext.BaseDirectory, ProductNames.Editor + ".dll");
            return Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? new(path, $"\"{own}\" {Argument}") : new(path, Argument);
        }
    }

    public PracticeWindow()
    {
        Title = "Practice window"; Width = 420; SizeToContent = SizeToContent.Height; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        T Named<T>(T control, string id) where T : Control { control.Name = id; AutomationProperties.SetAutomationId(control, id); return control; }
        var name = Named(new TextBox { Watermark = "Customer name" }, "txtName");
        var gold = Named(new CheckBox { Content = "Gold customer" }, "chkGold");
        var city = Named(new ComboBox { ItemsSource = new[] { "Berlin", "Oslo", "Stockholm" }, SelectedIndex = 0, MinWidth = 160 }, "cboCity");
        var result = Named(new TextBlock { Text = "Nothing saved yet", TextWrapping = Avalonia.Media.TextWrapping.Wrap }, "lblResult");
        var save = Named(new Button { Content = "Save" }, "btnSave");
        save.Click += (_, _) => result.Text = string.IsNullOrWhiteSpace(name.Text) ? "Enter a name first" : $"Saved: {name.Text.Trim()}{(gold.IsChecked == true ? " (gold)" : "")}";
        Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 10,
            Children = { new TextBlock { Text = "A window to practise Desktop steps on. Nothing is stored." , Opacity = .7, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, name, gold, city, save, result }
        };
    }
}
