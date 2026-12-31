using System.Text.RegularExpressions;

namespace LoadTestingTool.Editing;

public enum WorkbookChangeKind { Cell, NewColumn, NewRow, RemovedColumn, RemovedRow, Step }

public sealed record WorkbookChange(WorkbookChangeKind Kind, string Text);

/// <summary>
/// What is different between the workbook now and the workbook an earlier run used: data rows (matched by testcase and Data ID), columns (by header) and steps (by name).
/// Colours, widths, the order of rows and columns, and columns without a value do not count: they do not change a test.
/// Cells are compared when they are asked for, so a cell that was edited after the comparison was made is right too.
/// </summary>
public sealed partial class WorkbookComparison
{
    private static readonly HashSet<string> Identity = new(["testcaseindex", "testcase", "dataid", "stepname", "notes", "note"], StringComparer.OrdinalIgnoreCase);

    private sealed class Table
    {
        public Dictionary<TableRow, TableRow?> Rows = [];
        public int[] Columns = [];
        public HashSet<int> New = [];
        public IReadOnlyList<string> Headers = [];
    }

    private readonly Table _request, _response;
    private readonly HashSet<TableRow> _newRows = [];
    public List<WorkbookChange> Changes { get; } = [];

    public WorkbookComparison(WorkbookDocument now, WorkbookDocument then)
    {
        var testcases = MatchTestcases(now, then);
        var several = now.GetTestcases().Count > 1;
        var names = now.GetTestcases().GroupBy(t => t.Index).ToDictionary(g => g.Key, g => g.First().Name);
        var oldNames = then.GetTestcases().GroupBy(t => t.Index).ToDictionary(g => g.Key, g => g.First().Name);
        string Place(TableRow row, bool old = false) => (several && (old ? oldNames : names).GetValueOrDefault(WorkbookDocument.EffectiveIndex(row)) is { Length: > 0 } name ? name + " · " : string.Empty) + row.Get("dataid").Trim();

        var cells = new List<WorkbookChange>(); var newColumns = new List<WorkbookChange>(); var removedColumns = new List<WorkbookChange>(); var newRows = new List<WorkbookChange>(); var removedRows = new List<WorkbookChange>();
        _request = Match(now.Request, then.Request, isRequest: true);
        _response = Match(now.Response, then.Response, isRequest: false);
        CompareSteps(now, then, testcases, names, several);
        var steps = Changes.ToList();
        Changes.Clear();
        Changes.AddRange([.. cells, .. newColumns, .. removedColumns, .. newRows, .. removedRows, .. steps]);

        Table Match(SheetTable current, SheetTable old, bool isRequest)
        {
            var table = new Table { Headers = current.Headers };
            var keys = Keys(old, i => testcases.GetValueOrDefault(i, -1 - i));
            var left = new Dictionary<(int, string, int), TableRow>(keys);
            foreach (var (key, row) in Keys(current, i => i))
            {
                left.Remove(key, out var was);
                table.Rows[row] = was;
                if (was is not null || !isRequest) continue;
                _newRows.Add(row);
                newRows.Add(new(WorkbookChangeKind.NewRow, $"New row: {Place(row)}"));
            }
            if (isRequest) removedRows.AddRange(left.Values.Select(r => new WorkbookChange(WorkbookChangeKind.RemovedRow, $"Removed row: {Place(r, old: true)}")));

            var oldHeaders = old.Headers.ToList();
            var free = Enumerable.Range(0, oldHeaders.Count).ToHashSet();
            table.Columns = new int[table.Headers.Count];
            Array.Fill(table.Columns, -1);
            // first the same header, then the same name with another check ({eq}total → {contains}total)
            foreach (var same in new Func<string, string>[] { h => h.Trim(), h => Tags().Replace(h, string.Empty).Trim() })
                for (var i = 0; i < table.Headers.Count; i++)
                {
                    if (table.Columns[i] >= 0 || Identity.Contains(table.Headers[i].Trim()) || same(table.Headers[i]).Length == 0) continue;
                    var at = Enumerable.Range(0, oldHeaders.Count).Where(free.Contains).FirstOrDefault(o => same(oldHeaders[o]).Equals(same(table.Headers[i]), StringComparison.OrdinalIgnoreCase), -1);
                    if (at < 0) continue;
                    free.Remove(at);
                    table.Columns[i] = at;
                    if (!oldHeaders[at].Trim().Equals(table.Headers[i].Trim(), StringComparison.OrdinalIgnoreCase)) newColumns.Add(new(WorkbookChangeKind.NewColumn, $"Column {oldHeaders[at].Trim()} is now {table.Headers[i].Trim()}"));
                }
            for (var i = 0; i < table.Headers.Count; i++)
            {
                if (table.Columns[i] >= 0 || Identity.Contains(table.Headers[i].Trim())) continue;
                if (!current.Rows.Any(r => r.GetAt(i).Trim().Length > 0)) continue;
                table.New.Add(i);
                newColumns.Add(new(WorkbookChangeKind.NewColumn, $"New column: {table.Headers[i].Trim()}"));
            }
            foreach (var i in free.Order().Where(i => !Identity.Contains(oldHeaders[i].Trim()) && old.Rows.Any(r => r.GetAt(i).Trim().Length > 0)))
                removedColumns.Add(new(WorkbookChangeKind.RemovedColumn, $"Removed column: {oldHeaders[i].Trim()}"));

            foreach (var row in table.Rows.Keys)
                for (var i = 0; i < table.Columns.Length; i++)
                    if (Was(table, row, i) is { } was) cells.Add(new(WorkbookChangeKind.Cell, $"{Place(row)} · {table.Headers[i].Trim()}: {Shown(table.Headers[i], was)} → {Shown(table.Headers[i], row.GetAt(i))}"));
            return table;
        }
    }

