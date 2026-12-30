using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace LoadTestingTool.MockServer;

/// <summary>
/// The routes of a mock server kept as a folder tree, so every payload is a real file:
/// <code>
/// routes/
///   api/orders/GET.json              → GET /api/orders            (the file is the response body; json, html, xml … sets the content type)
///   api/orders/{id}/GET.json         → GET /api/orders/{id}       (a folder {id} or _id is a path value, _any is *, _rest is **)
///   api/orders/{id}/PUT.json
///   site/GET.html                    → GET /site
///   site/GET~2.html                  → a second GET /site (tried after the first; the number only orders them)
///   site/GET.route.json              → what the file name cannot say: name, status, headers, delay, conditions, failure, sequence, state, data
///   site/_order.json                 → ["GET","GET~2"] the order of routes with the same path, when it is not the natural one
/// </code>
/// A folder is a path segment, so nested folders are sub routes, and the mock server window shows the folders as groups.
/// </summary>
public static class MockRouteFolder
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed class ResponseFile
    {
        public int? Status { get; set; }
        public string? ContentType { get; set; }
        public List<MockHeader>? Headers { get; set; }
        public int? DelayMs { get; set; }
        public int? DelayMaxMs { get; set; }
        public string? BodyFile { get; set; }
    }

    private sealed class RouteFile
    {
        public string? Name { get; set; }
        public string? Method { get; set; }
        public bool? Enabled { get; set; }
        public List<MockCondition>? Conditions { get; set; }
        public int? FailurePercent { get; set; }
        public bool? DropConnection { get; set; }
        public ResponseFile? Response { get; set; }
        public List<MockResponse>? Sequence { get; set; }
        public bool? SequenceLoop { get; set; }
        public List<MockStateChange>? SetState { get; set; }
        public MockDataAction? Data { get; set; }
        public MockPush? Push { get; set; }
    }

    // ---------------------------------------------------------------- where the routes folder of a server file is
    /// <summary>Next to the server file: "routes" for MockServer.json, otherwise "&lt;file name&gt;.routes" (several servers can share a folder).</summary>
    public static string FolderFor(string configPath)
    {
        var full = Path.GetFullPath(configPath);
        var stem = Path.GetFileNameWithoutExtension(full);
        return Path.Combine(Path.GetDirectoryName(full) ?? ".", stem.Equals("mockserver", StringComparison.OrdinalIgnoreCase) ? "routes" : stem + ".routes");
    }

    // ---------------------------------------------------------------- path <-> folders
    private const string Unsafe = "<>:\"/\\|?*%";

    private static string EncodeName(string text, bool leadingUnderscore = false)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var bad = Unsafe.Contains(c) || c < ' ' || (i == text.Length - 1 && (c == '.' || c == ' ')) || (i == 0 && c == '_' && leadingUnderscore) || (i == 0 && c == '.' && text.Length == 1);
            if (bad) foreach (var b in Encoding.UTF8.GetBytes(c.ToString())) sb.Append('%').Append(b.ToString("X2"));
            else sb.Append(c);
        }
        return sb.ToString();
    }

    private static string DecodeName(string name) => name.Contains('%') ? Uri.UnescapeDataString(name) : name;

    /// <summary>A route path as its segments: "/orders/{id}" → ["orders", "{id}"]; "/" → [].</summary>
    public static List<string> Segments(string path) => (path ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    public static string Normalize(string path) => "/" + string.Join('/', Segments(path));

    private static string SegmentToFolder(string segment) => segment switch
    {
        "*" => "_any",
        "**" => "_rest",
        _ => EncodeName(segment, leadingUnderscore: true),
    };

    private static string FolderToSegment(string folder)
    {
        if (folder == "_any") return "*";
        if (folder == "_rest") return "**";
        if (folder.Length > 1 && folder[0] == '_' && Regex.IsMatch(folder, "^_[A-Za-z][A-Za-z0-9]*$")) return "{" + folder[1..] + "}";
        return DecodeName(folder);
    }

    // ---------------------------------------------------------------- content type <-> extension
    private static readonly (string Ext, string Type)[] Types =
    [
        ("json", "application/json"), ("html", "text/html; charset=utf-8"), ("xml", "text/xml; charset=utf-8"), ("js", "application/javascript"),
        ("css", "text/css"), ("csv", "text/csv"), ("txt", "text/plain; charset=utf-8"),
    ];

    public static string ExtensionFor(string contentType)
    {
        var type = (contentType ?? "").ToLowerInvariant();
        if (type.Contains("json")) return "json";
        if (type.Contains("html")) return "html";
        if (type.Contains("xml")) return "xml";
        if (type.Contains("javascript")) return "js";
        if (type.Contains("css")) return "css";
        if (type.Contains("csv")) return "csv";
        return "txt";
    }

    private static string? TypeForExtension(string ext) => Types.FirstOrDefault(t => t.Ext == ext.ToLowerInvariant()).Type;

    // ---------------------------------------------------------------- ordering
    private static int Rank(string segment) => segment == "**" ? 3 : segment == "*" ? 2 : segment.StartsWith('{') ? 1 : 0;

    /// <summary>Routes with a fixed path come before {values}, before *, before **; a shorter path before a longer one. Routes with the same path keep their order.</summary>
    public static int ComparePaths(string a, string b)
    {
        var x = Segments(a); var y = Segments(b);
        for (var i = 0; i < Math.Min(x.Count, y.Count); i++)
        {
            var rx = Rank(x[i]); var ry = Rank(y[i]);
            if (rx != ry) return rx.CompareTo(ry);
            if (rx == 0) { var c = string.Compare(x[i], y[i], StringComparison.OrdinalIgnoreCase); if (c != 0) return c; }
        }
        return x.Count.CompareTo(y.Count);
    }

    public static void Sort(List<MockRoute> routes)
    {
        var ordered = routes.Select((r, i) => (r, i)).OrderBy(t => t.r.Path, Comparer<string>.Create(ComparePaths)).ThenBy(t => t.i).Select(t => t.r).ToList();
        routes.Clear(); routes.AddRange(ordered);
    }

    // ---------------------------------------------------------------- reading
    private static readonly Regex StemPattern = new(@"^(?<method>[A-Za-z][A-Za-z-]*)(~(?<n>\d+))?$", RegexOptions.Compiled);

    /// <summary>Every route in the folder tree (empty when the folder does not exist), ordered so that the first match is the most specific.</summary>
    public static List<MockRoute> Read(string folder)
    {
        var routes = new List<MockRoute>();
        if (!Directory.Exists(folder)) return routes;
        foreach (var directory in new[] { folder }.Concat(Directory.EnumerateDirectories(folder, "*", SearchOption.AllDirectories)).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var segments = Path.GetRelativePath(folder, directory).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Where(s => s != ".").Select(FolderToSegment).ToList();
            routes.AddRange(ReadDirectory(directory, "/" + string.Join('/', segments)));
        }
        Sort(routes);
        return routes;
    }

    private static List<MockRoute> ReadDirectory(string directory, string path)
    {
        var stems = new Dictionary<string, (string? Payload, string? Meta)>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(directory))
        {
            var name = Path.GetFileName(file);
            if (name.StartsWith('_') || name.StartsWith('.')) continue;
            if (name.EndsWith(".route.json", StringComparison.OrdinalIgnoreCase)) { var s = name[..^".route.json".Length]; stems[s] = (stems.GetValueOrDefault(s).Payload, file); continue; }
            var stem = Path.GetFileNameWithoutExtension(name);
            if (!StemPattern.IsMatch(stem) || stem != stem.ToUpperInvariant() || TypeForExtension(Path.GetExtension(name).TrimStart('.')) is null) continue;   // only GET.json, POST~2.xml … are routes
            if (stems.TryGetValue(stem, out var known) && known.Payload is not null) continue;   // one payload file per route
            stems[stem] = (file, stems.GetValueOrDefault(stem).Meta);
        }
        var order = new List<string>();
        var orderFile = Path.Combine(directory, "_order.json");
        if (File.Exists(orderFile)) { try { order = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(orderFile), Json) ?? []; } catch (JsonException) { } }
        var natural = stems.Keys.Where(s => StemPattern.IsMatch(s)).OrderBy(s => StemPattern.Match(s).Groups["method"].Value == "ANY" ? 1 : 0)
            .ThenBy(s => StemPattern.Match(s).Groups["method"].Value, StringComparer.Ordinal).ThenBy(s => int.TryParse(StemPattern.Match(s).Groups["n"].Value, out var n) ? n : 1).ToList();
        var sequence = order.Where(natural.Contains).Concat(natural.Where(s => !order.Contains(s))).ToList();

        var result = new List<MockRoute>();
        foreach (var stem in sequence)
        {
            var (payload, meta) = stems[stem];
            RouteFile? info = null;
            if (meta is not null) { try { info = JsonSerializer.Deserialize<RouteFile>(File.ReadAllText(meta), Json); } catch (JsonException exception) { throw new InvalidDataException($"{meta}: {exception.Message}"); } }
            var route = new MockRoute { Method = info?.Method ?? StemPattern.Match(stem).Groups["method"].Value.ToUpperInvariant(), Path = path };
            if (info is not null)
            {
                route.Name = info.Name ?? ""; route.Enabled = info.Enabled ?? true; route.Conditions = info.Conditions ?? []; route.FailurePercent = info.FailurePercent ?? 0;
                route.DropConnection = info.DropConnection ?? false; route.Sequence = info.Sequence ?? []; route.SequenceLoop = info.SequenceLoop ?? false;
                route.SetState = info.SetState ?? []; route.Data = info.Data; route.Push = info.Push;
                if (info.Response is { } r)
                {
                    route.Response.Status = r.Status ?? 200; route.Response.Headers = r.Headers ?? []; route.Response.DelayMs = r.DelayMs ?? 0; route.Response.DelayMaxMs = r.DelayMaxMs ?? 0;
                    route.Response.BodyFile = r.BodyFile ?? ""; if (r.ContentType is not null) route.Response.ContentType = r.ContentType;
                }
            }
            if (payload is not null)
            {
                route.Response.Body = File.ReadAllText(payload);
                var ext = Path.GetExtension(payload).TrimStart('.');
                if (info?.Response?.ContentType is null) route.Response.ContentType = TypeForExtension(ext) ?? "text/plain; charset=utf-8";
            }
            result.Add(route);
        }
        return result;
    }

    // ---------------------------------------------------------------- writing
    /// <summary>The folder a route's files are in (below <paramref name="root"/>).</summary>
    public static string DirectoryOf(string root, MockRoute route) =>
        Segments(route.Path).Aggregate(root, (current, segment) => Path.Combine(current, SegmentToFolder(segment)));

    /// <summary>The stem of each route's file names (GET, GET~2 …), by route; routes with the same path and method are numbered in their order.</summary>
    private static Dictionary<MockRoute, string> Stems(IEnumerable<MockRoute> routes)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var result = new Dictionary<MockRoute, string>();
        foreach (var route in routes)
        {
            var method = route.Method.Trim().ToUpperInvariant();
            if (!Regex.IsMatch(method, "^[A-Z][A-Z-]*$")) method = "ANY";
            var key = Normalize(route.Path) + "|" + method;
            counts[key] = counts.GetValueOrDefault(key) + 1;
            result[route] = counts[key] == 1 ? method : $"{method}~{counts[key]}";
        }
        return result;
    }

    /// <summary>The payload file of a route (it may not exist yet): where its body is saved.</summary>
    public static string PayloadFile(string root, MockRoute route, IEnumerable<MockRoute> all)
    {
        var stem = Stems(all)[route];
        return Path.Combine(DirectoryOf(root, route), stem + "." + ExtensionFor(route.Response.ContentType));
    }

    /// <summary>Saves the routes as files and removes the route files that are no longer routes (other files are left alone).</summary>
    public static void Write(string root, IReadOnlyList<MockRoute> routes)
    {
        Directory.CreateDirectory(root);
        var stems = Stems(routes);
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var perDirectory = new Dictionary<string, List<MockRoute>>(StringComparer.OrdinalIgnoreCase);
        foreach (var route in routes)
        {
            var directory = DirectoryOf(root, route);
            Directory.CreateDirectory(directory);
            if (!perDirectory.TryGetValue(directory, out var list)) perDirectory[directory] = list = [];
            list.Add(route);
            var stem = stems[route];
            var ext = ExtensionFor(route.Response.ContentType);
            var payload = Path.Combine(directory, stem + "." + ext);
            var hasFile = string.IsNullOrWhiteSpace(route.Response.BodyFile);
            if (hasFile) { WriteIfChanged(payload, route.Response.Body); keep.Add(payload); }

            var response = new ResponseFile
            {
                Status = route.Response.Status != 200 ? route.Response.Status : null,
                ContentType = !string.Equals(route.Response.ContentType, TypeForExtension(ext), StringComparison.Ordinal) ? route.Response.ContentType : null,
                Headers = route.Response.Headers.Count > 0 ? route.Response.Headers : null,
                DelayMs = route.Response.DelayMs != 0 ? route.Response.DelayMs : null,
                DelayMaxMs = route.Response.DelayMaxMs != 0 ? route.Response.DelayMaxMs : null,
                BodyFile = hasFile ? null : route.Response.BodyFile,
            };
            var info = new RouteFile
            {
                Name = string.IsNullOrWhiteSpace(route.Name) ? null : route.Name,
                Method = StemPattern.Match(stem).Groups["method"].Value != route.Method.Trim().ToUpperInvariant() && !string.IsNullOrWhiteSpace(route.Method) ? route.Method.Trim() : null,
                Enabled = route.Enabled ? null : false,
                Conditions = route.Conditions.Count > 0 ? route.Conditions : null,
                FailurePercent = route.FailurePercent != 0 ? route.FailurePercent : null,
                DropConnection = route.DropConnection ? true : null,
                Response = response.Status is null && response.ContentType is null && response.Headers is null && response.DelayMs is null && response.DelayMaxMs is null && response.BodyFile is null ? null : response,
                Sequence = route.Sequence.Count > 0 ? route.Sequence : null,
                SequenceLoop = route.SequenceLoop ? true : null,
                SetState = route.SetState.Count > 0 ? route.SetState : null,
                Data = route.Data,
                Push = route.Push,
            };
            var metaFile = Path.Combine(directory, stem + ".route.json");
            if (info.Name is null && info.Method is null && info.Enabled is null && info.Conditions is null && info.FailurePercent is null && info.DropConnection is null
                && info.Response is null && info.Sequence is null && info.SequenceLoop is null && info.SetState is null && info.Data is null && info.Push is null)
            {
                if (File.Exists(metaFile)) File.Delete(metaFile);
            }
            else { WriteIfChanged(metaFile, JsonSerializer.Serialize(info, Json)); keep.Add(metaFile); }
        }

        // the order of routes with the same path, only when it is not the natural one
        foreach (var (directory, list) in perDirectory)
        {
            var written = list.Select(r => stems[r]).ToList();
            var natural = written.OrderBy(s => StemPattern.Match(s).Groups["method"].Value == "ANY" ? 1 : 0)
                .ThenBy(s => StemPattern.Match(s).Groups["method"].Value, StringComparer.Ordinal).ThenBy(s => int.TryParse(StemPattern.Match(s).Groups["n"].Value, out var n) ? n : 1).ToList();
            var orderFile = Path.Combine(directory, "_order.json");
            if (written.Distinct().SequenceEqual(natural.Distinct())) { if (File.Exists(orderFile)) File.Delete(orderFile); }
            else { WriteIfChanged(orderFile, JsonSerializer.Serialize(written.Distinct().ToList(), Json)); keep.Add(orderFile); }
        }

        // route files of routes that are gone
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToList())
        {
            if (keep.Contains(file)) continue;
            var name = Path.GetFileName(file);
            var stem = name.EndsWith(".route.json", StringComparison.OrdinalIgnoreCase) ? name[..^".route.json".Length] : Path.GetFileNameWithoutExtension(name);
            var isRouteFile = name == "_order.json" || (!name.StartsWith('_') && !name.StartsWith('.') && StemPattern.IsMatch(stem) && stem == stem.ToUpperInvariant());
            if (isRouteFile) File.Delete(file);
        }
        foreach (var directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).ToList())
            if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
    }

    private static void WriteIfChanged(string file, string text)
    {
        if (File.Exists(file) && File.ReadAllText(file) == text) return;   // an untouched file keeps its time (and does not wake a watcher)
        File.WriteAllText(file, text);
    }
}

