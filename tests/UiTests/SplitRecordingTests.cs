using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using LoadTestingTool.Execution;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

/// <summary>A recording can be cut into steps with ✂: the parts become Browser steps that work in the same browser one after the other.</summary>
public class SplitRecordingTests
{
    private static List<RecordedAction> Flow() =>
    [
        new("goto", null, "http://shop.test/"),
        new("click", new RecordedLocator("role", "Open", "link")),
        new("popup", null, "1", Tab: 0),
        new("click", new RecordedLocator("role", "Pay", "button", null, null, 1), Tab: 1),
        new("expecttext", new RecordedLocator("css", "#total", null, null, null, 1), "59.90", Tab: 1, Output: "total"),
    ];

    [Fact]
    public void A_part_that_goes_on_takes_the_tabs_of_the_step_before_and_a_split_marker_makes_no_line_of_its_own()
    {
        var actions = Flow();
        actions.Insert(3, new RecordedAction("split", Value: "Pay"));
        var parts = BrowserCode.Parts(actions);
        Assert.Equal(2, parts.Count);
        Assert.Equal(["Pay"], parts.Skip(1).Select(p => p.Name));
        var first = BrowserCode.GeneratePart(parts[0].Actions, false, false);
        var second = BrowserCode.GeneratePart(parts[1].Actions, false, true);
        Assert.StartsWith("await page.GotoAsync(", first);
        Assert.Contains("var page2 = await page.RunAndWaitForPopupAsync", first);   // the popup was opened in the first part
        Assert.StartsWith("var page2 = Tab(1);", second);                 // the second part picks that tab up
        Assert.DoesNotContain("GotoAsync", second);
        Assert.DoesNotContain("split", BrowserCode.Generate(actions), StringComparison.OrdinalIgnoreCase);   // together they are still one script
        // a part that opens the tab itself needs no line for it
        var own = BrowserCode.GeneratePart(Flow().Skip(1).ToList(), false, true);
        Assert.DoesNotContain("Tab(1);", own.Split('\n').First());
    }

    [AvaloniaFact]
    public void The_split_button_cuts_the_action_list_and_the_parts_are_named_and_can_be_taken_away()
    {
        var window = new BrowserRecorderWindow { Workbook = new RecorderWorkbook { Step = "Checkout", ResponsePaths = () => [], EnsureColumn = (_, _, _) => true, OpenWizard = (_, _) => { } } };
        window.Show();
        foreach (var a in Flow()) window.AddAction(a);
        Assert.Single(window.Parts);
        var cuts = window.GetVisualDescendants().OfType<Button>().Where(b => (b.Tag as string) == "rec-split-here").ToList();
        Assert.Equal(4, cuts.Count);   // not after the last action
        window.SplitAfter(2);
        Assert.Equal(2, window.Parts.Count);
        Assert.Equal("Checkout2", window.Parts[1].Name);
        var name = window.GetVisualDescendants().OfType<TextBox>().First(t => (t.Tag as string) == "rec-split-name");
        Assert.Equal("Checkout2", name.Text);
        window.SplitAfter(2);   // already cut there: nothing changes
        Assert.Equal(2, window.Parts.Count);
        window.GetVisualDescendants().OfType<Button>().First(b => (b.Tag as string) == "rec-split-remove").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Single(window.Parts);
        window.Close();
    }

    [AvaloniaFact]
    public void The_parts_become_Browser_steps_that_share_the_browser_in_a_chain_and_the_last_one_closes_it()
    {
        using var dir = new TempDir();
        var shell = new EditorShellViewModel([("Sample", Samples.CreateLarge(dir, rows: 2))]);
        var testcase = shell.Instances[0].Testcases[0];
        shell.SelectedNode = testcase;
        shell.Current!.ShowSteps = true;
        var editor = shell.Current!;
        var first = shell.AddStepOfType(testcase, "Browser", EditorShellViewModel.StepPlacement.End)!.Name;
        var actions = Flow();
        actions.Insert(3, new RecordedAction("split", Value: "Pay"));
        var window = new BrowserRecorderWindow();
        foreach (var a in actions) window.AddAction(a);
        var parts = window.Parts;
        var baseConfig = new JsonObject { ["Browser"] = "chrome", ["Window"] = "visible", ["ShareBrowser"] = "yes" };
        var folder = editor.TemplatesFolder; Directory.CreateDirectory(folder);
        StepTypeSection.CreateSplitSteps(editor, folder, first, parts, (false, false, false), false, baseConfig);
        var names = editor.StepRows.Select(r => r.CurrentName).ToList();
        Assert.Equal(first, names[^2]);
        Assert.Equal("Pay", names[^1]);
        var pay = editor.StepRows.Single(r => r.CurrentName == "Pay");
        var config = JsonNode.Parse(pay.Value("stepconfig"))!.AsObject();
        Assert.Equal(first, config["UseBrowserOf"]!.ToString());
        Assert.Equal("yes", config["CloseSharedBrowser"]!.ToString());   // the last part closes it
        Assert.Null(config["ShareBrowser"]);
        Assert.Equal("visible", config["Window"]!.ToString());          // the settings of the step are kept
        Assert.Equal("Pay-recorded.csx", pay.Value("templetsource"));
        Assert.StartsWith("var page2 = Tab(1);", File.ReadAllText(Path.Combine(folder, "Pay-recorded.csx")));
    }

    [AvaloniaFact]
    public void A_column_the_recording_made_moves_with_its_assert_into_the_new_step_and_keeps_its_expected_value()
    {
        using var dir = new TempDir();
        var shell = new EditorShellViewModel([("Sample", Samples.CreateLarge(dir, rows: 2))]);
        var testcase = shell.Instances[0].Testcases[0];
        shell.SelectedNode = testcase;
        shell.Current!.ShowSteps = true;
        var editor = shell.Current!;
        var first = shell.AddStepOfType(testcase, "Browser", EditorShellViewModel.StepPlacement.End)!.Name;
        Assert.True(editor.EnsureAssertColumn(first, "eq", "total", "59.90"));      // made while recording, for the step the recorder was opened for
        Assert.True(editor.EnsureAssertColumn(first, "eq", "kept", "x"));            // an assert that stays in the first part
        var actions = Flow();
        actions.Insert(3, new RecordedAction("split", Value: "Pay"));
        actions.Insert(1, new RecordedAction("expecttext", new RecordedLocator("css", "#kept"), "x", Output: "kept"));
        var window = new BrowserRecorderWindow();
        foreach (var a in actions) window.AddAction(a);
        var folder = editor.TemplatesFolder; Directory.CreateDirectory(folder);
        StepTypeSection.CreateSplitSteps(editor, folder, first, window.Parts, (false, false, false), false, new JsonObject { ["Browser"] = "chrome" }, ["total", "kept"]);
        Assert.False(editor.ResponseColumnExists(first, "total"));   // it left the first step …
        Assert.True(editor.ResponseColumnExists("Pay", "total"));    // … and sits under the new one
        Assert.True(editor.ResponseColumnExists(first, "kept"));     // a column of an assert that stayed is not touched
        Assert.False(editor.ResponseColumnExists("Pay", "kept"));
    }
}
