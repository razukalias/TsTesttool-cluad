using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using LoadTestingTool.Execution;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

public class BrowserRecorderWindowTests
{
    [AvaloniaFact]
    public void Actions_list_with_code_and_can_be_edited()
    {
        var window = new BrowserRecorderWindow();
        window.Show();
        window.AddAction(new RecordedAction("goto", null, "https://a.test"));
        window.AddAction(new RecordedAction("click", new RecordedLocator("role", "Go", "button")));
        Assert.Equal(2, window.Actions.Count);
        Assert.Contains("GotoAsync", window.Code);
        var delete = window.GetVisualDescendants().OfType<Button>().First(b => (b.Tag as string) == "rec-delete");
        delete.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Single(window.Actions);
        Assert.NotNull(window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => (b.Tag as string) == "rec-start"));
        window.Close();
    }
}
