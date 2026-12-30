using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

public class StepConfigNumberTests
{
    [Theory]
    [InlineData("server=imap.x.test;waitSeconds=20;requireCode=true;port=143")]
    [InlineData("{\"Server\":\"imap.x.test\",\"WaitSeconds\":\"20\",\"RequireCode\":\"true\",\"Port\":\"143\"}")]
    [InlineData("{\"Server\":\"imap.x.test\",\"WaitSeconds\":20,\"RequireCode\":true,\"Port\":143}")]
    public void A_number_or_yes_no_setting_may_be_written_as_text(string config)
    {
        var o = StepConfig.Read<MailStepOptions>(new RequestStep { StepConfig = config, StepType = StepType.Mail });
        Assert.Equal((20, true, 143), (o.WaitSeconds, o.RequireCode, o.Port));
    }
}

public class WebSocketRunTests
{
    [Fact]
    public async Task Address_headers_and_settings_take_columns_and_earlier_answers_in_a_run()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ws-run-" + Guid.NewGuid().ToString("N"));
        try
        {
            var port = LoadTestingTool.MockServer.MockServerHost.FreePort();
            var path = LoadTestingTool.MockServer.StepExamples.Build(folder, ["WebSocket"], port: port);
            using (var book = new ClosedXML.Excel.XLWorkbook(path))
            {
                var config = book.Worksheet("config");
                var column = config.FirstRowUsed()!.CellsUsed().ToDictionary(c => c.GetString().ToLowerInvariant(), c => c.Address.ColumnNumber);
                var last = config.LastColumnUsed()!.ColumnNumber() + 1;
                config.Cell(1, last).Value = "header_X-Word";
                var rows = config.RowsUsed().Skip(1).ToList();
                rows[0].Cell(last).Value = "_word_";
                rows[1].Cell(last).Value = "<From_response_Ping.text_r>";
                rows[1].Cell(column["targeturl"]).Value = $"ws://127.0.0.1:{port}/live2?w=_word_";
                rows[1].Cell(column["stepconfig"]).Value = "{\"Connection\":\"second\",\"Match\":{\"header\":\"<From_response_Ping.text_r>\",\"query\":\"_word_\"},\"WaitSeconds\":5}";
                book.Save();
            }
            var mock = LoadTestingTool.MockServer.MockServerConfig.Load(Path.Combine(folder, LoadTestingTool.MockServer.SampleInstance.MockConfigFile));
            Assert.Contains(mock.Routes, r => r.Push?.Event == "OrderCreated");   // the push survives the routes folder
            mock.Routes.Add(new() { Method = "WS", Path = "/live2", Response = new() { Body = "{\"type\":\"pong\",\"header\":\"{{header.X-Word}}\",\"query\":\"{{query.w}}\"}" } });
            using var host = new LoadTestingTool.MockServer.MockServerHost(mock, folder); host.Start();
            var model = new LoadTestingTool.Excel.WorkbookReader().Read(path);
            var runner = new TestRunner(new HttpClient(), new AssertionEngine(), Path.Combine(folder, "Templates"), 60, features: new FeatureConfig { WorkspaceRoot = folder });
            var run = new RunResult { RunId = "r", StartedAt = DateTimeOffset.Now };
            foreach (var testcase in model.Testcases) await runner.RunAsync(testcase, model, run, CancellationToken.None);
            var results = run.Testcases.SelectMany(t => t.Requests).ToList();
            Assert.Equal(10, results.Count);
            Assert.True(results.All(r => r.Result == "PASS"), string.Join("\n", results.Where(r => r.Result != "PASS").Select(r => $"{r.StepName} {r.DataId}: {r.ErrorMessage} {r.ResponseBody}")));
            for (var i = 0; i < 50 && host.LiveClients > 0; i++) await Task.Delay(50);
            Assert.Equal(0, host.LiveClients);                                   // the end of a row closes its connections
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }
}
