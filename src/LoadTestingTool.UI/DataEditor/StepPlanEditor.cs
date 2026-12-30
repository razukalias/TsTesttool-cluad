using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using LoadTestingTool.Editing;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>One step type in the picker: what it is stored as, its label and one line on what it is for.</summary>
public sealed record StepTypeChoice(string Type, string Label, string Hint);

/// <summary>
/// The steps of a new testcase (or the one new step): a list of chosen steps, each with its name and the one quick field its type has,
/// and below it the step types in groups to add from. Used by New instance, New testcase (the + on an instance) and Add step (the + on a testcase).
/// </summary>
public sealed class StepPlanEditor : UserControl
{
    public static IReadOnlyList<(string Group, IReadOnlyList<StepTypeChoice> Types)> Catalog { get; } =
    [
        ("Web and API", [
            new("HTTP", "HTTP / REST", "Send a request to a REST or other HTTP API and check the answer."),
            new("GraphQL", "GraphQL", "Send a GraphQL query or mutation."),
            new("WCF", "SOAP (WCF)", "Call a SOAP or WCF service."),
            new("WebSocket", "WebSocket / SignalR", "Keep a live connection open, send to it and wait for the messages the server pushes."),
            new("Web", "Browser", "Drive a web page in a real browser; record it by clicking through it."),
        ]),
        ("Data and apps", [
            new("SQL", "SQL", "Run a query or command against a database and check the rows."),
            new("File", "File", "Read or write a file in the suite folder."),
            new("Desktop", "Desktop app", "Drive a Windows program; record it by clicking through it."),
            new("FileServer", "SFTP / FTP / shared folder", "Put a file on a server or in a shared folder, wait for one, and read or fetch it."),
            new("Queue", "Message queue", "Send a message, or wait for the one your system sends: RabbitMQ, Azure Service Bus, Kafka, MSMQ."),
            new("Program", "Program / PowerShell", "Run a program, a PowerShell script or a command and check its exit code and output."),
            new("Mail", "Mail", "Wait for, read or send an e-mail."),
        ]),
        ("Flow", [
            new("If", "If", "Run the steps inside it only when a condition holds."),
            new("While", "While", "Repeat the steps inside it while a condition holds."),
            new("For", "For", "Repeat the steps inside it a number of times."),
            new("ForEach", "For each", "Repeat the steps inside it for each item of a list or file."),
            new("Poll", "Poll", "Ask again until the answer is what you expect."),
            new("Call", "Call testcase", "Run another testcase as one step."),
            new("Transaction", "Transaction", "Time a group of steps as one."),
        ]),
        ("Other", [
            new("Script", "Script", "Your own C# code."),
            new("ActionManual", "Manual check", "A person confirms something while the run waits."),
        ]),
    ];

    private sealed class Row
    {
        public required string Type { get; init; }
        public TextBox Name { get; } = new() { Width = 150, Tag = "plan-step-name" };
        public TextBox? Quick { get; init; }
        public ComboBox? Method { get; init; }
        public CheckBox? Record { get; init; }
        public PlannedStep ToPlan() => new(Type, Name.Text ?? string.Empty, Quick?.Text ?? string.Empty, Method?.SelectedItem as string ?? "GET", Record?.IsChecked == true);
    }

    private readonly List<Row> _rows = [];
    private readonly StackPanel _list = new() { Spacing = 4 };
    private readonly TextBlock _empty = new() { Text = "No steps yet: pick a type below.", Opacity = .6, FontSize = 12.5, Tag = "plan-empty" };
    private readonly bool _single;
    private readonly Func<IEnumerable<string>> _taken;

