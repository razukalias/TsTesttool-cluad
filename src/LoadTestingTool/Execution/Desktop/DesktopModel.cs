using System.Text.RegularExpressions;

namespace LoadTestingTool.Execution.Desktop;

/// <summary>
/// How a script names a control of a desktop window. Written as text: <c>id=btnOk</c>, <c>name=Save as</c>, <c>type=Button; name=OK</c>, <c>class=Edit</c>, <c>name~=Save</c> (the name contains),
/// <c>index=2</c> (the third of those that match). Several parts are separated by <c>;</c> and must all match. A text without <c>=</c> is a name.
/// Smarter parts: <c>label=Customer no.</c> (the input next to that label), <c>rightof=Name</c>, <c>leftof=</c>, <c>below=</c>, <c>above=</c>, <c>near=</c> and <c>row=Anna</c> (a control seen from another one: <c>type=Button; name=Delete; row=Anna</c> is the Delete button in the row of Anna), <c>text=Save</c> (that word drawn on the screen, OCR) and <c>image=ok.png</c> (that picture on the screen);
/// the last two are for programs that show only a picture (Citrix, remote desktop). Ways to find the same control are separated by <c>||</c> (see <see cref="DesktopLocator"/>).
/// </summary>
public sealed record DesktopSelector(string? AutomationId, string? Name, string? NameContains, string? ClassName, string? ControlType, int? Index, string Text)
{
    public string? Label { get; init; }
    public string? ScreenText { get; init; }
    public string? Image { get; init; }
    /// <summary>A SAP GUI control by its scripting id (sap=wnd[0]/usr/ctxtVBAK-AUART).</summary>
    public string? Sap { get; init; }
    /// <summary>The text of the control this one is found from (rightof=Customer no., below=Name, row=Anna): see <see cref="DesktopAnchors"/>.</summary>
    public string? Anchor { get; init; }
    /// <summary>Where the wanted control is seen from the anchor: right, left, below, above, row (same line, either side) or near (any side).</summary>
    public string? AnchorSide { get; init; }
    /// <summary>Found by looking at the screen (text=, image=), not by the program's controls.</summary>
    public bool OnScreen => ScreenText is not null || Image is not null;

    public static DesktopSelector Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("A control needs a selector such as id=btnOk or name=OK.", nameof(text));
        string? id = null, name = null, contains = null, cls = null, type = null, label = null, screenText = null, image = null, sap = null, anchor = null, side = null; int? index = null;
        foreach (var raw in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var match = Regex.Match(raw, @"^(?<key>[A-Za-z]+)\s*(?<op>~=|=)\s*(?<value>.*)$");
            if (!match.Success) { name = raw; continue; }
            var value = match.Groups["value"].Value.Trim();
            var contain = match.Groups["op"].Value == "~=";
            switch (match.Groups["key"].Value.ToLowerInvariant())
            {
                case "id" or "automationid": id = value; break;
                case "name" or "text" or "title": if (contain) contains = value; else name = value; break;
                case "class" or "classname": cls = value; break;
                case "type" or "controltype": type = value; break;
                case "label": label = value; break;
                case "ocr" or "screentext" or "ontext": screenText = value; break;
                case "image" or "picture": image = value; break;
                case "sap": sap = value; break;
                case "rightof" or "below" or "leftof" or "above" or "row" or "near":
                    anchor = value; side = match.Groups["key"].Value.ToLowerInvariant() switch { "rightof" => "right", "leftof" => "left", var other => other }; break;
                case "index": index = int.TryParse(value, out var n) && n >= 0 ? n : throw new ArgumentException($"index must be a number from 0: '{raw}'.", nameof(text)); break;
                default: throw new ArgumentException($"Unknown part '{match.Groups["key"].Value}' in the selector '{text}'. Use id, name, name~, class, type, label, rightof, leftof, below, above, row, near, ocr, image, sap or index.", nameof(text));
            }
        }
        return new DesktopSelector(id, name, contains, cls, type, index, text.Trim()) { Label = label, ScreenText = screenText, Image = image, Sap = sap, Anchor = anchor, AnchorSide = side };
    }

    public override string ToString() => Text;

    /// <summary>True when a control with these properties is what the selector names (the index is applied by the caller).</summary>
    public bool Matches(string automationId, string name, string className, string controlType)
        => (AutomationId is null || string.Equals(AutomationId, automationId, StringComparison.Ordinal))
        && (Name is null || string.Equals(Name, name, StringComparison.Ordinal))
        && (NameContains is null || name.Contains(NameContains, StringComparison.OrdinalIgnoreCase))
        && (ClassName is null || string.Equals(ClassName, className, StringComparison.Ordinal))
        && (ControlType is null || string.Equals(ControlType, controlType, StringComparison.OrdinalIgnoreCase));
}

