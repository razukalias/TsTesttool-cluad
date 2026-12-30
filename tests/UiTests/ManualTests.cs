using Avalonia;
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
                if (anchor is not null && other.Headings.All(s => s.Anchor != anchor)) broken.Add($"{page.Id}: {target} (no such heading)");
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
        var window = new MockServerWindow(Path.Combine(AppContext.BaseDirectory, "OmniTestEngine.Runner.dll"), dir);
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

/// <summary>
/// Nothing a user can set or call is left out of the manual: every step setting, every settings-file key, every function of a
/// Browser or Desktop script and every command-line switch is named somewhere in it. A new one without manual text fails here.
/// </summary>
public class ManualCoverageTests
{
    private static readonly string Text = string.Join("\n", ManualLibrary.Shared.Pages.Select(p => p.Text));

    private static bool Named(string name) => Text.Contains("`" + name, StringComparison.Ordinal) || Text.Contains(name + "`", StringComparison.Ordinal)
        || Text.Contains("**" + name + "**", StringComparison.Ordinal) || Regex.IsMatch(Text, @"\b" + Regex.Escape(name) + @"\b(\(|\s*[|=])");

    private static void AllNamed(string what, IEnumerable<string> names)
    {
        var missing = names.Distinct().Where(n => !Named(n)).OrderBy(n => n).ToList();
        Assert.True(missing.Count == 0, $"{what} not in the manual: {string.Join(", ", missing)}");
    }

    private static IEnumerable<string> Settable(Type type) => type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
        .Where(p => p.CanWrite && p.SetMethod!.IsPublic).Select(p => p.Name);

    [Theory]
    [InlineData(typeof(LoadTestingTool.Domain.GraphQlStepOptions))] [InlineData(typeof(LoadTestingTool.Domain.FileStepOptions))]
    [InlineData(typeof(LoadTestingTool.Domain.SqlStepOptions))] [InlineData(typeof(LoadTestingTool.Domain.WebFlowStepOptions))]
    [InlineData(typeof(LoadTestingTool.Domain.DesktopStepOptions))] [InlineData(typeof(LoadTestingTool.Domain.BrowserStepOptions))]
    [InlineData(typeof(LoadTestingTool.Domain.ScriptStepOptions))] [InlineData(typeof(LoadTestingTool.Domain.CallStepOptions))] [InlineData(typeof(LoadTestingTool.Domain.MailStepOptions))] [InlineData(typeof(LoadTestingTool.Domain.WebSocketStepOptions))] [InlineData(typeof(LoadTestingTool.Domain.ProgramStepOptions))] [InlineData(typeof(LoadTestingTool.Domain.FileServerStepOptions))] [InlineData(typeof(LoadTestingTool.Domain.QueueStepOptions))]
    public void Every_step_setting_is_in_the_manual(Type options) => AllNamed(options.Name, Settable(options));

    [Fact]
    public void Every_settings_file_key_is_in_the_manual()
    {
        // SettingsPath and InstanceFolder are not read from the file (the program fills them in)
        AllNamed("AppConfig", Settable(typeof(LoadTestingTool.Domain.AppConfig)).Except(["SettingsPath", "InstanceFolder"]));
        AllNamed("Agents", Settable(typeof(LoadTestingTool.Domain.AgentRunSettings)));
    }

    private static IEnumerable<string> Members(Type type) => type.GetMembers(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly)
        .Where(m => m is System.Reflection.PropertyInfo || m is System.Reflection.MethodInfo { IsSpecialName: false })
        .Where(m => !m.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false))
        .Select(m => m.Name).Except(["ToString", "Equals", "GetHashCode", "GetType", "Dispose", "DisposeAsync", "Deconstruct", "<Clone>$"]);

    [Fact]
    public void Every_function_of_a_Browser_script_is_in_the_manual() => AllNamed("BrowserGlobals", Members(typeof(LoadTestingTool.Execution.BrowserGlobals)));

    [Fact]
    public void Every_function_of_a_Desktop_script_is_in_the_manual() => AllNamed("DesktopGlobals", Members(typeof(LoadTestingTool.Execution.Desktop.DesktopGlobals)));

    [Fact]
    public void Every_command_line_switch_is_in_the_manual()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !Directory.Exists(Path.Combine(root, "src", "LoadTestingTool"))) root = Path.GetDirectoryName(root);
        if (root is null) return;   // run outside the repository: nothing to compare with
        var code = string.Join("\n", Directory.EnumerateFiles(Path.Combine(root, "src", "LoadTestingTool"), "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText));
        // the browser's own flags (Playwright arguments) and the flags we hand to the git program are not ours
        var switches = Regex.Matches(code, "\"(--[a-z][a-z-]+)\"").Select(m => m.Groups[1].Value).Except(["--enable-automation", "--start-maximized", "--no-sandbox", "--branch", "--cached", "--ff-only", "--mixed", "--name-only", "--quiet", "--set-upstream-to", "--show-toplevel", "--verify", "--version"]);
        var missing = switches.Distinct().Where(s => !Regex.IsMatch(Text, Regex.Escape(s) + "(?![a-z-])")).OrderBy(s => s).ToList();
        Assert.True(missing.Count == 0, "Command-line switches not in the manual: " + string.Join(", ", missing));
    }
}

