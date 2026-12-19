using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using LoadTestingTool.Execution.LocalAi;
using Xunit;

namespace UiTests;

public class LocalAiWindowTests
{
    [AvaloniaFact]
    public void The_window_turns_the_local_ai_on_and_off_and_trains_on_the_instances_examples()
    {
        using var dir = new TempDir();
        var old = LocalAiSettings.FilePath;
        LocalAiSettings.FilePath = Path.Combine(dir.Path, "local-ai.json");
        try
        {
            var instance = Path.Combine(dir.Path, "Instances", "Cases");
            Directory.CreateDirectory(instance);
            LinkClassifier.Keep(instance, Enumerable.Range(0, 5).Select(i => new LinkExample { Name = "id", Right = "a" + i, Candidates = [new LinkCandidate { Value = "a" + i, F = [1, 1, 1, 1, 1, 1, 1] }, new LinkCandidate { Value = "b" + i, F = [0, 0, 1, 1, 0.1, 0.1, 0] }] }));
            var window = new LoadTestingTool.UI.LocalAiWindow(new InstancesOnly(Path.Combine(dir.Path, "Instances")));
            window.Show();
            T Find<T>(string tag) where T : Control => window.GetVisualDescendants().OfType<T>().First(c => Equals(c.Tag, tag));
            Assert.True(Find<RadioButton>("local-ai-Off").IsChecked);
            Assert.True(Find<RadioButton>("local-ai-LinkingAndExplanations").IsEnabled);
            Find<RadioButton>("local-ai-Linking").IsChecked = true;
            Assert.Equal(LocalAiMode.Linking, LocalAiSettings.Current.Mode);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Cases: 5 example(s), not trained yet (starting weights)");
            Find<Button>("local-ai-train").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("Cases: trained on 5 example(s); it now picks 5 of them right.", Find<TextBlock>("local-ai-message").Text);
            Assert.True(File.Exists(LinkClassifier.ModelPath(instance)));
            Find<RadioButton>("local-ai-Off").IsChecked = true;
            Assert.Equal(LocalAiMode.Off, LocalAiSettings.Current.Mode);
            // the model's address: a public one is refused and the old one stays
            Assert.Equal("http://localhost:11434/v1", Find<TextBox>("local-ai-address").Text);
            Find<TextBox>("local-ai-address").Text = "https://api.openai.com/v1";
            Find<TextBox>("local-ai-address").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Input.InputElement.LostFocusEvent));
            Assert.StartsWith("Not saved:", Find<TextBlock>("local-ai-message").Text);
            Assert.Equal("http://localhost:11434/v1", LocalAiSettings.Current.ModelAddress);
            Find<TextBox>("local-ai-address").Text = "http://192.168.1.20:11434/v1";
            Find<TextBox>("local-ai-model").Text = "phi4-mini:3.8b";
            Find<TextBox>("local-ai-model").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Input.InputElement.LostFocusEvent));
            Assert.Equal("http://192.168.1.20:11434/v1", LocalAiSettings.Current.ModelAddress);
            Assert.Equal("phi4-mini:3.8b", LocalAiSettings.Current.ModelName);
            Find<CheckBox>("local-ai-learn-noise").IsChecked = false;
            Assert.False(LocalAiSettings.Current.LearnNoise);
            Find<RadioButton>("local-ai-LinkingAndExplanations").IsChecked = true;
            Assert.True(LocalAiSettings.Current.Explanations);
            window.Close();
        }
        finally { LocalAiSettings.FilePath = old; }
    }

    private sealed class InstancesOnly(string root) : LoadTestingTool.UI.DataEditor.IEnvironmentSettings
    {
        public string InstancesRoot => root;
        public IReadOnlyList<string> Environments => [];
        public IReadOnlyList<string> GetSelection(string instanceName) => [];
        public bool RunParallel => false;
        public string? SaveSelections(IReadOnlyDictionary<string, IReadOnlyList<string>> selections) => null;
        public string? SaveRunSelection(string instanceName, string testcases, string stepsJson) => null;
        public (string Testcases, string Steps) GetRunSelection(string instanceName) => (string.Empty, string.Empty);
        public string WorkbookName => "workbook.xlsx";
        public string? RegisterInstance(string name, string? copyFrom) => null;
        public string? SaveRunParallel(bool value) => null;
    }
}
