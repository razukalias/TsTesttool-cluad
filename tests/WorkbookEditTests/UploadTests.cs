using System.Collections.Concurrent;
using System.Net;
using System.Text;
using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using LoadTestingTool.Execution.WebFlow;
using Xunit;

namespace WorkbookEditTests;

public class UploadTests
{
    private static readonly byte[] Binary = [0, 255, 128, 1, 2, 200, 13, 10, 0, 0x89, 0x50, 0x4E, 0x47];

    private sealed class Receiver : IDisposable
    {
        private readonly HttpListener _listener = new();
        public readonly ConcurrentQueue<(string ContentType, byte[] Body)> Uploads = new();
        public int Port { get; }
        public Receiver(int port)
        {
            Port = port; _listener.Prefixes.Add($"http://127.0.0.1:{port}/"); _listener.Start();
            _ = Task.Run(async () =>
            {
                while (_listener.IsListening)
                {
                    try
                    {
                        var c = await _listener.GetContextAsync(); var ms = new MemoryStream(); await c.Request.InputStream.CopyToAsync(ms);
                        if (c.Request.HttpMethod == "POST") Uploads.Enqueue((c.Request.ContentType ?? string.Empty, ms.ToArray()));
                        var b = Encoding.UTF8.GetBytes(c.Request.HttpMethod == "GET" ? "<html><title>Upload</title><body>x</body></html>" : "<html><title>Upload</title>saved</html>");
                        c.Response.ContentType = "text/html; charset=utf-8"; await c.Response.OutputStream.WriteAsync(b); c.Response.Close();
                    }
                    catch (Exception) { }
                }
            });
        }
        public void Dispose() { _listener.Stop(); _listener.Close(); }
    }

    [Fact]
    public void A_multipart_body_is_read_into_fields_and_files_and_built_again()
    {
        var boundary = "----b123";
        var body = new MemoryStream();
        void W(string t) => body.Write(Encoding.UTF8.GetBytes(t));
        W($"--{boundary}\r\nContent-Disposition: form-data; name=\"title\"\r\n\r\nHej åäö\r\n");
        W($"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"a b.pdf\"\r\nContent-Type: application/pdf\r\n\r\n");
        body.Write(Binary); W("\r\n");
        W($"--{boundary}--\r\n");
        var parts = MultipartBody.Parse(body.ToArray(), $"multipart/form-data; boundary={boundary}");
        Assert.Equal(2, parts.Count);
        Assert.Equal("Hej åäö", parts[0].Text);
        Assert.True(parts[1].IsFile);
        Assert.Equal("a b.pdf", parts[1].FileName);
        Assert.Equal("application/pdf", parts[1].ContentType);
        Assert.Equal(Binary, Convert.FromBase64String(parts[1].Base64!));
        using var built = MultipartBody.Build(parts, t => t, new Dictionary<string, object?>(), ".", out var description);
        var sent = built.ReadAsByteArrayAsync().Result;
        Assert.Contains("file a b.pdf", description);
        Assert.True(sent.AsSpan().IndexOf(Binary) > 0);   // the bytes are in the new body, untouched
    }

    [Fact]
    public void A_file_too_big_to_keep_needs_a_file_in_the_row()
    {
        var parts = new List<WebFlowPart> { new() { Name = "file", FileName = "big.bin", ContentType = "application/octet-stream", Size = 9_000_000 } };
        var ex = Assert.Throws<InvalidDataException>(() => MultipartBody.Build(parts, t => t, new Dictionary<string, object?>(), ".", out _));
        Assert.Contains("UploadFile", ex.Message);
    }

