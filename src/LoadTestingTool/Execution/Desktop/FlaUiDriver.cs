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
        => _automation.GetDesktop().FindAllChildren(f => f.ByControlType(ControlType.Window)).Select(Wrap).ToList();

    /// <summary>A Java window is read through the Java Access Bridge (when it is there and switched on); every other window through UI Automation.</summary>
    private DesktopWindow Wrap(AutomationElement e)
    {
        var window = new FlaUiWindow(e);
        try
        {
            if (!(e.Properties.ClassName.ValueOrDefault ?? string.Empty).StartsWith("SunAwt", StringComparison.Ordinal)) return window;
            var hwnd = e.Properties.NativeWindowHandle.ValueOrDefault;
            string? folder = null;
            try { using var p = Process.GetProcessById(e.Properties.ProcessId.ValueOrDefault); folder = Path.GetDirectoryName(p.MainModule?.FileName); } catch (Exception) { }
            if (JavaAccessBridge.Get(folder) is not { } bridge || !bridge.IsJavaWindow(hwnd)) return window;
            var root = bridge.Root(hwnd, CaptureScreen, MouseClickAt, SendKeys);
            return root is null ? window : new JabWindow(window, root);
        }
        catch (Exception) { return window; }
    }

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

    public void SendKeys(string keys)
    {
        if (HiddenDesktop.Inside) throw HiddenDesktop.NoScreen($"Keys(\"{keys}\")");
        if (keys.StartsWith("{TEXT}", StringComparison.Ordinal)) { Keyboard.Type(keys[6..]); return; }
        var codes = DesktopKeys.Parse(keys);
        foreach (var code in codes) Keyboard.Press((VirtualKeyShort)code);
        for (var i = codes.Count - 1; i >= 0; i--) Keyboard.Release((VirtualKeyShort)codes[i]);
    }

    public IDisposable WatchShortcuts(Action<string> onShortcut) => new ShortcutWatcher(onShortcut);

    public IReadOnlyList<string> RecentErrors(string processName, DateTime since) => DesktopSystem.EventLog(processName, since, errorsOnly: true);

    public string Clipboard() => NativeClipboard.Text();

    public IReadOnlyList<string> Modules(int processId)
    {
        try { using var p = Process.GetProcessById(processId); return p.Modules.Cast<ProcessModule>().Select(m => m.FileName ?? m.ModuleName).ToList(); }
        catch (Exception) { return []; }   // another bitness or no rights: the window class still tells most
    }

    /// <summary>Reports Ctrl/Alt + a key and F-keys the person presses (for the recorder).</summary>
    private sealed class ShortcutWatcher : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

        public ShortcutWatcher(Action<string> onShortcut)
        {
            var keys = Enumerable.Range(0x41, 26).Concat(Enumerable.Range(0x30, 10)).Concat(Enumerable.Range(0x70, 12)).Concat([0x2E, 0x0D, 0x1B]).ToArray();
            _loop = Task.Run(async () =>
            {
                var down = new HashSet<int>();
                while (!_stop.IsCancellationRequested)
                {
                    bool Down(int k) => (GetAsyncKeyState(k) & 0x8000) != 0;
                    var ctrl = Down(0x11); var alt = Down(0x12); var shift = Down(0x10);
                    foreach (var k in keys)
                    {
                        var now = Down(k);
                        if (now && down.Add(k))
                        {
                            var fkey = k is >= 0x70 and <= 0x7B;
                            if (ctrl || alt || fkey)
                                onShortcut(string.Join("+", new[] { ctrl ? "Ctrl" : null, alt ? "Alt" : null, shift ? "Shift" : null, DesktopKeys.Name(k) }.Where(x => x is not null)));
                        }
                        else if (!now) down.Remove(k);
                    }
                    try { await Task.Delay(25, _stop.Token); } catch (OperationCanceledException) { }
                }
            });
        }

        public void Dispose() { _stop.Cancel(); try { _loop.Wait(500); } catch (Exception) { } _stop.Dispose(); }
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
            => automation.FromPoint(new System.Drawing.Point(x, y)) is { } element && DescribeElement(automation, element) is { } click ? click with { ScreenX = x, ScreenY = y } : null;

        /// <summary>For a menu or tree item: its name and the names of the menu or tree items above it, top first.</summary>
        private static IReadOnlyList<string> ItemPath(UIA3Automation automation, AutomationElement element)
        {
            try
            {
                var type = element.ControlType;
                if (type is not (ControlType.MenuItem or ControlType.TreeItem)) return [];
                var names = new List<string>();
                var walker = automation.TreeWalkerFactory.GetControlViewWalker();
                for (var at = element; at is not null && names.Count < 12; at = walker.GetParent(at))
                {
                    if (at.ControlType == type) names.Insert(0, at.Properties.Name.ValueOrDefault ?? string.Empty);
                    else if (at.ControlType is not (ControlType.Menu or ControlType.Group or ControlType.Custom or ControlType.Pane)) break;
                }
                return names.Where(n => n.Length > 0).ToList();
            }
            catch (Exception) { return []; }
        }

        public static DesktopClick? DescribeElement(UIA3Automation automation, AutomationElement element)
        {
            if (element.Properties.ProcessId.ValueOrDefault == Environment.ProcessId) return null;   // the recorder itself
            var top = element;
            while (top.Parent is { } parent && parent.Parent is not null) top = parent;   // the ancestor just below the desktop
            var wrapped = new FlaUiElement(element);
            var label = string.Empty;
            if (wrapped.ControlType is "Edit" or "ComboBox" or "Document" or "Spinner" or "List" or "Custom")
                try { var all = top.FindAllDescendants().Take(3000).Select(e => (DesktopElement)new FlaUiElement(e)).ToList(); var mine = all.FirstOrDefault(e => automation.Compare(((FlaUiElement)e).Raw, element)); if (mine is not null) label = DesktopLabels.LabelFor(all, mine); } catch (Exception) { }
            var rowText = string.Empty;
            if (wrapped.ControlType is "Button" or "CheckBox" or "RadioButton" or "Hyperlink" or "SplitButton" or "Edit" or "ComboBox" && wrapped.Bounds is not null)
                try { var near = top.FindAllDescendants().Take(3000).Select(e => (DesktopElement)new FlaUiElement(e)).ToList(); rowText = DesktopAnchors.RowTextOf(near, wrapped); } catch (Exception) { }
            return new DesktopClick(top.Properties.Name.ValueOrDefault ?? string.Empty, wrapped.AutomationId, wrapped.Name, wrapped.ClassName, wrapped.ControlType, wrapped.Text,
                () => new FlaUiElement(element).Text,
                selector =>
                {
                    var parsed = DesktopSelector.Parse(selector);
                    if (parsed.Anchor is not null)   // a control seen from another one (row=, rightof= …)
                    {
                        var everything = top.FindAllDescendants().Take(3000).Select(e => (DesktopElement)new FlaUiElement(e)).ToList();
                        var near = DesktopAnchors.Find(everything, parsed);
                        return (near.Count, near.FindIndex(e => automation.Compare(((FlaUiElement)e).Raw, element)));
                    }
                    var all = top.FindAllDescendants().Where(e => { var w = new FlaUiElement(e); return parsed.Matches(w.AutomationId, w.Name, w.ClassName, w.ControlType); }).ToList();
                    return (all.Count, all.FindIndex(e => automation.Compare(e, element)));
                },
                wrapped.Enabled, wrapped.Checked, top.Properties.ProcessId.ValueOrDefault) { Label = label, RowText = rowText, Path = ItemPath(automation, element), ReadTable = wrapped.Table, ReadRange = () => wrapped.Range, FrameworkId = wrapped.FrameworkId, Bounds = wrapped.Bounds };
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
    internal AutomationElement Raw => element;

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

    public override DesktopBounds? Bounds => Safe(() => { var r = element.BoundingRectangle; return r.Width > 0 || r.Height > 0 ? new DesktopBounds(r.X, r.Y, r.Width, r.Height) : (DesktopBounds?)null; });
    public override string LabeledBy => Safe(() => element.Properties.LabeledBy.ValueOrDefault?.Name) ?? string.Empty;
    public override string FrameworkId => Safe(() => element.Properties.FrameworkId.ValueOrDefault) ?? string.Empty;
    public override int ProcessId => Safe(() => element.Properties.ProcessId.ValueOrDefault);

    public override IReadOnlyList<string> Patterns
    {
        get
        {
            var list = new List<string>();
            void Add(string name, Func<bool> has) { try { if (has()) list.Add(name); } catch (Exception) { } }
            Add("Invoke", () => element.Patterns.Invoke.IsSupported); Add("Value", () => element.Patterns.Value.IsSupported); Add("Toggle", () => element.Patterns.Toggle.IsSupported);
            Add("SelectionItem", () => element.Patterns.SelectionItem.IsSupported); Add("Selection", () => element.Patterns.Selection.IsSupported); Add("ExpandCollapse", () => element.Patterns.ExpandCollapse.IsSupported);
            Add("RangeValue", () => element.Patterns.RangeValue.IsSupported); Add("Grid", () => element.Patterns.Grid.IsSupported); Add("Table", () => element.Patterns.Table.IsSupported);
            Add("Scroll", () => element.Patterns.Scroll.IsSupported); Add("Text", () => element.Patterns.Text.IsSupported); Add("Window", () => element.Patterns.Window.IsSupported);
            Add("LegacyIAccessible", () => element.Patterns.LegacyIAccessible.IsSupported);
            return list;
        }
    }

    public override IReadOnlyList<DesktopElement> Children() => Safe(() => element.FindAllChildren().Select(e => (DesktopElement)new FlaUiElement(e)).ToList()) ?? [];

    public override void Expand()
    {
        if (element.Patterns.ExpandCollapse.PatternOrDefault is { } ec) { ec.Expand(); return; }
        throw new NotSupportedException($"{ControlType} '{Name}' cannot be opened (no ExpandCollapse).");
    }

    public override void Collapse() { if (element.Patterns.ExpandCollapse.PatternOrDefault is { } ec) ec.Collapse(); }
    public override bool? Expanded => Safe(() => element.Patterns.ExpandCollapse.PatternOrDefault is { } ec ? ec.ExpandCollapseState.ValueOrDefault is ExpandCollapseState.Expanded or ExpandCollapseState.PartiallyExpanded : (bool?)null);

    public override void SelectSelf()
    {
        if (element.Patterns.SelectionItem.PatternOrDefault is { } item) { item.Select(); return; }
        Click();
    }

    public override (double Value, double Maximum)? Range => Safe(() => element.Patterns.RangeValue.PatternOrDefault is { } r ? (r.Value.ValueOrDefault, r.Maximum.ValueOrDefault) : ((double, double)?)null);

    public override DesktopTable? Table()
    {
        try
        {
            var isGrid = element.Patterns.Grid.IsSupported || element.ControlType is FlaUI.Core.Definitions.ControlType.DataGrid or FlaUI.Core.Definitions.ControlType.Table or FlaUI.Core.Definitions.ControlType.List;
            if (!isGrid) return null;
            static string Read(AutomationElement e) => (e.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault ?? e.Properties.Name.ValueOrDefault ?? string.Empty).Trim();
            var columns = new List<string>();
            if (element.Patterns.Table.PatternOrDefault is { } table) columns.AddRange(table.ColumnHeaders.ValueOrDefault?.Select(h => h.Properties.Name.ValueOrDefault ?? string.Empty) ?? []);
            if (columns.Count == 0) columns.AddRange(element.FindAllDescendants(f => f.ByControlType(FlaUI.Core.Definitions.ControlType.HeaderItem)).Select(h => h.Properties.Name.ValueOrDefault ?? string.Empty));
            var rows = new List<DesktopTableRow>();
            var rowElements = element.FindAllChildren().Where(c => c.ControlType is FlaUI.Core.Definitions.ControlType.DataItem or FlaUI.Core.Definitions.ControlType.ListItem or FlaUI.Core.Definitions.ControlType.TreeItem
                || (c.ControlType == FlaUI.Core.Definitions.ControlType.Custom && c.FindAllChildren().Length > 0 && c.ControlType != FlaUI.Core.Definitions.ControlType.Header)).Take(5000).ToList();
            if (rowElements.Count == 0) rowElements = element.FindAllDescendants(f => f.ByControlType(FlaUI.Core.Definitions.ControlType.DataItem)).Take(5000).ToList();
            if (rowElements.Count > 0)
                foreach (var r in rowElements)
                {
                    var cells = r.FindAllChildren().Where(c => c.ControlType is not FlaUI.Core.Definitions.ControlType.Header and not FlaUI.Core.Definitions.ControlType.HeaderItem).Select(Read).ToList();
                    if (cells.Count == 0) cells.Add(Read(r));
                    rows.Add(new DesktopTableRow(cells, new FlaUiElement(r)));
                }
            else if (element.Patterns.Grid.PatternOrDefault is { } grid)
            {
                var count = Math.Min(grid.RowCount.ValueOrDefault, 5000); var cols = grid.ColumnCount.ValueOrDefault;
                for (var r = 0; r < count; r++)
                {
                    var cells = new List<string>(); AutomationElement? first = null;
                    for (var c = 0; c < cols; c++) { var cell = grid.GetItem(r, c); first ??= cell; cells.Add(cell is null ? string.Empty : Read(cell)); }
                    rows.Add(new DesktopTableRow(cells, first is null ? null : new FlaUiElement(first)));
                }
            }
            return new DesktopTable(columns, rows);
        }
        catch (Exception) { return null; }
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
    public override DesktopBounds? Bounds => _inner.Bounds;
    public override string FrameworkId => _inner.FrameworkId;
    public override int ProcessId => _inner.ProcessId;
    public override IReadOnlyList<string> Patterns => _inner.Patterns;
    public override IReadOnlyList<DesktopElement> Children() => _inner.Children();
    public override DesktopTable? Table() => _inner.Table();
}

/// <summary>The clipboard's text through the Windows API (no Windows Forms needed).</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class NativeClipboard
{
    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr owner);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool CloseClipboard();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr memory);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr memory);

    public static string Text()
    {
        for (var tries = 0; tries < 10; tries++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    var handle = GetClipboardData(13);   // CF_UNICODETEXT
                    if (handle == IntPtr.Zero) return string.Empty;
                    var pointer = GlobalLock(handle);
                    try { return System.Runtime.InteropServices.Marshal.PtrToStringUni(pointer) ?? string.Empty; }
                    finally { GlobalUnlock(handle); }
                }
                finally { CloseClipboard(); }
            }
            Thread.Sleep(50);   // another program holds it
        }
        throw new InvalidOperationException("The clipboard is held by another program.");
    }
}
