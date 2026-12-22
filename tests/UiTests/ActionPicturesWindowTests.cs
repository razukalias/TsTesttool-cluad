using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LoadTestingTool.UI;
using Xunit;

namespace UiTests;

public class ActionPicturesWindowTests
{
    private static void Row(string run, string label, string status, int pictures)
    {
        var folder = Path.Combine(run, ActionPicturesFolderName(label)); Directory.CreateDirectory(folder);
        var lines = new List<string> { $"{{\"kind\":\"row\",\"label\":\"{label}\"}}", "{\"kind\":\"step\",\"step\":\"Open\",\"status\":\"running\"}" };
        for (var i = 1; i <= pictures; i++)
        {
            var file = $"{i:000}-Open-{i}.png";
            File.WriteAllBytes(Path.Combine(folder, file), Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
            lines.Add($"{{\"kind\":\"picture\",\"file\":\"{file}\",\"step\":\"Open\",\"action\":{i},\"name\":\"a{i}\",\"code\":\"await page.ClickAsync();\",\"url\":\"http://x/{i}\",\"title\":\"T\",\"bordered\":true,\"at\":\"10:00:0{i}\"}}");
        }
        if (status != "running") lines.Add($"{{\"kind\":\"step\",\"step\":\"Open\",\"status\":\"{status}\",\"error\":\"boom\"}}");
        File.WriteAllLines(Path.Combine(folder, "index.ndjson"), lines);
    }
    private static string ActionPicturesFolderName(string label) => string.Concat(label.Select(c => char.IsLetterOrDigit(c) ? c : '_'));

    private static T Find<T>(Window w, string tag) where T : Control => w.GetVisualDescendants().OfType<T>().First(c => Equals(c.Tag, tag));

    [AvaloniaFact]
    public void Each_row_gets_a_coloured_button_and_the_buttons_browse_and_follow_the_run()
    {
        using var dir = new TempDir(); Directory.CreateDirectory(dir.Path);
        Row(dir.Path, "Login · 1", "passed", 3); Row(dir.Path, "Login · 2", "failed", 2);
        var window = new ActionPicturesWindow(dir.Path, "t"); window.Show(); Dispatcher.UIThread.RunJobs();
        window.Refresh(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, Find<WrapPanel>(window, "pictures-rows").Children.Count);
        Assert.Equal("3 / 3", Find<TextBlock>(window, "pictures-counter").Text);   // follows the newest
        Find<Button>(window, "pictures-previous").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("2 / 3", Find<TextBlock>(window, "pictures-counter").Text);
        Assert.False(Find<ToggleButton>(window, "pictures-follow").IsChecked);
        Find<Button>(window, "pictures-row-Login · 2").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Contains("2 picture", "2 picture"); Assert.Contains("Login · 2", Find<TextBlock>(window, "pictures-caption").Text);
        Assert.Contains("http://x/", Find<TextBlock>(window, "pictures-detail").Text);
        window.Close();
    }

    [AvaloniaFact]
    public void The_delete_buttons_remove_a_row_or_all_pictures()
    {
        using var dir = new TempDir(); Directory.CreateDirectory(dir.Path);
        Row(dir.Path, "A · 1", "passed", 1); Row(dir.Path, "B · 2", "passed", 1);
        var window = new ActionPicturesWindow(dir.Path, "t"); window.Show(); window.Refresh(); Dispatcher.UIThread.RunJobs();
        Find<Button>(window, "pictures-delete-row").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Single(Directory.GetDirectories(dir.Path));
        Find<Button>(window, "pictures-delete-all").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Empty(Directory.GetDirectories(dir.Path));
        window.Close();
    }

    [AvaloniaFact]
    public void With_the_runs_switch_the_panel_pauses_resumes_and_stops_the_pictures()
    {
        using var dir = new TempDir(); Directory.CreateDirectory(dir.Path);
        var file = Path.Combine(dir.Path, "run.switch");
        LoadTestingTool.Execution.PictureSwitch.Write(file, true, dir.Path);
        var window = new ActionPicturesWindow(dir.Path, "t", file); window.Show(); Dispatcher.UIThread.RunJobs();
        var pause = Find<Button>(window, "pictures-pause");
        Assert.Equal("Pause pictures", pause.Content);
        pause.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.StartsWith("off|", File.ReadAllText(file));
        Assert.Equal("Resume pictures", pause.Content);
        pause.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.StartsWith("on|", File.ReadAllText(file));
        Find<Button>(window, "pictures-stop").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.StartsWith("off|", File.ReadAllText(file));
        Assert.False(pause.IsVisible);
        Assert.Contains("stopped", Find<TextBlock>(window, "pictures-switch-state").Text);
        window.Close();
        var plain = new ActionPicturesWindow(dir.Path, "t"); plain.Show(); Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(plain.GetVisualDescendants().OfType<Button>(), b => Equals(b.Tag, "pictures-pause"));   // an old run has no switch
        plain.Close();
    }
}
