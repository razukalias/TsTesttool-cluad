using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace LoadTestingTool.Execution.Desktop;

/// <summary>
/// Java programs (Swing, AWT) through the Java Access Bridge (WindowsAccessBridge-64.dll, part of every Java since 8). Windows UI Automation sees nothing inside a Java window;
/// the bridge gives its controls. It must be switched on once per computer: <c>jabswitch -enable</c> (in the bin folder of the Java the program uses), then restart the program.
/// All calls go through one thread of its own that pumps Windows messages, as the bridge needs.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class JavaAccessBridge
{
    private const string Dll = "WindowsAccessBridge-64.dll";
    private static JavaAccessBridge? _instance;
    private static bool _tried;
    private static readonly object Gate = new();
    private static readonly HashSet<string> TriedFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly BlockingCollection<Action> _work = new();
    private readonly Thread _thread;

    public static string? Problem { get; private set; }

    /// <summary>
    /// The bridge, started on first use; null when its DLL cannot be found. The 64-bit bridge also reaches programs that run on a 32-bit Java.
    /// It is looked for in Windows, next to this program, in JAVA_HOME, in the usual Java folders, and in the Java program's own folder (a bundled runtime).
    /// </summary>
    public static JavaAccessBridge? Get(string? programFolder = null)
    {
        lock (Gate)
        {
            if (_instance is not null || (_tried && !TriedFolders.Add(programFolder ?? string.Empty))) return _instance;   // each program folder is tried once
            _tried = true; TriedFolders.Add(programFolder ?? string.Empty);
            Preload(programFolder);
            try { _instance = new JavaAccessBridge(); Problem = null; }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or TimeoutException)
            {
                var only32 = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86), "WindowsAccessBridge-32.dll"));
                Problem = only32
                    ? "Only a 32-bit Java is on this computer; this program (64-bit) needs the 64-bit bridge. Install any 64-bit Java 8 or newer (only for its bridge; the program may keep its 32-bit Java), or copy WindowsAccessBridge-64.dll from a 64-bit Java's bin folder next to this program. Then run 'jabswitch -enable' and restart the Java program."
                    : $"The Java Access Bridge is not available ({ex.Message}). Install a 64-bit Java (8 or newer) or copy WindowsAccessBridge-64.dll from its bin folder next to this program, and run 'jabswitch -enable'.";
            }
            return _instance;
        }
    }

    /// <summary>Loads WindowsAccessBridge-64.dll from the first place it is found, so the calls below find it by name.</summary>
    private static void Preload(string? programFolder)
    {
        if (System.Runtime.InteropServices.NativeLibrary.TryLoad(Dll, typeof(JavaAccessBridge).Assembly, DllImportSearchPath.System32 | DllImportSearchPath.AssemblyDirectory, out _)) return;
        foreach (var folder in Candidates(programFolder))
        {
            var file = Path.Combine(folder, Dll);
            if (File.Exists(file) && System.Runtime.InteropServices.NativeLibrary.TryLoad(file, out _)) return;
        }
    }

    internal static IEnumerable<string> Candidates(string? programFolder)
    {
        if (!string.IsNullOrWhiteSpace(programFolder))
            foreach (var sub in new[] { "", "bin", "jre\\bin", "runtime\\bin", "jdk\\bin", "..\\jre\\bin", "..\\runtime\\bin" }) yield return Path.GetFullPath(Path.Combine(programFolder, sub));
        if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } home) yield return Path.Combine(home, "bin");
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (var vendor in new[] { "Java", "Eclipse Adoptium", "Eclipse Foundation", "Microsoft", "Zulu", "Amazon Corretto", "BellSoft", "Semeru", "OpenJDK", "AdoptOpenJDK" })
        {
            var root = Path.Combine(programFiles, vendor);
            if (!Directory.Exists(root)) continue;
            foreach (var jdk in Directory.GetDirectories(root).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)) { yield return Path.Combine(jdk, "bin"); yield return Path.Combine(jdk, "jre", "bin"); }
        }
    }

    private JavaAccessBridge()
    {
        var ready = new ManualResetEventSlim();
        Exception? failed = null;
        _thread = new Thread(() =>
        {
            try { Native.Windows_run(); }
            catch (Exception ex) { failed = ex; ready.Set(); return; }
            var until = Environment.TickCount64 + 1000;   // the bridge finds the running Java programs while messages are pumped
            while (Environment.TickCount64 < until) { Pump(); Thread.Sleep(10); }
            ready.Set();
            while (true)
            {
                Pump();
                if (_work.TryTake(out var job, 15)) job();
            }
        }) { IsBackground = true, Name = "Java Access Bridge" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        if (!ready.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("the bridge did not start");
        if (failed is not null) throw failed;
    }

    private static void Pump()
    {
        while (Native.PeekMessage(out var msg, IntPtr.Zero, 0, 0, 1)) { Native.TranslateMessage(ref msg); Native.DispatchMessage(ref msg); }
    }

    /// <summary>Runs a call on the bridge's thread and waits for its result.</summary>
    internal T Call<T>(Func<T> call)
    {
        if (Thread.CurrentThread == _thread) return call();
        T result = default!; Exception? error = null;
        using var done = new ManualResetEventSlim();
        _work.Add(() => { try { result = call(); } catch (Exception ex) { error = ex; } finally { done.Set(); } });
        if (!done.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("The Java Access Bridge did not answer.");
        if (error is not null) throw error;
        return result;
    }

    public bool IsJavaWindow(IntPtr hwnd) => hwnd != IntPtr.Zero && Call(() => Native.isJavaWindow(hwnd));

    internal JabElement? Root(IntPtr hwnd, Func<byte[]?> screen, Action<int, int> mouseClick, Action<string> keys)
        => Call(() => Native.getAccessibleContextFromHWND(hwnd, out var vm, out var ac) ? new JabElement(this, vm, ac, screen, mouseClick, keys) : null);

    // ---------------------------------------------------------------- the bridge's functions
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct ContextInfo
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 1024)] public string name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 1024)] public string description;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string role;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string role_en_US;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string states;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string states_en_US;
        public int indexInParent, childrenCount, x, y, width, height;
        public int accessibleComponent, accessibleAction, accessibleSelection, accessibleText, accessibleInterfaces;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct ActionInfo { [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string name; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct Actions { public int actionsCount; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public ActionInfo[] actionInfo; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct ActionsToDo { public int actionsCount; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public ActionInfo[] actions; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TextInfo { public int charCount, caretIndex, indexAtPoint; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TableInfo { public long caption, summary; public int rowCount, columnCount; public long accessibleContext, accessibleTable; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TableCellInfo { public long accessibleContext; public int index, row, column, rowExtent, columnExtent; public int isSelected; }

    internal static class Native
    {
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Windows_run();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool isJavaWindow(IntPtr hwnd);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool getAccessibleContextFromHWND(IntPtr hwnd, out int vmID, out long ac);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool getAccessibleContextInfo(int vmID, long ac, out ContextInfo info);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern long getAccessibleChildFromContext(int vmID, long ac, int index);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool getAccessibleActions(int vmID, long ac, out Actions actions);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool doAccessibleActions(int vmID, long ac, ref ActionsToDo todo, out int failure);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool setTextContents(int vmID, long ac, string text);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool getAccessibleTextInfo(int vmID, long at, out TextInfo info, int x, int y);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool getAccessibleTextRange(int vmID, long at, int start, int end, StringBuilder text, short length);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool requestFocus(int vmID, long ac);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void addAccessibleSelectionFromContext(int vmID, long ac, int index);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void clearAccessibleSelectionFromContext(int vmID, long ac);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool getAccessibleTableInfo(int vmID, long ac, out TableInfo info);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool getAccessibleTableCellInfo(int vmID, long table, int row, int column, out TableCellInfo info);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern long getAccessibleTableColumnDescription(int vmID, long ac, int column);

        [StructLayout(LayoutKind.Sequential)] public struct Msg { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool PeekMessage(out Msg msg, IntPtr hwnd, uint min, uint max, uint remove);
        [DllImport("user32.dll")] public static extern bool TranslateMessage(ref Msg msg);
        [DllImport("user32.dll")] public static extern IntPtr DispatchMessage(ref Msg msg);
    }
}

/// <summary>A control of a Java window, read and driven through the Java Access Bridge.</summary>
[SupportedOSPlatform("windows")]
internal class JabElement : DesktopElement
{
    private readonly JavaAccessBridge _bridge;
    private readonly int _vm;
    private readonly long _ac;
    private readonly Func<byte[]?> _screen;
    private readonly Action<int, int> _mouseClick;
    private readonly Action<string> _keys;

    internal JabElement(JavaAccessBridge bridge, int vm, long ac, Func<byte[]?> screen, Action<int, int> mouseClick, Action<string> keys)
    { _bridge = bridge; _vm = vm; _ac = ac; _screen = screen; _mouseClick = mouseClick; _keys = keys; }

    private JavaAccessBridge.ContextInfo Info()
        => _bridge.Call(() => JavaAccessBridge.Native.getAccessibleContextInfo(_vm, _ac, out var info) ? info : default);

    /// <summary>The Java role as the control types the rest of the step knows (Button, Edit, CheckBox …).</summary>
    internal static string TypeOf(string role) => role.ToLowerInvariant() switch
    {
        "push button" or "toggle button" => "Button", "text" or "password text" or "editbar" or "spinbox" => "Edit", "check box" => "CheckBox", "radio button" => "RadioButton",
        "combo box" => "ComboBox", "list" => "List", "list item" => "ListItem", "menu" or "menu item" or "check box menu item" or "radio button menu item" => "MenuItem", "menu bar" => "MenuBar",
        "popup menu" => "Menu", "page tab" => "TabItem", "page tab list" => "Tab", "table" => "Table", "tree" => "Tree", "label" => "Text", "frame" or "dialog" or "window" => "Window",
        "panel" or "scroll pane" or "viewport" or "layered pane" or "root pane" or "filler" or "glass pane" or "split pane" or "internal frame" => "Pane",
        "tool bar" => "ToolBar", "progress bar" => "ProgressBar", "slider" => "Slider", "scroll bar" => "ScrollBar", "hyperlink" => "Hyperlink", "text area" or "html container" => "Document",
        var other => other.Length == 0 ? "Custom" : char.ToUpperInvariant(other[0]) + other[1..],
    };

    public override string Name => Info().name ?? string.Empty;
    public override string AutomationId => string.Empty;
    public override string ClassName => Info().role_en_US ?? string.Empty;
    public override string ControlType => TypeOf(Info().role_en_US ?? string.Empty);
    public override string FrameworkId => "JavaAccessBridge";

    public override string Text
    {
        get
        {
            var info = Info();
            if (info.accessibleText == 0) return info.name ?? string.Empty;
            return _bridge.Call(() =>
            {
                if (!JavaAccessBridge.Native.getAccessibleTextInfo(_vm, _ac, out var t, 0, 0) || t.charCount <= 0) return info.name ?? string.Empty;
                var length = Math.Min(t.charCount, 30000);
                var buffer = new StringBuilder(length + 1);
                return JavaAccessBridge.Native.getAccessibleTextRange(_vm, _ac, 0, length - 1, buffer, (short)Math.Min(length + 1, short.MaxValue)) ? buffer.ToString() : info.name ?? string.Empty;
            });
        }
    }

    private string States => (Info().states_en_US ?? string.Empty).ToLowerInvariant();
    public override bool Enabled => States.Contains("enabled");
    public override bool Visible => States.Contains("showing");
    public override bool? Checked => ControlType is "CheckBox" or "RadioButton" || ClassName.Contains("check", StringComparison.OrdinalIgnoreCase) ? States.Contains("checked") : null;
    public override DesktopBounds? Bounds { get { var i = Info(); return i.width > 0 || i.height > 0 ? new DesktopBounds(i.x, i.y, i.width, i.height) : null; } }
    public override bool? Expanded => States.Contains("expandable") ? States.Contains("expanded") : null;

    public override IReadOnlyList<string> Patterns
    {
        get
        {
            var i = Info(); var list = new List<string>();
            if (i.accessibleAction != 0) list.Add("Action"); if (i.accessibleText != 0) list.Add("Text"); if (i.accessibleSelection != 0) list.Add("Selection");
            if ((i.accessibleInterfaces & 64) != 0) list.Add("Table");   // cAccessibleTableInterface
            return list;
        }
    }

    public override IReadOnlyList<DesktopElement> Children()
    {
        var count = Math.Min(Info().childrenCount, 2000);
        var list = new List<DesktopElement>(Math.Max(0, count));
        for (var i = 0; i < count; i++)
        {
            var child = _bridge.Call(() => JavaAccessBridge.Native.getAccessibleChildFromContext(_vm, _ac, i));
            if (child != 0) list.Add(new JabElement(_bridge, _vm, child, _screen, _mouseClick, _keys));
        }
        return list;
    }

    private List<string> ActionNames()
        => _bridge.Call(() => JavaAccessBridge.Native.getAccessibleActions(_vm, _ac, out var a) ? a.actionInfo.Take(a.actionsCount).Select(x => x.name).ToList() : []);

    private bool Do(string action)
        => _bridge.Call(() =>
        {
            var todo = new JavaAccessBridge.ActionsToDo { actionsCount = 1, actions = new JavaAccessBridge.ActionInfo[32] };
            todo.actions[0].name = action;
            for (var i = 1; i < 32; i++) todo.actions[i].name = string.Empty;
            return JavaAccessBridge.Native.doAccessibleActions(_vm, _ac, ref todo, out _);
        });

    public override void Click()
    {
        var actions = ActionNames();
        var name = actions.FirstOrDefault(a => a.Equals("click", StringComparison.OrdinalIgnoreCase) || a.Equals("press", StringComparison.OrdinalIgnoreCase)) ?? actions.FirstOrDefault();
        if (name is not null && Do(name)) return;
        MouseClick();
    }

    public override void MouseClick() { if (Bounds is { } b) _mouseClick(b.X + b.Width / 2, b.Y + b.Height / 2); else throw new InvalidOperationException($"{ControlType} '{Name}' has no place on the screen."); }
    public override void DoubleClick() { MouseClick(); MouseClick(); }
    public override void RightClick() { Focus(); _keys("Shift+F10"); }
    public override void Focus() => _bridge.Call(() => JavaAccessBridge.Native.requestFocus(_vm, _ac));
    public override void SetText(string text) { if (!_bridge.Call(() => JavaAccessBridge.Native.setTextContents(_vm, _ac, text))) { Focus(); _keys("Ctrl+A"); _keys("{TEXT}" + text); } }
    public override void Type(string text) { Focus(); _keys("{TEXT}" + text); }

    public override void Select(string item)
    {
        var children = Children();
        var index = children.ToList().FindIndex(c => c.Name.Equals(item, StringComparison.Ordinal));
        if (index < 0)
        {
            // a combo box shows its items in a pop-up list: open it and look there
            if (ControlType == "ComboBox") { Click(); var found = FindAll(DesktopSelector.Parse($"name={item}")).FirstOrDefault(); if (found is not null) { found.Click(); return; } }
            throw new InvalidOperationException($"'{item}' is not in {ControlType} '{Name}'.");
        }
        _bridge.Call(() => { JavaAccessBridge.Native.clearAccessibleSelectionFromContext(_vm, _ac); JavaAccessBridge.Native.addAccessibleSelectionFromContext(_vm, _ac, index); return true; });
    }

    public override void SetChecked(bool on) { if (Checked != on) Click(); }

    public override void Expand()
    {
        var actions = ActionNames();
        var name = actions.FirstOrDefault(a => a.Contains("expand", StringComparison.OrdinalIgnoreCase) || a.Contains("toggle", StringComparison.OrdinalIgnoreCase));
        if (name is null || !Do(name)) DoubleClick();
    }

    public override void SelectSelf() => Click();

    public override IReadOnlyList<DesktopElement> FindAll(DesktopSelector selector)
    {
        var found = new List<DesktopElement>(); var queue = new Queue<JabElement>(); queue.Enqueue(this); var seen = 0;
        while (queue.Count > 0 && seen < 5000)
        {
            var e = queue.Dequeue();
            foreach (var child in e.Children().Cast<JabElement>())
            {
                seen++;
                if (selector.Matches(child.AutomationId, child.Name, child.ClassName, child.ControlType)) found.Add(child);
                queue.Enqueue(child);
            }
        }
        return found;
    }

    public override byte[]? Capture()
    {
        if (Bounds is not { } b || _screen() is not { } png) return null;
        try { return PngImage.Decode(png).Crop(Math.Max(0, b.X), Math.Max(0, b.Y), b.Width, b.Height).Encode(); } catch (Exception) { return null; }
    }

    public override DesktopTable? Table()
    {
        return _bridge.Call(() =>
        {
            if (!JavaAccessBridge.Native.getAccessibleTableInfo(_vm, _ac, out var t)) return null;
            var columns = new List<string>();
            for (var c = 0; c < t.columnCount; c++)
            {
                var header = JavaAccessBridge.Native.getAccessibleTableColumnDescription(_vm, _ac, c);
                columns.Add(header != 0 && JavaAccessBridge.Native.getAccessibleContextInfo(_vm, header, out var h) ? h.name : $"#{c + 1}");
            }
            var rows = new List<DesktopTableRow>();
            for (var r = 0; r < Math.Min(t.rowCount, 5000); r++)
            {
                var cells = new List<string>(); DesktopElement? first = null;
                for (var c = 0; c < t.columnCount; c++)
                {
                    if (!JavaAccessBridge.Native.getAccessibleTableCellInfo(_vm, t.accessibleTable, r, c, out var cell)) { cells.Add(string.Empty); continue; }
                    cells.Add(JavaAccessBridge.Native.getAccessibleContextInfo(_vm, cell.accessibleContext, out var ci) ? ci.name : string.Empty);
                    first ??= new JabElement(_bridge, _vm, cell.accessibleContext, _screen, _mouseClick, _keys);
                }
                rows.Add(new DesktopTableRow(cells, first));
            }
            return new DesktopTable(columns, rows);
        });
    }
}

/// <summary>A Java top-level window: its title, place and closing come from Windows, its controls from the bridge.</summary>
[SupportedOSPlatform("windows")]
internal sealed class JabWindow(DesktopWindow windows, JabElement java) : DesktopWindow
{
    public override string Title => windows.Title;
    public override void Close() => windows.Close();
    public override void BringToFront() => windows.BringToFront();
    public override void SetBounds(int x, int y, int width, int height) => windows.SetBounds(x, y, width, height);
    public override string Name => windows.Name;
    public override string AutomationId => string.Empty;
    public override string ClassName => windows.ClassName;
    public override string ControlType => "Window";
    public override string Text => windows.Title;
    public override bool Enabled => true;
    public override bool Visible => windows.Visible;
    public override bool? Checked => null;
    public override string FrameworkId => "JavaAccessBridge";
    public override int ProcessId => windows.ProcessId;
    public override DesktopBounds? Bounds => windows.Bounds;
    public override void Click() => java.Click();
    public override void MouseClick() => windows.MouseClick();
    public override void DoubleClick() => windows.DoubleClick();
    public override void RightClick() => windows.RightClick();
    public override void Focus() => windows.Focus();
    public override void SetText(string text) => java.SetText(text);
    public override void Type(string text) => java.Type(text);
    public override void Select(string item) => java.Select(item);
    public override void SetChecked(bool on) { }
    public override IReadOnlyList<DesktopElement> FindAll(DesktopSelector selector) => java.FindAll(selector);
    public override IReadOnlyList<DesktopElement> Children() => java.Children();
    public override byte[]? Capture() => windows.Capture();
    public override IReadOnlyList<string> Patterns => java.Patterns;
}