/// <summary>A control (button, text box, list item…) of a window of the program under test.</summary>
public abstract class DesktopElement
{
    public abstract string Name { get; }
    public abstract string AutomationId { get; }
    public abstract string ClassName { get; }
    public abstract string ControlType { get; }
    /// <summary>What the control shows: its value when it has one (a text box), else its name.</summary>
    public abstract string Text { get; }
    public abstract bool Enabled { get; }
    public abstract bool Visible { get; }
    /// <summary>The state of a check box or radio button; null when the control has none.</summary>
    public abstract bool? Checked { get; }

    /// <summary>Presses the control the way a person would, without moving the mouse when the control supports it (Invoke); else a real click.</summary>
    public abstract void Click();
    /// <summary>A real mouse click in the middle of the control.</summary>
    public abstract void MouseClick();
    public abstract void DoubleClick();
    public abstract void RightClick();
    public abstract void Focus();
    /// <summary>Sets the text of a control that has a value (does not use the keyboard).</summary>
    public abstract void SetText(string text);
    /// <summary>Types with the keyboard into the focused control.</summary>
    public abstract void Type(string text);
    /// <summary>Chooses an item of a list or drop-down by its text.</summary>
    public abstract void Select(string item);
    public abstract void SetChecked(bool on);
    public abstract IReadOnlyList<DesktopElement> FindAll(DesktopSelector selector);
    /// <summary>A picture (PNG) of the control, or null when it cannot be captured.</summary>
    public abstract byte[]? Capture();

    // ---- what the smarter actions use; a driver that cannot tell leaves the defaults ----

    /// <summary>Where the control is on the screen (pixels); null when unknown.</summary>
    public virtual DesktopBounds? Bounds => null;
    /// <summary>The name of the label Windows says belongs to this control (LabeledBy); empty when none.</summary>
    public virtual string LabeledBy => string.Empty;
    /// <summary>The UI framework Windows reports (WinForm, WPF, Win32, XAML, Chrome, Qt, Java …).</summary>
    public virtual string FrameworkId => string.Empty;
    public virtual int ProcessId => 0;
    /// <summary>What the control can do: Invoke, Value, Toggle, SelectionItem, ExpandCollapse, RangeValue, Grid, Table, Scroll …</summary>
    public virtual IReadOnlyList<string> Patterns => [];
    /// <summary>The controls directly inside this one (for the inspector's tree).</summary>
    public virtual IReadOnlyList<DesktopElement> Children() => [];
    public virtual void Expand() => throw new NotSupportedException($"{ControlType} '{Name}' cannot be opened (no ExpandCollapse).");
    public virtual void Collapse() { }
    public virtual bool? Expanded => null;
    /// <summary>Selects this item itself (a tab, a tree item, a list item, a grid row).</summary>
    public virtual void SelectSelf() => Click();
    /// <summary>A progress bar or slider: its value and maximum; null when it has none.</summary>
    public virtual (double Value, double Maximum)? Range => null;
    /// <summary>A grid, list view or table: its column names and rows (cell texts, with the row's control); null when it is none.</summary>
    public virtual DesktopTable? Table() => null;
}

/// <summary>What a grid shows: the column names and every row (the texts of its cells and the row's control, to select it).</summary>
public sealed record DesktopTable(IReadOnlyList<string> Columns, IReadOnlyList<DesktopTableRow> Rows);
public sealed record DesktopTableRow(IReadOnlyList<string> Cells, DesktopElement? Element);

/// <summary>A top-level window.</summary>
public abstract class DesktopWindow : DesktopElement
{
    public abstract string Title { get; }
    public abstract void Close();
    public abstract void BringToFront();
    public abstract void SetBounds(int x, int y, int width, int height);
}

/// <summary>A program the step started.</summary>
public abstract class DesktopProcess : IDisposable
{
    public abstract int Id { get; }
    public abstract bool HasExited { get; }
    public abstract int? ExitCode { get; }
    public abstract void Kill();
    public virtual void Dispose() { }
}

