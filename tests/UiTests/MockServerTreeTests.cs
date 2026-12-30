using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using LoadTestingTool.MockServer;
using LoadTestingTool.UI;
using Xunit;

namespace UiTests;

/// <summary>The route list as collapsible groups (the folders of the routes folder), the group panel, and the server saved as files.</summary>
public class MockServerTreeTests
{
    private static MockServerWindow Open(TempDir dir)
    {
        var window = new MockServerWindow(Path.Combine(AppContext.BaseDirectory, "OmniTestEngine.Runner.dll"), dir.Combine("MockServers"));
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static void AddFramesetSite(MockServerWindow window) { window.Config.Routes.AddRange(MockFramesetSite.Routes()); window.SelectedItem = 0; Avalonia.Threading.Dispatcher.UIThread.RunJobs(); }

    [AvaloniaFact]
    public void Routes_with_a_common_folder_are_one_group_that_opens_and_closes()
    {
        using var dir = new TempDir();
        var window = Open(dir);
        AddFramesetSite(window);
        var groups = window.Rows.Where(r => r.Kind == 1).Select(r => r.GroupKey).ToList();
        Assert.Contains("/orders", groups); Assert.Contains("/framesite", groups); Assert.Contains("/framesite/center", groups);
        Assert.Contains("/framesite/card", groups);
        Assert.Contains(window.Rows, r => r.Kind == 1 && r.Text.Contains("card/header") == false && r.GroupKey == "/framesite/card" && r.Text.Contains("▾"));
        var before = window.Rows.Count;
        window.SelectGroup("/framesite");
        window.ToggleGroup("/framesite");   // a click on the group line closes it ...
        Assert.True(window.Rows.Count < before - 10);
        Assert.DoesNotContain(window.Rows, r => r.Kind == 1 && r.GroupKey == "/framesite/card");
        window.ToggleGroup("/framesite");   // ... and the next click on the same line opens it again
        Assert.Equal(before, window.Rows.Count);
    }

    [AvaloniaFact]
    public void Clicking_a_group_line_again_and_again_closes_and_opens_it()
    {
        using var dir = new TempDir();
        var window = Open(dir);   // the sample server: /health and the group /orders with two routes
        var all = window.Rows.Count;
        void Click()
        {
            var item = window.RouteList.GetVisualDescendants().OfType<ListBoxItem>().First(i => i.DataContext is MockServerWindow.RouteRow { Kind: 1 } r && r.GroupKey == "/orders");
            var at = Avalonia.VisualExtensions.TranslatePoint(item, new Avalonia.Point(item.Bounds.Width / 2, item.Bounds.Height / 2), window)!.Value;
            Avalonia.Headless.HeadlessWindowExtensions.MouseDown(window, at, Avalonia.Input.MouseButton.Left);
            Avalonia.Headless.HeadlessWindowExtensions.MouseUp(window, at, Avalonia.Input.MouseButton.Left);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
        Click(); Assert.Equal(all - 2, window.Rows.Count);   // closed (and selected: its panel shows)
        Assert.Equal("/orders", window.SelectedGroup);
        Click(); Assert.Equal(all, window.Rows.Count);       // the group was already selected: the second click opens it again
        Click(); Assert.Equal(all - 2, window.Rows.Count);
        Click(); Assert.Equal(all, window.Rows.Count);
    }

    [AvaloniaFact]
    public void A_group_is_enabled_or_deleted_as_a_whole()
    {
        using var dir = new TempDir();
        var window = Open(dir);
        AddFramesetSite(window);
        var total = window.Config.Routes.Count;
        window.SelectGroup("/framesite/card");
        var inGroup = window.Config.Routes.Count(r => r.Path.StartsWith("/framesite/card"));
        Assert.True(inGroup >= 4);
        Assert.True(window.IsGroupEnabledChecked);
        var panel = window.GetVisualDescendants().OfType<CheckBox>().First(c => Equals(c.Content, "Group enabled (every route in it)"));
        panel.IsChecked = false; Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.All(window.Config.Routes.Where(r => r.Path.StartsWith("/framesite/card")), r => Assert.False(r.Enabled));
        Assert.All(window.Config.Routes.Where(r => !r.Path.StartsWith("/framesite/card")), r => Assert.True(r.Enabled));
        Assert.Equal(total, window.Config.Routes.Count);
    }

    [AvaloniaFact]
    public void Saving_writes_the_settings_and_a_routes_folder_and_a_new_server_gets_its_own_folder()
    {
        using var dir = new TempDir();
        var window = Open(dir);
        AddFramesetSite(window);
        var error = window.SaveAsync().GetAwaiter().GetResult();
        Assert.Null(error);
        var file = Path.Combine(dir.Combine("MockServers"), "Mock server", "mockserver.json");
        Assert.True(File.Exists(file));
        Assert.True(File.Exists(Path.Combine(dir.Combine("MockServers"), "Mock server", "routes", "framesite", "top", "GET.html")));
        Assert.True(File.Exists(Path.Combine(dir.Combine("MockServers"), "Mock server", "routes", "orders", "{id}", "GET.json")));
        Assert.Equal(window.Config.Routes.Count, MockServerConfig.Load(file).Routes.Count);
    }

    [AvaloniaFact]
    public void A_payload_file_edited_on_disk_is_read_again_unless_there_are_unsaved_edits()
    {
        using var dir = new TempDir();
        var window = Open(dir);
        window.SaveAsync().GetAwaiter().GetResult();
        var health = Path.Combine(dir.Combine("MockServers"), "Mock server", "routes", "health", "GET.json");
        Assert.True(File.Exists(health));
        File.WriteAllText(health, "{\"status\":\"changed on disk\"}");
        window.ReloadFromDisk(false);
        Assert.Contains("changed on disk", window.Config.Routes.First(r => r.Path == "/health").Response.Body);
        window.SelectedItem = window.Config.Routes.FindIndex(r => r.Path == "/orders/{id}") + 1;
        var edit = window.GetVisualDescendants().OfType<TextBox>().First(t => t.Watermark == "/orders/{id}");
        edit.Text = "/orders/{id}/x"; Avalonia.Threading.Dispatcher.UIThread.RunJobs();   // an unsaved edit
        File.WriteAllText(health, "{\"status\":\"again\"}");
        window.ReloadFromDisk(false);
        Assert.DoesNotContain("again", window.Config.Routes.First(r => r.Path == "/health").Response.Body);   // kept, the person decides
        window.ReloadFromDisk(true);
        Assert.Contains("again", window.Config.Routes.First(r => r.Path == "/health").Response.Body);
    }

    [AvaloniaFact]
    public void The_body_box_says_which_file_the_body_is_saved_in()
    {
        using var dir = new TempDir();
        var window = Open(dir);
        window.SelectedItem = 1;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => (t.Text ?? "").Contains("routes/health/GET.json"));
    }
}
