using System.Net;
using System.Security.Cryptography;
using System.Text;
using LoadTestingTool.Execution.LocalAi;
using Xunit;

namespace WorkbookEditTests;

[Collection("LocalAiSettings")]
public class BuiltInModelTests
{
    /// <summary>Serves files from a folder, with Range (so a stopped download can go on), and counts the bytes it sent.</summary>
    private sealed class FileServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        public string Url { get; }
        public long Sent;
        public int CutAfter = -1;   // stop the answer after this many bytes once (a dropped connection)

        public FileServer(string folder)
        {
            var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); l.Start(); var port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
            Url = $"http://127.0.0.1:{port}/m";
            _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            _listener.Start();
            _ = Task.Run(async () =>
            {
                while (_listener.IsListening)
                {
                    HttpListenerContext c;
                    try { c = await _listener.GetContextAsync(); } catch { return; }
                    try
                    {
                        var file = Path.Combine(folder, Path.GetFileName(c.Request.Url!.AbsolutePath));
                        if (!File.Exists(file)) { c.Response.StatusCode = 404; c.Response.Close(); continue; }
                        var bytes = File.ReadAllBytes(file);
                        var from = 0;
                        if (c.Request.Headers["Range"] is { } range && range.StartsWith("bytes="))
                        {
                            from = int.Parse(range[6..].TrimEnd('-'));
                            c.Response.StatusCode = 206;
                            c.Response.Headers["Content-Range"] = $"bytes {from}-{bytes.Length - 1}/{bytes.Length}";
                        }
                        var part = bytes[from..];
                        if (CutAfter >= 0 && part.Length > CutAfter)
                        {
                            var cut = CutAfter; CutAfter = -1;
                            c.Response.ContentLength64 = part.Length;
                            await c.Response.OutputStream.WriteAsync(part.AsMemory(0, cut));
                            Interlocked.Add(ref Sent, cut);
                            c.Response.Abort();
                            continue;
                        }
                        c.Response.ContentLength64 = part.Length;
                        await c.Response.OutputStream.WriteAsync(part);
                        Interlocked.Add(ref Sent, part.Length);
                        c.Response.Close();
                    }
                    catch { try { c.Response.Abort(); } catch { } }
                }
            });
        }

        public void Dispose() { try { _listener.Stop(); _listener.Close(); } catch { } }
    }

    private sealed class Setup : IDisposable
    {
        private readonly string _folder = BuiltInModel.Folder, _url = BuiltInModel.BaseUrl, _user = BuiltInModel.UserFolder;
        private readonly IReadOnlyList<ModelFile> _files = BuiltInModel.Files;
        public TempDir Dir { get; } = new();
        public string Source { get; }
        public FileServer Server { get; }

        public Setup(bool wrongChecksum = false)
        {
            Source = Dir.Combine("published"); Directory.CreateDirectory(Source);
            var files = new List<ModelFile>();
            foreach (var (name, size) in new[] { ("genai_config.json", 300), ("tokenizer.json", 5000), ("model.onnx.data", 400_000) })
            {
                var bytes = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, size).Select(i => (char)('a' + (i * 7 + name.Length) % 26))));
                File.WriteAllBytes(Path.Combine(Source, name), bytes);
                files.Add(new ModelFile(name, bytes.Length, wrongChecksum && name == "model.onnx.data" ? new string('0', 64) : Convert.ToHexString(SHA256.HashData(bytes))));
            }
            files.Add(new ModelFile("merges.txt", 0, string.Empty));
            File.WriteAllBytes(Path.Combine(Source, "merges.txt"), []);
            BuiltInModel.Files = files;
            BuiltInModel.Folder = Dir.Combine("installed");
            Server = new FileServer(Source);
            BuiltInModel.BaseUrl = Server.Url;
        }

        public void Dispose()
        {
            Server.Dispose();
            BuiltInModel.Folder = _folder; BuiltInModel.BaseUrl = _url; BuiltInModel.Files = _files; BuiltInModel.UserFolder = _user;
            BuiltInEngine.Override = null;
            Dir.Dispose();
        }
    }

    [Fact]
    public async Task Install_downloads_checks_and_marks_it_and_Uninstall_frees_the_space()
    {
        using var setup = new Setup();
        Assert.False(BuiltInModel.IsInstalled);
        var stages = new List<string>();
        await BuiltInModel.InstallAsync(new SyncProgress(p => stages.Add(p.Stage)));
        Assert.True(BuiltInModel.IsInstalled);
        Assert.Contains("Checking", stages);
        Assert.Equal("Installed", stages[^1]);
        Assert.Equal(BuiltInModel.TotalBytes, setup.Server.Sent);
        await BuiltInModel.InstallAsync();   // nothing missing: nothing fetched again
        Assert.Equal(BuiltInModel.TotalBytes, setup.Server.Sent);
        var freed = BuiltInModel.Uninstall();
        Assert.True(freed >= BuiltInModel.TotalBytes);
        Assert.False(Directory.Exists(BuiltInModel.Folder));
        Assert.False(BuiltInModel.IsInstalled);
    }

    [Fact]
    public async Task A_dropped_download_goes_on_where_it_stopped()
    {
        using var setup = new Setup();
        setup.Server.CutAfter = 100_000;   // the big file stops after 100 KB
        await Assert.ThrowsAnyAsync<Exception>(() => BuiltInModel.InstallAsync());
        Assert.False(BuiltInModel.IsInstalled);
        var part = Path.Combine(BuiltInModel.Folder, "model.onnx.data.part");
        Assert.True(File.Exists(part));
        var had = new FileInfo(part).Length;
        Assert.True(had > 0);
        var before = setup.Server.Sent;
        await BuiltInModel.InstallAsync();
        Assert.True(BuiltInModel.IsInstalled);
        Assert.Equal(400_000 - had, setup.Server.Sent - before);   // only the rest was fetched
    }

    [Fact]
    public async Task A_file_with_another_checksum_is_not_installed()
    {
        using var setup = new Setup(wrongChecksum: true);
        var error = await Assert.ThrowsAsync<IOException>(() => BuiltInModel.InstallAsync());
        Assert.Contains("model.onnx.data is not the published file", error.Message);
        Assert.False(BuiltInModel.IsInstalled);
        Assert.False(File.Exists(Path.Combine(BuiltInModel.Folder, "model.onnx.data.part")));
    }

    [Fact]
    public async Task Install_from_a_folder_copies_and_checks_and_names_what_is_missing()
    {
        using var setup = new Setup();
        var empty = setup.Dir.Combine("empty"); Directory.CreateDirectory(empty);
        var missing = await Assert.ThrowsAsync<IOException>(() => BuiltInModel.InstallFromFolderAsync(empty));
        Assert.Contains("genai_config.json", missing.Message);
        await BuiltInModel.InstallFromFolderAsync(setup.Source);
        Assert.True(BuiltInModel.IsInstalled);
        Assert.Equal(0, setup.Server.Sent);
    }

    [Fact]
    public async Task Explain_uses_the_built_in_model_or_says_to_install_it()
    {
        using var setup = new Setup();
        var group = new FailureGroup { Count = 3, Step = "Cases", Where = "request 5 GET /a.asp", Cause = "the server failed (500)", Whose = "the server", Example = "Request 5 (GET /a.asp): answered 500" };
        var builtIn = new LocalAiSettings { Mode = LocalAiMode.LinkingAndExplanations, Source = ModelSource.BuiltIn };
        var notYet = await LocalLanguageModel.ExplainAsync(group, builtIn);
        Assert.False(notYet.Ok);
        Assert.Contains("not installed", notYet.Text);
        await BuiltInModel.InstallAsync();
        string? asked = null;
        BuiltInEngine.Override = (system, user, _) => { asked = user; return Task.FromResult("Message: none\nWhy: the server failed.\nTry: look in its log."); };
        var answer = await LocalLanguageModel.ExplainAsync(group, builtIn);
        Assert.True(answer.Ok);
        Assert.StartsWith("Message: none", answer.Text);
        Assert.Contains("Finding of the rules: the server failed (500)", asked);
        BuiltInEngine.Override = (_, _, _) => throw new InvalidOperationException("model file broken");
        var broken = await LocalLanguageModel.ExplainAsync(group, builtIn);
        Assert.False(broken.Ok);
        Assert.Contains("could not run: model file broken", broken.Text);
    }

    [Fact]
    public void The_model_goes_beside_Instances_in_the_app_folder_or_the_user_folder_when_that_cannot_be_written()
    {
        using var setup = new Setup();
        var app = setup.Dir.Combine("TestTool"); Directory.CreateDirectory(Path.Combine(app, "Instances"));
        BuiltInModel.UserFolder = setup.Dir.Combine("user-models");
        BuiltInModel.UseAppRoot(app);
        Assert.Equal(Path.Combine(app, "Models", "phi-4-mini"), BuiltInModel.Folder);
        Assert.False(BuiltInModel.FellBack);
        Assert.False(Directory.Exists(Path.Combine(app, "Models")));   // made only on Install
        var file = setup.Dir.Combine("not-a-folder.txt"); File.WriteAllText(file, "x");
        BuiltInModel.UseAppRoot(file);   // cannot be written to
        Assert.Equal(BuiltInModel.UserFolder, BuiltInModel.Folder);
        Assert.True(BuiltInModel.FellBack);
        BuiltInModel.UseAppRoot(null);
        Assert.Equal(BuiltInModel.UserFolder, BuiltInModel.Folder);
    }

    [Fact]
    public async Task An_install_in_the_user_folder_is_moved_beside_Instances_without_a_new_download()
    {
        using var setup = new Setup();
        BuiltInModel.UserFolder = setup.Dir.Combine("user-models");
        BuiltInModel.Folder = BuiltInModel.UserFolder;
        await BuiltInModel.InstallAsync();
        var sent = setup.Server.Sent;
        var app = setup.Dir.Combine("TestTool"); Directory.CreateDirectory(app);
        BuiltInModel.UseAppRoot(app);
        Assert.False(BuiltInModel.IsInstalled);
        Assert.True(BuiltInModel.HasOldInstall);
        await BuiltInModel.MoveOldInstallAsync();
        Assert.True(BuiltInModel.IsInstalled);
        Assert.False(BuiltInModel.HasOldInstall);
        Assert.False(Directory.Exists(BuiltInModel.UserFolder));
        Assert.Equal(sent, setup.Server.Sent);
    }

    [Fact]
    public void Sizes_are_shown_in_the_same_units_as_the_download()
    {
        Assert.Matches("^4[.,]9 GB$", BuiltInModel.Size(4_939_000_000));
        Assert.Matches("^52 MB$", BuiltInModel.Size(52_118_230));
    }

    [Fact]
    public void The_prompt_is_Phi_4_mini_s_chat_format()
        => Assert.Equal("<|system|>S<|end|><|user|>U<|end|><|assistant|>", BuiltInEngine.Prompt("S", "U"));

    /// <summary>
    /// The real model, only where its files are (PHI4_DIR, e.g. a folder with the published files): installs from that folder (so the published
    /// checksums are checked for real) and explains a real failure. Takes about a minute on two cores.
    /// </summary>
    [Fact]
    public async Task The_real_Phi_4_mini_explains_a_Swedish_failure()
    {
        if (Environment.GetEnvironmentVariable("PHI4_DIR") is not { Length: > 0 } source || !Directory.Exists(source)) return;
        var folder = BuiltInModel.Folder;
        using var dir = new TempDir();
        BuiltInModel.Folder = dir.Combine("phi");
        try
        {
            await BuiltInModel.InstallFromFolderAsync(source);
            Assert.True(BuiltInModel.IsInstalled);
            var cmp = dir.Combine("cmp.html");
            File.WriteAllText(cmp, "<table><tr class=d><td>Underärendet är sparat</td><td>Felaktigt kontrollnummer för överordnat ärende</td></tr></table>");
            var group = new FailureGroup
            {
                Count = 170, Step = "Cases", Where = "request 52 POST /ASP/SaveSubCase.asp", Whose = "your test", Comparison = cmp,
                Cause = "a save the server did not take: the browser was sent on to the next page, the users stayed on the form",
                Example = "Request 52 (POST /ASP/SaveSubCase.asp): the server did not accept what was sent",
            };
            var answer = await LocalLanguageModel.ExplainAsync(group, new LocalAiSettings { Mode = LocalAiMode.LinkingAndExplanations, Source = ModelSource.BuiltIn });
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "phi4-answer.txt"), answer.Text);
            Assert.True(answer.Ok, answer.Text);
            Assert.Contains("Why:", answer.Text);
            Assert.StartsWith("The users' page said: \"Felaktigt kontrollnummer", answer.Text);
            Assert.Matches(new System.Text.RegularExpressions.Regex("kontrollnummer|control number|reference number", System.Text.RegularExpressions.RegexOptions.IgnoreCase), answer.Text[answer.Text.IndexOf("Why:", StringComparison.Ordinal)..]);
        }
        finally { BuiltInEngine.Unload(); BuiltInModel.Folder = folder; }
    }

    private sealed class SyncProgress(Action<InstallProgress> report) : IProgress<InstallProgress>
    {
        public void Report(InstallProgress value) => report(value);
    }
}
