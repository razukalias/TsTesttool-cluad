using System.Diagnostics;
using System.Text.Json;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using Microsoft.Data.SqlClient;
using System.Data.Common;
using LoadTestingTool.Domain;

namespace LoadTestingTool.Execution;

public sealed class SqlStepExecutor : IStepExecutor
{
    private readonly FeatureConfig _features;
    public SqlStepExecutor(FeatureConfig features) => _features = features;
    public StepType StepType => StepType.Sql;

    public async Task<StepResult> ExecuteAsync(StepExecutionRequest request)
    {
        var started = Stopwatch.GetTimestamp();
        var result = new StepResult { StepType = StepType, StepName = request.Step.StepName };
        try
        {
            var options = StepConfig.Read<SqlStepOptions>(request.Step);
            SqlConnectionProfile profile;
            string connectionString;
            if (!string.IsNullOrWhiteSpace(options.ConnectionString))
            {
                profile = new SqlConnectionProfile { Provider = options.Provider };
                connectionString = SqlConnectionStrings.Build(options.ConnectionString, options.Password, new SecretProtector(), request.Context.Resolve);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(options.ConnectionProfile)) throw new InvalidDataException("The SQL step needs a ConnectionString (Provider and Password are optional).");
                if (!_features.Connections.TryGetValue(options.ConnectionProfile, out profile!)) throw new InvalidDataException($"SQL connection profile '{options.ConnectionProfile}' was not found.");
                connectionString = request.Context.Resolve(profile.ConnectionString);
            }
            var commandText = string.IsNullOrWhiteSpace(request.TemplateText) ? options.CommandText ?? options.Procedure : request.TemplateText;
            if (!string.IsNullOrWhiteSpace(options.Source)) commandText = await File.ReadAllTextAsync(WorkspaceGuard.Resolve(request.WorkspaceRoot, options.Source), request.CancellationToken);
            if (string.IsNullOrWhiteSpace(commandText)) throw new InvalidDataException("SQL requires CommandText, Procedure, or Source.");
            commandText = request.Context.Resolve(commandText);
            result.RequestText = JsonSerializer.Serialize(new { commandType = options.CommandType, commandText, parameters = options.Parameters });
            await using var connection = SqlProviders.Create(profile, connectionString, request.WorkspaceRoot);
            await connection.OpenAsync(request.CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = commandText;
            var storedProcedure = options.CommandType.Equals("StoredProc", StringComparison.OrdinalIgnoreCase) || options.CommandType.Equals("StoredProcedure", StringComparison.OrdinalIgnoreCase);
            if (storedProcedure && SqlProviders.Normalise(profile.Provider) == SqlProviders.Sqlite) throw new InvalidDataException("SQLite has no stored procedures. Use CommandType Text with the SQL statement.");
            command.CommandType = storedProcedure ? System.Data.CommandType.StoredProcedure : System.Data.CommandType.Text;
            var loggedParameters = new Dictionary<string, object?>();
            foreach (var parameter in options.Parameters)
            {
                var value = Resolve(parameter.Value, request.Context);
                loggedParameters[parameter.Key] = value;
                var sqlParameter = command.CreateParameter();
                sqlParameter.ParameterName = parameter.Key.StartsWith("@", StringComparison.Ordinal) ? parameter.Key : "@" + parameter.Key;
                sqlParameter.Value = value ?? DBNull.Value;
                command.Parameters.Add(sqlParameter);
            }
            result.LogMethod = options.CommandType;
            result.LogBody = commandText;
            result.LogDetails["connection"] = options.ConnectionString.Length > 0 ? SqlConnectionStrings.Mask(options.ConnectionString) : options.ConnectionProfile;
            result.LogDetails["parameters"] = JsonSerializer.Serialize(loggedParameters);
            // Every result set is read (a procedure or a batch can return several); the rows changed by insert/update/delete are counted.
            var sets = new List<List<Dictionary<string, object?>>>();
            int affected;
            await using (var reader = await command.ExecuteReaderAsync(request.CancellationToken))
            {
                do
                {
                    if (reader.FieldCount == 0) continue;
                    var set = new List<Dictionary<string, object?>>();
                    while (await reader.ReadAsync(request.CancellationToken))
                    {
                        var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                        for (var i = 0; i < reader.FieldCount; i++) row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                        set.Add(row);
                    }
                    sets.Add(set);
                } while (await reader.NextResultAsync(request.CancellationToken));
                affected = Math.Max(0, reader.RecordsAffected);
            }
            var rows = sets.Count > 0 ? sets[0] : [];
            // One result set: the rows as before. None (insert/update/delete only): the count of changed rows. Several: all of them.
            result.ResponseText = sets.Count switch
            {
                0 => JsonSerializer.Serialize(new { rowsAffected = affected }),
                1 => JsonSerializer.Serialize(rows),
                _ => JsonSerializer.Serialize(new { resultSets = sets, rowsAffected = affected })
            };
            result.Outputs["rows"] = rows;
            result.Outputs["rowsAffected"] = affected;
            result.Outputs["resultSets"] = sets;
            result.LogDetails["rowsAffected"] = affected.ToString(System.Globalization.CultureInfo.InvariantCulture);
            result.LogDetails["resultSets"] = sets.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            foreach (var mapping in options.Outputs)
            {
                if (rows.Count > 0 && rows[0].TryGetValue(mapping.Value, out var direct)) result.Outputs[mapping.Key] = direct;
                else if (mapping.Value.Equals("rowsAffected", StringComparison.OrdinalIgnoreCase) || mapping.Value.Equals("#rowsAffected", StringComparison.OrdinalIgnoreCase)) result.Outputs[mapping.Key] = affected;
                else if (rows.Count > 0) result.Outputs[mapping.Key] = null;
            }
            result.Succeeded = true;
        }
        catch (Exception ex) { result.ErrorMessage = ex.Message; }
        result.DurationMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return result;
    }

