using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;

namespace LoadTestingTool.Execution.WebFlow;

/// <summary>What a formula sees: the values taken so far and the row's columns (by name, as strings), and a few helpers.</summary>
public sealed class FormulaValues
{
    public IReadOnlyDictionary<string, string> All { get; init; } = new Dictionary<string, string>();
    /// <summary>A value by name ("" when there is none).</summary>
    public string V(string name) => All.TryGetValue(name, out var v) ? v : string.Empty;
    public string Md5(string text) => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    public string Sha256(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    public string Base64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
    public string Now(string format) => DateTime.Now.ToString(format, CultureInfo.InvariantCulture);
}

/// <summary>
/// <c>{{= expression }}</c> in a WebFlow (or hybrid load) request: a C# expression worked out for every user, for a value the page's script computed.
/// Values taken from earlier answers and the row's columns can be used by name when the name is a C# word (<c>parentId</c>), else with V("name").
/// Helpers: Md5, Sha256, Base64, Now("yyyyMMdd"). Braces cannot be used inside (they end the placeholder).
/// </summary>
public static class WebFlowFormula
{
    private static readonly ConcurrentDictionary<string, ScriptRunner<object>> Compiled = new();
    private static readonly Regex Word = new(@"(?<![\w.""@])[A-Za-z_][A-Za-z0-9_]*(?![\w""(])", RegexOptions.Compiled);

    public static string Evaluate(string expression, IReadOnlyDictionary<string, string> values)
    {
        // the names the expression uses that are values: they become local variables
        var names = Word.Matches(expression).Select(m => m.Value).Where(values.ContainsKey).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var key = string.Join(",", names) + "\u001F" + expression;
        ScriptRunner<object> run;
        try
        {
            run = Compiled.GetOrAdd(key, _ =>
            {
                var code = string.Concat(names.Select(n => $"var {n} = V(\"{n}\");\n")) + $"return (object)({expression});";
                var options = ScriptOptions.Default.AddReferences(typeof(FormulaValues).Assembly).AddImports("System", "System.Linq", "System.Globalization");
                var script = CSharpScript.Create<object>(code, options, typeof(FormulaValues));
                var errors = script.Compile().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
                if (errors.Count > 0) throw new CompilationErrorException(string.Join("; ", errors.Select(d => d.GetMessage(CultureInfo.InvariantCulture))), errors.ToImmutableArray());
                return script.CreateDelegate();
            });
        }
        catch (CompilationErrorException ex)
        {
            throw new InvalidDataException($"The formula {{{{= {expression} }}}} is not right: {ex.Message}. A value is used by its name ({(values.Count == 0 ? "none yet" : string.Join(", ", values.Keys.Take(8)))}), or V(\"a name\").");
        }
        try
        {
            var result = run(new FormulaValues { All = values }).GetAwaiter().GetResult();
            return Convert.ToString(result, CultureInfo.InvariantCulture) ?? string.Empty;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidDataException($"The formula {{{{= {expression} }}}} failed: {ex.Message}");
        }
    }

    /// <summary>Compiles the expression without running it; null, or what is wrong.</summary>
    public static string? Check(string expression, IEnumerable<string> names)
    {
        try { Evaluate(expression, names.ToDictionary(n => n, _ => "1", StringComparer.Ordinal)); return null; }
        catch (InvalidDataException ex) when (ex.Message.Contains("is not right", StringComparison.Ordinal)) { return ex.Message; }
        catch (InvalidDataException) { return null; }   // it compiles; the sample values may not suit it
    }
}
