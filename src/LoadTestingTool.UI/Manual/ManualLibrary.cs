using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace LoadTestingTool.UI.Manual;

/// <summary>One page of the manual: a Markdown file under docs/manual, embedded in the app.</summary>
public sealed record ManualPage(string Id, string Title, string Text, IReadOnlyList<ManualSection> Sections);

/// <summary>A "## " heading of a page; <see cref="Anchor"/> is what a link like <c>data-editor.md#undo</c> points at.</summary>
public sealed record ManualSection(string Title, string Anchor);

public sealed record ManualHit(ManualPage Page, ManualSection? Section, string Snippet, int Score);

/// <summary>
/// All manual pages, in file-name order (<c>01-…md</c>, <c>02-…md</c>). A page's id is its file name without the number and extension
/// (<c>03-data-editor.md</c> is <c>data-editor</c>); its title is its first "# " heading.
/// </summary>
public sealed class ManualLibrary
{
    public IReadOnlyList<ManualPage> Pages { get; }

    public ManualLibrary(IEnumerable<(string FileName, string Text)> files)
    {
        Pages = files.OrderBy(f => f.FileName, StringComparer.OrdinalIgnoreCase).Select(f => Parse(f.FileName, f.Text)).ToList();
    }

    private static ManualLibrary? _shared;
    /// <summary>The manual embedded in this program.</summary>
    public static ManualLibrary Shared => _shared ??= new ManualLibrary(Embedded());

    private static IEnumerable<(string, string)> Embedded()
    {
        var assembly = typeof(ManualLibrary).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("Manual/", StringComparison.Ordinal) && n.EndsWith(".md", StringComparison.OrdinalIgnoreCase)))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            yield return (name["Manual/".Length..], reader.ReadToEnd());
        }
    }

    public static string IdOf(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        return Regex.Replace(name, @"^\d+[-_]", string.Empty);
    }

    /// <summary>The same heading text always gives the same anchor: lower case, letters and digits, other runs become "-".</summary>
    public static string Slug(string heading) => Regex.Replace(Regex.Replace(heading.ToLowerInvariant(), "['\u2019\"\u201C\u201D`]", string.Empty), @"[^\p{L}\p{Nd}]+", "-").Trim('-');

    private static ManualPage Parse(string fileName, string text)
    {
        text = text.Replace("\r\n", "\n");
        var title = IdOf(fileName);
        var sections = new List<ManualSection>();
        var inCode = false;
        var seenTitle = false;
        foreach (var line in text.Split('\n'))
        {
            if (line.StartsWith("```", StringComparison.Ordinal)) { inCode = !inCode; continue; }
            if (inCode) continue;
            if (!seenTitle && line.StartsWith("# ", StringComparison.Ordinal)) { title = line[2..].Trim(); seenTitle = true; }
            else if (line.StartsWith("## ", StringComparison.Ordinal)) { var heading = line[3..].Trim(); sections.Add(new ManualSection(heading, Slug(heading))); }
        }
        return new ManualPage(IdOf(fileName), title, text, sections);
    }

    public ManualPage? Find(string id) => Pages.FirstOrDefault(p => string.Equals(p.Id, ManualLibrary.IdOf(id), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Every word of the query must occur in a section (heading or body); a hit in a heading or title counts more. One hit per section,
    /// best first, with a short piece of the text around the first match.
    /// </summary>
    public IReadOnlyList<ManualHit> Search(string query, int max = 40)
    {
        var words = Regex.Split(query.Trim().ToLowerInvariant(), @"\s+").Where(w => w.Length > 0).ToArray();
        if (words.Length == 0) return [];
        var hits = new List<ManualHit>();
        foreach (var page in Pages)
        {
            var pieces = SplitSections(page);
            foreach (var (section, body) in pieces)
            {
                var haystack = (section?.Title ?? page.Title) + "\n" + body;
                var lower = haystack.ToLowerInvariant();
                if (!words.All(lower.Contains)) continue;
                var score = words.Sum(w => 1 + Regex.Count(lower, Regex.Escape(w)))
                    + words.Count(w => (section?.Title ?? page.Title).Contains(w, StringComparison.OrdinalIgnoreCase)) * 10
                    + words.Count(w => page.Title.Contains(w, StringComparison.OrdinalIgnoreCase)) * 3;
                hits.Add(new ManualHit(page, section, Snippet(body.Length > 0 ? body : haystack, words), score));
            }
        }
        return hits.OrderByDescending(h => h.Score).ThenBy(h => h.Page.Title).Take(max).ToList();
    }

    private static List<(ManualSection? Section, string Body)> SplitSections(ManualPage page)
    {
        var result = new List<(ManualSection?, string)>();
        ManualSection? current = null;
        var body = new StringBuilder();
        var inCode = false;
        foreach (var line in page.Text.Split('\n'))
        {
            if (line.StartsWith("```", StringComparison.Ordinal)) inCode = !inCode;
            if (!inCode && line.StartsWith("## ", StringComparison.Ordinal))
            {
                result.Add((current, body.ToString())); body.Clear();
                current = page.Sections.First(s => s.Anchor == Slug(line[3..].Trim()));
                continue;
            }
            body.AppendLine(line);
        }
        result.Add((current, body.ToString()));
        return result;
    }

    private static string Snippet(string text, string[] words)
    {
        var flat = Regex.Replace(text, @"[#>*`|]+|\s+", " ").Trim();
        var at = words.Select(w => flat.IndexOf(w, StringComparison.OrdinalIgnoreCase)).Where(i => i >= 0).DefaultIfEmpty(0).Min();
        var start = Math.Max(0, at - 40);
        var piece = flat.Substring(start, Math.Min(150, flat.Length - start));
        return (start > 0 ? "…" : string.Empty) + piece + (start + 150 < flat.Length ? "…" : string.Empty);
    }
}
