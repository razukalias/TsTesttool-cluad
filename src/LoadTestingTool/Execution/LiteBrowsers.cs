using Microsoft.Playwright;

namespace LoadTestingTool.Execution;

/// <summary>
/// The browsers of the lite browser mode: many rows share one headless browser process (each row its own context: cookies, storage, sign-in), up to
/// LiteUsersPerChrome rows per process; another starts when they are all busy. A process with no rows left closes after a short while (the next round reuses it).
/// </summary>
public static class LiteBrowsers
{
    private sealed class Entry
    {
        public required IPlaywright Playwright { get; init; }
        public required IBrowser Browser { get; init; }
        public required string Key { get; init; }
        public int Users;
        public CancellationTokenSource? Closing;
    }

    private static readonly List<Entry> Open = [];
    private static readonly SemaphoreSlim Gate = new(1, 1);
    /// <summary>How long a browser with no rows stays open for the next round.</summary>
    internal static TimeSpan IdleClose { get; set; } = TimeSpan.FromSeconds(20);

    static LiteBrowsers() => AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { CloseAllAsync().Wait(TimeSpan.FromSeconds(5)); } catch (Exception) { } };

    /// <summary>The number of browser processes open now (for the tests and the log).</summary>
    public static int Processes { get { lock (Open) return Open.Count; } }

    /// <summary>A browser for one more row: an open one with room (same launch settings), or a new one.</summary>
    public static async Task<(IPlaywright Playwright, IBrowser Browser)> AcquireAsync(string key, int usersPerBrowser, Func<IPlaywright, Task<IBrowser>> launch, CancellationToken cancel)
    {
        usersPerBrowser = Math.Max(1, usersPerBrowser);
        await Gate.WaitAsync(cancel);
        try
        {
            Entry? entry;
            lock (Open) entry = Open.FirstOrDefault(e => e.Key == key && e.Users < usersPerBrowser && e.Browser.IsConnected);
            if (entry is null)
            {
                var playwright = await Microsoft.Playwright.Playwright.CreateAsync();
                IBrowser browser;
                try { browser = await launch(playwright); }
                catch { playwright.Dispose(); throw; }
                entry = new Entry { Playwright = playwright, Browser = browser, Key = key };
                lock (Open) Open.Add(entry);
            }
            entry.Closing?.Cancel(); entry.Closing = null;
            lock (entry) entry.Users++;
            return (entry.Playwright, entry.Browser);
        }
        finally { Gate.Release(); }
    }

    /// <summary>A row is done with its browser; the browser closes when no row has used it for a while.</summary>
    public static void Release(IBrowser browser)
    {
        Entry? entry;
        lock (Open) entry = Open.FirstOrDefault(e => ReferenceEquals(e.Browser, browser));
        if (entry is null) return;
        CancellationTokenSource? closing = null;
        lock (entry)
        {
            entry.Users = Math.Max(0, entry.Users - 1);
            if (entry.Users == 0 && IdleClose >= TimeSpan.Zero) { closing = new CancellationTokenSource(); entry.Closing = closing; }
        }
        if (closing is null) return;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(IdleClose, closing.Token); } catch (OperationCanceledException) { return; }
            await Gate.WaitAsync();
            try
            {
                if (closing.IsCancellationRequested || entry.Users > 0) return;
                lock (Open) Open.Remove(entry);
            }
            finally { Gate.Release(); }
            await CloseAsync(entry);
        });
    }

    public static async Task CloseAllAsync()
    {
        List<Entry> all;
        lock (Open) { all = Open.ToList(); Open.Clear(); }
        foreach (var entry in all) await CloseAsync(entry);
    }

    private static async Task CloseAsync(Entry entry)
    {
        try { await entry.Browser.CloseAsync(); } catch (Exception ex) when (ex is PlaywrightException or ObjectDisposedException) { }
        entry.Playwright.Dispose();
    }

    /// <summary>The kinds of request a lite browser does not load (unless LiteResources is yes).</summary>
    public static bool Skipped(string resourceType) => resourceType is "image" or "font" or "stylesheet" or "media";
}
