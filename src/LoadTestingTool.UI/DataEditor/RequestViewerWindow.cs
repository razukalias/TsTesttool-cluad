using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using LoadTestingTool.Execution;
using LoadTestingTool.Execution.WebFlow;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>
/// View requests: the recorded requests of a Web step (a hybrid load's .hybrid.json, a Requests only template, a recorded requests file) as a list
/// with a filter and quick chips, and one request's address, body, values it takes and checks. When the step allows it, a request can be turned off
/// or changed; the change is kept in the step (my changes) and put on every new recording, so a new recording does not lose it.
/// </summary>
public sealed class RequestViewerWindow : Window
{
    private static readonly IBrush Muted = Palette.Brush("#8EA4BC");
    private static readonly FontFamily Mono = new("Consolas");
    private static readonly string[] Chips = ["All", "Pages", "Background", "Noise", "Linked", "Failed", "Changed"];

    private readonly string _file;
    private readonly Action<string>? _save;
    private readonly List<WebFlowChange> _changes;
    private readonly List<(WebFlowRequest Request, string Path, int Nth)> _keys;
    private readonly List<HybridNoise> _noise;
    private readonly Dictionary<int, string> _failed = [];
    private readonly TextBox _filter = new() { Watermark = "Find in address, body, values …", Tag = "requests-filter" };
    private readonly ListBox _list = new() { Tag = "requests-list" };
    private readonly TextBlock _count = new() { FontSize = 12, Foreground = Muted, Tag = "requests-count" };
    private readonly StackPanel _details = new() { Spacing = 8, Tag = "request-details" };
    private readonly WrapPanel _chips = new() { Tag = "requests-chips" };
    private string _chip = "All";
    private string _said = string.Empty;

