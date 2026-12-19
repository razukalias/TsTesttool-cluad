using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using LoadTestingTool.Execution;
using LoadTestingTool.Execution.LocalAi;
using LoadTestingTool.UI;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

public class RecordingAdviceTests
{
    [AvaloniaFact]
    public async Task After_a_recording_the_window_suggests_checks_and_a_sturdier_locator_and_Use_applies_them()
    {
        using var dir = new TempDir();
        var old = LocalAiSettings.FilePath;
        LocalAiSettings.FilePath = Path.Combine(dir.Path, "local-ai.json");   // the language model off: the rules' suggestions
        try
        {
            var window = new BrowserRecorderWindow();
            window.Show();
            window.AddAction(new RecordedAction("goto", null, "https://site/asp/start.asp"));
            var weak = new RecordedLocator("css", "td:nth-of-type(3) > input");
            window.AddAction(new RecordedAction("fill", weak, "anna", Choices: [new(weak, "position in the page (CSS path)", 1), new(new RecordedLocator("label", "Handläggare"), "label \"Handläggare\"", 1)]));
            window.AddAction(new RecordedAction("click", new RecordedLocator("role", "Spara", "button")));
            await window.ShowAdviceAsync(
                new RecordedPage("https://site/asp/sub.asp", "Underärende", "Meny\nUnderärendet är sparat\nStatus: Öppen"),
                new RecordedPage("https://site/asp/start.asp", "Ärenden", "Meny"));
            T Find<T>(string tag) where T : Control => window.GetVisualDescendants().OfType<T>().First(c => Equals(c.Tag, tag));
            Assert.True(Find<StackPanel>("rec-advice").IsVisible);
            Assert.StartsWith("Suggested checks (", Find<TextBlock>("rec-advice-checks-head").Text);
            Find<Button>("rec-advice-check-seetext-Underärendet är sparat").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Contains(window.Actions, a => a.Kind == "seetext" && a.Value == "Underärendet är sparat");
            Find<Button>("rec-advice-locator-1").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("label", window.Actions[1].Locator!.Strategy);
            Assert.Contains("GetByLabel(\"Handläggare\"", window.Code);
            window.Close();
        }
        finally { LocalAiSettings.FilePath = old; }
    }

    [AvaloniaFact]
    public void Why_rows_failed_explains_failed_checks_with_expected_and_found()
    {
        static DashboardRequest Failed(string row) => new("Cases", "Browser", "Case", row, "staging", "FAIL", 1200, "Assertion", "");
        var assertions = new[] { "D1", "D2" }.Select(row => new AssertionInfo { Testcase = "Case", DataId = row, StepName = "Cases", ResponsePath = "Status", ExpectedValue = "Öppen", ActualValue = "Väntar", Result = "FAIL", Environment = "staging" }).ToList();
        var panel = MainWindow.WhyRowsFailed([Failed("D1"), Failed("D2")], assertions)!;
        var window = new Window { Content = new ScrollViewer { Content = panel }, Width = 900, Height = 420 };
        window.Show();
        var texts = panel.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("2 rows  ·  Cases  ·  check Status", texts);
        Assert.Contains("the page showed another value than the check expects", texts);
        Assert.Contains("expected \"Öppen\"  ·  found \"Väntar\"", texts);
        window.Close();
    }
}
