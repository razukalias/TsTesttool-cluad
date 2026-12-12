using System.Reflection;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace LoadTestingTool.Execution.Desktop;

/// <summary>
/// SAP GUI for Windows through SAP GUI Scripting (SAP's own automation interface). It must be on: on the server the profile parameter <c>sapgui/user_scripting = TRUE</c>
/// (transaction RZ11, by a Basis admin) and in SAP GUI Options → Accessibility &amp; Scripting → Scripting → "Enable scripting" (switch off the two "Notify when …" boxes,
/// or SAP GUI asks every time). Controls are found by their SAP id: <c>sap=wnd[0]/usr/ctxtVBAK-AUART</c>.
/// </summary>
public sealed class SapGui
{
    private readonly object _session;

    /// <summary>For a session object reached another way (and for tests).</summary>
    internal SapGui(object session) { _session = session; }

    /// <summary>Attaches to SAP GUI that is running: the session <paramref name="session"/> of connection <paramref name="connection"/>, or a new connection to the system
    /// <paramref name="system"/> (its name in SAP Logon) when it is given and not open yet.</summary>
    [SupportedOSPlatform("windows")]
    public static SapGui Attach(string? system = null, int connection = 0, int session = 0)
    {
        object engine;
        try
        {
            var rotType = Type.GetTypeFromProgID("SapROTWr.SapROTWrapper") ?? throw new InvalidOperationException("SAP GUI for Windows is not installed on this computer (SapROTWr.SapROTWrapper is missing).");
            var rot = Activator.CreateInstance(rotType)!;
            var gui = Call(rot, "GetROTEntry", "SAPGUI") ?? throw new InvalidOperationException("SAP GUI is not running: start SAP Logon first (or give the system to open).");
            engine = Call(gui, "GetScriptingEngine") ?? throw new InvalidOperationException("SAP GUI Scripting is switched off: enable it in SAP GUI Options → Accessibility & Scripting → Scripting, and ask the SAP Basis admins to set sapgui/user_scripting = TRUE (RZ11).");
        }
        catch (System.Runtime.InteropServices.COMException ex) { throw new InvalidOperationException($"SAP GUI Scripting refused: {ex.Message}. Check that scripting is enabled on the client and on the server (sapgui/user_scripting)."); }
        var connections = Get(engine, "Children")!;
        object conn;
        if (system is { Length: > 0 })
        {
            conn = Enumerate(connections).FirstOrDefault(c => (Get(c, "Description") as string ?? string.Empty).Equals(system, StringComparison.OrdinalIgnoreCase))
                ?? Call(engine, "OpenConnection", system, true) ?? throw new InvalidOperationException($"SAP Logon has no system '{system}'.");
        }
        else conn = Call(connections, "ElementAt", connection) ?? throw new InvalidOperationException($"SAP GUI has no connection {connection}: log on first.");
        var sessions = Get(conn, "Children")!;
        var s = Call(sessions, "ElementAt", session) ?? throw new InvalidOperationException($"The SAP connection has no session {session}.");
        return new SapGui(s);
    }

