using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.ML.OnnxRuntimeGenAI;

namespace LoadTestingTool.Execution.LocalAi;

/// <summary>One file of the built-in model, with its size and (for the large files) its SHA-256 as published.</summary>
public sealed record ModelFile(string Name, long Size, string Sha256);

/// <summary>How far an install is: bytes done of all, and the file being fetched or checked.</summary>
public sealed record InstallProgress(long Done, long Total, string File, string Stage);

/// <summary>
/// The language model built into the app: Microsoft Phi-4-mini-instruct (MIT license) as ONNX, int4 for the CPU, run with ONNX Runtime GenAI inside
/// the program, so no separate program is needed. Install downloads it once (about 4.9 GB) from Hugging Face, pinned to one published version and
/// checked file by file (size and SHA-256); a stopped download goes on where it stopped. Install from a folder copies it from a folder for PCs
/// without internet. Uninstall deletes it. It lives in Models\ in the app's folder, beside Instances (see <see cref="Folder"/>).
/// Only the model is downloaded; the pages of a run are never sent anywhere.
/// </summary>
public static class BuiltInModel
{
    public const string DisplayName = "Phi-4-mini (Microsoft, MIT license)";

    /// <summary>The published version the checksums belong to.</summary>
    public const string Revision = "fc04c8f93df696602fd9f300a30d1bf2e3081347";

    public static string BaseUrl { get; set; } = $"https://huggingface.co/microsoft/Phi-4-mini-instruct-onnx/resolve/{Revision}/cpu_and_mobile/cpu-int4-rtn-block-32-acc-level-4";

    /// <summary>The user folder: where it goes when the app's folder cannot be written to, and where versions before 2026-12-19 put it.</summary>
    public static string UserFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TSLoadTestingTool", "Models", "phi-4-mini");

    private static string? _folder;

    /// <summary>
    /// Where the model is: <c>Models\phi-4-mini</c> in the app's folder (beside Instances and appsettings.json, kept by publish.ps1 like Instances),
    /// or the user folder when the app's folder cannot be written to.
    /// </summary>
    public static string Folder
    {
        get => _folder ??= Choose(AppRoot());
        set { _folder = value; FellBack = false; }
    }

    /// <summary>True when the app's folder could not be written to and the user folder is used instead.</summary>
    public static bool FellBack { get; private set; }

    /// <summary>Uses <c>Models\phi-4-mini</c> under this app folder (the UI passes the folder of the central appsettings.json).</summary>
    public static void UseAppRoot(string? root) => _folder = Choose(root);

    private static string Choose(string? root)
    {
        FellBack = false;
        if (root is null) return UserFolder;
        var models = Path.Combine(root, "Models");
        if (CanWrite(Directory.Exists(models) ? models : root)) return Path.Combine(models, "phi-4-mini");   // Models\ itself is made only on Install
        FellBack = true;
        return UserFolder;
    }