public class ManualTableTests
{
    [Fact]
    public void A_pipe_written_as_backslash_pipe_stays_inside_its_cell()
    {
        Assert.Equal(["`--generate-results true|false`", "Switch result files"], LoadTestingTool.UI.Manual.ManualRenderer.Cells("| `--generate-results true\\|false` | Switch result files |"));
        Assert.Equal(["a", "b", "c"], LoadTestingTool.UI.Manual.ManualRenderer.Cells("| a | b | c |"));
    }

    [AvaloniaFact]
    public void Every_page_of_the_manual_draws_without_an_error()
    {
        var window = new ManualWindow();
        window.Show();
        foreach (var page in ManualLibrary.Shared.Pages) { window.Navigate(page.Id); Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Assert.Equal(page.Id, window.CurrentPageId); }
        window.Close();
    }
}

/// <summary>A help button, a link or a search hit opens the manual at the place it is about, at the top of the view, not somewhere above it.</summary>
public class ManualJumpTests
{
    private static ManualWindow Opened(string target)
    {
        var window = ManualWindow.Open(null, target);
        for (var i = 0; i < 60; i++) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
        return window;
    }

    private static string TextOf(Control control) => control is TextBlock t ? (t.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Aggregate("", (a, r) => a + r.Text) ?? t.Text ?? "")
        : string.Join(" ", control.GetVisualDescendants().OfType<TextBlock>().Select(TextOf));

    /// <summary>The text of the place: a table row's cells together, else everything in it.</summary>
    private static string PlaceText(ManualWindow window) => window.ShownPlace is Border { Parent: Grid grid } cell
        ? string.Join(" | ", grid.Children.OfType<Border>().Where(c => Grid.GetRow(c) == Grid.GetRow(cell)).Select(c => TextOf(c)))
        : TextOf(window.ShownPlace!);

    private static ScrollViewer PageScroll(ManualWindow window) => window.GetVisualDescendants().OfType<ScrollViewer>().First(s => Grid.GetColumn(s) == 2);

    /// <summary>Where the place is in the visible part of the page (0 = the top edge).</summary>
    private static double TopInView(ManualWindow window)
    {
        var scroll = PageScroll(window);
        return window.ShownPlace!.TranslatePoint(new Avalonia.Point(0, 0), scroll)!.Value.Y;
    }

    [AvaloniaFact]
    public void A_section_far_down_a_long_page_is_shown_at_the_top()
    {
        var window = Opened("step-types#desktop");
        Assert.True(window.ScrollTop > 500, $"scrolled {window.ScrollTop}");
        Assert.InRange(TopInView(window), -2, 40);
        window.Close();
    }

    [AvaloniaFact]
    public void A_smaller_heading_can_be_opened_too()
    {
        var window = Opened("step-types#functions-in-a-browser-script");
        Assert.Equal("Functions in a Browser script", PlaceText(window));
        Assert.InRange(TopInView(window), -2, 40);
        window.Close();
    }

