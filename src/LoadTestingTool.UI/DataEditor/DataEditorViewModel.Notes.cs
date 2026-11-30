namespace LoadTestingTool.UI.DataEditor;

public sealed partial class DataEditorViewModel
{
    private StepNotesStore? _notes;

    /// <summary>The notes of this instance's steps, kept beside the workbook (see <see cref="StepNotesStore"/>).</summary>
    public StepNotesStore Notes
    {
        get
        {
            if (_notes is not null) return _notes;
            _notes = new StepNotesStore(WorkbookPath);
            _notes.Changed += () => { foreach (var item in Testcases) item.RefreshNoteMarks(); };
            return _notes;
        }
    }
}
