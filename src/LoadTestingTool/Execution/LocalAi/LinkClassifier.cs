using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace LoadTestingTool.Execution.LocalAi;

/// <summary>One place in a user's answer where a linked value may be, with what the classifier judges it by.</summary>
public sealed class LinkCandidate
{
    public string Value { get; set; } = string.Empty;
    /// <summary>The features, each 0..1: see <see cref="LinkClassifier.Features"/>.</summary>
    public double[] F { get; set; } = [];
    [JsonIgnore] public double Score { get; set; }
}

/// <summary>A choice the classifier learns from: the candidates of one value and which one was right.</summary>
public sealed class LinkExample
{
    public string Name { get; set; } = string.Empty;
    public List<LinkCandidate> Candidates { get; set; } = [];
    public string Right { get; set; } = string.Empty;
}

/// <summary>
/// A small classifier (logistic regression, a weight per feature) that judges which of several candidates is the value a user must send on: the one
/// most like the browser's value and its place. It starts with sensible weights and learns from the examples of the instance's own runs (Train on my runs).
/// The model is a few hundred bytes of JSON in the instance's LocalAI folder.
/// </summary>
public sealed class LinkClassifier
{
    public static readonly string[] Features =
    [
        "the pattern found it",
        "the pattern's first match",
        "same kind as the browser's value (number / text)",
        "about as long as the browser's value",
        "the same text just before and after it",
        "at about the same place in the page",
        "the same field name before it",
        "shows up as often as the browser's value (in the same places)",
        "the same page further around it",
    ];

    internal static readonly double[] DefaultWeights = [0.8, 0.6, 1.6, 0.8, 2.6, 1.4, 1.8, 2.2, 1.6];

    public double Bias { get; set; } = -5.0;
    public double[] Weights { get; set; } = (double[])DefaultWeights.Clone();
    public int TrainedOn { get; set; }

    public double Probability(double[] f)
    {
        var z = Bias;
        for (var i = 0; i < Math.Min(f.Length, Weights.Length); i++) z += Weights[i] * f[i];
        return 1 / (1 + Math.Exp(-z));
    }

    /// <summary>Learns from the examples (gradient steps from the current weights; a few thousand examples take milliseconds).</summary>
    public LinkClassifier Train(IReadOnlyList<LinkExample> examples, int rounds = 300, double rate = 0.1)
    {
        var model = new LinkClassifier { Bias = Bias, Weights = (double[])Weights.Clone() };
        // examples kept before a feature was added have no value for it: 0 (it then teaches nothing about that feature)
        var rows = examples.SelectMany(e => e.Candidates.Select(c => (F: c.F.Length >= Features.Length ? c.F[..Features.Length] : [.. c.F, .. new double[Features.Length - c.F.Length]], Label: c.Value == e.Right ? 1.0 : 0.0))).ToList();
        if (rows.Count == 0) return model;
        for (var round = 0; round < rounds; round++)
        {
            var gradient = new double[Features.Length]; var gradientBias = 0.0;
            foreach (var (f, label) in rows)
            {
                var error = model.Probability(f) - label;
                gradientBias += error;
                for (var i = 0; i < f.Length; i++) gradient[i] += error * f[i];
            }
            model.Bias -= rate * gradientBias / rows.Count;
            for (var i = 0; i < gradient.Length; i++) model.Weights[i] -= rate * (gradient[i] / rows.Count + 0.001 * model.Weights[i]);
        }
        model.TrainedOn = examples.Count;
        return model;
    }

    // ---- per instance: the model and the examples, in <instance>/LocalAI

    private static readonly ConcurrentDictionary<string, LinkClassifier> Loaded = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Writing = new();

    public static string Folder(string workspaceRoot) => Path.Combine(workspaceRoot, "LocalAI");
    public static string ModelPath(string workspaceRoot) => Path.Combine(Folder(workspaceRoot), "link-model.json");
    public static string ExamplesPath(string workspaceRoot) => Path.Combine(Folder(workspaceRoot), "link-examples.jsonl");

    public static LinkClassifier For(string workspaceRoot) => Loaded.GetOrAdd(Path.GetFullPath(workspaceRoot), root =>
    {
        try
        {
            var model = File.Exists(ModelPath(root)) ? JsonSerializer.Deserialize<LinkClassifier>(File.ReadAllText(ModelPath(root))) ?? new LinkClassifier() : new LinkClassifier();
            // a model trained before a feature was added gets the default weight for it (train again to learn it)
            if (model.Weights.Length < DefaultWeights.Length) model.Weights = [.. model.Weights, .. DefaultWeights.Skip(model.Weights.Length)];
            return model;
        }
        catch (Exception ex) when (ex is IOException or JsonException) { return new LinkClassifier(); }
    });

    public static void Keep(string workspaceRoot, IEnumerable<LinkExample> examples)
    {
        var lines = examples.Select(e => JsonSerializer.Serialize(e)).ToList();
        if (lines.Count == 0) return;
        lock (Writing)
        {
            try { Directory.CreateDirectory(Folder(workspaceRoot)); File.AppendAllLines(ExamplesPath(workspaceRoot), lines); }
            catch (IOException) { }
        }
    }

    public static List<LinkExample> Examples(string workspaceRoot)
    {
        if (!File.Exists(ExamplesPath(workspaceRoot))) return [];
        var list = new List<LinkExample>();
        foreach (var line in File.ReadLines(ExamplesPath(workspaceRoot)))
            try { if (JsonSerializer.Deserialize<LinkExample>(line) is { } e) list.Add(e); } catch (JsonException) { }
        return list;
    }

    /// <summary>Train on my runs: learns from the instance's examples and saves the model. Returns (examples, how many of them it now picks right).</summary>
    public static (int Examples, int Right) TrainInstance(string workspaceRoot)
    {
        var examples = Examples(workspaceRoot);
        var model = new LinkClassifier().Train(examples);
        Directory.CreateDirectory(Folder(workspaceRoot));
        File.WriteAllText(ModelPath(workspaceRoot), JsonSerializer.Serialize(model, new JsonSerializerOptions { WriteIndented = true }));
        Loaded[Path.GetFullPath(workspaceRoot)] = model;
        var right = examples.Count(e => e.Candidates.Count > 0 && e.Candidates.MaxBy(c => model.Probability(c.F))!.Value == e.Right);
        return (examples.Count, right);
    }

    /// <summary>The field name just before a place (…&amp;CASEREF=, var g_caseref =, "id":), lower case, or empty.</summary>
    internal static string FieldBefore(string text, int at)
    {
        var m = Regex.Match(text[Math.Max(0, at - 60)..at], @"([A-Za-z_][\w.\-]{0,40})\s*[""']?\s*[=:]\s*[""']?\s*$");
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : string.Empty;
    }
}
