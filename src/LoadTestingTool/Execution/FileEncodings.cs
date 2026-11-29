using System.Text;

namespace LoadTestingTool.Execution;

/// <summary>The text encoding choices of the File step (Read, Json, Write, Append). Empty means the usual: UTF-8 (a byte order mark is recognised when reading, none is written).</summary>
public static class FileEncodings
{
    public static readonly IReadOnlyList<string> Choices = ["", "utf-8", "utf-8-bom", "utf-16", "utf-16be", "iso-8859-1", "windows-1252", "ascii"];

    /// <summary>The encoding for a name; null for empty (use the default). An unknown name is an error that says what is allowed.</summary>
    public static Encoding? Get(string? name)
    {
        var key = (name ?? string.Empty).Trim().ToLowerInvariant();
        switch (key)
        {
            case "": return null;
            case "utf-8": case "utf8": return new UTF8Encoding(false);
            case "utf-8-bom": return new UTF8Encoding(true);
            case "utf-16": case "utf-16le": case "utf16": return new UnicodeEncoding(false, true);
            case "utf-16be": return new UnicodeEncoding(true, true);
            case "iso-8859-1": case "latin1": return Encoding.Latin1;
            case "ascii": return Encoding.ASCII;
            case "windows-1252": case "cp1252":
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return Encoding.GetEncoding(1252);
            default: throw new InvalidOperationException($"The text encoding '{name}' is not known. Use one of: utf-8, utf-8-bom, utf-16, utf-16be, iso-8859-1, windows-1252, ascii (empty = utf-8).");
        }
    }
}
