using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using LoadTestingTool.Execution.WebFlow;
using LoadTestingTool.UI;
using Xunit;

namespace UiTests;

public class WebFlowRecorderWindowTests
{
    [AvaloniaFact]
    public void A_message_box_of_the_page_is_shown_and_the_person_answers_ok_or_cancel()
    {
        static Button Find(PageDialogWindow w, string tag) => w.GetVisualDescendants().OfType<Button>().First(b => (b.Tag as string) == tag);
        var confirm = new PageDialogWindow("confirm", "Delete the order?", null);
        confirm.Show();
        Assert.Equal("Delete the order?", confirm.GetVisualDescendants().OfType<TextBlock>().First(x => (x.Tag as string) == "page-dialog-message").Text);
        Find(confirm, "page-dialog-cancel").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.False(confirm.Answer.Accept);
        var prompt = new PageDialogWindow("prompt", "Your name?", "Anna");
        prompt.Show();
        prompt.GetVisualDescendants().OfType<TextBox>().First(x => (x.Tag as string) == "page-dialog-text").Text = "Eva";
        Find(prompt, "page-dialog-ok").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal((true, "Eva"), prompt.Answer);
        var alert = new PageDialogWindow("alert", "Saved", null);
        alert.Show();
        Assert.DoesNotContain(alert.GetVisualDescendants().OfType<Button>(), b => (b.Tag as string) == "page-dialog-cancel");   // an alert has only OK
        alert.Close();
    }

    private static string Har()
    {
        static System.Text.Json.Nodes.JsonObject Entry(string started, string method, string url, int status, string mime, string body, string? post = null)
        {
            var request = new System.Text.Json.Nodes.JsonObject { ["method"] = method, ["url"] = url, ["headers"] = new System.Text.Json.Nodes.JsonArray() };
            if (post is not null) request["postData"] = new System.Text.Json.Nodes.JsonObject { ["mimeType"] = "application/x-www-form-urlencoded", ["text"] = post };
            return new System.Text.Json.Nodes.JsonObject { ["startedDateTime"] = started, ["time"] = 50, ["request"] = request, ["response"] = new System.Text.Json.Nodes.JsonObject { ["status"] = status, ["headers"] = new System.Text.Json.Nodes.JsonArray(), ["content"] = new System.Text.Json.Nodes.JsonObject { ["mimeType"] = mime, ["text"] = body } } };
        }
        var entries = new System.Text.Json.Nodes.JsonArray(
            Entry("2026-01-01T10:00:00.000Z", "GET", "https://app.local/orders", 200, "text/html", "<input name=\"__csrf\" value=\"a81fC2d9e0\">"),
            Entry("2026-01-01T10:00:00.100Z", "GET", "https://app.local/logo.png", 200, "image/png", ""),
            Entry("2026-01-01T10:00:01.000Z", "POST", "https://app.local/orders/search", 200, "application/json", "{}", "__csrf=a81fC2d9e0&q=invoice+one"));
        return new System.Text.Json.Nodes.JsonObject { ["log"] = new System.Text.Json.Nodes.JsonObject { ["entries"] = entries } }.ToJsonString();
    }

    private static WebFlowRecorderWindow Open(WebFlowRecorderWorkbook? workbook = null)
    {
        var window = new WebFlowRecorderWindow(null, workbook);
        window.Show();
        window.ImportHar(Har());
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return window;
    }

    [AvaloniaFact]
    public void A_recording_lists_the_requests_hides_the_noise_and_finds_the_values_that_travel()
    {
        var window = Open();
        Assert.Equal(3, window.Entries.Count);
        Assert.Equal([0, 2], window.ShownEntries().ToArray());   // the picture is hidden
        Assert.Equal(2, window.GetVisualDescendants().OfType<CheckBox>().Count(c => (c.Tag as string) == "web-keep"));
        Assert.Contains(window.Entries[0].Request.Extract, e => e.Name.Contains("csrf"));
        Assert.Contains("{{", window.Entries[2].Request.Body);
        var badges = window.GetVisualDescendants().OfType<TextBlock>().Where(t => (t.Tag as string) == "web-badges").Select(t => t.Text).ToList();
        Assert.Contains(badges, b => b!.StartsWith("gives"));
        Assert.Contains(badges, b => b!.StartsWith("uses"));
        window.Close();
    }

