using System.Text;
using System.Text.RegularExpressions;

namespace LoadTestingTool.Versioning;

/// <summary>
/// The ignore patterns of an instance, in the syntax of .gitignore: <c>*.log</c> (any depth), <c>Results/</c> (a folder), <c>/Files/*.tmp</c> or <c>Files/*.tmp</c> (from the instance folder),
/// <c>**/Screenshots/</c>, <c>?</c>, <c>[abc]</c>, and <c>!keep.txt</c> to take one back. The last pattern that fits a path decides; a file inside an ignored folder stays ignored.
/// One matcher serves the Git tab (what is committed), its preview, and the copy of an instance to the agents' shared folder.
/// </summary>
public sealed class GitIgnoreRules
{
    private sealed record Rule(Regex Regex, bool Negated, bool DirectoryOnly, bool Anchored);
    private readonly List<Rule> _rules = [];

    public GitIgnoreRules(IEnumerable<string> patterns)
    {
        foreach (var raw in patterns)
        {
            var line = raw.TrimEnd('\r', '\n').TrimEnd();
            if (line.Length == 0 || line[0] == '#') continue;
            var negated = line[0] == '!'; if (negated) line = line[1..];
            if (line.StartsWith("\\!", StringComparison.Ordinal) || line.StartsWith("\\#", StringComparison.Ordinal)) line = line[1..];
            var directoryOnly = line.EndsWith('/'); line = line.TrimEnd('/');
            if (line.Length == 0) continue;
            var anchored = line.Contains('/');
            line = line.TrimStart('/');
            _rules.Add(new Rule(new Regex("^" + Glob(line) + "$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase), negated, directoryOnly, anchored));
        }
    }

    public int Count => _rules.Count;

    /// <summary>True when the file or folder is ignored. <paramref name="relativePath"/> is relative to the instance folder; both / and \ are accepted.</summary>
    public bool IsIgnored(string relativePath, bool isDirectory = false)
    {
        var parts = relativePath.Replace('\\', '/').Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            var directory = i < parts.Length - 1 || isDirectory;
            if (Decide(string.Join('/', parts.Take(i + 1)), parts[i], directory)) return true;   // a folder that is ignored takes everything below it
        }
        return false;
    }

    private bool Decide(string path, string name, bool directory)
    {
        var ignored = false;
        foreach (var rule in _rules)
        {
            if (rule.DirectoryOnly && !directory) continue;
            if (rule.Regex.IsMatch(rule.Anchored ? path : name)) ignored = !rule.Negated;
        }
        return ignored;
    }

    private static string Glob(string pattern)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c == '*')
            {
                if (i + 1 < pattern.Length && pattern[i + 1] == '*')
                {
                    var before = i == 0 || pattern[i - 1] == '/'; var after = i + 2 >= pattern.Length || pattern[i + 2] == '/';
                    if (before && after)
                    {
                        if (i + 2 >= pattern.Length) { sb.Append(".*"); i += 1; }                 // trailing /** : everything inside
                        else { sb.Append("(?:.*/)?"); i += 2; }                                    // **/ : any number of folders (also none)
                        continue;
                    }
                    sb.Append(".*"); i++; continue;
                }
                sb.Append("[^/]*");
            }
            else if (c == '?') sb.Append("[^/]");
            else if (c == '[')
            {
                var end = pattern.IndexOf(']', i + 2 < pattern.Length ? i + 2 : i);
                if (end > i) { var set = pattern[(i + 1)..end]; if (set.StartsWith('!')) set = "^" + set[1..]; sb.Append('[').Append(set.Replace("\\", "\\\\")).Append(']'); i = end; }
                else sb.Append("\\[");
            }
            else if (c == '\\' && i + 1 < pattern.Length) { sb.Append(Regex.Escape(pattern[i + 1].ToString())); i++; }
            else sb.Append(Regex.Escape(c.ToString()));
        }
        return sb.ToString();
    }
}

