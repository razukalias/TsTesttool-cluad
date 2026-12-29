namespace LoadTestingTool.UI.DataEditor;

// Adding and duplicating whole instances from the tree.
public sealed partial class EditorShellViewModel
{
    /// <summary>The instance a tree node belongs to.</summary>
    public InstanceNode? InstanceFor(object? node) => node switch
    {
        InstanceNode instance => instance,
        TestcaseItem testcase => Instances.FirstOrDefault(i => i.Testcases.Contains(testcase)),
        StepNode step => Instances.FirstOrDefault(i => i.Testcases.Contains(step.Owner)),
        _ => null
    };

    /// <summary>Shows a freshly created or copied instance folder in the tree and selects it.</summary>
    public InstanceNode? AddInstance(string name, string folder)
    {
        var workbook = InstanceOperations.FindWorkbook(folder, _environmentSettings?.WorkbookName ?? LoadTestingTool.Editing.SuiteNames.Workbook);
        if (workbook is null) { Current?.Notify($"{name} has no workbook (.xlsx) to open.", true); return null; }
        InstanceOperations.EnsureFolders(folder);
        var node = NewNode(name, workbook);
        Load(node);
        RebuildGlobalEnvironments();
        SelectedNode = node.Editor?.SelectedTestcase is { } first ? first : node;
        return node;
    }

    private InstanceNode NewNode(string name, string workbook)
    {
        var node = new InstanceNode(name, workbook);
        node.WorkbookSaved += saved => WorkbookSaved?.Invoke(saved);
        Instances.Add(node);
        if (_environmentSettings is { } settings)
        {
            node.LoadEnvironments(settings);
            node.EnvironmentsChanged += OnInstanceEnvironmentsChanged;
            node.EnvironmentProblem += OnEnvironmentProblem;
            AttachExecution(node);
        }
        return node;
    }

    /// <summary>Why the folders of the suites cannot be renamed now (a run, unsaved changes), or null.</summary>
    internal string? WhyNoTidyNow()
    {
        if (Instances.Where(i => i.IsBusy).Select(i => i.Name).ToList() is { Count: > 0 } running) return $"{string.Join(", ", running)}: wait until the run is done, or stop it.";
        if (Instances.Where(i => i.Editor?.HasUnsavedChanges == true).Select(i => i.Name).ToList() is { Count: > 0 } unsaved) return $"{string.Join(", ", unsaved)}: save the changes first (Ctrl+S).";
        return null;
    }

