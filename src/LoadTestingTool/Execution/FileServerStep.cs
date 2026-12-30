using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentFTP;
using LoadTestingTool.Domain;

namespace LoadTestingTool.Execution;

/// <summary>The FileServer step: puts files on an SFTP or FTP server or in a shared folder, waits for them, fetches, reads, lists, moves and deletes them.</summary>
public sealed class FileServerStepExecutor : IStepExecutor
{
    public static readonly string[] Kinds = ["SFTP", "FTP", "FTPS", "FTPS implicit", "Folder"];
    public static readonly string[] Actions = ["upload", "download", "read", "wait", "list", "move", "delete"];
    private const int MaxText = 20_000_000;
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public StepType StepType => StepType.FileServer;

    public static string? KindOf(string kind) => Kinds.FirstOrDefault(k => k.Equals(kind.Trim(), StringComparison.OrdinalIgnoreCase)) ?? (kind.Trim().Length == 0 ? "SFTP" : null);
    public static string? ActionOf(string action) => Actions.FirstOrDefault(a => a.Equals(action.Trim(), StringComparison.OrdinalIgnoreCase)) ?? (action.Trim().Length == 0 ? "wait" : null);

    public async Task<StepResult> ExecuteAsync(StepExecutionRequest request)
    {
        var started = Stopwatch.GetTimestamp();
        var result = new StepResult { StepType = StepType, StepName = request.Step.StepName };
        try { await RunAsync(request, result); result.Succeeded = true; }
        catch (OperationCanceledException) when (request.Stopped) { throw; }
        catch (Exception ex) { result.ErrorMessage = ex is OperationCanceledException ? "The step's time limit (timeout) was over before the server was ready." : ex.Message; }
        result.DurationMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return result;
    }