    internal static object? Get(object o, string name) => o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null);
    internal static void Set(object o, string name, object? value) => o.GetType().InvokeMember(name, BindingFlags.SetProperty, null, o, [value]);
    internal static object? Call(object o, string name, params object?[] args) => o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, args);
    internal static IEnumerable<object> Enumerate(object collection)
    {
        var count = Convert.ToInt32(Get(collection, "Count"));
        for (var i = 0; i < count; i++) if (Call(collection, "ElementAt", i) is { } item) yield return item;
    }

    /// <summary>The control with this id, or null when the screen does not have it now.</summary>
    public SapElement? Find(string id)
    {
        try { return Call(_session, "FindById", Short(id), false) is { } o ? new SapElement(this, o) : null; }
        catch (System.Runtime.InteropServices.COMException) { return null; }
    }

    /// <summary>An id as the script writes it: "wnd[0]/usr/…", without "/app/con[0]/ses[0]/".</summary>
    public static string Short(string id) => Regex.Replace(id.Trim(), @"^/?app/con\[\d+\]/ses\[\d+\]/", string.Empty);

    /// <summary>Starts a transaction: "VA01" (types /nVA01 in the command field and presses Enter).</summary>
    public void Transaction(string code)
    {
        var field = Find("wnd[0]/tbar[0]/okcd") ?? throw new InvalidOperationException("The SAP window has no command field.");
        field.SetText(code.StartsWith('/') ? code : "/n" + code);
        SendVKey(0);
    }

    public void SendVKey(int key, int window = 0) => Call(Find($"wnd[{window}]")?.Raw ?? throw new InvalidOperationException($"SAP has no window {window}."), "SendVKey", key);

    /// <summary>The status bar: its text and its kind (S success, E error, W warning, I information, A abort; empty when none).</summary>
    public (string Text, string Type) Status()
    {
        var bar = Find("wnd[0]/sbar");
        if (bar is null) return (string.Empty, string.Empty);
        return (Get(bar.Raw, "Text") as string ?? string.Empty, Get(bar.Raw, "MessageType") as string ?? string.Empty);
    }

    /// <summary>Keys as SAP virtual keys: Enter 0, F1–F12 1–12, Shift+F1–F12 13–24, Ctrl+F1–F12 25–36, Ctrl+Shift+F1–F12 37–48, Ctrl+S 11 (save), Esc 12, Ctrl+P 86, Ctrl+F 71 …</summary>
    public static int VKey(string keys)
    {
        var parts = keys.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(p => p.ToLowerInvariant()).ToList();
        var ctrl = parts.Remove("ctrl") | parts.Remove("control") | parts.Remove("strg"); var shift = parts.Remove("shift");
        if (parts.Count != 1) throw new ArgumentException($"'{keys}' is not one SAP key (Enter, F1–F12 with Shift and Ctrl, Ctrl+S, Esc, Ctrl+P, Ctrl+F, PageUp, PageDown).");
        var key = parts[0];
        if (key is "enter" or "return") return 0;
        if (key is "esc" or "escape") return 12;
        if (Regex.Match(key, @"^f(\d{1,2})$") is { Success: true } f && int.Parse(f.Groups[1].Value) is var n and >= 1 and <= 12) return n + (ctrl ? 24 : 0) + (shift ? 12 : 0);
        return (ctrl, shift, key) switch
        {
            (true, false, "s") => 11, (true, false, "p") => 86, (true, false, "f") => 71, (true, false, "g") => 84, (false, false, "pageup") => 81, (false, false, "pagedown") => 82,
            (true, false, "pageup") => 80, (true, false, "pagedown") => 83,
            _ => throw new ArgumentException($"'{keys}' has no SAP key code."),
        };
    }

    /// <summary>The children of a control (for the inspector).</summary>
    internal IEnumerable<SapElement> ChildrenOf(object o)
    {
        object? children;
        try { children = Get(o, "Children"); } catch (Exception) { yield break; }
        if (children is null) yield break;
        foreach (var c in Enumerate(children)) yield return new SapElement(this, c);
    }
}

/// <summary>A control of a SAP GUI screen, driven through SAP GUI Scripting.</summary>
public sealed class SapElement(SapGui sap, object raw) : DesktopElement
{
    internal object Raw => raw;
    private string Prop(string name) { try { return Convert.ToString(SapGui.Get(raw, name)) ?? string.Empty; } catch (Exception) { return string.Empty; } }
    private bool Bool(string name) { try { return SapGui.Get(raw, name) is true; } catch (Exception) { return false; } }

    /// <summary>The SAP type: GuiButton, GuiTextField, GuiCTextField, GuiComboBox, GuiCheckBox, GuiTab, GuiShell (GridView, Tree) …</summary>
    public string SapType => Prop("Type");
    public string SubType => Prop("SubType");
    public string Id => SapGui.Short(Prop("Id"));

    public override string Name => Prop("Name");
    public override string AutomationId => Id;
    public override string ClassName => SapType;
    public override string FrameworkId => "SAPGUI";
    public override string ControlType => SapType switch
    {
        "GuiButton" => "Button", "GuiTextField" or "GuiCTextField" or "GuiPasswordField" or "GuiOkCodeField" => "Edit", "GuiComboBox" => "ComboBox", "GuiCheckBox" => "CheckBox",
        "GuiRadioButton" => "RadioButton", "GuiTab" => "TabItem", "GuiTabStrip" => "Tab", "GuiLabel" => "Text", "GuiMenu" => "MenuItem", "GuiMenubar" => "MenuBar", "GuiStatusbar" => "StatusBar",
        "GuiMainWindow" or "GuiModalWindow" => "Window", "GuiTableControl" => "Table", "GuiShell" when SubType == "GridView" => "DataGrid", "GuiShell" when SubType == "Tree" => "Tree",
        _ => SapType.StartsWith("Gui", StringComparison.Ordinal) ? SapType[3..] : SapType,
    };
    public override string Text => ControlType == "DataGrid" ? string.Empty : Prop("Text");
    public override bool Enabled => !Prop("Changeable").Equals("False", StringComparison.OrdinalIgnoreCase) || SapType is "GuiButton" or "GuiTab" or "GuiMenu";
    public override bool Visible => true;
    public override bool? Checked => SapType is "GuiCheckBox" or "GuiRadioButton" ? Bool("Selected") : null;
    public override DesktopBounds? Bounds { get { try { return new DesktopBounds(Convert.ToInt32(SapGui.Get(raw, "ScreenLeft")), Convert.ToInt32(SapGui.Get(raw, "ScreenTop")), Convert.ToInt32(SapGui.Get(raw, "Width")), Convert.ToInt32(SapGui.Get(raw, "Height"))); } catch (Exception) { return null; } } }
    public override IReadOnlyList<string> Patterns => [SapType + (SubType.Length > 0 ? "/" + SubType : string.Empty)];
    public override IReadOnlyList<DesktopElement> Children() => sap.ChildrenOf(raw).Take(1000).Cast<DesktopElement>().ToList();