    /// <summary>Lets go of everything that keeps a file or folder of a suite open: watched templates, mock servers, databases.</summary>
    internal void ReleaseAllFiles()
    {
        foreach (var node in Instances) node.Editor?.ReleaseFiles();
        InstanceMockServers.StopAll();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    /// <summary>Fills the tree again from these suites (after their folders got other names).</summary>
    internal void ReplaceAll(IReadOnlyList<(string Name, string Path)> suites, string? select)
    {
        foreach (var node in Instances) node.Editor?.ReleaseFiles();
        Instances.Clear();
        foreach (var (name, path) in suites) { var node = NewNode(name, path); if (!_lazyLoading) Load(node); }
        RebuildGlobalEnvironments();
        var start = Instances.FirstOrDefault(i => i.Name.Equals(select, StringComparison.OrdinalIgnoreCase)) ?? Instances.FirstOrDefault();
        if (start is not null && start.Editor is null) Load(start);
        SelectedNode = start?.Editor?.SelectedTestcase is { } first ? first : start;
    }

    /// <summary>Copies an instance's folder under a new name, registers it, and shows it. Unsaved edits are not in the copy, so they must be saved first.</summary>
    public InstanceNode? DuplicateInstance(InstanceNode source, string newName)
    {
        if (_environmentSettings is not { } settings) return null;
        if (source.Editor?.HasUnsavedChanges == true) { source.Editor.Notify($"{source.Name} has unsaved changes. Save it first so the copy includes them.", true); return null; }
        var root = settings.InstancesRoot;
        newName = newName.Trim();
        if (InstanceOperations.CheckName(root, newName) is { } problem) { Current?.Notify(problem, true); return null; }
        var target = System.IO.Path.Combine(root, newName);
        try { InstanceOperations.CopyFolder(System.IO.Path.GetDirectoryName(source.Path)!, target); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Current?.Notify($"Could not copy {source.Name}: {ex.Message}", true); return null; }
        if (settings.RegisterInstance(newName, source.Name) is { } failed) { Current?.Notify(failed, true); return null; }
        var node = AddInstance(newName, target);
        node?.Editor?.Notify($"Copied {source.Name} as {newName} (workbook, templates and files; no results, logs or history).", false);
        return node;
    }

    /// <summary>Renames an instance: its folder, its entry in appsettings.json (settings move along), and its place in the tree. Unsaved edits must be saved first.</summary>
    public InstanceNode? RenameInstance(InstanceNode node, string newName)
    {
        if (_environmentSettings is not { } settings) return null;
        newName = newName.Trim();
        if (node.IsBusy) { Current?.Notify($"{node.Name} is running. Rename it when the run is done.", true); return null; }
        if (node.Editor?.HasUnsavedChanges == true) { node.Editor.Notify($"{node.Name} has unsaved changes. Save it first, then rename it.", true); return null; }
        if (InstanceOperations.CheckName(settings.InstancesRoot, newName) is { } problem) { Current?.Notify(problem, true); return null; }
        var oldFolder = System.IO.Path.GetDirectoryName(node.Path)!;
        var newFolder = System.IO.Path.Combine(settings.InstancesRoot, newName);
        var workbookName = System.IO.Path.GetFileName(node.Path);
        InstanceMockServers.Stop(oldFolder);   // it reads files of the folder
        node.Editor?.ReleaseFiles();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Move(oldFolder, newFolder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { node.Editor?.TakeFilesAgain(); Current?.Notify($"Could not rename {node.Name}: {ex.Message} (is a file of it open in another program?)", true); return null; }
        if (settings.RenameInstance(node.Name, newName) is { } failed) { Directory.Move(newFolder, oldFolder); Current?.Notify(failed, true); return null; }
        var index = Instances.IndexOf(node);
        Instances.Remove(node);
        var renamed = AddInstance(newName, newFolder);
        if (renamed is not null && index >= 0 && index < Instances.Count - 1) Instances.Move(Instances.Count - 1, index);
        renamed?.Editor?.Notify($"Renamed {node.Name} to {newName} (the folder with its workbook, templates and files, and its settings).", false);
        return renamed;
    }

    /// <summary>Deletes an instance for good: its whole folder (workbook, templates, files, results, logs) and its entry in appsettings.json.</summary>
    public bool DeleteInstance(InstanceNode node)
    {
        if (_environmentSettings is not { } settings) return false;
        if (node.IsBusy) { Current?.Notify($"{node.Name} is running. Stop it before deleting.", true); return false; }
        var folder = System.IO.Path.GetDirectoryName(node.Path)!;
        var root = System.IO.Path.GetFullPath(settings.InstancesRoot).TrimEnd(System.IO.Path.DirectorySeparatorChar);
        if (!System.IO.Path.GetFullPath(folder).StartsWith(root + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        { Current?.Notify($"{node.Name} is not inside the suites folder, so it is not deleted from here.", true); return false; }
        InstanceMockServers.Stop(folder);
        node.Editor?.ReleaseFiles();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Current?.Notify($"Could not delete {node.Name}: {ex.Message}", true); return false; }
        var failed = settings.UnregisterInstance(node.Name);
        var index = Instances.IndexOf(node);
        Instances.Remove(node);
        if (SelectedNode is null || InstanceFor(SelectedNode) is null) SelectedNode = Instances.Count == 0 ? null : Instances[Math.Min(Math.Max(index, 0), Instances.Count - 1)];
        RebuildGlobalEnvironments();
        Current?.Notify(failed is null ? $"Deleted {node.Name}." : $"Deleted the folder of {node.Name}, but its entry in appsettings.json could not be removed: {failed}", failed is not null);
        return true;
    }

    /// <summary>Registers a folder created by the instance builder and shows it.</summary>
    public InstanceNode? AddCreatedInstance(string folder)
    {
        if (_environmentSettings is not { } settings) return null;
        var name = System.IO.Path.GetFileName(folder);
        if (settings.RegisterInstance(name, null) is { } failed) { Current?.Notify(failed, true); return null; }
        return AddInstance(name, folder);
    }

    /// <summary>
    /// Re-reads the instances folder: instance folders with a workbook that the tree does not show yet are added (and registered), and instances whose workbook is gone are removed
    /// unless they have unsaved edits. Missing standard folders are created. Returns a one-line summary.
    /// </summary>
    public string RefreshInstances()
    {
        if (_environmentSettings is not { } settings) return "Refreshing suites is not available here.";
        var root = settings.InstancesRoot;
        if (!Directory.Exists(root)) return $"The suites folder does not exist: {root}";
        var known = Instances.Select(i => System.IO.Path.GetFullPath(System.IO.Path.GetDirectoryName(i.Path)!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = new List<string>();
        var problems = new List<string>();
        foreach (var folder in Directory.GetDirectories(root).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var full = System.IO.Path.GetFullPath(folder);
            if (known.Contains(full) || InstanceOperations.FindWorkbook(full, settings.WorkbookName) is null) continue;
            var name = System.IO.Path.GetFileName(full);
            if (settings.RegisterInstance(name, null) is { } failed) { problems.Add($"{name}: {failed}"); continue; }
            if (AddInstance(name, full) is not null) added.Add(name);
        }
        var removed = new List<string>();
        var kept = new List<string>();
        foreach (var node in Instances.ToList())
        {
            if (File.Exists(node.Path)) { InstanceOperations.EnsureFolders(System.IO.Path.GetDirectoryName(node.Path)!); continue; }
            if (node.Editor?.HasUnsavedChanges == true) { kept.Add(node.Name); continue; }
            Instances.Remove(node); removed.Add(node.Name);
        }
        if (SelectedNode is null || (SelectedNode is InstanceNode sel && !Instances.Contains(sel))) SelectedNode = Instances.FirstOrDefault();
        var parts = new List<string>();
        parts.Add(added.Count == 0 && removed.Count == 0 ? "Suites are up to date." : $"Suites refreshed: {added.Count} added{(added.Count > 0 ? " (" + string.Join(", ", added) + ")" : "")}, {removed.Count} removed{(removed.Count > 0 ? " (" + string.Join(", ", removed) + ")" : "")}.");
        if (kept.Count > 0) parts.Add($"{string.Join(", ", kept)}: the workbook is gone but there are unsaved edits, so it stays until you save or close it.");
        if (problems.Count > 0) parts.Add("Could not add: " + string.Join("; ", problems));
        return string.Join(" ", parts);
    }
}
