using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using LoadTestingTool.UI;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

/// <summary>A failed picture check in the Overview: its pictures open from buttons, also when the row has more failed checks than its text names.</summary>
public class OverviewPictureButtonsTests
{
    [AvaloniaFact]
    public async Task The_pictures_of_a_failed_check_have_buttons_and_the_text_stays_short()
    {
        var root = Path.Combine(Path.GetTempPath(), "ovp_" + Guid.NewGuid().ToString("N")[..8]); var suite = Path.Combine(root, "Suites", "Demo"); Directory.CreateDirectory(suite);
        using (var dir = new TempDir()) File.Copy(Samples.CreateLarge(dir, rows: 3), Path.Combine(suite, "Workbook.xlsx"));
        File.WriteAllText(Path.Combine(root, "appsettings.json"), "{\"InstancesRoot\":\"Suites\",\"WorkbookName\":\"Workbook.xlsx\"}");
        string File_(string name) { var path = Path.Combine(suite, name); File.WriteAllText(path, "x"); return path; }
        var now = File_("case-type-20261229-151200-123-ab12.actual.png"); var diff = File_("logo-20261229-151200-456-cd34.diff.png"); var saved = File_("case-type.png");
        var previous = Directory.GetCurrentDirectory();
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        try
        {
            Directory.SetCurrentDirectory(root);
            var dashboard = new MainWindow(); var type = typeof(MainWindow);
            var editor = (DataEditorWindow)type.GetMethod("CreateStandaloneEditor", flags)!.Invoke(dashboard, null)!; editor.Width = 1500; editor.Height = 1300; editor.Show();
            var tabs = ((DockPanel)editor.FindControl<Border>("RightHost")!.Child!).Children.OfType<TabControl>().Single();
            await editor.Shell.LoadAsync(editor.Shell.Instances[0]); editor.Shell.SelectedNode = editor.Shell.Instances[0];
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var selected = (InstanceInfo)type.GetField("_selectedInstance", flags)!.GetValue(dashboard)!;
            selected.Requests.Clear(); selected.Assertions.Clear();
            selected.Requests.Add(new DashboardRequest("Browser1", "Browser", "Case", "R1", "pt", "FAIL", 900, "Assertion", ""));
            void Failed(string check, string message) => selected.Assertions.Add(new AssertionInfo { Testcase = "Case", Environment = "pt", DataId = "R1", StepName = "Browser1", ResponsePath = check, AssertionVerb = "check", Result = "FAIL", FailureMessage = message });
            Failed("case-type", $"Check failed: case-type. The picture 'case-type' is not shown: its element is hidden. See case-type.actual.png. (picture now: {now}) (saved picture: {saved}) (difference: {Path.Combine(suite, "gone.diff.png")})");
            Failed("b", "Check failed: b."); Failed("c", "Check failed: c.");
            Failed("logo", $"Check failed: logo. (difference: {diff})");                    // the fourth: the text says "+1 more"
            selected.Status = "Failed";
            type.GetMethod("RefreshDashboardDetails", flags)!.Invoke(dashboard, [true]); tabs.SelectedIndex = 1;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var buttons = tabs.GetVisualDescendants().OfType<Button>().Where(b => Equals(b.Tag, "open-file")).ToList();
            Assert.Equal([now, saved, diff], buttons.Select(b => (string)ToolTip.GetTip(b)!));
            string Label(Button b) => b.Content as string ?? string.Join("", b.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).Distinct());
            Assert.Equal(["Open picture now · case-type", "Open saved picture · case-type", "Open differences · logo"], buttons.Select(Label));
            var text = string.Join("|", tabs.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
            Assert.Contains("is hidden", text); Assert.DoesNotContain("(picture now:", text);
            if (Environment.GetEnvironmentVariable("OVERVIEW_PICTURE") is { } picture)
            {
                buttons[0].BringIntoView(); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                editor.CaptureRenderedFrame()!.Save(picture);
            }
            editor.Close();
        }
        finally { Directory.SetCurrentDirectory(previous); }
    }
}