    private static async Task RunAsync(StepExecutionRequest request, StepResult result)
    {
        var o = StepConfig.Read<FileServerStepOptions>(request.Step);
        var token = request.CancellationToken;
        string R(string? text) => request.Context.Resolve(text ?? string.Empty);
        var kind = KindOf(R(o.Kind)) ?? throw new InvalidDataException($"Unknown Kind '{o.Kind}'. Use {string.Join(", ", Kinds)}.");
        var action = ActionOf(R(o.Action)) ?? throw new InvalidDataException($"Unknown Action '{o.Action}'. Use {string.Join(", ", Actions)}.");
        var host = R(o.Server).Trim();
        if (host.Length == 0) throw new InvalidDataException(kind == "Folder" ? "The step has no folder: give Server, for example \\\\server\\share\\drop." : "The step has no server: give Server, for example sftp.example.com.");
        var path = R(o.Path).Trim().Replace('\\', '/');
        if (path.Length == 0 && action != "list" && action != "upload") throw new InvalidDataException($"The step has no file: give the path on the server, for example out/order_*.xml.");
        result.LogMethod = $"{kind.ToUpperInvariant()} {action.ToUpperInvariant()}";
        result.LogDetails["server"] = host; result.LogDetails["path"] = path;
        result.RequestText = JsonSerializer.Serialize(new { kind, server = host, action, path }, Readable);

        await using var server = await ConnectAsync(kind, host, o, R, request.WorkspaceRoot, result, token);
        if (action == "upload") { await UploadAsync(server, path, o, R, request, result); return; }
        if (path.Length == 0) path = "*"; else if (action == "list" && path.EndsWith('/')) path += "*";
        var (folder, pattern) = ServerPath.Split(path);

        async Task<List<ServerFile>> FindAsync() => (await server.ListAsync(folder, token)).Where(f => ServerPath.HasWildcard(pattern) ? ServerPath.Fits(f.Name, pattern) : f.Name == pattern || kind == "Folder" && f.Name.Equals(pattern, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.Modified ?? DateTime.MinValue).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();

        if (action == "list")
        {
            var all = await FindAsync();
            result.ResponseText = new JsonObject { ["count"] = all.Count, ["files"] = new JsonArray(all.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Select(f => (JsonNode)Describe(f)).ToArray()) }.ToJsonString(Readable);
            return;
        }
        var file = await WaitAsync(FindAsync, folder, pattern, action == "delete" ? 0 : Math.Max(0, o.WaitSeconds), server, token);
        if (action == "delete")
        {
            var gone = await FindAsync();   // every file that fits; none is fine: it is a clean-up
            foreach (var f in gone) await server.DeleteAsync(f.Path, token);
            result.ResponseText = new JsonObject { ["deleted"] = gone.Count, ["files"] = new JsonArray(gone.Select(f => (JsonNode)Describe(f)).ToArray()) }.ToJsonString(Readable);
            return;
        }
        if (file is null)
        {
            var others = await server.ListAsync(folder, token);
            throw new FileNotFoundException($"No file {path} on the server{(o.WaitSeconds > 0 ? $" within {o.WaitSeconds} s" : string.Empty)}." + (others.Count == 0 ? $" The folder '{folder}' is empty or not there." : $" In the folder '{folder}': {string.Join(", ", others.OrderByDescending(f => f.Modified).Take(5).Select(f => f.Name))}{(others.Count > 5 ? $" and {others.Count - 5} more" : string.Empty)}."));
        }
        var answer = Describe(file);
        switch (action)
        {
            case "download":
                var local = R(o.Local).Trim();
                if (local.Length == 0) local = "Files/";
                if (local.EndsWith('/') || local.EndsWith('\\')) local += file.Name;
                var target = WorkspaceGuard.Resolve(request.WorkspaceRoot, local);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await using (var stream = File.Create(target)) await server.DownloadAsync(file.Path, stream, token);
                answer["local"] = Path.GetRelativePath(request.WorkspaceRoot, target).Replace('\\', '/');
                break;
            case "read":
                if (file.Size > MaxText) throw new InvalidDataException($"The file {file.Name} has {file.Size} bytes, too many to read as text. Use download.");
                using (var memory = new MemoryStream())
                {
                    await server.DownloadAsync(file.Path, memory, token);
                    memory.Position = 0;
                    using var reader = new StreamReader(memory, FileEncodings.Get(R(o.TextEncoding)) ?? new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
                    var text = await reader.ReadToEndAsync(token);
                    answer["text"] = text;
                    if (text.TrimStart().StartsWith('{') || text.TrimStart().StartsWith('[')) try { answer["json"] = JsonNode.Parse(text); } catch (JsonException) { }
                }
                break;
            case "move":
                var to = R(o.MoveTo).Trim().Replace('\\', '/');
                if (to.Length == 0) throw new InvalidDataException("The action move needs 'Move to': a folder (done/) or a new path (done/order.xml).");
                if (to.EndsWith('/')) to += file.Name;
                await server.MakeFolderAsync(ServerPath.Split(to).Folder, token);
                await server.MoveAsync(file.Path, to, token);
                answer["path"] = to; answer["name"] = ServerPath.Split(to).Name;
                break;
        }
        if (action is "download" or "read" && IsYes(R(o.DeleteAfter))) { await server.DeleteAsync(file.Path, token); answer["deleted"] = true; }
        result.ResponseText = answer.ToJsonString(Readable);
    }

    private static bool IsYes(string text) => text.Trim().ToLowerInvariant() is "yes" or "true" or "1";

    private static async Task<IFileServer> ConnectAsync(string kind, string host, FileServerStepOptions o, Func<string?, string> resolve, string root, StepResult result, CancellationToken token)
    {
        if (kind == "Folder")
        {
            var folder = Path.GetFullPath(Path.Combine(root, host));
            return Directory.Exists(folder) ? new FolderServer(folder) : throw new DirectoryNotFoundException($"The folder {folder} is not there, or you have no right to open it.");
        }
        var password = resolve(o.Password);
        if (SecretProtector.IsProtected(password)) password = new SecretProtector().Unprotect(password);
        Secrets.Register(password, "password of a FileServer step");
        var user = resolve(o.User).Trim();
        // host:2222 and sftp://host are understood too
        var address = System.Text.RegularExpressions.Regex.Match(host, @"^(?:\w+://)?(?<host>\[[^\]]+\]|[^:/]+)(?::(?<port>\d+))?/?$");
        if (!address.Success) throw new InvalidDataException($"'{host}' is not a server name. Write only the name, for example sftp.example.com; the folder goes in Path.");
        var name = address.Groups["host"].Value;
        var port = o.Port > 0 ? o.Port : address.Groups["port"].Success ? int.Parse(address.Groups["port"].Value) : kind switch { "SFTP" => 22, "FTPS implicit" => 990, _ => 21 };
        result.LogDetails["user"] = user;
        if (kind == "SFTP")
        {
            var key = resolve(o.PrivateKey).Trim();
            if (user.Length == 0) throw new InvalidDataException("SFTP needs a User.");
            var (server, hostKey) = await SftpServer.ConnectAsync(name, port, user, password, key.Length > 0 ? Path.GetFullPath(Path.Combine(root, key)) : string.Empty, resolve(o.HostKey).Trim(), token);
            result.LogDetails["host key"] = hostKey;
            return server;
        }
        return await FtpServer.ConnectAsync(name, port, user, password, kind switch { "FTPS" => FtpEncryptionMode.Explicit, "FTPS implicit" => FtpEncryptionMode.Implicit, _ => FtpEncryptionMode.None }, resolve(o.Certificate).Trim().Equals("any", StringComparison.OrdinalIgnoreCase), token);
    }

    private static async Task UploadAsync(IFileServer server, string path, FileServerStepOptions o, Func<string?, string> resolve, StepExecutionRequest request, StepResult result)
    {
        var local = resolve(o.Local).Trim();
        Stream content;
        if (local.Length > 0)
        {
            var source = FileTokens.Find(request.WorkspaceRoot, local) ?? throw new FileNotFoundException($"The file to upload, '{local}', was not found in the suite's Files folder or at that path.");
            content = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (path.Length == 0 || path.EndsWith('/')) path += Path.GetFileName(source);
        }
        else
        {
            if (string.IsNullOrEmpty(request.TemplateText)) throw new InvalidDataException("There is nothing to upload: give a Local file, or write the content of the file as the Template.");
            if (path.Length == 0 || path.EndsWith('/')) throw new InvalidDataException("Give the path of the file on the server with its name, for example in/order.xml.");
            content = new MemoryStream((FileEncodings.Get(resolve(o.TextEncoding)) ?? new UTF8Encoding(false)) is var encoding ? [.. encoding.GetPreamble(), .. encoding.GetBytes(request.TemplateText)] : []);
        }
        var (folder, name) = ServerPath.Split(path);
        if (ServerPath.HasWildcard(name)) throw new InvalidDataException("An uploaded file needs a whole name, without * or ?.");
        await using (content)
        {
            var size = content.Length;
            if (IsYes(resolve(o.MakeFolder))) await server.MakeFolderAsync(folder, request.CancellationToken);
            // under another name first: a program that watches the folder never sees half a file
            var direct = !IsYes(resolve(o.SafeName));
            var first = direct ? path : ServerPath.Join(folder, name + ".part");
            await server.UploadAsync(content, first, request.CancellationToken);
            if (!direct) await server.MoveAsync(first, path, request.CancellationToken);
            result.LogBody = local.Length > 0 ? $"[file {local}, {size} bytes]" : request.TemplateText;
            result.ResponseText = new JsonObject { ["path"] = path, ["name"] = name, ["size"] = size }.ToJsonString(Readable);
        }
    }

    /// <summary>The newest file that fits, once it is there and no longer grows; null when it does not come in time.</summary>
    private static async Task<ServerFile?> WaitAsync(Func<Task<List<ServerFile>>> find, string folder, string pattern, int seconds, IFileServer server, CancellationToken token)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(seconds);
        while (true)
        {
            var found = (await find()).FirstOrDefault();
            if (found is not null)
            {
                if (seconds == 0) return found;
                while (true)   // somebody may still be writing it
                {
                    await Task.Delay(1000, token);
                    var again = (await find()).FirstOrDefault(f => f.Path == found.Path);
                    if (again is null) { found = null; break; }
                    if (again.Size == found.Size && again.Modified == found.Modified) return again;
                    found = again;
                    if (DateTimeOffset.UtcNow >= deadline) throw new TimeoutException($"The file {found.Name} is still growing after {seconds} s ({found.Size} bytes).");
                }
            }
            if (DateTimeOffset.UtcNow >= deadline) return null;
            await Task.Delay(1000, token);
        }
    }

    private static JsonObject Describe(ServerFile f) => new() { ["name"] = f.Name, ["path"] = f.Path, ["size"] = f.Size, ["modified"] = f.Modified?.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture) };
}
