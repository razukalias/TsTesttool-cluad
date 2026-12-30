using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using LoadTestingTool.UI;
using LoadTestingTool.UI.DataEditor;
using LoadTestingTool.UI.Manual;
using Xunit;

namespace UiTests;

public class AppBrandTests
{
    [AvaloniaFact]
    public void Every_window_has_the_icon()
    {
        var window = new PracticeWindow(); window.Show();
        try { Assert.NotNull(window.Icon); } finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_editor_shows_icon_and_name_at_the_top_and_other_windows_do_not(bool editor)
    {
        using var dir = new TempDir();
        Window window = editor ? DataEditorWindow.OpenEditOnly(Samples.CreateLarge(dir, rows: 2)) : new MockServerWindow(Path.Combine(AppContext.BaseDirectory, "OmniTestEngine.Runner.dll"), dir.Combine("MockServers"));
        window.Show();
        try
        {
            ManualHelp.Install(window);
            window.UpdateLayout();
            var brands = window.GetVisualDescendants().OfType<StackPanel>().Where(p => p.Tag is "app-brand").ToList();
            Assert.Equal(editor ? 1 : 0, brands.Count);
            if (editor) Assert.Equal("OmniTestEngine", brands[0].Children.OfType<TextBlock>().Single().Text);
        }
        finally { window.Close(); }
    }
}