    /// <summary>The app's folder: the first of the program's folder and its parents that holds appsettings.json and an Instances folder (the publish layout).</summary>
    internal static string? AppRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 4 && dir is not null; i++, dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "appsettings.json")) && (Directory.Exists(Path.Combine(dir.FullName, LoadTestingTool.Editing.SuiteNames.Root)) || Directory.Exists(Path.Combine(dir.FullName, LoadTestingTool.Editing.SuiteNames.OldRoot)))) return dir.FullName;
        return null;
    }

    private static bool CanWrite(string folder)
    {
        try
        {
            var probe = Path.Combine(folder, ".write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return false; }
    }

    /// <summary>An install in the user folder from before, while the app's folder has none: Move it there (no second download).</summary>
    public static bool HasOldInstall =>
        !Path.GetFullPath(UserFolder).Equals(Path.GetFullPath(Folder), StringComparison.OrdinalIgnoreCase) && !IsInstalled && IsInstalledIn(UserFolder);

    /// <summary>Moves the install from the user folder to <see cref="Folder"/>: a rename on the same disk, else a checked copy; then the old one is deleted.</summary>
    public static async Task MoveOldInstallAsync(IProgress<InstallProgress>? progress = null, CancellationToken cancel = default)
    {
        if (!HasOldInstall) return;
        var target = Folder;
        if (Path.GetPathRoot(Path.GetFullPath(UserFolder))!.Equals(Path.GetPathRoot(Path.GetFullPath(target)), StringComparison.OrdinalIgnoreCase))
        {
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);   // a half-done download there: the moved one replaces it
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Directory.Move(UserFolder, target);
            progress?.Report(new(TotalBytes, TotalBytes, string.Empty, "Installed"));
            return;
        }
        await InstallFromFolderAsync(UserFolder, progress, cancel).ConfigureAwait(false);
        Directory.Delete(UserFolder, recursive: true);
    }

    public static IReadOnlyList<ModelFile> Files { get; set; } =
    [
        new("added_tokens.json", 249, "d4f2aceb0f20b71dd1f4bcc7e052e4412946bf281840b8f83d39f259571af486"),
        new("config.json", 2504, "ac65d86061d3d0d704ee2511fd0eb8713ef19eb6eedba17c3080a4165d5b933b"),
        new("genai_config.json", 1520, "0fcfa1e663f2bc867f8dc62fae65dd0924f0a4d68b43d1234df742dd19171470"),
        new("merges.txt", 2418348, ""),
        new("special_tokens_map.json", 587, "aff38493227d813e29fcf8406e8e90062f1f031aa47d589325e9c31d89ac7cc3"),
        new("tokenizer.json", 15524095, "382cc235b56c725945e149cc25f191da667c836655efd0857b004320e90e91ea"),
        new("tokenizer_config.json", 2960, "c565326a315fbe62cda093a59d298828c8f3f823122661325f41f3ba577a7dec"),
        new("vocab.json", 3910310, "6cb65a857824fa6615bb1782d95d882617a8bbce1da0317118586b36f39e98bd"),
        new("model.onnx", 52118230, "701aa5d185b6a782bc27104a990dd5b634fa507840b7c42f7ee6f1fb812d0b83"),
        new("model.onnx.data", 4856573952, "cb0267fa60befa1a4ade8c98b6d32a3d67f51abbd307c7f793f132e8d9092131"),
    ];

    public static long TotalBytes => Files.Sum(f => f.Size);

    private static string Marker => Path.Combine(Folder, "installed.json");

    /// <summary>Installed: every file there with its size, and the marker the install writes when all files were checked.</summary>
    public static bool IsInstalled => IsInstalledIn(Folder);

    private static bool IsInstalledIn(string folder) =>
        File.Exists(Path.Combine(folder, "installed.json")) && Files.All(f => new FileInfo(Path.Combine(folder, f.Name)) is { Exists: true } info && info.Length == f.Size);

    /// <summary>What the model's folder takes on disk now (also a half-done download).</summary>
    public static long SizeOnDisk()
    {
        try { return Directory.Exists(Folder) ? new DirectoryInfo(Folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>In decimal units, as the download is announced (4,939 MB = 4.9 GB).</summary>
    public static string Size(long bytes) => bytes >= 1_000_000_000 ? $"{bytes / 1e9:0.0} GB" : bytes >= 1_000_000 ? $"{bytes / 1e6:0} MB" : $"{bytes / 1e3:0} KB";

    /// <summary>Downloads the model (or what is missing of it), checks each file and marks it installed. Throws with a message for the person when it cannot.</summary>
    public static async Task InstallAsync(IProgress<InstallProgress>? progress = null, CancellationToken cancel = default, HttpMessageHandler? handler = null)
    {
        Directory.CreateDirectory(Folder);
        var missing = Files.Sum(f => f.Size - Math.Min(f.Size, Have(f)));
        var free = FreeSpace(Folder);
        if (free >= 0 && free < missing + (200L << 20))
            throw new IOException($"Not enough free disk space: the model needs {Size(missing)} more, the disk has {Size(free)} free ({Path.GetPathRoot(Folder)}).");
        // the download goes through the PC's normal proxy: only the model comes in, nothing of the runs goes out
        using var client = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        client.Timeout = Timeout.InfiniteTimeSpan;
        client.DefaultRequestHeaders.UserAgent.ParseAdd("TSLoadTestingTool");
        long done = Files.Sum(f => Math.Min(f.Size, Have(f)));
        foreach (var file in Files)
        {
            var target = Path.Combine(Folder, file.Name);
            if (new FileInfo(target) is { Exists: true } ready && ready.Length == file.Size) continue;
            var part = target + ".part";
            var have = File.Exists(part) ? new FileInfo(part).Length : 0;
            if (have > file.Size) { File.Delete(part); have = 0; }
            if (have < file.Size || !File.Exists(part))
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl.TrimEnd('/') + "/" + file.Name);
                if (have > 0) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) throw new IOException($"The download of {file.Name} was refused ({(int)response.StatusCode}). Try again later, or use Install from a folder.");
                if (have > 0 && response.StatusCode != System.Net.HttpStatusCode.PartialContent) { done -= have; have = 0; }   // the server sends it all again
                await using (var source = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false))
                await using (var output = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                {
                    var buffer = new byte[1 << 20];
                    int read;
                    var last = DateTime.MinValue;
                    while ((read = await source.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
                        done += read; have += read;
                        if (DateTime.UtcNow - last > TimeSpan.FromMilliseconds(250)) { last = DateTime.UtcNow; progress?.Report(new(done, TotalBytes, file.Name, "Downloading")); }
                    }
                }
            }
            progress?.Report(new(done, TotalBytes, file.Name, "Checking"));
            await CheckAsync(part, file, cancel).ConfigureAwait(false);
            File.Move(part, target, overwrite: true);
        }
        WriteMarker("download");
        progress?.Report(new(TotalBytes, TotalBytes, string.Empty, "Installed"));
    }

    /// <summary>Copies the model from a folder (a PC without internet: download the files on another PC, or copy this folder from a PC that has it).</summary>
    public static async Task InstallFromFolderAsync(string source, IProgress<InstallProgress>? progress = null, CancellationToken cancel = default)
    {
        var absent = Files.Where(f => !File.Exists(Path.Combine(source, f.Name))).Select(f => f.Name).ToList();
        if (absent.Count > 0) throw new IOException($"The folder does not have the model's files: {string.Join(", ", absent)} missing. It needs the files of Phi-4-mini-instruct-onnx, cpu-int4-rtn-block-32-acc-level-4.");
        Directory.CreateDirectory(Folder);
        long done = 0;
        foreach (var file in Files)
        {
            var from = Path.Combine(source, file.Name);
            var target = Path.Combine(Folder, file.Name);
            if (new FileInfo(from).Length != file.Size) throw new IOException($"{file.Name} in the folder has another size than the model's ({Size(new FileInfo(from).Length)} instead of {Size(file.Size)}).");
            progress?.Report(new(done, TotalBytes, file.Name, "Checking"));
            await CheckAsync(from, file, cancel).ConfigureAwait(false);
            if (!Path.GetFullPath(from).Equals(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            {
                progress?.Report(new(done, TotalBytes, file.Name, "Copying"));
                await Task.Run(() => File.Copy(from, target + ".part", overwrite: true), cancel).ConfigureAwait(false);
                File.Move(target + ".part", target, overwrite: true);
            }
            done += file.Size;
        }
        WriteMarker("folder " + source);
        progress?.Report(new(TotalBytes, TotalBytes, string.Empty, "Installed"));
    }

    /// <summary>Deletes the model (and a half-done download). Returns what it freed.</summary>
    public static long Uninstall()
    {
        BuiltInEngine.Unload();
        var size = SizeOnDisk();
        if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
        return size;
    }

    private static long Have(ModelFile file)
    {
        var target = Path.Combine(Folder, file.Name);
        if (File.Exists(target)) return new FileInfo(target).Length;
        return File.Exists(target + ".part") ? new FileInfo(target + ".part").Length : 0;
    }

    private static async Task CheckAsync(string path, ModelFile file, CancellationToken cancel)
    {
        var length = new FileInfo(path).Length;
        if (length != file.Size) { File.Delete(path); throw new IOException($"{file.Name} came incomplete ({Size(length)} of {Size(file.Size)}); press Install again."); }
        if (file.Sha256.Length == 0) return;
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancel).ConfigureAwait(false));
        if (!hash.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            stream.Close();
            if (path.EndsWith(".part", StringComparison.Ordinal)) File.Delete(path);
            throw new IOException($"{file.Name} is not the published file (its checksum differs); it was not installed. Press Install again.");
        }
    }

    private static void WriteMarker(string from) =>
        File.WriteAllText(Marker, JsonSerializer.Serialize(new { model = DisplayName, revision = Revision, from, at = DateTime.UtcNow }, new JsonSerializerOptions { WriteIndented = true }));

    private static long FreeSpace(string folder)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return -1; }
    }
}

