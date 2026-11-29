using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>Asks for a password (hidden while typing). The caller encrypts it; nothing is written by this window.</summary>
public sealed class PasswordPromptWindow : Window
{
    private readonly TextBox _box = new() { PasswordChar = '•', Watermark = "Password", MinWidth = 280, Tag = "password-box" };
    private string? _result;

    public PasswordPromptWindow(string title)
    {
        Title = title; Width = 420; SizeToContent = SizeToContent.Height; CanResize = false; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var ok = new Button { Content = "Save password", Tag = "password-ok" };
        var cancel = new Button { Content = "Cancel" };
        ok.Click += (_, _) => { _result = _box.Text ?? string.Empty; Close(); };
        cancel.Click += (_, _) => Close();
        _box.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) { _result = _box.Text ?? string.Empty; Close(); } };
        Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10,
            Children =
            {
                new TextBlock { Text = "The password is encrypted for this computer and user before it is written to the workbook.", TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                _box,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } },
            },
        };
    }

    internal TextBox Box => _box;
    internal void Accept() { _result = _box.Text ?? string.Empty; Close(); }

    public static async Task<string?> AskAsync(Window owner, string title)
    {
        var window = new PasswordPromptWindow(title);
        await window.ShowDialog(owner);
        return window._result;
    }
}
