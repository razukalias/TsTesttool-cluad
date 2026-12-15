using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LoadTestingTool.Execution.LocalAi;
using LoadTestingTool.UI.DataEditor;

namespace LoadTestingTool.UI;

/// <summary>
/// "Local AI…": whether the local AI helps on this PC (off by default), whether the runs keep examples, and "Train on my runs" per instance.
/// Everything runs on this PC; nothing is sent anywhere.
/// </summary>
public sealed class LocalAiWindow : Window
{
    private readonly IEnvironmentSettings? _settings;
    private readonly StackPanel _instances = new() { Spacing = 6, Tag = "local-ai-instances" };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, Opacity = .85, Tag = "local-ai-message" };

    public LocalAiWindow(IEnvironmentSettings? settings)
    {
        _settings = settings;
        Title = "Local AI"; Width = 720; Height = 640;
        var current = LocalAiSettings.Current;
        RadioButton Mode(string text, string tip, LocalAiMode mode, bool enabled = true)
        {
            var radio = new RadioButton { Content = text, GroupName = "local-ai-mode", IsChecked = current.Mode == mode, IsEnabled = enabled, Tag = "local-ai-" + mode };
            ToolTip.SetTip(radio, tip);
            radio.IsCheckedChanged += (_, _) => { if (radio.IsChecked == true) Save(s => s.Mode = mode); };
            return radio;
        }
        var keep = new CheckBox { Content = "Keep the choices of runs that went right as examples (in each instance's LocalAI folder)", IsChecked = current.KeepExamples, Tag = "local-ai-keep" };
        keep.IsCheckedChanged += (_, _) => Save(s => s.KeepExamples = keep.IsChecked == true);
        var train = new Button { Content = "Train on my runs", Classes = { "primary" }, Tag = "local-ai-train" };
        ToolTip.SetTip(train, "Teaches the classifier of every instance below from its own examples; takes seconds. The model is a small file in the instance's LocalAI folder.");
        train.Click += (_, _) => Train();
        var close = new Button { Content = "Close" }; close.Click += (_, _) => Close();
        var help = LoadTestingTool.UI.Manual.ManualHelp.IconButton(() => this, () => "local-ai", "Open the manual: Local AI");
        var head = new DockPanel { Children = { new TextBlock { Text = "Local AI", FontSize = 20, FontWeight = FontWeight.SemiBold } } };
        DockPanel.SetDock(help, Dock.Right); head.Children.Insert(0, help);
        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 10,
                Children =
                {
                    head,
                    new TextBlock { Text = "A small model on this PC that helps link the values of a hybrid load or WebFlow step: when a page holds the value at several places, it picks the one most like the browser's value and place. Every pick is still checked. Nothing is sent anywhere.", TextWrapping = TextWrapping.Wrap, Opacity = .85 },
                    new Border { Classes = { "card" }, Child = new StackPanel { Spacing = 6, Children =
                    {
                        new TextBlock { Text = "On this PC", Classes = { "section" } },
                        Mode("Off", "The tool works as without it: patterns, the same place, checks.", LocalAiMode.Off),
                        Mode("Smart linking", "The classifier picks among several candidates for a value; the row says \"chosen by the local AI\".", LocalAiMode.Linking),
                        Mode("Smart linking + explanations (comes later)", "Also explains failed requests in words; not built yet.", LocalAiMode.LinkingAndExplanations, enabled: false),
                        keep,
                    } } },
                    new Border { Classes = { "card" }, Child = new StackPanel { Spacing = 8, Children =
                    {
                        new DockPanel { Children = { new TextBlock { Text = "What it has learned", Classes = { "section" }, VerticalAlignment = VerticalAlignment.Center } } },
                        _instances,
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { train } },
                    } } },
                    _message,
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { close } },
                },
            },
        };
        ShowInstances();
    }

    private void Save(Action<LocalAiSettings> change)
    {
        var settings = LocalAiSettings.Current;
        var copy = new LocalAiSettings { Mode = settings.Mode, KeepExamples = settings.KeepExamples };
        change(copy);
        try { copy.Save(); _message.Text = copy.Mode == LocalAiMode.Off ? "Off: the tool works as without it." : "On for the next runs on this PC."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _message.Text = "Could not save: " + ex.Message; }
    }

    private IEnumerable<string> InstanceFolders() =>
        _settings is { InstancesRoot: { Length: > 0 } root } && Directory.Exists(root) ? Directory.GetDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase) : [];

    private void ShowInstances()
    {
        _instances.Children.Clear();
        foreach (var folder in InstanceFolders())
        {
            var examples = File.Exists(LinkClassifier.ExamplesPath(folder)) ? File.ReadLines(LinkClassifier.ExamplesPath(folder)).Count() : 0;
            var trained = LinkClassifier.For(folder).TrainedOn;
            if (examples == 0 && trained == 0) continue;
            _instances.Children.Add(new TextBlock { Text = $"{Path.GetFileName(folder)}: {examples} example(s), " + (trained > 0 ? $"trained on {trained}" : "not trained yet (starting weights)"), Tag = "local-ai-instance" });
        }
        if (_instances.Children.Count == 0)
            _instances.Children.Add(new TextBlock { Text = "No examples yet. With Smart linking on, runs where a value had several candidates and that went right add examples.", TextWrapping = TextWrapping.Wrap, Opacity = .75 });
    }

    private void Train()
    {
        var lines = new List<string>();
        foreach (var folder in InstanceFolders().Where(f => File.Exists(LinkClassifier.ExamplesPath(f))))
        {
            var (count, right) = LinkClassifier.TrainInstance(folder);
            lines.Add($"{Path.GetFileName(folder)}: trained on {count} example(s); it now picks {right} of them right.");
        }
        _message.Text = lines.Count == 0 ? "Nothing to train on yet." : string.Join("\n", lines);
        ShowInstances();
    }
}
