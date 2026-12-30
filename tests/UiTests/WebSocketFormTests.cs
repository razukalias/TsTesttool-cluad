using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using LoadTestingTool.MockServer;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

public class WebSocketFormTests
{
    [AvaloniaFact]
    public async Task The_form_shows_the_fields_of_the_kind_and_action()
    {
        using var dir = new TempDir();
        var path = StepExamples.Build(Path.Combine(dir.Path, "Live"), ["WebSocket"]);
        var window = DataEditorWindow.OpenEditOnly(path);
        window.Width = 1500; window.Height = 1000; window.Show();
        try
        {
            var shell = window.Shell;
            await shell.LoadAsync(shell.Instances[0]);
            shell.Instances[0].Editor!.ShowSteps = true;
            Assert.True(shell.Instances[0].Editor!.Problems.All(p => !p.IsError), string.Join("; ", shell.Instances[0].Editor!.Problems.Select(p => p.Message)));
            async Task<List<string>> Labels(int testcase, int step)
            {
                shell.SelectedNode = shell.Instances[0].Testcases[testcase].StepNodes[step];
                for (var i = 0; i < 10; i++) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); await Task.Delay(20); }
                return window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToList();
            }
            var plain = await Labels(0, 0);
            Assert.Contains("Sub-protocol", plain); Assert.DoesNotContain("Hub method to call", plain);
            var wait = await Labels(1, 2);
            if (Environment.GetEnvironmentVariable("SHOT") is { } shot) window.CaptureRenderedFrame()!.Save(shot);
            Assert.Contains("Wait for event", wait); Assert.Contains("Message must have", wait); Assert.DoesNotContain("Hub method to call", wait); Assert.DoesNotContain("Sub-protocol", wait);
            Assert.Contains("Hub method to call", await Labels(1, 0));
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("Program", 0, "PowerShell version", "Good exit codes", "Script (when there is no Template)")]
    [InlineData("FileServer", 0, "Make the folder when it is not there", "Local file", "Private key file")]
    [InlineData("FileServer", 1, "Delete it on the server afterwards", "Wait for the file (s)", "User")]
    [InlineData("Queue", 0, "Correlation id", "Headers", "Server")]
    [InlineData("Queue", 1, "Message must have", "Take it off the queue", "Read from")]
    public async Task The_new_step_types_show_the_fields_they_use(string type, int step, string first, string second, string hidden)
    {
        using var dir = new TempDir();
        var window = DataEditorWindow.OpenEditOnly(StepExamples.Build(Path.Combine(dir.Path, "New"), [type]));
        window.Width = 1500; window.Height = 1600; window.Show();
        try
        {
            var shell = window.Shell;
            await shell.LoadAsync(shell.Instances[0]);
            var editor = shell.Instances[0].Editor!; editor.ShowSteps = true;
            Assert.True(editor.Problems.All(p => !p.IsError), string.Join("; ", editor.Problems.Select(p => p.Message)));
            shell.SelectedNode = shell.Instances[0].Testcases[0].StepNodes[step];
            for (var i = 0; i < 10; i++) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); await Task.Delay(20); }
            if (Environment.GetEnvironmentVariable("SHOT") is { } shot) window.CaptureRenderedFrame()!.Save($"{shot}.{type}{step}.png");
            var labels = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToList();
            Assert.Contains(first, labels); Assert.Contains(second, labels); Assert.DoesNotContain(hidden, labels);
        }
        finally { window.Close(); }
    }
}
