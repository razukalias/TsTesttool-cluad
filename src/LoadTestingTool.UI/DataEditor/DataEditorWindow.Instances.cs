using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace LoadTestingTool.UI.DataEditor;

public partial class DataEditorWindow
{
    private void InitInstanceButtons()
    {
        if (this.FindControl<Button>("NewInstanceButton") is { } create) create.Click += async (_, _) => await NewInstanceAsync();
        if (this.FindControl<Button>("TidyUpButton") is { } tidy) tidy.Click += async (_, _) => { if (NewTidyWindow() is { } window) await window.ShowDialog(this); };
        if (this.FindControl<Button>("ExamplesButton") is { } examples) examples.Click += async (_, _) => await AddExampleAsync();
        if (this.FindControl<Button>("RefreshInstancesButton") is { } refresh) refresh.Click += (_, _) => RefreshInstancesNow();
        if (this.FindControl<Button>("DuplicateInstanceButton") is { } copy)
            copy.Click += async (_, _) => await DuplicateInstanceAsync(_shell.InstanceFor(_shell.SelectedNode));
        if (this.FindControl<Button>("OpenSeparateToolButton") is { } separate) separate.Click += (_, _) => OpenSelectedInSeparateWindow();
    }

    internal void RefreshInstancesNow()
    {
        var message = _shell.RefreshInstances();
        (_shell.Current ?? _shell.Instances.FirstOrDefault(i => i.Editor is not null)?.Editor)?.Notify(message, false);
    }

    /// <summary>Tools › Tidy up names and folders.</summary>
    internal SuiteTidyWindow? NewTidyWindow()
    {
        if (_shell.EnvironmentSettings is not { SettingsFile: { } file } settings) { _shell.Current?.Notify("Renaming suites is not available here.", true); return null; }
        return new SuiteTidyWindow(settings.InstancesRoot, settings.WorkbookName, file, settings.BackupFolder, _shell.WhyNoTidyNow, _shell.ReleaseAllFiles, () =>
        {
            var select = _shell.InstanceFor(_shell.SelectedNode)?.Name;
            _shell.ReplaceAll(settings.ReloadSuites(), select is null ? null : LoadTestingTool.Editing.SuiteNames.WithoutPrefix(select));
        });
    }

    /// <summary>Whether instances can be added here (not in a table opened in its own window).</summary>
    internal bool CanAddExamples => _shell.EnvironmentSettings is not null;

    /// <summary>Tools › Example instances: adds an example as a normal instance, selects its first testcase and starts its mock server when asked.</summary>
    internal async Task AddExampleAsync(string? type = null)
    {
        if (_shell.EnvironmentSettings is not { } settings) { _shell.Current?.Notify("Adding examples is not available here.", true); return; }
        var window = new ExampleInstancesWindow(settings.InstancesRoot, settings.WorkbookName, type);
        await window.ShowDialog(this);
        if (window.CreatedFolder is { } folder) await ShowExampleAsync(folder, window.StartServer);
    }

    internal async Task ShowExampleAsync(string folder, bool startServer)
    {
        var node = _shell.AddCreatedInstance(folder);
        if (node is null) return;
        if (node.CanLoad) _shell.EnsureLoaded(node);
        node.IsExpanded = true;
        if (node.Testcases.FirstOrDefault() is { } first) { first.IsExpanded = true; _shell.SelectedNode = first; }
        var hasServer = File.Exists(System.IO.Path.Combine(folder, LoadTestingTool.MockServer.SampleInstance.MockConfigFile));
        var failed = startServer && hasServer ? await (_shell.RunDetails?.StartMockServerAsync(folder) ?? Task.FromResult<string?>("it can be started from Tools › Mock server.")) : null;
        node.Editor?.Notify(failed is not null ? $"Added {node.Name}, but its mock server did not start: {failed}"
            : $"Added {node.Name}. {(startServer && hasServer ? "Its mock server is running. " : "")}Select the suite and press ▶ to run it.", failed is not null);
    }

