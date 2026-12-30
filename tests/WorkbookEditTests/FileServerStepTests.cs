using System.Text.Json;
using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

/// <summary>The FileServer step. A folder always; SFTP, FTP and FTPS when OTE_TEST_FILESERVERS=1 (tests/fileservers.py is running: user u, password p;w).</summary>
public class FileServerStepTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fileserver-").FullName;
    public FileServerStepTests() { Directory.CreateDirectory(Path.Combine(_root, "Files")); File.WriteAllText(Path.Combine(_root, "Files", "letter.txt"), "Hej å"); }
    public void Dispose() => Directory.Delete(_root, true);

    private async Task<StepResult> Run(Dictionary<string, object> server, object config, string template = "")
    {
        var all = new Dictionary<string, object?>(server.ToDictionary(p => p.Key, p => (object?)p.Value));
        foreach (var p in JsonSerializer.SerializeToElement(config).EnumerateObject()) all[p.Name] = p.Value;
        return await new FileServerStepExecutor().ExecuteAsync(new StepExecutionRequest { Step = new RequestStep { StepName = "Get", StepType = StepType.FileServer, StepConfig = JsonSerializer.Serialize(all) }, Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = _root, TemplateText = template, CancellationToken = CancellationToken.None });
    }
    private static JsonElement Json(StepResult r) { Assert.True(r.Succeeded, r.ErrorMessage); return JsonDocument.Parse(r.ResponseText).RootElement; }

    public static TheoryData<string, int> Servers()
    {
        var data = new TheoryData<string, int> { { "Folder", 0 } };
        if (Environment.GetEnvironmentVariable("OTE_TEST_FILESERVERS") == "1") { data.Add("SFTP", 2222); data.Add("FTP", 2121); data.Add("FTPS", 2122); }
        return data;
    }
    private Dictionary<string, object> Server(string kind, int port)
    {
        if (kind == "Folder") { Directory.CreateDirectory(Path.Combine(_root, "drop")); return new() { ["Kind"] = kind, ["Server"] = Path.Combine(_root, "drop") }; }
        return new() { ["Kind"] = kind, ["Server"] = "127.0.0.1", ["Port"] = port, ["User"] = "u", ["Password"] = "p;w", ["Certificate"] = "any" };
    }

    [Theory]
    [MemberData(nameof(Servers))]
    public async Task Every_kind_of_server_does_every_action(string kind, int port)
    {
        var s = Server(kind, port);
        var box = "t" + Guid.NewGuid().ToString("N")[..8];
        Assert.Equal(0, Json(await Run(s, new { Action = "delete", Path = $"{box}/in/*" })).GetProperty("deleted").GetInt32());     // nothing there yet: fine
        Assert.False((await Run(s, new { Action = "upload", Path = $"{box}/in/a.json" }, "{}")).Succeeded);                         // no folder, and not asked to make it
        var up = Json(await Run(s, new { Action = "upload", Path = $"{box}/in/a_1.json", MakeFolder = "yes", SafeName = "yes" }, "{\"order\":17,\"name\":\"Åsa\"}"));
        Assert.Equal("a_1.json", up.GetProperty("name").GetString());
        Json(await Run(s, new { Action = "upload", Path = $"{box}/in/", Local = "letter.txt" }));
        Json(await Run(s, new { Action = "upload", Path = $"{box}/in/a_1.json", SafeName = "yes" }, "{\"order\":18,\"name\":\"Åsa\"}"));  // over the first one
        var list = Json(await Run(s, new { Action = "list", Path = $"{box}/in/" }));
        Assert.Equal(["a_1.json", "letter.txt"], list.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("name").GetString()));
        var read = Json(await Run(s, new { Action = "read", Path = $"{box}/in/A_*.json", WaitSeconds = 5 }));
        Assert.Equal(18, read.GetProperty("json").GetProperty("order").GetInt32()); Assert.Equal("Åsa", read.GetProperty("json").GetProperty("name").GetString());
        var got = Json(await Run(s, new { Action = "download", Path = $"{box}/in/letter.txt", Local = "Files/back/", DeleteAfter = "yes", WaitSeconds = 0 }));
        Assert.Equal("Files/back/letter.txt", got.GetProperty("local").GetString()); Assert.Equal("Hej å", File.ReadAllText(Path.Combine(_root, "Files", "back", "letter.txt")));
        Assert.Equal($"{box}/done/a_1.json", Json(await Run(s, new { Action = "move", Path = $"{box}/in/a_?.json", MoveTo = $"{box}/done/", WaitSeconds = 0 })).GetProperty("path").GetString());
        Assert.Equal(0, Json(await Run(s, new { Action = "list", Path = $"{box}/in/*" })).GetProperty("count").GetInt32());

        var late = Task.Run(async () => { await Task.Delay(1500); return await Run(s, new { Action = "upload", Path = $"{box}/in/late.txt" }, "now"); });
        Assert.Equal(3, Json(await Run(s, new { Path = $"{box}/in/late*", WaitSeconds = 15 })).GetProperty("size").GetInt32());
        Json(await late);
        var missing = await Run(s, new { Action = "read", Path = $"{box}/in/none.txt", WaitSeconds = 1 });
        Assert.Contains("within 1 s", missing.ErrorMessage); Assert.Contains("late.txt", missing.ErrorMessage);
        Json(await Run(s, new { Action = "delete", Path = $"{box}/in/*" })); Json(await Run(s, new { Action = "delete", Path = $"{box}/done/*" }));
    }

    [Fact]
    public async Task What_is_wrong_is_said_in_words()
    {
        var s = Server("Folder", 0);
        Assert.Contains("outside the folder", (await Run(s, new { Action = "read", Path = "../Files/letter.txt", WaitSeconds = 0 })).ErrorMessage);
        Assert.Contains("nothing to upload", (await Run(s, new { Action = "upload", Path = "x.txt" })).ErrorMessage);
        Assert.Contains("Unknown Action 'fetch'", (await Run(s, new { Action = "fetch", Path = "x" })).ErrorMessage);
        Assert.Contains("is not there", (await Run(new() { ["Kind"] = "Folder", ["Server"] = "/no/such/folder" }, new { Path = "x" })).ErrorMessage);
        Assert.Contains("needs a password", (await Run(new() { ["Server"] = "127.0.0.1", ["User"] = "u" }, new { Path = "x" })).ErrorMessage);
        Assert.Contains("No SFTP connection to 127.0.0.1:1", (await Run(new() { ["Server"] = "sftp://127.0.0.1:1", ["User"] = "u", ["Password"] = "x" }, new { Path = "x" })).ErrorMessage);
        Assert.Contains("No FTP connection to 127.0.0.1:1", (await Run(new() { ["Kind"] = "FTP", ["Server"] = "127.0.0.1:1", ["User"] = "u", ["Password"] = "x" }, new { Path = "x" })).ErrorMessage);
    }

    [Fact]
    public async Task Sign_in_keys_and_certificates_are_checked()
    {
        if (Environment.GetEnvironmentVariable("OTE_TEST_FILESERVERS") != "1") return;
        var sftp = Server("SFTP", 2222);
        var first = await Run(sftp, new { Action = "list", Path = "" });
        Json(first); var key = first.LogDetails["host key"]; Assert.StartsWith("SHA256:", key);
        Json(await Run(sftp, new { Action = "list", HostKey = key }));
        Assert.Contains("another host key", (await Run(sftp, new { Action = "list", HostKey = "SHA256:abc" })).ErrorMessage);
        Assert.Contains("refused the sign-in of 'u'", (await Run(sftp, new { Action = "list", Password = "wrong" })).ErrorMessage);
        sftp.Remove("Password");
        Json(await Run(sftp, new { Action = "list", PrivateKey = "/tmp/ote-fileservers/client_key" }));
        Assert.Contains("refused the sign-in", (await Run(Server("FTP", 2121), new { Action = "list", Password = "wrong" })).ErrorMessage);
        var untrusted = (await Run(Server("FTPS", 2122), new { Action = "list", Certificate = "trusted" })).ErrorMessage;
        Assert.True(untrusted.Contains("not trusted"), untrusted);
    }
}
