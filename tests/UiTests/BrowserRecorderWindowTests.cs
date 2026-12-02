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

    [AvaloniaFact]
    public void A_toolbar_check_can_take_its_value_from_a_request_column_and_a_pick_is_not_a_step()
    {
        var window = new BrowserRecorderWindow();
        window.Show();
        window.OnRecorded(new RecordedAction("expectvalue", new RecordedLocator("label", "Email"), "a@b.c"));
        window.OnRecorded(new RecordedAction("expectvisible", new RecordedLocator("role", "Go", "button")));
        window.OnRecorded(new RecordedAction("pick", new RecordedLocator("role", "Go", "button")));
        Assert.Equal(2, window.Actions.Count);   // the pick added nothing
        var columns = window.GetVisualDescendants().OfType<TextBox>().Where(t => (t.Tag as string) == "rec-column").ToList();
        Assert.Single(columns);                  // only the value check has a column box
        columns[0].Text = "email";
        columns[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Input.InputElement.LostFocusEvent));
        Assert.Contains("ToHaveValueAsync(Runtime.Text(\"email\"))", window.Code);
        window.Close();
    }
}
