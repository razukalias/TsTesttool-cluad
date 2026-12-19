using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

public class StepTypeTests
{
    private static (DataEditorWindow Window, EditorShellViewModel Shell, StepRowViewModel Step) Open(TempDir dir)
    {
        var window = DataEditorWindow.Open(Samples.CreateLarge(dir, rows: 3), null);
        window.Width = 1300; window.Height = 900;
        window.Show();
        var shell = window.Shell;
        shell.Current!.ShowSteps = true;   // these tests are about Config edit mode
        shell.SelectedNode = shell.Instances[0].Testcases[0].StepNodes[0];
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return (window, shell, shell.Current!.FocusedStep!);
    }

    private static void Pump() => Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    private static void Leave(Control c) => c.RaiseEvent(new RoutedEventArgs(InputElement.LostFocusEvent));

    private static IEnumerable<string> Labels(Control root) => root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "");   // what the person sees: a hidden tab button is not a label

    [AvaloniaFact]
    public void Writing_a_column_the_sheet_lacks_adds_it_and_can_be_undone()
    {
        using var dir = new TempDir();
        var (window, shell, step) = Open(dir);
        var editor = shell.Current!;
        Assert.DoesNotContain("contenttype", editor.Document.Config.Headers, StringComparer.OrdinalIgnoreCase);
        step.Write("contenttype", "multipart/form-data");
        Pump();
        Assert.Contains("contenttype", editor.Document.Config.Headers);
        Assert.Equal("multipart/form-data", editor.FocusedStep!.Value("contenttype"));
        editor.UndoCommand.Execute(null);
        Pump();
        Assert.DoesNotContain("contenttype", editor.Document.Config.Headers, StringComparer.OrdinalIgnoreCase);
        window.Close();
    }

    [AvaloniaFact]
    public void Each_type_shows_only_its_own_fields()
    {
        using var dir = new TempDir();
        var (window, shell, step) = Open(dir);
        var form = window.GetVisualDescendants().OfType<StepFormView>().Single();
        Assert.Contains("Verb", Labels(form));
        Assert.Contains("Target URL", Labels(form));
        step.Write("steptype", "SQL");
        Pump();
        form = window.GetVisualDescendants().OfType<StepFormView>().Single();
        Assert.DoesNotContain("Verb", Labels(form));
        Assert.DoesNotContain("Target URL", Labels(form));
        Assert.Contains("SQL SETTINGS", Labels(form));
        Assert.Contains("Connection string", Labels(form));
        step.Write("steptype", "ActionManual");
        Pump();
        form = window.GetVisualDescendants().OfType<StepFormView>().Single();
        Assert.Contains("Manual timeout (min)", Labels(form));
        Assert.DoesNotContain("Template", Labels(form));
        window.Close();
    }

    [AvaloniaFact]
    public void Control_steps_show_condition_or_step_config_and_every_step_can_name_a_parent()
    {
        using var dir = new TempDir();
        var (window, shell, step) = Open(dir);
        var form = window.GetVisualDescendants().OfType<StepFormView>().Single();
        Assert.Contains("Inside (parent)", Labels(form));   // any step can sit inside a control step

        step.Write("steptype", "If");
        Pump();
        form = window.GetVisualDescendants().OfType<StepFormView>().Single();
        Assert.Contains("Condition", Labels(form));
        Assert.Contains("Inside (parent)", Labels(form));
        Assert.DoesNotContain("Verb", Labels(form));
        Assert.DoesNotContain("Target URL", Labels(form));
        Assert.DoesNotContain("Template", Labels(form));

        step.Write("steptype", "ForEach");
        Pump();
        form = window.GetVisualDescendants().OfType<StepFormView>().Single();
        Assert.DoesNotContain("Step config", Labels(form));   // the loop panel below holds every key
        Assert.Contains(form.GetVisualDescendants().OfType<TextBox>(), b => Equals(b.Tag, "loop-items"));
        Assert.DoesNotContain("Condition", Labels(form));
        Assert.DoesNotContain("Template", Labels(form));
        Assert.Contains("ForEach", StepOptions.StepTypes);
        Assert.Single(form.GetVisualDescendants().OfType<Button>(), b => Equals(b.Tag, "insert-response-value"));   // step config of a loop: picker for items
        step.Write("steptype", "If");
        Pump();
        form = window.GetVisualDescendants().OfType<StepFormView>().Single();
        Assert.Single(form.GetVisualDescendants().OfType<Button>(), b => Equals(b.Tag, "insert-response-value"));   // condition: picker
        step.Write("steptype", "HTTP");
        Pump();
        form = window.GetVisualDescendants().OfType<StepFormView>().Single();
        Assert.Contains(form.GetVisualDescendants().OfType<Button>(), b => Equals(b.Tag, "insert-response-value"));   // Target URL, header values and Wait have the value picker too
        window.Close();
    }

    [AvaloniaFact]
    public void A_browser_step_has_a_Browser_tab_with_tabs_for_the_recording_the_browser_and_the_debugging()
    {
        using var dir = new TempDir();
        var (window, shell, step) = Open(dir);
        step.Write("steptype", "Http");
        Pump();
        var browserTab = window.GetVisualDescendants().OfType<ToggleButton>().Single(b => Equals(b.Tag, "step-tab-browser"));
        Assert.False(browserTab.IsVisible);   // only a Browser step has the tab
        step.Write("steptype", "Browser");
        Pump();
        Assert.True(browserTab.IsVisible);
        var form = window.GetVisualDescendants().OfType<StepFormView>().Single();
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<StepTypeSection>().Where(x => x.IsEffectivelyVisible), x => true);   // the Config tab does not show the browser settings
        browserTab.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump();
        Assert.True(form.ShowingBrowser);
        var section = window.GetVisualDescendants().OfType<StepTypeSection>().Single(x => x.IsEffectivelyVisible);
        var tabs = section.GetVisualDescendants().OfType<TabControl>().Single(t => Equals(t.Tag, "browser-tabs"));
        Assert.Equal(["Script", "Browser", "Debug"], tabs.Items.OfType<TabItem>().Select(t => (string?)t.Header));
        Assert.Equal("Real browser", section.GetVisualDescendants().OfType<ComboBox>().Single(c => Equals(c.Tag, "web-mode")).SelectedItem);
        // the recording tab is open first: its buttons are there, the settings of the other tabs are not drawn yet
        Assert.Contains(section.GetVisualDescendants().OfType<Button>(), b => Equals(b.Tag, "browser-install"));
        Assert.DoesNotContain(section.GetVisualDescendants().OfType<ComboBox>(), c => c.ItemsSource is IEnumerable<string> o && o.Contains("asserts only"));
        tabs.SelectedIndex = 2;
        Pump();
        Assert.Contains(section.GetVisualDescendants().OfType<ComboBox>(), c => c.ItemsSource is IEnumerable<string> o && o.Contains("asserts only"));
        tabs.SelectedIndex = 1;
        Pump();
        Assert.Contains(section.GetVisualDescendants().OfType<ComboBox>(), c => c.ItemsSource is IEnumerable<string> o && o.Contains("msedge"));   // chrome and msedge are chosen here
        Assert.DoesNotContain(section.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Channel");   // no separate channel field
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("WebFlow", "webflow-tabs", "Recording,Requests,Timing and checks", "webflow-record", "Each request within (s)")]
    [InlineData("Desktop", "desktop-tabs", "Recording,Program,Screenshot", "desktop-record", "Whole script within (s)")]
    public void A_WebFlow_or_Desktop_step_has_its_own_tab_with_tabs_like_a_browser_step_and_only_the_fields_it_uses(string type, string tabsTag, string headers, string recordButton, string settingLabel)
    {
        using var dir = new TempDir();
        var (window, shell, step) = Open(dir);
        step.Write("steptype", type);
        Pump();
        var ownTab = window.GetVisualDescendants().OfType<ToggleButton>().Single(b => Equals(b.Tag, "step-tab-browser"));
        Assert.True(ownTab.IsVisible);
        Assert.Equal(type == "WebFlow" ? "Web" : type, ownTab.Content);
        var form = window.GetVisualDescendants().OfType<StepFormView>().Single();
        var labels = window.GetVisualDescendants().OfType<TextBlock>().Select(x => x.Text).ToList();
        foreach (var unused in new[] { "Verb", "Target URL", "Content type", "Expected status", "Response timeout" }) Assert.DoesNotContain(labels, l => l is not null && l.Equals(unused, StringComparison.OrdinalIgnoreCase));   // the HTTP step's fields are not shown
        ownTab.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump();
        Assert.True(form.ShowingBrowser);
        var section = window.GetVisualDescendants().OfType<StepTypeSection>().Single(x => x.IsEffectivelyVisible);
        var tabs = section.GetVisualDescendants().OfType<TabControl>().Single(x => Equals(x.Tag, tabsTag));
        Assert.Equal(headers.Split(','), tabs.Items.OfType<TabItem>().Select(x => (string?)x.Header));
        Assert.Contains(section.GetVisualDescendants().OfType<Button>(), b => Equals(b.Tag, recordButton));   // the Recording tab is open first
        tabs.SelectedIndex = 1;
        Pump();
        Assert.Contains(section.GetVisualDescendants().OfType<TextBlock>(), x => x.Text == settingLabel);
        window.Close();
    }

    [AvaloniaFact]
    public void A_later_browser_step_can_choose_the_browser_of_an_earlier_step_that_shares_it()
    {
        using var dir = new TempDir();
        var (window, shell, first) = Open(dir);
        var editor = shell.Current!;
        first.Write("steptype", "Browser");
        first.Write("stepconfig", "{\"ShareBrowser\":\"yes\"}");
        var secondName = editor.AddStepOfType("Browser", afterStep: first.CurrentName)!;
        Pump();
        var second = editor.StepRows.Single(r => r.CurrentName == secondName);
        var section = new StepTypeSection(second, browserTabsOnly: true);
        window.Content = section;
        Pump();
        var tabs = section.GetVisualDescendants().OfType<TabControl>().Single(t => Equals(t.Tag, "browser-tabs"));
        tabs.SelectedIndex = 1;
        Pump();
        foreach (var part in section.GetVisualDescendants().OfType<Expander>().ToList()) part.IsExpanded = true;   // the sharing and login settings are in a closed section
        Pump();
        var choice = section.GetVisualDescendants().OfType<ComboBox>().Single(c => c.ItemsSource is IEnumerable<string> o && o.Contains(first.CurrentName));
        Assert.Equal(["", first.CurrentName], ((IEnumerable<string>)choice.ItemsSource!).ToList());   // only the earlier step that shares, and "none"
        Assert.Contains(section.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Work in the browser of step");
        window.Close();
    }

    [AvaloniaFact]
    public void Start_with_the_login_lists_the_logins_other_browser_steps_save_and_still_takes_a_typed_name()
    {
        using var dir = new TempDir();
        var (window, shell, first) = Open(dir);
        var editor = shell.Current!;
        first.Write("steptype", "Browser");
        first.Write("stepconfig", "{\"SaveLogin\":\"admin_user_\"}");
        var secondName = editor.AddStepOfType("Browser", afterStep: first.CurrentName)!;
        Pump();
        var second = editor.StepRows.Single(r => r.CurrentName == secondName);
        second.Write("stepconfig", "{\"SaveLogin\":\"clerk\"}");
        var thirdName = editor.AddStepOfType("Browser", afterStep: second.CurrentName)!;
        Pump();
        var third = editor.StepRows.Single(r => r.CurrentName == thirdName);
        var section = new StepTypeSection(third, browserTabsOnly: true);
        window.Content = section;
        Pump();
        var tabs = section.GetVisualDescendants().OfType<TabControl>().Single(t => Equals(t.Tag, "browser-tabs"));
        tabs.SelectedIndex = 1;
        Pump();
        foreach (var part in section.GetVisualDescendants().OfType<Expander>().ToList()) part.IsExpanded = true;   // the sharing and login settings are in a closed section
        Pump();
        var box = section.GetVisualDescendants().OfType<AutoCompleteBox>().Single();
        Assert.Equal(["admin_user_", "clerk"], ((IEnumerable<string>)box.ItemsSource!).ToList());
        box.Text = "clerk";
        box.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Input.InputElement.LostFocusEvent));
        Pump();
        Assert.Contains("\"UseLogin\":\"clerk\"", third.Value("stepconfig").Replace(" ", string.Empty));
        window.Close();
    }

    [AvaloniaFact]
    public void A_desktop_step_has_its_own_settings_and_is_in_the_list_of_step_types()
    {
        Assert.Contains("Desktop", StepOptions.StepTypes);
        Assert.True(StepTypeSection.HasSettings("desktop"));
        Assert.Contains("UI Automation", StepTypeSection.Describe("desktop"));
        Assert.Equal("step-types#desktop", StepTypeSection.ManualTarget("desktop"));
    }

    [AvaloniaFact]
    public void The_desktop_recorder_window_says_why_it_cannot_record_here_and_keeps_an_existing_script()
    {
        var window = new LoadTestingTool.UI.DesktopRecorderWindow("await Click(\"id=a\");", () => throw new PlatformNotSupportedException("Windows only"));
        window.Show();
        var start = window.GetVisualDescendants().OfType<Button>().First(b => (b.Tag as string) == "desktop-start");
        start.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var status = window.GetVisualDescendants().OfType<TextBlock>().First(t => (t.Tag as string) == "desktop-status");
        Assert.Contains("Windows only", status.Text);
        Assert.Equal("await Click(\"id=a\");", window.Script);
        window.Close();
    }

    [AvaloniaFact]
    public void Picking_a_control_in_the_desktop_recorder_offers_checks_and_writes_the_chosen_one()
    {
        var window = new LoadTestingTool.UI.DesktopRecorderWindow(null, () => throw new PlatformNotSupportedException("x"));
        window.Show();
        var control = new LoadTestingTool.Execution.Desktop.DesktopClick("Calc", "txtName", "Name", string.Empty, "Edit", "Anna", Checked: null, Enabled: true);
        window.ShowPick(control);
        var options = window.GetVisualDescendants().OfType<Button>().Where(b => (b.Tag as string) == "desktop-pick-option").ToList();
        Assert.Contains(options, b => Equals(b.Content, "Text equals"));
        Assert.DoesNotContain(options, b => Equals(b.Content, "Is ticked"));
        window.GetVisualDescendants().OfType<TextBox>().First(t => (t.Tag as string) == "desktop-pick-text").Text = "Anne";     // the text to check can be changed
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        options = window.GetVisualDescendants().OfType<Button>().Where(b => (b.Tag as string) == "desktop-pick-option").ToList();
        options.First(b => Equals(b.Content, "Text equals")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Contains("await Window(\"Calc\");", window.Script);
        Assert.Contains("await ExpectText(\"id=txtName\", \"Anne\");", window.Script);
        Assert.False(window.GetVisualDescendants().OfType<StackPanel>().First(p => (p.Tag as string) == "desktop-pick").IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void A_pick_that_finds_no_control_says_so_and_the_pick_key_can_be_chosen()
    {
        var window = new LoadTestingTool.UI.DesktopRecorderWindow(null, () => throw new PlatformNotSupportedException("x"));
        window.Show();
        window.OnPicked(null);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var status = window.GetVisualDescendants().OfType<TextBlock>().First(t => (t.Tag as string) == "desktop-status");
        Assert.Contains("no control of another program under the pointer", status.Text);
        var key = window.GetVisualDescendants().OfType<ComboBox>().First(c => (c.Tag as string) == "desktop-pick-key");
        Assert.Equal("Right Ctrl", key.SelectedItem);
        Assert.DoesNotContain("F8", status.Text);
        Assert.True(window.GetVisualDescendants().OfType<Button>().First(b => (b.Tag as string) == "desktop-pick-now").IsEnabled);   // also before Start
        window.Close();
    }

    [AvaloniaFact]
    public void Graphql_settings_use_the_runners_keys_and_keep_other_keys()
    {
        using var dir = new TempDir();
        var (window, shell, step) = Open(dir);
        step.Write("steptype", "GraphQL");
        step.Write("stepconfig", "{\"OperationName\":\"Old\",\"Extra\":1}");
        Pump();
        var section = window.GetVisualDescendants().OfType<StepTypeSection>().Single();
        var box = section.GetVisualDescendants().OfType<TextBox>().First(t => t.Text == "Old");
        box.Text = "GetCustomers";
        Leave(box);
        // the query is the template: no inline query or query file field for a new step, and Variables are name/value rows
        Assert.DoesNotContain(section.GetVisualDescendants().OfType<TextBox>(), t => t.Watermark == "Used when no template is set.");
        section.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, "pair-add-Variables")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump();
        section = window.GetVisualDescendants().OfType<StepTypeSection>().Single();
        var name = section.GetVisualDescendants().OfType<TextBox>().Single(t => Equals(t.Tag, "pair-name"));
        var value = section.GetVisualDescendants().OfType<TextBox>().Single(t => Equals(t.Tag, "pair-value"));
        name.Text = "id"; value.Text = "42"; Leave(value);
        var json = JsonNode.Parse(shell.Current!.FocusedStep!.Value("stepconfig"))!.AsObject();
        Assert.Equal("GetCustomers", json["OperationName"]!.ToString());
        Assert.Equal(42, (int)json["Variables"]!["id"]!);
        Assert.Equal(1, (int)json["Extra"]!);
        window.Close();
    }

    [AvaloniaFact]
    public void An_older_step_that_still_has_an_inline_query_keeps_showing_it()
    {
        using var dir = new TempDir();
        var (window, _, step) = Open(dir);
        step.Write("steptype", "GraphQL");
        step.Write("stepconfig", "{\"Inline\":\"query { a }\"}");
        Pump();
        var section = window.GetVisualDescendants().OfType<StepTypeSection>().Single();
        Assert.Contains(section.GetVisualDescendants().OfType<TextBox>(), t => t.Text == "query { a }");
        window.Close();
    }

    [AvaloniaFact]
    public void Sql_parameters_are_rows_and_keep_text_and_numbers_apart()
    {
        using var dir = new TempDir();
        var (window, shell, step) = Open(dir);
        step.Write("steptype", "SQL");
        step.Write("stepconfig", "{\"ConnectionProfile\":\"Main\",\"Parameters\":{\"id\":7,\"name\":\"_name_\"}}");
        Pump();
        var section = window.GetVisualDescendants().OfType<StepTypeSection>().Single();
        Assert.Equal(["id", "name"], section.GetVisualDescendants().OfType<TextBox>().Where(t => Equals(t.Tag, "pair-name") && t.Text is "id" or "name").Select(t => t.Text!).ToList());
        var value = section.GetVisualDescendants().OfType<TextBox>().First(t => Equals(t.Tag, "pair-value") && t.Text == "7");
        value.Text = "8"; Leave(value);
        var json = JsonNode.Parse(shell.Current!.FocusedStep!.Value("stepconfig"))!.AsObject();
        Assert.Equal(8, (int)json["Parameters"]!["id"]!);
        Assert.Equal("_name_", json["Parameters"]!["name"]!.ToString());
        Assert.Equal("Main", json["ConnectionProfile"]!.ToString());
        window.Close();
    }

    private static ComboBox TaggedCombo(Control root, string tag) => root.GetVisualDescendants().OfType<ComboBox>().Single(c => Equals(c.Tag, tag));

    [AvaloniaFact]
    public void One_response_check_drop_list_sets_the_three_assertion_columns_together()
    {
        using var dir = new TempDir();
        var (window, shell, step) = Open(dir);
        step.Write("steptype", "HTTP");
        Pump();
        var form = window.GetVisualDescendants().OfType<StepFormView>().Single();
        Assert.DoesNotContain("Ignore empty", Labels(form));
        Assert.DoesNotContain("Only response", Labels(form));
        Assert.Contains("Response check", Labels(form));
        var box = TaggedCombo(form, "response-check");
        Assert.Equal(0, box.SelectedIndex);   // strict is the default
        box.SelectedIndex = 2; Pump();
        Assert.Equal(("True", "True", "False"), (shell.Current!.FocusedStep!.Value("assert"), shell.Current!.FocusedStep!.Value("assertonlyresponse"), shell.Current!.FocusedStep!.Value("ignoreempty")));
        box = TaggedCombo(window.GetVisualDescendants().OfType<StepFormView>().Single(), "response-check"); box.SelectedIndex = 1; Pump();
        Assert.Equal(("True", "False", "True"), (shell.Current!.FocusedStep!.Value("assert"), shell.Current!.FocusedStep!.Value("assertonlyresponse"), shell.Current!.FocusedStep!.Value("ignoreempty")));
        box = TaggedCombo(window.GetVisualDescendants().OfType<StepFormView>().Single(), "response-check"); box.SelectedIndex = 3; Pump();
        Assert.Equal("False", shell.Current!.FocusedStep!.Value("assert"));
        // a workbook that already has the old columns shows the matching choice
        foreach (var (k, v) in new[] { ("assert", "True"), ("assertonlyresponse", "True"), ("ignoreempty", "False") }) shell.Current!.FocusedStep!.Write(k, v);
        Pump();
        Assert.Equal(2, TaggedCombo(window.GetVisualDescendants().OfType<StepFormView>().Single(), "response-check").SelectedIndex);
        window.Close();
    }

    [AvaloniaFact]
    public void The_parent_drop_list_offers_top_level_control_steps_and_the_else_branch_but_never_itself_or_its_children()
    {
        using var dir = new TempDir();
        var (window, shell, step) = Open(dir);
        var editor = shell.Current!;
        while (editor.StepRows.Count < 3) editor.AddStepCommand.Execute(null);
        StepRowViewModel Row(string name) => editor.StepRows.First(r => r.CurrentName == name);
        var names = editor.StepRows.Take(3).Select(r => r.CurrentName).ToArray();
        Row(names[0]).Write("steptype", "If"); Row(names[1]).Write("steptype", "For"); Row(names[2]).Write("steptype", "HTTP");
        Row(names[1]).Write("parent", names[0]);
        var (a, b, c) = (Row(names[0]), Row(names[1]), Row(names[2]));   // b (For) sits in the then branch of a (If)
        shell.SelectedNode = shell.Instances[0].Testcases[0].StepNodes.First(n => n.Name == c.CurrentName);
        Pump();
        var form = window.GetVisualDescendants().OfType<StepFormView>().Single();
        var box = TaggedCombo(form, "parent-box");
        var items = box.ItemsSource!.Cast<string>().ToList();
        Assert.StartsWith("Top level", items[0]);
        Assert.Contains(items, t => t.Contains(a.CurrentName) && t.Contains("then branch"));
        Assert.Contains(items, t => t.Contains(a.CurrentName) && t.Contains("else branch"));
        Assert.Contains(items, t => t.StartsWith(b.CurrentName) && t.Contains("(For)"));
        box.SelectedItem = items.Single(t => t.Contains(a.CurrentName) && t.Contains("else branch")); Pump();
        Assert.Equal(a.CurrentName + ":else", Row(c.CurrentName).Value("parent"));
        box = TaggedCombo(window.GetVisualDescendants().OfType<StepFormView>().Single(), "parent-box"); box.SelectedIndex = 0; Pump();
        Assert.Equal(string.Empty, Row(c.CurrentName).Value("parent"));
        // the If cannot be put inside its own child
        shell.SelectedNode = shell.Instances[0].Testcases[0].StepNodes.First(n => n.Name == a.CurrentName);
        Pump();
        var own = TaggedCombo(window.GetVisualDescendants().OfType<StepFormView>().Single(), "parent-box").ItemsSource!.Cast<string>().ToList();
        Assert.DoesNotContain(own, t => t.Contains(a.CurrentName));
        Assert.DoesNotContain(own, t => t.StartsWith(b.CurrentName));
        window.Close();
    }

    [AvaloniaFact]
    public void The_file_step_has_a_text_encoding_choice_for_text_actions_only()
    {
        using var dir = new TempDir();
        var (window, shell, step) = Open(dir);
        step.Write("steptype", "File");
        step.Write("stepconfig", "{\"Action\":\"Read\",\"Path\":\"old.txt\"}");
        Pump();
        var form = window.GetVisualDescendants().OfType<StepFormView>().Single();
        Assert.Contains("Text encoding", Labels(form));
        step.Write("stepconfig", "{\"Action\":\"ReadBinary\",\"Path\":\"x.bin\"}");
        Pump();
        Assert.DoesNotContain("Text encoding", Labels(window.GetVisualDescendants().OfType<StepFormView>().Single()));
        window.Close();
    }

    [AvaloniaFact]
    public void The_sql_password_is_never_shown_and_can_be_removed()
    {
        using var dir = new TempDir();
        var (window, shell, step) = Open(dir);
        step.Write("steptype", "SQL");
        step.Write("stepconfig", "{\"Provider\":\"SqlServer\",\"ConnectionString\":\"Server=db;User Id=a;Password={password}\",\"Password\":\"enc:v1:AAAA\"}");
        Pump();
        var section = window.GetVisualDescendants().OfType<StepTypeSection>().Single();
        Assert.DoesNotContain(section.GetVisualDescendants().OfType<TextBox>(), t => (t.Text ?? string.Empty).Contains("enc:v1:"));
        Assert.Contains("saved", section.GetVisualDescendants().OfType<TextBlock>().Single(t => Equals(t.Tag, "password-status")).Text);
        Assert.DoesNotContain(section.GetVisualDescendants().OfType<TextBox>(), t => t.Watermark?.Contains("Profile name") == true);   // no connection profile field for a new step
        section.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, "password-clear")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump();
        var json = JsonNode.Parse(shell.Current!.FocusedStep!.Value("stepconfig"))!.AsObject();
        Assert.False(json.ContainsKey("Password"));
        Assert.Equal("SqlServer", json["Provider"]!.ToString());
        window.Close();
    }

    [AvaloniaFact]
    public void The_manual_action_message_can_come_from_a_request_column()
    {
        using var dir = new TempDir();
        var (window, shell, step) = Open(dir);
        step.Write("steptype", "ActionManual");
        Pump();
        var section = window.GetVisualDescendants().OfType<StepTypeSection>().Single();
        section.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, "message-column")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump();
        var json = JsonNode.Parse(shell.Current!.FocusedStep!.Value("stepconfig"))!.AsObject();
        Assert.Equal("_message_", json["Message"]!.ToString());
        Assert.False(shell.Current!.AddControlColumn(step.CurrentName, "message"));   // the request column Step.message exists now
        window.Close();
    }

    [AvaloniaFact]
    public void The_step_config_area_switches_between_guided_fields_and_the_text_and_shares_the_value()
    {
        using var dir = new TempDir();
        var (window, shell, step) = Open(dir);
        step.Write("steptype", "SQL");
        step.Write("stepconfig", "{\"ConnectionProfile\":\"Main\"}");
        Pump();
        var form = window.GetVisualDescendants().OfType<StepFormView>().Single();
        Assert.True(form.GetVisualDescendants().OfType<StepTypeSection>().Single().IsEffectivelyVisible);
        form.GetVisualDescendants().OfType<ToggleButton>().Single(b => Equals(b.Tag, "stepconfig-text")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump();
        Assert.False(form.GetVisualDescendants().OfType<StepTypeSection>().Single().IsEffectivelyVisible);
        var raw = form.GetVisualDescendants().OfType<TextBox>().Single(t => t.IsEffectivelyVisible && t.Text == "{\"ConnectionProfile\":\"Main\"}");
        raw.Text = "{\"ConnectionProfile\":\"Other\"}"; Leave(raw);
        form.GetVisualDescendants().OfType<ToggleButton>().Single(b => Equals(b.Tag, "stepconfig-guided")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump();
        Assert.Contains(form.GetVisualDescendants().OfType<TextBox>(), t => t.IsEffectivelyVisible && t.Text == "Other");
        window.Close();
    }

    [AvaloniaFact]
    public void A_manual_action_step_has_a_Message_box_that_writes_the_step_config()
    {
        using var dir = new TempDir();
        var (window, shell, step) = Open(dir);
        step.Write("steptype", "ActionManual");
        step.Write("stepconfig", "");
        Pump();
        var section = window.GetVisualDescendants().OfType<StepTypeSection>().Single();
        var box = section.GetVisualDescendants().OfType<TextBox>().First(t => t.Watermark is { } w && w.StartsWith("What the person sees"));
        box.Text = "Approve order _orderId_";
        Leave(box);
        Assert.Equal("Approve order _orderId_", JsonNode.Parse(shell.Current!.FocusedStep!.Value("stepconfig"))!["Message"]!.ToString());
        window.Close();
    }

    [AvaloniaFact]
    public void Wcf_settings_use_the_runners_keys_and_keep_other_keys()
    {
        using var dir = new TempDir();
        var (window, shell, step) = Open(dir);
        step.Write("steptype", "WCF");
        step.Write("stepconfig", "{\"SoapAction\":\"urn:old\",\"Extra\":1}");
        Pump();
        var section = window.GetVisualDescendants().OfType<StepTypeSection>().Single();
        var box = section.GetVisualDescendants().OfType<TextBox>().First(t => t.Text == "urn:old");
        box.Text = "urn:new";
        Leave(box);
        var user = section.GetVisualDescendants().OfType<StackPanel>().First(p => p.Children.Count >= 2 && p.Children[0].GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "User name")).GetVisualDescendants().OfType<TextBox>().First();   // the field under the label "User name"
        user.Text = "svc";
        Leave(user);
        var json = JsonNode.Parse(shell.Current!.FocusedStep!.Value("stepconfig"))!.AsObject();
        Assert.Equal("urn:new", json["SoapAction"]!.ToString());
        Assert.Equal("svc", json["Username"]!.ToString());
        Assert.Equal(1, (int)json["Extra"]!);
        Assert.True(StepTypeSection.HasSettings("WCF"));
        Assert.Contains("SOAP", StepTypeSection.Describe("WCF"));
        Assert.Contains("WCF", StepOptions.StepTypes);
        Assert.NotNull(LoadTestingTool.UI.StepTypeGuide.For("WCF"));
        Assert.NotEqual(TreeIcons.ForStep("HTTP"), TreeIcons.ForStep("WCF"));
        window.Close();
    }

    [AvaloniaFact]
    public void Multipart_content_type_shows_a_parts_editor_that_writes_parts()
    {
        using var dir = new TempDir();
        var (window, shell, step) = Open(dir);
        Assert.Empty(window.GetVisualDescendants().OfType<StepTypeSection>().SelectMany(s => Labels(s)).Where(t => t == "MULTIPART FORM PARTS"));
        step.Write("contenttype", "multipart/form-data");
        Pump();
        var section = window.GetVisualDescendants().OfType<StepTypeSection>().Single();
        Assert.Contains("MULTIPART FORM PARTS", Labels(section));
        section.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "＋ File").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        var name = section.GetVisualDescendants().OfType<TextBox>().First(t => t.Watermark == "Form field name");
        name.Text = "document";
        Leave(name);
        var path = section.GetVisualDescendants().OfType<TextBox>().First(t => t.Watermark == "Path, e.g. Files/sample.pdf");
        path.Text = "Files/sample.pdf";
        Leave(path);
        var part = JsonNode.Parse(shell.Current!.FocusedStep!.Value("stepconfig"))!["Parts"]!.AsArray()[0]!;
        Assert.Equal("document", part["Name"]!.ToString());
        Assert.Equal("file", part["Type"]!.ToString());
        Assert.Equal("Files/sample.pdf", part["Path"]!.ToString());
        Assert.Equal("application/octet-stream", part["ContentType"]!.ToString());
        var shots = Environment.GetEnvironmentVariable("UI_SCREENSHOT_DIR") ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ui-shots");
        Directory.CreateDirectory(shots);
        window.CaptureRenderedFrame()!.Save(System.IO.Path.Combine(shots, "step-multipart.png"));
        window.Close();
    }

    [Fact]
    public void Old_global_columns_are_hidden_and_opening_leaves_the_workbook_unchanged_until_saved()
    {
        using var dir = new TempDir();
        var path = Samples.CreateLarge(dir, rows: 3);
        var doc = LoadTestingTool.Editing.WorkbookDocument.Load(path);
        foreach (var header in new[] { "Threads", "Iterations", "Output Variable", "Environments", "ThreadIntervalMs", "IterationIntervalMs" }) doc.Config.EnsureColumn(header);
        doc.Save();
        var vm = new DataEditorViewModel(path);
        Assert.False(vm.IsDirty);
        Assert.DoesNotContain(vm.StepColumns, c => LegacyColumns.IsLegacy(c.Title));
        vm.StepRows[0].Cells[vm.StepRows[0].CellOf("verb")] = "PUT";
        vm.SaveCommand.Execute(null);
        var saved = LoadTestingTool.Editing.WorkbookDocument.Load(path);
        Assert.DoesNotContain(saved.Config.Headers, h => LegacyColumns.IsLegacy(h));
    }

    [AvaloniaFact]
    public void Headers_with_a_value_show_and_empty_ones_hide_until_added()
    {
        using var dir = new TempDir();
        var (window, shell, step) = Open(dir);
        shell.AddStep(shell.Instances[0].Testcases[0]);
        var editor = shell.Current!;
        editor.StepRows[0].Write("header_Authorization", "Bearer x");
        Pump();
        editor = shell.Current!;
        var first = editor.StepRows[0];
        editor.ShowAllStepsCommand.Execute(null);
        editor.StepRows[0].IsExpanded = true;
        editor.StepRows[1].IsExpanded = true;
        Pump();
        var forms = window.GetVisualDescendants().OfType<StepFormView>().ToList();
        Assert.Equal(2, forms.Count);
        Assert.Contains("Authorization", Labels(forms[0]));
        Assert.DoesNotContain("Authorization", Labels(forms[1]));
        Assert.Equal("", editor.StepRows[1].Value("header_Authorization"));
        // adding it to the second step writes into its own, empty cell
        var add = forms[1].GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "＋ Add");
        forms[1].GetVisualDescendants().OfType<AutoCompleteBox>().First().Text = "authorization";
        forms[1].GetVisualDescendants().OfType<TextBox>().First(t => t.Watermark == "Value").Text = "Bearer y";
        add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        Assert.Equal("Bearer y", shell.Current!.StepRows[1].Value("header_Authorization"));
        Assert.Equal("Bearer x", shell.Current!.StepRows[0].Value("header_Authorization"));
        Assert.DoesNotContain(shell.Current!.Document.Config.Headers, h => h.Equals("header_authorization", StringComparison.Ordinal));
        window.Close();
    }

    [AvaloniaFact]
    public void Sql_and_non_http_steps_show_no_headers_and_every_type_keeps_an_editable_template()
    {
        using var dir = new TempDir();
        var (window, shell, step) = Open(dir);
        step.Write("steptype", "SQL");
        Pump();
        var form = window.GetVisualDescendants().OfType<StepFormView>().Single();
        Assert.DoesNotContain("HEADERS", Labels(form));
        form.ShowTab(true);   // the template is on its own tab
        Pump();
        Assert.Contains("TEMPLATE · create.json", Labels(form));
        shell.Current!.FocusedStep!.Write("templetsource", "");
        Pump();
        form = window.GetVisualDescendants().OfType<StepFormView>().Single();
        Assert.False(form.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().Single().IsReadOnly);
        form.TemplateText = "select 1";
        Assert.True(form.SaveTemplate());
        Pump();
        var updated = shell.Current!.FocusedStep!.Value("templetsource");
        Assert.EndsWith(".sql", updated);
        Assert.True(File.Exists(System.IO.Path.Combine(shell.Current.TemplatesFolder, updated)));
        window.Close();
    }

    [AvaloniaFact]
    public void A_template_named_in_the_field_is_created_in_that_folder_on_save()
    {
        using var dir = new TempDir();
        var (window, shell, step) = Open(dir);
        step.Write("templetsource", "requests/new-customer.json");
        Pump();
        var form = window.GetVisualDescendants().OfType<StepFormView>().Single();
        form.TemplateText = "{\"id\": 1}";
        Assert.True(form.SaveTemplate());
        Assert.True(File.Exists(System.IO.Path.Combine(shell.Current!.TemplatesFolder, "requests", "new-customer.json")));
        Assert.Equal("requests/new-customer.json", shell.Current.FocusedStep!.Value("templetsource"));
        window.Close();
    }

    [AvaloniaFact]
    public void Typing_a_name_and_clicking_save_creates_the_file_even_with_no_content_or_focus_change()
    {
        using var dir = new TempDir();
        var (window, shell, step) = Open(dir);
        var form = window.GetVisualDescendants().OfType<StepFormView>().Single();
        var field = form.GetVisualDescendants().OfType<TextBox>().First(t => t.Text == "create.json");
        field.Text = "test.json";           // typed, focus not left yet
        form.TemplateText = "";             // nothing written in the editor either
        Assert.True(form.SaveTemplate());
        Assert.True(File.Exists(System.IO.Path.Combine(shell.Current!.TemplatesFolder, "test.json")));
        Assert.Equal("test.json", shell.Current.FocusedStep!.Value("templetsource"));
        window.Close();
    }

    [AvaloniaFact]
    public void Saving_the_workbook_also_creates_a_template_that_was_only_named()
    {
        using var dir = new TempDir();
        var (window, shell, step) = Open(dir);
        step.Write("templetsource", "named-only.json");
        Pump();
        var editor = shell.Current!;
        Assert.False(File.Exists(System.IO.Path.Combine(editor.TemplatesFolder, "named-only.json")));
        editor.SaveCommand.Execute(null);
        Assert.True(File.Exists(System.IO.Path.Combine(editor.TemplatesFolder, "named-only.json")));
        window.Close();
    }

    /// <summary>The visible Web settings of the step, with the tab of this tag open.</summary>
    private static StepTypeSection WebTab(Window window, string tab)
    {
        if (!window.GetVisualDescendants().OfType<StepTypeSection>().Any(x => x.IsEffectivelyVisible))
        {
            window.GetVisualDescendants().OfType<ToggleButton>().Single(b => Equals(b.Tag, "step-tab-browser")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump();
        }
        var section = window.GetVisualDescendants().OfType<StepTypeSection>().Single(x => x.IsEffectivelyVisible);
        var tabs = section.GetVisualDescendants().OfType<TabControl>().Single(t => Equals(t.Tag, "browser-tabs") || Equals(t.Tag, "webflow-tabs"));
        tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(t => Equals(t.Tag, tab));
        Pump();
        return section;
    }

    private static List<string?> TabHeaders(StepTypeSection section) => section.GetVisualDescendants().OfType<TabControl>().Single(t => Equals(t.Tag, "browser-tabs") || Equals(t.Tag, "webflow-tabs")).Items.OfType<TabItem>().Select(t => (string?)t.Header).ToList();

    private static void ChooseMode(StepTypeSection section, string mode)
    {
        section.GetVisualDescendants().OfType<ComboBox>().Single(c => Equals(c.Tag, "web-mode")).SelectedItem = mode;
        Pump(); Pump();
    }

    [AvaloniaFact]
    public void The_web_step_has_one_How_it_runs_choice_and_each_mode_shows_its_own_tabs_and_settings()
    {
        using var dir = new TempDir();
        var (window, shell, first) = Open(dir);
        var name = first.CurrentName;
        LoadTestingTool.UI.DataEditor.StepRowViewModel Step() => shell.Current!.StepRows.Single(r => r.CurrentName == name);
        window.Height = 1600;
        Step().Write("steptype", "Browser");
        Step().Write("templetsource", "login.cs");
        Pump();
        var form = WebTab(window, "tab-browser");
        var titles = form.GetVisualDescendants().OfType<Expander>().Select(e => e.Tag as string).ToList();
        Assert.Equal(["section-Browser and window", "section-Sharing, logins and Windows sign-in", "section-Page size, devices and other browsers"], titles);
        Assert.Contains(form.GetVisualDescendants().OfType<ToggleSwitch>(), t => Equals(t.Tag, "switch-MeasureSpeed"));   // a yes/no is a switch
        Assert.DoesNotContain(form.GetVisualDescendants().OfType<ComboBox>(), c => c.ItemsSource is IEnumerable<string> o && o.SequenceEqual(["no", "yes"]));
        Assert.Contains(form.GetVisualDescendants().OfType<TextBox>(), t => t.Watermark == "default 60");   // the default, not a cut-off sentence
        Assert.Equal("Web · Real browser", form.GetVisualDescendants().OfType<TextBlock>().Single(t => Equals(t.Tag, "web-badge")).Text);
        Assert.Equal(["Script", "Browser", "Debug"], TabHeaders(form));

        ChooseMode(form, "Hybrid load");
        form = WebTab(window, "tab-requests");
        Assert.Equal(["Script", "Requests", "Browser", "Timing and checks", "Debug"], TabHeaders(form));
        Assert.Contains("\"HybridLoad\":\"yes\"", Step().Value("stepconfig").Replace(" ", string.Empty));
        Assert.Contains(form.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Browser users");
        Assert.Contains(form.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Start load users with");
        Assert.Contains(form.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Keep this recording");
        Assert.StartsWith("Not recorded yet", form.GetVisualDescendants().OfType<TextBlock>().Single(t => Equals(t.Tag, "web-recording-info")).Text);
        Assert.StartsWith("Row 1 runs the real browser", form.GetVisualDescendants().OfType<TextBlock>().Single(t => Equals(t.Tag, "run-mode-explain")).Text);
        form = WebTab(window, "tab-timing");   // the load users get the WebFlow pauses and sending again
        Assert.Contains(form.GetVisualDescendants().OfType<Expander>(), e => Equals(e.Tag, "section-Pauses"));

        ChooseMode(form, "Lite browser");
        form = WebTab(window, "tab-browser");
        Assert.Equal(["Script", "Browser", "Debug"], TabHeaders(form));
        Assert.Contains(form.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Users per browser");
        Assert.DoesNotContain(form.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Browser users");   // hybrid is off again
        Assert.Contains("\"HybridLoad\":\"no\"", Step().Value("stepconfig").Replace(" ", string.Empty));

        // Requests only makes it a WebFlow step with the requests as its template; back again restores the script
        Step().Write("stepconfig", "{\"SaveAsWebFlow\":\"login-load.json\"}");
        Pump(); Pump();
        form = WebTab(window, "tab-requests");
        Assert.Equal(["Script", "Requests", "Browser", "Debug"], TabHeaders(form));
        ChooseMode(form, "Requests only");
        Assert.Equal("WebFlow", Step().Value("steptype"));
        Assert.Equal("login-load.json", Step().Value("templetsource"));
        form = WebTab(window, "tab-requests");
        Assert.Equal(["Recording", "Requests", "Timing and checks"], TabHeaders(form));
        Assert.Equal("Web · Requests only", form.GetVisualDescendants().OfType<TextBlock>().Single(t => Equals(t.Tag, "web-badge")).Text);
        ChooseMode(form, "Real browser");
        Assert.Equal("Browser", Step().Value("steptype"));
        Assert.Equal("login.cs", Step().Value("templetsource"));
        Assert.Contains("\"WebRequests\":\"login-load.json\"", Step().Value("stepconfig").Replace(" ", string.Empty));
        window.Close();
    }

    [AvaloniaFact]
    public void Keep_on_a_noise_suggestion_is_remembered_and_Use_teaches_requests_like_it()
    {
        using var dir = new TempDir();
        var old = LoadTestingTool.Execution.LocalAi.LocalAiSettings.FilePath;
        LoadTestingTool.Execution.LocalAi.LocalAiSettings.FilePath = System.IO.Path.Combine(dir.Path, "local-ai.json");
        try
        {
            var (window, _, step) = Open(dir);
            window.Height = 1600;
            step.Write("steptype", "Browser");
            step.Write("stepconfig", "{\"HybridLoad\":\"yes\"}");
            Pump();
            var form = WebTab(window, "tab-requests");
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(form.HybridFile()!)!);
            var flow = new LoadTestingTool.Execution.WebFlow.WebFlowDefinition
            {
                Requests = new[] { "/asp/keepalive.asp", "/asp/emptypage.asp", "/asp/status_1.asp", "/asp/status_2.asp", "/asp/case.asp" }.Select(p => new LoadTestingTool.Execution.WebFlow.WebFlowRequest { Method = "GET", Url = "https://site" + p }).ToList(),
            };
            flow.Noise = LoadTestingTool.Execution.HybridNoiseFinder.Find(flow);
            File.WriteAllText(form.HybridFile()!, flow.ToJson());
            step.Write("stepconfig", "{\"HybridLoad\":\"yes\",\"HybridBrowserUsers\":1}");
            Pump(); Pump();
            form = WebTab(window, "tab-requests");
            Button Find(string tag) => WebTab(window, "tab-requests").GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, tag));
            Assert.Contains(form.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Suggestions from the last recording (2)");
            Find("hybrid-noise-keep-/asp/keepalive.asp").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(); Pump();
            form = WebTab(window, "tab-requests");
            Assert.Empty(form.GetVisualDescendants().OfType<Button>().Where(b => Equals(b.Tag, "hybrid-noise-use-/asp/keepalive.asp")));   // kept: not suggested again
            var root = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(step.Editor!.WorkbookPath))!;
            Assert.False(Assert.Single(LoadTestingTool.Execution.LocalAi.NoiseLearning.Load(root)).Used);
            // a status page the person leaves out by hand once teaches the others like it
            LoadTestingTool.Execution.LocalAi.NoiseLearning.Remember(root, [new LoadTestingTool.Execution.WebFlow.HybridNoise { Path = "/asp/status_9.asp", Why = "by hand" }], used: true);
            step.Write("stepconfig", "{\"HybridLoad\":\"yes\",\"HybridBrowserUsers\":2}");
            Pump(); Pump();
            form = WebTab(window, "tab-requests");
            Assert.Contains(form.GetVisualDescendants().OfType<TextBlock>(), t => (t.Text ?? "").StartsWith("like /asp/status_9.asp"));
            Find("hybrid-noise-use-/asp/status_1.asp").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(); Pump();
            Assert.Contains(LoadTestingTool.Execution.LocalAi.NoiseLearning.Load(root), c => c.Path == "/asp/status_1.asp" && c.Used);
            window.Close();
        }
        finally { LoadTestingTool.Execution.LocalAi.LocalAiSettings.FilePath = old; }
    }

    [AvaloniaFact]
    public void The_hybrid_mode_shows_the_suggestions_of_the_last_recording_and_Use_adds_the_formula()
    {
        using var dir = new TempDir();
        var (window, _, step) = Open(dir);
        window.Height = 1600;
        step.Write("steptype", "Browser");
        step.Write("stepconfig", "{\"HybridLoad\":\"yes\"}");
        Pump();
        var form = WebTab(window, "tab-requests");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(form.HybridFile()!)!);
        File.WriteAllText(form.HybridFile()!, new LoadTestingTool.Execution.WebFlow.WebFlowDefinition
        {
            Requests = [new LoadTestingTool.Execution.WebFlow.WebFlowRequest { Method = "GET", Url = "https://site/asp/start.asp" }],
            Suggestions = [new LoadTestingTool.Execution.WebFlow.HybridSuggestion { Field = "ts", Value = "1765800000", Why = "a time stamp of the recording", Formula = "{{$unixtime}}" }],
            Noise = [new LoadTestingTool.Execution.WebFlow.HybridNoise { Path = "/asp/emptypage.asp", Count = 9, Why = "an empty page" }],
        }.ToJson());
        step.Write("stepconfig", "{\"HybridLoad\":\"yes\",\"HybridBrowserUsers\":1}");   // shown again with the file
        Pump(); Pump();
        form = WebTab(window, "tab-requests");
        Assert.StartsWith("Recorded ", form.GetVisualDescendants().OfType<TextBlock>().Single(t => Equals(t.Tag, "web-recording-info")).Text);
        Assert.Contains(form.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Suggestions from the last recording (2)");
        Assert.Contains(form.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "9 request(s) look like noise for the load users");
        form.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, "hybrid-noise-use-all")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump(); Pump();
        form = WebTab(window, "tab-requests");
        Assert.Contains(form.GetVisualDescendants().OfType<TextBox>(), t => (t.Text ?? string.Empty).Contains("/asp/emptypage.asp"));
        form.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, "hybrid-suggestion-use-ts")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump(); Pump();
        form = WebTab(window, "tab-requests");
        Assert.DoesNotContain(form.GetVisualDescendants().OfType<StackPanel>(), p => Equals(p.Tag, "hybrid-suggestions"));   // used: no longer suggested
        Assert.Contains(form.GetVisualDescendants().OfType<TextBox>(), t => (t.Text ?? string.Empty).Contains("ts = {{$unixtime}}"));
        // Record again deletes the saved requests, so the next run records new ones
        form.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, "web-record-again")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump(); Pump();
        Assert.False(File.Exists(form.HybridFile()!));
        form = WebTab(window, "tab-requests");
        Assert.StartsWith("Not recorded yet", form.GetVisualDescendants().OfType<TextBlock>().Single(t => Equals(t.Tag, "web-recording-info")).Text);
        window.Close();
    }

    [AvaloniaFact]
    public void Browser_and_WebFlow_steps_show_as_Web_in_the_step_type_list_and_keep_what_they_are()
    {
        using var dir = new TempDir();
        var (window, shell, first) = Open(dir);
        var name = first.CurrentName;
        LoadTestingTool.UI.DataEditor.StepRowViewModel Step() => shell.Current!.StepRows.Single(r => r.CurrentName == name);
        Step().Write("steptype", "WebFlow");
        Pump(); Pump();
        var typeBox = window.GetVisualDescendants().OfType<ComboBox>().First(c => c.IsEffectivelyVisible && c.ItemsSource is IEnumerable<string> o && o.Contains("Web") && o.Contains("Desktop") && !o.Contains("Browser"));
        Assert.Equal("Web", typeBox.SelectedItem);
        Assert.Equal("WebFlow", Step().Value("steptype"));   // shown as Web, still a WebFlow step
        typeBox.SelectedItem = "HTTP";
        Pump(); Pump();
        Assert.Equal("HTTP", Step().Value("steptype"));
        typeBox = window.GetVisualDescendants().OfType<ComboBox>().First(c => c.IsEffectivelyVisible && c.ItemsSource is IEnumerable<string> o && o.Contains("Web") && o.Contains("Desktop"));
        typeBox.SelectedItem = "Web";
        Pump(); Pump();
        Assert.Equal("Browser", Step().Value("steptype"));   // a new Web step is a Browser step (Real browser)
        Assert.Equal("Web", LoadTestingTool.UI.DataEditor.StepOptions.ShownType("webflow"));
        Assert.Equal("Browser", LoadTestingTool.UI.DataEditor.StepOptions.StoredType("Web"));
        window.Close();
    }
}
