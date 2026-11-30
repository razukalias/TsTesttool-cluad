using System.Text.Json;

namespace LoadTestingTool.UI.CentralRerun;

public enum FailedStepRule { OldData, FreshData }
public enum AfterStepsRule { FreshData, OldData, DoNotRun }
public enum BeforeStepsRule { DoNotRun, RunOldData, RunFreshData }
public enum UnknownStepRule { FreshData, OldData }

/// <summary>The user's defaults for which steps a failed row re-runs and with which data. Used by the Re-run center and the Re-run… window; every step can still be changed by hand.</summary>
public sealed record RerunRules(FailedStepRule FailedStep = FailedStepRule.OldData, AfterStepsRule After = AfterStepsRule.FreshData,
    BeforeStepsRule Before = BeforeStepsRule.DoNotRun, UnknownStepRule Unknown = UnknownStepRule.FreshData)
{
    public static RerunRules Defaults { get; } = new();

    /// <summary>Tests point this at a temporary file so they never touch the user's settings.</summary>
    public static string? SettingFileOverride { get; set; }
    private static string SettingFile => SettingFileOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DataEngine", "rerun-rules.json");

    /// <summary>The saved rules, or the defaults when nothing (or something unreadable) is saved.</summary>
    public static RerunRules Current
    {
        get
        {
            try { return File.Exists(SettingFile) ? JsonSerializer.Deserialize<RerunRules>(File.ReadAllText(SettingFile), Options) ?? Defaults : Defaults; }
            catch { return Defaults; }
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingFile)!);
            File.WriteAllText(SettingFile, JsonSerializer.Serialize(this, Options));
        }
        catch { /* the rules are a convenience; a read-only profile just keeps the defaults */ }
    }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
}
