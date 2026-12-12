using System.Diagnostics;
using System.Runtime.Versioning;

namespace LoadTestingTool.Execution.Desktop;

/// <summary>The parts of Windows the Desktop step can set up and check: the registry and the event log.</summary>
public static class DesktopSystem
{
    public static void SetRegistry(string key, string name, object value)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The registry is a Windows feature.");
        Win.Set(key, name, value);
    }

    public static void DeleteRegistry(string key, string? name)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The registry is a Windows feature.");
        Win.Delete(key, name);
    }

    public static string? ReadRegistry(string key, string name)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The registry is a Windows feature.");
        return Win.Read(key, name);
    }

    /// <summary>The Application log's events of this source (or program) since the time, newest first, as text (read with wevtutil, no extra package).</summary>
    public static IReadOnlyList<string> EventLog(string source, DateTime since, bool errorsOnly = false)
    {
        if (!OperatingSystem.IsWindows()) return [];
        var ms = Math.Max(1000, (long)(DateTime.Now - since).TotalMilliseconds);
        var level = errorsOnly ? " and (Level=1 or Level=2)" : string.Empty;
        var query = $"*[System[TimeCreated[timediff(@SystemTime) <= {ms}]{level}]]";
        var start = new ProcessStartInfo("wevtutil.exe") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
        foreach (var a in new[] { "qe", "Application", $"/q:{query}", "/f:text", "/rd:true", "/c:50" }) start.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(start)!;
            var text = p.StandardOutput.ReadToEnd();
            p.WaitForExit(10000);
            return Split(text).Where(e => e.Contains(source, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        catch (Exception) { return []; }
    }

    /// <summary>The events of wevtutil's text output, each as one line (Source … Description …).</summary>
    internal static IEnumerable<string> Split(string text)
        => text.Replace("\r\n", "\n").Split("Event[", StringSplitOptions.RemoveEmptyEntries)
            .Select(e => System.Text.RegularExpressions.Regex.Replace(e, @"\s+", " ").Trim())
            .Where(e => e.Length > 0)
            .Select(e => e.Length > 600 ? e[..600] + "…" : e);

    [SupportedOSPlatform("windows")]
    private static class Win
    {
        private static (Microsoft.Win32.RegistryKey Root, string Path) Split(string key)
        {
            var i = key.IndexOf('\\');
            var hive = (i < 0 ? key : key[..i]).ToUpperInvariant(); var path = i < 0 ? string.Empty : key[(i + 1)..];
            var root = hive switch
            {
                "HKCU" or "HKEY_CURRENT_USER" => Microsoft.Win32.Registry.CurrentUser,
                "HKLM" or "HKEY_LOCAL_MACHINE" => Microsoft.Win32.Registry.LocalMachine,
                "HKCR" or "HKEY_CLASSES_ROOT" => Microsoft.Win32.Registry.ClassesRoot,
                "HKU" or "HKEY_USERS" => Microsoft.Win32.Registry.Users,
                _ => throw new ArgumentException($"A registry key starts with HKCU\\, HKLM\\, HKCR\\ or HKU\\, not '{key}'."),
            };
            return (root, path);
        }

        public static void Set(string key, string name, object value)
        {
            var (root, path) = Split(key);
            using var k = root.CreateSubKey(path, true) ?? throw new InvalidOperationException($"The key {key} cannot be opened (it may need administrator rights).");
            switch (value)
            {
                case int or short or byte: k.SetValue(name, Convert.ToInt32(value), Microsoft.Win32.RegistryValueKind.DWord); break;
                case long l: k.SetValue(name, l, Microsoft.Win32.RegistryValueKind.QWord); break;
                case bool b: k.SetValue(name, b ? 1 : 0, Microsoft.Win32.RegistryValueKind.DWord); break;
                default: k.SetValue(name, value.ToString() ?? string.Empty, Microsoft.Win32.RegistryValueKind.String); break;
            }
        }

        public static void Delete(string key, string? name)
        {
            var (root, path) = Split(key);
            if (name is null) { root.DeleteSubKeyTree(path, false); return; }
            using var k = root.OpenSubKey(path, true);
            k?.DeleteValue(name, false);
        }

        public static string? Read(string key, string name)
        {
            var (root, path) = Split(key);
            using var k = root.OpenSubKey(path, false);
            return k?.GetValue(name) is { } v ? Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) : null;
        }
    }
}
