using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LoadTestingTool.Execution.WebFlow;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

public class RequestViewerTests
{
    private static void Pump() => Dispatcher.UIThread.RunJobs();

    private static string Recording(string dir)
    {
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "case.hybrid.json");
        File.WriteAllText(file, new WebFlowDefinition
        {
            Requests =
            [
                new WebFlowRequest { Name = "r1", Method = "GET", Url = "https://site/asp/case.asp?CASEREF=210429", RecordedStatus = 200, Transaction = "Open case", ExpectText = "Case 210429" },
                new WebFlowRequest { Name = "r2", Method = "POST", Url = "https://site/asp/save.asp", Body = "CASEREF={{caseRef}}&TEXT=hello", RecordedStatus = 302, Extract = [new WebFlowExtract { Name = "docRef", From = "header", Pattern = "Location:DOCUMENTREF=(\\d+)", Recorded = "890505" }] },
                new WebFlowRequest { Name = "r3", Method = "GET", Url = "https://site/asp/keepalive.asp", RecordedStatus = 200, Headers = new(StringComparer.OrdinalIgnoreCase) { ["X-Requested-With"] = "XMLHttpRequest" } },
            ],
            Noise = [new HybridNoise { Path = "/asp/keepalive.asp", Count = 1, Why = "a background call" }],
        }.ToJson());
        return file;
    }

    [AvaloniaFact]
    public void The_list_filters_by_text_and_chips_and_a_saved_change_is_kept_as_my_change_not_in_the_file()
    {
        using var dir = new TempDir();
        var file = Recording(dir.Path);
        var before = File.ReadAllText(file);
        Directory.CreateDirectory(Path.Combine(dir.Path, "Logs", "WebFlow"));
        File.WriteAllText(Path.Combine(dir.Path, "Logs", "WebFlow", "Case-request2-20261215-220000-000.html"), "<html></html>");   // request 2 failed last run
        string saved = string.Empty;
        var window = new RequestViewerWindow(file, "Case", dir.Path, string.Empty, json => saved = json);
        window.Show();
        Pump();
        T Find<T>(string tag) where T : Control => window.GetVisualDescendants().OfType<T>().First(c => Equals(c.Tag, tag));
        Assert.Equal(3, window.Shown);
        Assert.Equal("3 of 3 requests · 1 failed last run", Find<TextBlock>("requests-count").Text);

        Find<TextBox>("requests-filter").Text = "DOCUMENTREF";   // finds a pattern of a value it takes
        Pump();
        Assert.Equal(1, window.Shown);
        Find<TextBox>("requests-filter").Text = string.Empty;
        Pump();
        foreach (var (chip, count) in new[] { ("Background", 1), ("Pages", 2), ("Noise", 1), ("Linked", 1), ("Failed", 1), ("Changed", 0), ("All", 3) })
        {
            Find<ToggleButton>("requests-chip-" + chip).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.Equal(count, window.Shown);
        }

        // the POST: a new pattern for the value it takes and a different body
        var list = Find<ListBox>("requests-list");
        list.SelectedIndex = 1;
        Pump();
        Assert.Equal("#2  POST /asp/save.asp", Find<TextBlock>("request-title").Text);
        Assert.Contains(window.GetVisualDescendants().OfType<Button>(), b => Equals(b.Tag, "request-open-comparison"));
        Find<TextBox>("request-take-docRef").Text = "Location:DOCUMENTREF=(\\d+)&";
        Find<TextBox>("request-body").Text = "CASEREF={{caseRef}}&TEXT={{text}}";
        Find<Button>("request-save").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump();
        var change = Assert.Single(WebFlowChanges.Parse(saved));
        Assert.Equal(("POST", "/asp/save.asp", 1), (change.Method, change.Path, change.Nth));
        Assert.Equal("CASEREF={{caseRef}}&TEXT={{text}}", change.Body);
        Assert.Null(change.Url);   // what did not change is not kept
        Assert.Equal("Location:DOCUMENTREF=(\\d+)&", Assert.Single(change.Takes!).Pattern);
        Assert.Equal(before, File.ReadAllText(file));   // the recording stays as it was
        Assert.Equal("Saved in the step.", Find<TextBlock>("request-said").Text);

        // the keep-alive turned off
        list.SelectedIndex = 2;
        Pump();
        Find<CheckBox>("request-off").IsChecked = true;
        Find<Button>("request-save").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump();
        Assert.Equal(2, WebFlowChanges.Parse(saved).Count);
        Find<ToggleButton>("requests-chip-Changed").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump();
        Assert.Equal(2, window.Shown);
        Find<ListBox>("requests-list").SelectedIndex = 0;
        Pump();
        Find<Button>("request-undo").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump();
        Assert.Equal("GET", Assert.Single(WebFlowChanges.Parse(saved)).Method);
        window.Close();
    }

    [AvaloniaFact]
    public void Without_a_save_the_list_is_read_only()
    {
        using var dir = new TempDir();
        var window = new RequestViewerWindow(Recording(dir.Path), "Case", dir.Path, string.Empty, null);
        window.Show();
        Pump();
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b => Equals(b.Tag, "request-save"));
        Assert.True(window.GetVisualDescendants().OfType<TextBox>().First(t => Equals(t.Tag, "request-url")).IsReadOnly);
        window.Close();
    }

    [AvaloniaFact]
    public void An_upload_shows_its_fields_and_files_instead_of_a_body()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.Path);
        var file = Path.Combine(dir.Path, "up.hybrid.json");
        File.WriteAllText(file, new WebFlowDefinition
        {
            Requests = [new WebFlowRequest { Name = "u1", Method = "POST", Url = "https://site/FileUpload/Upload", RecordedStatus = 200, Parts =
            [
                new WebFlowPart { Name = "title", Text = "Hej" },
                new WebFlowPart { Name = "file", FileName = "rapport.pdf", ContentType = "application/pdf", Size = 1234, Base64 = Convert.ToBase64String(new byte[] { 1, 2, 3 }) },
                new WebFlowPart { Name = "big", FileName = "big.bin", ContentType = "application/octet-stream", Size = 9000000 },
            ] }],
        }.ToJson());
        var window = new RequestViewerWindow(file, "Up", dir.Path, string.Empty, null);
        window.Show();
        Pump();
        T Find<T>(string tag) where T : Control => window.GetVisualDescendants().OfType<T>().First(c => Equals(c.Tag, tag));
        Find<ListBox>("requests-list").SelectedIndex = 0;
        Pump();
        var parts = Find<TextBlock>("request-parts").Text!;
        Assert.Contains("title = Hej", parts);
        Assert.Contains("file = file rapport.pdf (1,234 bytes, application/pdf)", parts);
        Assert.Contains("too big to keep", parts);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBox>(), b => Equals(b.Tag, "request-body"));
        window.Close();
    }
}