    public override void Click()
    {
        switch (SapType)
        {
            case "GuiButton": SapGui.Call(raw, "Press"); break;
            case "GuiTab" or "GuiRadioButton" or "GuiMenu": SapGui.Call(raw, "Select"); break;
            case "GuiCheckBox": SapGui.Set(raw, "Selected", !Bool("Selected")); break;
            default: SapGui.Call(raw, "SetFocus"); sap.SendVKey(2); break;   // F2 = choose / double-click
        }
    }
    public override void MouseClick() => Click();
    public override void DoubleClick() { SapGui.Call(raw, "SetFocus"); sap.SendVKey(2); }
    public override void RightClick() => throw new NotSupportedException("A right-click on a SAP control is not available; use its menu with Menu() or the button.");
    public override void Focus() => SapGui.Call(raw, "SetFocus");
    public override void SetText(string text) => SapGui.Set(raw, "Text", text);
    public override void Type(string text) => SapGui.Set(raw, "Text", Prop("Text") + text);
    public override void SetChecked(bool on) => SapGui.Set(raw, "Selected", on);
    public override void SelectSelf() => Click();

    /// <summary>A combo box: the entry whose key or text is <paramref name="item"/>.</summary>
    public override void Select(string item)
    {
        if (SapType != "GuiComboBox") throw new NotSupportedException($"{SapType} is not a combo box.");
        var entries = SapGui.Get(raw, "Entries");
        var match = entries is null ? null : SapGui.Enumerate(entries).FirstOrDefault(e => (SapGui.Get(e, "Key") as string) == item || (SapGui.Get(e, "Value") as string) == item);
        SapGui.Set(raw, "Key", match is null ? item : SapGui.Get(match, "Key"));
    }

    public override IReadOnlyList<DesktopElement> FindAll(DesktopSelector selector)
    {
        var found = new List<DesktopElement>(); var queue = new Queue<SapElement>(); queue.Enqueue(this); var seen = 0;
        while (queue.Count > 0 && seen < 3000)
            foreach (var child in sap.ChildrenOf(queue.Dequeue().Raw))
            {
                seen++;
                if (selector.Matches(child.AutomationId, child.Name, child.ClassName, child.ControlType) || (selector.Name is { } n && child.Text == n)) found.Add(child);
                queue.Enqueue(child);
            }
        return found;
    }

    public override byte[]? Capture() => null;

    /// <summary>An ALV grid (GuiGridView) or a table control: its column titles and rows.</summary>
    public override DesktopTable? Table()
    {
        if (SapType == "GuiShell" && SubType == "GridView")
        {
            var order = SapGui.Get(raw, "ColumnOrder");
            var ids = order is null ? [] : Enumerable.Range(0, Convert.ToInt32(SapGui.Get(order, "Count"))).Select(i => Convert.ToString(SapGui.Call(order, "ElementAt", i)) ?? string.Empty).ToList();
            var titles = ids.Select(c => { try { return Convert.ToString(SapGui.Call(raw, "GetDisplayedColumnTitle", c)) ?? c; } catch (Exception) { return c; } }).ToList();
            var count = Math.Min(Convert.ToInt32(SapGui.Get(raw, "RowCount")), 5000);
            var rows = new List<DesktopTableRow>();
            for (var r = 0; r < count; r++)
            {
                if (r % 30 == 0) try { SapGui.Set(raw, "FirstVisibleRow", r); } catch (Exception) { }   // the grid loads its rows as they are scrolled to
                var row = r;
                rows.Add(new DesktopTableRow(ids.Select(c => { try { return Convert.ToString(SapGui.Call(raw, "GetCellValue", row, c)) ?? string.Empty; } catch (Exception) { return string.Empty; } }).ToList(), new SapGridRow(raw, row)));
            }
            return new DesktopTable(titles, rows);
        }
        if (SapType == "GuiTableControl")
        {
            var columns = SapGui.Get(raw, "Columns")!;
            var titles = SapGui.Enumerate(columns).Select(c => Convert.ToString(SapGui.Get(c, "Title")) ?? string.Empty).ToList();
            var count = Math.Min(Convert.ToInt32(SapGui.Get(raw, "VisibleRowCount")), 500);
            var rows = new List<DesktopTableRow>();
            for (var r = 0; r < count; r++)
            {
                var cells = new List<string>(); object? first = null;
                for (var c = 0; c < titles.Count; c++) { try { var cell = SapGui.Call(raw, "GetCell", r, c)!; first ??= cell; cells.Add(Convert.ToString(SapGui.Get(cell, "Text")) ?? string.Empty); } catch (Exception) { cells.Add(string.Empty); } }
                if (cells.All(c => c.Trim().Length == 0 || c.Trim('_').Length == 0)) break;   // the empty rows at the end
                rows.Add(new DesktopTableRow(cells, first is null ? null : new SapElement(sap, first)));
            }
            return new DesktopTable(titles, rows);
        }
        return null;
    }