/// <summary>The part of an instance's .gitignore that this program writes (between two marker lines); anything the person wrote outside the markers is left as it is.</summary>
public static class GitIgnoreFile
{
    public const string Begin = "# >>> OmniTestEngine ignore patterns (edit them in the Git tab) >>>";
    public const string End = "# <<< OmniTestEngine ignore patterns <<<";
    // the markers of earlier versions: read as well, and replaced by the ones above at the next save
    private const string OldBegin = "# >>> TsTestTool ignore patterns (edit them in the Git tab) >>>";
    private const string OldEnd = "# <<< TsTestTool ignore patterns <<<";
    private static bool IsBegin(string line) => line.Trim() is Begin or OldBegin;
    private static bool IsEnd(string line) => line.Trim() is End or OldEnd;

    /// <summary>What a new instance leaves out: results, logs, history, traces, pictures, backups, runtime and lock files.</summary>
    public static readonly IReadOnlyList<string> Defaults =
    [
        "Results/", "Logs/", "History/", "backup/", ".backup/", "ActionPictures/", ".runtime/", "Traces/", "Files/.used/", "~$*", "*.tmp",
    ];

    public static string PathIn(string folder) => Path.Combine(folder, ".gitignore");

    /// <summary>The patterns of the managed block; null when the file has none (git is not in use here, or only the person's own lines).</summary>
    public static List<string>? ReadPatterns(string folder)
    {
        var path = PathIn(folder);
        if (!File.Exists(path)) return null;
        var lines = File.ReadAllLines(path);
        var from = Array.FindIndex(lines, IsBegin);
        if (from < 0) return null;
        var to = Array.FindIndex(lines, from + 1, IsEnd);
        return lines.Skip(from + 1).Take((to < 0 ? lines.Length : to) - from - 1).Where(l => l.Trim().Length > 0).ToList();
    }

    /// <summary>The rules that apply when copying or listing the instance: the managed patterns, plus the person's own lines of the file; null when there is no .gitignore with a managed block.</summary>
    public static GitIgnoreRules? RulesFor(string folder)
    {
        var managed = ReadPatterns(folder);
        if (managed is null) return null;
        return new GitIgnoreRules(File.ReadAllLines(PathIn(folder)));
    }

    /// <summary>Writes the patterns into the managed block (created at the end when it is not there yet).</summary>
    public static void WritePatterns(string folder, IEnumerable<string> patterns)
    {
        var path = PathIn(folder);
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : [];
        var block = new List<string> { Begin };
        block.AddRange(patterns.Select(p => p.Trim()).Where(p => p.Length > 0));
        block.Add(End);
        var from = lines.FindIndex(IsBegin);
        if (from >= 0)
        {
            var to = lines.FindIndex(from + 1, IsEnd);
            lines.RemoveRange(from, (to < 0 ? lines.Count : to + 1) - from);
            lines.InsertRange(from, block);
        }
        else { if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add(string.Empty); lines.AddRange(block); }
        Directory.CreateDirectory(folder);
        File.WriteAllText(path, string.Join('\n', lines) + "\n", new UTF8Encoding(false));
    }

    /// <summary>Every file of the folder (not inside .git), split into the ones the patterns ignore and the ones they keep; paths relative with /.</summary>
    public static (List<string> Ignored, List<string> Kept) Preview(string folder, IEnumerable<string> patterns)
    {
        var rules = new GitIgnoreRules(patterns);
        var ignored = new List<string>(); var kept = new List<string>();
        if (!Directory.Exists(folder)) return (ignored, kept);
        var root = Path.GetFullPath(folder);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative == ".git" || relative.StartsWith(".git/", StringComparison.Ordinal) || relative == ".gitignore") continue;
            (rules.IsIgnored(relative) ? ignored : kept).Add(relative);
        }
        ignored.Sort(StringComparer.OrdinalIgnoreCase); kept.Sort(StringComparer.OrdinalIgnoreCase);
        return (ignored, kept);
    }
}
