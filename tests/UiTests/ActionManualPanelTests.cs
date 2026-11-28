using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace UiTests;

// One pending manual action is one card, even when the panel's filter lists are filled while it builds.
public class ActionManualPanelTests
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    [AvaloniaFact]
    public void A_single_pending_action_shows_one_card()
    {
        var type = typeof(LoadTestingTool.UI.MainWindow);
        var dashboard = new LoadTestingTool.UI.MainWindow();
        var infoType = type.Assembly.GetType("LoadTestingTool.UI.InstanceInfo")!;
        var actionType = type.Assembly.GetType("LoadTestingTool.UI.ActionManualInfo")!;
        var instance = Activator.CreateInstance(infoType, nonPublic: true)!;
        var action = Activator.CreateInstance(actionType, nonPublic: true)!;
        void Set(string name, object value) => actionType.GetProperty(name)!.SetValue(action, value);
        Set("RequestId", "MANUAL-1"); Set("Testcase", "HttpFlow"); Set("DataId", "HTTP001"); Set("StepName", "FetchUser"); Set("Environment", "staging"); Set("ManualInfo", "test"); Set("TimeoutMinutes", 1);
        ((System.Collections.IList)infoType.GetProperty("ManualActions")!.GetValue(instance)!).Add(action);
        type.GetField("_selectedInstance", Flags)!.SetValue(dashboard, instance);

        type.GetMethod("RefreshActionManualPanel", Flags)!.Invoke(dashboard, null);

        var items = (StackPanel)type.GetField("_manualItems", Flags)!.GetValue(dashboard)!;
        Assert.Single(items.Children);
    }

    [AvaloniaFact]
    public void A_manual_step_in_a_loop_shows_each_new_ask_after_the_previous_one_is_answered()
    {
        var type = typeof(LoadTestingTool.UI.MainWindow);
        var dashboard = new LoadTestingTool.UI.MainWindow();
        var infoType = type.Assembly.GetType("LoadTestingTool.UI.InstanceInfo")!;
        var actionType = type.Assembly.GetType("LoadTestingTool.UI.ActionManualInfo")!;
        var instance = Activator.CreateInstance(infoType, nonPublic: true)!;
        type.GetField("_selectedInstance", Flags)!.SetValue(dashboard, instance);
        var apply = type.GetMethod("ApplyEvent", Flags)!;
        var actions = (System.Collections.IList)infoType.GetProperty("ManualActions")!.GetValue(instance)!;
        var items = (StackPanel)type.GetField("_manualItems", Flags)!.GetValue(dashboard)!;
        void Pending(string id, string text) => apply.Invoke(dashboard, [instance, System.Text.Json.JsonDocument.Parse(
            $"{{\"eventType\":\"actionmanual-pending\",\"requestId\":\"{id}\",\"testcaseIndex\":1,\"testcase\":\"T\",\"dataId\":\"D1\",\"stepName\":\"Ask\",\"environment\":\"\",\"manualInfo\":\"{text}\",\"timeoutMinutes\":5,\"controlFolder\":\"/tmp\"}}").RootElement]);
        void Answer(string id) => actionType.GetProperty("Status")!.SetValue(actions.Cast<object>().First(a => (string)actionType.GetProperty("RequestId")!.GetValue(a)! == id), "Passed");

        Pending("R1", "round 1"); Assert.Single(items.Children);
        Answer("R1");
        Pending("R2", "round 2");
        Assert.Single(items.Children);                       // round 2 is shown, round 1 (answered) is gone
        Assert.Equal("R2", (string)actionType.GetProperty("RequestId")!.GetValue(actions.Cast<object>().Single(a => (string)actionType.GetProperty("Status")!.GetValue(a)! == "Pending"))!);
        Pending("R3", "round 3");                            // an ask that arrives while another waits (asynchronous step): both show
        Assert.Equal(2, items.Children.Count);
    }
}
