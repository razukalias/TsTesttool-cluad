using System.Text.RegularExpressions;
using System.Globalization;
using LoadTestingTool.Domain;
using LoadTestingTool.Excel;

namespace LoadTestingTool.Editing;

/// <summary>
/// Finds, all at once, the problems <see cref="WorkbookReader"/> would report one at a time
/// (it stops at the first), and flags settings it silently ignores or defaults.
/// </summary>
public static class WorkbookValidator
{
    private static readonly string[] BooleanColumns = ["enabled", "async", "stoponfailure", "ignoreempty", "assert", "assertenabled", "assertonlyresponse", "assertonlyinresponse"];
    private static readonly string[] NumberColumns = ["wait", "timeout", "responsetimeout", "manualtimeoutminutes", "expectedstatus"];
    private static readonly HashSet<string> ReservedResponseColumns = new(["testcaseindex", "testcase", "dataid", "extractvariable"], StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<WorkbookProblem> Validate(WorkbookDocument document)
    {
        var problems = new List<WorkbookProblem>();
        var stepsByTestcase = ValidateConfig(document.Config, problems);
        var requestKeys = ValidateDataSheet(document.Request, problems, duplicateSeverity: ProblemSeverity.Error);
        var responseKeys = ValidateDataSheet(document.Response, problems, duplicateSeverity: ProblemSeverity.Warning);
        ValidateResponseColumns(document.Response, stepsByTestcase, problems);
        ValidateFileTokens(document, problems);
        ValidateCircularReferences(document, problems);
        ValidateReferencedSteps(document, problems);
        foreach (var table in new[] { document.Config, document.Request, document.Response }) ValidateCellLength(table, problems);
        ValidateCrossSheet(document, stepsByTestcase, requestKeys, responseKeys, problems);
        return problems;
    }

    private static Dictionary<int, HashSet<string>> ValidateConfig(SheetTable table, List<WorkbookProblem> problems)
    {
        var steps = new Dictionary<int, HashSet<string>>();
        RequireColumns(table, ["testcaseindex", "testcase", "stepname"], problems);
        var seen = new HashSet<(int, string)>();
        foreach (var row in table.Rows)
        {
            if (row.IsBlank) continue;
            var index = EffectiveIndex(table, row, problems);
            var testcase = Text(row, "testcase");
            var stepName = Text(row, "stepname");
            if (testcase.Length == 0 || stepName.Length == 0)
                Add(problems, ProblemSeverity.Error, table, row, "The row is missing a testcase or stepname.");

            var type = StepType.Http;
            try { type = StepTypeParser.Parse(Text(row, "steptype")); }
            catch (InvalidDataException ex) { Add(problems, ProblemSeverity.Error, table, row, ex.Message); }
            try { ExecutionStageParser.Parse(Text(row, "stage")); }
            catch (InvalidDataException ex) { Add(problems, ProblemSeverity.Error, table, row, ex.Message); }

            if (type is StepType.Http or StepType.Wcf or StepType.GraphQL or StepType.CaseQL && Text(row, "targeturl").Length == 0)
                Add(problems, ProblemSeverity.Error, table, row, $"{type.WireName()} steps need a targetUrl.");
            if (type.IsHttpLike() && Text(row, "templetsource").Length == 0)
                Add(problems, ProblemSeverity.Error, table, row, $"{type.WireName()} steps need a template (templetsource).");
            if (type is StepType.Browser or StepType.Desktop or StepType.WebFlow && Text(row, "templetsource").Length == 0 && Text(row, "stepconfig").Length == 0)
                Add(problems, ProblemSeverity.Error, table, row, $"{type.WireName()} steps need a script: write it as the template (or Inline in the step settings)." + (type == StepType.Browser ? " Record… in the step settings records one." : string.Empty));
            else if (!type.IsHttpLike() && type is not StepType.ActionManual and not StepType.Browser and not StepType.Desktop && !type.IsControl() && Text(row, "stepconfig").Length == 0
                && !(type == StepType.WebSocket && Text(row, "targeturl").Length > 0)   // an address alone is enough: open it and wait
                && !(type == StepType.Program && Text(row, "templetsource").Length > 0)
                && !(type is StepType.Script or StepType.WebFlow && Text(row, "templetsource").Length > 0))   // the code of a script is its template
                Add(problems, ProblemSeverity.Error, table, row, $"{type.WireName()} steps need a StepConfig.");
            if (type == StepType.Mail)
            {
                var mailConfig = LoadTestingTool.Execution.ControlConfig.Parse(Text(row, "stepconfig"));
                if (mailConfig.TryGetValue("provider", out var mailKind) && mailKind.Trim().Equals("graph", StringComparison.OrdinalIgnoreCase))
                {
                    if (!mailConfig.TryGetValue("tenant", out var tenant) || tenant.Trim().Length == 0 || !mailConfig.TryGetValue("clientid", out var clientId) || clientId.Trim().Length == 0)
                        Add(problems, ProblemSeverity.Error, table, row, "A Mail step of kind Graph needs 'tenant' and 'clientId' in its Step config (and the client secret saved with Set password…).");
                }
                else if (!mailConfig.TryGetValue("server", out var mailServer) || mailServer.Trim().Length == 0)
                    Add(problems, ProblemSeverity.Error, table, row, "A Mail step needs 'server' in its Step config: the web address of Mailpit or MailHog (http://mail.test:8025) or an IMAP host.");
                else if (!mailServer.TrimStart().StartsWith("http", StringComparison.OrdinalIgnoreCase) && LoadTestingTool.Execution.SmtpSink.Parse(mailServer) is null && !mailConfig.ContainsKey("user") && !mailServer.Contains('_') && !mailServer.Contains('<'))
                    Add(problems, ProblemSeverity.Warning, table, row, "A Mail step with an IMAP host needs a 'user' (and a password) in its Step config.");
            }
            if (type == StepType.Queue)
            {
                var o = LoadTestingTool.Execution.ControlConfig.Parse(Text(row, "stepconfig"));
                string Of(string key) => o.GetValueOrDefault(key, string.Empty).Trim();
                var kind = LoadTestingTool.Execution.QueueStepExecutor.KindOf(Of("kind")); var action = LoadTestingTool.Execution.QueueStepExecutor.ActionOf(Of("action"));
                if (kind is null && !Of("kind").Contains('_')) Add(problems, ProblemSeverity.Error, table, row, $"A Queue step has the unknown kind '{Of("kind")}'. Use {string.Join(", ", LoadTestingTool.Execution.QueueStepExecutor.Kinds)}.");
                if (action is null && !Of("action").Contains('_')) Add(problems, ProblemSeverity.Error, table, row, $"A Queue step has the unknown action '{Of("action")}'. Use {string.Join(", ", LoadTestingTool.Execution.QueueStepExecutor.Actions)}.");
                if (kind is not null && kind is not ("MSMQ" or "Example") && Of("server").Length == 0) Add(problems, ProblemSeverity.Error, table, row, "A Queue step needs 'Server' in its Step config: the address of the message server.");
                if (kind is not null && action is not null && LoadTestingTool.Execution.QueueStepExecutor.Problem(kind, action, Of("queue"), Of("exchange")) is { } wrong) Add(problems, ProblemSeverity.Error, table, row, $"Queue step: {wrong}");
            }
            if (type == StepType.FileServer)
            {
                var files = LoadTestingTool.Execution.ControlConfig.Parse(Text(row, "stepconfig"));
                var kind = files.GetValueOrDefault("kind", string.Empty); var action = files.GetValueOrDefault("action", string.Empty);
                if (LoadTestingTool.Execution.FileServerStepExecutor.KindOf(kind) is null && !kind.Contains('_')) Add(problems, ProblemSeverity.Error, table, row, $"A FileServer step has the unknown kind '{kind}'. Use {string.Join(", ", LoadTestingTool.Execution.FileServerStepExecutor.Kinds)}.");
                if (LoadTestingTool.Execution.FileServerStepExecutor.ActionOf(action) is null && !action.Contains('_')) Add(problems, ProblemSeverity.Error, table, row, $"A FileServer step has the unknown action '{action}'. Use {string.Join(", ", LoadTestingTool.Execution.FileServerStepExecutor.Actions)}.");
                if (files.GetValueOrDefault("server", string.Empty).Trim().Length == 0) Add(problems, ProblemSeverity.Error, table, row, "A FileServer step needs 'Server' in its Step config: the name of the server, or the folder for kind Folder.");
            }
            if (type == StepType.Program)
            {
                var program = LoadTestingTool.Execution.ControlConfig.Parse(Text(row, "stepconfig"));
                var written = program.GetValueOrDefault("kind", string.Empty);
                var kind = LoadTestingTool.Execution.ProgramStepExecutor.KindOf(written);
                if (kind is null && !written.Contains('_')) Add(problems, ProblemSeverity.Error, table, row, $"A Program step has the unknown kind '{written}'. Use {string.Join(", ", LoadTestingTool.Execution.ProgramStepExecutor.Kinds)}.");
                else if (kind == "Program" && program.GetValueOrDefault("file", string.Empty).Trim().Length == 0) Add(problems, ProblemSeverity.Error, table, row, "A Program step needs 'File' in its Step config: the program to run. For a script (the Template) set Kind to PowerShell or Command.");
                else if (kind is "PowerShell" or "Command" && Text(row, "templetsource").Length == 0 && program.GetValueOrDefault("script", string.Empty).Trim().Length == 0)
                    Add(problems, ProblemSeverity.Error, table, row, $"A Program step of kind {kind} needs a script: write it as the template.");
            }
            if (type == StepType.WebSocket)
            {
                var live = LoadTestingTool.Execution.ControlConfig.Parse(Text(row, "stepconfig"));
                var action = LoadTestingTool.Execution.WebSocketStepExecutor.ActionOf(live.GetValueOrDefault("action", string.Empty));
                if (action is null) Add(problems, ProblemSeverity.Error, table, row, $"A WebSocket step has the unknown action '{live["action"]}'. Use {string.Join(", ", LoadTestingTool.Execution.WebSocketStepExecutor.Actions)}.");
                else if (action == "open" && Text(row, "targeturl").Length == 0) Add(problems, ProblemSeverity.Error, table, row, "A WebSocket step that opens a connection needs a targetUrl (wss://… or https://…).");
                if (action == "send" && LoadTestingTool.Execution.WebSocketStepExecutor.IsSignalR(live.GetValueOrDefault("kind", string.Empty)) && live.GetValueOrDefault("method", string.Empty).Trim().Length == 0)
                    Add(problems, ProblemSeverity.Error, table, row, "A SignalR step that sends needs 'method' in its Step config: the hub method to call.");
            }
            if (type == StepType.Call)
            {
                var wanted = LoadTestingTool.Execution.ControlConfig.Parse(Text(row, "stepconfig")).GetValueOrDefault("testcase", string.Empty).Trim();
                if (wanted.Length == 0) Add(problems, ProblemSeverity.Error, table, row, "A Call step needs 'testcase' in its Step config: the name of the testcase to run here, for example testcase=Login.");
                else if (wanted.Equals(testcase, StringComparison.OrdinalIgnoreCase)) Add(problems, ProblemSeverity.Error, table, row, "A testcase cannot call itself.");
                else if (!table.Rows.Any(r => !r.IsBlank && Text(r, "testcase").Equals(wanted, StringComparison.OrdinalIgnoreCase)))
                    Add(problems, ProblemSeverity.Error, table, row, $"The Call step names the testcase '{wanted}', which is not in this workbook.");
            }
            if (type == StepType.Wcf && Text(row, "verb") is { Length: > 0 } verb && !verb.Equals("POST", StringComparison.OrdinalIgnoreCase))
                Add(problems, ProblemSeverity.Warning, table, row, $"wcf steps always send POST (SOAP); the verb '{verb}' is ignored.");
            CheckControlStep(problems, table, row, type);

            foreach (var name in BooleanColumns)
            {
                var value = Text(row, name);
                if (value.Length > 0 && !bool.TryParse(value, out _))
                    Add(problems, ProblemSeverity.Warning, table, row, $"{name} '{value}' is not True or False; the runner will use its default instead.");
            }
            foreach (var name in NumberColumns)
            {
                var check = StepFieldRules.Check(name, Text(row, name));
                if (check.State == FieldState.Warning) Add(problems, ProblemSeverity.Warning, table, row, check.Message);
            }

            if (stepName.Length == 0) continue;
            if (!seen.Add((index, stepName.ToLowerInvariant())))
                Add(problems, ProblemSeverity.Error, table, row, $"Duplicate config testcaseindex + stepname: {index} + {stepName}.");
            if (!steps.TryGetValue(index, out var names)) steps[index] = names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            names.Add(stepName);
        }
        CheckParents(problems, table);
        return steps;
    }

    /// <summary>What each control step needs: a condition for If and While, a range for For, a list for ForEach.</summary>
    private static void CheckControlStep(List<WorkbookProblem> problems, SheetTable table, TableRow row, StepType type)
    {
        foreach (var (outName, outSource) in LoadTestingTool.Execution.StepOutputs.Parse(Text(row, "stepconfig")))
            if (LoadTestingTool.Execution.StepOutputs.Check(outName, outSource) is { } outProblem)
                Add(problems, ProblemSeverity.Warning, table, row, outProblem);
        if (!type.IsControl()) return;
        var config = LoadTestingTool.Execution.ControlConfig.Parse(Text(row, "stepconfig"));
        if (type is StepType.If or StepType.While or StepType.Poll && Text(row, "condition").Length == 0)
            Add(problems, ProblemSeverity.Error, table, row, $"{type.WireName()} steps need a condition, for example _status_ eq 200.");
        else if (type is StepType.If or StepType.While or StepType.Poll)
        {
            var condition = Text(row, "condition");
            if ((LoadTestingTool.Execution.ConditionScript.IsScript(condition) ? LoadTestingTool.Execution.ConditionScript.Check(condition) : LoadTestingTool.Execution.ConditionEvaluator.Check(condition)) is { } problem)
                Add(problems, ProblemSeverity.Warning, table, row, problem);
        }
        if (type == StepType.For && !config.ContainsKey("to") && !config.ContainsKey("count"))
            Add(problems, ProblemSeverity.Error, table, row, "A For step needs 'to' or 'count' in its Step config, for example from=1;to=5.");
        if (type == StepType.ForEach && !config.ContainsKey("items") && !config.ContainsKey("file"))
            Add(problems, ProblemSeverity.Error, table, row, "A ForEach step needs 'items' in its Step config: a <From_response_Step.list_r> reference, a JSON array or a comma list (or 'file': a CSV, Excel or JSON file).");
        if (type is StepType.While or StepType.Poll && !config.ContainsKey("max"))
            Add(problems, ProblemSeverity.Warning, table, row, (type == StepType.Poll ? "A Poll step without 'max' gives up after 30 tries and then fails; set max (and delayms) to say how long to wait." : "A While step without 'max' stops after 100 rounds and then fails; set max (and delayms) for a polling loop."));
        var onFailure = config.GetValueOrDefault("onfailure", "");
        if (onFailure.Length > 0 && onFailure.ToLowerInvariant() is not ("stop" or "break" or "continue"))
            Add(problems, ProblemSeverity.Error, table, row, $"onfailure '{onFailure}' must be stop, break or continue.");
    }

    /// <summary>A step's parent must be an If, While, For or ForEach step of the same testcase; the chain may not loop or go deeper than the runner allows.</summary>
    private static void CheckParents(List<WorkbookProblem> problems, SheetTable table)
    {
        var rows = table.Rows.Where(r => !r.IsBlank).Select(r => (Row: r, Index: EffectiveIndex(table, r, []), Name: Text(r, "stepname"), Parent: Text(r, "parent"))).ToList();
        StepType TypeOf(TableRow r) { try { return StepTypeParser.Parse(Text(r, "steptype")); } catch (InvalidDataException) { return StepType.Http; } }
        foreach (var item in rows.Where(r => r.Parent.Length > 0))
        {
            var inElse = item.Parent.EndsWith(":else", StringComparison.OrdinalIgnoreCase);
            var parentName = inElse ? item.Parent[..^5].Trim() : item.Parent;
            var parent = rows.FirstOrDefault(r => r.Index == item.Index && r.Name.Equals(parentName, StringComparison.OrdinalIgnoreCase));
            if (parent.Row is null) { Add(problems, ProblemSeverity.Error, table, item.Row, $"Parent '{parentName}' is not a step of this testcase."); continue; }
            var parentType = TypeOf(parent.Row);
            if (!parentType.IsControl()) { Add(problems, ProblemSeverity.Error, table, item.Row, $"Parent '{parentName}' is a {parentType.WireName()} step; it must be If, While, For or ForEach."); continue; }
            if (inElse && parentType != StepType.If) { Add(problems, ProblemSeverity.Error, table, item.Row, $"':else' only belongs to an If step; '{parentName}' is {parentType.WireName()}."); continue; }
            var depth = 0;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { item.Name };
            var current = parent;
            while (current.Parent.Length > 0)
            {
                var next = current.Parent.EndsWith(":else", StringComparison.OrdinalIgnoreCase) ? current.Parent[..^5].Trim() : current.Parent;
                var above = rows.FirstOrDefault(r => r.Index == item.Index && r.Name.Equals(next, StringComparison.OrdinalIgnoreCase));
                if (above.Row is null) break;
                if (!seen.Add(above.Name)) { Add(problems, ProblemSeverity.Error, table, item.Row, $"Step '{item.Name}' is inside itself (the parent chain loops back to '{above.Name}')."); break; }
                if (++depth >= LoadTestingTool.Excel.WorkbookReader.MaxControlDepth) { Add(problems, ProblemSeverity.Error, table, item.Row, $"Step '{item.Name}' is nested more than {LoadTestingTool.Excel.WorkbookReader.MaxControlDepth} levels deep."); break; }
                current = above;
            }
        }
    }

    private static HashSet<(int, string)> ValidateDataSheet(SheetTable table, List<WorkbookProblem> problems, ProblemSeverity duplicateSeverity)
    {
        var keys = new HashSet<(int, string)>();
        RequireColumns(table, ["testcaseindex", "testcase", "dataid"], problems);
        foreach (var row in table.Rows)
        {
            if (row.IsBlank) continue;
            var index = EffectiveIndex(table, row, problems);
            var dataId = Text(row, "dataid");
            if (dataId.Length == 0)
            {
                Add(problems, ProblemSeverity.Error, table, row, "The row has an empty dataid.");
                continue;
            }
            if (!keys.Add((index, dataId.ToLowerInvariant())))
                Add(problems, duplicateSeverity, table, row, $"Duplicate row for testcaseindex + dataid: {index} + {dataId}. In the data editor, right-click a row ▸ Fix duplicate Data IDs numbers the later ones.");
        }
        return keys;
    }

    private static void ValidateResponseColumns(SheetTable table, Dictionary<int, HashSet<string>> stepsByTestcase, List<WorkbookProblem> problems)
    {
        var assertionColumns = new List<(int Column, string Header, string Step, string Path, string Verb)>();
        for (var column = 0; column < table.ColumnCount; column++)
        {
            var header = table.Headers[column];
            if (ReservedResponseColumns.Contains(header)) continue;
            if (AssertionHeaderError(header) is { } error)
            {
                problems.Add(new WorkbookProblem(ProblemSeverity.Error, table.SheetName, null, error));
                continue;
            }
            var (step, path, verb) = SplitAssertionHeader(header);
            assertionColumns.Add((column, header, step, path, verb));
        }

        foreach (var row in table.Rows)
        {
            if (row.IsBlank) continue;
            var index = WorkbookDocument.RowIndex(row) ?? row.SourceRow ?? -1;
            foreach (var column in assertionColumns)
            {
                if (row.GetAt(column.Column).Trim().Length == 0) continue;
                if (stepsByTestcase.TryGetValue(index, out var steps) && !steps.Contains(column.Step))
                    Add(problems, ProblemSeverity.Warning, table, row, $"Assertion column '{column.Header}' refers to step '{column.Step}', which is not in testcase {index}, so it is never checked.");
            }

            var extract = Text(row, "extractvariable");
            foreach (var mapping in extract.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = mapping.Split(':', 2);
                if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[0]) || string.IsNullOrWhiteSpace(parts[1]))
                {
                    Add(problems, ProblemSeverity.Error, table, row, $"Invalid extractvariable mapping '{mapping}'. Expected stepname.responsepath:alias.");
                    continue;
                }
                var target = parts[0].Trim();
                var separator = target.IndexOf('.');
                if (separator <= 0 || separator == target.Length - 1)
                {
                    Add(problems, ProblemSeverity.Error, table, row, $"Response column '{target}' must use stepname.responsepath format.");
                    continue;
                }
                var step = target[..separator].Trim();
                var path = target[(separator + 1)..].Trim();
                var matches = assertionColumns.Any(c => c.Step.Equals(step, StringComparison.OrdinalIgnoreCase) && c.Path.Equals(path, StringComparison.OrdinalIgnoreCase)
                    && (row.GetAt(c.Column).Trim().Length > 0 || WorkbookReader.AllowsBlankExpectedValue(c.Verb)));
                if (!matches)
                    Add(problems, ProblemSeverity.Error, table, row, $"extractvariable mapping '{mapping}' does not match an assertion column.");
            }
        }
    }

    private static void ValidateCrossSheet(WorkbookDocument document, Dictionary<int, HashSet<string>> stepsByTestcase, HashSet<(int, string)> requestKeys, HashSet<(int, string)> responseKeys, List<WorkbookProblem> problems)
    {
        foreach (var index in stepsByTestcase.Keys.OrderBy(x => x))
            if (!requestKeys.Any(k => k.Item1 == index))
                problems.Add(new WorkbookProblem(ProblemSeverity.Error, document.Request.SheetName, null, $"No request rows found for testcaseindex {index}. Add at least one request row with a unique dataid."));

        foreach (var row in document.Request.Rows)
        {
            if (row.IsBlank || Text(row, "dataid").Length == 0) continue;
            var index = WorkbookDocument.RowIndex(row) ?? row.SourceRow ?? -1;
            var dataId = Text(row, "dataid");
            if (!responseKeys.Contains((index, dataId.ToLowerInvariant())))
                Add(problems, ProblemSeverity.Error, document.Request, row, $"No response row found for testcaseindex {index} and dataid '{dataId}'.");
            if (!stepsByTestcase.ContainsKey(index))
                Add(problems, ProblemSeverity.Warning, document.Request, row, $"Testcase {index} has no steps in the config sheet, so this row never runs.");
        }

        foreach (var row in document.Response.Rows)
        {
            if (row.IsBlank || Text(row, "dataid").Length == 0) continue;
            var index = WorkbookDocument.RowIndex(row) ?? row.SourceRow ?? -1;
            if (!requestKeys.Contains((index, Text(row, "dataid").ToLowerInvariant())))
                Add(problems, ProblemSeverity.Warning, document.Response, row, $"There is no request row for testcaseindex {index} and dataid '{Text(row, "dataid")}', so these expected values are never used.");
        }
    }

    private static string? AssertionHeaderError(string header)
    {
        header = header.Trim();
        if (header.StartsWith('{'))
        {
            var closing = header.IndexOf('}');
            if (closing <= 1 || !WorkbookReader.IsVerb(header[1..closing]))
                return $"Response header '{header}' has an invalid assertion verb. Use {{verb}}step.path.";
            header = header[(closing + 1)..].Trim();
        }
        var separator = header.IndexOf('.');
        return separator <= 0 || separator == header.Length - 1
            ? $"Response column '{header}' must use stepname.responsepath format."
            : null;
    }

    private static (string Step, string Path, string Verb) SplitAssertionHeader(string header)
    {
        header = header.Trim();
        var verb = "eq";
        if (header.StartsWith('{'))
        {
            var closing = header.IndexOf('}');
            verb = header[1..closing].Trim().ToLowerInvariant();
            header = header[(closing + 1)..].Trim();
        }
        var separator = header.IndexOf('.');
        return (header[..separator].Trim(), header[(separator + 1)..].Trim(), verb);
    }

    private static void RequireColumns(SheetTable table, string[] required, List<WorkbookProblem> problems)
    {
        foreach (var name in required)
            if (table.FindColumn(name) < 0)
                problems.Add(new WorkbookProblem(ProblemSeverity.Error, table.SheetName, null, $"Worksheet '{table.SheetName}' is missing required column '{name}'."));
    }

    /// <summary>The testcase index the runner will use: the cell value, or the sheet row number when it is not a number.</summary>
    private static int EffectiveIndex(SheetTable table, TableRow row, List<WorkbookProblem> problems)
    {
        var text = Text(row, "testcaseindex");
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index)) return index;
        var fallback = row.SourceRow ?? -1;
        if (table.FindColumn("testcaseindex") >= 0)
            Add(problems, ProblemSeverity.Warning, table, row, $"testcaseindex '{text}' is not a whole number; the runner will use the sheet row number ({fallback}) instead.");
        return fallback;
    }

    private static string Text(TableRow row, string header) => row.Get(header).Trim();

    /// <summary>Excel cannot hold more than 32,767 characters in a cell, so such a value cannot be saved; keep it in a file and use &lt;from_filepath&gt;.</summary>
    private static void ValidateCellLength(SheetTable table, List<WorkbookProblem> problems)
    {
        foreach (var row in table.Rows)
        {
            if (row.IsBlank) continue;
            for (var column = 0; column < table.ColumnCount; column++)
            {
                var text = row.GetAt(column);
                if (text.Length > 32767)
                    Add(problems, ProblemSeverity.Error, table, row, $"{table.Headers[column]}: the value is {text.Length:N0} characters; a cell holds at most 32,767. Save it as a text file in the suite's {LoadTestingTool.Execution.FileTokens.FilesFolder} folder and put <from_filepath>file name in the cell instead.");
            }
        }
    }

    /// <summary>A request cell that is <c>&lt;from_filepath&gt;name</c> (or the base64 form) must point at a file that exists.</summary>
    private static void ValidateFileTokens(WorkbookDocument document, List<WorkbookProblem> problems)
    {
        var instanceFolder = Path.GetDirectoryName(Path.GetFullPath(document.FilePath)) ?? string.Empty;
        var table = document.Request;
        foreach (var row in table.Rows)
        {
            if (row.IsBlank) continue;
            for (var column = 0; column < table.ColumnCount; column++)
            {
                if (!LoadTestingTool.Execution.FileTokens.TryParse(row.GetAt(column), out _, out var path, out _)) continue;
                if (LoadTestingTool.Execution.GeneratedTokens.HasMarkers(path) || path.Contains('<') || path.Contains('{')) continue;   // a path built at run time cannot be checked now
                if (LoadTestingTool.Execution.FileTokens.Find(instanceFolder, path) is null)
                    Add(problems, ProblemSeverity.Error, table, row, $"{table.Headers[column]}: the file '{path}' was not found. Put it in the suite's {LoadTestingTool.Execution.FileTokens.FilesFolder} folder or give its full path.");
            }
        }
    }

    private static readonly Regex ResponseReference = new(@"<From_response_(?<step>[^.<>]+)\.(?<path>[^<>]*?)_(?:[A-Za-z]+|\d+)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// A cell of a step (its request columns, condition, step config) that reads <c>&lt;From_response_Other.path_r&gt;</c> needs <c>Other</c> to be a step of the same testcase that runs
    /// before it; <c>.output</c> exists on File, Script, If and loop steps, <c>.index</c> on loops. Warnings only: a loop may legitimately read a later step's value from its last round.
    /// </summary>
    private static void ValidateReferencedSteps(WorkbookDocument document, List<WorkbookProblem> problems)
    {
        var byTestcase = new Dictionary<int, List<(string Name, StepType Type)>>();
        var parents = new Dictionary<(int, string), string>();   // (testcase, step) -> the control step it sits in
        foreach (var row in document.Config.Rows.Where(r => !r.IsBlank))
        {
            if (!int.TryParse(Text(row, "testcaseindex"), out var index)) continue;
            StepType type; try { type = StepTypeParser.Parse(Text(row, "steptype")); } catch (InvalidDataException) { continue; }
            if (!byTestcase.TryGetValue(index, out var list)) byTestcase[index] = list = [];
            list.Add((Text(row, "stepname"), type));
            var parentCell = Text(row, "parent");
            parents[(index, Text(row, "stepname").ToLowerInvariant())] = (parentCell.EndsWith(":else", StringComparison.OrdinalIgnoreCase) ? parentCell[..^5] : parentCell).Trim();
        }
        bool SharedLoop(int testcase, string first, string second)
        {
            var loops = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var guard = 0;
            for (var at = first.ToLowerInvariant(); guard++ < 50 && parents.TryGetValue((testcase, at), out var parent) && parent.Length > 0; at = parent.ToLowerInvariant())
                if (byTestcase[testcase].FirstOrDefault(s => s.Name.Equals(parent, StringComparison.OrdinalIgnoreCase)).Type is StepType.For or StepType.ForEach or StepType.While or StepType.Poll) loops.Add(parent);
            for (var at = second.ToLowerInvariant(); guard++ < 100 && parents.TryGetValue((testcase, at), out var parent) && parent.Length > 0; at = parent.ToLowerInvariant())
                if (loops.Contains(parent)) return true;
            return false;
        }
        // a While or Poll reads the answer of a step inside it: that is what it waits for (a Poll checks after its first round, a While starts when there is no answer yet)
        bool InsideLoop(int testcase, string loop, string step)
        {
            if (byTestcase[testcase].FirstOrDefault(s => s.Name.Equals(loop, StringComparison.OrdinalIgnoreCase)).Type is not (StepType.While or StepType.Poll or StepType.For or StepType.ForEach)) return false;
            var guard = 0;
            for (var at = step.ToLowerInvariant(); guard++ < 50 && parents.TryGetValue((testcase, at), out var parent) && parent.Length > 0; at = parent.ToLowerInvariant())
                if (parent.Equals(loop, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
        void Check(SheetTable table, TableRow row, string where, string text, int testcase, string ownStep)
        {
            if (!text.Contains("<From_response_", StringComparison.OrdinalIgnoreCase) || !byTestcase.TryGetValue(testcase, out var steps)) return;
            var ownAt = steps.FindIndex(s => s.Name.Equals(ownStep, StringComparison.OrdinalIgnoreCase));
            foreach (Match match in ResponseReference.Matches(text))
            {
                var name = match.Groups["step"].Value; var path = match.Groups["path"].Value;
                var at = steps.FindIndex(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (at < 0) { Add(problems, ProblemSeverity.Warning, table, row, $"{where}: <From_response_{name}…> refers to a step '{name}' that this testcase does not have."); continue; }
                // inside a loop a step may read a step further down in the same loop: from the second round it holds the previous round's value
                var sameLoop = ownAt >= 0 && at >= ownAt && (SharedLoop(testcase, ownStep, name) || (where == "condition" || where == "stepconfig") && InsideLoop(testcase, ownStep, name));
                if (ownAt >= 0 && at >= ownAt && !sameLoop) Add(problems, ProblemSeverity.Warning, table, row, $"{where}: reads the response of {name}, which does not run before {ownStep}, so the value will be empty.");
                var type = steps[at].Type;
                if (path.Equals("output", StringComparison.OrdinalIgnoreCase) && type is not (StepType.File or StepType.Script) && !type.IsControl())
                    Add(problems, ProblemSeverity.Warning, table, row, $"{where}: {name}.output exists only on File, Script, If and loop steps ({name} is {type.WireName()}).");
                if (path.Equals("index", StringComparison.OrdinalIgnoreCase) && type is not (StepType.For or StepType.ForEach or StepType.While or StepType.Poll))
                    Add(problems, ProblemSeverity.Warning, table, row, $"{where}: {name}.index exists only on loop steps ({name} is {type.WireName()}).");
            }
        }
        foreach (var row in document.Request.Rows.Where(r => !r.IsBlank))
        {
            if (!int.TryParse(Text(row, "testcaseindex"), out var testcase)) continue;
            for (var i = 0; i < document.Request.ColumnCount; i++)
            {
                var header = document.Request.Headers[i]; var dot = header.IndexOf('.');
                if (dot <= 0) continue;
                Check(document.Request, row, header, row.GetAt(i), testcase, header[..dot]);
            }
        }
        foreach (var row in document.Config.Rows.Where(r => !r.IsBlank))
        {
            if (!int.TryParse(Text(row, "testcaseindex"), out var testcase)) continue;
            foreach (var column in new[] { "condition", "stepconfig" }) Check(document.Config, row, column, Text(row, column), testcase, Text(row, "stepname"));
        }
    }

    private static readonly System.Text.RegularExpressions.Regex FromLong = new(@"<From_([^_>]+)_([^_>]+)_(\d+|r)>", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private static readonly System.Text.RegularExpressions.Regex FromShort = new(@"<From_([^_>]+)_(\d+)>", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Cells of the data sheets that refer to each other in a circle (A uses B and B uses A): the run cannot read such a workbook.</summary>
    private static void ValidateCircularReferences(WorkbookDocument document, List<WorkbookProblem> problems)
    {
        var tables = new[] { document.Request, document.Response };
        SheetTable? TableNamed(string name) => tables.FirstOrDefault(t => t.SheetName.Equals(name, StringComparison.OrdinalIgnoreCase));
        TableRow? Corresponding(SheetTable from, TableRow row, SheetTable to)
        {
            var index = Text(row, "testcaseindex"); var id = Text(row, "dataid");
            return to.Rows.FirstOrDefault(r => !r.IsBlank && Text(r, "testcaseindex").Equals(index, StringComparison.OrdinalIgnoreCase) && Text(r, "dataid").Equals(id, StringComparison.OrdinalIgnoreCase));
        }
        TableRow? ByNumber(SheetTable table, int number) => table.Rows.FirstOrDefault(r => r.SourceRow == number);

        IEnumerable<(SheetTable Table, TableRow Row, string Header)> Targets(SheetTable table, TableRow row, string text)
        {
            foreach (System.Text.RegularExpressions.Match m in FromLong.Matches(text))
            {
                if (TableNamed(m.Groups[1].Value) is not { } target) continue;
                if (m.Groups[1].Value.Equals("response", StringComparison.OrdinalIgnoreCase) && m.Groups[2].Value.Contains('.')) continue;
                var found = m.Groups[3].Value.Equals("r", StringComparison.OrdinalIgnoreCase) ? Corresponding(table, row, target) : ByNumber(target, int.Parse(m.Groups[3].Value));
                if (found is not null) yield return (target, found, m.Groups[2].Value);
            }
            foreach (System.Text.RegularExpressions.Match m in FromShort.Matches(text))
                if (!m.Groups[1].Value.StartsWith("response", StringComparison.OrdinalIgnoreCase) && ByNumber(table, int.Parse(m.Groups[2].Value)) is { } found) yield return (table, found, m.Groups[1].Value);
        }

        var state = new Dictionary<(TableRow, string), int>();   // 1 = being followed, 2 = done
        var reported = new HashSet<(TableRow, string)>();
        void Visit(SheetTable table, TableRow row, string header, List<(SheetTable Table, TableRow Row, string Header)> path)
        {
            var key = (row, header.ToLowerInvariant());
            if (state.TryGetValue(key, out var s)) 
            {
                if (s != 1) return;
                var start = path.FindIndex(n => n.Row == row && n.Header.Equals(header, StringComparison.OrdinalIgnoreCase));
                var loop = path.Skip(start).ToList();
                if (loop.Any(n => reported.Contains((n.Row, n.Header.ToLowerInvariant())))) return;
                foreach (var n in loop) reported.Add((n.Row, n.Header.ToLowerInvariant()));
                var names = string.Join(" → ", loop.Select(n => $"{n.Table.SheetName}.{n.Header} (row {n.Row.SourceRow})").Append($"{table.SheetName}.{header} (row {row.SourceRow})"));
                Add(problems, ProblemSeverity.Error, loop[0].Table, loop[0].Row, $"These cells refer to each other in a circle, so the workbook cannot be read: {names}. Remove one of the references.");
                return;
            }
            state[key] = 1;
            path.Add((table, row, header));
            var text = table.Headers.Any(h => h.Equals(header, StringComparison.OrdinalIgnoreCase)) ? row.Get(header) : string.Empty;
            foreach (var (t, r, h) in Targets(table, row, text)) Visit(t, r, h, path);
            path.RemoveAt(path.Count - 1);
            state[key] = 2;
        }

        foreach (var table in tables)
            foreach (var row in table.Rows.Where(r => !r.IsBlank))
                foreach (var header in table.Headers.Where(h => h.Length > 0))
                    Visit(table, row, header, []);
    }

    private static void Add(List<WorkbookProblem> problems, ProblemSeverity severity, SheetTable table, TableRow row, string message)
        => problems.Add(new WorkbookProblem(severity, table.SheetName, row.SourceRow, message, row));
}
