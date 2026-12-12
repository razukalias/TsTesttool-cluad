using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LoadTestingTool.Execution.Agents;
using LoadTestingTool.UI.DataEditor;

namespace LoadTestingTool.UI;

/// <summary>"Agents…": the shared folder the agents use, which agents there are (online, version, what they run now), the command to start one, and remove / stop.</summary>
public sealed class AgentsWindow : Window
{
    private readonly IEnvironmentSettings _settings;
    private readonly TextBox _share = new() { Watermark = @"\\server\tst-share", Tag = "agents-share", MinWidth = 420 };
    private readonly StackPanel _list = new() { Spacing = 4, Tag = "agents-list" };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, Opacity = .8, Tag = "agents-window-message" };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };

    public AgentsWindow(IEnvironmentSettings settings)
    {
        _settings = settings;
        Title = "Agents"; Width = 820; Height = 560;
        _share.Text = settings.AgentShare;
        var save = new Button { Content = "Save", Tag = "agents-share-save" };
        save.Click += (_, _) => { _message.Text = _settings.SaveAgentShare(_share.Text ?? string.Empty) ?? (Directory.Exists(_share.Text) ? "Saved." : "Saved, but this PC cannot reach that folder now."); Refresh(); };
        var copy = new Button { Content = "Copy start command", Tag = "agents-copy-command" };
        copy.Click += async (_, _) => { if (Clipboard is { } clipboard) await clipboard.SetTextAsync(StartCommand(_share.Text ?? string.Empty)); _message.Text = "Copied. Run it on the VM (in a folder with this program, the same version)."; };
        var install = new Button { Content = "Copy install command", Tag = "agents-copy-install" };
        ToolTip.SetTip(install, "The agent then starts by itself when someone signs in to Windows on that VM (a scheduled task, not a service: a service has no desktop for browsers and Desktop steps). Remove it with --uninstall-agent.");
        install.Click += async (_, _) => { if (Clipboard is { } clipboard) await clipboard.SetTextAsync(StartCommand(_share.Text ?? string.Empty).Replace("--agent", "--install-agent")); _message.Text = "Copied. Run it once on the VM; the agent then starts when you sign in there (keep the VM signed in, with the screen unlocked, for visible browsers and Desktop steps)."; };
        var close = new Button { Content = "Close" }; close.Click += (_, _) => Close();
        var top = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 8,
            Children =
            {
                new TextBlock { Text = "Agents", FontSize = 20, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = "An agent is this program on another computer (a VM or test PC) started with --agent. The app and the agents meet in a shared folder: the app puts the parts of a run there, the agents take them and write their events and results back. Choose per instance where its rows run: ✎ next to the instance → Agents.", TextWrapping = TextWrapping.Wrap, Opacity = .75 },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new TextBlock { Text = "Shared folder", VerticalAlignment = VerticalAlignment.Center }, _share, save, copy, install } },
                new TextBlock { Text = "Name · status · version · running now", Opacity = .6, FontSize = 12 },
            },
        };
        var bottom = new StackPanel { Margin = new Thickness(14, 0, 14, 14), Spacing = 6, Children = { _message, new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { close } } } };
        var layout = new DockPanel();
        DockPanel.SetDock(top, Dock.Top); DockPanel.SetDock(bottom, Dock.Bottom);
        layout.Children.Add(top); layout.Children.Add(bottom);
        layout.Children.Add(new ScrollViewer { Content = _list, Margin = new Thickness(14, 0) });
        Content = layout;
        _timer.Tick += (_, _) => Refresh();
        Opened += (_, _) => { Refresh(); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
    }

    internal static string StartCommand(string share) => $"LoadTestingTool.exe --agent --share \"{(share.Length == 0 ? @"\\server\tst-share" : share)}\" --name %COMPUTERNAME% --max-jobs 1";

    internal void Refresh()
    {
        _list.Children.Clear();
        var root = _share.Text?.Trim() ?? string.Empty;
        if (root.Length == 0) { _list.Children.Add(new TextBlock { Text = "Set the shared folder first.", Opacity = .7 }); return; }
        if (!Directory.Exists(root)) { _list.Children.Add(new TextBlock { Text = $"This PC cannot reach {root}.", Foreground = Brushes.OrangeRed }); return; }
        var share = new AgentShare(root);
        var agents = share.Agents(all: true);
        if (agents.Count == 0) { _list.Children.Add(new TextBlock { Text = "No agent has spoken here yet. Start one with the command above.", Opacity = .7 }); return; }
        foreach (var agent in agents)
        {
            var status = agent.Online ? (agent.Running.Count > 0 ? "busy" : "online") : $"offline (last seen {agent.LastSeen.ToLocalTime():dd MMM HH:mm:ss})";
            var color = !agent.Online ? "#8A8A8A" : agent.Version != AgentShare.Version ? "#E0A030" : agent.Running.Count > 0 ? "#3A8DDE" : "#2E8B57";
            var running = agent.Running.Count == 0 ? "—" : string.Join(", ", agent.Running.Select(r => { var bits = r.Split('|'); return bits.Length > 1 && int.TryParse(bits[1], out var part) ? $"{bits[0]} part {part + 1}" : bits[0]; }));
            var text = new TextBlock { Text = $"●  {agent.Name}  ·  {status}  ·  {agent.Machine}  ·  version {agent.Version}{(agent.Version != AgentShare.Version ? " (not this app's version: it takes no part)" : string.Empty)}  ·  {running}", Foreground = new SolidColorBrush(Color.Parse(color)), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            var stop = new Button { Content = "Stop its jobs", Tag = "agents-stop-" + agent.Name, IsEnabled = agent.Online && agent.Running.Count > 0 };
            var name = agent.Name;
            stop.Click += (_, _) => { try { File.WriteAllText(share.AgentStopFile(name), "stop"); _message.Text = $"Asked {name} to stop its jobs."; } catch (Exception ex) { _message.Text = ex.Message; } };
            var remove = new Button { Content = "Remove", Tag = "agents-remove-" + agent.Name, IsEnabled = !agent.Online };
            remove.Click += (_, _) => { try { File.Delete(share.AgentFile(name)); _message.Text = $"Removed {name} from the list."; Refresh(); } catch (Exception ex) { _message.Text = ex.Message; } };
            var row = new DockPanel { Margin = new Thickness(0, 2) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { stop, remove } };
            DockPanel.SetDock(buttons, Dock.Right);
            row.Children.Add(buttons); row.Children.Add(text);
            _list.Children.Add(row);
        }
    }
}
