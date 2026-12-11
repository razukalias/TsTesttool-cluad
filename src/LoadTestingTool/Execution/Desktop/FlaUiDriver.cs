using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;

namespace LoadTestingTool.Execution.Desktop;

/// <summary>The Desktop step on a real Windows computer: Windows UI Automation (through FlaUI) finds and drives the controls.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class FlaUiDriver : IDesktopDriver
{
    private readonly UIA3Automation _automation = new();

    public DesktopProcess Launch(string path, string arguments, string workingDirectory)
    {
        var info = new ProcessStartInfo(path, arguments) { UseShellExecute = true };
        if (!string.IsNullOrWhiteSpace(workingDirectory)) info.WorkingDirectory = workingDirectory;
        var process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start '{path}'.");
        _pid = process.Id;
        return new FlaUiProcess(process);
    }

    /// <summary>The program that is recorded, followed by the bar and picked from (its process).</summary>
    private int? _pid;
    private static readonly string[] ShellClasses = ["Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland"];

    public void LockTo(int? processId) => _pid = processId;

    public string? TargetDescription()
    {
        if (_pid is not { } pid) return null;
        try { var w = ProgramWindows().FirstOrDefault(); return w is null ? $"waiting for a window of process {pid}" : $"{w.Name} (process {pid})"; }
        catch (Exception) { return $"process {pid}"; }
    }

    private List<AutomationElement> ProgramWindows()
        => _automation.GetDesktop().FindAllChildren().Where(w =>
        {
            try
            {
                if (w.Properties.ProcessId.ValueOrDefault == Environment.ProcessId || w.IsOffscreen || w.BoundingRectangle.Width <= 0 || w.BoundingRectangle.Height <= 0 || string.IsNullOrWhiteSpace(w.Name)) return false;
                if (ShellClasses.Contains(w.Properties.ClassName.ValueOrDefault ?? string.Empty)) return false;
                return _pid is not { } pid || w.Properties.ProcessId.ValueOrDefault == pid;
            }
            catch (Exception) { return false; }
        }).ToList();

    /// <summary>A click or pick belongs to the program when its top window is of the locked process. With nothing locked, or when the locked process has no window (a launcher that started another program), the program clicked in becomes the locked one.</summary>
    private bool Accept(int processId)
    {
        if (processId == 0) return false;
        if (_pid is not { } pid) { _pid = processId; return true; }
        if (pid == processId) return true;
        if (ProgramWindows().Count == 0) { _pid = processId; return true; }
        return false;
    }

    public IReadOnlyList<DesktopWindow> Windows()
        => _automation.GetDesktop().FindAllChildren(f => f.ByControlType(ControlType.Window)).Select(e => (DesktopWindow)new FlaUiWindow(e)).ToList();

    public byte[]? CaptureScreen()
    {
        if (HiddenDesktop.Inside)
        {
            // nobody sees this desktop: a screen copy is black, the program's window draws itself instead
            try { var window = ProgramWindows().FirstOrDefault(); using var picture = window is null ? null : HiddenDesktop.PrintWindowBitmap(window.Properties.NativeWindowHandle.ValueOrDefault); return picture is null ? null : FlaUiElement.Png(picture); }
            catch (Exception) { return null; }
        }
        try { return FlaUiElement.Png(FlaUI.Core.Capturing.Capture.Screen().Bitmap); }
        catch (Exception) { return null; }
    }

    public void MouseClickAt(int x, int y)
    {
        if (HiddenDesktop.Inside) throw HiddenDesktop.NoScreen("A click on a place of the screen");
        FlaUI.Core.Input.Mouse.Click(new System.Drawing.Point(x, y));
    }

    public IDisposable WatchClicks(Action<DesktopClick> onClick) => new ClickWatcher(_automation, c => { if (c is not null) onClick(c); }, 0x01, Accept);

    public IDisposable WatchPicks(Action<DesktopClick?> onPick, int key) => new ClickWatcher(_automation, onPick, key);

    public DesktopClick? DescribeUnderPointer() => ClickWatcher.DescribeAtPointer(_automation);

    private AutomationElement? TargetWindow(string? windowHint)
    {
        var windows = ProgramWindows();
        return (string.IsNullOrWhiteSpace(windowHint) ? null : windows.FirstOrDefault(w => w.Name.Contains(windowHint, StringComparison.OrdinalIgnoreCase))) ?? windows.FirstOrDefault();
    }

    public DesktopBounds? WindowBounds(string? windowHint)
    {
        try { return TargetWindow(windowHint) is { } w ? new DesktopBounds(w.BoundingRectangle.X, w.BoundingRectangle.Y, w.BoundingRectangle.Width, w.BoundingRectangle.Height) : null; }
        catch (Exception) { return null; }
    }

    public IReadOnlyList<DesktopField> ListFields(string? windowHint)
    {
        var root = TargetWindow(windowHint);
        if (root is null) return [];
        var fields = new List<DesktopField>();
        foreach (var e in root.FindAllDescendants().Take(2500))
        {
            try
            {
                if (e.IsOffscreen) continue;
                var r = e.BoundingRectangle;
                if (r.Width <= 0 || r.Height <= 0) continue;
                var element = e;
                fields.Add(new DesktopField(r.X, r.Y, r.Width, r.Height, () => ClickWatcher.DescribeElement(_automation, element)));
            }
            catch (Exception) { /* the control went away while reading */ }
        }
        return fields;
    }

    public void Dispose() => _automation.Dispose();

    /// <summary>Looks 50 times a second whether the left mouse button went down, and names the control under the pointer (no hook, no message loop).</summary>
    private sealed class ClickWatcher : IDisposable
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetCursorPos(out Pt point);
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct Pt { public int X, Y; }

        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;

        public static DesktopClick? DescribeAtPointer(UIA3Automation automation) => GetCursorPos(out var p) ? Describe(automation, p.X, p.Y) : null;

        public ClickWatcher(UIA3Automation automation, Action<DesktopClick?> onClick, int key = 0x01, Func<int, bool>? accept = null)
        {
            _loop = Task.Run(async () =>
            {
                var down = false;
                while (!_stop.IsCancellationRequested)
                {
                    var now = (GetAsyncKeyState(key) & 0x8000) != 0;
                    if (now && !down && GetCursorPos(out var p))
                    {
                        // the control is named before the click has an effect (the program may change it)
                        try { var found = Describe(automation, p.X, p.Y); if (found is not null && accept is not null && !accept(found.ProcessId)) { /* a click outside the program */ } else onClick(found); } catch (Exception) { onClick(null); }
                    }
                    down = now;
                    try { await Task.Delay(20, _stop.Token); } catch (OperationCanceledException) { }
                }
            });
        }

        private static DesktopClick? Describe(UIA3Automation automation, int x, int y)
            => automation.FromPoint(new System.Drawing.Point(x, y)) is { } element ? DescribeElement(automation, element) : null;

        public static DesktopClick? DescribeElement(UIA3Automation automation, AutomationElement element)
        {
            if (element.Properties.ProcessId.ValueOrDefault == Environment.ProcessId) return null;   // the recorder itself
            var top = element;
            while (top.Parent is { } parent && parent.Parent is not null) top = parent;   // the ancestor just below the desktop
            var wrapped = new FlaUiElement(element);
            return new DesktopClick(top.Properties.Name.ValueOrDefault ?? string.Empty, wrapped.AutomationId, wrapped.Name, wrapped.ClassName, wrapped.ControlType, wrapped.Text,
                () => new FlaUiElement(element).Text,
                selector =>
                {
                    var parsed = DesktopSelector.Parse(selector);
                    var all = top.FindAllDescendants().Where(e => { var w = new FlaUiElement(e); return parsed.Matches(w.AutomationId, w.Name, w.ClassName, w.ControlType); }).ToList();
                    return (all.Count, all.FindIndex(e => automation.Compare(e, element)));
                },
                wrapped.Enabled, wrapped.Checked, top.Properties.ProcessId.ValueOrDefault);
        }

        public void Dispose() { _stop.Cancel(); try { _loop.Wait(500); } catch (Exception) { } _stop.Dispose(); }
    }
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class FlaUiProcess(Process process) : DesktopProcess
{
    public override int Id => process.Id;
    public override bool HasExited => process.HasExited;
    public override int? ExitCode => process.HasExited ? process.ExitCode : null;
    public override void Kill() { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (Exception) { } }
    public override void Dispose() { Kill(); process.Dispose(); }
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal class FlaUiElement(AutomationElement element) : DesktopElement
{
    protected AutomationElement Element => element;

    public override string Name => Safe(() => element.Properties.Name.ValueOrDefault) ?? string.Empty;
    public override string AutomationId => Safe(() => element.Properties.AutomationId.ValueOrDefault) ?? string.Empty;
    public override string ClassName => Safe(() => element.Properties.ClassName.ValueOrDefault) ?? string.Empty;
    public override string ControlType => Safe(() => element.ControlType.ToString()) ?? string.Empty;
    public override bool Enabled => Safe(() => element.Properties.IsEnabled.ValueOrDefault);
    public override bool Visible => Safe(() => !element.Properties.IsOffscreen.ValueOrDefault);

    public override string Text
        => Safe(() => element.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault)
        ?? Safe(() => element.Patterns.Text.PatternOrDefault?.DocumentRange.GetText(-1))
        ?? Name;

    public override bool? Checked
    {
        get
        {
            try
            {
                if (element.Patterns.Toggle.PatternOrDefault is { } toggle) return toggle.ToggleState.ValueOrDefault == ToggleState.On;
                if (element.Patterns.SelectionItem.PatternOrDefault is { } item) return item.IsSelected.ValueOrDefault;
            }
            catch (Exception) { }
            return null;
        }
    }

    public override void Click()
    {
        if (element.Patterns.Invoke.PatternOrDefault is { } invoke) { invoke.Invoke(); return; }
        if (element.Patterns.SelectionItem.PatternOrDefault is { } item) { item.Select(); return; }
        if (element.Patterns.Toggle.PatternOrDefault is { } toggle) { toggle.Toggle(); return; }
        if (HiddenDesktop.Inside) throw HiddenDesktop.NoScreen($"Clicking {ControlType} '{Name}' (it has no Invoke, Select or Toggle)");
        element.Click();
    }

    public override void MouseClick() { if (HiddenDesktop.Inside) throw HiddenDesktop.NoScreen("MouseClick"); element.Click(); }
    public override void DoubleClick() { if (HiddenDesktop.Inside) throw HiddenDesktop.NoScreen("DoubleClick"); element.DoubleClick(); }
    public override void RightClick() { if (HiddenDesktop.Inside) throw HiddenDesktop.NoScreen("RightClick"); element.RightClick(); }
    public override void Focus() => element.Focus();

    public override void SetText(string text)
    {
        if (element.Patterns.Value.PatternOrDefault is { } value && !value.IsReadOnly.ValueOrDefault) { value.SetValue(text); return; }
        if (HiddenDesktop.Inside) throw HiddenDesktop.NoScreen($"Filling {ControlType} '{Name}' (it takes no value directly, only typed keys)");
        element.Focus();
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        Keyboard.Type(text);
    }

    public override void Type(string text) { if (HiddenDesktop.Inside) throw HiddenDesktop.NoScreen("Type"); Keyboard.Type(text); }

    public override void Select(string item)
    {
        if (element.ControlType == FlaUI.Core.Definitions.ControlType.ComboBox) { element.AsComboBox().Select(item); return; }
        var found = element.FindFirstDescendant(f => f.ByName(item)) ?? throw new InvalidOperationException($"'{item}' is not in {ControlType} '{Name}'.");
        if (found.Patterns.SelectionItem.PatternOrDefault is { } selection) selection.Select(); else if (found.Patterns.Invoke.PatternOrDefault is { } invoke) invoke.Invoke(); else if (HiddenDesktop.Inside) throw HiddenDesktop.NoScreen($"Choosing '{item}'"); else found.Click();
    }

    public override void SetChecked(bool on)
    {
        if (Checked == on) return;
        if (element.Patterns.Toggle.PatternOrDefault is { } toggle) toggle.Toggle();
        else if (element.Patterns.SelectionItem.PatternOrDefault is { } item) { if (on) item.Select(); else item.RemoveFromSelection(); }
        else element.Click();
    }

    public override IReadOnlyList<DesktopElement> FindAll(DesktopSelector selector)
        => element.FindAllDescendants()
            .Select(e => new FlaUiElement(e))
            .Where(e => selector.Matches(e.AutomationId, e.Name, e.ClassName, e.ControlType))
            .Cast<DesktopElement>().ToList();

    public override byte[]? Capture()
    {
        if (HiddenDesktop.Inside)
        {
            try
            {
                var at = element; while (at is not null && at.Properties.NativeWindowHandle.ValueOrDefault == IntPtr.Zero) at = at.Parent;
                var r = element.BoundingRectangle;
                using var picture = at is null ? null : HiddenDesktop.ElementBitmap(at.Properties.NativeWindowHandle.ValueOrDefault, new System.Drawing.Rectangle(r.X, r.Y, r.Width, r.Height));
                return picture is null ? null : Png(picture);
            }
            catch (Exception) { return null; }
        }
        try { return Png(FlaUI.Core.Capturing.Capture.Element(element).Bitmap); }
        catch (Exception) { return null; }
    }

    internal static byte[] Png(System.Drawing.Bitmap bitmap)
    {
        using var stream = new MemoryStream();
        bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        return stream.ToArray();
    }

    private static T? Safe<T>(Func<T?> read) { try { return read(); } catch (Exception) { return default; } }
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class FlaUiWindow(AutomationElement element) : DesktopWindow
{
    private readonly FlaUiElement _inner = new(element);
    public override string Title => element.AsWindow().Title ?? string.Empty;
    public override void Close() => element.AsWindow().Close();
    public override void BringToFront() { try { element.AsWindow().SetForeground(); } catch (Exception) { element.Focus(); } }
    public override void SetBounds(int x, int y, int width, int height)
    {
        if (element.Patterns.Transform.PatternOrDefault is { } transform) { transform.Move(x, y); transform.Resize(width, height); }
    }

    public override string Name => _inner.Name;
    public override string AutomationId => _inner.AutomationId;
    public override string ClassName => _inner.ClassName;
    public override string ControlType => _inner.ControlType;
    public override string Text => _inner.Text;
    public override bool Enabled => _inner.Enabled;
    public override bool Visible => _inner.Visible;
    public override bool? Checked => _inner.Checked;
    public override void Click() => _inner.Click();
    public override void MouseClick() => _inner.MouseClick();
    public override void DoubleClick() => _inner.DoubleClick();
    public override void RightClick() => _inner.RightClick();
    public override void Focus() => _inner.Focus();
    public override void SetText(string text) => _inner.SetText(text);
    public override void Type(string text) => _inner.Type(text);
    public override void Select(string item) => _inner.Select(item);
    public override void SetChecked(bool on) => _inner.SetChecked(on);
    public override IReadOnlyList<DesktopElement> FindAll(DesktopSelector selector) => _inner.FindAll(selector);
    public override byte[]? Capture() => _inner.Capture();
}