    public bool Any => Changes.Count > 0;

    /// <summary>"2 cells · 1 new column · 1 removed row".</summary>
    public string Summary
    {
        get
        {
            string? Part(WorkbookChangeKind kind, string one, string many) => Changes.Count(c => c.Kind == kind) is > 0 and var n ? $"{n} {(n == 1 ? one : many)}" : null;
            return string.Join(" · ", new[]
            {
                Part(WorkbookChangeKind.Cell, "cell", "cells"), Part(WorkbookChangeKind.NewColumn, "new or changed column", "new or changed columns"), Part(WorkbookChangeKind.NewRow, "new row", "new rows"),
                Part(WorkbookChangeKind.RemovedColumn, "removed column", "removed columns"), Part(WorkbookChangeKind.RemovedRow, "removed row", "removed rows"), Part(WorkbookChangeKind.Step, "change in the steps", "changes in the steps"),
            }.OfType<string>());
        }
    }

    /// <summary>What the cell held in the run, when it is something else than now; null when it is the same, or when its row or column was not there.</summary>
    public string? Was(bool response, TableRow row, int column) => Was(response ? _response : _request, row, column);

    private string? Was(Table table, TableRow row, int column)
    {
        if (column < 0 || column >= table.Columns.Length || table.Columns[column] < 0 || !table.Rows.TryGetValue(row, out var old)) return null;
        if (old is null && (ReferenceEquals(table, _request) || _request is null)) return null;   // a new row; a response row that was missing counts as empty
        var was = old?.GetAt(table.Columns[column]) ?? string.Empty;
        return old is null && IsNewResponse(row) || was.Trim() == row.GetAt(column).Trim() ? null : was;
    }

    // the expected values of a new row are not changes of their own
    private bool IsNewResponse(TableRow response) => _newRows.Any(r => WorkbookDocument.EffectiveIndex(r) == WorkbookDocument.EffectiveIndex(response) && r.Get("dataid").Trim().Equals(response.Get("dataid").Trim(), StringComparison.OrdinalIgnoreCase));

    public bool IsNewRow(TableRow request) => _newRows.Contains(request);
    public bool IsNewColumn(bool response, int column) => (response ? _response : _request).New.Contains(column);

    /// <summary>A value as it may be shown: shortened, and hidden when the column holds a secret.</summary>
    public static string Shown(string header, string value)
    {
        if (Secret().IsMatch(header)) return value.Trim().Length == 0 ? "(empty)" : "(hidden)";
        var text = value.Trim().ReplaceLineEndings(" ");
        return text.Length == 0 ? "(empty)" : text.Length > 80 ? text[..80] + "…" : text;
    }

