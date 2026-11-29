using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LoadTestingTool.UI;
using Avalonia.Headless.XUnit;
using LoadTestingTool.UI.Manual;
using Xunit;

namespace UiTests;

public class ManualTests
{
    private static readonly ManualLibrary Library = ManualLibrary.Shared;

    [Fact]
    public void The_manual_is_embedded_and_every_page_has_a_unique_id_and_a_title()
    {
        Assert.True(Library.Pages.Count >= 12);
        Assert.Equal(Library.Pages.Count, Library.Pages.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(Library.Pages, p => Assert.False(string.IsNullOrWhiteSpace(p.Title)));
        Assert.Equal("getting-started", Library.Pages[0].Id);   // 01- comes first
    }

    [Fact]
    public void Every_link_between_pages_points_at_a_page_and_a_heading_that_exist()
    {
        var broken = new List<string>();
        foreach (var page in Library.Pages)
            foreach (Match link in Regex.Matches(page.Text, @"\]\(([^)\s]+)\)"))
            {
                var target = link.Groups[1].Value;
                if (target.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
                var hash = target.IndexOf('#');
                var id = hash >= 0 ? target[..hash] : target;
                var anchor = hash >= 0 ? target[(hash + 1)..] : null;
                var other = id.Length == 0 ? page : Library.Find(id);
                if (other is null) { broken.Add($"{page.Id}: {target} (no such page)"); continue; }
                if (anchor is not null && other.Sections.All(s => s.Anchor != anchor)) broken.Add($"{page.Id}: {target} (no such heading)");
            }
        Assert.True(broken.Count == 0, string.Join("\n", broken));
    }

    [Fact]
    public void Each_window_that_has_a_help_button_has_a_page_to_open()
    {
        foreach (var id in new[] { "data-editor", "mock-server", "template-editor", "step-types", "loops-and-conditions", "instances" })
            Assert.NotNull(Library.Find(id));
    }

    [Fact]
    public void Every_step_field_with_a_help_icon_has_its_own_heading_in_the_manual()
    {
        var page = Library.Find("config-columns")!;
        var missing = LoadTestingTool.UI.StepFieldHelp.FieldNames
            .Select(n => (Name: n, Target: LoadTestingTool.UI.StepFieldHelp.ManualTarget(n)))
            .Where(x => page.Sections.All(s => s.Anchor != x.Target["config-columns#".Length..]) && !page.Text.Contains("## " + x.Name, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Name).ToList();
        Assert.True(missing.Count == 0, "No manual heading for: " + string.Join(", ", missing));
    }

    [Theory]
    [InlineData("http")] [InlineData("wcf")] [InlineData("graphql")] [InlineData("caseql")] [InlineData("sql")] [InlineData("file")] [InlineData("script")] [InlineData("actionmanual")]
    public void Every_step_type_setting_help_points_to_a_heading_that_exists(string type)
    {
        var target = LoadTestingTool.UI.DataEditor.StepTypeSection.ManualTarget(type);
        var page = Library.Find(target.Split('#')[0])!;
        Assert.Contains(page.Sections, s => s.Anchor == target.Split('#')[1]);
    }

    [Fact]
    public void Every_window_and_tab_help_target_exists_in_the_manual()
    {
        var targets = LoadTestingTool.UI.Manual.ManualHelp.Windows.Values
            .Concat(LoadTestingTool.UI.Manual.ManualHelp.Tabs.Values.SelectMany(t => t.Values))
            .Concat(new[] { "template-editor", "config-columns" }).Distinct();
        var broken = new List<string>();
        foreach (var target in targets)
        {
            var parts = target.Split('#');
            var page = Library.Find(parts[0]);
            if (page is null || (parts.Length > 1 && page.Sections.All(s => s.Anchor != parts[1]))) broken.Add(target);
        }
        Assert.True(broken.Count == 0, "Missing in the manual: " + string.Join(", ", broken));
    }

    [AvaloniaFact]
    public void A_window_with_a_manual_page_gets_the_book_icon_on_top_and_it_follows_the_tab()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ms-" + Guid.NewGuid().ToString("N"));
        var window = new MockServerWindow(Path.Combine(AppContext.BaseDirectory, "LoadTestingTool.dll"), dir);
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var button = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => Equals(b.Tag, "manual-help"));
        Assert.NotNull(button);
        Assert.Equal("mock-server#2-how-a-request-finds-its-route", LoadTestingTool.UI.Manual.ManualHelp.TargetFor(window));
        window.Close();
    }

    [Fact]
    public void Search_finds_the_section_that_explains_a_word_and_ranks_a_heading_first()
    {
        var hits = Library.Search("stop on failure");
        Assert.NotEmpty(hits);
        Assert.Contains(hits, h => h.Page.Id == "running-and-results");
        Assert.Empty(Library.Search("zzzzqqqq"));
        var heading = Library.Search("template editor");
        Assert.Equal("template-editor", heading[0].Page.Id);
    }

    [Fact]
    public void A_page_with_a_changed_function_is_one_file_edit_away()
    {
        var library = new ManualLibrary([("01-a.md", "# First\n\n## Alpha\ntext about apples"), ("02-b.md", "# Second\n\n## Beta\nmore about pears")]);
        Assert.Equal(["a", "b"], library.Pages.Select(p => p.Id).ToArray());
        Assert.Equal("Second", library.Find("b.md")!.Title);
        Assert.Equal("beta", library.Search("pears")[0].Section!.Anchor);
    }

    [AvaloniaFact]
    public void The_manual_window_shows_the_pages_follows_links_and_searches()
    {
        var window = new ManualWindow();
        window.Show();
        Assert.Equal("getting-started", window.CurrentPageId);
        window.Navigate("data-editor.md#undo-redo-save");
        Assert.Equal("data-editor", window.CurrentPageId);
        window.Navigate("mock-server");
        Assert.Equal("mock-server", window.CurrentPageId);
        window.Navigate("no-such-page");
        Assert.Equal("mock-server", window.CurrentPageId);   // an unknown link changes nothing
        window.Close();
    }
}

public class ManualMockupTests
{
    [AvaloniaFact]
    public void Step_form_mock_ups_use_the_labels_of_the_real_step_form()
    {
        using var dir = new TempDir();
        var window = LoadTestingTool.UI.DataEditor.DataEditorWindow.Open(Samples.CreateLarge(dir, rows: 3), null);
        window.Width = 1300; window.Height = 900; window.Show();
        var shell = window.Shell; shell.Current!.ShowSteps = true;
        shell.SelectedNode = shell.Instances[0].Testcases[0].StepNodes[0];
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var real = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (type, config) in new[] { ("HTTP", ""), ("WCF", ""), ("SQL", "{\"Provider\":\"Sqlite\",\"ConnectionString\":\"Data Source=x\",\"Password\":\"enc:v1:x\"}"), ("File", "{\"Action\":\"Read\"}"), ("If", ""), ("For", "") })
        {
            shell.Current!.FocusedStep!.Write("steptype", type);
            if (config.Length > 0) shell.Current!.FocusedStep!.Write("stepconfig", config);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            foreach (var t in window.GetVisualDescendants().OfType<LoadTestingTool.UI.DataEditor.StepFormView>().Single().GetVisualDescendants().OfType<TextBlock>()) if (!string.IsNullOrWhiteSpace(t.Text)) real.Add(t.Text.Trim());
        }
        window.Close();
        // what a mock-up may name besides real labels: words that are not field names
        var allowed = new HashSet<string>(["Strict", "Examples", "Example", "Note"], StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>(); var checkedLabels = 0;
        foreach (var id in new[] { "data-editor", "more-windows", "step-types", "config-columns" })
            foreach (Match block in Regex.Matches(ManualLibrary.Shared.Find(id)!.Text, "```mock\\s*\\n(.*?)```", RegexOptions.Singleline))
            {
                var text = block.Groups[1].Value;
                if (!Regex.IsMatch(text, @"title:\s*Step form")) continue;
                foreach (var line in text.Split('\n').Where(l => l.TrimStart().StartsWith('~')))
                    foreach (Match label in Regex.Matches(line, @"(?<![\w/])([A-Z][A-Za-z()]*(?: [A-Za-z()]+)*):"))
                    {
                        var name = label.Groups[1].Value; checkedLabels++;
                        if (!allowed.Contains(name) && !real.Contains(name) && !real.Any(r => r.StartsWith(name, StringComparison.OrdinalIgnoreCase)))
                            problems.Add($"{id}: '{name}'");
                    }
            }
        Assert.True(checkedLabels >= 20, "The check read only " + checkedLabels + " labels");
        Assert.True(problems.Count == 0, "Mock-up labels that the real step form does not have: " + string.Join(", ", problems.Distinct()));
    }
}