    [AvaloniaFact]
    public void The_hidden_ones_can_be_shown_a_filter_narrows_and_unticked_requests_are_left_out_of_the_flow()
    {
        var window = Open();
        window.GetVisualDescendants().OfType<CheckBox>().First(c => (c.Tag as string) == "web-show-hidden").IsChecked = true;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, window.ShownEntries().Count);
        window.GetVisualDescendants().OfType<TextBox>().First(t => (t.Tag as string) == "web-filter").Text = "search & post";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal([2], window.ShownEntries().ToArray());
        window.SetKeep(2, false);
        Assert.Single(WebFlowDefinition.Parse(window.FlowJson()).Requests);
        window.Close();
    }

    [AvaloniaFact]
    public void A_value_of_a_request_can_be_bound_to_a_new_request_column()
    {
        var made = new List<(string, string)>();
        var columns = new List<string>();
        var window = Open(new WebFlowRecorderWorkbook { RequestColumns = () => columns, EnsureRequestColumn = (n, v) => { made.Add((n, v)); columns.Add(n); return true; } });
        var request = window.Entries[2].Request;
        var q = WebFlowParams.List(request).First(p => p.Name == "q");
        window.BindParam(2, q, "Search text");
        Assert.Equal([("Search text", "invoice one")], made);
        Assert.Contains("q={{Search text}}", request.Body);
        window.Close();
    }

    [AvaloniaFact]
    public void Selecting_a_request_shows_its_values_and_what_it_takes_out_of_the_answer()
    {
        var window = Open();
        window.SelectEntry(0);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal("web-extract-name", window.GetVisualDescendants().OfType<TextBox>().First(t => (t.Tag as string) == "web-extract-name").Tag);
        var test = window.GetVisualDescendants().OfType<TextBlock>().First(t => (t.Tag as string) == "web-extract-test");
        Assert.StartsWith("= a81f", test.Text);   // the pattern finds the token in the recorded answer
        window.Close();
    }

    [AvaloniaFact]
    public async Task Step_through_sends_one_request_at_a_time_and_shows_what_was_sent_and_taken_out()
    {
        var port = System.Net.Sockets.TcpListener.Create(0); port.Start(); var number = ((System.Net.IPEndPoint)port.LocalEndpoint).Port; port.Stop();
        using var listener = new System.Net.HttpListener(); listener.Prefixes.Add($"http://127.0.0.1:{number}/"); listener.Start();
        var serve = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                System.Net.HttpListenerContext c; try { c = await listener.GetContextAsync(); } catch (Exception) { return; }
                var text = c.Request.Url!.AbsolutePath == "/one" ? "<input name=t value=ABC123>" : "nothing here";
                var bytes = System.Text.Encoding.UTF8.GetBytes(text); c.Response.OutputStream.Write(bytes); c.Response.Close();
            }
        });
        var flow = new WebFlowDefinition();
        flow.Requests.Add(new WebFlowRequest { Method = "GET", Url = $"http://127.0.0.1:{number}/one", Extract = [new WebFlowExtract { Name = "token", From = "body", Pattern = "value=([A-Z0-9]+)" }, new WebFlowExtract { Name = "ghost", From = "body", Pattern = "ghost=(\\d+)" }] });
        flow.Requests.Add(new WebFlowRequest { Method = "GET", Url = $"http://127.0.0.1:{number}/two?t={{{{token}}}}" });
        var stepper = new WebFlowStepper(flow.ToJson(), new Dictionary<string, object?>(), "{}");
        var window = new WebFlowStepThroughWindow(stepper);
        window.Show();
        await window.SendAsync(false);
        Dispatcher_Run();
        string Text(string tag) => window.GetVisualDescendants().OfType<TextBlock>().Concat<Control>(window.GetVisualDescendants().OfType<TextBox>()).Select(x => x is TextBlock b ? (b.Tag as string, b.Text) : ((x as TextBox)!.Tag as string, (x as TextBox)!.Text)).First(p => p.Item1 == tag).Item2 ?? string.Empty;
        Assert.Equal(1, stepper.Next);                                   // only the first request was sent
        Assert.Contains("GET http://127.0.0.1", Text("step-sent"));
        Assert.Contains("ABC123", Text("step-answer"));
        Assert.Contains("✓ token = ABC123", Text("step-taken"));
        Assert.Contains("✗ ghost", Text("step-taken"));
        await window.SendAsync(false);
        Assert.Contains("t=ABC123", Text("step-sent"));                  // the value taken out of the first answer went into the second request
        Assert.True(stepper.Done);
        listener.Stop(); window.Close();
        await serve;
    }

    [AvaloniaFact]
    public void Requests_stand_under_the_action_that_caused_them_and_the_page_after_an_action_can_be_saved()
    {
        WebFlowEntry E(string path, int action) => new() { Request = new WebFlowRequest { Method = "GET", Url = "https://app.local" + path }, Status = 200, Action = action };
        var window = new WebFlowRecorderWindow();
        window.Show();
        window.Load([E("/login", 1), E("/api/a", 1), E("/api/b", 2), E("/home", 2), E("/api/c", 2)]);
        window.SetActions([
            new WebFlowAction { Number = 1, Name = "Open /login", PageUrl = "https://app.local/login", Html = "<html><head><title>Sign in</title></head><body>Hi</body></html>" },
            new WebFlowAction { Number = 2, Name = "Click button “Sign in”", PageUrl = "https://app.local/home", Html = "<html><body>Welcome</body></html>" }]);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var headers = window.GetVisualDescendants().OfType<DockPanel>().Where(d => (d.Tag as string) == "web-action").ToList();
        Assert.Equal(2, headers.Count);
        Assert.Contains("Action 2: Click button “Sign in”   ·   3 requests", headers[1].GetVisualDescendants().OfType<TextBlock>().First(x => x.Text!.StartsWith("Action")).Text);
        Assert.Equal(2, window.GetVisualDescendants().OfType<Button>().Count(b => (b.Tag as string) == "web-action-save"));
        var folder = Path.Combine(Path.GetTempPath(), "pages_" + Guid.NewGuid().ToString("N"));
        Assert.Equal(2, window.SavePages(folder));
        var first = File.ReadAllText(Path.Combine(folder, "action-01-open-login.html"));
        Assert.Contains("<base href=\"https://app.local/login\">", first);
        Assert.Contains("Sign in", first);
        Assert.True(File.Exists(Path.Combine(folder, "action-02-click-button-sign-in.html")));
        Directory.Delete(folder, true); window.Close();
    }

    private static void Dispatcher_Run() => Avalonia.Threading.Dispatcher.UIThread.RunJobs();

    [AvaloniaFact]
    public void A_second_recording_is_compared_and_the_buttons_are_there()
    {
        var window = Open();
        Assert.Contains(window.GetVisualDescendants().OfType<Button>(), b => (b.Tag as string) == "web-record-again");
        Assert.Contains(window.GetVisualDescendants().OfType<Button>(), b => (b.Tag as string) == "web-compare-har");
        var second = WebFlowHar.Parse(Har().Replace("a81fC2d9e0", "zz99Qx7k1p").Replace("invoice+one", "invoice+one"));
        var report = window.CompareWith(second);
        Assert.NotEmpty(report);   // the token was connected when the first recording was read; nothing else changes
        Assert.Contains("Record twice and compare", window.GetVisualDescendants().OfType<TextBox>().First(t => (t.Tag as string) == "web-try-result").Text);
        var flow = WebFlowDefinition.Parse(window.FlowJson());
        Assert.Contains(flow.Requests, r => r.Body?.Contains("{{", StringComparison.Ordinal) == true);
        Assert.All(flow.Requests, r => Assert.True(r.RecordedStatus > 0));   // the recording's answers travel with the flow
        window.Close();
    }
}
