using System.Text.RegularExpressions;
using FluentFTP;
using LoadTestingTool.Domain;
using Renci.SshNet;

namespace LoadTestingTool.Execution;

/// <summary>A file on a server: its whole path there, size in bytes and time of the last change (UTC; null when the server does not say).</summary>
public sealed record ServerFile(string Path, string Name, long Size, DateTime? Modified);

/// <summary>What the FileServer step needs of a server; SFTP, FTP(S) and a shared folder each do it their way. Paths have forward slashes.</summary>
internal interface IFileServer : IAsyncDisposable
{
    /// <summary>The files (not the folders) of a folder; an empty list when the folder is not there.</summary>
    Task<List<ServerFile>> ListAsync(string folder, CancellationToken token);
    Task UploadAsync(Stream content, string path, CancellationToken token);
    Task DownloadAsync(string path, Stream target, CancellationToken token);
    Task DeleteAsync(string path, CancellationToken token);
    Task MoveAsync(string path, string target, CancellationToken token);
    Task MakeFolderAsync(string folder, CancellationToken token);
}

internal static class ServerPath
{
    public static (string Folder, string Name) Split(string path)
    {
        path = path.Replace('\\', '/');
        var cut = path.LastIndexOf('/');
        return cut < 0 ? (".", path) : (cut == 0 ? "/" : path[..cut], path[(cut + 1)..]);
    }

    public static string Join(string folder, string name) => folder is "." or "" ? name : folder.TrimEnd('/') + "/" + name;
    public static bool HasWildcard(string name) => name.Contains('*') || name.Contains('?');

    /// <summary>Does the name fit a pattern such as order_*.xml? Upper and lower case are the same, as in Windows.</summary>
    public static bool Fits(string name, string pattern) => Regex.IsMatch(name, "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
}

/// <summary>SFTP (files over SSH), with a password, a key file or both.</summary>
internal sealed class SftpServer : IFileServer
{
    private readonly SftpClient _client;
    private SftpServer(SftpClient client) => _client = client;

    public static async Task<(SftpServer Server, string HostKey)> ConnectAsync(string host, int port, string user, string password, string keyFile, string wantedHostKey, CancellationToken token)
    {
        var ways = new List<AuthenticationMethod>();
        if (keyFile.Length > 0)
        {
            if (!File.Exists(keyFile)) throw new FileNotFoundException($"The private key file '{keyFile}' does not exist.");
            try { ways.Add(new PrivateKeyAuthenticationMethod(user, password.Length > 0 ? new PrivateKeyFile(keyFile, password) : new PrivateKeyFile(keyFile))); }
            catch (Exception ex) when (ex is Renci.SshNet.Common.SshException or InvalidOperationException) { throw new InvalidDataException($"The private key file '{keyFile}' could not be read: {ex.Message}"); }
        }
        if (password.Length > 0)
        {
            ways.Add(new PasswordAuthenticationMethod(user, password));
            var typed = new KeyboardInteractiveAuthenticationMethod(user);   // servers that ask "Password:" as a question
            typed.AuthenticationPrompt += (_, e) => { foreach (var prompt in e.Prompts) prompt.Response = password; };
            ways.Add(typed);
        }
        if (ways.Count == 0) throw new InvalidDataException("SFTP needs a password (Set password…) or a private key file.");
        var client = new SftpClient(new ConnectionInfo(host, port, user, [.. ways]) { Timeout = TimeSpan.FromSeconds(20) });
        string seen = string.Empty; var refused = false;
        client.HostKeyReceived += (_, e) =>
        {
            seen = "SHA256:" + e.FingerPrintSHA256;
            e.CanTrust = wantedHostKey.Length == 0 || Plain(wantedHostKey) == Plain(seen);
            refused = !e.CanTrust;
        };
        try { await client.ConnectAsync(token); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            client.Dispose();
            throw new IOException(refused ? $"The server {host} has another host key ({seen}) than the step expects ({wantedHostKey}). Either the server was changed, or it is not the right one."
                : ex is Renci.SshNet.Common.SshAuthenticationException ? $"The server {host} refused the sign-in of '{user}': {ex.Message}" : $"No SFTP connection to {host}:{port}: {ex.Message}", ex);
        }
        return (new SftpServer(client), seen);
    }

    private static string Plain(string key) => key.Trim().Replace("SHA256:", "", StringComparison.OrdinalIgnoreCase).TrimEnd('=');

    public async Task<List<ServerFile>> ListAsync(string folder, CancellationToken token)
    {
        var files = new List<ServerFile>();
        try { await foreach (var f in _client.ListDirectoryAsync(folder, token)) if (f.IsRegularFile) files.Add(new(ServerPath.Join(folder, f.Name), f.Name, f.Length, f.LastWriteTimeUtc)); }
        catch (Renci.SshNet.Common.SftpPathNotFoundException) { }
        return files;
    }
    public Task UploadAsync(Stream content, string path, CancellationToken token) => _client.UploadFileAsync(content, path, true, null, token);
    public Task DownloadAsync(string path, Stream target, CancellationToken token) => _client.DownloadFileAsync(path, target, token);
    public Task DeleteAsync(string path, CancellationToken token) => _client.DeleteFileAsync(path, token);
    public async Task MoveAsync(string path, string target, CancellationToken token)
    {
        if (await _client.ExistsAsync(target, token)) await _client.DeleteFileAsync(target, token);   // SFTP does not move over a file that is there
        await _client.RenameFileAsync(path, target, token);
    }
    public async Task MakeFolderAsync(string folder, CancellationToken token)
    {
        var path = folder.StartsWith('/') ? "/" : string.Empty;
        foreach (var part in folder.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            path = path is "" or "/" ? path + part : path + "/" + part;
            if (part != "." && !await _client.ExistsAsync(path, token)) await _client.CreateDirectoryAsync(path, token);
        }
    }
    public ValueTask DisposeAsync() { _client.Dispose(); return ValueTask.CompletedTask; }
}

/// <summary>FTP, and FTP with TLS (FTPS).</summary>
internal sealed class FtpServer : IFileServer
{
    private readonly AsyncFtpClient _client;
    private FtpServer(AsyncFtpClient client) => _client = client;

