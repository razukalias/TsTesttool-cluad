using System.Diagnostics;
using Avalonia.Threading;

namespace LoadTestingTool.UI.DataEditor;

public sealed partial class DataEditorViewModel
{
    private DispatcherTimer? _recoveryTimer;
    private int _recoveryEvery = 1;
    private int _recoveryWait;

    /// <summary>Writes a recovery copy of the unsaved edits now, or removes it when everything is saved. True when a copy was written.</summary>
    public bool SaveRecoveryNow()
    {
        if (IsOldVersion) return false;
        RecoveryStore.SaveTemplates(WorkbookPath, _templates?.Unsaved.Where(d => d.Text.Trim().Length > 0).ToDictionary(d => d.Relative, d => d.Text) ?? []);   // unsaved template texts too
        if (!IsDirty) { RecoveryStore.Delete(WorkbookPath); return HasUnsavedTemplates; }
        var clock = Stopwatch.StartNew();
        try { _document.SaveRecoveryCopy(RecoveryStore.PathFor(WorkbookPath)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { CrashGuard.Log("recovery copy", ex); return false; }
        // a big workbook is copied less often: the copy may take at most about 3% of the time
        _recoveryEvery = clock.Elapsed.TotalSeconds > 1 ? Math.Min(10, (int)Math.Ceiling(clock.Elapsed.TotalSeconds * 3)) : 1;
        return true;
    }

    /// <summary>Starts the half-minute recovery copy (the window does this; the interval is a parameter for tests).</summary>
    public void StartRecovery(TimeSpan? interval = null)
    {
        if (IsOldVersion) return;
        _recoveryTimer?.Stop();
        _recoveryTimer = new DispatcherTimer { Interval = interval ?? TimeSpan.FromSeconds(30) };
        _recoveryTimer.Tick += (_, _) =>
        {
            if (_recoveryWait > 0 && HasUnsavedChanges) { _recoveryWait--; return; }
            CrashGuard.Guard(() => SaveRecoveryNow(), "the recovery copy");
            _recoveryWait = _recoveryEvery - 1;
        };
        _recoveryTimer.Start();
    }

    public void StopRecovery(bool windowClosing)
    {
        if (IsOldVersion) return;
        _recoveryTimer?.Stop();
        if (windowClosing && !IsDirty) RecoveryStore.Delete(WorkbookPath);
        if (windowClosing && !HasUnsavedTemplates) RecoveryStore.DeleteTemplates(WorkbookPath);
    }

    /// <summary>Puts unsaved edits of a session that ended badly beside the workbook. Returns the message to show, or null.</summary>
    private string? RecoverEarlierEdits()
    {
        var recovered = RecoveryStore.Recover(WorkbookPath);
        var templates = RecoveryStore.RecoverTemplates(WorkbookPath, TemplatesFolder);
        var parts = new List<string>();
        if (recovered is not null) parts.Add($"Unsaved edits from the last session were recovered as “{Path.GetFileName(recovered)}” in the same folder. This workbook is unchanged; open the copy to take over what you need.");
        if (templates.Count > 0) parts.Add($"Unsaved template edits were recovered beside the templates: {string.Join(", ", templates)}.");
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }
}
