using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>The view modes as one row of joined buttons (Table · Config · Records · JSON); the chosen one is highlighted. Same as the view-mode droplist.</summary>
public sealed class ViewModeBar : UserControl
{
    private static readonly (string Text, string Tip)[] Modes =
    [
        ("▦  Table", "Table view: the rows of the request and response sheets, one row per data row"),
        ("⚙  Config", "Config edit mode: the steps of the testcase and their settings"),
        ("☰  Records", "Record view: one data row at a time, as a form"),
        ("{ }  JSON", "JSON view: the testcase as JSON"),
    ];
    private readonly List<Button> _buttons = [];
    private DataEditorViewModel? _vm;

    public ViewModeBar()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0, Tag = "view-mode-bar" };
        for (var i = 0; i < Modes.Length; i++)
        {
            var index = i;
            var button = new Button
            {
                Content = Modes[i].Text, Tag = "view-mode-" + i, MinHeight = 36, Padding = new Thickness(14, 4),
                CornerRadius = new CornerRadius(i == 0 ? 8 : 0, i == Modes.Length - 1 ? 8 : 0, i == Modes.Length - 1 ? 8 : 0, i == 0 ? 8 : 0),
                Margin = new Thickness(i == 0 ? 0 : -1, 0, 0, 0),
            };
            ToolTip.SetTip(button, Modes[i].Tip);
            button.Click += (_, _) => { if (_vm is not null) _vm.ViewModeIndex = index; };
            _buttons.Add(button);
            row.Children.Add(button);
        }
        Content = row;
        DataContextChanged += (_, _) =>
        {
            if (_vm is not null) _vm.PropertyChanged -= Changed;
            _vm = DataContext as DataEditorViewModel;
            if (_vm is not null) _vm.PropertyChanged += Changed;
            Show();
        };
    }

    private void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName is nameof(DataEditorViewModel.ViewModeIndex) or null) Show(); }

    private void Show()
    {
        var chosen = _vm?.ViewModeIndex ?? 0;
        for (var i = 0; i < _buttons.Count; i++)
        {
            if (i == chosen) { if (!_buttons[i].Classes.Contains("primary")) _buttons[i].Classes.Add("primary"); }
            else _buttons[i].Classes.Remove("primary");
        }
    }
}
