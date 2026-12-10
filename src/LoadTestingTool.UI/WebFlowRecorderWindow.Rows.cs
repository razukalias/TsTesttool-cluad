using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LoadTestingTool.Execution.WebFlow;

namespace LoadTestingTool.UI;

public sealed partial class WebFlowRecorderWindow
{
    private bool Shown(WebFlowEntry e)
    {
        if (!e.Keep && e.Hidden.Length > 0 && _showHidden.IsChecked != true) return false;
        var terms = (_filter.Text ?? string.Empty).Split('&', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0) return true;
        var text = string.Join(' ', e.Request.Method, e.Request.Url, e.Status, e.Hidden, string.Join(' ', e.Request.Extract.Select(x => x.Name)), e.Request.Body ?? string.Empty);
        return terms.All(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The numbers (0-based) of the requests the filters show.</summary>
    public IReadOnlyList<int> ShownEntries() => Enumerable.Range(0, _entries.Count).Where(i => Shown(_entries[i])).ToList();

    public void SetKeep(int index, bool keep) { if (index >= 0 && index < _entries.Count) { _entries[index].Keep = keep; Render(); } }

    private string Badges(int index)
    {
        var e = _entries[index];
        var gives = e.Request.Extract.Select(x => "gives " + x.Name);
        var uses = e.Request.Url.Contains("{{") || (e.Request.Body?.Contains("{{") ?? false) || e.Request.Headers.Values.Any(v => v.Contains("{{"))
            ? System.Text.RegularExpressions.Regex.Matches(e.Request.Url + " " + e.Request.Body + " " + string.Join(' ', e.Request.Headers.Values), @"\{\{\s*([^{}]+?)\s*\}\}").Select(m => "uses " + m.Groups[1].Value).Distinct()
            : [];
        var odd = WebFlowHar.Unexplained(_entries).Where(x => x.Index == index).Select(x => x.Param.Name).Distinct().ToList();
        return string.Join("  ", gives.Concat(uses).Concat(odd.Count > 0 ? ["⚠ made up? " + string.Join(", ", odd)] : []));
    }

    /// <summary>How many values of the kept requests look computed by the page and are not explained by an earlier answer.</summary>
    public int UnexplainedCount => WebFlowHar.Unexplained(_entries).Count;

    private void Render()
    {
        _list.Children.Clear();
        var shown = 0;
        if (_entries.Count == 0) _list.Children.Add(new TextBlock { Text = "No requests yet. Record, or import a HAR file.", Foreground = Brushes.Gray, Margin = new Thickness(0, 8) });
        var group = 0;
        for (var i = 0; i < _entries.Count; i++)
        {
            if (!Shown(_entries[i])) continue;
            shown++;
            if (_entries[i].Action > 0 && _entries[i].Action != group)   // the requests of one action stand under its name
            {
                group = _entries[i].Action;
                _list.Children.Add(ActionHeader(group));
            }
            _list.Children.Add(Row(i));
        }
        _savePages.IsVisible = _actions.Any(a => a.Html.Length > 0);
        _info.Text = _entries.Count == 0 ? string.Empty : $"{_entries.Count(e => e.Keep)} of {_entries.Count} kept" + (shown != _entries.Count ? $", {shown} shown" : string.Empty) + (UnexplainedCount > 0 ? $"  ·  ⚠ {UnexplainedCount} value{(UnexplainedCount == 1 ? "" : "s")} look made up by the page" : string.Empty);
        _use.IsEnabled = _entries.Any(e => e.Keep);
        _try.IsEnabled = _use.IsEnabled;
        BuildDetail();
    }

    /// <summary>The line above the requests of an action: its number and name, how many requests it caused, and a button that saves the page as it looked afterwards.</summary>
    private Control ActionHeader(int number)
    {
        var action = _actions.FirstOrDefault(a => a.Number == number);
        var count = _entries.Count(e => e.Action == number);
        var kept = _entries.Count(e => e.Action == number && e.Keep);
        var line = new DockPanel { Margin = new Thickness(0, 10, 0, 2), Background = new SolidColorBrush(Color.FromArgb(40, 120, 120, 120)), Tag = "web-action" };
        if (action is { Html.Length: > 0 })
        {
            var save = new Button { Content = "Save page after this action…", Tag = "web-action-save", Margin = new Thickness(4, 2) };
            save.Click += async (_, _) => await SavePageAsync(action);
            DockPanel.SetDock(save, Dock.Right); line.Children.Add(save);
        }
        line.Children.Add(new TextBlock { Text = $"Action {number}: {action?.Name ?? "?"}   ·   {count} request{(count == 1 ? "" : "s")}" + (kept != count ? $", {kept} kept" : string.Empty), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 4) });
        return line;
    }

    private async Task SavePageAsync(WebFlowAction action)
    {
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions { Title = "Save the page after this action", SuggestedFileName = action.FileName, DefaultExtension = "html" });
            if (file is null) return;
            await using var stream = await file.OpenWriteAsync();
            stream.SetLength(0);
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(action.PageHtml());
            _status.Text = $"Saved the page after action {action.Number}: {file.Name}";
        }
        catch (Exception ex) { _status.Text = "Cannot save the page: " + ex.Message; }
    }

    private async Task SaveAllPagesAsync()
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions { Title = "Folder for the pages (one file per action)", AllowMultiple = false });
            if (folders.Count == 0 || Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(folders[0]) is not { } path) return;
            var saved = SavePages(path);
            _status.Text = $"Saved {saved} page{(saved == 1 ? "" : "s")} in {path}";
        }
        catch (Exception ex) { _status.Text = "Cannot save the pages: " + ex.Message; }
    }

    /// <summary>Writes the page after each action (action-01-open-login.html …) into the folder; returns how many.</summary>
    public int SavePages(string folder)
    {
        Directory.CreateDirectory(folder);
        var saved = 0;
        foreach (var action in _actions.Where(a => a.Html.Length > 0)) { File.WriteAllText(Path.Combine(folder, action.FileName), action.PageHtml()); saved++; }
        return saved;
    }

    /// <summary>For tests and imports: sets the actions the requests belong to.</summary>
    public void SetActions(IEnumerable<WebFlowAction> actions) { _actions = actions.ToList(); Render(); }

    private Control Row(int i)
    {
        var e = _entries[i];
        var index = i;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("34,34,60,*,50,70,260"), MinHeight = 28, Background = i == _current ? new SolidColorBrush(Color.FromArgb(50, 60, 120, 255)) : Brushes.Transparent };
        var keep = new CheckBox { IsChecked = e.Keep, Tag = "web-keep", VerticalAlignment = VerticalAlignment.Center };
        keep.IsCheckedChanged += (_, _) => { if (e.Keep != (keep.IsChecked == true)) { e.Keep = keep.IsChecked == true; _use.IsEnabled = _entries.Any(x => x.Keep); _info.Text = $"{_entries.Count(x => x.Keep)} of {_entries.Count} kept"; } };
        grid.Children.Add(keep);
        void Cell(string text, int column, string? tag = null, IBrush? brush = null, bool mono = false)
        {
            var block = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 0), Tag = tag };
            if (brush is not null) block.Foreground = brush;   // (a null Foreground would draw no text at all)
            if (mono) block.FontFamily = new FontFamily("Cascadia Mono,Consolas,monospace");
            Grid.SetColumn(block, column); grid.Children.Add(block);
        }
        Cell((i + 1).ToString(), 1);
        Cell(e.Request.Method, 2, mono: true);
        Cell(WebFlowHar.PathOf(e.Request.Url) + (e.Hidden.Length > 0 ? $"   ({e.Hidden})" : string.Empty), 3, "web-path", e.Keep ? null : Brushes.Gray, mono: true);
        Cell(e.Status == 0 ? string.Empty : e.Status.ToString(), 4, brush: e.Status >= 400 ? Brushes.IndianRed : null);
        Cell(e.Ms > 0 ? $"{e.Ms} ms" : string.Empty, 5);
        Cell(Badges(i), 6, "web-badges", Brushes.SteelBlue);
        grid.PointerPressed += (_, args) => { if (args.Source is CheckBox) return; _current = _current == index ? -1 : index; Render(); };
        return grid;
    }

    // ---- the selected request -----------------------------------------------------------------------------------------------------------------------------------

    public void SelectEntry(int index) { _current = index >= 0 && index < _entries.Count ? index : -1; Render(); }

    private IReadOnlyList<string> Columns() => _workbook?.RequestColumns?.Invoke() ?? [];

    private void BuildDetail()
    {
        _detail.Children.Clear();
        _detail.IsVisible = _current >= 0 && _current < _entries.Count;
        if (!_detail.IsVisible) return;
        var e = _entries[_current];
        var request = e.Request;
        var index = _current;
        _detail.Children.Add(new TextBlock { Text = $"Request {index + 1}: {request.Method} {WebFlowHar.PathOf(request.Url)}", FontWeight = FontWeight.SemiBold });
        TextBox Box(string label, string text, string tag, Action<string> set, bool multi = false)
        {
            _detail.Children.Add(new TextBlock { Text = label, Foreground = Brushes.Gray, FontSize = 11 });
            var box = new TextBox { Text = text, Tag = tag, AcceptsReturn = multi, TextWrapping = multi ? TextWrapping.Wrap : TextWrapping.NoWrap, MinHeight = multi ? 60 : 28, MaxHeight = multi ? 160 : 40 };
            box.TextChanged += (_, _) => set(box.Text ?? string.Empty);
            _detail.Children.Add(box);
            return box;
        }
        Box("Address", request.Url, "web-detail-url", t => request.Url = t);
        Box("Headers (one per line, Name: value — a value can be {{name}})", string.Join(Environment.NewLine, request.Headers.Select(h => $"{h.Key}: {h.Value}")), "web-detail-headers", text =>
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var colon = line.IndexOf(':');
                if (colon > 0) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            }
            request.Headers = headers;
        }, multi: true);
        if (request.Body is not null) Box("Body", request.Body, "web-detail-body", t => request.Body = t, multi: true);

        // values this request carries: from a request column, or taken from an answer
        var parameters = WebFlowParams.List(request).Where(p => p.Value.Length > 0).ToList();
        if (parameters.Count > 0)
        {
            _detail.Children.Add(new TextBlock { Text = "Values in this request (take one from a request column instead of the recorded text)", Foreground = Brushes.Gray, FontSize = 11, Margin = new Thickness(0, 6, 0, 0) });
            foreach (var p in parameters) _detail.Children.Add(ParamRow(index, request, p));
        }

        // values this answer gives to later requests
        _detail.Children.Add(new TextBlock { Text = "Values taken out of this answer (later requests use them as {{name}})", Foreground = Brushes.Gray, FontSize = 11, Margin = new Thickness(0, 6, 0, 0) });
        foreach (var take in request.Extract.ToList()) _detail.Children.Add(ExtractRow(e, take));
        var add = new Button { Content = "＋ Take a value out of this answer", Tag = "web-extract-add", HorizontalAlignment = HorizontalAlignment.Left };
        add.Click += (_, _) => { request.Extract.Add(new WebFlowExtract { Name = WebFlowHar.Clean("value " + (request.Extract.Count + 1)), From = "body", Pattern = "name=\"token\" value=\"([^\"]+)\"" }); BuildDetail(); };
        _detail.Children.Add(add);
    }

    private Control ParamRow(int index, WebFlowRequest request, WebFlowParam p)
    {
        var bound = System.Text.RegularExpressions.Regex.Match(p.Value, @"^\{\{\s*([^{}]+?)\s*\}\}$");
        var name = bound.Success ? bound.Groups[1].Value : string.Empty;
        var fromAnswer = name.Length > 0 && _entries.Take(index).Any(x => x.Request.Extract.Any(t => t.Name == name));
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*,210,Auto"), MinHeight = 28 };
        row.Children.Add(new TextBlock { Text = $"{p.Location} {p.Name}", VerticalAlignment = VerticalAlignment.Center, FontSize = 12 });
        var value = new TextBlock { Text = p.Value.Length > 70 ? p.Value[..70] + "…" : p.Value, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontFamily = new FontFamily("Cascadia Mono,Consolas,monospace"), FontSize = 12, Margin = new Thickness(4, 0) };
        Grid.SetColumn(value, 1); row.Children.Add(value);
        if (fromAnswer) { var note = new TextBlock { Text = "taken from an answer", Foreground = Brushes.SteelBlue, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 }; Grid.SetColumn(note, 2); row.Children.Add(note); return row; }
        var column = new TextBox { Text = name, Watermark = "request column", MinHeight = 26, Tag = "web-column", Margin = new Thickness(2, 0) };
        column.LostFocus += (_, _) =>
        {
            var wanted = (column.Text ?? string.Empty).Trim();
            if (wanted == name) return;
            if (wanted.Length == 0) Unbind(request, p, name); else BindParam(index, p, wanted);
            BuildDetail();
        };
        Grid.SetColumn(column, 2); row.Children.Add(column);
        var choose = new Button { Content = "▾", Tag = "web-column-menu", MinHeight = 26, Padding = new Thickness(6, 0) };
        choose.Click += (_, _) =>
        {
            var menu = new ContextMenu();
            MenuItem Entry(string header, Action act, string? tag = null) { var item = new MenuItem { Header = header, Tag = tag }; item.Click += (_, _) => { act(); BuildDetail(); }; return item; }
            var suggested = SuggestColumn(p);
            if (_workbook?.EnsureRequestColumn is not null) menu.Items.Add(Entry($"New column “{suggested}”", () => BindParam(index, p, suggested), "web-column-new"));
            var existing = Columns();
            if (existing.Count > 0) menu.Items.Add(new Separator());
            foreach (var c in existing) { var chosen = c; menu.Items.Add(Entry(c, () => BindParam(index, p, chosen), "web-column-existing")); }
            if (name.Length > 0) { menu.Items.Add(new Separator()); menu.Items.Add(Entry("Use the recorded text (no column)", () => Unbind(request, p, name), "web-column-none")); }
            if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "No request columns here: type a name in the box", IsEnabled = false });
            menu.Open(choose);
        };
        Grid.SetColumn(choose, 3); row.Children.Add(choose);
        return row;
    }

    private string SuggestColumn(WebFlowParam p)
    {
        var baseName = p.Name.Length > 0 && p.Name != "id" ? WebFlowHar.Clean(p.Name).Replace('_', ' ') : "value";
        var taken = new HashSet<string>(Columns(), StringComparer.OrdinalIgnoreCase);
        var name = baseName;
        for (var n = 2; taken.Contains(name); n++) name = $"{baseName} {n}";
        return name;
    }

    /// <summary>Lets the request column <paramref name="column"/> supply this value (the column is added when it is not there, with the recorded text in the first data row).</summary>
    public void BindParam(int index, WebFlowParam p, string column)
    {
        column = column.Trim();
        if (column.Length == 0 || index < 0 || index >= _entries.Count) return;
        var request = _entries[index].Request;
        if (!Columns().Contains(column, StringComparer.OrdinalIgnoreCase)) _workbook?.EnsureRequestColumn?.Invoke(column, p.Value);
        if (!_original.TryGetValue(request, out var map)) _original[request] = map = [];
        map["{{" + column + "}}"] = p.Value;
        WebFlowParams.Replace(request, p, "{{" + column + "}}");
        Render();
    }

    private void Unbind(WebFlowRequest request, WebFlowParam p, string column)
    {
        if (!_original.TryGetValue(request, out var map) || !map.TryGetValue("{{" + column + "}}", out var original)) return;
        var text = p.Location switch { "query" or "form" => Uri.EscapeDataString(original), "json" => System.Text.Json.JsonSerializer.Serialize(original)[1..^1], _ => original };
        WebFlowParams.Replace(request, p with { Value = "{{" + column + "}}" }, text);
        map.Remove("{{" + column + "}}");
        Render();
    }

    private Control ExtractRow(WebFlowEntry e, WebFlowExtract take)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("150,100,*,200,Auto"), MinHeight = 28 };
        var name = new TextBox { Text = take.Name, MinHeight = 26, Tag = "web-extract-name", Margin = new Thickness(2, 0) };
        var from = new ComboBox { ItemsSource = new[] { "body", "json", "header", "url" }, SelectedItem = take.From, MinHeight = 26, Tag = "web-extract-from", Margin = new Thickness(2, 0) };
        var pattern = new TextBox { Text = take.Pattern, MinHeight = 26, Tag = "web-extract-pattern", Margin = new Thickness(2, 0), FontFamily = new FontFamily("Cascadia Mono,Consolas,monospace"), FontSize = 12 };
        var test = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Tag = "web-extract-test", Margin = new Thickness(4, 0) };
        void Check()
        {
            if (e.ResponseBody.Length == 0 && e.ResponseHeaders.Count == 0) { test.Text = "(answer not in the file)"; test.Foreground = Brushes.Gray; return; }
            string? value = null;
            try { value = WebFlowStepExecutor.Take(take, e.ResponseBody, e.ResponseHeaders, e.Request.Url); } catch (ArgumentException) { }
            test.Text = value is null ? "not found" : "= " + (value.Length > 40 ? value[..40] + "…" : value);
            test.Foreground = value is null ? Brushes.IndianRed : Brushes.SeaGreen;
        }
        name.TextChanged += (_, _) => take.Name = WebFlowHar.Clean(name.Text ?? string.Empty);
        pattern.TextChanged += (_, _) => { take.Pattern = pattern.Text ?? string.Empty; Check(); };
        from.SelectionChanged += (_, _) => { take.From = from.SelectedItem as string ?? "body"; Check(); };
        Check();
        var remove = new Button { Content = "✕", Tag = "web-extract-delete", MinHeight = 26 };
        remove.Click += (_, _) => { e.Request.Extract.Remove(take); BuildDetail(); };
        Grid.SetColumn(from, 1); Grid.SetColumn(pattern, 2); Grid.SetColumn(test, 3); Grid.SetColumn(remove, 4);
        row.Children.Add(name); row.Children.Add(from); row.Children.Add(pattern); row.Children.Add(test); row.Children.Add(remove);
        return row;
    }

    /// <summary>Opens the step-through window for the ticked requests.</summary>
    public async Task StepThroughAsync()
    {
        if (!_entries.Any(e => e.Keep)) { _status.Text = "Tick at least one request first."; return; }
        var stepper = new LoadTestingTool.Execution.WebFlow.WebFlowStepper(FlowJson(), (_workbook?.Variables?.Invoke() ?? []).ToDictionary(p => p.Key, p => (object?)p.Value), _workbook?.Settings?.Invoke() ?? "{}");
        await new WebFlowStepThroughWindow(stepper).ShowDialog(this);
    }

    // ---- one trial run ---------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>Sends the ticked requests once as one user and shows the answer of each; returns the result.</summary>
    public async Task<LoadTestingTool.Domain.StepResult> TryOnceAsync()
    {
        _tryResult.IsVisible = true; _tryResult.MinHeight = 90; _tryResult.Text = "Running …";
        var context = new LoadTestingTool.Domain.ExecutionContext();
        foreach (var pair in _workbook?.Variables?.Invoke() ?? []) context.Set(pair.Key, pair.Value);
        var result = await new WebFlowStepExecutor().ExecuteAsync(new LoadTestingTool.Domain.StepExecutionRequest
        {
            Step = new LoadTestingTool.Domain.RequestStep { StepName = "Try", StepType = LoadTestingTool.Domain.StepType.WebFlow, StepConfig = _workbook?.Settings?.Invoke() ?? "{}" },
            Context = context, WorkspaceRoot = Path.GetTempPath(), CancellationToken = CancellationToken.None, TemplateText = FlowJson(),
        });
        var lines = new List<string> { result.Succeeded ? $"Passed in {result.DurationMs} ms." : "Failed: " + result.ErrorMessage };
        var kept = _entries.Where(e => e.Keep).ToList();
        var differs = 0;
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(result.ResponseText)?["requests"] is System.Text.Json.Nodes.JsonArray rows)
                for (var i = 0; i < rows.Count; i++)
                {
                    var r = rows[i];
                    var note = string.Empty;
                    if (i < kept.Count && kept[i].Status > 0 && r?["error"] is null)
                    {
                        var status = (int?)r?["status"] ?? 0; var bytes = (long?)r?["bytes"] ?? 0; var recorded = kept[i].ResponseBody.Length;
                        if (status != kept[i].Status) note = $"   differs: the browser got {kept[i].Status}";
                        else if (recorded > 200 && (bytes < recorded / 2 || bytes > recorded * 2)) note = $"   differs: {bytes} bytes, the browser got {recorded}";
                        if (note.Length > 0) differs++;
                    }
                    lines.Add($"{(r?["error"] is not null || (int?)r?["status"] >= 400 ? "✗" : "✓")} {(string?)r?["name"]}   {(int?)r?["status"]}  {(long?)r?["ms"]} ms{(r?["error"] is { } er ? "   " + er : string.Empty)}{note}");
                }
        }
        catch (System.Text.Json.JsonException) { }
        if (differs > 0) lines.Insert(1, $"{differs} request{(differs == 1 ? "" : "s")} answered differently from the recording: the replay is missing something the browser had (a value made by the page, a header, a cookie).");
        _tryResult.Text = string.Join(Environment.NewLine, lines);
        _status.Text = lines[0];
        return result;
    }
}
