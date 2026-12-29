using System.Text.RegularExpressions;

namespace LoadTestingTool.Execution;

/// <summary>The files an error text names, such as <c>(screenshot: C:\…\x.png)</c>: the Overview makes a button of each, and a person reads the text without them.</summary>
public static partial class NamedFiles
{
    [GeneratedRegex(@"\s*\((screenshot[^:()]*|main page|diagnostic snapshot|trace|comparison|picture now|saved picture|difference): ([^()]+?)\)")]
    private static partial Regex Pattern();

    public static IEnumerable<(string What, string Path)> In(string? text) => Pattern().Matches(text ?? string.Empty).Select(m => (m.Groups[1].Value, m.Groups[2].Value.Trim()));

    /// <summary>The text without the files it names (rows that failed for one reason then read the same).</summary>
    public static string Without(string? text) => Pattern().Replace(text ?? string.Empty, string.Empty);

    /// <summary>The text without the pictures it names; other files stay in it.</summary>
    public static string WithoutPictures(string? text) => Pattern().Replace(text ?? string.Empty, m => m.Groups[1].Value is "picture now" or "saved picture" or "difference" ? string.Empty : m.Value);
}
