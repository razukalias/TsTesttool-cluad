using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Extensions.Configuration;

namespace LoadTestingTool.UI;

public sealed class InstanceInfo
{
    public bool Selected { get; set; }
    public string Name { get; set; } = string.Empty;
    public string FolderPath { get; set; } = string.Empty;
    public string WorkbookPath { get; set; } = string.Empty;
    public string Status { get; set; } = "Ready";
    public string LastEvent { get; set; } = "No results yet";
    public string TestcaseSelection { get; set; } = "0";
    public string StepSelectionJson { get; set; } = "";
    public IReadOnlyList<TestcaseOption> TestcaseOptions { get; set; } = [];
    public string SelectionReadError { get; set; } = "";
    public string RowsExecutionMode { get; set; } = "parallel";
    public int MaxParallelRows { get; set; } = 100;
    public int Iterations { get; set; } = 1;
    public int ParallelRowStartIntervalMs { get; set; }
    public int IterationIntervalMs { get; set; }
    public bool SpoolResultsToDisk { get; set; } = true;
    public bool GenerateResults { get; set; } = true;
    /// <summary>Debug, for this session only: a run of this instance saves a picture before every Browser action (hidden browsers) and shows them in a window.</summary>
    public bool RecordActionPictures { get => ActionPicturesSetting.Get(Name); set => ActionPicturesSetting.Set(Name, value); }
    /// <summary>Where the pictures of a run go: Logs/ActionPictures/&lt;run id&gt;.</summary>
    public string ActionPicturesFolder(string runId) => Path.Combine(LogsFolder, "ActionPictures", runId);
    /// <summary>The run's picture switch (on/off while it runs: Show actions now, Pause and Stop pictures).</summary>
    public string ActionPicturesSwitch(string runId) => Path.Combine(LogsFolder, "ActionPictures", runId + ".switch");
    public bool GenerateAggregateHistory { get; set; }
    public bool GenerateRowHistory { get; set; } = true;
    public Reporting.HistoryStorage HistoryStorage { get; set; } = Reporting.HistoryStorage.Files;
    public int HistoryRetentionDays { get; set; }
    public int HistoryRetentionRuns { get; set; }
    public int HistoryRetentionMaxMb { get; set; }
    public bool HistoryLogsInDatabase { get; set; } = true;
    public bool HistoryDeleteLogFiles { get; set; }
    public bool InternalLoggingEnabled { get; set; } = true;
    public bool SaveRequestBodyToHistory { get; set; } = true;
    public bool SaveResponseBodyToHistory { get; set; } = true;
    public bool MaskSensitiveData { get; set; } = true;
    public string HistoryDetail { get; set; } = Reporting.HistoryProfiles.DetailAll;
    public int HistorySampleEvery { get; set; } = Reporting.HistoryProfiles.DefaultSampleEvery;
    public bool InternalLogErrorsOnly { get; set; }
    public Dictionary<string, bool> HistorySheets { get; } = HistorySheetDefaults();
    public bool RunEnvironmentsParallel { get; set; }
    public string EnvironmentSelection { get; set; } = "";
    public string EnvironmentSelectionJson { get; set; } = "";
    public bool HasAppliedSelection { get; set; }
    public string DataIdSelection { get; set; } = "";
    public Dictionary<int, List<string>> DataIdOptions { get; } = [];
    public List<string> EnvironmentOptions { get; } = [];
    public Process? Process { get; set; }
    public long EventPosition { get; set; }
    public int EventLineIndex { get; set; }
    public Dictionary<string, int> EventLinePositions { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string CurrentRunFolder { get; set; } = string.Empty;
    public string CurrentRunId { get; set; } = string.Empty;
    public List<AssertionInfo> Assertions { get; } = [];
    public List<DashboardRequest> Requests { get; } = [];
    public List<ActionManualInfo> ManualActions { get; } = [];
    public List<RunIssueInfo> Issues { get; } = [];
    public List<string> EventMessages { get; } = [];
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public int? CompletedRequests { get; set; }
    public double? AverageMs { get; set; }
    public long? P95Ms { get; set; }
    public double? RequestsPerSecond { get; set; }
    public string ResultsFolder => Path.Combine(FolderPath, "Results");
    public string HistoryFolder => Path.Combine(FolderPath, "History");
    public string TemplatesFolder => Path.Combine(FolderPath, "Templates");
    public string LogsFolder => Path.Combine(FolderPath, "Logs");
    public string InstanceId => Name;

    private static Dictionary<string, bool> HistorySheetDefaults() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["RunSummary"] = true, ["Metrics"] = true, ["TestcaseSummary"] = true, ["RequestHistory"] = true,
        ["RuntimeReferenceErrors"] = true, ["AssertionHistory"] = true, ["Variables"] = true,
        ["CorrelationHistory"] = true, ["DataEngineRequestRows"] = true, ["DataEngineConfig"] = true,
        ["Config"] = true, ["Request"] = true, ["Response"] = true
    };
}

public sealed class RunIssueInfo
{
    public string IssueId { get; init; } = Guid.NewGuid().ToString("N");
    public string Severity { get; init; } = "Error";
    public string Category { get; init; } = "Runner";
    public string Message { get; init; } = string.Empty;
    public string Environment { get; init; } = string.Empty;
    public string Testcase { get; init; } = string.Empty;
    public string DataId { get; init; } = string.Empty;
    public string StepName { get; init; } = string.Empty;
    /// <summary>True when the issue only repeats a failed request that the step timeline and status icons already show.</summary>
    public bool FromRequest { get; init; }
    public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.Now;
    public string Identity => $"{Category}|{Severity}|{Environment}|{Testcase}|{DataId}|{StepName}|{Message}";
}

public sealed class ActionManualInfo
{
    public string RequestId { get; init; } = string.Empty;
    public int TestcaseIndex { get; init; }
    public string Testcase { get; init; } = string.Empty;
    public string DataId { get; init; } = string.Empty;
    public string StepName { get; init; } = string.Empty;
    public string Environment { get; init; } = string.Empty;
    public string ManualInfo { get; set; } = string.Empty;
    public int TimeoutMinutes { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public string ControlFolder { get; set; } = string.Empty;
    public string Status { get; set; } = "Pending";
    public string Comment { get; set; } = string.Empty;
    public string Identity => $"{TestcaseIndex}|{Testcase}|{DataId}|{StepName}|{Environment}";
}

public sealed class AssertionInfo
{
    public bool Selected { get; set; }
    public int TestcaseIndex { get; init; }
    public string Testcase { get; init; } = string.Empty;
    public string DataId { get; init; } = string.Empty;
    public string StepName { get; init; } = string.Empty;
    public string ResponsePath { get; set; } = string.Empty;
    public string ResponseHeader { get; set; } = string.Empty;
    public string AssertionVerb { get; set; } = string.Empty;
    public string AssertionType { get; set; } = string.Empty;
    public string AssertionMeaning { get; set; } = string.Empty;
    public string ExpectedValue { get; set; } = string.Empty;
    public string ActualValue { get; init; } = string.Empty;
    public string Result { get; set; } = string.Empty;
    /// <summary>What the run recorded (before the workbook's bug tags were looked at again), or empty while nothing was changed.</summary>
    public string RunResult { get; set; } = string.Empty;
    public bool RunKnownBug { get; set; }
    public string FailureMessage { get; init; } = string.Empty;
    public string ExtractVariable { get; set; } = string.Empty;
    public string Environment { get; init; } = string.Empty;
    public int ExcelRowNumber { get; init; }
    public int ExpectedValueColumn { get; init; }
    /// <summary>The cell carries a &lt;bug: …&gt; tag for this environment: a failure is a known bug (Result KNOWN_BUG), a pass means it may be fixed.</summary>
    public bool KnownBug { get; set; }
    public string BugDescription { get; set; } = string.Empty;
    public string BugEnvironments { get; set; } = string.Empty;
}

internal sealed record AssertionSnapshot(
    string Environment,
    string Testcase,
    string DataId,
    string StepName,
    string ResponsePath,
    string AssertionVerb,
    string ExpectedValue,
    string ActualValue,
    string Result,
    string FailureMessage);

internal sealed record AssertionComparisonKey(
    string Testcase,
    string DataId,
    string StepName,
    string ResponsePath,
    string AssertionVerb);

public sealed partial class MainWindow : Window
{
    private readonly UiConfig _config;
    private readonly ObservableCollection<InstanceInfo> _instances = [];
    private readonly ListBox _instanceList = new();
    private readonly TextBlock _details = new();
    private readonly StackPanel _assertionItems = new() { Orientation = Orientation.Vertical };
    private readonly CheckBox _failedOnly = new() { Content = "Show failed only", IsChecked = true };
    private readonly MultiFilter _environmentFilter = new("Environment");
    private readonly MultiFilter _assertionTestcaseFilter = new("Testcase");
    private readonly MultiFilter _assertionStepFilter = new("Step");
    private readonly MultiFilter _assertionResultFilter = new("Result");
    private readonly MultiFilter _assertionVerbFilter = new("Verb");
    private readonly TextBox _assertionExclude = new() { Watermark = "Exclude: term1 & term2…", Width = 230, Tag = "assertion-exclude" };
    private readonly MultiFilter _overviewStepStatus = new("Status");
    private readonly MultiFilter _overviewStepEnvironment = new("Environment");
    private readonly MultiFilter _overviewStepTestcase = new("Testcase");
    private readonly MultiFilter _overviewStepName = new("Step");
    private readonly MultiFilter _overviewStepAgent = new("Agent") { Tag = "overview-agent" };
    private readonly TextBox _overviewStepFilter = new() { Width = 230, Watermark = "Show: assertion text, term1 & term2…", Tag = "overview-include" };
    private readonly TextBox _overviewStepExclude = new() { Width = 230, Watermark = "Exclude: term1 & term2…", Tag = "overview-exclude" };
    private bool _overviewStepFilterRefreshing;
    private InstanceInfo? _selectedInstance;
    private readonly DispatcherTimer _timer;

    public MainWindow()
    {
        Title = ProductNames.Name;
        Width = 1250;
        Height = 700;
        _config = LoadConfig();
        // the recorders' browsers sign in with the Windows account on the sites the settings file names (WindowsSignInSites)
        try
        {
            if (File.Exists(_config.SettingsFile) && System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(_config.SettingsFile))?["WindowsSignInSites"]?.ToString() is { Length: > 0 } sites)
                LoadTestingTool.Execution.BrowserLaunch.WindowsSignInSites = sites;
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { }
        UiLog("UI started.");
        DataEditor.ShownRunChoice.Subscribe(this, static (window, key, runId) => window.OnShownRunChosen(key, runId));
        BuildLayout();
        RefreshInstances();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => PollEvents();
        _timer.Start();
        UiLog($"UI initialized. instancesRoot={Path.GetFullPath(_config.InstancesRoot)}; uiLog={Path.GetFullPath(_config.UiLogFile)}; pollIntervalMs=500");
    }

