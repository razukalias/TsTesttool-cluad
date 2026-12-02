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

    [AvaloniaFact]
    public void Waits_and_pauses_are_added_by_hand_with_sensible_defaults()
    {
        var window = new BrowserRecorderWindow();
        window.Show();
        var kind = window.GetVisualDescendants().OfType<ComboBox>().First(c => (c.Tag as string) == "rec-check-kind");
        var value = window.GetVisualDescendants().OfType<TextBox>().First(t => (t.Tag as string) == "rec-check-value");
        var add = window.GetVisualDescendants().OfType<Button>().First(b => (b.Tag as string) == "rec-add-check");
        kind.SelectedIndex = 5; add.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));      // pause, nothing typed: 1000 ms
        kind.SelectedIndex = 4; add.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));      // network quiet: 5 s
        kind.SelectedIndex = 3; add.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));      // an address is required: nothing added
        value.Text = "/account"; add.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(["pause", "waitidle", "waiturl"], window.Actions.Select(a => a.Kind));
        Assert.Equal(["1000", "5", "/account"], window.Actions.Select(a => a.Value));
        Assert.Contains("Task.Delay(1000)", window.Code);
        window.Close();
    }
}
