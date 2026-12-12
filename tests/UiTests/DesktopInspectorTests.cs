using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LoadTestingTool.Execution.Desktop;
using LoadTestingTool.UI;
using Xunit;

namespace UiTests;

public class DesktopInspectorTests
{
    private sealed class El(string type, string name = "", string id = "", DesktopBounds? place = null) : DesktopElement
    {
        public List<El> Kids = [];
        public override string Name => name; public override string AutomationId => id; public override string ClassName => ""; public override string ControlType => type;
        public override string Text => name; public override bool Enabled => true; public override bool Visible => true; public override bool? Checked => null; public override DesktopBounds? Bounds => place;
        public override IReadOnlyList<string> Patterns => type == "Button" ? ["Invoke"] : ["Value"];
        public override void Click() { } public override void MouseClick() { } public override void DoubleClick() { } public override void RightClick() { } public override void Focus() { }
        public override void SetText(string t) { } public override void Type(string t) { } public override void Select(string i) { } public override void SetChecked(bool on) { }
        public override IReadOnlyList<DesktopElement> Children() => Kids;
        public override IReadOnlyList<DesktopElement> FindAll(DesktopSelector s) => All().Where(e => s.Matches(e.AutomationId, e.Name, e.ClassName, e.ControlType)).Cast<DesktopElement>().ToList();
        public IEnumerable<El> All() { foreach (var k in Kids) { yield return k; foreach (var d in k.All()) yield return d; } }
        public override byte[]? Capture() => null;
    }

    private sealed class Win(El root) : DesktopWindow
    {
        public override string Title => "Sign in"; public override string Name => Title; public override string AutomationId => ""; public override string ClassName => "WindowsForms10.Window.8"; public override string ControlType => "Window";
        public override string Text => Title; public override bool Enabled => true; public override bool Visible => true; public override bool? Checked => null;
        public override void Click() { } public override void MouseClick() { } public override void DoubleClick() { } public override void RightClick() { } public override void Focus() { }
        public override void SetText(string t) { } public override void Type(string t) { } public override void Select(string i) { } public override void SetChecked(bool on) { }
        public override void Close() { } public override void BringToFront() { } public override void SetBounds(int x, int y, int w, int h) { }
        public override IReadOnlyList<DesktopElement> FindAll(DesktopSelector s) => root.FindAll(s);
        public override IReadOnlyList<DesktopElement> Children() => root.Children();
        public override byte[]? Capture() => null;
    }

    private sealed class Driver(Win w) : IDesktopDriver
    {
        public DesktopProcess Launch(string path, string arguments, string workingDirectory) => throw new NotSupportedException();
        public IReadOnlyList<DesktopWindow> Windows() => [w];
        public byte[]? CaptureScreen() => null;
        public void Dispose() { }
    }

    [AvaloniaFact]
    public void The_inspector_shows_the_kind_of_program_its_controls_and_builds_tests_and_saves_a_selector()
    {
        using var dir = new TempDir(); Directory.CreateDirectory(dir.Path);
        var root = new El("Pane");
        root.Kids.Add(new El("Text", "User name:", place: new(10, 10, 80, 20)));
        var user = new El("Edit", "", "", new(100, 10, 200, 20)); root.Kids.Add(user);
        root.Kids.Add(new El("Button", "OK", "btnOk"));
        root.Kids.Add(new El("Button", "OK"));
        var window = new DesktopInspectorWindow(() => new Driver(new Win(root)), dir.Path); window.Show();
        Dispatcher.UIThread.RunJobs();
        T Find<T>(string tag) where T : Control => window.GetVisualDescendants().OfType<T>().First(c => Equals(c.Tag, tag));
        Assert.Contains("WinForms", Find<TextBlock>("inspector-app").Text);
        Assert.Contains("4 control(s)", Find<TextBlock>("inspector-app").Text);
        window.Select(user);
        Assert.False(Find<CheckBox>("inspector-use-label").IsChecked);
        Find<CheckBox>("inspector-use-label").IsChecked = true;
        Assert.Equal("type=Edit; label=User name", Find<TextBox>("inspector-selector").Text);
        Assert.Contains("finds 1 control ✓", Find<TextBlock>("inspector-result").Text);
        window.Select(root.Kids[3]);
        Assert.Equal("type=Button; name=OK; index=1", Find<TextBox>("inspector-selector").Text);
        Find<TextBox>("inspector-screen").Text = "Login"; Find<TextBox>("inspector-control").Text = "OK";
        window.SaveToScreen();
        Assert.Contains("@Login.OK", Find<TextBlock>("inspector-result").Text);
        Assert.Equal("type=Button; name=OK; index=1", DesktopScreens.Load(dir.Path).Controls("Login")["OK"]);
        Assert.Equal("Sign in", DesktopScreens.Load(dir.Path).WindowOf("Login"));
        window.Close();
    }
}
