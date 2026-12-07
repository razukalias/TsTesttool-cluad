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
        return new FlaUiProcess(Process.Start(info) ?? throw new InvalidOperationException($"Could not start '{path}'."));
    }

    public IReadOnlyList<DesktopWindow> Windows()
        => _automation.GetDesktop().FindAllChildren(f => f.ByControlType(ControlType.Window)).Select(e => (DesktopWindow)new FlaUiWindow(e)).ToList();

    public byte[]? CaptureScreen()
    {
        try { return FlaUiElement.Png(FlaUI.Core.Capturing.Capture.Screen().Bitmap); }
        catch (Exception) { return null; }
    }

    public void Dispose() => _automation.Dispose();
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
        element.Click();
    }

    public override void MouseClick() => element.Click();
    public override void DoubleClick() => element.DoubleClick();
    public override void RightClick() => element.RightClick();
    public override void Focus() => element.Focus();

    public override void SetText(string text)
    {
        if (element.Patterns.Value.PatternOrDefault is { } value && !value.IsReadOnly.ValueOrDefault) { value.SetValue(text); return; }
        element.Focus();
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        Keyboard.Type(text);
    }

    public override void Type(string text) => Keyboard.Type(text);

    public override void Select(string item)
    {
        if (element.ControlType == FlaUI.Core.Definitions.ControlType.ComboBox) { element.AsComboBox().Select(item); return; }
        var found = element.FindFirstDescendant(f => f.ByName(item)) ?? throw new InvalidOperationException($"'{item}' is not in {ControlType} '{Name}'.");
        if (found.Patterns.SelectionItem.PatternOrDefault is { } selection) selection.Select(); else found.Click();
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
