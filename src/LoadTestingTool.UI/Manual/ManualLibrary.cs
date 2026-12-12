using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace LoadTestingTool.UI.Manual;

/// <summary>One page of the manual: a Markdown file under docs/manual, embedded in the app.</summary>
public sealed record ManualPage(string Id, string Title, string Text, IReadOnlyList<ManualSection> Sections)
{
    /// <summary>Every heading below the title (##, ###, ####), in order: a link, a help button or a search hit can go to any of them.</summary>
    public IReadOnlyList<ManualSection> Headings { get; init; } = Sections;
}

/// <summary>A "## " heading of a page; <see cref="Anchor"/> is what a link like <c>data-editor.md#undo</c> points at.</summary>
public sealed record ManualSection(string Title, string Anchor, int Level = 2);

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
    /// <summary>The anchor of a heading on its page: its <see cref="Slug"/>, with "-2", "-3" … when an earlier heading of the page has the same one
    /// (a page has many "Use cases"). The renderer and the library count the same way, so a link finds the heading the reader sees.</summary>
    public static string UniqueSlug(string heading, Dictionary<string, int> seen)
    {
        var slug = Slug(heading);
        var count = seen.TryGetValue(slug, out var n) ? n + 1 : 1;
        seen[slug] = count;
        return count == 1 ? slug : $"{slug}-{count}";
    }

    public static string Slug(string heading) => Regex.Replace(Regex.Replace(heading.ToLowerInvariant(), "['\u2019\"\u201C\u201D`]", string.Empty), @"[^\p{L}\p{Nd}]+", "-").Trim('-');

    private static ManualPage Parse(string fileName, string text)
    {
        text = text.Replace("\r\n", "\n");
        var title = IdOf(fileName);
        var sections = new List<ManualSection>();
        var headings = new List<ManualSection>();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var inCode = false;
        var seenTitle = false;
        foreach (var line in text.Split('\n'))
        {
            if (line.StartsWith("```", StringComparison.Ordinal)) { inCode = !inCode; continue; }
            if (inCode) continue;
            if (!seenTitle && line.StartsWith("# ", StringComparison.Ordinal)) { title = line[2..].Trim(); seenTitle = true; }
            else if (Regex.Match(line, "^(#{2,4}) (.+)$") is { Success: true } m)
            {
                var heading = m.Groups[2].Value.Trim();
                var section = new ManualSection(heading, UniqueSlug(heading, seen), m.Groups[1].Length);
                headings.Add(section);
                if (section.Level == 2) sections.Add(section);
            }
        }
        return new ManualPage(IdOf(fileName), title, text, sections) { Headings = headings };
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
                // whole words, at most 5 each: a long chapter that uses "it" and "any" a hundred times does not beat the paragraph that says the thing
                var score = words.Sum(w => 1 + Math.Min(5, Regex.Count(lower, @"(?<![\p{L}\p{Nd}])" + Regex.Escape(w) + @"(?![\p{L}\p{Nd}])")))
                    + words.Count(w => (section?.Title ?? page.Title).Contains(w, StringComparison.OrdinalIgnoreCase)) * 10
                    + words.Count(w => page.Title.Contains(w, StringComparison.OrdinalIgnoreCase)) * 3
                    // the words together, as typed (punctuation left out), weigh most: the part that says exactly this wins over a long part that only uses them
                    + (Regex.Replace(lower, @"[^\p{L}\p{Nd}]+", " ").Contains(string.Join(" ", words.Select(w => Regex.Replace(w, @"[^\p{L}\p{Nd}]+", " ").Trim())), StringComparison.Ordinal) ? 50 : 0);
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
        var next = 0;
        foreach (var line in page.Text.Split('\n'))
        {
            if (line.StartsWith("```", StringComparison.Ordinal)) inCode = !inCode;
            if (!inCode && Regex.IsMatch(line, "^#{2,4} ") && next < page.Headings.Count)
            {
                // a smaller heading is its own piece, so a hit opens the part that holds the words and not the start of a long chapter
                result.Add((current, body.ToString())); body.Clear();
                current = page.Headings[next++];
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
