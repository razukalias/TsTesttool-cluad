using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using LoadTestingTool.Domain;

namespace LoadTestingTool.Execution.Desktop;

/// <summary>
/// "Window: hidden desktop": the Desktop step runs on a second, invisible Windows desktop, so it does not take the screen, the mouse or the keyboard.
/// The runner starts a local agent (<c>--desktop-agent --hidden-desktop</c>) on that desktop once and sends the steps to it; a program the agent launches opens there too.
/// UI Automation (Invoke, Select, Toggle, Value) works there; the real mouse and keyboard only reach the desktop you see, so actions that need them stop with a clear message,
/// and pictures are taken window by window (PrintWindow) instead of from the screen.
/// </summary>
public static class HiddenDesktop
{
    public const string Option = "hidden desktop";
    public const string InsideVariable = "TST_HIDDEN_DESKTOP";

    /// <summary>True in the agent that runs on the hidden desktop.</summary>
    public static bool Inside => Environment.GetEnvironmentVariable(InsideVariable) == "1";

    public static bool Wanted(DesktopStepOptions options) => options.Window.Trim().Equals(Option, StringComparison.OrdinalIgnoreCase) || options.Window.Trim().Equals("hidden", StringComparison.OrdinalIgnoreCase);

    /// <summary>The calls of a script that need the real mouse or keyboard (they cannot run on the hidden desktop), each once, in order.</summary>
    public static List<string> NeedsScreen(string script)
    {
        var found = new List<string>();
        foreach (Match m in Regex.Matches(script, @"\b(MouseClick|DoubleClick|RightClick|Type|Keys|ClickImage|ClickText|FindImage|FindText|ExpectImageOnScreen)\s*\(|\b(ocr|image)=(?=[^""]*"")"))
        {
            var name = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value + "=";
            if (!found.Contains(name)) found.Add(name);
        }
        return found;
    }

    public static string NeedsScreenMessage(IReadOnlyList<string> calls)
        => $"This step cannot run on the hidden desktop: it uses {string.Join(", ", calls)}, which need the real mouse, keyboard or screen. Set Window to \"normal\", run it on an agent (Run on), or record those actions as Click / Fill / Select / Tick.";