/// <summary>Tells when something in a routes folder changed (a file saved, added, renamed, deleted), once the changes have settled.</summary>
public sealed class MockRoutesWatcher : IDisposable
{
    private readonly FileSystemWatcher _watcher;
    private readonly Timer _timer;
    private readonly Action _changed;
    private long _ignoreUntil;

    public MockRoutesWatcher(string folder, Action changed, int settleMs = 500)
    {
        _changed = changed;
        Directory.CreateDirectory(folder);
        _timer = new Timer(_ => { if (Environment.TickCount64 < Interlocked.Read(ref _ignoreUntil)) return; try { _changed(); } catch (Exception) { /* a half written file: the next change tries again */ } }, null, Timeout.Infinite, Timeout.Infinite);
        _watcher = new FileSystemWatcher(folder) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size, EnableRaisingEvents = true };
        void Poke(object? s, EventArgs e) => _timer.Change(settleMs, Timeout.Infinite);
        _watcher.Changed += Poke; _watcher.Created += Poke; _watcher.Deleted += Poke; _watcher.Renamed += Poke;
    }

    /// <summary>The program is writing the files itself: do not report these changes.</summary>
    public void IgnoreFor(TimeSpan time) => Interlocked.Exchange(ref _ignoreUntil, Environment.TickCount64 + (long)time.TotalMilliseconds);

    public void Dispose() { _watcher.Dispose(); _timer.Dispose(); }
}