    /// <param name="taken">Step names the workbook already has (the suggested names avoid them).</param>
    /// <param name="single">One step only (Add step): picking a type replaces the chosen one.</param>
    public StepPlanEditor(Func<IEnumerable<string>>? taken = null, bool single = false)
    {
        _taken = taken ?? (() => []);
        _single = single;
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = single ? "Step" : "Steps (they run in this order)", FontSize = 12, Opacity = .75 });
        panel.Children.Add(new Border { BorderBrush = DashboardStyle.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10), Child = new StackPanel { Spacing = 4, Children = { _empty, _list } } });
        foreach (var (group, types) in Catalog)
        {
            panel.Children.Add(new TextBlock { Text = group, FontSize = 11.5, Opacity = .6, Margin = new Thickness(0, 4, 0, 0) });
            var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var choice in types)
            {
                var button = new Button { Content = choice.Label, Tag = "plan-type-" + choice.Type, Margin = new Thickness(0, 0, 6, 6), FontSize = 12.5 };
                ToolTip.SetTip(button, choice.Hint);
                button.Click += (_, _) => Add(choice.Type);
                wrap.Children.Add(button);
            }
            panel.Children.Add(wrap);
        }
        Content = panel;
        Draw();
    }

    /// <summary>The steps as chosen, in order.</summary>
    public IReadOnlyList<PlannedStep> Plan => _rows.Select(r => r.ToPlan()).ToList();

    public event Action? Changed;

    /// <summary>Adds a step of this type with a suggested name (replaces the step in single mode).</summary>
    public void Add(string type)
    {
        if (_single) _rows.Clear();
        var label = StepPlan.QuickLabel(type);
        var row = new Row
        {
            Type = type,
            Quick = label is null ? null : new TextBox { Width = 230, Watermark = label + (StepPlan.QuickRequired(type) || type is "SQL" or "Desktop" ? "" : " (optional)"), Tag = "plan-step-quick" },
            Method = type == "HTTP" ? new ComboBox { ItemsSource = StepOptions.Verbs, SelectedIndex = 0, Tag = "plan-step-method", MinWidth = 90 } : null,
            Record = StepPlan.CanRecord(type) ? new CheckBox { Content = "record after", IsChecked = true, Tag = "plan-step-record" } : null,
        };
        row.Name.Text = StepPlan.SuggestName(type, _taken().Concat(_rows.Select(r => r.Name.Text ?? string.Empty)));
        _rows.Add(row);
        Draw();
        Changed?.Invoke();
    }

    private void Draw()
    {
        foreach (var old in _list.Children.OfType<Panel>()) old.Children.Clear();   // the boxes of a step move to its new line
        _list.Children.Clear();
        _empty.IsVisible = _rows.Count == 0;
        for (var i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            var at = i;
            var label = Catalog.SelectMany(g => g.Types).First(t => t.Type == row.Type).Label;
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Tag = "plan-step" };
            if (!_single) line.Children.Add(new TextBlock { Text = (i + 1).ToString(), Width = 18, Opacity = .55, VerticalAlignment = VerticalAlignment.Center });
            line.Children.Add(new TextBlock { Text = label, Width = 100, FontWeight = Avalonia.Media.FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            line.Children.Add(row.Name);
            if (row.Method is not null) line.Children.Add(row.Method);
            if (row.Quick is not null) line.Children.Add(row.Quick);
            if (row.Record is not null) line.Children.Add(row.Record);
            if (!_single)
            {
                var up = new Button { Content = "↑", Tag = "plan-step-up", IsVisible = i > 0 }; up.Click += (_, _) => Move(at, -1);
                var down = new Button { Content = "↓", Tag = "plan-step-down", IsVisible = i < _rows.Count - 1 }; down.Click += (_, _) => Move(at, 1);
                var remove = new Button { Content = "✕", Tag = "plan-step-remove" }; remove.Click += (_, _) => { _rows.RemoveAt(at); Draw(); Changed?.Invoke(); };
                ToolTip.SetTip(remove, "Remove this step");
                line.Children.Add(up); line.Children.Add(down); line.Children.Add(remove);
            }
            _list.Children.Add(line);
        }
    }

    private void Move(int at, int by)
    {
        var to = at + by;
        if (to < 0 || to >= _rows.Count) return;
        (_rows[at], _rows[to]) = (_rows[to], _rows[at]);
        Draw();
        Changed?.Invoke();
    }
}

/// <summary>New testcase (the + on an instance) or Add step (the + on a testcase): a name for the testcase, and the steps picked from the step types.</summary>
public sealed class StepPlanWindow : Window
{
    private readonly TextBox? _testcase;
    private readonly TextBlock _message = new() { Foreground = DashboardStyle.Red, Tag = "plan-message" };
    public StepPlanEditor Steps { get; }
    /// <summary>The result: the testcase name (New testcase) and the steps; null when cancelled.</summary>
    public (string Testcase, IReadOnlyList<PlannedStep> Steps)? Result { get; private set; }

    public StepPlanWindow(bool newTestcase, Func<IEnumerable<string>> takenSteps, string? suggestedTestcase = null)
    {
        Title = newTestcase ? "New testcase" : "Add step";
        Width = 760; Height = newTestcase ? 640 : 560; MinWidth = 620; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Steps = new StepPlanEditor(takenSteps, single: !newTestcase);
        var form = new StackPanel { Spacing = 10 };
        form.Children.Add(DashboardStyle.Text(Title, 20, true));
        if (newTestcase)
        {
            _testcase = new TextBox { Text = suggestedTestcase ?? string.Empty, Watermark = "Testcase name, for example Login", Tag = "plan-testcase" };
            form.Children.Add(new StackPanel { Spacing = 4, Children = { DashboardStyle.Text("Testcase name", 12, false, DashboardStyle.Muted), _testcase } });
        }
        form.Children.Add(Steps);
        if (newTestcase) form.Children.Add(DashboardStyle.Text("Data: one row R1 with only its Data ID. REQUEST and EXPECTED columns come when you bind a field, add a check or press + column.", 11.5, false, DashboardStyle.Muted));
        form.Children.Add(_message);
        var create = DashboardStyle.Action(newTestcase ? "Create testcase" : "Add step", () =>
        {
            var plan = Steps.Plan;
            if (_testcase is not null && string.IsNullOrWhiteSpace(_testcase.Text)) { _message.Text = "Enter a name for the testcase."; return; }
            if (plan.Count == 0) { _message.Text = newTestcase ? "Pick at least one step type below." : "Pick a step type."; return; }
            if (StepPlan.Problem(plan) is { } missing) { _message.Text = missing; return; }
            Result = ((_testcase?.Text ?? string.Empty).Trim(), plan);
            Close(Result);
        }, "primary");
        create.Tag = "plan-create";
        Steps.Changed += () => _message.Text = string.Empty;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { DashboardStyle.Action("Cancel", () => Close(null)), create } };
        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Margin = new Thickness(20) };
        root.Children.Add(new ScrollViewer { Content = form }); Grid.SetRow(buttons, 1); root.Children.Add(buttons);
        Content = root;
    }
}
