using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace LoadTestingTool.UI;

/// <summary>Shows a message box of the recorded page (alert, confirm, prompt) to the person and returns what they chose: OK or Cancel, and the typed text of a prompt.</summary>
public sealed class PageDialogWindow : Window
{
    private readonly TextBox? _text;
    public (bool Accept, string? Text) Answer { get; private set; } = (false, null);

    public PageDialogWindow(string kind, string message, string? defaultText)
    {
        Title = kind switch { "confirm" => "The page asks", "prompt" => "The page asks for a text", "beforeunload" => "The page asks before it is left", _ => "Message from the page" };
        Width = 420; SizeToContent = SizeToContent.Height; Topmost = true; CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Tag = "page-dialog-message" });
        if (kind == "prompt") { _text = new TextBox { Text = defaultText ?? string.Empty, Tag = "page-dialog-text" }; panel.Children.Add(_text); }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        var ok = new Button { Content = "OK", Tag = "page-dialog-ok", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => { Answer = (true, _text?.Text); Close(); };
        buttons.Children.Add(ok);
        if (kind != "alert")
        {
            var cancel = new Button { Content = "Cancel", Tag = "page-dialog-cancel", IsCancel = true, MinWidth = 80 };
            cancel.Click += (_, _) => { Answer = (false, null); Close(); };
            buttons.Children.Add(cancel);
        }
        panel.Children.Add(buttons);
        Content = panel;
    }

    /// <summary>Shows the box (over the recorder) and waits for the person's answer; closing the window counts as Cancel (OK for an alert, which has no other answer).</summary>
    public static async Task<(bool Accept, string? Text)> AskAsync(Window owner, string kind, string message, string? defaultText)
    {
        var window = new PageDialogWindow(kind, message, defaultText);
        await window.ShowDialog(owner);
        return kind == "alert" ? (true, null) : window.Answer;
    }
}