    /// <summary>A parameter value from the step config: text gets its tokens resolved; JSON numbers, booleans and null become plain values the database accepts.</summary>
    private static object? Resolve(object? value, LoadTestingTool.Domain.ExecutionContext context) => value switch
    {
        string text => context.Resolve(text),
        JsonElement element => element.ValueKind switch
        {
            JsonValueKind.String => context.Resolve(element.GetString() ?? string.Empty),
            JsonValueKind.Number => element.TryGetInt64(out var whole) ? whole : element.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => element.GetRawText()
        },
        _ => value
    };
}

public sealed class CSharpScriptStepExecutor : IStepExecutor
{
    private const int ScriptTimeoutSeconds = 30;
    public StepType StepType => StepType.Script;

    public async Task<StepResult> ExecuteAsync(StepExecutionRequest request)
    {
        var started = Stopwatch.GetTimestamp();
        var result = new StepResult { StepType = StepType, StepName = request.Step.StepName };
        try
        {
            var options = StepConfig.Read<ScriptStepOptions>(request.Step);
            var code = string.IsNullOrWhiteSpace(request.TemplateText) ? options.Inline : request.TemplateText;
            if (!string.IsNullOrWhiteSpace(options.Source)) code = await File.ReadAllTextAsync(WorkspaceGuard.Resolve(request.WorkspaceRoot, options.Source), request.CancellationToken);
            if (string.IsNullOrWhiteSpace(code)) throw new InvalidDataException("Script requires Inline or Source.");
            result.RequestText = code;
            result.LogMethod = "C# script";
            result.LogBody = code;
            var scriptCode = ExpandRuntimePlaceholders(code);
            var runtime = new ScriptRuntime(request.Context, null);
            request.Context.TryGet("data", out var previousData);
            request.Context.Set("data1", previousData, VariableScope.Iteration);
            var globals = new ScriptGlobals { Runtime = runtime, _data_ = previousData, _data1_ = previousData };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(request.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(ScriptTimeoutSeconds));
            var scriptOptions = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly)
                .AddImports("System", "System.Linq", "System.Collections.Generic", "LoadTestingTool.Domain");
            var value = await CSharpScript.EvaluateAsync<object?>(scriptCode, scriptOptions, globals, typeof(ScriptGlobals), timeout.Token);
            result.Outputs["result"] = value;
            result.ResponseText = value is null ? string.Empty : JsonSerializer.Serialize(value);
            result.Succeeded = true;
        }
        catch (Exception ex) { result.ErrorMessage = ex.Message; }
        result.DurationMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return result;
    }

    private static readonly System.Text.RegularExpressions.Regex WholeStringPlaceholder = new("\\G\"_(?<n>[\\p{L}\\p{N}._-]+)_\"", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// <c>_name_</c> in the code reads the variable <c>name</c>, but only where it is code: not inside a string, a character or a comment (ids and attributes of a web page, like
    /// <c>"#_ctl00_main_"</c>, are text), except a string that is exactly <c>"_name_"</c> (the "Add variable…" lines), which is the value or, when there is none, that text.
    /// <paramref name="asText"/> gives the value as a string; <paramref name="found"/> is told every name that is read.
    /// </summary>
    internal static string ExpandRuntimePlaceholders(string code, bool asText = false, Action<string>? found = null)
    {
        var output = new System.Text.StringBuilder(code.Length + 32);
        var i = 0;
        var lineComment = false;
        var blockComment = false;
        var stringLiteral = false;
        var charLiteral = false;
        var verbatimString = false;
        while (i < code.Length)
        {
            var c = code[i];
            if (lineComment)
            {
                output.Append(c); i++;
                if (c == '\n') lineComment = false;
                continue;
            }
            if (blockComment)
            {
                output.Append(c); i++;
                if (c == '*' && i < code.Length && code[i] == '/') { output.Append('/'); i++; blockComment = false; }
                continue;
            }
            if (stringLiteral)
            {
                output.Append(c); i++;
                if (verbatimString)
                {
                    if (c == '"' && i < code.Length && code[i] == '"') { output.Append('"'); i++; }
                    else if (c == '"') stringLiteral = false;
                }
                else if (c == '\\' && i < code.Length) { output.Append(code[i]); i++; }
                else if (c == '"') stringLiteral = false;
                continue;
            }
            if (charLiteral)
            {
                output.Append(c); i++;
                if (c == '\\' && i < code.Length) { output.Append(code[i]); i++; }
                else if (c == '\'') charLiteral = false;
                continue;
            }
            if (c == '/' && i + 1 < code.Length && code[i + 1] == '/') { output.Append("//"); i += 2; lineComment = true; continue; }
            if (c == '/' && i + 1 < code.Length && code[i + 1] == '*') { output.Append("/*"); i += 2; blockComment = true; continue; }
            if (c == '"' && (i == 0 || code[i - 1] is not ('@' or '$')) && WholeStringPlaceholder.Match(code, i) is { Success: true } whole)
            {
                var wholeName = whole.Groups["n"].Value;
                found?.Invoke(wholeName);
                output.Append("(Runtime.Get(\"").Append(wholeName).Append("\")?.ToString() ?? \"_").Append(wholeName).Append("_\")"); i += whole.Length; continue;
            }
            if (c == '"') { output.Append(c); i++; stringLiteral = true; verbatimString = i >= 2 && code[i - 2] == '@'; continue; }
            if (c == '\'') { output.Append(c); i++; charLiteral = true; continue; }
            if (c == '_')
            {
                var end = code.IndexOf('_', i + 1);
                if (end > i + 1)
                {
                    var name = code[(i + 1)..end];
                    if (name.All(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-'))
                    {
                        found?.Invoke(name);
                        output.Append("Runtime.Get(\"").Append(name).Append(asText ? "\")?.ToString() ?? string.Empty" : "\")"); i = end + 1; continue;
                    }
                }
            }
            output.Append(c); i++;
        }
        return output.ToString();
    }
}