    private static AgentEntry? _agent;
    private static Process? _process;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>The local agent on the hidden desktop, started the first time a step needs it and stopped when the runner ends.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static async Task<AgentEntry> AgentAsync(CancellationToken cancel)
    {
        await Gate.WaitAsync(cancel);
        try
        {
            if (_agent is not null && _process is { HasExited: false }) return _agent;
            var port = FreePort();
            var key = Guid.NewGuid().ToString("N");
            var desktopName = $"TstHidden_{Environment.ProcessId}";
            var desktop = CreateDesktop(desktopName, IntPtr.Zero, IntPtr.Zero, 0, DesktopAllAccess, IntPtr.Zero);
            if (desktop == IntPtr.Zero) throw new InvalidOperationException($"Windows refused to create a hidden desktop (error {Marshal.GetLastWin32Error()}).");
            var (exe, args) = SelfCommand();
            var command = $"\"{exe}\" {args}--desktop-agent --hidden-desktop --port {port} --key {key} --name hidden".Trim();
            var environment = new StringBuilder();
            foreach (System.Collections.DictionaryEntry pair in Environment.GetEnvironmentVariables()) environment.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
            environment.Append(InsideVariable).Append("=1\0\0");
            var startup = new StartupInfo { cb = Marshal.SizeOf<StartupInfo>(), lpDesktop = desktopName, dwFlags = 1 /* STARTF_USESHOWWINDOW */, wShowWindow = 0 };
            if (!CreateProcess(null, new StringBuilder(command), IntPtr.Zero, IntPtr.Zero, false, CreateNoWindow | CreateUnicodeEnvironment, environment.ToString(), AppContext.BaseDirectory, ref startup, out var info))
                throw new InvalidOperationException($"The agent for the hidden desktop could not be started (error {Marshal.GetLastWin32Error()}): {command}");
            CloseHandle(info.hThread); CloseHandle(info.hProcess);
            _process = Process.GetProcessById(info.dwProcessId);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { if (_process is { HasExited: false }) _process.Kill(true); } catch (Exception) { } };
            _agent = new AgentEntry("hidden desktop", $"http://127.0.0.1:{port}", key);
            // wait until it answers
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            for (var i = 0; i < 60; i++)
            {
                if (_process.HasExited) throw new InvalidOperationException($"The agent for the hidden desktop stopped at once (exit code {_process.ExitCode}).");
                try { using var ping = new HttpRequestMessage(HttpMethod.Get, _agent.Url + "/ping"); ping.Headers.Add("X-Agent-Key", key); if ((await http.SendAsync(ping, cancel)).IsSuccessStatusCode) return _agent; }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { }
                await Task.Delay(250, cancel);
            }
            throw new TimeoutException("The agent for the hidden desktop did not answer within 15 seconds.");
        }
        finally { Gate.Release(); }
    }

    private static (string Exe, string Args) SelfCommand()
    {
        var exe = Environment.ProcessPath ?? "dotnet";
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var dll = Path.Combine(AppContext.BaseDirectory, ProductNames.Runner + ".dll");
            return (exe, $"\"{dll}\" ");
        }
        var own = Path.Combine(AppContext.BaseDirectory, ProductNames.Runner + ".exe");
        return (File.Exists(own) ? own : exe, string.Empty);
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        return port;
    }

    /// <summary>A picture of a window drawn by the window itself (PrintWindow): works on a desktop nobody sees, where a screen copy is black. Null when Windows cannot do it.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static System.Drawing.Bitmap? PrintWindowBitmap(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return null;
        var width = r.Right - r.Left; var height = r.Bottom - r.Top;
        if (width <= 0 || height <= 0) return null;
        var bitmap = new System.Drawing.Bitmap(width, height);
        using var g = System.Drawing.Graphics.FromImage(bitmap);
        var dc = g.GetHdc();
        bool ok;
        try { ok = PrintWindow(hwnd, dc, 2 /* PW_RENDERFULLCONTENT */); }
        finally { g.ReleaseHdc(dc); }
        if (!ok) { bitmap.Dispose(); return null; }
        return bitmap;
    }

    /// <summary>A picture of one element on the hidden desktop: its top window drawn by PrintWindow, cut to the element.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static System.Drawing.Bitmap? ElementBitmap(IntPtr anyHandleInside, System.Drawing.Rectangle bounds)
    {
        var root = GetAncestor(anyHandleInside, 2 /* GA_ROOT */);
        if (root == IntPtr.Zero) root = anyHandleInside;
        using var whole = PrintWindowBitmap(root);
        if (whole is null || !GetWindowRect(root, out var r)) return null;
        var cut = new System.Drawing.Rectangle(bounds.X - r.Left, bounds.Y - r.Top, bounds.Width, bounds.Height);
        cut.Intersect(new System.Drawing.Rectangle(0, 0, whole.Width, whole.Height));
        if (cut.Width <= 0 || cut.Height <= 0) return null;
        return whole.Clone(cut, whole.PixelFormat);
    }

    public static InvalidOperationException NoScreen(string what) => new($"{what} needs the real mouse or keyboard and cannot run on the hidden desktop. Set Window to \"normal\" or use Click / Fill / Select / Tick.");

    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    private const uint DesktopAllAccess = 0x01FF | 0x000F0000;
    private const uint CreateNoWindow = 0x08000000;
    private const uint CreateUnicodeEnvironment = 0x00000400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb; public string? lpReserved; public string? lpDesktop; public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr devmode, int flags, uint access, IntPtr attributes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string? application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes, bool inherit, uint flags, string environment, string currentDirectory, ref StartupInfo startup, out ProcessInformation info);

    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
}