/// <summary>
/// Runs the built-in model inside the program with ONNX Runtime GenAI. It is loaded on the first question (some seconds, about 5 GB of memory) and kept
/// until Uninstall or the program ends; one question at a time.
/// </summary>
public static class BuiltInEngine
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Model? _model;
    private static Tokenizer? _tokenizer;

    /// <summary>For tests: answers in place of the real model.</summary>
    public static Func<string, string, CancellationToken, Task<string>>? Override { get; set; }

    public static bool Loaded => _model is not null;

    /// <summary>Phi-4-mini's chat format.</summary>
    internal static string Prompt(string system, string user) => $"<|system|>{system}<|end|><|user|>{user}<|end|><|assistant|>";

    public static async Task<string> AnswerAsync(string system, string user, int maxNewTokens = 350, CancellationToken cancel = default)
    {
        if (Override is { } fake) return await fake(system, user, cancel).ConfigureAwait(false);
        await Gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                if (_model is null)
                {
                    _model = new Model(BuiltInModel.Folder);
                    _tokenizer = new Tokenizer(_model);
                }
                using var tokens = _tokenizer!.Encode(Prompt(system, user));
                var promptLength = tokens[0].Length;
                using var parameters = new GeneratorParams(_model);
                parameters.SetSearchOption("max_length", promptLength + maxNewTokens);
                parameters.SetSearchOption("do_sample", false);
                parameters.SetSearchOption("no_repeat_ngram_size", 4);   // a small model left greedy tends to say the same sentence again
                using var generator = new Generator(_model, parameters);
                generator.AppendTokenSequences(tokens);
                using var stream = _tokenizer.CreateStream();
                var text = new StringBuilder();
                while (!generator.IsDone())
                {
                    cancel.ThrowIfCancellationRequested();
                    generator.GenerateNextToken();
                    text.Append(stream.Decode(generator.GetNextTokens()[0]));
                }
                return text.ToString().Replace("<|end|>", string.Empty).Trim();
            }, cancel).ConfigureAwait(false);
        }
        finally { Gate.Release(); }
    }

    public static void Unload()
    {
        Gate.Wait();
        try
        {
            _tokenizer?.Dispose(); _tokenizer = null;
            _model?.Dispose(); _model = null;
        }
        finally { Gate.Release(); }
    }
}