    /// <summary>The same builder the dashboard uses: name and template, then a ready folder and workbook.</summary>
    internal async Task NewInstanceAsync()
    {
        if (_shell.EnvironmentSettings is not { } settings) { _shell.Current?.Notify("Creating suites is not available here.", true); return; }
        var builder = new InstanceBuilderWindow(settings.InstancesRoot, settings.WorkbookName) { SettingsFile = settings.SettingsFile };
        await builder.ShowDialog(this);
        if (string.IsNullOrWhiteSpace(builder.CreatedFolder)) return;
        var node = _shell.AddCreatedInstance(builder.CreatedFolder);
        if (node is null) return;
        if (node.CanLoad) _shell.EnsureLoaded(node);
        node.IsExpanded = true;
        if (node.Testcases.FirstOrDefault() is { } first) { first.IsExpanded = true; _shell.SelectedNode = (object?)first.StepNodes.FirstOrDefault() ?? first; }
        node.Editor?.Notify($"Created suite {node.Name} with testcase {node.Testcases.FirstOrDefault()?.Name}. Add more testcases with the + beside it.", false);
        if (builder.RecordStep is { } record) StartRecording(record);
    }

    internal async Task DuplicateInstanceAsync(InstanceNode? source)
    {
        if (source is null) { _shell.Current?.Notify("Select a suite (or something inside it) to duplicate.", true); return; }
        if (_shell.EnvironmentSettings is not { } settings) { _shell.Current?.Notify("Duplicating suites is not available here.", true); return; }
        var name = await AskNameAsync($"Duplicate {source.Name}", "Name of the copy. It gets its own folder with the workbook, templates and files; results, logs and history are not copied.",
            InstanceOperations.SuggestCopyName(settings.InstancesRoot, source.Name), n => InstanceOperations.CheckName(settings.InstancesRoot, n));
        if (name is null) return;
        _shell.DuplicateInstance(source, name);
    }

    internal async Task RenameInstanceAsync(InstanceNode? instance)
    {
        if (instance is null || _shell.EnvironmentSettings is not { } settings) return;
        var name = await AskNameAsync($"Rename {instance.Name}", "The new name of the suite. Its folder (workbook, templates, files, results) and its settings are renamed with it. Save open changes first.", instance.Name,
            n => n.Equals(instance.Name, StringComparison.Ordinal) ? "Enter a different name." : InstanceOperations.CheckName(settings.InstancesRoot, n), "Rename");
        if (name is null) return;
        _shell.RenameInstance(instance, name);
    }

    internal async Task DeleteInstanceAsync(InstanceNode? instance)
    {
        if (instance is null) return;
        var folder = System.IO.Path.GetDirectoryName(instance.Path);
        if (!await ConfirmWindow.AskAsync(this, $"Delete {instance.Name}", $"This deletes the whole folder of {instance.Name} for good: workbook, templates, files, results, logs and history ({folder}), and its settings. There is no undo.", "Delete suite")) return;
        _shell.DeleteInstance(instance);
    }

    private async Task<string?> AskNameAsync(string title, string message, string suggestion, Func<string, string?> check, string confirm = "Create copy")
    {
        var input = new TextBox { Text = suggestion, MinWidth = 360 };
        var error = new TextBlock { FontSize = 11, Foreground = Palette.Brush("#FF7A7A"), TextWrapping = TextWrapping.Wrap };
        var ok = new Button { Content = confirm, Classes = { "accent" } };
        var cancel = new Button { Content = "Cancel", Margin = new Thickness(0, 0, 8, 0) };
        var dialog = new Window
        {
            Title = title, SizeToContent = SizeToContent.WidthAndHeight, WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false, Background = Palette.Brush("#0B1626"),
            Content = new StackPanel
            {
                Margin = new Thickness(20), Spacing = 8, MaxWidth = 460,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Palette.Brush("#E3EDF9") },
                    new TextBlock { Text = message, FontSize = 11, Foreground = Palette.Brush("#8EA4BC"), TextWrapping = TextWrapping.Wrap },
                    input, error,
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } }
                }
            }
        };
        string? result = null;
        void Accept()
        {
            var name = (input.Text ?? string.Empty).Trim();
            if (check(name) is { } problem) { error.Text = problem; return; }
            result = name;
            dialog.Close();
        }
        ok.Click += (_, _) => Accept();
        cancel.Click += (_, _) => dialog.Close();
        input.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Accept(); e.Handled = true; } };
        await dialog.ShowDialog(this);
        return result;
    }
}
