using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LoadTestingTool.MockServer;
using LoadTestingTool.UI.DataEditor;

namespace LoadTestingTool.UI;

/// <summary>
/// The mock servers of instances that have their own (MockServer.json next to the workbook, as the example instances have): started when the example is added or before a run
/// that calls one, kept running for the next run and stopped when the program closes, or before the instance is renamed or deleted.
/// </summary>
internal static class InstanceMockServers
{
    private static readonly Dictionary<string, (MockServerProcess Process, int Port)> Running = new(StringComparer.OrdinalIgnoreCase);
    private static bool _exitWatched;

    private static string Key(string folder) => Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);

    /// <summary>Starts the server of an instance folder (nothing to do when one answers on its port). Returns what went wrong, or null.</summary>
    public static async Task<string?> StartAsync(string runner, string folder)
    {
        var file = Path.Combine(folder, SampleInstance.MockConfigFile);
        MockServerConfig config;
        try { config = MockServerConfig.Load(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return $"{SampleInstance.MockConfigFile} could not be read: {e.Message}"; }
        if (await AnswersAsync(config.Port)) return null;
        var process = new MockServerProcess(runner);
        // not in the instance folder: Windows cannot rename or delete a folder a program works in
        var failed = await process.StartAsync(file, config.Port, Path.GetDirectoryName(Path.GetFullPath(runner)));
        if (failed is not null) { process.Shutdown(config.Port); return failed; }
        lock (Running)
        {
            Running[Key(folder)] = (process, config.Port);
            if (!_exitWatched) { _exitWatched = true; AppDomain.CurrentDomain.ProcessExit += (_, _) => StopAll(); }
        }
        return null;
    }

    public static async Task<bool> AnswersAsync(int port)
    {
        using var client = new MockServerClient(port);
        return await client.StatusAsync() is not null;
    }

    /// <summary>Stops the server this program started for an instance folder.</summary>
    public static void Stop(string folder)
    {
        (MockServerProcess Process, int Port) server;
        lock (Running) if (!Running.Remove(Key(folder), out server)) return;
        server.Process.Shutdown(server.Port);
    }

    public static void StopAll()
    {
        List<(MockServerProcess Process, int Port)> servers;
        lock (Running) { servers = [.. Running.Values]; Running.Clear(); }
        foreach (var server in servers) server.Process.Shutdown(server.Port);
    }

    /// <summary>The port of the instance's own mock server when the chosen testcases call it and it does not answer; null when there is nothing to start.</summary>
    public static async Task<int?> MissingAsync(string workbookPath, string testcases = "0")
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(workbookPath))!;
        var file = Path.Combine(folder, SampleInstance.MockConfigFile);
        if (!File.Exists(file)) return null;
        int port;
        try { port = MockServerConfig.Load(file).Port; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
        if (await AnswersAsync(port)) return null;
        return await Task.Run(() => Calls(workbookPath, folder, port, testcases)) ? port : null;
    }

    private static bool Calls(string workbookPath, string folder, int port, string testcases)
    {
        try
        {
            var workbook = new LoadTestingTool.Excel.WorkbookReader().Read(workbookPath);
            var chosen = new LoadTestingTool.Validation.TestcaseSelectionParser().Parse(string.IsNullOrWhiteSpace(testcases) ? "0" : testcases, workbook.Testcases.Select(t => t.TestcaseIndex)).ToHashSet();
            bool Holds(string? text) => text is not null && (text.Contains($"127.0.0.1:{port}", StringComparison.OrdinalIgnoreCase) || text.Contains($"localhost:{port}", StringComparison.OrdinalIgnoreCase));
            foreach (var step in workbook.Testcases.Where(t => chosen.Contains(t.TestcaseIndex)).SelectMany(t => t.Steps).Where(s => s.Enabled))
            {
                if (Holds(step.TargetUrl) || Holds(step.StepConfig)) return true;
                if (step.TemplateSource.Length == 0) continue;
                var template = Path.Combine(folder, "Templates", step.TemplateSource);
                if (File.Exists(template) && new FileInfo(template).Length < 2_000_000 && Holds(File.ReadAllText(template))) return true;
            }
        }
        catch (Exception) { /* a workbook that cannot be read is reported by the run itself */ }
        return false;
    }

    /// <summary>Replaces the question (tests): gets the instance name and port, returns the answer.</summary>
    internal static Func<string, int, Task<MockServerAnswer>>? AskOverride { get; set; }

    /// <summary>Before a run: when the run calls the instance's own mock server and it is not running, offers to start it (or starts it, when that was chosen for good). False = the person cancelled the run.</summary>
    public static async Task<bool> BeforeLaunchAsync(Window owner, string instance, string workbookPath, string testcases, string runner)
    {
        if (await MissingAsync(workbookPath, testcases) is not { } port) return true;
        var folder = Path.GetDirectoryName(Path.GetFullPath(workbookPath))!;
        string? problem = null;
        if (EditorSettings.Load().StartMockServers && (problem = await StartAsync(runner, folder)) is null) return true;
        if (AskOverride is { } ask)
        {
            var answer = await ask(instance, port);
            if (answer == MockServerAnswer.Start) await StartAsync(runner, folder);
            return answer != MockServerAnswer.Cancel;
        }
        return await new MockServerQuestionWindow(instance, port, () => StartAsync(runner, folder), problem).ShowDialog<bool>(owner);
    }
}

internal enum MockServerAnswer { Start, Without, Cancel }

/// <summary>"The mock server of this instance is not running": start it and run, run without it, or cancel. When it cannot start, the window stays and says why.</summary>
internal sealed class MockServerQuestionWindow : Window
{
    public MockServerQuestionWindow(string instance, int port, Func<Task<string?>> start, string? problem = null)
    {
        Title = "Mock server"; SizeToContent = SizeToContent.WidthAndHeight; WindowStartupLocation = WindowStartupLocation.CenterOwner; CanResize = false; Background = Palette.Brush("#0B1626");
        var message = new TextBlock { Text = problem ?? string.Empty, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = DashboardStyle.Red, Tag = "mock-message", IsVisible = problem is not null };
        var always = new CheckBox { Content = "From now on start it without asking", Tag = "mock-always" };
        var go = new Button { Content = "Start it and run", Classes = { "accent" }, Tag = "mock-start" };
        var without = new Button { Content = "Run without it", Tag = "mock-without" };
        var cancel = new Button { Content = "Cancel", Tag = "mock-cancel" };
        go.Click += async (_, _) =>
        {
            go.IsEnabled = without.IsEnabled = false; go.Content = "Starting…";
            var failed = await start();
            go.IsEnabled = without.IsEnabled = true; go.Content = "Start it and run";
            if (failed is not null) { message.Text = failed; message.IsVisible = true; return; }
            if (always.IsChecked == true) { var settings = EditorSettings.Load(); settings.StartMockServers = true; settings.Save(); }
            Close(true);
        };
        without.Click += (_, _) => Close(true);
        cancel.Click += (_, _) => Close(false);
        Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 10, MaxWidth = 480,
            Children =
            {
                new TextBlock { Text = $"The mock server of {instance} is not running", FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = $"Steps of this run call it (http://127.0.0.1:{port}) and fail without it.", FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Opacity = .8 },
                message, always,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, without, go } }
            }
        };
    }
}
