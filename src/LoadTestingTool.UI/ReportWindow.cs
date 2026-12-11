using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace LoadTestingTool.UI;

/// <summary>"Report…": choose which instances, testcases, dates and results go into a report, and save it as HTML or PDF.</summary>
public sealed class ReportWindow : Window
{
    private readonly IReadOnlyList<InstanceInfo> _instances;
    private readonly Func<IEnumerable<InstanceInfo>, ReportFilter, List<ReportRun>> _collect;
    private readonly TextBox _title = new() { Text = "Test report", Tag = "report-title", MinWidth = 260 };
    private readonly TextBox _instance = new() { Watermark = "Instance names (& and |)", Tag = "report-instance", MinWidth = 220 };
    private readonly TextBox _testcase = new() { Watermark = "Testcase", Tag = "report-testcase", MinWidth = 160 };
    private readonly TextBox _environment = new() { Watermark = "Environment", Tag = "report-environment", MinWidth = 120 };
    private readonly ComboBox _status = new() { ItemsSource = new[] { "all results", "passed runs only", "failed runs only" }, SelectedIndex = 0, Tag = "report-status", MinWidth = 150 };
    private readonly CalendarDatePicker _from = new() { Watermark = "From date", SelectedDateFormat = CalendarDatePickerFormat.Custom, CustomDateFormatString = "yyyy-MM-dd", Tag = "report-from", Width = 150 };
    private readonly CalendarDatePicker _to = new() { Watermark = "To date", SelectedDateFormat = CalendarDatePickerFormat.Custom, CustomDateFormatString = "yyyy-MM-dd", Tag = "report-to", Width = 150 };
    private readonly ComboBox _runs = new() { ItemsSource = new[] { "newest run of each instance", "every run in the dates" }, SelectedIndex = 0, Tag = "report-runs", MinWidth = 220 };
    private readonly CheckBox _allSteps = new() { Content = "Every step (not only the failed ones)", Tag = "report-all-steps" };
    private readonly CheckBox _timings = new() { Content = "Durations (avg, p95)", IsChecked = true, Tag = "report-timings" };
    private readonly StackPanel _list = new() { Spacing = 2 };
    private readonly TextBlock _status2 = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Tag = "report-message" };
    private readonly Dictionary<InstanceInfo, CheckBox> _ticks = [];

    public ReportWindow(IReadOnlyList<InstanceInfo> instances, Func<IEnumerable<InstanceInfo>, ReportFilter, List<ReportRun>> collect)
    {
        _instances = instances; _collect = collect;
        Title = "Report"; Width = 860; Height = 700;
        var filters = new WrapPanel { Margin = new Thickness(0, 6) };
        foreach (var control in new Control[] { _instance, _testcase, _environment, _status, _from, _to, _runs }) { control.Margin = new Thickness(0, 0, 8, 6); filters.Children.Add(control); }
        _instance.TextChanged += (_, _) => RenderList();
        var all = new Button { Content = "Select shown", Tag = "report-select" }; all.Click += (_, _) => { foreach (var (item, box) in _ticks) if (box.IsVisible) box.IsChecked = true; };
        var none = new Button { Content = "Clear", Tag = "report-clear" }; none.Click += (_, _) => { foreach (var box in _ticks.Values) box.IsChecked = false; };
        var html = new Button { Content = "Save HTML…", Tag = "report-html" }; html.Click += async (_, _) => await SaveAsync(false);
        var pdf = new Button { Content = "Save PDF…", Tag = "report-pdf" }; pdf.Click += async (_, _) => await SaveAsync(true);
        var close = new Button { Content = "Close" }; close.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0), Children = { html, pdf, close } };
        var top = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 4,
            Children =
            {
                new TextBlock { Text = "Report of instances and runs", FontSize = 20, FontWeight = Avalonia.Media.FontWeight.SemiBold },
                new TextBlock { Text = "Choose the instances (tick them), narrow the runs with the filters, then save the report as an HTML file or a PDF.", Opacity = .7, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new TextBlock { Text = "Title", VerticalAlignment = VerticalAlignment.Center }, _title } },
                filters,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { _allSteps, _timings } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0), Children = { all, none } },
            },
        };
        var bottom = new StackPanel { Margin = new Thickness(14, 0, 14, 14), Children = { _status2, buttons } };
        var layout = new DockPanel();
        DockPanel.SetDock(top, Dock.Top); DockPanel.SetDock(bottom, Dock.Bottom);
        layout.Children.Add(top); layout.Children.Add(bottom);
        layout.Children.Add(new ScrollViewer { Content = _list, Margin = new Thickness(14, 0) });
        Content = layout;
        foreach (var instance in _instances) { var box = new CheckBox { Content = instance.Name, IsChecked = false, Tag = "report-instance-" + instance.Name }; _ticks[instance] = box; _list.Children.Add(box); }
        RenderList();
    }

    private void RenderList()
    {
        var shown = 0;
        foreach (var (instance, box) in _ticks) { box.IsVisible = ReportFilter.Match(instance.Name, _instance.Text ?? string.Empty); if (box.IsVisible) shown++; }
        _status2.Text = _instances.Count == 0 ? "There are no instances." : $"{shown} of {_instances.Count} instance(s) shown.";
    }

    public ReportFilter Filter() => new()
    {
        Instance = (_instance.Text ?? string.Empty).Trim(), Testcase = (_testcase.Text ?? string.Empty).Trim(), Environment = (_environment.Text ?? string.Empty).Trim(),
        Status = _status.SelectedIndex switch { 1 => "passed", 2 => "failed", _ => "all" }, From = _from.SelectedDate, To = _to.SelectedDate, LatestOnly = _runs.SelectedIndex == 0,
    };

    public ReportOptions Options(ReportFilter filter) => new() { Title = string.IsNullOrWhiteSpace(_title.Text) ? "Test report" : _title.Text.Trim(), FilterText = filter.Describe(), AllSteps = _allSteps.IsChecked == true, Timings = _timings.IsChecked == true };

    /// <summary>Builds the report of the ticked instances and writes it to the file (.pdf makes a PDF, anything else HTML). Returns how many runs it holds.</summary>
    public int Create(string file)
    {
        var chosen = _ticks.Where(p => p.Value.IsChecked == true && p.Value.IsVisible).Select(p => p.Key).ToList();
        var filter = Filter();
        var runs = _collect(chosen, filter);
        var options = Options(filter);
        if (file.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) ReportPdf.Write(runs, options, file);
        else File.WriteAllText(file, ReportBuilder.ToHtml(runs, options), new System.Text.UTF8Encoding(false));
        return runs.Count;
    }

    private async Task SaveAsync(bool pdf)
    {
        if (!_ticks.Any(p => p.Value.IsChecked == true && p.Value.IsVisible)) { _status2.Text = "Tick at least one instance first."; return; }
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = pdf ? "Save the report as PDF" : "Save the report as HTML", SuggestedFileName = $"report-{DateTime.Now:yyyyMMdd-HHmm}.{(pdf ? "pdf" : "html")}", DefaultExtension = pdf ? "pdf" : "html" });
        if (file is null || Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(file) is not { } path) return;
        _status2.Text = "Reading the runs…";
        try
        {
            var count = await Task.Run(() => Create(path));
            _status2.Text = count == 0 ? $"Saved {file.Name}, but no run matched the filters, so the report is empty." : $"Saved {file.Name}: {count} run{(count == 1 ? "" : "s")}.";
        }
        catch (Exception ex) { _status2.Text = "Cannot make the report: " + ex.Message; }
    }
}
