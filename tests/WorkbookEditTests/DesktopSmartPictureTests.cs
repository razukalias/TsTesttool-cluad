using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using LoadTestingTool.Execution.Desktop;
using Xunit;

namespace WorkbookEditTests;

/// <summary>ExpectImageAnywhere in a made-up program whose window draws its controls: a label, a field, a date and a button.</summary>
public class DesktopSmartPictureTests
{
    /// <summary>A window that paints its controls: a field is a light box with a dark bar as long as its text, a text a dark bar as long as itself, a button a coloured box.</summary>
    private sealed class PaintWin(string title) : DesktopWindow
    {
        public readonly SmartEl Root = new() { Kind = "Window" };
        public (byte R, byte G, byte B) ButtonColour = (30, 120, 220);
        public override string Title => title; public override string Name => title; public override string AutomationId => ""; public override string ClassName => "Win"; public override string ControlType => "Window";
        public override string Text => title; public override bool Enabled => true; public override bool Visible => true; public override bool? Checked => null;
        public override DesktopBounds? Bounds => new DesktopBounds(100, 50, 320, 220);
        public override void Click() { } public override void MouseClick() { } public override void DoubleClick() { } public override void RightClick() { } public override void Focus() { }
        public override void SetText(string t) { } public override void Type(string t) { } public override void Select(string i) { } public override void SetChecked(bool on) { }
        public override void Close() { } public override void BringToFront() { } public override void SetBounds(int x, int y, int w, int h) { }
        public override IReadOnlyList<DesktopElement> FindAll(DesktopSelector s) => Root.FindAll(s);
        public override IReadOnlyList<DesktopElement> Children() => Root.Kids;
        public override byte[]? Capture()
        {
            var (w, h) = (320, 220); var rgba = new byte[w * h * 4];
            for (var i = 0; i < w * h; i++) { rgba[i * 4] = 240; rgba[i * 4 + 1] = 240; rgba[i * 4 + 2] = 240; rgba[i * 4 + 3] = 255; }
            void Box(int x, int y, int bw, int bh, (byte, byte, byte) c)
            {
                for (var yy = Math.Max(0, y); yy < Math.Min(h, y + bh); yy++) for (var xx = Math.Max(0, x); xx < Math.Min(w, x + bw); xx++) { var o = (yy * w + xx) * 4; (rgba[o], rgba[o + 1], rgba[o + 2]) = c; }
            }
            foreach (var e in Root.All())
            {
                if (e.Place is not { } p) continue;
                var (x, y) = (p.X - 100, p.Y - 50);
                switch (e.Kind)
                {
                    case "Edit": Box(x, y, p.Width, p.Height, (255, 255, 255)); Box(x + 4, y + 5, Math.Min(p.Width - 8, 7 * e.Text.Length), p.Height - 10, (30, 30, 30)); break;
                    case "Button": Box(x, y, p.Width, p.Height, ButtonColour); break;
                    default: Box(x, y, Math.Min(p.Width, 7 * e.Text.Length), p.Height, (50, 50, 50)); break;
                }
            }
            return new PngImage(w, h, rgba).Encode();
        }
    }

    private static (DesktopGlobals G, PaintWin W, SmartEl Name, SmartEl Date, SmartEl Save) Make(string folder, string customer, string name, string date, int dx = 0, int dy = 0)
    {
        var w = new PaintWin("Customer");
        var label = new SmartEl { Id = "lblName", N = "Name", Kind = "Text", Place = new DesktopBounds(120 + dx, 70 + dy, 60, 12) };
        var field = new SmartEl { Id = "txtName", N = "Name", Kind = "Edit", Value = name, Place = new DesktopBounds(120 + dx, 90 + dy, 160, 22) };
        var dateEl = new SmartEl { Id = "lblDate", N = date, Kind = "Text", Place = new DesktopBounds(120 + dx, 125 + dy, 90, 12) };
        var save = new SmartEl { Id = "btnSave", N = "Save", Kind = "Button", Place = new DesktopBounds(120 + dx, 150 + dy, 70, 24) };
        var panel = new SmartEl { Id = "pnlCustomer", Kind = "Pane", Place = new DesktopBounds(110 + dx, 62 + dy, 200, 120) };
        panel.Kids.AddRange([label, field, dateEl, save]);
        w.Root.Kids.Add(panel);
        var d = new SmartDriver(); d.Open.Clear();
        var context = new LoadTestingTool.Domain.ExecutionContext(); context.Set("customer", customer);
        var g = new DesktopGlobals(new OneWindow(w), new ScriptRuntime(context, null), CancellationToken.None) { TimeoutMs = 300, PollMs = 20, BaselineFolder = folder, ScreensFolder = folder };
        return (g, w, field, dateEl, save);
    }

