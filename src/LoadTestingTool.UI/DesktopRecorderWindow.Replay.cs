using Avalonia.Controls;
using LoadTestingTool.Execution.Desktop;

namespace LoadTestingTool.UI;

// The step-through of the recorder window: the actions are done one at a time in the real program; Record from here goes on from any action.
public sealed partial class DesktopRecorderWindow
{
    private DesktopSession? _session;
    private DesktopReplayWindow? _replay;
    internal int ActionTimeoutMs { get; set; } = 15000;
    private int _step;
    private bool _failed;
    private string _failure = string.Empty;
    private bool _replayActive => _replay is not null;

    /// <summary>The number (0-based) of the action that is done next.</summary>
    internal int StepIndex => _step;

    internal async Task StartStepThroughAsync()
    {
        if (_actions.Count == 0) { _status.Text = "Nothing to step through yet: record something or add an action."; return; }
        try
        {
            if (_recording) Stop();
            EnsureDriver();
            EndReplay(closeStarted: true);
            _session = new DesktopSession(_driver!, ActionTimeoutMs, _workbook?.Variables?.Invoke());
            _replay = new DesktopReplayWindow();
            _replay.NextClicked += async () => await NextAsync();
            _replay.AllClicked += async () => await RunAllAsync();
            _replay.RetryClicked += async () => await NextAsync();
            _replay.SkipClicked += SkipStep;
            _replay.RecordClicked += () => RecordFromHere(dropRest: false);
            _replay.RecordDropClicked += () => RecordFromHere(dropRest: true);
            _replay.DeleteRestClicked += DeleteRest;
            _replay.CloseClicked += () => EndReplay(closeStarted: true);
            ShowToolbar();
            _step = 0; _failed = false; _failure = string.Empty; _marks.Clear();
            try { _replay.Show(this); } catch (Exception) { /* no window system (headless tests) */ }
            ShowReplay();
            RenderRows();
            _status.Text = "Step through: the actions are done one at a time in the program. Next does the next one; Record from here goes on from the action it stops at.";
        }
        catch (Exception ex) { _status.Text = "Cannot step through: " + ex.Message; EndReplay(closeStarted: false); }
        await Task.CompletedTask;
    }

    private void ShowReplay()
    {
        if (_replay is null) return;
        var finished = _step >= _actions.Count;
        var info = finished ? $"All {_actions.Count} actions are done." : $"Action {_step + 1} of {_actions.Count}: {Describe(_actions[_step])}";
        _replay.Show(info, _failed ? _failure : string.Empty, _failed, finished, _recording, Math.Max(0, _actions.Count - _step));
    }

    private static string Describe(DesktopAction a) => a.Kind is "code" or "comment" ? a.Value : $"{a.Label} {(a.Selector.Length > 0 ? a.Selector : a.Value)}{(a.TakesSelector && a.TakesValue && a.Value.Length > 0 ? $" “{a.Value}”" : string.Empty)}";

    /// <summary>Does the next action. A comment is passed over; a failure (an error or a check that does not hold) stops here: Retry, Skip or Record from here.</summary>
    internal async Task<DesktopActionResult?> NextAsync()
    {
        if (_session is null || _step >= _actions.Count || _recording) return null;
        var action = _actions[_step];
        DesktopActionResult result;
        if (action.Kind == "comment") result = DesktopActionResult.Done;
        else
        {
            _status.Text = $"Doing action {_step + 1}: {Describe(action)} …";
            result = await _session.RunAsync(action.Line());
        }
        if (result.Ok) { _marks[_step] = "✓"; _step++; _failed = false; _failure = string.Empty; _status.Text = _step >= _actions.Count ? "All actions are done." : $"Done. Next is action {_step + 1}."; }
        else { _marks[_step] = "✗"; _failed = true; _failure = result.Message; _status.Text = $"Action {_step + 1} failed: {result.Message}"; }
        ShowReplay(); RenderRows();
        return result;
    }

    /// <summary>Does the remaining actions one after the other; stops at the first that fails.</summary>
    internal async Task RunAllAsync()
    {
        while (_session is not null && _step < _actions.Count && !_failed && !_recording)
        {
            var result = await NextAsync();
            if (result is null || !result.Ok) break;
        }
    }

    internal void SkipStep()
    {
        if (!_failed || _step >= _actions.Count) return;
        _marks[_step] = "⤼"; _step++; _failed = false; _failure = string.Empty;
        ShowReplay(); RenderRows();
    }

    /// <summary>Goes on recording before the action the step-through stopped at (optionally removing it and everything after it first).</summary>
    internal void RecordFromHere(bool dropRest)
    {
        if (_session is null) return;
        if (dropRest && _step < _actions.Count) { _actions.RemoveRange(_step, _actions.Count - _step); Changed(); }
        _failed = false; _failure = string.Empty;
        try
        {
            _insertAt = Math.Clamp(_step, 0, _actions.Count);
            BeginWatching();
            ShowReplay();
        }
        catch (Exception ex) { _insertAt = null; _status.Text = "Cannot record: " + ex.Message; }
    }

    /// <summary>Removes the action the step-through stopped at and every action after it.</summary>
    internal void DeleteRest()
    {
        if (_step >= _actions.Count) return;
        var gone = _actions.Count - _step;
        _actions.RemoveRange(_step, gone);
        _failed = false; _failure = string.Empty;
        Changed(structural: false);
        _marks.Keys.Where(k => k >= _step).ToList().ForEach(k => _marks.Remove(k));
        _status.Text = $"Deleted the {gone} action{(gone == 1 ? "" : "s")} from here on.";
        ShowReplay(); RenderRows();
    }

    /// <summary>The recording started from the step-through is over: it goes on with the actions after what was recorded.</summary>
    private void ReplayRecordingStopped() { _marks.Clear(); ShowReplay(); RenderRows(); }

    private void EndReplay(bool closeStarted)
    {
        var replay = _replay; _replay = null;
        if (closeStarted) { try { _session?.CloseStarted(); } catch (Exception) { } }
        try { _session?.Dispose(); } catch (Exception) { }
        _session = null;
        try { replay?.Close(); } catch (Exception) { }
        _failed = false;
        if (_list.Children.Count > 0) RenderRows();
    }
}