    public static async Task<FtpServer> ConnectAsync(string host, int port, string user, string password, FtpEncryptionMode encryption, bool anyCertificate, CancellationToken token)
    {
        var client = new AsyncFtpClient(host, user.Length > 0 ? user : "anonymous", user.Length > 0 ? password : "test@example.com", port, new FtpConfig
        {
            EncryptionMode = encryption, ValidateAnyCertificate = anyCertificate, ConnectTimeout = 20000, ReadTimeout = 30000, DataConnectionConnectTimeout = 20000, DataConnectionReadTimeout = 30000, RetryAttempts = 1,
        });
        try { await client.Connect(token); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            client.Dispose();
            var why = ex is FluentFTP.Exceptions.FtpAuthenticationException ? $"The server {host} refused the sign-in of '{user}': {ex.Message}"
                : Causes(ex).Any(c => c is FluentFTP.Exceptions.FtpInvalidCertificateException or System.Security.Authentication.AuthenticationException) ? $"The certificate of {host} is not trusted by this computer. For a test server, set Certificate to any."
                : $"No FTP connection to {host}:{port}: {(ex.InnerException ?? ex).Message}";
            throw new IOException(why, ex);
        }
        return new FtpServer(client);

        static IEnumerable<Exception> Causes(Exception? ex) { for (; ex is not null; ex = ex.InnerException) yield return ex; }
    }

    public async Task<List<ServerFile>> ListAsync(string folder, CancellationToken token)
    {
        try
        {
            return (await _client.GetListing(folder is "." ? string.Empty : folder, FtpListOption.Auto, token)).Where(f => f.Type == FtpObjectType.File)
                .Select(f => new ServerFile(ServerPath.Join(folder, f.Name), f.Name, f.Size, f.Modified == DateTime.MinValue ? null : f.Modified)).ToList();
        }
        catch (FluentFTP.Exceptions.FtpCommandException)
        {
            if (!await _client.DirectoryExists(folder, token)) return [];   // servers say it in different ways: 550, 501, 450 …
            throw;
        }
    }
    public async Task UploadAsync(Stream content, string path, CancellationToken token)
    {
        if (await _client.UploadStream(content, path, FtpRemoteExists.Overwrite, false, null, token) == FtpStatus.Failed) throw new IOException($"The server did not take the file {path}.");
    }
    public async Task DownloadAsync(string path, Stream target, CancellationToken token)
    {
        if (!await _client.DownloadStream(target, path, 0, null, token)) throw new IOException($"The file {path} could not be downloaded.");
    }
    public Task DeleteAsync(string path, CancellationToken token) => _client.DeleteFile(path, token);
    public async Task MoveAsync(string path, string target, CancellationToken token)
    {
        if (!await _client.MoveFile(path, target, FtpRemoteExists.Overwrite, token)) throw new IOException($"The file {path} could not be moved to {target}.");
    }
    public Task MakeFolderAsync(string folder, CancellationToken token) => folder is "." or "/" or "" ? Task.CompletedTask : _client.CreateDirectory(folder, true, token);
    public ValueTask DisposeAsync() => _client.DisposeAsync();
}

/// <summary>A shared Windows folder (\\server\share\drop) or any other folder, with the rights of the user who runs the test.</summary>
internal sealed class FolderServer(string root) : IFileServer
{
    private string Full(string path)
    {
        var full = Path.GetFullPath(Path.Combine(root, path.Replace('\\', '/').TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));
        var top = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        return full.Equals(top, StringComparison.OrdinalIgnoreCase) || full.StartsWith(top + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : throw new UnauthorizedAccessException($"'{path}' is outside the folder {root}.");
    }

    public Task<List<ServerFile>> ListAsync(string folder, CancellationToken token)
    {
        var full = Full(folder is "." ? string.Empty : folder);
        return Task.FromResult(!Directory.Exists(full) ? [] : new DirectoryInfo(full).EnumerateFiles().Select(f => new ServerFile(ServerPath.Join(folder, f.Name), f.Name, f.Length, f.LastWriteTimeUtc)).ToList());
    }
    public async Task UploadAsync(Stream content, string path, CancellationToken token) { await using var target = File.Create(Full(path)); await content.CopyToAsync(target, token); }
    public async Task DownloadAsync(string path, Stream target, CancellationToken token)
    {
        await using var source = new FileStream(Full(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        await source.CopyToAsync(target, token);
    }
    public Task DeleteAsync(string path, CancellationToken token) { File.Delete(Full(path)); return Task.CompletedTask; }
    public Task MoveAsync(string path, string target, CancellationToken token) { File.Move(Full(path), Full(target), overwrite: true); return Task.CompletedTask; }
    public Task MakeFolderAsync(string folder, CancellationToken token) { Directory.CreateDirectory(Full(folder is "." ? string.Empty : folder)); return Task.CompletedTask; }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
