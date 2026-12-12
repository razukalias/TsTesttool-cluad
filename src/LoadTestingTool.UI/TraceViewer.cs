namespace LoadTestingTool.UI;

/// <summary>
/// Opens a Browser step's trace (.zip) in Playwright's trace viewer: every action with the page before and after, the network, the console and the
/// timing. The viewer runs in its own window; it needs the Chromium that Playwright installs (Tools › Install browser). It does not hold up this program.
/// </summary>
internal static class TraceViewer
{
    public static void Open(string traceFile, Action<string> log)
    {
        if (!File.Exists(traceFile)) { log($"The trace is gone: {traceFile}"); return; }
        _ = Task.Run(() =>
        {
            try
            {
                var code = Microsoft.Playwright.Program.Main(["show-trace", traceFile]);
                if (code != 0) log($"The trace viewer stopped with code {code}. It needs the browser Playwright installs (Tools › Install browser). You can also drop the file on https://trace.playwright.dev");
            }
            catch (Exception ex) { log($"Could not open the trace viewer: {ex.Message}. Drop the file on https://trace.playwright.dev instead: {traceFile}"); }
        });
    }
}
