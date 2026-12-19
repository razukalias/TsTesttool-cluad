using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using LoadTestingTool.Execution.LocalAi;
using LoadTestingTool.UI.DataEditor;

namespace LoadTestingTool.UI;

/// <summary>
/// "Local AI…": whether the local AI helps on this PC (off by default), whether the runs keep examples, and "Train on my runs" per instance.
/// Everything runs on this PC; nothing is sent anywhere.
/// </summary>
public sealed class LocalAiWindow : Window
{
    private readonly IEnvironmentSettings? _settings;
    private readonly StackPanel _instances = new() { Spacing = 6, Tag = "local-ai-instances" };
    private readonly StackPanel _builtInPanel = new() { Spacing = 6, Margin = new Thickness(24, 0, 0, 4), Tag = "local-ai-builtin" };
    private readonly StackPanel _serverPanel = new() { Spacing = 6, Margin = new Thickness(24, 0, 0, 4), Tag = "local-ai-server" };
    private readonly TextBlock _modelState = new() { TextWrapping = TextWrapping.Wrap, Tag = "local-ai-model-state" };
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 1000, Height = 8, IsVisible = false, Tag = "local-ai-progress" };
    private readonly Button _install = new() { Content = "Install", Classes = { "primary" }, Tag = "local-ai-install" };
    private readonly Button _installFolder = new() { Content = "Install from a folder…", Tag = "local-ai-install-folder" };
    private readonly Button _cancel = new() { Content = "Cancel", IsVisible = false, Tag = "local-ai-cancel" };
    private readonly Button _uninstall = new() { Content = "Uninstall", Tag = "local-ai-uninstall" };
    private readonly Button _openFolder = new() { Content = "Open folder", Tag = "local-ai-open-folder" };
    private readonly TextBlock _fallback = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Tag = "local-ai-fallback", Foreground = Palette.Brush("#F5C26B") };
    private CancellationTokenSource? _installing;
    private bool _confirmUninstall;
    private readonly TextBox _address = new() { Tag = "local-ai-address", MinWidth = 360 };
    private readonly TextBox _model = new() { Tag = "local-ai-model", MinWidth = 360 };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, Opacity = .85, Tag = "local-ai-message" };

    public LocalAiWindow(IEnvironmentSettings? settings)
    {
        _settings = settings;
        Title = "Local AI"; Width = 760; Height = 760;
        var current = LocalAiSettings.Current;
        RadioButton Mode(string text, string tip, LocalAiMode mode, bool enabled = true)
        {
            var radio = new RadioButton { Content = text, GroupName = "local-ai-mode", IsChecked = current.Mode == mode, IsEnabled = enabled, Tag = "local-ai-" + mode };
            ToolTip.SetTip(radio, tip);
            radio.IsCheckedChanged += (_, _) => { if (radio.IsChecked == true) Save(s => s.Mode = mode); };
            return radio;
        }
        var keep = new CheckBox { Content = "Keep the choices of runs that went right as examples (in each instance's LocalAI folder)", IsChecked = current.KeepExamples, Tag = "local-ai-keep" };
        keep.IsCheckedChanged += (_, _) => Save(s => s.KeepExamples = keep.IsChecked == true);
        var learnNoise = new CheckBox { Content = "Learn from Use / Keep on the noise suggestions of a hybrid recording", IsChecked = current.LearnNoise, Tag = "local-ai-learn-noise" };
        ToolTip.SetTip(learnNoise, "A path you keep is not suggested again; a path you use teaches the tool other requests like it (the same file with other numbers, the same word). Per instance, in its LocalAI folder.");
        learnNoise.IsCheckedChanged += (_, _) => Save(s => s.LearnNoise = learnNoise.IsChecked == true);
        _address.Text = current.ModelAddress; _model.Text = current.ModelName;
        _address.LostFocus += (_, _) => SaveModel();
        _model.LostFocus += (_, _) => SaveModel();
        var test = new Button { Content = "Test", Tag = "local-ai-test" };
        ToolTip.SetTip(test, "Built in: loads the model and asks it a short question (shows how long it takes). Server: asks the server which models it has.");
        test.Click += async (_, _) =>
        {
            SaveModel();
            test.IsEnabled = false; _message.Text = "Asking the model server…";
            if (LocalAiSettings.Current.Source == ModelSource.BuiltIn && BuiltInModel.IsInstalled) _message.Text = "Loading the model and asking it a short question…";
            var result = await LocalLanguageModel.CheckAsync(LocalAiSettings.Current);
            _message.Text = result.Text; test.IsEnabled = true;
        };
        _serverPanel.Children.Add(new TextBlock { Text = "Easiest: install Ollama, run  ollama pull phi4-mini , keep the address below. Only this PC and private network addresses are allowed.", TextWrapping = TextWrapping.Wrap, Opacity = .8, FontSize = 12 });
        _serverPanel.Children.Add(Labelled("Address", _address));
        _serverPanel.Children.Add(Labelled("Model", _model));
        ToolTip.SetTip(_install, $"Downloads {BuiltInModel.DisplayName} once ({BuiltInModel.Size(BuiltInModel.TotalBytes)}) from Hugging Face, checks every file and keeps it on this PC. A stopped download goes on where it stopped. Only the model is downloaded; nothing of your runs is sent.");
        ToolTip.SetTip(_installFolder, "For a PC without internet: choose a folder with the model's files (copied from a PC that has it installed, or downloaded elsewhere).");
        ToolTip.SetTip(_uninstall, "Deletes the model from this PC and frees its disk space. Explain in words is then off until you install it again.");
        _install.Click += async (_, _) => await RunInstall(p => BuiltInModel.InstallAsync(p, _installing!.Token));
        _installFolder.Click += async (_, _) =>
        {
            var picked = await StorageProvider.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions { Title = "Folder with the model's files", AllowMultiple = false });
            if (picked.FirstOrDefault()?.TryGetLocalPath() is { } folder) await InstallFromFolder(folder);
        };
        _cancel.Click += (_, _) => _installing?.Cancel();
        _uninstall.Click += (_, _) => Uninstall();
        ToolTip.SetTip(_openFolder, "Opens the model's folder.");
        _openFolder.Click += (_, _) => { try { SystemDefaultFileOpener.Open(BuiltInModel.Folder); } catch (Exception) { } };
        _builtInPanel.Children.Add(_modelState);
        _builtInPanel.Children.Add(_progress);
        _builtInPanel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _install, _installFolder, _cancel, _openFolder, _uninstall } });
        _builtInPanel.Children.Add(_fallback);
        // an install from an earlier version in the user folder: moved beside Instances by itself, no second download
        if (BuiltInModel.HasOldInstall) Opened += async (_, _) => await MoveOldInstall();
        Closed += (_, _) => _installing?.Cancel();   // a stopped download goes on where it stopped next time
        var train = new Button { Content = "Train on my runs", Classes = { "primary" }, Tag = "local-ai-train" };
        ToolTip.SetTip(train, "Teaches the classifier of every instance below from its own examples; takes seconds. The model is a small file in the instance's LocalAI folder.");
        train.Click += (_, _) => Train();
        var close = new Button { Content = "Close" }; close.Click += (_, _) => Close();
        var help = LoadTestingTool.UI.Manual.ManualHelp.IconButton(() => this, () => "local-ai", "Open the manual: Local AI");
        var head = new DockPanel { Children = { new TextBlock { Text = "Local AI", FontSize = 20, FontWeight = FontWeight.SemiBold } } };
        DockPanel.SetDock(help, Dock.Right); head.Children.Insert(0, help);
        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 10,
                Children =
                {
                    head,
                    new TextBlock { Text = "A small model on this PC that helps link the values of a hybrid load or WebFlow step: when a page holds the value at several places, it picks the one most like the browser's value and place. Every pick is still checked. Nothing is sent anywhere.", TextWrapping = TextWrapping.Wrap, Opacity = .85 },
                    new Border { Classes = { "card" }, Child = new StackPanel { Spacing = 6, Children =
                    {
                        new TextBlock { Text = "On this PC", Classes = { "section" } },
                        Mode("Off", "The tool works as without it: patterns, the same place, checks.", LocalAiMode.Off),
                        Mode("Smart linking", "The classifier picks among several candidates for a value; the row says \"chosen by the local AI\".", LocalAiMode.Linking),
                        Mode("Smart linking + explanations", "Also Explain in words in the Run Summary's Why rows failed: a language model on this PC (Phi-4-mini by default) explains a group of failed rows from the error and the comparison of one row.", LocalAiMode.LinkingAndExplanations),
                        keep,
                        learnNoise,
                    } } },
                    new Border { Classes = { "card" }, Child = new StackPanel { Spacing = 6, Children =
                    {
                        new TextBlock { Text = "Language model for Explain in words", Classes = { "section" } },
                        Source("Built into the app: " + BuiltInModel.DisplayName, "Runs inside this program; install it once below. Nothing else to install or start.", ModelSource.BuiltIn),
                        _builtInPanel,
                        Source("A model server on this PC or in your own network (Ollama, Foundry Local, LM Studio)", "For a PC that already runs a model server, or one model server for the team in your own network.", ModelSource.Server),
                        _serverPanel,
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { test } },
                    } } },
                    new Border { Classes = { "card" }, Child = new StackPanel { Spacing = 8, Children =
                    {
                        new DockPanel { Children = { new TextBlock { Text = "What it has learned", Classes = { "section" }, VerticalAlignment = VerticalAlignment.Center } } },
                        _instances,
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { train } },
                    } } },
                    _message,
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { close } },
                },
            },
        };
        ShowInstances();
        ShowModel();
    }

    private void Save(Action<LocalAiSettings> change)
    {
        var settings = LocalAiSettings.Current;
        var copy = settings.Copy();
        change(copy);
        try { copy.Save(); _message.Text = copy.Mode == LocalAiMode.Off ? "Off: the tool works as without it." : copy.Explanations ? "On for the next runs on this PC; Explain in words is in the Run Summary's Why rows failed." : "On for the next runs on this PC."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _message.Text = "Could not save: " + ex.Message; }
    }

    private RadioButton Source(string text, string tip, ModelSource source)
    {
        var radio = new RadioButton { Content = text, GroupName = "local-ai-source", IsChecked = LocalAiSettings.Current.Source == source, Tag = "local-ai-source-" + source };
        ToolTip.SetTip(radio, tip);
        radio.IsCheckedChanged += (_, _) => { if (radio.IsChecked == true) { Save(s => s.Source = source); ShowModel(); } };
        return radio;
    }

    /// <summary>The built-in model's state and which buttons apply; which panel (built in or server) is shown.</summary>
    internal void ShowModel()
    {
        var builtIn = LocalAiSettings.Current.Source == ModelSource.BuiltIn;
        _builtInPanel.IsVisible = builtIn;
        _serverPanel.IsVisible = !builtIn;
        var busy = _installing is not null;
        var installed = BuiltInModel.IsInstalled;
        var onDisk = BuiltInModel.SizeOnDisk();
        if (!busy)
            _modelState.Text = installed ? $"Installed ({BuiltInModel.Size(onDisk)}) in {BuiltInModel.Folder}."
                : onDisk > 0 ? $"Not installed: {BuiltInModel.Size(onDisk)} of {BuiltInModel.Size(BuiltInModel.TotalBytes)} downloaded. Install goes on from there."
                : $"Not installed. Install downloads it once: {BuiltInModel.Size(BuiltInModel.TotalBytes)}, into {Path.GetDirectoryName(BuiltInModel.Folder)}. It needs about 5 GB of free memory while it answers.";
        _fallback.IsVisible = BuiltInModel.FellBack;
        _fallback.Text = BuiltInModel.FellBack ? "The app's folder can't be written to, so the model goes to your user folder instead." : string.Empty;
        _openFolder.IsVisible = !busy && onDisk > 0;
        _install.IsVisible = !installed && !busy;
        _install.Content = onDisk > 0 && !installed ? "Continue install" : "Install";
        _installFolder.IsVisible = !installed && !busy;
        _cancel.IsVisible = busy;
        _uninstall.IsVisible = !busy && onDisk > 0;
        _uninstall.Content = _confirmUninstall ? $"Click again to delete {BuiltInModel.Size(onDisk)}" : installed ? "Uninstall" : "Delete the partial download";
        _progress.IsVisible = busy;
    }

    internal async Task MoveOldInstall()
    {
        await RunInstall(p => BuiltInModel.MoveOldInstallAsync(p, _installing!.Token));
        if (BuiltInModel.IsInstalled) _message.Text = $"Moved the model from your user folder to {BuiltInModel.Folder}.";
    }

    internal Task InstallFromFolder(string folder) => RunInstall(p => BuiltInModel.InstallFromFolderAsync(folder, p, _installing!.Token));

    private async Task RunInstall(Func<IProgress<InstallProgress>, Task> work)
    {
        if (_installing is not null) return;
        _installing = new CancellationTokenSource();
        _confirmUninstall = false;
        ShowModel();
        var progress = new Progress<InstallProgress>(p =>
        {
            _progress.Value = p.Total > 0 ? p.Done * 1000.0 / p.Total : 0;
            _modelState.Text = $"{p.Stage} {p.File}: {BuiltInModel.Size(p.Done)} of {BuiltInModel.Size(p.Total)}";
        });
        try
        {
            await work(progress);
            _message.Text = $"Installed {BuiltInModel.DisplayName}. Explain in words uses it" + (LocalAiSettings.Current.Explanations ? "." : " when you choose Smart linking + explanations above.");
        }
        catch (OperationCanceledException) { _message.Text = "Stopped. Install goes on where it stopped."; }
        catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException) { _message.Text = "Not installed: " + ex.Message; }
        finally
        {
            _installing.Dispose();
            _installing = null;
            ShowModel();
        }
    }

    private void Uninstall()
    {
        if (!_confirmUninstall) { _confirmUninstall = true; ShowModel(); return; }
        _confirmUninstall = false;
        try { _message.Text = $"Uninstalled: {BuiltInModel.Size(BuiltInModel.Uninstall())} freed."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _message.Text = "Could not delete everything (is the model in use?): " + ex.Message; }
        ShowModel();
    }

    private void SaveModel()
    {
        var address = (_address.Text ?? string.Empty).Trim();
        var model = (_model.Text ?? string.Empty).Trim();
        if (address.Length == 0) address = LocalLanguageModel.DefaultAddress;
        if (model.Length == 0) model = LocalLanguageModel.DefaultModel;
        if (address == LocalAiSettings.Current.ModelAddress && model == LocalAiSettings.Current.ModelName) return;
        if (!LocalLanguageModel.IsLocal(address, out var why)) { _message.Text = "Not saved: " + why + "."; _address.Text = LocalAiSettings.Current.ModelAddress; return; }
        Save(s => { s.ModelAddress = address; s.ModelName = model; });
    }

    private static Control Labelled(string label, Control control)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("80,*") };
        grid.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(control, 1); grid.Children.Add(control);
        return grid;
    }

    private IEnumerable<string> InstanceFolders() =>
        _settings is { InstancesRoot: { Length: > 0 } root } && Directory.Exists(root) ? Directory.GetDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase) : [];

    private void ShowInstances()
    {
        _instances.Children.Clear();
        foreach (var folder in InstanceFolders())
        {
            var examples = File.Exists(LinkClassifier.ExamplesPath(folder)) ? File.ReadLines(LinkClassifier.ExamplesPath(folder)).Count() : 0;
            var trained = LinkClassifier.For(folder).TrainedOn;
            var choices = NoiseLearning.Load(folder);
            if (examples == 0 && trained == 0 && choices.Count == 0) continue;
            var text = $"{Path.GetFileName(folder)}: {examples} example(s), " + (trained > 0 ? $"trained on {trained}" : "not trained yet (starting weights)")
                + (choices.Count > 0 ? $"; noise: {choices.Count(c => c.Used)} left out, {choices.Count(c => !c.Used)} kept" : string.Empty);
            var line = new DockPanel { Tag = "local-ai-instance-line" };
            if (choices.Count > 0)
            {
                var forget = new Button { Content = "Forget noise choices", FontSize = 11, Padding = new Thickness(8, 2), Tag = "local-ai-forget-noise" };
                ToolTip.SetTip(forget, "Forgets what Use and Keep taught the tool for this instance; the rules' suggestions stay.");
                var instance = folder;
                forget.Click += (_, _) => { NoiseLearning.Forget(instance); ShowInstances(); };
                DockPanel.SetDock(forget, Dock.Right); line.Children.Add(forget);
            }
            line.Children.Add(new TextBlock { Text = text, Tag = "local-ai-instance", TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            _instances.Children.Add(line);
        }
        if (_instances.Children.Count == 0)
            _instances.Children.Add(new TextBlock { Text = "No examples yet. With Smart linking on, runs where a value had several candidates and that went right add examples; Use and Keep on noise suggestions add noise choices.", TextWrapping = TextWrapping.Wrap, Opacity = .75 });
    }

    private void Train()
    {
        var lines = new List<string>();
        foreach (var folder in InstanceFolders().Where(f => File.Exists(LinkClassifier.ExamplesPath(f))))
        {
            var (count, right) = LinkClassifier.TrainInstance(folder);
            lines.Add($"{Path.GetFileName(folder)}: trained on {count} example(s); it now picks {right} of them right.");
        }
        _message.Text = lines.Count == 0 ? "Nothing to train on yet." : string.Join("\n", lines);
        ShowInstances();
    }
}
