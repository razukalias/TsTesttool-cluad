using ClosedXML.Excel;
using LoadTestingTool.Domain;
using LoadTestingTool.Editing;
using LoadTestingTool.Excel;
using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

/// <summary>In a visible run a check a response column judges looks like any other check: ✓ or ✗ next to the element, judged by the row's own cell.</summary>
public class ColumnCheckMarksTests
{
    private const string Page = "<body style='font:16px sans-serif;padding:30px'><p>Registrator <input id=reg value='SvcAutoReg-T'></p><br><p>Status <select id=st><option>Normal</option></select></p><br><p>Type <input id=ty value='Körkort'></p><br><p>Note <input id=no value='x'></p><br><p>Old <input id=old value='Klar'></p><br>";

    [Fact]
    public async Task A_value_judged_by_a_column_is_marked_like_a_check_and_the_result_rows_say_the_same()
    {
        if (!File.Exists("/opt/google/chrome/chrome") || Environment.GetEnvironmentVariable("DISPLAY") is null) return;
        var folder = Path.Combine(Path.GetTempPath(), "marks_" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(Path.Combine(folder, "Templates"));
        try
        {
            RecordedAction Read(string id, string column) => new("expectvalue", new RecordedLocator("css", "#" + id), Output: column);
            var actions = new[] { Read("reg", "resp"), Read("st", "STATUS selected"), Read("ty", "type"), Read("no", "note"), Read("old", "old"), new RecordedAction("expectvalue", new RecordedLocator("css", "#ty"), "Körkort") };
            await File.WriteAllTextAsync(Path.Combine(folder, "Templates", "own.csx"), $"await page.SetContentAsync({BrowserCode.Literal(Page)});\n{BrowserCode.Generate(actions, true)}\n"
                + $"await page.ScreenshotAsync(new() {{ Path = {BrowserCode.Literal(Path.Combine(folder, "marks.png"))} }});\nreturn await page.EvaluateAsync<string>(\"() => window.__tstMarks.map(m => m.text + '|' + m.passed + '|' + m.detail).join('\\\\n')\");");
            var made = StepPlan.CreateWorkbook(folder, "Workbook.xlsx", "Case", [new PlannedStep("Browser", "Web")]);
            using (var book = new XLWorkbook(made.Path))
            {
                var config = book.Worksheet("config"); var headers = config.Row(1).CellsUsed().ToDictionary(c => c.GetString().Trim().ToLowerInvariant(), c => c.Address.ColumnNumber);
                var stepRow = config.RowsUsed().Skip(1).First(r => r.Cell(headers["stepname"]).GetString() == "Web").RowNumber();
                config.Cell(stepRow, headers["templetsource"]).Value = "own.csx";
                config.Cell(stepRow, headers["stepconfig"]).Value = "{\"Channel\":\"chrome\",\"Window\":\"visible\",\"TimeoutSeconds\":60}";
                var response = book.Worksheet("response"); var request = book.Worksheet("request");
                foreach (var sheet in new[] { request, response }) { sheet.Cell(2, 1).Value = 1; sheet.Cell(2, 2).Value = "Case"; sheet.Cell(2, 3).Value = "R1"; }
                var columns = new[] { ("{eq}Web.resp", "SvcAutoReg-T"), ("{contains}Web.STATUS selected", "Avslutad"), ("{eq}Web.type", "Moped{or}Körkort"), ("{eq}Web.note", ""), ("{eq}Web.old", "Ny<bug: known, all>") };
                for (var i = 0; i < columns.Length; i++) { response.Cell(1, 4 + i).Value = columns[i].Item1; response.Cell(2, 4 + i).Value = columns[i].Item2; }
                book.Save();
            }
            var model = new WorkbookReader().Read(made.Path);
            var runner = new TestRunner(new HttpClient(), new AssertionEngine(), Path.Combine(folder, "Templates"), 60, features: new FeatureConfig { WorkspaceRoot = folder });
            var run = new RunResult { RunId = "r", StartedAt = DateTimeOffset.Now };
            foreach (var testcase in model.Testcases) await runner.RunAsync(testcase, model, run, CancellationToken.None, executionMode: "sequential");
            var result = Assert.Single(run.Testcases.SelectMany(t => t.Requests));
            Assert.True(string.IsNullOrEmpty(result.ErrorMessage), result.ErrorMessage);
            if (Environment.GetEnvironmentVariable("MARKS_PICTURE") is { } picture) File.Copy(Path.Combine(folder, "marks.png"), picture, true);

            var marks = System.Text.Json.Nodes.JsonNode.Parse(result.ResponseBody)!["result"]!.GetValue<string>().Split('\n');
            Assert.Equal("Check resp is 'SvcAutoReg-T'|true|", marks[0]);
            Assert.Equal("Check STATUS selected contains 'Avslutad'|false|expected contains 'Avslutad', found 'Normal'", marks[1]);
            Assert.StartsWith("Check type is ", marks[2]); Assert.Contains("|true|", marks[2]);
            Assert.Equal("note|false|read: x", marks[3]);                              // an empty cell checks nothing: only what was read
            Assert.StartsWith("Check old is 'Ny'|false|known bug: ", marks[4]);
            // the same verdicts as in the results
            string Of(string path) => result.Assertions.SingleOrDefault(a => a.ResponsePath.Equals(path, StringComparison.OrdinalIgnoreCase))?.Result ?? string.Join(" ; ", result.Assertions.Select(a => $"[{a.ResponsePath}] {a.Result} {a.FailureMessage}"));
            Assert.Equal(("PASS", "FAIL", "PASS", "KNOWN_BUG"), (Of("resp"), Of("STATUS selected"), Of("type"), Of("old")));
        }
        finally { Directory.Delete(folder, true); }
    }
}