/// <summary>What the Desktop step needs from Windows. The real one (UI Automation through FlaUI) only runs on Windows; the tests use a fake one.</summary>
public interface IDesktopDriver : IDisposable
{
    DesktopProcess Launch(string path, string arguments, string workingDirectory);
    IReadOnlyList<DesktopWindow> Windows();
    byte[]? CaptureScreen();
    /// <summary>Reports every left click of the person on a control of a program (not of this tool) until disposed. Used by the recorder.</summary>
    /// <summary>A real mouse click at this place of the screen (used for pictures found on the screen).</summary>
    void MouseClickAt(int x, int y) => throw new NotSupportedException("Clicking at a place is not available for this driver.");
    IDisposable WatchClicks(Action<DesktopClick> onClick) => throw new NotSupportedException("Recording is not available for this driver.");
    /// <summary>Names the control under the pointer each time the person presses the key (a virtual-key code; nothing is clicked). Null: there was no control there.</summary>
    IDisposable WatchPicks(Action<DesktopClick?> onPick, int key) => throw new NotSupportedException("Picking a control is not available for this driver.");
    /// <summary>The control under the pointer right now (null when there is none, or it is the recorder itself).</summary>
    DesktopClick? DescribeUnderPointer() => throw new NotSupportedException("Picking a control is not available for this driver.");
    /// <summary>Every visible control of one program window (the one whose title contains <paramref name="windowHint"/>, else the top one of another program) with its place on the screen. Used by the pick overlay.</summary>
    /// <summary>Where the program window is now (the one whose title contains <paramref name="windowHint"/>, else the top window of another program); null when there is none or it is minimized.</summary>
    DesktopBounds? WindowBounds(string? windowHint) => throw new NotSupportedException("Following the window is not available for this driver.");
    /// <summary>Makes this program (its process) the one that is recorded, followed by the bar and picked from; null: none yet (the first click in a program locks it).</summary>
    void LockTo(int? processId) { }
    /// <summary>What the recorder is locked to, in words ("Notepad (process 4812)"); null when nothing is locked.</summary>
    string? TargetDescription() => null;
    IReadOnlyList<DesktopField> ListFields(string? windowHint) => throw new NotSupportedException("Picking on screen is not available for this driver.");
    /// <summary>Presses keys: "Ctrl+S", "Alt+F4", "F5", "Enter", "Ctrl+Shift+N".</summary>
    void SendKeys(string keys) => throw new NotSupportedException("Pressing keys is not available for this driver.");
    /// <summary>Reports key combinations the person presses (Ctrl/Alt + a key, F-keys) until disposed. Used by the recorder.</summary>
    IDisposable WatchShortcuts(Action<string> onShortcut) => throw new NotSupportedException("Recording keys is not available for this driver.");
    /// <summary>The newest errors Windows logged for a program (Application log), for a crash: one text each.</summary>
    IReadOnlyList<string> RecentErrors(string processName, DateTime since) => [];
    /// <summary>What the clipboard holds as text.</summary>
    string Clipboard() => throw new NotSupportedException("Reading the clipboard is not available for this driver.");
    /// <summary>The files (DLLs) a process has loaded, to tell what kind of program it is.</summary>
    IReadOnlyList<string> Modules(int processId) => [];
}

/// <summary>A window's place on the screen, in pixels.</summary>
public readonly record struct DesktopBounds(int X, int Y, int Width, int Height);

/// <summary>A control with its rectangle in screen pixels; <see cref="Describe"/> names it when it is picked (asks Windows only then).</summary>
public sealed record DesktopField(int X, int Y, int Width, int Height, Func<DesktopClick?> Describe, string Label = "")
{
    public long Area => (long)Width * Height;
    public bool Contains(int x, int y) => x >= X && y >= Y && x < X + Width && y < Y + Height;

    /// <summary>The field a click at (x, y) means: the smallest one that holds the point (the later one when equally small, which is the deeper one).</summary>
    public static DesktopField? Best(IReadOnlyList<DesktopField> fields, int x, int y)
    {
        DesktopField? best = null;
        foreach (var f in fields) if (f.Width > 0 && f.Height > 0 && f.Contains(x, y) && (best is null || f.Area <= best.Area)) best = f;
        return best;
    }
}