    /// <param name="file">The requests file (as recorded, without my changes).</param>
    /// <param name="stepName">The step, for the comparison files of its last run (Logs/WebFlow/&lt;step&gt;-request&lt;n&gt;-….html).</param>
    /// <param name="workspaceRoot">The folder of the workbook.</param>
    /// <param name="changesJson">The step's RequestChanges.</param>
    /// <param name="save">Writes the step's RequestChanges; null: the list is read only.</param>
    public RequestViewerWindow(string file, string stepName, string workspaceRoot, string changesJson, Action<string>? save)
    {
        _file = file;
        _save = save;
        _changes = WebFlowChanges.Parse(changesJson);
        var flow = new WebFlowDefinition();
        try { flow = WebFlowDefinition.Parse(File.ReadAllText(file)); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { }
        _keys = WebFlowChanges.Keys(flow.Requests);
        _noise = flow.Noise;
        FindFailed(stepName, workspaceRoot);

        Title = $"Requests of {stepName} — {Path.GetFileName(file)}";
        Width = 1120; Height = 720; MinWidth = 760; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Palette.Brush("#0B1626");

        foreach (var chip in Chips)
        {
            var button = new ToggleButton { Content = chip, Tag = "requests-chip-" + chip, IsChecked = chip == _chip, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 3) };
            button.Click += (_, _) => { _chip = chip; foreach (var other in _chips.Children.OfType<ToggleButton>()) other.IsChecked = Equals(other.Tag, "requests-chip-" + chip); Fill(); };
            _chips.Children.Add(button);
        }
        _filter.TextChanged += (_, _) => Fill();
        _list.SelectionChanged += (_, _) => ShowSelected();

        var left = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
        var top = new StackPanel { Spacing = 8, Children = { _filter, _chips, _count } };
        DockPanel.SetDock(top, Dock.Top); left.Children.Add(top);
        left.Children.Add(_list);
        var right = new Border { Classes = { "card" }, Padding = new Thickness(14), Child = new ScrollViewer { Content = _details } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("420,*"), Margin = new Thickness(16) };
        grid.Children.Add(left);
        Grid.SetColumn(right, 1); grid.Children.Add(right);
        var note = new TextBlock
        {
            Text = save is null
                ? "Read only: these are the requests the browser sent. To change them, use the file in a Requests only step."
                : "Your changes are kept in the step (✎), not in the file, and are put on every new recording (matched by method and path).",
            FontSize = 12, Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 12, 16, 0),
        };
        var outer = new DockPanel();
        DockPanel.SetDock(note, Dock.Top); outer.Children.Add(note);
        outer.Children.Add(grid);
        Content = outer;
        Fill();
        if (_list.ItemCount > 0) _list.SelectedIndex = 0;
    }

    /// <summary>The newest comparison file of each request of the last run, when it is newer than the recording.</summary>
    private void FindFailed(string stepName, string workspaceRoot)
    {
        var folder = Path.Combine(workspaceRoot, "Logs", "WebFlow");
        if (!Directory.Exists(folder)) return;
        var safe = string.Concat(stepName.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        var recorded = File.Exists(_file) ? File.GetLastWriteTime(_file) : DateTime.MinValue;
        foreach (var path in Directory.EnumerateFiles(folder, safe + "-request*.html").OrderBy(File.GetLastWriteTime))
        {
            var m = System.Text.RegularExpressions.Regex.Match(Path.GetFileName(path), "^" + System.Text.RegularExpressions.Regex.Escape(safe) + @"-request(\d+)-");
            if (m.Success && File.GetLastWriteTime(path) >= recorded) _failed[int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)] = path;
        }
    }

    internal int Shown => _list.ItemCount;

    private WebFlowChange? ChangeOf(int index) => WebFlowChanges.Find(_changes, _keys[index].Request.Method, _keys[index].Path, _keys[index].Nth);

    private bool IsNoise(int index) => _noise.Any(n => HybridNoiseFinder.Matches(n.Path, _keys[index].Path));

    private static bool IsBackground(WebFlowRequest r) =>
        r.Headers.ContainsKey("X-Requested-With") || (r.Headers.TryGetValue("Accept", out var accept) && accept.Contains("json", StringComparison.OrdinalIgnoreCase))
        || System.Text.RegularExpressions.Regex.IsMatch(WebFlowChanges.PathOf(r.Url), @"\.(js|css|png|jpe?g|gif|svg|ico|woff2?|ttf|map)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static bool IsLinked(WebFlowRequest r) => r.Extract.Count > 0 || r.Url.Contains("{{", StringComparison.Ordinal) || (r.Body?.Contains("{{", StringComparison.Ordinal) ?? false);

    private bool Matches(int index)
    {
        var r = _keys[index].Request;
        var ok = _chip switch
        {
            "Pages" => !IsBackground(r),
            "Background" => IsBackground(r),
            "Noise" => IsNoise(index),
            "Linked" => IsLinked(r),
            "Failed" => _failed.ContainsKey(index + 1),
            "Changed" => ChangeOf(index) is not null,
            _ => true,
        };
        if (!ok) return false;
        var text = _filter.Text?.Trim() ?? string.Empty;
        if (text.Length == 0) return true;
        bool Has(string? s) => s?.Contains(text, StringComparison.OrdinalIgnoreCase) == true;
        return Has(r.Url) || Has(r.Body) || Has(r.Transaction) || Has(r.Name) || Has(r.ExpectText) || r.Extract.Any(e => Has(e.Name) || Has(e.Pattern) || Has(e.Recorded));
    }

    private void Fill()
    {
        var selected = (_list.SelectedItem as ListBoxItem)?.Tag as int?;
        var items = new List<ListBoxItem>();
        for (var i = 0; i < _keys.Count; i++)
        {
            if (!Matches(i)) continue;
            var r = _keys[i].Request;
            var change = ChangeOf(i);
            var marks = string.Concat(IsLinked(r) ? " 🔗" : "", _failed.ContainsKey(i + 1) ? " ⚠" : "", change is { Off: true } ? " ✂" : change is not null ? " ✎" : "", IsNoise(i) ? " ·noise" : "");
            var line = new StackPanel { Spacing = 1, Children =
            {
                new TextBlock { Text = $"{i + 1,3}  {r.Method,-6} {_keys[i].Path}", FontFamily = Mono, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = change is { Off: true } ? 0.5 : 1, TextDecorations = change is { Off: true } ? TextDecorations.Strikethrough : null },
                new TextBlock { Text = $"     {(r.RecordedStatus > 0 ? r.RecordedStatus.ToString(System.Globalization.CultureInfo.InvariantCulture) : "")}{marks}{(string.IsNullOrEmpty(r.Transaction) ? "" : "   " + r.Transaction)}", FontSize = 11, Foreground = Muted, TextTrimming = TextTrimming.CharacterEllipsis },
            } };
            items.Add(new ListBoxItem { Content = line, Tag = i });
        }
        _list.ItemsSource = items;
        _count.Text = $"{items.Count} of {_keys.Count} requests" + (_changes.Count > 0 ? $" · {_changes.Count} my change(s)" : string.Empty) + (_failed.Count > 0 ? $" · {_failed.Count} failed last run" : string.Empty);
        var again = items.FirstOrDefault(x => Equals(x.Tag, selected));
        if (again is not null) _list.SelectedItem = again;
        else if (items.Count > 0) _list.SelectedIndex = 0;
        else ShowSelected();
    }

    private TextBox Box(string text, string tag, bool multi = false)
    {
        var box = new TextBox { Text = text, Tag = tag, FontFamily = Mono, FontSize = 12, IsReadOnly = _save is null, TextWrapping = multi ? TextWrapping.Wrap : TextWrapping.NoWrap, AcceptsReturn = multi };
        if (multi) { box.MinHeight = 90; box.MaxHeight = 260; }
        return box;
    }

    private static TextBlock Label(string text) => new() { Text = text, FontSize = 12, Foreground = Muted, Margin = new Thickness(0, 4, 0, 0) };

    private void ShowSelected()
    {
        _details.Children.Clear();
        if ((_list.SelectedItem as ListBoxItem)?.Tag is not int index) { _details.Children.Add(Label("No request matches.")); return; }
        var (r, path, nth) = _keys[index];
        var change = ChangeOf(index);
        _details.Children.Add(new TextBlock { Text = $"#{index + 1}  {r.Method} {path}", FontWeight = FontWeight.SemiBold, FontSize = 15, TextWrapping = TextWrapping.Wrap, Tag = "request-title" });
        var facts = new List<string>();
        if (!string.IsNullOrEmpty(r.Transaction)) facts.Add("sent by: " + r.Transaction);
        if (r.RecordedStatus > 0) facts.Add($"recorded answer {r.RecordedStatus}");
        if (nth > 1) facts.Add($"the {nth}. {r.Method} to this path");
        if (IsNoise(index)) facts.Add("looks like noise");
        _details.Children.Add(new TextBlock { Text = string.Join(" · ", facts), FontSize = 12, Foreground = Muted, TextWrapping = TextWrapping.Wrap });
        if (_failed.TryGetValue(index + 1, out var comparison))
        {
            var open = new Button { Content = "⚠ Failed last run: open comparison", Tag = "request-open-comparison" };
            open.Click += (_, _) => { try { SystemDefaultFileOpener.Open(comparison); } catch (Exception) { } };
            _details.Children.Add(open);
        }

        var off = new CheckBox { Content = "Leave out this request (the load users do not send it)", IsChecked = change?.Off == true, Tag = "request-off", IsEnabled = _save is not null };
        var url = Box(change?.Url ?? r.Url, "request-url");
        var body = Box(change?.Body ?? r.Body ?? string.Empty, "request-body", multi: true);
        var expect = Box(change?.ExpectText ?? r.ExpectText ?? string.Empty, "request-expect");
        var status = Box((change?.ExpectStatus ?? r.ExpectStatus) is var st and > 0 ? st.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty, "request-status");
        _details.Children.Add(off);
        _details.Children.Add(Label("Address  ({{name}} is a value taken from an earlier answer or a column; {{= … }} a formula)"));
        _details.Children.Add(url);
        if (r.Parts is { Count: > 0 })
        {
            _details.Children.Add(Label("Upload (multipart): the file of a row comes from its column UploadFile or UploadFile_<field>, else the recorded one is sent"));
            _details.Children.Add(new TextBlock { Tag = "request-parts", TextWrapping = Avalonia.Media.TextWrapping.Wrap, Text = string.Join(Environment.NewLine, r.Parts.Select(part => part.IsFile
                ? $"{part.Name} = file {part.FileName} ({part.Size:N0} bytes, {part.ContentType}){(part.Base64 is null ? ", too big to keep: name a file in UploadFile" : string.Empty)}"
                : $"{part.Name} = {(part.Text is { Length: > 80 } t ? t[..80] + "…" : part.Text)}")) });
        }
        else if (r.Method is not ("GET" or "HEAD") || !string.IsNullOrEmpty(r.Body)) { _details.Children.Add(Label("Body")); _details.Children.Add(body); }
        var takes = new List<(WebFlowExtract Recorded, TextBox From, TextBox Pattern)>();
        if (r.Extract.Count > 0)
        {
            _details.Children.Add(Label("Takes from its answer  (name · from: body or header · pattern, its first group is the value)"));
            foreach (var e in r.Extract)
            {
                var mine = change?.Takes?.FirstOrDefault(t => t.Name.Equals(e.Name, StringComparison.OrdinalIgnoreCase));
                var from = Box(mine?.From ?? e.From, "request-take-from-" + e.Name); from.Width = 80;
                var pattern = Box(mine?.Pattern ?? e.Pattern, "request-take-" + e.Name);
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("150,90,*") };
                row.Children.Add(new TextBlock { Text = e.Name + (e.Recorded is { Length: > 0 } rec ? $"\nwas {(rec.Length > 30 ? rec[..30] + "…" : rec)}" : ""), FontFamily = Mono, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
                Grid.SetColumn(from, 1); row.Children.Add(from);
                Grid.SetColumn(pattern, 2); row.Children.Add(pattern);
                _details.Children.Add(row);
                takes.Add((e, from, pattern));
            }
        }
        _details.Children.Add(Label("Checks: the page title it must show (empty = none) and the status (empty = as recorded)"));
        var checks = new Grid { ColumnDefinitions = new ColumnDefinitions("*,90") };
        checks.Children.Add(expect); status.Margin = new Thickness(8, 0, 0, 0); Grid.SetColumn(status, 1); checks.Children.Add(status);
        _details.Children.Add(checks);
        if (r.Headers.Count > 0)
        {
            _details.Children.Add(Label("Headers (as recorded)"));
            _details.Children.Add(new SelectableTextBlock { Text = string.Join("\n", r.Headers.Select(h => $"{h.Key}: {h.Value}")), FontFamily = Mono, FontSize = 11, Foreground = Muted, TextWrapping = TextWrapping.Wrap });
        }
        if (_save is null) return;

        var saveButton = new Button { Content = "Save my change", Classes = { "primary" }, Tag = "request-save" };
        var undo = new Button { Content = "Undo my change", Tag = "request-undo", IsEnabled = change is not null };
        var said = new TextBlock { FontSize = 12, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center, Tag = "request-said", Text = _said };
        _said = string.Empty;
        saveButton.Click += (_, _) =>
        {
            var made = new WebFlowChange { Method = r.Method, Path = path, Nth = nth, Off = off.IsChecked == true };
            if (url.Text != r.Url) made.Url = url.Text ?? string.Empty;
            if ((body.Text ?? string.Empty) != (r.Body ?? string.Empty)) made.Body = body.Text ?? string.Empty;
            if ((expect.Text ?? string.Empty) != (r.ExpectText ?? string.Empty)) made.ExpectText = expect.Text ?? string.Empty;
            var statusText = status.Text?.Trim() ?? string.Empty;
            if (statusText.Length > 0 && int.TryParse(statusText, out var code) && code != r.ExpectStatus) made.ExpectStatus = code;
            foreach (var (recorded, from, pattern) in takes)
                if (from.Text != recorded.From || pattern.Text != recorded.Pattern)
                    (made.Takes ??= []).Add(new WebFlowExtract { Name = recorded.Name, From = from.Text ?? "body", Pattern = pattern.Text ?? string.Empty });
            _changes.RemoveAll(c => c.Method.Equals(r.Method, StringComparison.OrdinalIgnoreCase) && c.Path.Equals(path, StringComparison.OrdinalIgnoreCase) && c.Nth == nth);
            if (!made.IsEmpty) _changes.Add(made);
            _save(WebFlowChanges.ToJson(_changes));
            _said = made.IsEmpty ? "Same as recorded: no change kept." : "Saved in the step.";
            Fill();   // selects the request again, which shows it
        };
        undo.Click += (_, _) =>
        {
            _changes.RemoveAll(c => c.Method.Equals(r.Method, StringComparison.OrdinalIgnoreCase) && c.Path.Equals(path, StringComparison.OrdinalIgnoreCase) && c.Nth == nth);
            _save(WebFlowChanges.ToJson(_changes));
            Fill();   // selects the request again, which shows it
        };
        _details.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0), Children = { saveButton, undo, said } });
    }
}
