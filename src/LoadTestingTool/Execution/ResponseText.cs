using System.Text;

namespace LoadTestingTool.Execution;

/// <summary>
/// Reads an answer as text even when its Content-Type names a character set .NET does not know (or a damaged one, such as <c>charset="utf-8, iso"</c>):
/// HttpContent.ReadAsStringAsync throws "The character set provided in ContentType is invalid" there. Then the bytes are read and decoded with the
/// named set when it exists, otherwise as UTF-8.
/// </summary>
public static class ResponseText
{
    public static async Task<string> ReadAsync(HttpContent content, CancellationToken cancellationToken)
    {
        try { return await content.ReadAsStringAsync(cancellationToken); }
        catch (InvalidOperationException)
        {
            var bytes = await content.ReadAsByteArrayAsync(cancellationToken);
            return Decode(bytes, content.Headers.ContentType?.CharSet);
        }
    }

    public static string Decode(byte[] bytes, string? charset)
    {
        var name = (charset ?? string.Empty).Trim().Trim('"', '\'').Split(',', ';')[0].Trim();
        if (name.Length > 0)
            try { return Encoding.GetEncoding(name).GetString(bytes); } catch (ArgumentException) { }
        return Encoding.UTF8.GetString(bytes);
    }
}
