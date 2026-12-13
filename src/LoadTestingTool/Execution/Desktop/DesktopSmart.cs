using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LoadTestingTool.Execution.Desktop;

/// <summary>
/// The ways to find one control, tried in order: <c>id=txtUser || label=User name || ocr=User</c>. A name of a saved screen (<c>@Login.User</c>) stands for the ways saved under it.
/// When a later way finds the control, the step says so (the first way no longer fits: update the step).
/// </summary>
public sealed record DesktopLocator(IReadOnlyList<DesktopSelector> Ways, string Text)
{
    public static DesktopLocator Parse(string text, DesktopScreens? screens = null)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("A control needs a selector such as id=btnOk or name=OK.", nameof(text));
        var expanded = screens?.Expand(text.Trim()) ?? text.Trim();
        var ways = expanded.Split("||", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(DesktopSelector.Parse).ToList();
        if (ways.Count == 0) throw new ArgumentException($"The selector '{text}' names no control.", nameof(text));
        return new DesktopLocator(ways, text.Trim());
    }

    public DesktopSelector First => Ways[0];
    public override string ToString() => Text;
}

/// <summary>
/// Named screens (page objects): <c>Screens.json</c> in the workbook folder names the controls of a window once, and every step uses the names:
/// <code>{ "Login": { "Window": "Sign in", "Controls": { "User": "id=txtUser || label=User name", "OK": "id=btnOk" } } }</code>
/// <c>@Login.User</c> is then a selector and <c>Window("@Login")</c> waits for the window "Sign in". When the program changes, the screen is fixed in one place.
/// </summary>
public sealed class DesktopScreens
{
    public const string FileName = "Screens.json";
    private readonly Dictionary<string, (string Window, Dictionary<string, string> Controls)> _screens = new(StringComparer.OrdinalIgnoreCase);
    public string Path { get; }

    private DesktopScreens(string path) { Path = path; }

