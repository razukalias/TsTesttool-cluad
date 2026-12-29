using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace LoadTestingTool.UI.DataEditor;

/// <summary>
/// The central settings the runner and dashboard share (appsettings.json): the global list of environments,
/// each instance's chosen environments, and the one "run in parallel" flag. Supplied by whoever hosts the editor.
/// </summary>
public interface IEnvironmentSettings
{
    /// <summary>The central settings file, when there is one (the sample instance registers its SQLite profile in it).</summary>
    string? SettingsFile => null;

    /// <summary>Every environment defined centrally.</summary>
    IReadOnlyList<string> Environments { get; }

    /// <summary>The environments an instance runs in; empty means all of them.</summary>
    IReadOnlyList<string> GetSelection(string instanceName);

    /// <summary>The central "run in parallel" flag.</summary>
    bool RunParallel { get; }

    /// <summary>Saves the chosen environments of one or more instances in one write. Returns null on success, otherwise why not.</summary>
    string? SaveSelections(IReadOnlyDictionary<string, IReadOnlyList<string>> selections);

    /// <summary>The instance's saved testcase selection ("0" or empty = all; otherwise "1,3-5") and step selection (empty = every enabled step, else {"1":["Step"]}).</summary>
    (string Testcases, string Steps) GetRunSelection(string instanceName);

    /// <summary>Saves which testcases and steps an instance runs. Returns null on success, otherwise why not.</summary>
    string? SaveRunSelection(string instanceName, string testcases, string stepsJson);

    /// <summary>The folder holding every instance folder, and the default workbook file name for a new instance.</summary>
    string InstancesRoot { get; }

    /// <summary>The folder of one instance (the Git tab connects it to a repository).</summary>
    string? InstanceFolder(string instance) => string.IsNullOrWhiteSpace(InstancesRoot) ? null : Path.Combine(InstancesRoot, instance);
    string WorkbookName { get; }

    /// <summary>Lists a new instance folder in appsettings.json, copying the settings of <paramref name="copyFrom"/> when given. Returns null on success, otherwise why not.</summary>
    string? RegisterInstance(string name, string? copyFrom);

    /// <summary>Renames an instance in appsettings.json (its settings move to the new name). Returns null on success, otherwise why not.</summary>
    string? RenameInstance(string oldName, string newName) => "Renaming suites is not supported here.";

    /// <summary>The central folder for workbook backups, or null when it is not known here.</summary>
    string? BackupFolder => null;

    /// <summary>Reads the settings file again after folders were renamed and returns the suites there are now (name and workbook).</summary>
    IReadOnlyList<(string Name, string Path)> ReloadSuites() => [];

    /// <summary>Takes an instance out of appsettings.json. Returns null on success, otherwise why not.</summary>
    string? UnregisterInstance(string name) => "Deleting suites is not supported here.";

    /// <summary>Replaces the central list of environment names (after an add or a remove) and drops removed names from every instance's selection. Returns null on success, otherwise why not.</summary>
    string? SaveEnvironmentList(IReadOnlyList<string> environments) => "Changing the environment list is not supported here.";

    /// <summary>Saves the central parallel flag. Returns null on success, otherwise why not.</summary>
    string? SaveRunParallel(bool value);

    /// <summary>The row-execution settings. For <c>null</c> (global) the effective root values with defaults; for an instance only what it overrides (null = inherits the global value).</summary>
    ExecutionValues GetExecution(string? instance) => ExecutionValues.Defaults;

    /// <summary>
    /// Saves one execution setting (key: RowsExecutionMode, MaxParallelRows, Iterations, ParallelRowStartIntervalMs, IterationIntervalMs).
    /// For an instance a null value removes the override. For the global scope the value goes to the root of appsettings.json and every instance override of that key is removed.
    /// Returns null on success, otherwise why not.
    /// </summary>
    string? SaveExecution(string? instance, string key, string? value) => "Execution settings are not available here.";

    /// <summary>The authentication profiles: for <c>null</c> the global ones, for an instance only its own (they win over the global ones of the same name).</summary>
    LoadTestingTool.Execution.AuthSettings GetAuth(string? instance) => new();

    /// <summary>Saves the profiles and the default of the global scope or of one instance. Returns null on success, otherwise why not.</summary>
    string? SaveAuth(string? instance, LoadTestingTool.Execution.AuthSettings settings) => "Authentication settings are not available here.";

    /// <summary>Where the rows go (this PC or agents): for <c>null</c> the global settings, for an instance its own or null when it uses the global ones.</summary>
    LoadTestingTool.Domain.AgentRunSettings? GetAgents(string? instance) => instance is null ? new() : null;

    /// <summary>Saves them; null for an instance removes its own (it uses the global ones). Returns null on success, otherwise why not.</summary>
    string? SaveAgents(string? instance, LoadTestingTool.Domain.AgentRunSettings? settings) => "Agent settings are not available here.";

    /// <summary>The load profile (ramp-up, pacing, run for, requests per second): for <c>null</c> the global one, for an instance its own or null when it uses the global one.</summary>
    LoadProfileSettings? GetLoadProfile(string? instance) => instance is null ? new() : null;

    /// <summary>Saves it; null for an instance removes its own. Returns null on success, otherwise why not.</summary>
    string? SaveLoadProfile(string? instance, LoadProfileSettings? settings) => "Load profile settings are not available here.";

    /// <summary>The shared folder of the agents (AgentShare in appsettings.json).</summary>
    string AgentShare => string.Empty;
    string? SaveAgentShare(string path) => "Agent settings are not available here.";
}

/// <summary>One environment with a tick box, in an instance's or the global environment drop-down.</summary>
public sealed partial class EnvironmentChoice(string name, Action<EnvironmentChoice> changed) : ObservableObject
{
    private bool _silent;

    public string Name { get; } = name;

    [ObservableProperty] private bool _isChosen;

    partial void OnIsChosenChanged(bool value)
    {
        if (!_silent) changed(this);
    }

    internal void SetSilently(bool value)
    {
        _silent = true;
        try { IsChosen = value; }
        finally { _silent = false; }
    }
}

/// <summary>How a load test runs over time (the settings-file keys of the same names).</summary>
public sealed class LoadProfileSettings
{
    public int RampUpSeconds { get; set; }
    public int PacingSeconds { get; set; }
    public int RunForMinutes { get; set; }
    public double TargetRequestsPerSecond { get; set; }
    public static readonly string[] Keys = ["RampUpSeconds", "PacingSeconds", "RunForMinutes", "TargetRequestsPerSecond"];
}
