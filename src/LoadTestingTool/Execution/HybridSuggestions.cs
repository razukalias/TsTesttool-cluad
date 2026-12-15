using System.Globalization;
using System.Text.RegularExpressions;
using LoadTestingTool.Execution.WebFlow;

namespace LoadTestingTool.Execution;

/// <summary>
/// After a hybrid recording: request fields that still carry the browser's own value and look like something each user should make for itself:
/// a time stamp of the recording, a GUID, the Windows user name. Rules, not the trained classifier: they are reliable for these kinds of value.
/// </summary>
public static class HybridSuggestions
{
    public static List<HybridSuggestion> Find(WebFlowDefinition flow, DateTimeOffset recordedAt, string? windowsUser = null, IEnumerable<string>? alreadyFormulas = null)
    {
        var skip = new HashSet<string>(alreadyFormulas ?? [], StringComparer.OrdinalIgnoreCase);
        windowsUser ??= Environment.UserName;
        var found = new Dictionary<string, HybridSuggestion>(StringComparer.OrdinalIgnoreCase);
        foreach (var request in flow.Requests)
            foreach (var param in WebFlowParams.List(request))
            {
                var value = Uri.UnescapeDataString(param.Value.Replace('+', ' ')).Trim();
                if (value.Length == 0 || value.Contains("{{") || skip.Contains(param.Name) || found.ContainsKey(param.Name)) continue;
                if (Suggest(param.Name, value, recordedAt, windowsUser) is { } suggestion) found[param.Name] = suggestion;
            }
        return found.Values.ToList();
    }

    internal static HybridSuggestion? Suggest(string field, string value, DateTimeOffset at, string windowsUser)
    {
        HybridSuggestion Made(string why, string formula) => new() { Field = field, Value = value, Why = why, Formula = formula };
        bool Near(DateTimeOffset t) => Math.Abs((t - at).TotalDays) <= 2;
        if (Regex.IsMatch(value, @"^\d{10}$") && Near(DateTimeOffset.FromUnixTimeSeconds(long.Parse(value, CultureInfo.InvariantCulture))))
            return Made("a time stamp of the recording (seconds since 1970), made by the page", "{{$unixtime}}");
        if (Regex.IsMatch(value, @"^\d{13}$") && Near(DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(value, CultureInfo.InvariantCulture))))
            return Made("a time stamp of the recording (milliseconds since 1970), made by the page", "{{$timestamp}}");
        foreach (var format in new[] { "yyyyMMddHHmmss", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm", "yyyyMMdd", "yyyy-MM-dd" })
            if (DateTime.TryParseExact(value, format, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var time) && Near(time))
                return Made($"the date{(format.Contains('H') ? " and time" : string.Empty)} of the recording", "{{$now:" + format + "}}");
        if (Regex.IsMatch(value, @"^\{?[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}?$"))
            return Made("a GUID no answer gave: probably made by the page, a new one for each user", "{{$guid}}");
        if (windowsUser.Length >= 3 && (value.Equals(windowsUser, StringComparison.OrdinalIgnoreCase) || value.EndsWith("\\" + windowsUser, StringComparison.OrdinalIgnoreCase)))
            return Made("your Windows user name: every load user would send yours; give each row its own in a WindowsUser column", "{{WindowsUser}}");
        return null;
    }
}