    [Fact]
    public async Task A_recorded_upload_is_replayed_with_the_same_bytes_and_a_row_can_send_a_file_of_its_own()
    {
        if (!File.Exists("/opt/google/chrome/chrome")) return;
        using var server = new Receiver(18293);
        var root = Directory.CreateTempSubdirectory("upload").FullName;
        try
        {
            var script = $$"""
                await page.GotoAsync("http://127.0.0.1:18293/");
                await page.EvaluateAsync("async () => { const f = new FormData(); f.append('title','Hej'); f.append('file', new Blob([new Uint8Array([0,255,128,1,2,200,13,10,0,0x89,0x50,0x4E,0x47])], {type:'application/pdf'}), 'a.pdf'); await fetch('/up', {method:'POST', body:f}); }");
                """;
            var step = new RequestStep { StepName = "Web", StepType = StepType.Browser, StepConfig = "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30,\"SaveAsWebFlow\":\"upload-flow\"}" };
            var recorded = await new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest { Step = step, Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = root, TemplateText = script, CancellationToken = CancellationToken.None });
            Assert.True(recorded.Succeeded, recorded.ErrorMessage);
            var flowText = File.ReadAllText(Path.Combine(root, "Templates", "upload-flow.json"));
            var flow = WebFlowDefinition.Parse(flowText);
            var post = Assert.Single(flow.Requests, r => r.Method == "POST");
            Assert.True(post.Parts is not null, flowText);
            Assert.Equal(2, post.Parts!.Count);
            while (server.Uploads.TryDequeue(out _)) { }

            Task<StepResult> Replay(Dictionary<string, object?> row)
            {
                var context = new LoadTestingTool.Domain.ExecutionContext();
                foreach (var cell in row) context.Set(cell.Key, cell.Value);
                return new WebFlowStepExecutor().ExecuteAsync(new StepExecutionRequest { Step = new RequestStep { StepName = "Load", StepType = StepType.WebFlow, StepConfig = "{\"WindowsSignIn\":\"no\"}" }, Context = context, WorkspaceRoot = root, TemplateText = flowText, CancellationToken = CancellationToken.None });
            }

            var same = await Replay(new());
            Assert.True(same.Succeeded, same.ErrorMessage);
            Assert.True(server.Uploads.TryDequeue(out var first));
            Assert.StartsWith("multipart/form-data", first.ContentType);
            Assert.True(first.Body.AsSpan().IndexOf(Binary) > 0, "the recorded file arrives byte for byte");

            var own = new byte[] { 1, 2, 3, 250, 251, 252, 0, 0, 77 };
            Directory.CreateDirectory(Path.Combine(root, "Files")); File.WriteAllBytes(Path.Combine(root, "Files", "mine.pdf"), own);
            var other = await Replay(new() { ["UploadFile"] = "Files/mine.pdf" });
            Assert.True(other.Succeeded, other.ErrorMessage);
            Assert.True(server.Uploads.TryDequeue(out var second));
            Assert.True(second.Body.AsSpan().IndexOf(own) > 0, "the row's own file is sent");
            Assert.True(second.Body.AsSpan().IndexOf(Encoding.ASCII.GetBytes("filename=\"mine.pdf\"")) > 0);
            Assert.False(second.Body.AsSpan().IndexOf(Binary) > 0);
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    [Fact]
    [Trait("Collection", "Hybrid")]
    public async Task In_a_hybrid_load_the_browser_user_uploads_a_file_and_the_other_row_sends_its_own()
    {
        if (!File.Exists("/opt/google/chrome/chrome")) return;
        HybridLoad.Clear();
        var port = 18295;
        var received = new ConcurrentQueue<byte[]>();
        using var listener = new HttpListener(); listener.Prefixes.Add($"http://127.0.0.1:{port}/"); listener.Start();
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                try
                {
                    var c = await listener.GetContextAsync(); var ms = new MemoryStream(); await c.Request.InputStream.CopyToAsync(ms);
                    string html;
                    if (c.Request.HttpMethod == "POST") { received.Enqueue(ms.ToArray()); html = "<html><head><title>Saved</title></head><body>saved</body></html>"; }
                    else html = $"<html><head><title>Form</title></head><body><form method='post' enctype='multipart/form-data' action='http://127.0.0.1:{port}/up'><input name='title' value='Hej'><input type='file' id='f' name='f'><button id='go'>Send</button></form></body></html>";
                    var b = Encoding.UTF8.GetBytes(html); c.Response.ContentType = "text/html"; await c.Response.OutputStream.WriteAsync(b); c.Response.Close();
                }
                catch (Exception) { }
            }
        });
        var root = Directory.CreateTempSubdirectory("hybup").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Templates")); Directory.CreateDirectory(Path.Combine(root, "Files"));
            File.WriteAllBytes(Path.Combine(root, "Files", "first.bin"), Binary);
            var second = new byte[] { 9, 8, 7, 250, 0, 0, 1 }; File.WriteAllBytes(Path.Combine(root, "Files", "second.bin"), second);
            var script = $$"""
                await page.GotoAsync("http://127.0.0.1:{{port}}/");
                await page.Locator("#f").SetInputFilesAsync(Runtime.Text("UploadFile"));
                await page.Locator("#go").ClickAsync();
                await page.WaitForURLAsync("**/up");
                """;
            var template = Path.Combine(root, "Templates", "upload.cs"); File.WriteAllText(template, script);
            var step = new RequestStep { StepName = "Up", StepType = StepType.Browser, StepConfig = "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30,\"HybridLoad\":\"yes\",\"HybridSla\":\"* 60000\"}" };
            Task<StepResult> Row(string id, string file)
            {
                var context = new LoadTestingTool.Domain.ExecutionContext(); context.Set("UploadFile", Path.Combine(root, "Files", file));
                context.Set("UploadFile_f", file == "first.bin" ? string.Empty : "Files/" + file);
                return new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest { Step = step, Context = context, WorkspaceRoot = root, TemplateText = script, TemplatePath = template, RowLabel = "Load · " + id, CancellationToken = CancellationToken.None });
            }
            var first = Row("D1", "first.bin");
            await Task.Delay(300);
            var other = Row("D2", "second.bin");
            var results = await Task.WhenAll(first, other);
            Assert.True(results[0].Succeeded, results[0].ErrorMessage);
            Assert.True(results[1].Succeeded, results[1].ErrorMessage);
            var bodies = received.ToArray();
            Assert.True(bodies.Length == 2, string.Join("\n---\n", bodies.Select(b => Encoding.Latin1.GetString(b).Replace("\r", ""))));
            Assert.Contains(bodies, b => b.AsSpan().IndexOf(Binary) > 0);   // the browser user's own upload
            Assert.True(bodies.Any(b => b.AsSpan().IndexOf(second) > 0), string.Join("\n---\n", bodies.Select(b => Encoding.Latin1.GetString(b).Replace("\r", "")))  + "\n" + string.Join(" / ", results.Select(r => r.LogMethod + " " + r.RequestText?.Length + " " + string.Join(",", r.Outputs.Keys))));
        }
        finally { listener.Stop(); HybridLoad.Clear(); try { Directory.Delete(root, true); } catch (IOException) { } }
    }
}
