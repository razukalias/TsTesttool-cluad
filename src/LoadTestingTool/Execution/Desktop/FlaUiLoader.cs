using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace LoadTestingTool.Execution.Desktop;

/// <summary>
/// Makes the FlaUI driver. FlaUI (Windows UI Automation) needs the Windows assembly "Accessibility", which is part of the Windows Desktop runtime and of .NET Framework but not of the
/// plain .NET runtime this program runs on ("Could not load file or assembly 'Accessibility, Version=4.0.0.0'"). When it is not found next to the program it is taken from where Windows keeps it.
/// </summary>
internal static class FlaUiLoader
{
    private static bool _installed;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static IDesktopDriver Create()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The Desktop step controls Windows programs, so it only runs on Windows.");
        Install();
        try { return Make(); }
        catch (Exception ex) when (ex is FileNotFoundException or FileLoadException && ex.Message.Contains("Accessibility", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The Windows assembly Accessibility.dll was not found (needed by Windows UI Automation). Install the .NET Desktop Runtime (the Windows Desktop runtime of .NET 10, from dot.net), or copy Accessibility.dll from C:\\Windows\\Microsoft.NET\\assembly\\GAC_MSIL\\Accessibility\\ next to the program. Details: " + ex.Message, ex);
        }
    }

    // a separate method so that FlaUI is not loaded before the resolver is in place
    [MethodImpl(MethodImplOptions.NoInlining)]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static IDesktopDriver Make() => new FlaUiDriver();

    internal static void Install()
    {
        if (_installed) return;
        _installed = true;
        AssemblyLoadContext.Default.Resolving += (context, name) =>
            string.Equals(name.Name, "Accessibility", StringComparison.OrdinalIgnoreCase) && Candidates().FirstOrDefault(File.Exists) is { } path ? context.LoadFromAssemblyPath(path) : null;
    }

    /// <summary>The places Windows keeps Accessibility.dll: the Windows Desktop runtime of .NET (newest first), then .NET Framework's global cache.</summary>
    internal static IEnumerable<string> Candidates(string? programFiles = null, string? windows = null)
    {
        programFiles ??= Environment.GetEnvironmentVariable("ProgramFiles") ?? @"C:\Program Files";
        windows ??= Environment.GetEnvironmentVariable("windir") ?? @"C:\Windows";
        var desktop = Path.Combine(programFiles, "dotnet", "shared", "Microsoft.WindowsDesktop.App");
        if (Directory.Exists(desktop))
            foreach (var version in Directory.GetDirectories(desktop).OrderByDescending(d => Version.TryParse(Path.GetFileName(d), out var v) ? v : new Version(0, 0)))
                yield return Path.Combine(version, "Accessibility.dll");
        var gac = Path.Combine(windows, "Microsoft.NET", "assembly", "GAC_MSIL", "Accessibility");
        if (Directory.Exists(gac))
            foreach (var version in Directory.GetDirectories(gac).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
                yield return Path.Combine(version, "Accessibility.dll");
        yield return Path.Combine(windows, "Microsoft.NET", "Framework64", "v4.0.30319", "Accessibility.dll");
    }
}