    /// <summary>A row of an ALV grid: selecting it selects the row in the grid.</summary>
    private sealed class SapGridRow(object grid, int row) : DesktopElement
    {
        public override string Name => $"row {row + 1}"; public override string AutomationId => string.Empty; public override string ClassName => "GridRow"; public override string ControlType => "DataItem";
        public override string Text => Name; public override bool Enabled => true; public override bool Visible => true; public override bool? Checked => null;
        public override void SelectSelf() { SapGui.Set(grid, "CurrentCellRow", row); SapGui.Set(grid, "SelectedRows", row.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
        public override void Click() => SelectSelf();
        public override void MouseClick() => SelectSelf();
        public override void DoubleClick() { SelectSelf(); SapGui.Call(grid, "DoubleClickCurrentCell"); }
        public override void RightClick() { } public override void Focus() => SelectSelf();
        public override void SetText(string text) => throw new NotSupportedException("Change a grid cell with ModifyCell in a code line.");
        public override void Type(string text) => SetText(text);
        public override void Select(string item) { } public override void SetChecked(bool on) { }
        public override IReadOnlyList<DesktopElement> FindAll(DesktopSelector selector) => [];
        public override byte[]? Capture() => null;
    }
}

/// <summary>A SAP GUI recording (the .vbs that SAP GUI's own "Script Recording and Playback" writes) turned into Desktop actions.</summary>
public static class SapRecording
{
    public static string ToActions(string vbs)
    {
        var lines = new List<string>();
        foreach (var raw in vbs.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            var m = Regex.Match(line, @"^session\.findById\(""(?<id>[^""]+)""\)\.(?<what>\w+)(?:\s*=\s*(?<value>.+)|\s+(?<args>.+))?$", RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            var id = SapGui.Short(m.Groups["id"].Value); var what = m.Groups["what"].Value.ToLowerInvariant();
            var value = m.Groups["value"].Success ? m.Groups["value"].Value.Trim() : string.Empty; var args = m.Groups["args"].Value.Trim();
            string Text(string v) => v.StartsWith('"') && v.EndsWith('"') && v.Length >= 2 ? v[1..^1].Replace("\"\"", "\"") : v;
            var sel = DesktopRecorder.Quote("sap=" + id);
            switch (what)
            {
                case "text" when id.EndsWith("tbar[0]/okcd", StringComparison.OrdinalIgnoreCase) && Text(value).StartsWith('/'): lines.Add($"await SapTransaction({DesktopRecorder.Quote(Text(value))});"); break;
                case "text": lines.Add($"await Fill({sel}, {DesktopRecorder.Quote(Text(value))});"); break;
                case "key": lines.Add($"await Select({sel}, {DesktopRecorder.Quote(Text(value))});"); break;
                case "selected": lines.Add(value.Equals("true", StringComparison.OrdinalIgnoreCase) ? $"await Tick({sel});" : $"await Tick({sel}, false);"); break;
                case "press" or "select": lines.Add($"await Click({sel});"); break;
                case "sendvkey": lines.Add($"await SapKey({args.Split(',')[0].Trim()});"); break;
                case "doubleclickcurrentcell": lines.Add($"await DoubleClick({sel});"); break;
                case "selectedrows" or "currentcellrow": lines.Add($"// {line}"); break;
                case "setfocus" or "caretposition" or "maximize" or "resizeworkingpane" or "verticalscrollbar" or "currentcellcolumn" or "firstvisiblerow": break;   // only where the cursor was
                default: lines.Add($"// not turned into an action: {line}"); break;
            }
        }
        return string.Join("\n", lines);
    }
}