    [GeneratedRegex(@"\{[^}]*\}")] private static partial Regex Tags();
    [GeneratedRegex(@"password|passwd|secret|token|apikey|api_key|_nolog", RegexOptions.IgnoreCase)] private static partial Regex Secret();

    private static IEnumerable<KeyValuePair<(int, string, int), TableRow>> Keys(SheetTable table, Func<int, int> testcase)
    {
        var seen = new Dictionary<(int, string), int>();
        foreach (var row in table.Rows.Where(r => !r.IsBlank))
        {
            var key = (testcase(WorkbookDocument.EffectiveIndex(row)), row.Get("dataid").Trim().ToUpperInvariant());
            seen[key] = seen.GetValueOrDefault(key) + 1;   // the same Data ID twice: the first is the first, the second the second
            yield return new((key.Item1, key.Item2, seen[key]), row);
        }
    }

    /// <summary>Which testcase of now an old testcase is: the one with its name (testcases may have been moved), else the one with its number.</summary>
    private static Dictionary<int, int> MatchTestcases(WorkbookDocument now, WorkbookDocument then)
    {
        var current = now.GetTestcases().ToList(); var old = then.GetTestcases().ToList();
        var result = new Dictionary<int, int>();
        foreach (var t in old)
            if (current.Where(c => c.Name.Equals(t.Name, StringComparison.OrdinalIgnoreCase)).ToList() is [var one] && old.Count(o => o.Name.Equals(t.Name, StringComparison.OrdinalIgnoreCase)) == 1) result[t.Index] = one.Index;
        foreach (var t in old) if (!result.ContainsKey(t.Index) && current.Any(c => c.Index == t.Index) && !result.ContainsValue(t.Index)) result[t.Index] = t.Index;
        return result;
    }

    private void CompareSteps(WorkbookDocument now, WorkbookDocument then, Dictionary<int, int> testcases, Dictionary<int, string> names, bool several)
    {
        Dictionary<(int, string), TableRow> Steps(WorkbookDocument doc, Func<int, int> testcase)
        {
            var steps = new Dictionary<(int, string), TableRow>();
            foreach (var row in doc.Config.Rows.Where(r => !r.IsBlank && r.Get("stepname").Trim().Length > 0)) steps.TryAdd((testcase(WorkbookDocument.EffectiveIndex(row)), row.Get("stepname").Trim().ToUpperInvariant()), row);
            return steps;
        }
        var current = Steps(now, i => i); var old = Steps(then, i => testcases.GetValueOrDefault(i, -1 - i));
        void Add(int testcase, string text) => Changes.Add(new(WorkbookChangeKind.Step, (several && names.GetValueOrDefault(testcase) is { Length: > 0 } name ? name + " · " : string.Empty) + text));
        foreach (var (key, row) in current)
        {
            var step = row.Get("stepname").Trim();
            if (!old.TryGetValue(key, out var was)) { Add(key.Item1, $"New step: {step}"); continue; }
            foreach (var header in now.Config.Headers.Concat(then.Config.Headers).Select(h => h.Trim()).Where(h => h.Length > 0 && !Identity.Contains(h)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var (before, after) = (was.Get(header).Trim(), row.Get(header).Trim());
                if (before == after) continue;
                // these cells hold many settings, and passwords
                Add(key.Item1, header.Equals("stepconfig", StringComparison.OrdinalIgnoreCase) || header.Contains("header", StringComparison.OrdinalIgnoreCase) ? $"Step {step}: its settings ({header}) changed" : $"Step {step} · {header}: {Shown(header, before)} → {Shown(header, after)}");
            }
        }
        foreach (var (key, row) in old) if (!current.ContainsKey(key)) Add(key.Item1, $"Removed step: {row.Get("stepname").Trim()}");
        foreach (var testcase in current.Keys.Select(k => k.Item1).Distinct())
        {
            var order = current.Keys.Where(k => k.Item1 == testcase && old.ContainsKey(k)).Select(k => k.Item2);
            if (!order.SequenceEqual(old.Keys.Where(k => k.Item1 == testcase && current.ContainsKey(k)).Select(k => k.Item2))) Add(testcase, "The steps are in another order");
        }
    }
}
