namespace LoadTestingTool.Execution.Agents;

/// <summary>
/// The part of a run this runner does when the run is shared out over agents (<c>--share-part 2/6 --share-by items</c>).
/// The rows of every testcase are numbered the same way everywhere (sorted by data id), so the parts never overlap and together are the whole run.
/// </summary>
public sealed record RowShare(int Part, int Parts, string By)
{
    /// <summary>Set once by the runner from the command line; null runs everything.</summary>
    public static RowShare? Current { get; set; }

    /// <summary>"2/6" (0-based part of the number of parts) and items / rows / iterations.</summary>
    public static RowShare? Parse(string? part, string? by)
    {
        if (string.IsNullOrWhiteSpace(part)) return null;
        var bits = part.Split('/');
        if (bits.Length != 2 || !int.TryParse(bits[0], out var k) || !int.TryParse(bits[1], out var n) || n < 1 || k < 0 || k >= n) throw new ArgumentException($"--share-part must look like 0/4 (part/number of parts), not '{part}'.");
        var mode = (by ?? "items").Trim().ToLowerInvariant();
        if (mode is not ("items" or "rows" or "iterations")) throw new ArgumentException($"--share-by must be items, rows or iterations, not '{by}'.");
        return new RowShare(k, n, mode);
    }

    /// <summary>
    /// Keeps the units of this part. A unit is a row in one iteration, in the order rows then iterations. In sequential mode "items" works like "rows",
    /// so the iterations of a row stay together and keep their order and wait.
    /// </summary>
    public List<(T Data, int Iteration)> Filter<T>(IReadOnlyList<T> rows, int iterations, bool sequential)
    {
        var mode = By == "items" && sequential ? "rows" : By;
        var units = new List<(T, int)>();
        var index = 0;
        for (var r = 0; r < rows.Count; r++)
            for (var i = 1; i <= Math.Max(1, iterations); i++, index++)
            {
                var keep = mode switch { "rows" => r % Parts == Part, "iterations" => (i - 1) % Parts == Part, _ => index % Parts == Part };
                if (keep) units.Add((rows[r], i));
            }
        return units;
    }
}