    private Control CreateAssertionRow(AssertionInfo assertion)
    {
        var check = new CheckBox { IsChecked = assertion.Selected, VerticalAlignment = VerticalAlignment.Top };
        check.IsCheckedChanged += (_, _) => assertion.Selected = check.IsChecked == true;
        var type = string.IsNullOrWhiteSpace(assertion.AssertionType) ? AssertionSemanticsUi.Type(assertion.AssertionVerb, assertion.ActualValue, assertion.FailureMessage) : assertion.AssertionType;
        var meaning = string.IsNullOrWhiteSpace(assertion.AssertionMeaning) ? AssertionSemanticsUi.Meaning(assertion.AssertionVerb, assertion.ActualValue, assertion.FailureMessage) : assertion.AssertionMeaning;
        var accent = assertion.Result == "PASS" ? DashboardStyle.Green : assertion.Result == "KNOWN_BUG" ? DashboardStyle.Brush("#F6C76B") : DashboardStyle.Red;
        var head = new WrapPanel { Children =
        {
            DashboardStyle.Badge(assertion.Result == "PASS" ? "Passed" : assertion.Result == "KNOWN_BUG" ? "Known bug" : "Failed"),
            DashboardStyle.Text($"  [{assertion.Environment}]  {assertion.Testcase} / Data {assertion.DataId}", 12, true)
        }};
        var where = DashboardStyle.Text($"{assertion.StepName} / {assertion.ResponsePath} {assertion.AssertionVerb}", 11, false, DashboardStyle.Muted); where.TextWrapping = TextWrapping.Wrap;
        var facts = new Grid { ColumnDefinitions = new ColumnDefinitions("72,*"), Margin = new Thickness(0, 4, 0, 0) };
        void Fact(string label, string value, IBrush? color = null)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            facts.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var name = DashboardStyle.Text(label, 11, false, DashboardStyle.Muted); name.Margin = new Thickness(0, 2); name.VerticalAlignment = VerticalAlignment.Top;
            var text = DashboardStyle.Text(value, 12, false, color); text.TextWrapping = TextWrapping.Wrap; text.Margin = new Thickness(0, 2); text.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetRow(name, facts.RowDefinitions.Count - 1); Grid.SetRow(text, facts.RowDefinitions.Count - 1); Grid.SetColumn(text, 1);
            facts.Children.Add(name); facts.Children.Add(text);
        }
        Fact("Type", type); Fact("Meaning", meaning);
        Fact("Expected", assertion.ExpectedValue, DashboardStyle.Green);
        Fact("Actual", assertion.ActualValue, assertion.Result == "PASS" ? DashboardStyle.Green : assertion.Result == "KNOWN_BUG" ? DashboardStyle.Brush("#F6C76B") : DashboardStyle.Red);
        var content = new StackPanel { Spacing = 2, Children = { head, where, facts } };
        var strip = new Border { Background = accent, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 8, 0) };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("4,30,*") };
        row.Children.Add(strip); Grid.SetColumn(check, 1); row.Children.Add(check); Grid.SetColumn(content, 2); row.Children.Add(content);
        var card = DashboardStyle.Card(row, new Thickness(10)); card.Margin = new Thickness(0, 0, 0, 8); return card;
    }

    private void RefreshAssertionList()
    {
        var selectedEnvironment = string.Join(",", _environmentFilter.Selected);
        var values = (_selectedInstance is null ? [] : ScopedAssertions(_selectedInstance))
            .Where(a => _environmentFilter.Matches(a.Environment) && _assertionTestcaseFilter.Matches(a.Testcase) && _assertionStepFilter.Matches(a.StepName)
                && _assertionResultFilter.Matches(a.Result) && _assertionVerbFilter.Matches(a.AssertionVerb))
            .Where(a => !_failedOnly.IsChecked.GetValueOrDefault() || a.Result == "FAIL")
            .Where(a => MatchesTerms(AssertionSearchText(a), _assertionSearch.Text))
            .Where(a => string.IsNullOrWhiteSpace(_assertionExclude.Text) || !MatchesTerms(AssertionSearchText(a), _assertionExclude.Text))
            .ToList();
        RefreshAssertionChips();
        var assertionSignature = string.Join("|", selectedEnvironment, _failedOnly.IsChecked, _assertionSearch.Text, _assertionExclude.Text, string.Join(",", _assertionTestcaseFilter.Selected), string.Join(",", _assertionStepFilter.Selected), string.Join(",", _assertionResultFilter.Selected), string.Join(",", _assertionVerbFilter.Selected), _selectedInstance?.Name);
        if (assertionSignature != _assertionFilterSignature) { _assertionFilterSignature = assertionSignature; _assertionPager.Reset(); }
        var pageValues = _assertionPager.Slice(values);
        _assertionSummary.Children.Clear();
        _assertionSummary.Children.Add(DashboardStyle.Tile("Shown", values.Count.ToString("N0"), DashboardStyle.Blue, width: double.NaN));
        _assertionSummary.Children.Add(DashboardStyle.Tile("Passed", values.Count(a => a.Result == "PASS").ToString("N0"), DashboardStyle.Green, width: double.NaN));
        _assertionSummary.Children.Add(DashboardStyle.Tile("Failed", values.Count(a => a.Result == "FAIL").ToString("N0"), values.Any(a => a.Result == "FAIL") ? DashboardStyle.Red : null, width: double.NaN));
        _assertionSummary.Children.Add(DashboardStyle.Tile("Known bugs", values.Count(a => a.Result == "KNOWN_BUG").ToString("N0"), values.Any(a => a.Result == "KNOWN_BUG") ? DashboardStyle.Brush("#F6C76B") : null, width: double.NaN));
        _assertionItems.Children.Clear();
        foreach (var assertion in pageValues) _assertionItems.Children.Add(CreateAssertionRow(assertion));
        _assertionBar?.Update();
        RefreshBugList();
        UiLog($"Assertion list refreshed. suite={_selectedInstance?.Name ?? "<none>"}; environment={selectedEnvironment ?? "<none>"}; failedOnly={_failedOnly.IsChecked == true}; page={_assertionPager.Page}; pageSize={_assertionPager.PageSize}; visible={values.Count}; total={_selectedInstance?.Assertions.Count ?? 0}");
    }
    private readonly StackPanel _assertionChips = new();
    private readonly UniformGrid _assertionSummary = new() { Columns = 4 };

    private static IEnumerable<(string, Action)> FilterChipsOf(IEnumerable<MultiFilter> filters, params (string Text, TextBox Box)[] boxes)
    {
        foreach (var filter in filters) if (filter.Selected.Count > 0) { var f = filter; yield return (f.Summary, () => f.Clear()); }
        foreach (var (label, box) in boxes) if (!string.IsNullOrWhiteSpace(box.Text)) { var b = box; yield return ($"{label}: {b.Text}", () => b.Text = string.Empty); }
    }

    private void RefreshAssertionChips()
    {
        _assertionChips.Children.Clear();
        var filters = new[] { _environmentFilter, _assertionTestcaseFilter, _assertionStepFilter, _assertionResultFilter, _assertionVerbFilter };
        var chips = FilterChips.Build(FilterChipsOf(filters, ("Show", _assertionSearch), ("Exclude", _assertionExclude)), () =>
        {
            foreach (var filter in filters) filter.Clear(raise: false);
            _assertionSearch.Text = string.Empty; _assertionExclude.Text = string.Empty; RefreshAssertionList();
        });
        if (chips is not null) _assertionChips.Children.Add(chips);
    }

    private Control? OverviewChips()
    {
        var filters = new[] { _overviewStepStatus, _overviewStepEnvironment, _overviewStepTestcase, _overviewStepName, _overviewStepAgent };
        return FilterChips.Build(FilterChipsOf(filters, ("Show", _overviewStepFilter), ("Exclude", _overviewStepExclude)), () =>
        {
            foreach (var filter in filters) filter.Clear(raise: false);
            _overviewStepFilter.Text = string.Empty; _overviewStepExclude.Text = string.Empty; RefreshDashboardDetails(true);
        });
    }

    /// <summary>The text the show / exclude boxes of the Assertions tab look in: where it is, what was expected and what the run got.</summary>
    internal static string AssertionSearchText(AssertionInfo a)
        => $"{a.Environment} {a.Testcase} {a.DataId} {a.StepName} {a.ResponsePath} {a.AssertionVerb} {a.ExpectedValue} {a.ActualValue} {a.Result} {a.FailureMessage}";

    private static bool MatchesTerms(string value, string? filter) => (filter ?? string.Empty).Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).All(term => value.Contains(term, StringComparison.OrdinalIgnoreCase));

    private void UpdateEnvironmentFilterOptions()
    {
        var instance = _selectedInstance;
        var environments = (instance?.EnvironmentOptions ?? []).Concat(instance?.Assertions.Select(a => a.Environment) ?? []).Where(value => !string.IsNullOrWhiteSpace(value));
        _environmentFilter.SetOptions(environments);
        var assertions = instance?.Assertions ?? [];
        _assertionTestcaseFilter.SetOptions(assertions.Select(a => a.Testcase));
        _assertionStepFilter.SetOptions(assertions.Select(a => a.StepName));
        _assertionResultFilter.SetOptions(assertions.Select(a => a.Result));
        _assertionVerbFilter.SetOptions(assertions.Select(a => a.AssertionVerb));
    }

    /// <summary>The workbook was changed on disk from a dashboard panel: lets the open data editor pick it up (after the file is closed again).</summary>
    private void NotifyEditorWorkbookChanged(InstanceInfo item)
        => Dispatcher.UIThread.Post(() => (_hostWindow as DataEditor.DataEditorWindow)?.Shell.ReloadAfterExternalChange(item.Name), DispatcherPriority.Background);

    /// <summary>Re-reads the testcases, steps and data ids the dashboard knows about an instance from its workbook. A run checks its choice against this list, so it must be current after every save.</summary>
    internal void ReloadWorkbookCatalog(InstanceInfo item, string? workbookPath = null)
    {
        var workbook = workbookPath ?? item.WorkbookPath;
        {
            item.DataIdOptions.Clear();
            item.SelectionReadError = "";
            try
            {
                using var stream = new FileStream(workbook, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var book = new XLWorkbook(stream);
                item.TestcaseOptions = WorkbookSelectionCatalog.Read(book);
                var requestSheet = book.Worksheets.FirstOrDefault(x => x.Name.Equals("request", StringComparison.OrdinalIgnoreCase));
                var requestHeader = requestSheet?.FirstRowUsed()?.CellsUsed(LoadTestingTool.Excel.HeaderCells.HasText).ToDictionary(x => x.GetString().Trim(), x => x.Address.ColumnNumber, StringComparer.OrdinalIgnoreCase) ?? [];
                if (requestSheet is not null && requestHeader.TryGetValue("testcaseindex", out var testcaseColumn) && requestHeader.TryGetValue("dataid", out var dataIdColumn))
                    foreach (var row in requestSheet.RowsUsed().Skip(1))
                        if (int.TryParse(row.Cell(testcaseColumn).GetString().Trim(), out var testcaseIndex))
                        {
                            var dataId = row.Cell(dataIdColumn).GetString().Trim();
                            if (!string.IsNullOrWhiteSpace(dataId))
                            {
                                item.DataIdOptions.TryAdd(testcaseIndex, []);
                                item.DataIdOptions[testcaseIndex].Add(dataId);
                            }
                        }
            }
            catch (Exception ex)
            {
                if (item.TestcaseOptions.Count == 0) item.SelectionReadError = ex.Message;
                UiLog($"Suite refresh could not read workbook '{workbook}' (existing catalog preserved): {ex}");
            }
        }
    }

    private void RefreshInstances()
    {
        var root = Path.GetFullPath(_config.InstancesRoot);
        UiLog($"Suite refresh started. root={root}");
        Directory.CreateDirectory(root);
        var previous = _instances.ToDictionary(x => x.FolderPath, StringComparer.OrdinalIgnoreCase);
        _instances.Clear();
        var centralBase = Path.GetDirectoryName(_config.SettingsFile)!;
        var candidateMap = new Dictionary<string, (string Name, string Folder, string Workbook)>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in _config.Instances.Where(pair => pair.Value.Enabled))
        {
            var derivedFolder = Path.GetFullPath(pair.Key, root);
            var legacyFolder = string.IsNullOrWhiteSpace(pair.Value.Folder) ? string.Empty : Path.GetFullPath(pair.Value.Folder, centralBase);
            var folder = Directory.Exists(derivedFolder) || string.IsNullOrWhiteSpace(legacyFolder) ? derivedFolder : legacyFolder;
            candidateMap[folder] = (pair.Key, folder, pair.Value.Workbook);
        }

        // Central settings remain authoritative for registered folders, while newly copied
        // legacy folders are also discovered without requiring an appsettings edit first.
        foreach (var folder in Directory.GetDirectories(root, "*", SearchOption.TopDirectoryOnly)
                     .Where(folder => Directory.EnumerateFiles(folder, "*.xlsx", SearchOption.TopDirectoryOnly)
                         .Any(file => !Path.GetFileName(file).StartsWith("~$", StringComparison.Ordinal)))
                     .OrderBy(x => x))
        {
            var fullFolder = Path.GetFullPath(folder);
            candidateMap.TryAdd(fullFolder, (Path.GetFileName(fullFolder), fullFolder, string.Empty));
        }

        var candidates = candidateMap.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var candidate in candidates)
        {
            var folder = candidate.Folder;
            if (!Directory.Exists(folder))
            {
                UiLog($"Skipping registered suite '{candidate.Name}': folder does not exist: {folder}");
                continue;
            }

            var discoveredWorkbook = LoadTestingTool.Editing.SuiteNames.FindWorkbook(folder, _config.WorkbookName);
            var preferredWorkbook = Path.Combine(folder, _config.WorkbookName);
            var legacyWorkbook = string.IsNullOrWhiteSpace(candidate.Workbook) ? null : Path.GetFullPath(candidate.Workbook, folder);
            var configuredWorkbook = File.Exists(preferredWorkbook) ? preferredWorkbook : legacyWorkbook;
            var workbook = configuredWorkbook is not null && File.Exists(configuredWorkbook) ? configuredWorkbook : discoveredWorkbook;
            if (workbook is null)
            {
                UiLog($"Skipping registered suite '{candidate.Name}': no XLSX workbook exists in {folder}");
                continue;
            }
            if (!File.Exists(preferredWorkbook) && workbook is not null && !Path.GetFileName(workbook).Equals(_config.WorkbookName, StringComparison.OrdinalIgnoreCase))
                UiLog($"Global workbook '{_config.WorkbookName}' is missing for '{candidate.Name}'; using existing workbook: {workbook}");
            var item = previous.GetValueOrDefault(folder) ?? new InstanceInfo { Name = candidate.Name, FolderPath = folder, WorkbookPath = workbook };
            item.Name = candidate.Name;
            item.WorkbookPath = workbook;
            if (_config.Instances.TryGetValue(candidate.Name, out var centralInstance))
            {
                item.MaxParallelRows = Math.Clamp(centralInstance.MaxParallelRows ?? centralInstance.MaxConcurrentRows ?? _config.MaxParallelRows, 1, 100);
                item.Iterations = Math.Max(1, centralInstance.Iterations ?? _config.Iterations);
                item.ParallelRowStartIntervalMs = Math.Max(0, centralInstance.ParallelRowStartIntervalMs ?? centralInstance.ThreadIntervalMs ?? _config.ParallelRowStartIntervalMs);
                item.IterationIntervalMs = Math.Max(0, centralInstance.IterationIntervalMs ?? _config.IterationIntervalMs);
                item.SpoolResultsToDisk = centralInstance.SpoolResultsToDisk ?? _config.SpoolResultsToDisk;
                item.RowsExecutionMode = NormalizeRowsExecutionMode(centralInstance.RowsExecutionMode ?? centralInstance.ExecutionMode);
                item.RunEnvironmentsParallel = _config.RunEnvironmentsParallel;
                item.GenerateResults = centralInstance.GenerateResults ?? _config.GenerateResults;
                item.GenerateAggregateHistory = centralInstance.GenerateAggregateHistory ?? false;
                item.GenerateRowHistory = centralInstance.GenerateRowHistory ?? true;
                item.HistoryStorage = centralInstance.HistoryStorage ?? Reporting.HistoryStorage.Files;
                item.HistoryRetentionDays = centralInstance.HistoryRetentionDays ?? 0;
                item.HistoryRetentionRuns = centralInstance.HistoryRetentionRuns ?? 0;
                item.HistoryRetentionMaxMb = centralInstance.HistoryRetentionMaxMb ?? 0;
                item.HistoryLogsInDatabase = centralInstance.HistoryLogsInDatabase ?? true;
                item.HistoryDeleteLogFiles = centralInstance.HistoryDeleteLogFiles ?? false;
                item.InternalLoggingEnabled = centralInstance.InternalLoggingEnabled ?? true;
                item.SaveRequestBodyToHistory = centralInstance.SaveRequestBodyToHistory ?? true;
                item.SaveResponseBodyToHistory = centralInstance.SaveResponseBodyToHistory ?? true;
                item.MaskSensitiveData = centralInstance.MaskSensitiveData ?? true;
                item.HistoryDetail = centralInstance.HistoryDetail ?? Reporting.HistoryProfiles.DetailAll;
                item.HistorySampleEvery = Math.Max(1, centralInstance.HistorySampleEvery ?? Reporting.HistoryProfiles.DefaultSampleEvery);
                item.InternalLogErrorsOnly = centralInstance.InternalLogErrorsOnly ?? false;
                item.TestcaseSelection = centralInstance.TestcaseSelection ?? item.TestcaseSelection;
                item.StepSelectionJson = centralInstance.StepSelection ?? item.StepSelectionJson;
                item.EnvironmentSelection = centralInstance.EnvironmentSelection ?? item.EnvironmentSelection;
                item.DataIdSelection = centralInstance.DataIdSelection ?? item.DataIdSelection;
                item.CurrentRunId = centralInstance.RunId ?? item.CurrentRunId;
                item.EnvironmentSelectionJson = string.IsNullOrWhiteSpace(item.EnvironmentSelection) ? "" : JsonSerializer.Serialize(item.EnvironmentSelection.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                item.HasAppliedSelection = !string.IsNullOrWhiteSpace(centralInstance.TestcaseSelection) || !string.IsNullOrWhiteSpace(centralInstance.EnvironmentSelection);
                if (centralInstance.HistorySheets is not null)
                    foreach (var sheet in centralInstance.HistorySheets) item.HistorySheets[sheet.Key] = sheet.Value;
            }
            item.EnvironmentOptions.Clear();
            item.EnvironmentOptions.AddRange(_config.Environments.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase));
            ReloadWorkbookCatalog(item, workbook);
            _instances.Add(item);
        }
        FilterInstances();
        _details.Text = $"Found {_instances.Count} suite{(_instances.Count == 1 ? "" : "s")}. Configure in the Config tab; tick the suite and press Run selected.";
        UiLog($"Suite refresh completed. root={root}; suites={_instances.Count}; elapsedNotMeasured=true");
    }

    private void RegisterCentralInstance(string folder)
    {
        try
        {
            var root = File.Exists(_config.SettingsFile) ? JsonNode.Parse(File.ReadAllText(_config.SettingsFile)) as JsonObject : new JsonObject();
            root ??= new JsonObject();
            var instances = root["Instances"] as JsonObject ?? new JsonObject();
            var name = Path.GetFileName(folder);
            instances[name] = new JsonObject { ["Enabled"] = true };
            root["Instances"] = instances;
            File.WriteAllText(_config.SettingsFile, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
            _config.Instances[name] = new UiInstanceDefinition { Enabled = true };
            UiLog($"Registered suite centrally. suite={name}; settings={_config.SettingsFile}");
        }
        catch (Exception ex) { UiLog($"Could not register suite centrally: {ex}"); _details.Text = $"Suite created, but central registration failed: {ex.Message}"; }
    }

    private void SaveInstanceExecutionSettings(InstanceInfo item, string? maxParallelRowsText, string? iterationsText, string? threadIntervalText, string? iterationIntervalText, bool? generateResults = null, string? executionMode = null, bool? scenariosParallel = null)
    {
        if (!int.TryParse(maxParallelRowsText, out var maxParallelRows) || maxParallelRows < 1 ||
            !int.TryParse(iterationsText, out var iterations) || iterations < 1 ||
            !int.TryParse(threadIntervalText, out var threadInterval) || threadInterval < 0 ||
            !int.TryParse(iterationIntervalText, out var iterationInterval) || iterationInterval < 0)
        {
            _details.Text = "Execution settings are invalid. MaxParallelRows and iterations must be at least 1; intervals must be 0 or greater.";
            return;
        }
        try
        {
            var root = File.Exists(_config.SettingsFile) ? JsonNode.Parse(File.ReadAllText(_config.SettingsFile)) as JsonObject : new JsonObject();
            root ??= new JsonObject();
            var instances = root["Instances"] as JsonObject ?? new JsonObject();
            var instance = instances[item.Name] as JsonObject ?? new JsonObject();
            instance["MaxParallelRows"] = maxParallelRows;
            instance["Iterations"] = iterations;
            instance["ParallelRowStartIntervalMs"] = threadInterval;
            instance["IterationIntervalMs"] = iterationInterval;
            if (generateResults.HasValue) instance["GenerateResults"] = generateResults.Value;
            if (!string.IsNullOrWhiteSpace(executionMode)) instance["RowsExecutionMode"] = executionMode;
            instances[item.Name] = instance;
            root["Instances"] = instances;
            if (scenariosParallel.HasValue)
            {
                root["RunEnvironmentsParallel"] = scenariosParallel.Value;
                foreach (var pair in instances)
                    if (pair.Value is JsonObject configuredInstance) configuredInstance.Remove("RunEnvironmentsParallel");
            }
            File.WriteAllText(_config.SettingsFile, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
            if (_config.Instances.TryGetValue(item.Name, out var central))
            {
                central.MaxParallelRows = maxParallelRows; central.Iterations = iterations; central.ParallelRowStartIntervalMs = threadInterval; central.IterationIntervalMs = iterationInterval;
                if (generateResults.HasValue) central.GenerateResults = generateResults.Value;
                if (!string.IsNullOrWhiteSpace(executionMode)) central.RowsExecutionMode = executionMode;
            }
            item.MaxParallelRows = maxParallelRows; item.Iterations = iterations; item.ParallelRowStartIntervalMs = threadInterval; item.IterationIntervalMs = iterationInterval;
            if (generateResults.HasValue) item.GenerateResults = generateResults.Value;
            if (!string.IsNullOrWhiteSpace(executionMode)) item.RowsExecutionMode = executionMode;
            if (scenariosParallel.HasValue)
            {
                _config.RunEnvironmentsParallel = scenariosParallel.Value;
                foreach (var other in _instances) other.RunEnvironmentsParallel = scenariosParallel.Value;
                item.RunEnvironmentsParallel = scenariosParallel.Value;
            }
            UiLog($"Saved global execution settings. suite={item.Name}; maxParallelRows={maxParallelRows}; iterations={iterations}; threadIntervalMs={threadInterval}; iterationIntervalMs={iterationInterval}");
            _details.Text = $"Saved for {item.Name}: {maxParallelRows} thread(s), {iterations} iteration(s), parallel-row start interval {threadInterval} ms, iteration interval {iterationInterval} ms.";
            RefreshDashboardDetails(force: true);
        }
        catch (Exception ex)
        {
            UiLog($"Could not save execution settings for {item.Name}: {ex}");
            _details.Text = $"Could not save execution settings: {ex.Message}";
        }
    }

    private void SaveBoundedRowSettings(InstanceInfo item, string? maxConcurrentRowsText, bool spoolResultsToDisk)
    {
        if (!int.TryParse(maxConcurrentRowsText, out var maxConcurrentRows) || maxConcurrentRows < 1 || maxConcurrentRows > 100)
        {
            _details.Text = "Max concurrent rows must be between 1 and 100.";
            return;
        }
        try
        {
            var root = File.Exists(_config.SettingsFile) ? JsonNode.Parse(File.ReadAllText(_config.SettingsFile)) as JsonObject : new JsonObject();
            root ??= new JsonObject();
            var instances = root["Instances"] as JsonObject ?? new JsonObject();
            var instance = instances[item.Name] as JsonObject ?? new JsonObject();
            instance["MaxParallelRows"] = maxConcurrentRows;
            instance["SpoolResultsToDisk"] = spoolResultsToDisk;
            instances[item.Name] = instance; root["Instances"] = instances;
            File.WriteAllText(_config.SettingsFile, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
            item.MaxParallelRows = maxConcurrentRows;
            item.SpoolResultsToDisk = spoolResultsToDisk;
            if (_config.Instances.TryGetValue(item.Name, out var central))
            {
                central.MaxParallelRows = maxConcurrentRows;
                central.SpoolResultsToDisk = spoolResultsToDisk;
            }
            _details.Text = $"Saved row execution settings for {item.Name}: max {maxConcurrentRows} concurrent row(s); disk spool {(spoolResultsToDisk ? "enabled" : "disabled")}.";
            UiLog($"Saved bounded row settings. suite={item.Name}; maxConcurrentRows={maxConcurrentRows}; spoolResultsToDisk={spoolResultsToDisk}");
            RefreshDashboardDetails(force: true);
        }
        catch (Exception ex)
        {
            _details.Text = $"Could not save row execution settings: {ex.Message}";
            UiLog($"Could not save bounded row settings for {item.Name}: {ex}");
        }
    }

    private void SaveCentralRunId(InstanceInfo item)
    {
        var root = File.Exists(_config.SettingsFile) ? JsonNode.Parse(File.ReadAllText(_config.SettingsFile)) as JsonObject : new JsonObject();
        root ??= new JsonObject();
        var instances = root["Instances"] as JsonObject ?? new JsonObject();
        var instance = instances[item.Name] as JsonObject ?? new JsonObject();
        instance["RunId"] = item.CurrentRunId;
        instances[item.Name] = instance; root["Instances"] = instances;
        File.WriteAllText(_config.SettingsFile, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
    }

    private void SaveInstanceReportingSettings(InstanceInfo item, bool _)
    {
        try
        {
            var root = File.Exists(_config.SettingsFile) ? JsonNode.Parse(File.ReadAllText(_config.SettingsFile)) as JsonObject : new JsonObject();
            root ??= new JsonObject();
            var instances = root["Instances"] as JsonObject ?? new JsonObject();
            var instance = instances[item.Name] as JsonObject ?? new JsonObject();
            instance["GenerateResults"] = item.GenerateResults;
            instance["GenerateAggregateHistory"] = item.GenerateAggregateHistory;
            instance["GenerateRowHistory"] = item.GenerateRowHistory;
            instance["HistoryStorage"] = item.HistoryStorage.ToString();
            instance["HistoryRetentionDays"] = item.HistoryRetentionDays;
            instance["HistoryRetentionRuns"] = item.HistoryRetentionRuns;
            instance["HistoryRetentionMaxMb"] = item.HistoryRetentionMaxMb;
            instance["HistoryLogsInDatabase"] = item.HistoryLogsInDatabase;
            instance["HistoryDeleteLogFiles"] = item.HistoryDeleteLogFiles;
            instance["InternalLoggingEnabled"] = item.InternalLoggingEnabled;
            instance["SaveRequestBodyToHistory"] = item.SaveRequestBodyToHistory;
            instance["SaveResponseBodyToHistory"] = item.SaveResponseBodyToHistory;
            instance["MaskSensitiveData"] = item.MaskSensitiveData;
            instance["HistoryDetail"] = item.HistoryDetail;
            instance["HistorySampleEvery"] = item.HistorySampleEvery;
            instance["InternalLogErrorsOnly"] = item.InternalLogErrorsOnly;
            var sheets = new JsonObject();
            foreach (var sheet in item.HistorySheets) sheets[sheet.Key] = sheet.Value;
            instance["HistorySheets"] = sheets;
            instances[item.Name] = instance; root["Instances"] = instances;
            File.WriteAllText(_config.SettingsFile, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
            if (_config.Instances.TryGetValue(item.Name, out var central))
            {
                central.GenerateResults = item.GenerateResults;
                central.GenerateAggregateHistory = item.GenerateAggregateHistory;
                central.GenerateRowHistory = item.GenerateRowHistory;
                central.HistoryStorage = item.HistoryStorage;
                central.HistoryRetentionDays = item.HistoryRetentionDays;
                central.HistoryRetentionRuns = item.HistoryRetentionRuns;
                central.HistoryRetentionMaxMb = item.HistoryRetentionMaxMb;
                central.HistoryLogsInDatabase = item.HistoryLogsInDatabase;
                central.HistoryDeleteLogFiles = item.HistoryDeleteLogFiles;
                central.InternalLoggingEnabled = item.InternalLoggingEnabled;
                central.SaveRequestBodyToHistory = item.SaveRequestBodyToHistory;
                central.SaveResponseBodyToHistory = item.SaveResponseBodyToHistory;
                central.MaskSensitiveData = item.MaskSensitiveData;
                central.HistoryDetail = item.HistoryDetail;
                central.HistorySampleEvery = item.HistorySampleEvery;
                central.InternalLogErrorsOnly = item.InternalLogErrorsOnly;
                central.HistorySheets = new Dictionary<string, bool>(item.HistorySheets, StringComparer.OrdinalIgnoreCase);
            }
            UiLog($"Saved suite reporting settings. suite={item.Name}; generateResults={item.GenerateResults}; internalLogging={item.InternalLoggingEnabled}");
            _details.Text = $"Saved reporting and storage settings for {item.Name}.";
            RefreshDashboardDetails(force: true);
        }
        catch (Exception ex) { UiLog($"Could not save reporting settings for {item.Name}: {ex}"); _details.Text = $"Could not save reporting settings: {ex.Message}"; }
    }

    private void CreateTestcaseForInstance(InstanceInfo item, TestcaseWizardDraft draft)
    {
        try
        {
            using var workbook = new XLWorkbook(item.WorkbookPath);
            var config = workbook.Worksheets.FirstOrDefault(x => x.Name.Equals("config", StringComparison.OrdinalIgnoreCase)) ?? workbook.AddWorksheet("config");
            var configHeaders = EnsureHeaders(config, new[] { "testcaseindex", "testcase", "stepname", "steptype", "stage", "enabled", "timeout", "manualtimeoutminutes", "wait", "targeturl", "verb", "templetsource", "contenttype", "expectedstatus", "assert", "ignoreempty", "assertonlyresponse", "stoponfailure", "stepconfig" });
            var existingRows = config.RowsUsed().Skip(1).Where(row => row.CellsUsed().Any(cell => !string.IsNullOrWhiteSpace(cell.GetString()))).ToList();
            if (existingRows.Any(row => int.TryParse(row.Cell(configHeaders["testcaseindex"]).GetString(), out var index) && index == draft.TestcaseIndex))
            {
                SetStatusForInstance($"Testcase index {draft.TestcaseIndex} already exists in {item.Name}.", true); return;
            }
            if (existingRows.Any(row => row.Cell(configHeaders["testcase"]).GetString().Trim().Equals(draft.TestcaseName, StringComparison.OrdinalIgnoreCase)))
            {
                SetStatusForInstance($"A testcase named '{draft.TestcaseName}' already exists in {item.Name}.", true); return;
            }

            var configRow = (config.LastRowUsed()?.RowNumber() ?? 1) + 1;
            SetCell(config, configRow, configHeaders, "testcaseindex", draft.TestcaseIndex.ToString());
            SetCell(config, configRow, configHeaders, "testcase", draft.TestcaseName);
            SetCell(config, configRow, configHeaders, "stepname", draft.StepName);
            SetCell(config, configRow, configHeaders, "steptype", draft.StepType);
            SetCell(config, configRow, configHeaders, "stage", draft.Stage);
            SetCell(config, configRow, configHeaders, "enabled", draft.Enabled ? "true" : "false");
            SetCell(config, configRow, configHeaders, "timeout", draft.TimeoutSeconds.ToString());
            SetCell(config, configRow, configHeaders, "manualtimeoutminutes", "15");
            SetCell(config, configRow, configHeaders, "wait", draft.WaitExpression);
            SetCell(config, configRow, configHeaders, "targeturl", draft.TargetUrl);
            SetCell(config, configRow, configHeaders, "verb", draft.Verb);
            SetCell(config, configRow, configHeaders, "templetsource", draft.TemplateSource);
            SetCell(config, configRow, configHeaders, "contenttype", draft.ContentType);
            SetCell(config, configRow, configHeaders, "expectedstatus", draft.ExpectedStatus);
            SetCell(config, configRow, configHeaders, "assert", "true");
            SetCell(config, configRow, configHeaders, "ignoreempty", "false");
            SetCell(config, configRow, configHeaders, "assertonlyresponse", "false");
            SetCell(config, configRow, configHeaders, "stoponfailure", "true");
            SetCell(config, configRow, configHeaders, "stepconfig", "{}");

            if (draft.CreateInitialRow)
            {
                var request = workbook.Worksheets.FirstOrDefault(x => x.Name.Equals("request", StringComparison.OrdinalIgnoreCase)) ?? workbook.AddWorksheet("request");
                var requestHeaders = EnsureHeaders(request, new[] { "testcaseindex", "testcase", "dataid" });
                if (request.RowsUsed().Skip(1).Any(row => int.TryParse(row.Cell(requestHeaders["testcaseindex"]).GetString(), out var index) && index == draft.TestcaseIndex && row.Cell(requestHeaders["dataid"]).GetString().Trim().Equals(draft.DataId, StringComparison.OrdinalIgnoreCase)))
                {
                    SetStatusForInstance($"Data ID '{draft.DataId}' already exists for testcase {draft.TestcaseIndex}.", true); return;
                }
                var requestRow = (request.LastRowUsed()?.RowNumber() ?? 1) + 1;
                SetCell(request, requestRow, requestHeaders, "testcaseindex", draft.TestcaseIndex.ToString());
                SetCell(request, requestRow, requestHeaders, "testcase", draft.TestcaseName);
                SetCell(request, requestRow, requestHeaders, "dataid", draft.DataId);

                var response = workbook.Worksheets.FirstOrDefault(x => x.Name.Equals("response", StringComparison.OrdinalIgnoreCase)) ?? workbook.AddWorksheet("response");
                var responseHeaders = EnsureHeaders(response, new[] { "testcaseindex", "testcase", "dataid", "extractvariable" });
                var responseRow = (response.LastRowUsed()?.RowNumber() ?? 1) + 1;
                SetCell(response, responseRow, responseHeaders, "testcaseindex", draft.TestcaseIndex.ToString());
                SetCell(response, responseRow, responseHeaders, "testcase", draft.TestcaseName);
                SetCell(response, responseRow, responseHeaders, "dataid", draft.DataId);
                SetCell(response, responseRow, responseHeaders, "extractvariable", "");
            }

            var backup = DataEngineBackup.CreateBackup(item.WorkbookPath);
            workbook.Save();
            RefreshInstances();
            var refreshed = _instances.FirstOrDefault(x => x.FolderPath.Equals(item.FolderPath, StringComparison.OrdinalIgnoreCase));
            if (refreshed is not null) { refreshed.Selected = true; _selectedInstance = refreshed; _instanceList.SelectedItem = refreshed; ShowDetails(refreshed); }
            SetStatusForInstance($"Created testcase '{draft.TestcaseName}' with initial step '{draft.StepName}'. Backup created: {Path.GetFileName(backup)}");
        }
        catch (Exception ex) { SetStatusForInstance($"Could not create testcase: {ex.Message}", true); }
    }

    private static Dictionary<string, int> EnsureHeaders(IXLWorksheet sheet, IEnumerable<string> required)
    {
        var headers = sheet.FirstRowUsed()?.CellsUsed(LoadTestingTool.Excel.HeaderCells.HasText).ToDictionary(cell => cell.GetString().Trim(), cell => cell.Address.ColumnNumber, StringComparer.OrdinalIgnoreCase) ?? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var next = Math.Max(1, sheet.LastColumnUsed()?.ColumnNumber() ?? 0) + 1;
        foreach (var name in required)
            if (!headers.ContainsKey(name)) { sheet.Cell(1, next).Value = name; headers[name] = next++; }
        return headers;
    }

    private static void SetCell(IXLWorksheet sheet, int row, IReadOnlyDictionary<string, int> headers, string name, string value)
    {
        if (headers.TryGetValue(name, out var column)) sheet.Cell(row, column).Value = value;
    }

    private void SetStatusForInstance(string message, bool error = false)
    {
        _details.Text = message; _footer.Text = message; UiLog(message);
    }

    private async Task LaunchAsync(InstanceInfo item, IReadOnlyList<(string Name, string Value)>? overrides = null)
    {
        try
        {
            ReloadWorkbookCatalog(item);   // a testcase or step added in the editor since the app started must be known before the choice is checked
            if (item.GenerateResults) Directory.CreateDirectory(item.ResultsFolder);
            var runner = Path.GetFullPath(_config.RunnerDll);
            var selection = string.IsNullOrWhiteSpace(item.TestcaseSelection) ? "0" : item.TestcaseSelection;
            DataEditor.ShownRunChoice.Set(item.ResultsFolder, null);   // a new run is shown live, in the dashboard and the table; before the new id: showing the latest run sets the id of that one
            item.CurrentRunId = $"{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}"[..25];
            item.CurrentRunFolder = item.GenerateResults ? item.ResultsFolder : item.LogsFolder;
            var environments = item.EnvironmentSelection;
            if (!string.IsNullOrWhiteSpace(item.SelectionReadError)) throw new InvalidDataException(item.SelectionReadError);
            var draft = new RunSelectionDraft(item.TestcaseOptions, item.EnvironmentOptions, selection, item.StepSelectionJson, environments, item.EnvironmentSelectionJson);
            if (!draft.TryBuild(out _, out var validationError)) throw new InvalidDataException(validationError);
            // the run check: rows this PC can take, browser windows, Desktop and Step through queues (asks only when the run needs a choice and Run safety is Ask)
            var owner = (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Windows.FirstOrDefault(w => w.IsActive && w.IsVisible) ?? this;   // the window the run was started from (the editor or this one)
            // an instance with its own mock server (the examples): offer to start it when the run calls it and it is not running
            var testcases = overrides?.LastOrDefault(o => o.Name.Equals("--testcases", StringComparison.OrdinalIgnoreCase)).Value ?? selection;
            if (!await InstanceMockServers.BeforeLaunchAsync(owner, item.Name, item.WorkbookPath, testcases, runner)) { SetStatusForInstance($"{item.Name}: run cancelled, its mock server is not running."); return; }
            var safety = await RunCheck.BeforeLaunchAsync(owner, item, overrides ?? [], _config.Environments);
            if (safety is null) { SetStatusForInstance($"{item.Name}: run cancelled at the run check."); return; }
            overrides = [.. safety, .. overrides ?? []];   // the runner takes the first value of a choice, so the run check's choices come first
            var uiLaunchId = $"ui-{Guid.NewGuid():N}";
            var uiLaunchAt = DateTimeOffset.Now;
            SaveCentralRunId(item);
            var runnerIsDll = runner.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
            var start = new ProcessStartInfo(runnerIsDll ? "dotnet" : runner)
            {
                WorkingDirectory = item.FolderPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            if (runnerIsDll) start.ArgumentList.Add(runner);
            string? picturesFolder = null;
            // every run gets a picture switch, so Show actions now can start pictures while it runs even when the option was off
            var pictureSwitch = item.ActionPicturesSwitch(item.CurrentRunId);
            try { LoadTestingTool.Execution.PictureSwitch.Write(pictureSwitch, item.RecordActionPictures, item.ActionPicturesFolder(item.CurrentRunId)); start.Environment[LoadTestingTool.Execution.ActionPictures.SwitchVariable] = pictureSwitch; }
            catch (Exception ex) { UiLog($"The picture switch could not be made ({ex.Message}); Show actions now will not work for this run."); }
            if (item.RecordActionPictures)
            {
                // the window opens first, the run starts after it: the runner saves the pictures there and the window reads them while the run goes on
                picturesFolder = item.ActionPicturesFolder(item.CurrentRunId);
                Directory.CreateDirectory(picturesFolder);
                start.Environment[LoadTestingTool.Execution.ActionPictures.EnvironmentVariable] = picturesFolder;
                new ActionPicturesWindow(picturesFolder, $"Action pictures · {item.Name}", pictureSwitch).Show();
            }
            void Arg(string name, string value) { start.ArgumentList.Add(name); start.ArgumentList.Add(value); }
            Arg("--config", _config.SettingsFile); Arg("--instance", item.Name);
            Arg("--ui-launch-id", uiLaunchId); Arg("--ui-launch-at", uiLaunchAt.ToString("O"));
            foreach (var (name, value) in overrides ?? []) Arg(name, value);
            UiLog($"Runner launch requested. suite={item.Name}; runId={item.CurrentRunId}; runner={runner}; args={JsonSerializer.Serialize(start.ArgumentList)}");
            item.Process = Process.Start(start);
            if (item.Process is null) throw new InvalidOperationException("The runner process could not be started.");
            item.Process.EnableRaisingEvents = true;
            item.Process.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) UiLog($"Runner stdout. suite={item.Name}; runId={item.CurrentRunId}; message={e.Data}"); };
            item.Process.ErrorDataReceived += (_, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Data)) return;
                UiLog($"Runner stderr. suite={item.Name}; runId={item.CurrentRunId}; message={e.Data}");
                var line = e.Data.Trim();
                // Errors the runner could only print (startup failures, crashes) would otherwise never reach the Overview.
                if (line.StartsWith("[Fatal]", StringComparison.OrdinalIgnoreCase)) Dispatcher.UIThread.Post(() => AddRunnerIssue(item, "Error", "Runner", line["[Fatal]".Length..].Trim()));
                else if (line.StartsWith("[Warning]", StringComparison.OrdinalIgnoreCase)) Dispatcher.UIThread.Post(() => AddRunnerIssue(item, "Warning", "Runner", line["[Warning]".Length..].Trim()));
                else if (line.StartsWith("Unhandled exception", StringComparison.OrdinalIgnoreCase)) Dispatcher.UIThread.Post(() => AddRunnerIssue(item, "Error", "Runner", line));
            };
            item.Process.Exited += (_, _) => UiLog($"Runner process exited. suite={item.Name}; runId={item.CurrentRunId}; processId={item.Process?.Id}; exitCode={item.Process?.ExitCode}; hasEvents={item.EventMessages.Count > 0}");
            item.Process.BeginOutputReadLine();
            item.Process.BeginErrorReadLine();
            UiLog($"Runner launch returned. suite={item.Name}; runId={item.CurrentRunId}; uiLaunchId={uiLaunchId}; processId={item.Process?.Id}; returnedAt={DateTimeOffset.Now:O}");
            item.Status = "Running"; item.LastEvent = $"Started with testcases {selection}"; item.EventPosition = 0; item.EventLineIndex = 0; item.EventLinePositions.Clear(); item.Assertions.Clear();
            item.Requests.Clear(); item.ManualActions.Clear(); item.EventMessages.Clear(); item.CompletedRequests = null; item.AverageMs = null; ClearRunIssues(item);
            item.P95Ms = null; item.RequestsPerSecond = null; item.StartedAt = DateTimeOffset.Now; item.CompletedAt = null;
            item.EventMessages.Add($"{DateTime.Now:HH:mm:ss}  RUN started / testcases {selection}");
            UiLog($"Run state initialized. suite={item.Name}; runId={item.CurrentRunId}; testcases={selection}; mode={item.RowsExecutionMode}; environments={environments}; dataIds={item.DataIdSelection}; internalLog={item.InternalLoggingEnabled}");
        }
        catch (Exception ex)
        {
            UiLog($"Runner launch failed for '{item.Name}': {ex}");
            item.Status = "Launch failed";
            item.LastEvent = ex.Message;
            AddRunnerIssue(item, "Error", "Launch", ex.Message);
            _details.Text = $"Cannot run {item.Name}: {ex.Message}";
        }
    }


    /// <summary>Runs one testcase (optionally only some data rows) of an instance on behalf of the data editor. Returns why it could not start, or null.</summary>
    internal async Task<string?> RunFromEditorAsync(string instanceName, DataEditor.RunRequest request)
    {
        var item = _instances.FirstOrDefault(x => x.Name == instanceName);
        if (item is null) return $"Suite '{instanceName}' is no longer in the dashboard.";
        if (item.Process is { HasExited: false }) return $"{item.Name} is already running; stop it first.";
        // The choices are passed on the command line for this run only, so the dashboard's own saved selection is untouched.
        var (testcases, steps, dataIdSelection) = (item.TestcaseSelection, item.StepSelectionJson, item.DataIdSelection);
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var selection = request.Testcases.Count == 0 ? "0" : string.Join(',', request.Testcases.Select(i => i.ToString(inv)));
        var ids = request.RowsByTestcase is { Count: > 0 } byTestcase
            ? string.Join(';', byTestcase.Select(p => $"{p.Key}:{string.Join(',', p.Value)}"))
            : request.DataIds.Count == 0 || request.Testcases.Count != 1 ? "" : $"{request.Testcases[0]}:{string.Join(',', request.DataIds)}";
        var stepsJson = request.Steps is null ? "" : System.Text.Json.JsonSerializer.Serialize(request.Steps.ToDictionary(p => p.Key, p => p.Value.ToArray()));
        List<(string, string)> overrides = [("--testcases", selection), ("--steps", stepsJson), ("--dataids", ids.Length > 0 ? ids : "0")];
        if (request.RowsMode is { } mode) overrides.Add(("--rows-execution-mode", mode));
        if (request.Rerun) overrides.Add(("--rerun", "true"));
        else if (request.RerunSteps is { Count: > 0 } rerunSteps) overrides.Add(("--rerun-steps", System.Text.Json.JsonSerializer.Serialize(rerunSteps.ToDictionary(p => p.Key, p => p.Value.ToArray()))));
        if (request.TestcasesParallel is { } parallel) overrides.Add(("--scenarios-parallel", parallel ? "true" : "false"));
        if (!string.IsNullOrWhiteSpace(request.RerunOf)) overrides.Add(("--rerun-of", request.RerunOf));
        if (request.Environments is { Count: > 0 } chosenEnvironments) overrides.Add(("--environments-json", System.Text.Json.JsonSerializer.Serialize(chosenEnvironments)));
        if (request.RowsByEnvironment is { Count: > 0 } rowsByEnvironment) overrides.Add(("--rows-by-environment", System.Text.Json.JsonSerializer.Serialize(rowsByEnvironment.ToDictionary(p => p.Key, p => p.Value.ToArray()))));
        item.TestcaseSelection = selection;
        item.StepSelectionJson = stepsJson;
        item.DataIdSelection = ids;
        try { await LaunchAsync(item, overrides); }
        finally { (item.TestcaseSelection, item.StepSelectionJson, item.DataIdSelection) = (testcases, steps, dataIdSelection); }
        return item.Status == "Launch failed" ? item.LastEvent : null;
    }

    /// <summary>Adds an error or warning to the instance's Run issues (shown in the Overview); the same text is only added once per run.</summary>
    private void AddRunnerIssue(InstanceInfo item, string severity, string category, string message, string testcase = "", string step = "", bool fromRequest = false)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        var issue = new RunIssueInfo { Severity = severity, Category = category, Message = message.Trim(), Testcase = testcase, StepName = step, FromRequest = fromRequest };
        if (item.Issues.Any(x => x.Identity.Equals(issue.Identity, StringComparison.OrdinalIgnoreCase) || x.Message.Equals(issue.Message, StringComparison.OrdinalIgnoreCase))) return;
        item.Issues.Add(issue);
        item.LastEvent = $"{severity}: {category} — {issue.Message}";
        UiLog($"Run issue added. suite={item.Name}; severity={severity}; category={category}; message={issue.Message}");
    }

    private void StopOne(InstanceInfo item, bool force)
    {
        {
            try
            {
                if (force)
                {
                    item.Process!.Kill(entireProcessTree: true);
                    item.Status = "Force stopped";
                    item.LastEvent = "Process terminated by user";
                }
                else
                {
                    var controlFolder = item.GenerateResults ? item.ResultsFolder : Path.Combine(item.LogsFolder, ".runtime");
                    Directory.CreateDirectory(controlFolder);
                    var stopFile = Path.Combine(controlFolder, $"run_{item.CurrentRunId}.stop");
                    File.WriteAllText(stopFile, "stop requested by UI");
                    item.Status = "Stopping";
                    item.LastEvent = "Graceful stop requested";
                }
                item.EventMessages.Add($"{DateTime.Now:HH:mm:ss}  {(force ? "FORCE STOP" : "STOP")} requested by user");
                UiLog($"Runner stop requested. suite={item.Name}; runId={item.CurrentRunId}; force={force}; processId={item.Process?.Id}");
            }
            catch (Exception ex)
            {
                item.Status = "Stop failed";
                item.LastEvent = ex.Message;
                UiLog($"Runner stop failed. suite={item.Name}; runId={item.CurrentRunId}; force={force}; error={ex}");
            }
        }
    }

    /// <summary>Replays the instance's current run's event files into its state; returns how many files and events it handled.</summary>
    private (int Files, int Applied) ReadEvents(InstanceInfo item)
    {
        var filesSeen = 0;
        var eventsApplied = 0;
            try
            {
                var eventPattern = string.IsNullOrWhiteSpace(item.CurrentRunId) ? "events_*.ndjson" : $"events_{item.CurrentRunId}*.ndjson";
                var files = !string.IsNullOrEmpty(item.CurrentRunFolder) && Directory.Exists(item.CurrentRunFolder) ? Directory.GetFiles(item.CurrentRunFolder, eventPattern, SearchOption.AllDirectories) : [];
                filesSeen += files.Length;
                foreach (var file in files)
                {
                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream);
                    var text = reader.ReadToEnd();
                    var lines = text.Split('\n');
                    // Only consume newline-terminated records. The final split entry is empty or incomplete.
                    var completeLineCount = Math.Max(0, lines.Length - 1);
                    var eventKey = Path.GetFileName(file);
                    var lineIndex = item.EventLinePositions.GetValueOrDefault(eventKey);
                    while (lineIndex < completeLineCount)
                    {
                        var line = lines[lineIndex++].TrimEnd('\r');
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        try { using var parsed = JsonDocument.Parse(line); ApplyEvent(item, parsed.RootElement); eventsApplied++; } catch (Exception ex) { UiLog($"Invalid event received for '{item.Name}': {ex}"); item.LastEvent = "Invalid event received"; }
                    }
                    item.EventLinePositions[eventKey] = lineIndex;
                }
            }
            catch (IOException) { /* The runner may be rotating or opening the event file; retry on the next tick. */ }
            catch (UnauthorizedAccessException) { /* The file may be temporarily locked; retry on the next tick. */ }
        return (filesSeen, eventsApplied);
    }

    private void PollEvents()
    {
        var pollStarted = Stopwatch.GetTimestamp();
        var filesSeen = 0;
        var eventsApplied = 0;
        foreach (var item in _instances)
        {
            (int Files, int Applied) filesSeenAndApplied;
            filesSeenAndApplied = ReadEvents(item);
            filesSeen += filesSeenAndApplied.Files; eventsApplied += filesSeenAndApplied.Applied;
            if (item.Process is { HasExited: true } && (item.Status == "Running" || item.Status == "Stopping"))
            {
                item.CurrentRunFolder = FindRunFolder(item, item.CurrentRunId) ?? item.CurrentRunFolder;
                item.Status = item.Process.ExitCode == 0 ? "Passed" : item.Process.ExitCode == 3 ? "Cancelled" : "Failed";
                item.CompletedAt ??= DateTimeOffset.Now;
                if (item.Process.ExitCode is not (0 or 3 or 2) && !item.Issues.Any(i => i.Severity.Equals("Error", StringComparison.OrdinalIgnoreCase) && !i.FromRequest))
                    AddRunnerIssue(item, "Error", "Runner", $"The runner stopped with exit code {item.Process.ExitCode} before it reported a result. See the internal log for details.");
                UiLog($"Runner process exited. suite={item.Name}; runId={item.CurrentRunId}; processId={item.Process.Id}; exitCode={item.Process.ExitCode}; observedAt={DateTimeOffset.Now:O}");
            }
        }
        var pollElapsedMs = Stopwatch.GetElapsedTime(pollStarted).TotalMilliseconds;
        if (eventsApplied > 0 || pollElapsedMs >= 100)
            UiLog($"UI poll completed. filesSeen={filesSeen}; eventsApplied={eventsApplied}; elapsedMs={pollElapsedMs:F1}; observedAt={DateTimeOffset.Now:O}");
        if (_instanceList.SelectedItem is InstanceInfo selected)
        {
            _selectedInstance = selected;
            UpdateDetailsText();
        }
    }

    private void ApplyEvent(InstanceInfo item, JsonElement e)
    {
        RecordDashboardEvent(item, e);
        var type = e.GetProperty("eventType").GetString();
        if (type == "run-issue")
        {
            var issue = new RunIssueInfo
            {
                Severity = e.TryGetProperty("severity", out var severity) ? severity.GetString() ?? "Error" : "Error",
                Category = e.TryGetProperty("category", out var category) ? category.GetString() ?? "Runner" : "Runner",
                Message = e.TryGetProperty("message", out var message) ? message.GetString() ?? "" : "",
                Environment = e.TryGetProperty("environment", out var issueEnvironment) ? issueEnvironment.GetString() ?? "" : "",
                Testcase = e.TryGetProperty("testcase", out var issueTestcase) ? issueTestcase.GetString() ?? "" : "",
                DataId = e.TryGetProperty("dataId", out var issueDataId) ? issueDataId.GetString() ?? "" : "",
                StepName = e.TryGetProperty("stepName", out var issueStep) ? issueStep.GetString() ?? "" : "",
                OccurredAt = e.TryGetProperty("occurredAt", out var occurred) && occurred.TryGetDateTimeOffset(out var issueTime) ? issueTime : DateTimeOffset.Now
            };
            if (!item.Issues.Any(x => x.Identity.Equals(issue.Identity, StringComparison.OrdinalIgnoreCase))) item.Issues.Add(issue);
            item.LastEvent = $"{issue.Severity}: {issue.Category} — {issue.Message}";
            UiLog($"Runner issue applied. suite={item.Name}; severity={issue.Severity}; category={issue.Category}; message={issue.Message}");
        }
        if (type == "actionmanual-pending")
        {
            var requestId = e.GetProperty("requestId").GetString() ?? "";
            var environment = e.TryGetProperty("environment", out var manualEnvironment) ? manualEnvironment.GetString() ?? "" : "";
            var testcaseIndex = e.GetProperty("testcaseIndex").GetInt32();
            var testcase = e.GetProperty("testcase").GetString() ?? "";
            var dataId = e.GetProperty("dataId").GetString() ?? "";
            var stepName = e.GetProperty("stepName").GetString() ?? "";
            // One entry per pending request: a manual step inside a loop (or an asynchronous one) asks again and again with the same testcase, row and step, and each ask has its own request id.
            var existing = item.ManualActions.FirstOrDefault(x => x.RequestId.Equals(requestId, StringComparison.OrdinalIgnoreCase));
            var action = existing ?? new ActionManualInfo
            {
                RequestId = requestId, TestcaseIndex = testcaseIndex, Testcase = testcase,
                DataId = dataId, StepName = stepName, Environment = environment,
                ManualInfo = e.TryGetProperty("manualInfo", out var manualInfo) ? manualInfo.GetString() ?? "" : "",
                TimeoutMinutes = e.TryGetProperty("timeoutMinutes", out var timeoutMinutes) ? timeoutMinutes.GetInt32() : 1,
                StartedAt = e.TryGetProperty("startedAt", out var startedAt) && startedAt.TryGetDateTimeOffset(out var parsedStartedAt) ? parsedStartedAt : DateTimeOffset.Now,
                ControlFolder = e.TryGetProperty("controlFolder", out var controlFolder) ? controlFolder.GetString() ?? "" : ""
            };
            if (existing is null) item.ManualActions.Add(action);
            else { existing.ManualInfo = action.ManualInfo; existing.TimeoutMinutes = action.TimeoutMinutes; existing.ControlFolder = action.ControlFolder; }
            // Answered asks of the same step are dropped (the new one replaces them); asks still waiting for an answer stay, so none is lost.
            item.ManualActions.RemoveAll(x => x != action && x.Identity.Equals(action.Identity, StringComparison.OrdinalIgnoreCase) && !x.Status.Equals("Pending", StringComparison.OrdinalIgnoreCase));
            item.LastEvent = $"ACTION MANUAL PENDING: {requestId} / {action.Environment} / {action.StepName}";
            UiLog($"Runner event applied. type=actionmanual-pending; suite={item.Name}; requestId={requestId}; environment={action.Environment}; step={action.StepName}");
            RefreshActionManualPanel();
        }
        if (type == "actionmanual-completed")
        {
            var requestId = e.GetProperty("requestId").GetString() ?? "";
            var action = item.ManualActions.FirstOrDefault(x => x.RequestId.Equals(requestId, StringComparison.OrdinalIgnoreCase));
            if (action is not null) { action.Status = e.GetProperty("result").GetString() ?? "Failed"; action.Comment = e.TryGetProperty("comment", out var comment) ? comment.GetString() ?? "" : ""; }
            RefreshActionManualPanel();
        }
        if (type == "request-completed")
        {
            var error = e.TryGetProperty("errorMessage", out var errorProperty) ? errorProperty.GetString() : "";
            var stepType = e.TryGetProperty("stepType", out var stepTypeProperty) ? stepTypeProperty.GetString() : "";
            var template = e.TryGetProperty("template", out var templateProperty) ? templateProperty.GetString() : "";
            var targetUrl = e.TryGetProperty("targetUrl", out var urlProperty) ? urlProperty.GetString() : "";
            var status = e.TryGetProperty("httpStatus", out var statusProperty) ? statusProperty.GetInt32().ToString() : "";
            var failureCategory = e.TryGetProperty("failureCategory", out var categoryProperty) ? categoryProperty.GetString() ?? "" : "";
            var runtimeReference = e.TryGetProperty("runtimeReference", out var referenceProperty) ? referenceProperty.GetString() ?? "" : "";
            var failurePrefix = failureCategory.Equals("RuntimeReference", StringComparison.OrdinalIgnoreCase) ? $"RUNTIME REFERENCE FAILED: {runtimeReference} | " : "";
            item.LastEvent = $"{failurePrefix}DataId {e.GetProperty("dataId").GetString()} / Step {e.GetProperty("stepName").GetString()} [{stepType}] {e.GetProperty("result").GetString()} | HTTP {status} | assertions passed: {e.GetProperty("assertionsPassed").GetInt32()}, failed: {e.GetProperty("assertionsFailed").GetInt32()} | error: {error} | template: {template} | url: {targetUrl}";
            UiLog($"Runner event applied. type=request-completed; suite={item.Name}; runId={item.CurrentRunId}; dataId={e.GetProperty("dataId").GetString()}; step={e.GetProperty("stepName").GetString()}; result={e.GetProperty("result").GetString()}; status={status}; failureCategory={failureCategory}; runtimeReference={runtimeReference}; assertionsPassed={e.GetProperty("assertionsPassed").GetInt32()}; assertionsFailed={e.GetProperty("assertionsFailed").GetInt32()}; error={error}");
        }
        if (type == "assertion-completed")
        {
            var assertion = new AssertionInfo
            {
                TestcaseIndex = e.GetProperty("testcaseIndex").GetInt32(), Testcase = e.GetProperty("testcase").GetString() ?? "", DataId = e.GetProperty("dataId").GetString() ?? "", StepName = e.GetProperty("stepName").GetString() ?? "",
                ResponsePath = e.GetProperty("responsePath").GetString() ?? "", ResponseHeader = $"{e.GetProperty("stepName").GetString()}.{e.GetProperty("responsePath").GetString()}", AssertionVerb = e.GetProperty("assertionVerb").GetString() ?? "", AssertionType = e.TryGetProperty("assertionType", out var assertionType) ? assertionType.GetString() ?? "" : "", AssertionMeaning = e.TryGetProperty("assertionMeaning", out var assertionMeaning) ? assertionMeaning.GetString() ?? "" : "", ExpectedValue = e.GetProperty("expectedValue").GetString() ?? "", ActualValue = e.GetProperty("actualValue").GetString() ?? "", Result = e.GetProperty("result").GetString() ?? "", FailureMessage = e.GetProperty("failureMessage").GetString() ?? "", ExtractVariable = "",
                Environment = e.TryGetProperty("environment", out var environment) ? environment.GetString() ?? "" : "",
                ExcelRowNumber = e.TryGetProperty("excelRowNumber", out var row) ? row.GetInt32() : 0, ExpectedValueColumn = e.TryGetProperty("expectedValueColumn", out var col) ? col.GetInt32() : 0,
                KnownBug = e.TryGetProperty("knownBug", out var bug) && bug.ValueKind == JsonValueKind.True, BugDescription = e.TryGetProperty("bugDescription", out var bugText) ? bugText.GetString() ?? "" : "", BugEnvironments = e.TryGetProperty("bugEnvironments", out var bugEnvs) ? bugEnvs.GetString() ?? "" : ""
            };
            item.Assertions.Add(assertion);
            if (assertion.Result == "FAIL") item.LastEvent = $"FAILED: {assertion.ResponsePath} expected {assertion.ExpectedValue} actual {assertion.ActualValue}";
            UiLog($"Runner event applied. type=assertion-completed; suite={item.Name}; runId={item.CurrentRunId}; dataId={assertion.DataId}; step={assertion.StepName}; path={assertion.ResponsePath}; result={assertion.Result}; environment={assertion.Environment}");
        }
        if (type == "run-completed")
        {
            item.Status = DashboardStyle.Status(e.GetProperty("result").GetString() ?? "Completed");
            item.CompletedAt = DateTimeOffset.Now;
            var p95 = e.TryGetProperty("p95DurationMs", out var p95Property) ? p95Property.GetInt64() : 0;
            var rps = e.TryGetProperty("requestsPerSecond", out var rpsProperty) ? rpsProperty.GetDouble() : 0;
            if (e.TryGetProperty("historyFile", out var history) && !string.IsNullOrWhiteSpace(history.GetString()))
            {
                var historyPath = history.GetString()!;
                item.CurrentRunFolder = Path.GetDirectoryName(Path.GetFullPath(historyPath)) ?? item.CurrentRunFolder;
                item.LastEvent = $"Run completed: {item.Status}; p95: {p95} ms; RPS: {rps:F2}; history: {historyPath}";
            }
            var completedHistory = e.TryGetProperty("historyFile", out var historyEvent) ? historyEvent.GetString() ?? "" : "";
            UiLog($"Runner event applied. type=run-completed; suite={item.Name}; runId={item.CurrentRunId}; result={item.Status}; history={completedHistory}");
        }
    }

    private void ShowDetails(InstanceInfo? item)
    {
        _selectedInstance = item;
        CatchUpInBackground(item);
        UiLog($"Details selection changed. suite={item?.Name ?? "<none>"}; assertions={item?.Assertions.Count ?? 0}");
        UpdateEnvironmentFilterOptions();
        UpdateDetailsText();
        RefreshAssertionList();
        BuildConfiguration();
        RefreshDashboardDetails(true);
    }

    private void UpdateDetailsText()
    {
        RefreshDashboardDetails();
    }

    private void OpenLatestResultWorkbook()
    {
        if (_selectedInstance is null) { _details.Text = "Select a suite first."; UiLog("Open result workbook ignored. reason=no-selected-instance"); return; }
        var folder = _selectedInstance.CurrentRunFolder;
        if (Directory.Exists(folder) && Path.GetFileName(folder).Equals("log", StringComparison.OrdinalIgnoreCase))
            folder = Directory.GetParent(folder)?.FullName ?? folder;
        var path = !string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*.xlsx", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
            : null;
        path ??= Directory.Exists(_selectedInstance.HistoryFolder)
            ? Directory.GetFiles(_selectedInstance.HistoryFolder, "*.xlsx", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
            : null;
        if (path is null) { _details.Text = "No result Excel workbook exists for the current run yet."; UiLog($"Open result workbook ignored. suite={_selectedInstance.Name}; reason=file-not-found"); return; }
        UiLog($"Opening latest result workbook. suite={_selectedInstance.Name}; path={path}");
        OpenExcelFile(path, "result workbook");
    }

    private async Task GenerateAssertionComparisonAsync(bool openInEditor = false)
    {
        if (_selectedInstance is null)
        {
            _details.Text = "Select a suite first.";
            UiLog("Assertion comparison ignored. reason=no-selected-instance");
            return;
        }

        var instance = _selectedInstance;
        var snapshot = instance.Assertions.Select(a => new AssertionSnapshot(
            a.Environment, a.Testcase, a.DataId, a.StepName, a.ResponsePath,
            a.AssertionVerb, a.ExpectedValue, a.ActualValue, a.Result, a.FailureMessage)).ToList();
        if (snapshot.Count == 0)
        {
            _details.Text = "No assertions are available for comparison yet.";
            UiLog($"Assertion comparison ignored. suite={instance.Name}; reason=no-assertions");
            return;
        }

        var outputFolder = Path.Combine(instance.ResultsFolder, "failed");
        var outputPath = Path.Combine(outputFolder, $"AssertionComparison_{instance.CurrentRunId}_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx");
        _details.Text = $"Generating assertion comparison...\nAssertions captured: {snapshot.Count}";
        UiLog($"Assertion comparison started. suite={instance.Name}; runId={instance.CurrentRunId}; assertions={snapshot.Count}; output={outputPath}");
        try
        {
            await Task.Run(() => CreateAssertionComparisonWorkbook(snapshot, outputPath));
            _details.Text = $"Assertion comparison created:\n{outputPath}";
            if (openInEditor)
            {
                DatasetEditorLauncher.Open(outputPath);
                _details.Text = $"Assertion comparison opened in the spreadsheet editor:\n{outputPath}";
            }
            UiLog($"Assertion comparison completed. suite={instance.Name}; runId={instance.CurrentRunId}; output={outputPath}");
        }
        catch (Exception ex)
        {
            _details.Text = $"Could not create assertion comparison:\n{ex.Message}";
            UiLog($"Assertion comparison failed. suite={instance.Name}; runId={instance.CurrentRunId}; error={ex}");
        }
    }

    private static void CreateAssertionComparisonWorkbook(IReadOnlyList<AssertionSnapshot> assertions, string outputPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        var environments = assertions.Select(a => string.IsNullOrWhiteSpace(a.Environment) ? "(unknown)" : a.Environment)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToList();
        var grouped = assertions
            .GroupBy(a => new AssertionComparisonKey(a.Testcase, a.DataId, a.StepName, a.ResponsePath, a.AssertionVerb))
            .OrderBy(group => group.Key.Testcase, StringComparer.OrdinalIgnoreCase)
            .ThenBy(group => group.Key.DataId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(group => group.Key.StepName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(group => group.Key.ResponsePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var rows = grouped.Select(group => new ComparisonRow(group.Key, environments.ToDictionary(
            environment => environment,
                environment => group.Where(a => (string.IsNullOrWhiteSpace(a.Environment) ? "(unknown)" : a.Environment).Equals(environment, StringComparison.OrdinalIgnoreCase))
                .OrderBy(a => a.Result == "FAIL" ? 0 : 1).FirstOrDefault(), StringComparer.OrdinalIgnoreCase))).ToList();
        var failedRows = rows.Where(row => row.Values.Values.Any(value => value?.Result == "FAIL")).ToList();
        var differentRows = rows.Where(row => row.Values.Values.Select(value => value?.Result ?? "MISSING").Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1
            || row.Values.Values.Select(value => value?.ActualValue ?? "MISSING").Distinct(StringComparer.Ordinal).Count() > 1).ToList();

        using var workbook = new XLWorkbook();
        WriteComparisonSheet(workbook.Worksheets.Add("Comparison"), rows, environments);
        WriteComparisonSheet(workbook.Worksheets.Add("FailedOnly"), failedRows, environments);
        WriteComparisonSheet(workbook.Worksheets.Add("Differences"), differentRows, environments);

        var summary = workbook.Worksheets.Add("Summary");
        summary.Cell(1, 1).Value = "Environment";
        summary.Cell(1, 2).Value = "Assertions";
        summary.Cell(1, 3).Value = "Passed";
        summary.Cell(1, 4).Value = "Failed";
        summary.Cell(1, 5).Value = "Missing";
        summary.Cell(1, 6).Value = "Pass rate";
        for (var i = 0; i < environments.Count; i++)
        {
            var environment = environments[i];
            var values = assertions.Where(a => (string.IsNullOrWhiteSpace(a.Environment) ? "(unknown)" : a.Environment).Equals(environment, StringComparison.OrdinalIgnoreCase)).ToList();
            var row = i + 2;
            var passed = values.Count(a => a.Result == "PASS");
            var failed = values.Count(a => a.Result == "FAIL");
            var missing = values.Count(a => a.ActualValue == "<missing>");
            summary.Cell(row, 1).Value = environment;
            summary.Cell(row, 2).Value = values.Count;
            summary.Cell(row, 3).Value = passed;
            summary.Cell(row, 4).Value = failed;
            summary.Cell(row, 5).Value = missing;
            summary.Cell(row, 6).Value = values.Count == 0 ? 0 : (double)passed / values.Count;
            summary.Cell(row, 6).Style.NumberFormat.Format = "0.00%";
        }
        StyleHeader(summary.Row(1));
        summary.Columns().AdjustToContents();
        workbook.SaveAs(outputPath);
    }

    private sealed record ComparisonRow(AssertionComparisonKey Key, Dictionary<string, AssertionSnapshot?> Values);

    private static void WriteComparisonSheet(IXLWorksheet sheet, IReadOnlyList<ComparisonRow> rows, IReadOnlyList<string> environments)
    {
        var headers = new List<string> { "Testcase", "Data ID", "Step", "Response path", "Operator" };
        foreach (var environment in environments)
        {
            headers.Add($"{environment} result");
            headers.Add($"{environment} expected");
            headers.Add($"{environment} actual");
            headers.Add($"{environment} failure");
        }
        headers.Add("Different between environments");
        for (var i = 0; i < headers.Count; i++) sheet.Cell(1, i + 1).Value = headers[i];
        for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            var row = rows[rowIndex];
            var excelRow = rowIndex + 2;
            sheet.Cell(excelRow, 1).Value = row.Key.Testcase;
            sheet.Cell(excelRow, 2).Value = row.Key.DataId;
            sheet.Cell(excelRow, 3).Value = row.Key.StepName;
            sheet.Cell(excelRow, 4).Value = row.Key.ResponsePath;
            sheet.Cell(excelRow, 5).Value = row.Key.AssertionVerb;
            var column = 6;
            foreach (var environment in environments)
            {
                row.Values.TryGetValue(environment, out var value);
                sheet.Cell(excelRow, column++).Value = value?.Result ?? "MISSING";
                sheet.Cell(excelRow, column++).Value = value?.ExpectedValue ?? "";
                sheet.Cell(excelRow, column++).Value = value?.ActualValue ?? "MISSING";
                sheet.Cell(excelRow, column++).Value = value?.FailureMessage ?? "";
            }
            var resultSet = row.Values.Values.Select(value => value?.Result ?? "MISSING").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var actualSet = row.Values.Values.Select(value => value?.ActualValue ?? "MISSING").Distinct(StringComparer.Ordinal).ToList();
            sheet.Cell(excelRow, column).Value = resultSet.Count > 1 || actualSet.Count > 1 ? "YES" : "NO";
        }
        StyleHeader(sheet.Row(1));
        sheet.SheetView.FreezeRows(1);
        sheet.Columns().AdjustToContents();
        foreach (var column in sheet.Columns())
            if (column.Width > 60) column.Width = 60;
    }

    private static void StyleHeader(IXLRow row)
    {
        row.Style.Font.Bold = true;
        row.Style.Fill.BackgroundColor = XLColor.LightBlue;
    }

    private void OpenTemplatesFolder()
    {
        if (_selectedInstance is null) { _details.Text = "Select a suite first."; UiLog("Open Templates folder ignored. reason=no-selected-instance"); return; }
        UiLog($"Opening Templates folder. suite={_selectedInstance.Name}; path={_selectedInstance.TemplatesFolder}");
        OpenFolder(_selectedInstance.TemplatesFolder, "Templates folder");
    }

    private void OpenExcelFile(string path, string description) => OpenFile(path, description);

    private void OpenFile(string path, string description)
    {
        if (!File.Exists(path)) { UiLog($"Cannot open {description}; file not found: {path}"); _details.Text = $"File not found: {path}"; return; }
        try { SystemDefaultFileOpener.Open(path); UiLog($"Requested system-default app for {description}: {path}"); }
        catch (Exception ex)
        {
            UiLog($"Could not open {description} with the system default application: {ex}");
            _details.Text = $"Could not open {description}: {ex.Message}. Set a default app for this file type in your system settings.";
        }
    }

    private void OpenFolder(string path, string description)
    {
        if (!Directory.Exists(path)) { UiLog($"Cannot open {description}; folder not found: {path}"); _details.Text = $"Folder not found: {path}"; return; }
        try { SystemDefaultFileOpener.Open(path); UiLog($"Requested system-default app for {description}: {path}"); }
        catch (Exception ex) { UiLog($"Could not open {description} '{path}': {ex}"); _details.Text = ex.Message; }
    }

    private void UiLog(string message)
    {
        try
        {
            var path = Path.GetFullPath(_config.UiLogFile);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"{DateTimeOffset.Now:O} [UI] {message}{Environment.NewLine}");
        }
        catch { /* UI logging must never prevent the instance manager from operating. */ }
    }

    private static List<string> FindInternalLogs(InstanceInfo item)
    {
        var roots = new[] { item.CurrentRunFolder, item.LogsFolder, item.ResultsFolder }
            .Where(path => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var all = roots.SelectMany(path => Directory.GetFiles(path, "*.log", SearchOption.AllDirectories))
            .Where(path => Path.GetFileName(path).Equals("internal.log", StringComparison.OrdinalIgnoreCase)
                || (Path.GetFileName(path).Contains("_Run_", StringComparison.OrdinalIgnoreCase)
                    && !Path.GetFileName(path).EndsWith("_process.log", StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!string.IsNullOrWhiteSpace(item.CurrentRunId))
        {
            var shortRunId = item.CurrentRunId.Length <= 8 ? item.CurrentRunId : item.CurrentRunId[^8..];
            var currentRun = all.Where(path => path.Contains(item.CurrentRunId, StringComparison.OrdinalIgnoreCase) || path.Contains($"_Run_{shortRunId}", StringComparison.OrdinalIgnoreCase)).ToList();
            if (currentRun.Count > 0) all = currentRun;
        }
        return all.OrderBy(path => FindEnvironmentLabel(path, item), StringComparer.OrdinalIgnoreCase)
            .ThenBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string FindEnvironmentLabel(string path, InstanceInfo item)
    {
        var name = Path.GetFileName(path);
        foreach (var environment in item.EnvironmentOptions.OrderByDescending(x => x.Length))
        {
            var safe = SafeFileNamePart(environment);
            if (!string.IsNullOrWhiteSpace(safe) && name.Contains($"_{safe}_", StringComparison.OrdinalIgnoreCase)) return string.IsNullOrWhiteSpace(environment) ? "default" : environment;
        }
        if (name.Contains("_default_", StringComparison.OrdinalIgnoreCase)) return "default";
        var segments = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        foreach (var environment in item.EnvironmentOptions.OrderByDescending(x => x.Length))
            if (segments.Any(segment => segment.Equals(environment, StringComparison.OrdinalIgnoreCase))) return environment;
        for (var i = 0; i < segments.Length; i++)
            if (segments[i].Equals("environment", StringComparison.OrdinalIgnoreCase) && i + 1 < segments.Length) return segments[i + 1];
        return segments.Length > 1 ? segments[^2] : "unknown";
    }

    private static string FindTestcaseLabel(string path, InstanceInfo item)
    {
        var file = Path.GetFileNameWithoutExtension(path);
        var runMarker = file.LastIndexOf("_Run_", StringComparison.OrdinalIgnoreCase);
        if (runMarker < 0) return Path.GetFileNameWithoutExtension(path);
        var prefix = file[..runMarker];
        var resultMarker = prefix.LastIndexOf("_passed_", StringComparison.OrdinalIgnoreCase);
        if (resultMarker < 0) resultMarker = prefix.LastIndexOf("_failed_", StringComparison.OrdinalIgnoreCase);
        if (resultMarker < 0) resultMarker = prefix.LastIndexOf("_cancelled_", StringComparison.OrdinalIgnoreCase);
        if (resultMarker < 0) return prefix;
        var testcaseAndEnvironment = prefix[..resultMarker];
        foreach (var environment in item.EnvironmentOptions.OrderByDescending(x => x.Length))
        {
            var safe = SafeFileNamePart(environment);
            var suffix = "_" + (string.IsNullOrWhiteSpace(safe) ? "default" : safe);
            if (testcaseAndEnvironment.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return testcaseAndEnvironment[..^suffix.Length];
        }
        if (testcaseAndEnvironment.EndsWith("_default", StringComparison.OrdinalIgnoreCase)) return testcaseAndEnvironment[..^8];
        return testcaseAndEnvironment;
    }

    private static string SafeFileNamePart(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string((value ?? string.Empty).Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "default" : cleaned;
    }

    private static string NormalizeRowsExecutionMode(string? value)
        => value?.Equals("sequential", StringComparison.OrdinalIgnoreCase) == true || value?.Equals("loop", StringComparison.OrdinalIgnoreCase) == true
            ? "sequential"
            : "parallel";

    private static string? FindRunFolder(InstanceInfo item, string runId)
    {
        if (string.IsNullOrWhiteSpace(runId) || !Directory.Exists(item.ResultsFolder)) return null;
        var eventFile = Directory.GetFiles(item.ResultsFolder, $"events_{runId}*.ndjson", SearchOption.AllDirectories)
            .FirstOrDefault(path => path.Contains(Path.DirectorySeparatorChar + "pass" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                                 || path.Contains(Path.DirectorySeparatorChar + "failed" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        if (eventFile is null) return null;
        var eventDirectory = Directory.GetParent(eventFile);
        if (eventDirectory is null) return null;
        // Events are stored in <run-folder>/log; the Excel history workbook is in <run-folder>.
        return eventDirectory.Name.Equals("log", StringComparison.OrdinalIgnoreCase)
            ? eventDirectory.Parent?.FullName
            : eventDirectory.FullName;
    }

    /// <param name="settingsFile">The central settings file when it is known (after a tidy-up); otherwise it is looked for.</param>
    private static UiConfig LoadConfig(string? settingsFile = null)
    {
        var basePath = AppContext.BaseDirectory;
        var root = new ConfigurationBuilder().SetBasePath(basePath).AddJsonFile("appsettings.json", optional: true).Build();
        var config = new UiConfig(); root.Bind(config);
        config.InstancesRoot = ResolveConfiguredPath(config.InstancesRoot, basePath);
        // settings kept from before the program got its name still say LoadTestingTool.exe
        config.RunnerDll = ResolveConfiguredPath(config.RunnerDll, basePath);
        if (!File.Exists(config.RunnerDll)) config.RunnerDll = ResolveConfiguredPath(ProductNames.Current(config.RunnerDll), basePath);
        config.SettingsFile = settingsFile ?? ResolveConfiguredPath(config.SettingsFile, basePath);
        config.DocumentationFile = ResolveConfiguredPath(config.DocumentationFile, basePath);
        config.UiLogFile = ResolveConfiguredPath(config.UiLogFile, basePath);
        if (File.Exists(config.SettingsFile))
        {
            try
            {
                var central = JsonNode.Parse(File.ReadAllText(config.SettingsFile)) as JsonObject;
                if (central is not null)
                {
                    if (central["InstancesRoot"] is JsonValue instancesRoot && !string.IsNullOrWhiteSpace(instancesRoot.ToString()))
                        config.InstancesRoot = ResolveConfiguredPath(instancesRoot.ToString(), Path.GetDirectoryName(config.SettingsFile)!);
                    else config.InstancesRoot = Path.Combine(Path.GetDirectoryName(config.SettingsFile)!, LoadTestingTool.Editing.SuiteNames.DefaultRoot(Path.GetDirectoryName(config.SettingsFile)!));
                    if (central["WorkbookName"] is JsonValue workbookName && !string.IsNullOrWhiteSpace(workbookName.ToString()))
                        config.WorkbookName = Path.GetFileName(workbookName.ToString());
                    if (central["DataEngineBackupFolder"] is JsonValue backupFolder && !string.IsNullOrWhiteSpace(backupFolder.ToString()))
                        config.DataEngineBackupFolder = ResolveConfiguredPath(backupFolder.ToString(), Path.GetDirectoryName(config.SettingsFile)!);
                    if (int.TryParse(central["MaxParallelRows"]?.ToString() ?? central["MaxConcurrentRows"]?.ToString(), out var maxParallelRows)) config.MaxParallelRows = Math.Clamp(maxParallelRows, 1, 100);
                    if (int.TryParse(central["Iterations"]?.ToString(), out var iterations)) config.Iterations = Math.Max(1, iterations);
                    if (int.TryParse(central["ParallelRowStartIntervalMs"]?.ToString() ?? central["ThreadIntervalMs"]?.ToString(), out var threadInterval)) config.ParallelRowStartIntervalMs = Math.Max(0, threadInterval);
                    if (int.TryParse(central["IterationIntervalMs"]?.ToString(), out var iterationInterval)) config.IterationIntervalMs = Math.Max(0, iterationInterval);
                    if (bool.TryParse(central["SpoolResultsToDisk"]?.ToString(), out var spoolResultsToDisk)) config.SpoolResultsToDisk = spoolResultsToDisk;
                    config.RowsExecutionMode = NormalizeRowsExecutionMode(central["RowsExecutionMode"]?.ToString() ?? central["ExecutionMode"]?.ToString());
                    if (bool.TryParse(central["RunEnvironmentsParallel"]?.ToString(), out var environmentsParallel)) config.RunEnvironmentsParallel = environmentsParallel;
                    else if (bool.TryParse(central["RunScenariosInParallel"]?.ToString(), out var legacyParallel)) config.RunEnvironmentsParallel = legacyParallel;
                    if (bool.TryParse(central["GenerateResults"]?.ToString(), out var generateResults)) config.GenerateResults = generateResults;
                    var environments = central["Environments"]?.Deserialize<List<string>>();
                    if (environments is not null) config.Environments = environments.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
                    var instances = central["Instances"]?.Deserialize<Dictionary<string, UiInstanceDefinition>>();
                    if (instances is not null) config.Instances = new Dictionary<string, UiInstanceDefinition>(instances, StringComparer.OrdinalIgnoreCase);
                }
            }
            catch (Exception ex) { Console.Error.WriteLine($"Could not load central runner settings: {ex.Message}"); }
            // the built-in language model lives beside Instances, in the folder of the central settings
            LoadTestingTool.Execution.LocalAi.BuiltInModel.UseAppRoot(Path.GetDirectoryName(config.SettingsFile));
        }
        return config;
    }

    /// <summary>
    /// An Instances folder is the real one when it holds instance subfolders with a workbook,
    /// or when it sits next to the central appsettings.json (the packaged layout, even if empty).
    /// An empty Instances folder auto-created under bin/ by a dev run is not usable.
    /// </summary>
    private static bool IsUsableInstancesRoot(string folder)
    {
        try
        {
            if (File.Exists(Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder)) ?? folder, "appsettings.json"))) return true;
            return Directory.EnumerateDirectories(folder).Any(sub => Directory.EnumerateFiles(sub, "*.xlsx", SearchOption.TopDirectoryOnly)
                .Any(file => !Path.GetFileName(file).StartsWith("~$", StringComparison.Ordinal)));
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static string ResolveConfiguredPath(string configured, string basePath)
    {
        if (string.IsNullOrWhiteSpace(configured)) return configured;
        if (Path.IsPathRooted(configured)) return Path.GetFullPath(configured);

        var direct = Path.GetFullPath(configured, basePath);
        var configuredLeaf = Path.GetFileName(Path.TrimEndingDirectorySeparator(configured));
        var directDirectoryIsUsable = !LoadTestingTool.Editing.SuiteNames.IsRoot(configuredLeaf)
            || (Directory.Exists(direct) && IsUsableInstancesRoot(direct));
        if (File.Exists(direct) || (Directory.Exists(direct) && directDirectoryIsUsable)) return direct;

        // Development output is nested below src/LoadTestingTool.UI/bin, while
        // the packaged dashboard keeps appsettings, Instances, and Runner next
        // to the UI directory. Try the same configured path from each ancestor,
        // nearest first, so a publish folder placed inside the source tree never
        // picks up the source tree's own Instances/appsettings.
        var ancestors = new List<DirectoryInfo>();
        for (var directory = new DirectoryInfo(basePath); directory is not null; directory = directory.Parent) ancestors.Add(directory);
        foreach (var directory in ancestors)
        {
            var candidate = Path.GetFullPath(configured, directory.FullName);
            if (File.Exists(candidate) || Directory.Exists(candidate)) return candidate;
        }

        var fileName = Path.GetFileName(configured);
        var leaf = Path.GetFileName(Path.TrimEndingDirectorySeparator(configured));

        if (fileName.Equals("appsettings.json", StringComparison.OrdinalIgnoreCase))
            foreach (var directory in ancestors)
                if (File.Exists(Path.Combine(directory.FullName, fileName))) return Path.Combine(directory.FullName, fileName);

        if (LoadTestingTool.Editing.SuiteNames.IsRoot(leaf))
            foreach (var directory in ancestors)
                if (Directory.Exists(Path.Combine(directory.FullName, leaf))) return Path.Combine(directory.FullName, leaf);

        if (fileName.Equals(ProductNames.Runner + ".exe", StringComparison.OrdinalIgnoreCase))
            foreach (var directory in ancestors)
                foreach (var relative in new[] { $"bin/Debug/net10.0/{ProductNames.Runner}.dll", $"bin/Release/net10.0/{ProductNames.Runner}.dll", $"bin/Debug/net10.0/{ProductNames.Runner}.exe", $"bin/Release/net10.0/{ProductNames.Runner}.exe" })
                {
                    var candidate = Path.Combine(directory.FullName, relative);
                    if (File.Exists(candidate)) return candidate;
                }

        return direct;
    }
}