    [AvaloniaFact]
    public void The_help_of_one_step_setting_opens_its_row_in_its_step_types_table()
    {
        var window = Opened(LoadTestingTool.UI.DataEditor.StepTypeSection.SettingTarget("browser", "SlowMoMs"));
        Assert.Equal("step-settings", window.CurrentPageId);
        Assert.IsType<Border>(window.ShownPlace);
        Assert.Contains("SlowMoMs", PlaceText(window));
        Assert.InRange(TopInView(window), -2, 40);
        // the same key of another step type goes to that type's row
        window.Navigate(LoadTestingTool.UI.DataEditor.StepTypeSection.SettingTarget("desktop", "UnderscoreVariables"));
        for (var i = 0; i < 30; i++) Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var desktop = window.ShownPlace!.TranslatePoint(new Avalonia.Point(0, 0), (Visual)window.GetVisualDescendants().OfType<ScrollViewer>().Where(s => Grid.GetColumn(s) == 2).First().Content!)!.Value.Y;
        window.Navigate(LoadTestingTool.UI.DataEditor.StepTypeSection.SettingTarget("browser", "UnderscoreVariables"));
        for (var i = 0; i < 30; i++) Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var browser = window.ShownPlace!.TranslatePoint(new Avalonia.Point(0, 0), (Visual)window.GetVisualDescendants().OfType<ScrollViewer>().Where(s => Grid.GetColumn(s) == 2).First().Content!)!.Value.Y;
        Assert.True(browser > desktop, $"browser row {browser}, desktop row {desktop}");
        window.Close();
    }

    [Fact]
    public void Every_step_setting_help_finds_its_row()
    {
        var page = ManualLibrary.Shared.Find("step-settings")!;
        foreach (var type in new[] { "browser", "desktop", "webflow", "sql", "file", "graphql", "wcf", "script", "actionmanual" })
        {
            var anchor = LoadTestingTool.UI.DataEditor.StepTypeSection.SettingTarget(type, "x").Split('#')[1].Split('?')[0];
            Assert.Contains(page.Headings, h => h.Anchor == anchor);
        }
    }

    [Fact]
    public void A_search_hit_names_the_smallest_part_that_holds_the_words_and_repeated_headings_get_their_own_anchor()
    {
        var hits = ManualLibrary.Shared.Search("Looks like it any digits");
        var hit = hits[0];
        Assert.True(hit.Section!.Title.StartsWith("The smarter"), string.Join("\n", hits.Take(5).Select(h => $"{h.Page.Id} › {h.Section?.Title} ({h.Section?.Level}) {h.Score}: {h.Snippet}")));
        Assert.Equal("The smarter picker (check, wait and pick modes)", hit.Section!.Title);
        var steps = ManualLibrary.Shared.Find("step-types")!;
        var useCases = steps.Headings.Where(h => h.Title == "Use cases").Select(h => h.Anchor).ToList();
        Assert.True(useCases.Count > 2);
        Assert.Equal(useCases.Count, useCases.Distinct().Count());
        Assert.Equal("use-cases", useCases[0]); Assert.Equal("use-cases-2", useCases[1]);
    }

    [AvaloniaFact]
    public void A_search_opens_the_sentence_that_holds_the_words()
    {
        var window = Opened(ManualWindow.Target("instances", "row start interval ramps up"));
        Assert.Contains("ramps up", PlaceText(window));
        Assert.InRange(TopInView(window), -2, 40);
        window.Close();
    }
}

public class ManualBackTests
{
    [AvaloniaFact]
    public void Back_returns_to_the_place_on_the_page_the_reader_left()
    {
        var window = ManualWindow.Open(null, "step-types#desktop");
        void Settle() { for (var i = 0; i < 40; i++) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick(); } }
        Settle();
        var there = window.ScrollTop;
        Assert.True(there > 500);
        window.Navigate("instances");
        Settle();
        Assert.Equal(0, window.ScrollTop);
        var back = window.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "◀ Back");
        back.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Settle();
        Assert.Equal("step-types", window.CurrentPageId);
        Assert.InRange(window.ScrollTop, there - 2, there + 2);
        window.Close();
    }
}

public class ManualJumpScreenshotTests
{
    [AvaloniaFact]
    public void Screenshot_of_the_manual_opened_from_a_field_help()
    {
        var window = ManualWindow.Open(null, LoadTestingTool.UI.DataEditor.StepTypeSection.SettingTarget("browser", "SlowMoMs"));
        for (var i = 0; i < 40; i++) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
        var shots = Environment.GetEnvironmentVariable("UI_SCREENSHOT_DIR") ?? Path.Combine(Path.GetTempPath(), "ui-shots");
        Directory.CreateDirectory(shots);
        Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window)!.Save(Path.Combine(shots, "manual-field-help.png"));
        window.Close();
    }
}