/// <summary>The frame a program is shown in while the step runs: the window of the program is put exactly over the frame's client area.</summary>
public interface IDesktopViewport : IDisposable
{
    /// <summary>The client area of the frame, in screen pixels.</summary>
    (int X, int Y, int Width, int Height) Bounds { get; }
}

public static class DesktopViewports
{
    /// <summary>Opens the frame. The editor sets this (a window); without it a fixed place on the screen is used. Tests replace it.</summary>
    public static Func<string, int, int, IDesktopViewport?> Factory { get; set; } = (_, _, _) => null;

    /// <summary>Used when no frame window can be shown: the program is still put at the same place and size every run.</summary>
    public sealed class FixedViewport(int width, int height) : IDesktopViewport
    {
        public (int X, int Y, int Width, int Height) Bounds => (40, 40, width, height);
        public void Dispose() { }
    }
}

public static class DesktopDrivers
{
    /// <summary>Makes the driver of this computer; tests replace it.</summary>
    public static Func<IDesktopDriver> Factory { get; set; } = () => OperatingSystem.IsWindows()
        ? FlaUiLoader.Create()
        : throw new PlatformNotSupportedException("The Desktop step controls Windows programs, so it only runs on Windows.");
}

/// <summary>
/// The fields of a picker read as a tree by their places: the parent of a field is the smallest field that holds it, its children the fields it holds directly.
/// The picker walks it with the arrow keys (↑ the whole row or grid, ↓ a part of it, ← → the neighbours) and lists everything under the pointer.
/// </summary>
public static class DesktopFieldTree
{
    private static bool Holds(DesktopField outer, DesktopField inner) => !ReferenceEquals(outer, inner) && outer.X <= inner.X && outer.Y <= inner.Y && outer.X + outer.Width >= inner.X + inner.Width && outer.Y + outer.Height >= inner.Y + inner.Height && outer.Area > inner.Area;

    public static DesktopField? Parent(IReadOnlyList<DesktopField> fields, DesktopField field)
        => fields.Where(f => Holds(f, field)).OrderBy(f => f.Area).FirstOrDefault();

    /// <summary>The fields directly inside (whose parent is this one), top to bottom, left to right.</summary>
    public static List<DesktopField> Children(IReadOnlyList<DesktopField> fields, DesktopField field)
        => fields.Where(f => Holds(field, f) && ReferenceEquals(Parent(fields, f), field)).OrderBy(f => f.Y).ThenBy(f => f.X).ToList();

    /// <summary>The next (or previous) field with the same parent.</summary>
    public static DesktopField? Sibling(IReadOnlyList<DesktopField> fields, DesktopField field, int step)
    {
        var parent = Parent(fields, field);
        var siblings = parent is null ? fields.Where(f => Parent(fields, f) is null).OrderBy(f => f.Y).ThenBy(f => f.X).ToList() : Children(fields, parent);
        var i = siblings.FindIndex(f => ReferenceEquals(f, field));
        return i < 0 || siblings.Count < 2 ? null : siblings[(i + step + siblings.Count) % siblings.Count];
    }

    /// <summary>Every field under the point, the smallest first.</summary>
    public static List<DesktopField> Stack(IReadOnlyList<DesktopField> fields, int x, int y)
        => fields.Where(f => f.Width > 0 && f.Height > 0 && f.Contains(x, y)).OrderBy(f => f.Area).ToList();

    /// <summary>For a label: the field a person would fill in next to it (to the right on the same line, else just below).</summary>
    public static DesktopField? NextTo(IReadOnlyList<DesktopField> fields, DesktopField label)
    {
        DesktopField? best = null; var bestScore = double.MaxValue;
        foreach (var f in fields)
        {
            if (ReferenceEquals(f, label) || Holds(f, label) || Holds(label, f)) continue;
            double score;
            var sameLine = f.Y < label.Y + label.Height && f.Y + f.Height > label.Y;
            if (sameLine && f.X >= label.X + label.Width - 4 && f.X - (label.X + label.Width) < 400) score = f.X - (label.X + label.Width);
            else if (f.Y >= label.Y + label.Height - 4 && f.Y - (label.Y + label.Height) < 60 && Math.Abs(f.X - label.X) < 120) score = 1000 + f.Y - label.Y;
            else continue;
            if (score < bestScore) { bestScore = score; best = f; }
        }
        return best;
    }
}