    private sealed class OneWindow(DesktopWindow w) : IDesktopDriver
    {
        public DesktopProcess Launch(string path, string arguments, string workingDirectory) => throw new NotSupportedException();
        public IReadOnlyList<DesktopWindow> Windows() => [w];
        public byte[]? CaptureScreen() => w.Capture();
        public void Dispose() { }
    }

    [Fact]
    public async Task The_window_is_found_moved_with_other_values_and_a_wrong_value_or_colour_fails()
    {
        using var dir = new TempDir();
        var (g, _, _, _, _) = Make(dir.Path, "Anna Berg", "Anna Berg", "2026-12-19");
        await g.Window("Customer");
        await g.ExpectImageAnywhere("customer", "id=pnlCustomer", learn: 0);
        Assert.True(g.Checks.Single().Passed, g.Checks.Single().Message);
        var (_, info) = ImageReferenceStore.Load(Path.Combine(dir.Path, "customer.png"));
        Assert.Contains(info.Checks, c => c.Kind == "column" && c.Expect == "customer" && c.Css == "id=txtName");
        Assert.Contains(info.Checks, c => c.Kind == "shape" && c.Css == "id=lblDate");
        Assert.Equal(2, info.Masks.Count);

        // another row, another day, the controls further down and right: passes
        (g, _, _, _, _) = Make(dir.Path, "Bo Ek", "Bo Ek", "2027-01-05", 25, 15);
        await g.Window("Customer");
        await g.ExpectImageAnywhere("customer", "id=pnlCustomer");
        Assert.True(g.Checks.Single().Passed, g.Checks.Single().Message);

        // the field does not hold the row's name
        (g, _, _, _, _) = Make(dir.Path, "Cecilia Holm", "Bo Ek", "2027-01-05");
        await g.Window("Customer");
        await g.ExpectImageAnywhere("customer", "id=pnlCustomer");
        Assert.Contains("the column customer is 'Cecilia Holm'", g.Checks.Single().Message);

        // the button has another colour
        PaintWin win; (g, win, _, _, _) = Make(dir.Path, "Bo Ek", "Bo Ek", "2027-01-05");
        win.ButtonColour = (220, 40, 40);
        await g.Window("Customer");
        await g.ExpectImageAnywhere("customer", "id=pnlCustomer");
        Assert.False(g.Checks.Single().Passed);   // not alike enough, or a part that looks different
        Assert.True(File.Exists(Path.Combine(dir.Path, "customer.diff.png")));
    }

    [Fact]
    public async Task The_second_run_learns_a_text_that_changes_by_itself_and_widens_it_to_the_control()
    {
        using var dir = new TempDir();
        var (g, w, _, _, _) = Make(dir.Path, "Anna Berg", "Anna Berg", "2026-12-19");
        var greeting = new SmartEl { Id = "lblHello", N = "Good morning", Kind = "Text", Place = new DesktopBounds(200, 70, 100, 12) };
        ((SmartEl)w.Root.Kids[0]).Kids.Add(greeting);
        await g.Window("Customer");
        await g.ExpectImageAnywhere("hello", "id=pnlCustomer");     // saved; learns on the next run
        greeting.N = "Good evening!";
        await g.ExpectImageAnywhere("hello", "id=pnlCustomer");     // learns the greeting (the whole control)
        Assert.All(g.Checks, c => Assert.True(c.Passed, c.Message));
        var (_, info) = ImageReferenceStore.Load(Path.Combine(dir.Path, "hello.png"));
        var learned = Assert.Single(info.Masks, m => m.Why == "learned");
        Assert.InRange(learned.X, 88, 92); Assert.True(learned.W >= 95, learned.ToString());
        greeting.N = "Hi";
        await g.ExpectImageAnywhere("hello", "id=pnlCustomer");     // only checks now: the greeting is left out
        Assert.True(g.Checks.Last().Passed, g.Checks.Last().Message);
    }
}