    public static DesktopScreens Load(string folder)
    {
        var screens = new DesktopScreens(System.IO.Path.Combine(folder, FileName));
        if (!File.Exists(screens.Path)) return screens;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(screens.Path)) is JsonObject root)
                foreach (var pair in root)
                {
                    var controls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (pair.Value?["Controls"] is JsonObject c) foreach (var control in c) if (control.Value is not null) controls[control.Key] = control.Value.ToString();
                    screens._screens[pair.Key] = (pair.Value?["Window"]?.ToString() ?? pair.Key, controls);
                }
        }
        catch (JsonException ex) { throw new InvalidDataException($"{screens.Path} cannot be read: {ex.Message}"); }
        return screens;
    }

    public IReadOnlyCollection<string> Names => _screens.Keys;
    public IReadOnlyDictionary<string, string> Controls(string screen) => _screens.TryGetValue(screen, out var s) ? s.Controls : new Dictionary<string, string>();
    public string? WindowOf(string screen) => _screens.TryGetValue(screen, out var s) ? s.Window : null;

    /// <summary>Every <c>@Screen.Control</c> in a selector replaced by its saved ways; a name that is not saved is an error that lists what is.</summary>
    public string Expand(string selector)
        => Regex.Replace(selector, @"@([\w ]+)\.([\w ]+)", m =>
        {
            var screen = m.Groups[1].Value.Trim(); var control = m.Groups[2].Value.Trim();
            if (!_screens.TryGetValue(screen, out var s)) throw new ArgumentException($"No screen '{screen}' in {FileName}. Saved: {string.Join(", ", _screens.Keys.DefaultIfEmpty("none"))}.");
            return s.Controls.TryGetValue(control, out var ways) ? ways : throw new ArgumentException($"Screen '{screen}' has no control '{control}'. It has: {string.Join(", ", s.Controls.Keys.DefaultIfEmpty("none"))}.");
        });

    /// <summary>Saves (adds or replaces) a control of a screen; the window title is kept when the screen exists.</summary>
    public void Save(string screen, string control, string selector, string? window = null)
    {
        if (!_screens.TryGetValue(screen, out var s)) s = (window ?? screen, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(window)) s.Window = window!;
        s.Controls[control] = selector;
        _screens[screen] = s;
        var root = new JsonObject();
        foreach (var (name, (title, controls)) in _screens.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            var c = new JsonObject();
            foreach (var pair in controls.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)) c[pair.Key] = pair.Value;
            root[name] = new JsonObject { ["Window"] = title, ["Controls"] = c };
        }
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        File.WriteAllText(Path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>What kind of program a window belongs to, and what that means for the step.</summary>
public enum DesktopAppKind { Unknown, WinForms, Wpf, Uwp, Win32, Java, Electron, Qt, Delphi, Vb6, SapGui, Citrix, RemoteDesktop, PictureOnly }

public sealed record DesktopAppInfo(DesktopAppKind Kind, string Label, string Advice, bool ControlsVisible)
{
    /// <summary>
    /// Tells the kind from what Windows says about the window: its framework, its class name, the files the process has loaded, and how many controls UI Automation sees in it.
    /// </summary>
    public static DesktopAppInfo Detect(string className, string frameworkId, IEnumerable<string>? modules = null, int controlCount = -1, bool javaBridge = false)
    {
        var mods = (modules ?? []).Select(m => m.Split('\\', '/').Last().ToLowerInvariant()).ToHashSet();
        bool Has(params string[] names) => names.Any(mods.Contains);
        var cls = className ?? string.Empty; var fw = frameworkId ?? string.Empty;
        DesktopAppKind kind =
            cls.StartsWith("SunAwt", StringComparison.Ordinal) || Has("jvm.dll", "awt.dll") ? DesktopAppKind.Java
            : cls == "Transparent Windows Client" || Has("wfica32.exe", "wfica.dll") ? DesktopAppKind.Citrix
            : cls == "TscShellContainerClass" ? DesktopAppKind.RemoteDesktop
            : cls.StartsWith("SAP_FRONTEND", StringComparison.Ordinal) || Has("saplogon.exe", "sapfront.dll") ? DesktopAppKind.SapGui
            : cls.StartsWith("WindowsForms10", StringComparison.Ordinal) || fw.Equals("WinForm", StringComparison.OrdinalIgnoreCase) ? DesktopAppKind.WinForms
            : cls.StartsWith("HwndWrapper", StringComparison.Ordinal) || fw.Equals("WPF", StringComparison.OrdinalIgnoreCase) || Has("presentationframework.dll", "wpfgfx_cor3.dll") ? DesktopAppKind.Wpf
            : fw.Equals("XAML", StringComparison.OrdinalIgnoreCase) || fw.Equals("DirectUI", StringComparison.OrdinalIgnoreCase) || cls == "ApplicationFrameWindow" ? DesktopAppKind.Uwp
            : cls == "Chrome_WidgetWin_1" || fw.Equals("Chrome", StringComparison.OrdinalIgnoreCase) || Has("libcef.dll") ? DesktopAppKind.Electron
            : (cls.StartsWith("Qt5", StringComparison.Ordinal) || cls.StartsWith("Qt6", StringComparison.Ordinal) || fw.Equals("Qt", StringComparison.OrdinalIgnoreCase) || Has("qt5core.dll", "qt6core.dll")) ? DesktopAppKind.Qt
            : cls.StartsWith("TForm", StringComparison.Ordinal) || cls == "TApplication" ? DesktopAppKind.Delphi
            : cls.StartsWith("ThunderRT6", StringComparison.Ordinal) ? DesktopAppKind.Vb6
            : fw.Equals("Win32", StringComparison.OrdinalIgnoreCase) || cls.Length > 0 ? DesktopAppKind.Win32
            : DesktopAppKind.Unknown;
        // a big window with (almost) no controls: only its picture can be used
        if (controlCount is >= 0 and <= 1 && kind is DesktopAppKind.Win32 or DesktopAppKind.Unknown or DesktopAppKind.Qt or DesktopAppKind.Delphi) kind = DesktopAppKind.PictureOnly;
        var pictureOnly = kind is DesktopAppKind.Citrix or DesktopAppKind.RemoteDesktop or DesktopAppKind.PictureOnly || (kind == DesktopAppKind.Java && !javaBridge);
        var (label, advice) = kind switch
        {
            DesktopAppKind.WinForms => ("WinForms (.NET)", "Full support: controls are found by id, name and type."),
            DesktopAppKind.Wpf => ("WPF (.NET)", "Full support. Ask the developers to set AutomationId (x:Name) on controls without a name."),
            DesktopAppKind.Uwp => ("UWP / WinUI", "Full support."),
            DesktopAppKind.Win32 => ("Win32 / MFC", "Good support; controls often have no id, so name, type and label= are used."),
            DesktopAppKind.Java => javaBridge ? ("Java (Swing/AWT)", "Found through the Java Access Bridge.")
                : ("Java (Swing/AWT)", "Windows sees no controls inside Java windows until the Java Access Bridge is on: run 'jabswitch -enable' (in the Java bin folder of the program's Java) and restart the program. Until then only pictures and ocr= work."),
            DesktopAppKind.Electron => ("Electron / Chromium", "Mostly works; some controls have no name. A Browser step can often test such an app better when it has a debugging port."),
            DesktopAppKind.Qt => ("Qt", "Works when the program has Qt's accessibility on (it usually is); otherwise use label=, ocr= and image=."),
            DesktopAppKind.Delphi => ("Delphi", "Standard controls work; custom-drawn ones need label=, ocr= or image=."),
            DesktopAppKind.Vb6 => ("Visual Basic 6", "Standard controls work (names may be empty: use type, label= or index)."),
            DesktopAppKind.SapGui => ("SAP GUI", "Use SAP GUI Scripting: await SapConnect(); then sap=wnd[0]/usr/… selectors, SapTransaction(\"VA01\"), ExpectSapStatus. Scripting must be on in SAP GUI Options and on the server (sapgui/user_scripting = TRUE, RZ11). SAP's own recording (.vbs) can be imported."),
            DesktopAppKind.Citrix => ("Citrix", "Only a picture of the remote screen reaches this PC: use Click(\"ocr=Save\"), image= and picture checks."),
            DesktopAppKind.RemoteDesktop => ("Remote Desktop", "Only a picture of the remote screen reaches this PC: use ocr= and image=, or run an agent inside the remote computer."),
            DesktopAppKind.PictureOnly => ("Drawn by the program itself", "Windows sees no controls in this window (a game, DirectX or custom drawing): use ocr=, image= and picture checks."),
            _ => ("Unknown", "Try the inspector to see what Windows shows."),
        };
        return new DesktopAppInfo(kind, label, advice, !pictureOnly);
    }
}

/// <summary>Finds the input that belongs to a label, the way a person reads a form: Windows' own link (LabeledBy) first, else the nearest input to the right on the same line, else just below.</summary>
public static class DesktopLabels
{
    private static readonly HashSet<string> Inputs = new(StringComparer.OrdinalIgnoreCase) { "Edit", "ComboBox", "Document", "CheckBox", "RadioButton", "Spinner", "Slider", "List", "DataGrid", "Table", "Tree", "Custom", "Hyperlink", "Button" };
    private static readonly HashSet<string> Labels = new(StringComparer.OrdinalIgnoreCase) { "Text", "Label", "Static", "Group", "Header", "HeaderItem" };

    /// <summary>True for the kinds of control a person fills or presses (a text box, a list, a button …).</summary>
    public static bool IsInput(string controlType) => Inputs.Contains(controlType);

    public static string Clean(string text) => text.Trim().TrimEnd(':', '*', ' ').Replace("&", string.Empty, StringComparison.Ordinal).Trim();

    /// <summary>The label a person would read for this input: Windows' own link, else the nearest text to its left on the same line, else just above. Empty when none.</summary>
    public static string LabelFor(IReadOnlyList<DesktopElement> all, DesktopElement input)
    {
        if (input.LabeledBy.Length > 0) return Clean(input.LabeledBy);
        if (!Inputs.Contains(input.ControlType) || input.ControlType is "CheckBox" or "RadioButton" or "Button" || input.Bounds is not { } b) return string.Empty;
        DesktopElement? best = null; var bestScore = double.MaxValue;
        foreach (var l in all.Where(e => Labels.Contains(e.ControlType) && e.Bounds is not null && Clean(e.Name).Length > 0))
        {
            var lb = l.Bounds!.Value; double score;
            var sameLine = b.Y < lb.Y + lb.Height && b.Y + b.Height > lb.Y;
            if (sameLine && lb.X + lb.Width <= b.X + 4 && b.X - (lb.X + lb.Width) < 600) score = b.X - (lb.X + lb.Width);
            else if (lb.Y + lb.Height <= b.Y + 4 && b.Y - (lb.Y + lb.Height) < 120 && Math.Abs(b.X - lb.X) < 200) score = 1000 + b.Y - lb.Y - lb.Height + Math.Abs(b.X - lb.X);
            else continue;
            if (score < bestScore) { bestScore = score; best = l; }
        }
        // only when that label leads back to this input (another input is not nearer to it)
        return best is not null && ReferenceEquals(Find(all, Clean(best.Name)), input) ? Clean(best.Name) : string.Empty;
    }

    public static DesktopElement? Find(IReadOnlyList<DesktopElement> all, string label, string? wantedType = null)
    {
        var wanted = Clean(label);
        bool Fits(DesktopElement e) => wantedType is null ? Inputs.Contains(e.ControlType) : e.ControlType.Equals(wantedType, StringComparison.OrdinalIgnoreCase);
        var linked = all.FirstOrDefault(e => Fits(e) && e.LabeledBy.Length > 0 && Clean(e.LabeledBy).Equals(wanted, StringComparison.OrdinalIgnoreCase));
        if (linked is not null) return linked;
        // a check box or radio button carries its label as its own name
        var own = all.FirstOrDefault(e => e.ControlType is "CheckBox" or "RadioButton" && Clean(e.Name).Equals(wanted, StringComparison.OrdinalIgnoreCase) && (wantedType is null || Fits(e)));
        if (own is not null) return own;
        var labels = all.Where(e => Labels.Contains(e.ControlType) && e.Bounds is not null && Clean(e.Name).Equals(wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        if (labels.Count == 0) labels = all.Where(e => Labels.Contains(e.ControlType) && e.Bounds is not null && Clean(e.Name).StartsWith(wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        DesktopElement? best = null; var bestScore = double.MaxValue;
        foreach (var l in labels)
        {
            var lb = l.Bounds!.Value;
            foreach (var e in all.Where(e => Fits(e) && e.Bounds is not null && !ReferenceEquals(e, l)))
            {
                var b = e.Bounds!.Value;
                double score;
                var sameLine = b.Y < lb.Y + lb.Height && b.Y + b.Height > lb.Y;
                if (sameLine && b.X >= lb.X + lb.Width - 4 && b.X - (lb.X + lb.Width) < 600) score = b.X - (lb.X + lb.Width);   // to the right
                else if (b.Y >= lb.Y + lb.Height - 4 && b.Y - (lb.Y + lb.Height) < 120 && Math.Abs(b.X - lb.X) < 200) score = 1000 + (b.Y - lb.Y - lb.Height) + Math.Abs(b.X - lb.X);   // below
                else continue;
                if (score < bestScore) { bestScore = score; best = e; }
            }
        }
        return best;
    }
}

/// <summary>A place on the screen found by a picture or by text (ocr=, image=): it can be clicked and read, nothing more.</summary>
public sealed class DesktopScreenSpot(IDesktopDriver driver, int x, int y, int width, int height, string text) : DesktopElement
{
    public override string Name => text;
    public override string AutomationId => string.Empty;
    public override string ClassName => string.Empty;
    public override string ControlType => "ScreenSpot";
    public override string Text => text;
    public override bool Enabled => true;
    public override bool Visible => true;
    public override bool? Checked => null;
    public override DesktopBounds? Bounds => new DesktopBounds(x, y, width, height);
    private (int X, int Y) Middle => (x + width / 2, y + height / 2);
    public override void Click() => driver.MouseClickAt(Middle.X, Middle.Y);
    public override void MouseClick() => Click();
    public override void DoubleClick() { Click(); Click(); }
    public override void RightClick() => throw new NotSupportedException("A right-click on a place found by its picture is not available.");
    public override void Focus() => Click();
    public override void SetText(string value) { Click(); driver.SendKeys("Ctrl+A"); driver.SendKeys("{TEXT}" + value); }
    public override void Type(string value) => driver.SendKeys("{TEXT}" + value);
    public override void Select(string item) => throw new NotSupportedException("Choosing an item in a place found by its picture is not available: click the item with ocr= instead.");
    public override void SetChecked(bool on) => Click();
    public override IReadOnlyList<DesktopElement> FindAll(DesktopSelector selector) => [];
    public override byte[]? Capture() => null;
}

/// <summary>Picks rows of a grid by what their cells say: <c>Name=Anna</c>, <c>Name=Anna &amp; City=Oslo</c>, <c>Name~=An</c> (contains), or <c>#3</c> (the third row).</summary>
public static class DesktopRows
{
    public static int ColumnIndex(DesktopTable table, string column)
    {
        var i = table.Columns.ToList().FindIndex(c => c.Trim().Equals(column.Trim(), StringComparison.OrdinalIgnoreCase));
        if (i >= 0) return i;
        if (int.TryParse(column.TrimStart('#'), out var n) && n >= 1 && n <= Math.Max(table.Columns.Count, table.Rows.FirstOrDefault()?.Cells.Count ?? 0)) return n - 1;
        throw new ArgumentException($"The grid has no column '{column}'. Its columns: {string.Join(", ", table.Columns)}.");
    }

    public static List<int> Matching(DesktopTable table, string where)
    {
        where = where.Trim();
        if (where.StartsWith('#') && int.TryParse(where[1..], out var number)) return number >= 1 && number <= table.Rows.Count ? [number - 1] : [];
        var parts = where.Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p =>
        {
            var m = Regex.Match(p, @"^(?<col>.+?)\s*(?<op>~=|!=|=)\s*(?<value>.*)$");
            if (!m.Success) throw new ArgumentException($"A row is chosen like Name=Anna, Name~=An or #3, not '{p}'.");
            return (Column: ColumnIndex(table, m.Groups["col"].Value), Op: m.Groups["op"].Value, Value: m.Groups["value"].Value.Trim());
        }).ToList();
        var result = new List<int>();
        for (var r = 0; r < table.Rows.Count; r++)
        {
            var cells = table.Rows[r].Cells;
            string Cell(int c) => c < cells.Count ? cells[c].Trim() : string.Empty;
            if (parts.All(p => p.Op switch { "~=" => Cell(p.Column).Contains(p.Value, StringComparison.OrdinalIgnoreCase), "!=" => !Cell(p.Column).Equals(p.Value, StringComparison.Ordinal), _ => Cell(p.Column).Equals(p.Value, StringComparison.Ordinal) })) result.Add(r);
        }
        return result;
    }

    /// <summary>A CSV text (first line: the column names; , or ; or tab between cells) as header and rows.</summary>
    public static (List<string> Columns, List<List<string>> Rows) ParseCsv(string csv)
    {
        var lines = csv.Replace("\r\n", "\n").Split('\n').Where(l => l.Trim().Length > 0).ToList();
        if (lines.Count == 0) return ([], []);
        var separator = lines[0].Contains('\t') ? '\t' : lines[0].Contains(';') ? ';' : ',';
        List<string> Split(string line) => line.Split(separator).Select(c => c.Trim().Trim('"')).ToList();
        return (Split(lines[0]), lines.Skip(1).Select(Split).ToList());
    }
}

/// <summary>Key combinations as Windows virtual-key codes: "Ctrl+Shift+S" → [Ctrl, Shift, S] (pressed in that order, let go the other way round).</summary>
public static class DesktopKeys
{
    private static readonly Dictionary<string, int> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = 0x11, ["control"] = 0x11, ["strg"] = 0x11, ["shift"] = 0x10, ["alt"] = 0x12, ["win"] = 0x5B, ["windows"] = 0x5B,
        ["enter"] = 0x0D, ["return"] = 0x0D, ["tab"] = 0x09, ["esc"] = 0x1B, ["escape"] = 0x1B, ["space"] = 0x20, ["backspace"] = 0x08, ["back"] = 0x08,
        ["delete"] = 0x2E, ["del"] = 0x2E, ["insert"] = 0x2D, ["ins"] = 0x2D, ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pgup"] = 0x21, ["pagedown"] = 0x22, ["pgdn"] = 0x22,
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28, ["plus"] = 0xBB, ["minus"] = 0xBD, ["apps"] = 0x5D, ["menu"] = 0x5D,
    };

    public static List<int> Parse(string keys)
    {
        var codes = new List<int>();
        foreach (var raw in keys.Split('+', StringSplitOptions.TrimEntries))
        {
            if (raw.Length == 0) continue;
            if (Named.TryGetValue(raw, out var named)) codes.Add(named);
            else if (raw.Length == 1 && char.IsLetterOrDigit(raw[0])) codes.Add(char.ToUpperInvariant(raw[0]));
            else if (raw.Length is 2 or 3 && (raw[0] == 'F' || raw[0] == 'f') && int.TryParse(raw[1..], out var f) && f is >= 1 and <= 24) codes.Add(0x70 + f - 1);
            else throw new ArgumentException($"Unknown key '{raw}' in '{keys}'. Use Ctrl, Shift, Alt, Win, a letter or digit, F1–F24, Enter, Tab, Esc, Space, Backspace, Delete, Insert, Home, End, PageUp, PageDown or an arrow (Left, Up, Right, Down).");
        }
        if (codes.Count == 0) throw new ArgumentException("Keys needs at least one key, such as \"Ctrl+S\".");
        return codes;
    }

    /// <summary>The name of a code as the recorder writes it.</summary>
    public static string Name(int code) => code switch
    {
        >= 0x41 and <= 0x5A or >= 0x30 and <= 0x39 => ((char)code).ToString(),
        >= 0x70 and <= 0x87 => "F" + (code - 0x6F),
        0x2E => "Delete", 0x0D => "Enter", 0x1B => "Esc", 0x09 => "Tab", 0x20 => "Space", 0x08 => "Backspace", 0x24 => "Home", 0x23 => "End", 0x21 => "PageUp", 0x22 => "PageDown",
        0x25 => "Left", 0x26 => "Up", 0x27 => "Right", 0x28 => "Down", 0x2D => "Insert",
        _ => $"0x{code:X2}",
    };
}
