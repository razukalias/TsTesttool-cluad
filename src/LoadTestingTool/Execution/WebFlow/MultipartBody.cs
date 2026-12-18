using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;

namespace LoadTestingTool.Execution.WebFlow;

/// <summary>One part of a recorded multipart/form-data upload: a field (Text) or a file (FileName with its bytes in Base64).</summary>
public sealed class WebFlowPart
{
    public string Name { get; set; } = string.Empty;
    /// <summary>The value of a field; may hold <c>{{name}}</c>. Null for a file.</summary>
    public string? Text { get; set; }
    public string? FileName { get; set; }
    public string? ContentType { get; set; }
    /// <summary>The recorded bytes of a file. Null when the file was too big to keep: then the row must name a file (column UploadFile).</summary>
    public string? Base64 { get; set; }
    public long Size { get; set; }
    public bool IsFile => FileName is not null;
}

/// <summary>Reads a recorded multipart body into parts and builds the body again for a replay (with a file of the row's own, when it has one).</summary>
public static class MultipartBody
{
    /// <summary>Files up to this size are kept in the flow file; a bigger one needs a file in the row's UploadFile column.</summary>
    public const int KeepBytes = 5 * 1024 * 1024;

    public static bool IsMultipart(string? contentType) => contentType is not null && contentType.Contains("multipart/form-data", StringComparison.OrdinalIgnoreCase);

    public static string? BoundaryOf(string contentType)
    {
        var m = Regex.Match(contentType, @"boundary=(?:""([^""]+)""|([^;\s]+))", RegexOptions.IgnoreCase);
        return m.Success ? (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value) : null;
    }

    public static List<WebFlowPart> Parse(byte[] data, string contentType)
    {
        var parts = new List<WebFlowPart>();
        var boundary = BoundaryOf(contentType);
        if (boundary is null) return parts;
        var marker = Encoding.ASCII.GetBytes("--" + boundary);
        var at = IndexOf(data, marker, 0);
        while (at >= 0)
        {
            var start = at + marker.Length;
            if (start + 1 < data.Length && data[start] == '-' && data[start + 1] == '-') break;   // the closing marker
            if (start + 1 < data.Length && data[start] == '\r' && data[start + 1] == '\n') start += 2;
            var next = IndexOf(data, marker, start);
            if (next < 0) break;
            var end = next;
            if (end - 2 >= start && data[end - 2] == '\r' && data[end - 1] == '\n') end -= 2;   // the line break before the next marker belongs to it
            var headerEnd = IndexOf(data, "\r\n\r\n"u8.ToArray(), start);
            if (headerEnd >= 0 && headerEnd <= end)
            {
                var headers = Encoding.UTF8.GetString(data, start, headerEnd - start);
                var content = data.AsSpan(headerEnd + 4, Math.Max(0, end - (headerEnd + 4))).ToArray();
                var name = Regex.Match(headers, @"[; ]name=""([^""]*)""", RegexOptions.IgnoreCase);
                var file = Regex.Match(headers, @"filename=""([^""]*)""", RegexOptions.IgnoreCase);
                var type = Regex.Match(headers, @"^Content-Type:\s*(.+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline);
                var part = new WebFlowPart { Name = name.Success ? name.Groups[1].Value : string.Empty, Size = content.Length };
                if (file.Success)
                {
                    part.FileName = file.Groups[1].Value;
                    part.ContentType = type.Success ? type.Groups[1].Value : "application/octet-stream";
                    if (content.Length <= KeepBytes) part.Base64 = Convert.ToBase64String(content);
                }
                else part.Text = Encoding.UTF8.GetString(content);
                parts.Add(part);
            }
            at = next;
        }
        return parts;
    }

    private static int IndexOf(byte[] data, byte[] pattern, int from)
    {
        var span = data.AsSpan(Math.Min(from, data.Length));
        var i = span.IndexOf(pattern);
        return i < 0 ? -1 : i + Math.Min(from, data.Length);
    }

    public static string ContentTypeFor(string fileName, string? recorded)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext switch
        {
            ".pdf" => "application/pdf", ".txt" => "text/plain", ".csv" => "text/csv", ".xml" => "text/xml", ".json" => "application/json", ".html" or ".htm" => "text/html",
            ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".zip" => "application/zip", ".doc" => "application/msword",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document", ".xls" => "application/vnd.ms-excel",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", ".msg" => "application/vnd.ms-outlook",
            _ => string.IsNullOrWhiteSpace(recorded) ? "application/octet-stream" : recorded,
        };
    }

    /// <summary>
    /// The body for a replay. A field's text goes through <paramref name="fill"/> (so <c>{{name}}</c> works). A file is the one the row names in its column
    /// <c>UploadFile_&lt;field&gt;</c> or <c>UploadFile</c> (a path under the workbook folder), otherwise the recorded bytes.
    /// </summary>
    public static MultipartFormDataContent Build(IEnumerable<WebFlowPart> parts, Func<string, string> fill, IReadOnlyDictionary<string, object?> row, string workspaceRoot, out string description)
    {
        var content = new MultipartFormDataContent("----tst" + Guid.NewGuid().ToString("N")) { HeaderEncodingSelector = (_, _) => Encoding.UTF8 };
        var text = new StringBuilder("multipart/form-data");
        foreach (var part in parts)
        {
            var name = fill(part.Name);
            if (!part.IsFile)
            {
                var value = fill(part.Text ?? string.Empty);
                var field = new StringContent(value, Encoding.UTF8); field.Headers.ContentType = null;
                field.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "\"" + name + "\"" };
                content.Add(field);
                text.Append($"\n  {name} = {(value.Length > 80 ? value[..80] + "…" : value)}");
                continue;
            }
            var column = Cell(row, "UploadFile_" + name) ?? Cell(row, "UploadFile");
            byte[] bytes; var fileName = fill(part.FileName ?? string.Empty); var type = part.ContentType;
            if (column is not null)
            {
                var path = LoadTestingTool.Domain.WorkspaceGuard.Resolve(workspaceRoot, column);
                if (!File.Exists(path)) throw new FileNotFoundException($"The upload file '{column}' of this row was not found (a path under the workbook folder).");
                bytes = File.ReadAllBytes(path); fileName = Path.GetFileName(path); type = ContentTypeFor(fileName, type);
            }
            else if (part.Base64 is not null) bytes = Convert.FromBase64String(part.Base64);
            else throw new InvalidDataException($"The recorded file '{part.FileName}' ({part.Size} bytes) was too big to keep: give this row a file in its UploadFile column.");
            var file = new ByteArrayContent(bytes);
            file.Headers.ContentType = MediaTypeHeaderValue.TryParse(type, out var parsed) ? parsed : new MediaTypeHeaderValue("application/octet-stream");
            file.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "\"" + name + "\"", FileName = "\"" + fileName + "\"" };
            content.Add(file);
            text.Append($"\n  {name} = file {fileName} ({bytes.Length} bytes, {file.Headers.ContentType})");
        }
        description = text.ToString();
        return content;
    }

    private static string? Cell(IReadOnlyDictionary<string, object?> row, string key)
        => row.TryGetValue(key, out var v) && v is not null && Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) is { Length: > 0 } s ? s : null;
}
