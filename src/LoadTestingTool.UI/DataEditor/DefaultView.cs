namespace LoadTestingTool.UI.DataEditor;

/// <summary>Which view a testcase opens in (Table unless the setting says otherwise) and the memory of the view last used.</summary>
public static class DefaultView
{
    /// <summary>The choices of the "Default view" setting; the first four are the view modes in the order of <see cref="DataEditorViewModel.ViewModeIndex"/>.</summary>
    public static IReadOnlyList<string> Choices { get; } = ["Table view", "Config edit mode", "Record view", "JSON view", "Last used"];

    private const int LastUsed = 4;

    /// <summary>The saved choice, 0 (Table) when none is saved or the number is not a choice.</summary>
    public static int Chosen => EditorSettings.Load().DefaultView is >= 0 and <= LastUsed and var chosen ? chosen : 0;

    public static void Choose(int choice)
    {
        var settings = EditorSettings.Load();
        if (settings.DefaultView == choice) return;
        settings.DefaultView = choice;
        settings.Save();
    }

    /// <summary>The view mode a new editor starts in.</summary>
    public static int Start()
    {
        var settings = EditorSettings.Load();
        var mode = settings.DefaultView == LastUsed ? settings.LastView : settings.DefaultView;
        return mode is >= 0 and < LastUsed ? mode : 0;
    }

    public static void Apply(DataEditorViewModel editor)
    {
        var mode = Start();
        if (mode != 0) editor.ViewModeIndex = mode;
    }

    /// <summary>Notes the view just switched to; only the "Last used" choice reads it back.</summary>
    public static void Remember(int mode)
    {
        var settings = EditorSettings.Load();
        if (settings.DefaultView != LastUsed || settings.LastView == mode) return;
        settings.LastView = mode;
        settings.Save();
    }
}
