using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using LoadTestingTool.Execution;
using LoadTestingTool.UI.DataEditor;
using Xunit;

namespace UiTests;

public class BrowserRecorderWindowTests
{
    [AvaloniaFact]
    public void Actions_list_with_code_and_can_be_edited()
    {
        var window = new BrowserRecorderWindow();
        window.Show();
        window.AddAction(new RecordedAction("goto", null, "https://a.test"));
        window.AddAction(new RecordedAction("click", new RecordedLocator("role", "Go", "button")));
        Assert.Equal(2, window.Actions.Count);
        Assert.Contains("GotoAsync", window.Code);
        var delete = window.GetVisualDescendants().OfType<Button>().First(b => (b.Tag as string) == "rec-delete");
        delete.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Single(window.Actions);
        Assert.NotNull(window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => (b.Tag as string) == "rec-start"));
        window.Close();
    }

    [AvaloniaFact]
    public void A_saved_recording_still_offers_its_ways_to_find_the_element_and_choosing_one_rewrites_the_line()
    {
        var script = BrowserCode.Generate([new RecordedAction("click", new RecordedLocator("css", "#save"),
            Choices: [new(new RecordedLocator("css", "#save"), "id #save", 1), new(new RecordedLocator("role", "Save", "button"), "role button \"Save\"", 1)])]);
        var window = new BrowserRecorderWindow(null, "chromium", null, script);
        window.Show();
        var find = window.GetVisualDescendants().OfType<ComboBox>().First(c => (c.Tag as string) == "rec-locator");
        Assert.Equal(2, find.ItemCount);
        Assert.Equal(0, find.SelectedIndex);
        find.SelectedIndex = 1;
        Assert.Contains("GetByRole(AriaRole.Button", BrowserCode.Line(window.Actions[0]));
        Assert.DoesNotContain("#save", BrowserCode.Line(window.Actions[0]));
        Assert.Contains("// tst-choices:", window.Code);   // the list is kept for the next time
        var again = window.GetVisualDescendants().OfType<ComboBox>().First(c => (c.Tag as string) == "rec-locator");
        Assert.Equal(1, again.SelectedIndex);
        window.Close();
    }

    [AvaloniaFact]
    public void An_assert_taken_back_in_the_page_leaves_the_action_list()
    {
        var window = new BrowserRecorderWindow();
        window.Show();
        window.AddAction(new RecordedAction("goto", null, "https://a.test"));
        window.OnRecorded(new RecordedAction("expectvisible", new RecordedLocator("css", "#a"), Uid: 7001));
        window.OnRecorded(new RecordedAction("expectvalue", new RecordedLocator("css", "#b"), "x", Uid: 7002));
        Assert.Equal(3, window.Actions.Count);
        window.OnRecorded(new RecordedAction("remove", Uid: 7001));
        Assert.Equal(["goto", "expectvalue"], window.Actions.Select(a => a.Kind));
        window.OnRecorded(new RecordedAction("remove", Uid: 9999));   // not there any more: nothing happens
        Assert.Equal(2, window.Actions.Count);
        window.Close();
    }

    private static readonly string Saved = "await page.GotoAsync(\"http://x.test\");\nawait page.Locator(\"#a\").ClickAsync();\n\nawait page.Locator(\"#c\").FillAsync(\"Ann\");\nawait Check(\"Check #d has the value 'x'\", async () => await Assertions.Expect(page.Locator(\"#d\")).ToHaveValueAsync(\"x\"), page.Locator(\"#d\"));";
    private static List<T> Tagged<T>(Window window, string tag) where T : Control => window.GetVisualDescendants().OfType<T>().Where(t => (t.Tag as string) == tag).ToList();
    private static void Press(Button b) => b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    [AvaloniaFact]
    public void Edit_recording_shows_the_same_lines_and_choices_as_recording_does()
    {
        var window = new BrowserRecorderWindow(null, "chromium", null, Saved) { Workbook = new RecorderWorkbook { Step = "Web", ResponsePaths = () => [], RequestColumns = () => ["name"], EnsureColumn = (_, _, _) => true, OpenWizard = (_, _) => { } } };
        window.Show();
        Assert.Equal(["Open http://x.test", "Click #a", "Type 'Ann' in #c", "Check #d has the value 'x'"], window.Actions.Select(a => a.Describe()));
        Assert.Empty(Tagged<TextBox>(window, "rec-line"));                 // nothing is shown as code
        Assert.Equal(3, Tagged<TextBox>(window, "rec-column").Count);     // the address, the typed text and the expected value can come from a column
        Assert.Single(Tagged<ComboBox>(window, "rec-judge"));
        Assert.Equal("http://x.test", window.GetVisualDescendants().OfType<TextBox>().First(t => t.Watermark?.StartsWith("https://") == true).Text);
        // the filters know what is an input and what is a check
        var filter = Tagged<ComboBox>(window, "rec-filter-kind")[0];
        filter.SelectedIndex = 2; Assert.Equal([0, 2], window.ShownActions());
        filter.SelectedIndex = 3; Assert.Equal([3], window.ShownActions());
        filter.SelectedIndex = 0;
        // nothing changed: the script goes back exactly as it was, with its empty line
        Press(Tagged<Button>(window, "rec-use")[0]);
        Assert.Equal(Saved, window.Result);
    }

    [AvaloniaFact]
    public void A_line_opens_as_code_and_becomes_readable_again()
    {
        var window = new BrowserRecorderWindow(null, "chromium", null, Saved);
        window.Show();
        void Change(int index, string code)
        {
            window.OpenAsCode(index);
            var box = Tagged<TextBox>(window, "rec-line")[0];
            box.Text = code;
            box.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Input.InputElement.LostFocusEvent));
        }
        Change(1, "await page.Locator(\"#b\").First.ClickAsync();");
        Assert.Equal(("click", 0), (window.Actions[1].Kind, window.Actions[1].Locator!.Index));
        Assert.Empty(Tagged<TextBox>(window, "rec-line"));
        Change(1, "if (true) { await page.Locator(\"#b\").ClickAsync(); }");      // not something the recorder writes: it stays code
        Assert.Equal("code", window.Actions[1].Kind);
        Assert.Single(Tagged<TextBox>(window, "rec-line"));
        Assert.Contains("if (true)", window.Code);
        window.Close();
    }

    [AvaloniaFact]
    public void The_line_keeps_only_the_buttons_that_are_used_and_is_moved_by_dragging()
    {
        var window = new BrowserRecorderWindow(null, "chromium", null, Saved) { Width = 1000, Height = 1200 };
        window.Show(); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        foreach (var gone in new[] { "rec-up", "rec-down", "rec-test", "rec-run", "rec-from-here" }) Assert.Empty(Tagged<Button>(window, gone));
        foreach (var (tag, count) in new[] { ("rec-delete", 4), ("rec-split-here", 3) }) Assert.Equal(count, Tagged<Button>(window, tag).Count);
        Assert.Equal((4, 4, 4), (Tagged<TextBox>(window, "rec-name").Count, Tagged<TextBox>(window, "rec-wait").Count, Tagged<TextBox>(window, "rec-retry").Count));
        // the third line is dragged above the first
        var from = Tagged<TextBlock>(window, "rec-grip")[2]; var row = Tagged<Grid>(window, "rec-row")[0];
        var start = from.TranslatePoint(new Avalonia.Point(4, 8), window)!.Value; var end = row.TranslatePoint(new Avalonia.Point(4, 1), window)!.Value;
        Avalonia.Headless.HeadlessWindowExtensions.MouseDown(window, start, Avalonia.Input.MouseButton.Left);
        Avalonia.Headless.HeadlessWindowExtensions.MouseMove(window, new(start.X, start.Y - 12)); Avalonia.Headless.HeadlessWindowExtensions.MouseMove(window, end);
        Assert.Single(Tagged<Border>(window, "rec-drop"));                 // a line shows where it lands
        Avalonia.Headless.HeadlessWindowExtensions.MouseUp(window, end, Avalonia.Input.MouseButton.Left);
        Assert.Equal(["fill", "goto", "click", "expectvalue"], window.Actions.Select(a => a.Kind));
        Assert.Empty(Tagged<Border>(window, "rec-drop"));
        window.MoveAction(0, 4); Assert.Equal(["goto", "click", "expectvalue", "fill"], window.Actions.Select(a => a.Kind));
        window.Close();
    }

    [AvaloniaFact]
    public void One_ticked_action_is_where_recording_goes_on()
    {
        var window = new BrowserRecorderWindow(null, "chromium", null, Saved);
        window.Show();
        var tick = Tagged<CheckBox>(window, "rec-select")[0];
        tick.IsChecked = true;
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Start recording goes on after action 1 (the ticked one).");
        tick.IsChecked = false;
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("(the ticked one)") == true);
        window.RecordAfter(0);
        window.AddAction(new RecordedAction("pause", null, "300"));
        window.AddAction(new RecordedAction("pause", null, "400"));
        Assert.Equal(["goto", "pause", "pause", "click", "fill", "expectvalue"], window.Actions.Select(a => a.Kind));
        window.Close();
    }

    [AvaloniaFact]
    public void A_check_sent_to_a_column_from_the_page_makes_the_column_and_taking_it_back_removes_it()
    {
        var columns = new List<string> { "Status" }; var made = new List<(string, string, string, bool)>();
        var window = new BrowserRecorderWindow { Workbook = new RecorderWorkbook { Step = "Web", ResponsePaths = () => columns, EnsureColumn = (_, _, _) => throw new InvalidOperationException(), OpenWizard = (_, _) => { },
            EnsureColumnWith = (v, p, e, all) => { made.Add((v, p, e, all)); if (columns.Contains(p)) return false; columns.Add(p); return true; }, RemoveColumn = p => columns.Remove(p), ResponseValue = _ => "SvcAutoReg-T" } };
        window.Show();
        RecordedAction Check(string column, int uid, string verb = "contains") => new("expectvalue", new RecordedLocator("css", "#REGISTRATOR_TXT"), "SvcAutoReg-T", Output: column, Uid: uid, Wish: new ColumnWish(verb, "Svc", true));
        window.OnRecorded(Check("REGISTRATOR_TXT", 1));
        Assert.Equal([("contains", "REGISTRATOR_TXT", "Svc", true)], made);
        Assert.Contains("await Capture(\"REGISTRATOR_TXT\", await page.Locator(\"#REGISTRATOR_TXT\").InputValueAsync()", window.Code);
        window.OnRecorded(Check("REGISTRATOR_TXT", 2));                     // the same column twice: the second one gets its own
        Assert.Equal(["Status", "REGISTRATOR_TXT", "REGISTRATOR_TXT 2"], columns);
        window.OnRecorded(Check("Status", 3));
        foreach (var uid in new[] { 1, 2, 3 }) window.OnRecorded(new RecordedAction("remove", Uid: uid));
        Assert.Equal(["Status"], columns);                                  // it was there before: it stays
        window.Close();

        // without a workbook the check is an ordinary one
        var alone = new BrowserRecorderWindow(); alone.Show();
        alone.OnRecorded(Check("x", 1));
        Assert.Contains("ToHaveValueAsync(\"SvcAutoReg-T\")", alone.Code);
        alone.Close();
    }

    [AvaloniaFact]
    public void Each_action_lists_the_attributes_that_find_its_element_and_choosing_one_changes_the_script()
    {
        var window = new BrowserRecorderWindow();
        window.Show();
        var shared = new RecordedLocator("css", "input[name=\"q\"]", null, null, 1);
        var choices = new List<LocatorChoice>
        {
            new(new RecordedLocator("css", "input[title=\"Second\"]"), "title = Second", 1),
            new(shared, "name = q", 2),
        };
        window.OnRecorded(new RecordedAction("fill", shared, "x", Choices: choices));
        window.OnRecorded(new RecordedAction("click", new RecordedLocator("role", "Go", "button")));   // nothing to choose from: no list
        var lists = window.GetVisualDescendants().OfType<ComboBox>().Where(c => (c.Tag as string) == "rec-locator").ToList();
        Assert.Single(lists);
        Assert.Equal(1, lists[0].SelectedIndex);                       // the one in use
        Assert.Contains("1 match, unique", lists[0].Items.Cast<string>().First());
        Assert.Contains("2 matches, number 2 used", lists[0].Items.Cast<string>().Last());
        Assert.Contains("Locator(\"input[name=\\\"q\\\"]\").Nth(1)", window.Code);
        lists[0].SelectedIndex = 0;
        Assert.Contains("page.Locator(\"input[title=\\\"Second\\\"]\").FillAsync", window.Code);
        Assert.DoesNotContain("Nth(1)", string.Join("\n", window.Code.Split('\n').Where(l => !l.StartsWith("// tst-choices:"))));   // (the saved list of ways still names it)
        window.Close();
    }

    [AvaloniaFact]
    public void An_action_can_be_named_in_the_list_and_the_name_is_saved_in_the_script()
    {
        var window = new BrowserRecorderWindow();
        window.Show();
        window.OnRecorded(new RecordedAction("click", new RecordedLocator("role", "Go", "button"), Name: "Start the order"));
        var box = window.GetVisualDescendants().OfType<TextBox>().Single(t => (t.Tag as string) == "rec-name");
        Assert.Equal("Start the order", box.Text);   // a name that came from the page shows in its box
        Assert.Contains("// tst-name: Start the order", window.Code);
        box.Text = "Begin";
        box.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Input.InputElement.LostFocusEvent));
        Assert.Equal("Begin", window.Actions[0].Name);
        Assert.Contains("// tst-name: Begin", window.Code);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_panel_in_the_browser_can_rename_change_pick_for_and_remove_actions()
    {
        var window = new BrowserRecorderWindow();
        window.Show();
        window.OnRecorded(new RecordedAction("goto", null, "https://example.test/"));
        window.OnRecorded(new RecordedAction("click", new RecordedLocator("css", "#old")));
        window.OnRecorded(new RecordedAction("fill", new RecordedLocator("label", "Name"), "Anna"));
        await window.OnPanelCommandAsync("edit", "{\"i\":2,\"name\":\"Customer\",\"value\":\"Berit\"}");
        Assert.Equal("Customer", window.Actions[2].Name); Assert.Equal("Berit", window.Actions[2].Value);
        await window.OnPanelCommandAsync("pickfor", "{\"i\":1}");
        window.OnRecorded(new RecordedAction("pick", new RecordedLocator("role", "Go", "button")));   // the element the person clicked on the page
        Assert.Equal("role", window.Actions[1].Locator!.Strategy); Assert.Equal("Go", window.Actions[1].Locator!.Value);
        Assert.Equal(3, window.Actions.Count);   // a pick is not a new action
        await window.OnPanelCommandAsync("delete", "{\"i\":0}");
        Assert.Equal(["click", "fill"], window.Actions.Select(a => a.Kind).ToArray());
        var json = System.Text.Json.JsonDocument.Parse(window.PanelJson(force: true)).RootElement;
        Assert.Equal("recording", json.GetProperty("mode").GetString());
        Assert.Equal(2, json.GetProperty("rows").GetArrayLength());
        Assert.Contains("Customer", json.GetProperty("rows")[1].GetProperty("t").GetString());
        window.Close();
    }

    [AvaloniaFact]
    public void An_action_can_get_its_own_wait_and_retry_that_replace_the_steps_and_are_saved_in_the_script()
    {
        var window = new BrowserRecorderWindow { ReplayPauseMs = 3000, RetryActions = 1 };
        window.Show();
        window.OnRecorded(new RecordedAction("click", new RecordedLocator("role", "Go", "button")));
        window.OnRecorded(new RecordedAction("goto", null, "https://example.test/"));
        var waits = window.GetVisualDescendants().OfType<TextBox>().Where(t => (t.Tag as string) == "rec-wait").ToList();
        var retries = window.GetVisualDescendants().OfType<TextBox>().Where(t => (t.Tag as string) == "rec-retry").ToList();
        Assert.Equal(2, waits.Count); Assert.Equal(2, retries.Count);
        Assert.Equal("3000", waits[0].Watermark);   // empty shows the step's value it uses
        Assert.Equal("↻1", retries[0].Watermark);
        Assert.DoesNotContain("tst-action", window.Code);   // nothing of its own unless typed
        waits[0].Text = "200";
        waits[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Input.InputElement.LostFocusEvent));
        retries = window.GetVisualDescendants().OfType<TextBox>().Where(t => (t.Tag as string) == "rec-retry").ToList();
        retries[0].Text = "0";
        retries[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Input.InputElement.LostFocusEvent));
        Assert.Equal(200, window.Actions[0].Wait); Assert.Equal(0, window.Actions[0].Retry);
        Assert.Null(window.Actions[1].Wait);
        Assert.Contains("// tst-action: wait=200 retry=0", window.Code);
        Assert.DoesNotContain("Task.Delay", window.Code);   // the runner does the waiting
        window.Close();
    }

    [AvaloniaFact]
    public void A_toolbar_check_can_take_its_value_from_a_request_column_and_a_pick_is_not_a_step()
    {
        var window = new BrowserRecorderWindow();
        window.Show();
        window.OnRecorded(new RecordedAction("expectvalue", new RecordedLocator("label", "Email"), "a@b.c"));
        window.OnRecorded(new RecordedAction("expectvisible", new RecordedLocator("role", "Go", "button")));
        window.OnRecorded(new RecordedAction("pick", new RecordedLocator("role", "Go", "button")));
        Assert.Equal(2, window.Actions.Count);   // the pick added nothing
        var columns = window.GetVisualDescendants().OfType<TextBox>().Where(t => (t.Tag as string) == "rec-column").ToList();
        Assert.Single(columns);                  // only the value check has a column box
        columns[0].Text = "email";
        columns[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Input.InputElement.LostFocusEvent));
        Assert.Contains("ToHaveValueAsync(Runtime.Text(\"email\"))", window.Code);
        window.Close();
    }

    [AvaloniaFact]
    public void Waits_and_pauses_are_added_by_hand_with_sensible_defaults()
    {
        var window = new BrowserRecorderWindow();
        window.Show();
        var kind = window.GetVisualDescendants().OfType<ComboBox>().First(c => (c.Tag as string) == "rec-check-kind");
        var value = window.GetVisualDescendants().OfType<TextBox>().First(t => (t.Tag as string) == "rec-check-value");
        var add = window.GetVisualDescendants().OfType<Button>().First(b => (b.Tag as string) == "rec-add-check");
        kind.SelectedIndex = 5; add.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));      // pause, nothing typed: 1000 ms
        kind.SelectedIndex = 4; add.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));      // network quiet: 5 s
        kind.SelectedIndex = 3; add.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));      // an address is required: nothing added
        value.Text = "/account"; add.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(["pause", "waitidle", "waiturl"], window.Actions.Select(a => a.Kind));
        Assert.Equal(["1000", "5", "/account"], window.Actions.Select(a => a.Value));
        Assert.Contains("Task.Delay(1000)", window.Code);
        window.Close();
    }
}

public class AssertColumnTests
{
    [AvaloniaFact]
    public void A_value_assert_can_be_judged_by_a_response_column_that_is_created_with_the_recorded_value()
    {
        var made = new List<(string Verb, string Path, string Expected)>();
        var window = new BrowserRecorderWindow { Workbook = new RecorderWorkbook { Step = "Web", ResponsePaths = () => made.Select(m => m.Path).ToList(), EnsureColumn = (v, p, e) => { made.Add((v, p, e)); return true; }, OpenWizard = (_, _) => { } } };
        window.Show();
        window.AddAction(new RecordedAction("expecttext", new RecordedLocator("css", "#t"), "120", Label: "Total"));
        var judge = window.GetVisualDescendants().OfType<ComboBox>().First(c => (c.Tag as string) == "rec-judge");
        Assert.Equal(0, judge.SelectedIndex);
        judge.SelectedIndex = 1;
        Assert.Equal([("eq", "Total", "120")], made);
        Assert.Contains("Capture(\"Total\"", window.Code);
        Assert.DoesNotContain("Assertions", window.Code);
        Assert.NotNull(window.GetVisualDescendants().OfType<AutoCompleteBox>().FirstOrDefault(b => (b.Tag as string) == "rec-output"));
        Assert.NotNull(window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => (b.Tag as string) == "rec-wizard"));
        // and back to the script
        window.GetVisualDescendants().OfType<ComboBox>().First(c => (c.Tag as string) == "rec-judge").SelectedIndex = 0;
        Assert.Contains("Assertions.Expect", window.Code);
        window.Close();
    }

    [AvaloniaFact]
    public void Page_checks_get_a_response_column_each_and_the_setting_keeps_them_in_the_script()
    {
        var made = new List<(string Verb, string Path, string Expected)>();
        var window = new BrowserRecorderWindow { Workbook = new RecorderWorkbook { Step = "Web", ResponsePaths = () => made.Select(m => m.Path).ToList(), EnsureColumn = (v, p, e) => { made.Add((v, p, e)); return true; }, OpenWizard = (_, _) => { } } };
        window.Show();
        window.OnRecorded(new RecordedAction("seetext", null, "Welcome back"));
        window.OnRecorded(new RecordedAction("seeurl", null, "/home"));
        window.OnRecorded(new RecordedAction("seetitle", null, "Shop"));
        window.OnRecorded(new RecordedAction("seetext", null, "Another text"));
        Assert.Equal([("contains", "page text", "Welcome back"), ("contains", "address", "/home"), ("contains", "title", "Shop"), ("contains", "page text 2", "Another text")], made);
        Assert.Contains("Capture(\"address\", Page.Url", window.Code.Replace("page.Url", "Page.Url"));
        Assert.DoesNotContain("Assertions", window.Code);
        // an element check keeps the script unless the person chooses a column
        window.OnRecorded(new RecordedAction("expectvisible", new RecordedLocator("css", "#a")));
        Assert.Equal(4, made.Count);
        // switched off: they stay in the script
        window.GetVisualDescendants().OfType<CheckBox>().First(c => (c.Tag as string) == "rec-page-columns").IsChecked = false;
        window.OnRecorded(new RecordedAction("seetitle", null, "Other title"));
        Assert.Equal(4, made.Count);
        Assert.Contains("Assertions.Expect", window.Code);
        window.Close();
    }

    [AvaloniaFact]
    public void The_wizard_button_of_a_value_that_the_script_judges_moves_it_to_a_column_and_opens_the_cell_wizard()
    {
        var made = new List<(string Verb, string Path, string Expected)>();
        var opened = new List<string>();
        var window = new BrowserRecorderWindow { Workbook = new RecorderWorkbook { Step = "Web", ResponsePaths = () => made.Select(m => m.Path).ToList(), EnsureColumn = (v, p, e) => { made.Add((v, p, e)); return true; }, OpenWizard = (_, p) => opened.Add(p) } };
        window.Show();
        window.AddAction(new RecordedAction("expecttext", new RecordedLocator("css", "#t"), "120", Label: "Total"));
        var wizard = window.GetVisualDescendants().OfType<Button>().First(b => (b.Tag as string) == "rec-wizard");
        wizard.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal([("eq", "Total", "120")], made);
        Assert.Equal(["Total"], opened);
        Assert.Contains("Capture(\"Total\"", window.Code);
        window.Close();
    }

    [AvaloniaFact]
    public void Form_fields_get_a_column_each_up_to_the_limit_and_stay_in_the_script_above_it()
    {
        var made = new List<string>();
        var window = new BrowserRecorderWindow { Workbook = new RecorderWorkbook { Step = "Web", ResponsePaths = () => made, EnsureColumn = (v, p, e) => { made.Add(p); return true; }, OpenWizard = (_, _) => { } } };
        window.Show();
        foreach (var label in new[] { "Email", "Email", "Name" })
            window.OnRecorded(new RecordedAction("expectvalue", new RecordedLocator("css", "#" + label), "v", Label: label, Batch: 3));
        Assert.Equal(["Email", "Email 2", "Name"], made);                          // each field has a column of its own
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(window.Code, "Capture\\(").Count);
        // a form bigger than the limit keeps its values in the script
        window.GetVisualDescendants().OfType<TextBox>().First(t => (t.Tag as string) == "rec-columns-limit").Text = "2";
        window.OnRecorded(new RecordedAction("expectvalue", new RecordedLocator("css", "#x"), "v", Label: "Other", Batch: 3));
        Assert.DoesNotContain("Other", made);
        Assert.Contains("ToHaveValueAsync(\"v\")", window.Code);
        window.Close();
    }
}

public class BooleanAssertColumnTests
{
    [AvaloniaFact]
    public void A_yes_no_assert_can_be_judged_by_a_response_column_that_expects_true()
    {
        var made = new List<(string Verb, string Path, string Expected)>();
        var window = new BrowserRecorderWindow { Workbook = new RecorderWorkbook { Step = "Web", ResponsePaths = () => made.Select(m => m.Path).ToList(), EnsureColumn = (v, p, e) => { made.Add((v, p, e)); return true; }, OpenWizard = (_, _) => { } } };
        window.Show();
        window.AddAction(new RecordedAction("expectchecked", new RecordedLocator("css", "#agree"), "", Label: "Agree"));
        window.GetVisualDescendants().OfType<ComboBox>().First(c => (c.Tag as string) == "rec-judge").SelectedIndex = 1;
        Assert.Equal([("eq", "Agree", "true")], made);
        Assert.Contains("Capture(\"Agree\", await page.Locator(\"#agree\").IsCheckedAsync()", window.Code);
        window.Close();
    }

    [AvaloniaFact]
    public void The_expected_value_goes_into_every_data_row_when_that_is_ticked()
    {
        var plain = new List<string>(); var every = new List<string>();
        var window = new BrowserRecorderWindow { Workbook = new RecorderWorkbook { Step = "Web", ResponsePaths = () => [], EnsureColumn = (v, p, e) => { plain.Add(p); return true; }, EnsureColumnEveryRow = (v, p, e) => { every.Add(p); return true; }, OpenWizard = (_, _) => { } } };
        window.Show();
        window.AddAction(new RecordedAction("expecttext", new RecordedLocator("css", "#a"), "1", Label: "A"));
        window.GetVisualDescendants().OfType<ComboBox>().First(c => (c.Tag as string) == "rec-judge").SelectedIndex = 1;
        window.GetVisualDescendants().OfType<CheckBox>().First(c => (c.Tag as string) == "rec-fill-all").IsChecked = true;
        window.AddAction(new RecordedAction("expecttext", new RecordedLocator("css", "#b"), "2", Label: "B"));
        window.GetVisualDescendants().OfType<ComboBox>().Last(c => (c.Tag as string) == "rec-judge").SelectedIndex = 1;
        Assert.Equal(["A"], plain);
        Assert.Equal(["B"], every);
        window.Close();
    }
}

public class AssertColumnWorkbookTests
{
    [Fact]
    public void Every_data_row_of_the_testcase_can_get_the_expected_value()
    {
        using var dir = new TempDir();
        var vm = new DataEditorViewModel(Samples.Copy(dir, "DataEngine-all-parameters.xlsx"));
        vm.SelectedTestcase = vm.Testcases[0];
        var step = vm.StepRows[0].CurrentName;
        vm.EnsureAssertColumn(step, "eq", "Ready", "true", everyRow: true);
        var column = vm.ResponseColumnOf(step, "Ready")!;
        var rows = vm.VisibleRows.Where(r => r.TestcaseIndex == vm.SelectedTestcase!.Index).ToList();
        Assert.True(rows.Count > 0);
        Assert.All(rows, r => Assert.Equal("true", r.Cells[column.CellIndex]));
    }

    [Fact]
    public void A_request_column_is_added_to_the_step_with_the_recorded_value_in_the_first_row_and_an_existing_one_is_only_listed()
    {
        using var dir = new TempDir();
        var vm = new DataEditorViewModel(Samples.Copy(dir, "DataEngine-all-parameters.xlsx"));
        vm.SelectedTestcase = vm.Testcases[0];
        var step = vm.StepRows[0].CurrentName;
        Assert.DoesNotContain("recorded_user", vm.RequestColumnsOf(step));
        Assert.True(vm.EnsureRequestColumn(step, "recorded_user", "anna"));
        Assert.Contains("recorded_user", vm.RequestColumnsOf(step));
        var column = vm.Columns.First(c => c.Group == ColumnGroup.Request && c.Title.EndsWith("recorded_user"));
        Assert.Equal("anna", vm.FirstDataRow()!.Cells[column.CellIndex]);
        Assert.False(vm.EnsureRequestColumn(step, "recorded_user", "other"));
        Assert.Equal("anna", vm.FirstDataRow()!.Cells[column.CellIndex]);   // what was there stays
    }

    [Fact]
    public void A_column_is_added_with_the_expected_value_in_the_first_row_and_an_existing_cell_is_kept()
    {
        using var dir = new TempDir();
        var vm = new DataEditorViewModel(Samples.Copy(dir, "DataEngine-all-parameters.xlsx"));
        vm.SelectedTestcase = vm.Testcases[0];
        var step = vm.StepRows[0].CurrentName;
        Assert.False(vm.ResponseColumnExists(step, "Total"));
        Assert.True(vm.EnsureAssertColumn(step, "eq", "Total", "120"));
        Assert.True(vm.ResponseColumnExists(step, "Total"));
        Assert.Contains("Total", vm.ResponsePathsOf(step));
        var column = vm.ResponseColumnOf(step, "Total")!;
        Assert.Equal("120", vm.FirstDataRow()!.Cells[column.CellIndex]);
        // asking again changes nothing, and a cell that has a value keeps it
        Assert.False(vm.EnsureAssertColumn(step, "eq", "Total", "999"));
        Assert.Equal("120", vm.FirstDataRow()!.Cells[column.CellIndex]);
    }

    [AvaloniaFact]
    public void A_check_can_be_judged_by_a_response_column_the_sheet_already_has()
    {
        var made = new List<(string Verb, string Path, string Expected)>();
        var window = new BrowserRecorderWindow { Workbook = new RecorderWorkbook { Step = "Web", ResponsePaths = () => ["Status", "Title"], EnsureColumn = (v, p, e) => { made.Add((v, p, e)); return true; }, OpenWizard = (_, _) => { } } };
        window.Show();
        window.AddAction(new RecordedAction("expecttext", new RecordedLocator("css", "#a"), "1", Label: "A"));
        window.GetVisualDescendants().OfType<ComboBox>().First(c => (c.Tag as string) == "rec-judge").SelectedIndex = 2;
        Assert.Empty(made);   // nothing is added until a column is chosen
        var box = window.GetVisualDescendants().OfType<AutoCompleteBox>().First(c => (c.Tag as string) == "rec-output");
        box.Text = "Title";
        box.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Input.InputElement.LostFocusEvent));
        Assert.Equal([("eq", "Title", "1")], made);
        Assert.Contains("Capture(\"Title\"", window.Code);
        window.Close();
    }

    [AvaloniaFact]
    public void A_popup_comes_before_the_click_that_opened_it_and_can_be_answered_Cancel()
    {
        var window = new BrowserRecorderWindow();
        window.Show();
        window.AddAction(new RecordedAction("click", new RecordedLocator("css", "#b")));
        window.OnRecorded(new RecordedAction("dialog", null, "Sure?", Extra: "accept", Label: "confirm"));
        Assert.Contains("AnswerDialog(true);", window.Code);
        Assert.True(window.Code.IndexOf("AnswerDialog", StringComparison.Ordinal) < window.Code.IndexOf("ClickAsync", StringComparison.Ordinal));
        window.GetVisualDescendants().OfType<ComboBox>().First(c => (c.Tag as string) == "rec-dialog").SelectedIndex = 1;
        Assert.Contains("AnswerDialog(false);", window.Code);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_window_has_a_step_by_step_box_and_a_snapshot_button_and_Next_comes_from_the_panel()
    {
        var window = new BrowserRecorderWindow();
        window.Show();
        Assert.NotNull(window.GetVisualDescendants().OfType<CheckBox>().FirstOrDefault(c => (c.Tag as string) == "rec-stepbystep"));
        var snap = window.GetVisualDescendants().OfType<Button>().First(c => (c.Tag as string) == "rec-snapshot");
        Assert.NotNull(snap);
        await window.TakeSnapshotAsync();   // no browser yet: it says so
        Assert.Contains("Start recording first", window.GetVisualDescendants().OfType<TextBlock>().First(t => (t.Tag as string) == "rec-status").Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_browser_panel_marks_checks_and_actions_and_can_choose_the_judging_column()
    {
        var made = new List<(string Verb, string Path, string Expected)>();
        var window = new BrowserRecorderWindow { Workbook = new RecorderWorkbook { Step = "Web", ResponsePaths = () => ["Status", "Title"], EnsureColumn = (v, p, e) => { made.Add((v, p, e)); return true; }, OpenWizard = (_, _) => { } } };
        window.Show();
        window.AddAction(new RecordedAction("click", new RecordedLocator("css", "#b")));
        window.AddAction(new RecordedAction("expecttext", new RecordedLocator("css", "#a"), "1", Label: "A"));
        var json = System.Text.Json.JsonDocument.Parse(window.PanelJson(true)).RootElement;
        var rows = json.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal("action", rows[0].GetProperty("k").GetString());
        Assert.Equal("check", rows[1].GetProperty("k").GetString());
        Assert.False(rows[0].GetProperty("colable").GetBoolean());
        Assert.True(rows[1].GetProperty("colable").GetBoolean());
        Assert.Equal(["Status", "Title"], json.GetProperty("cols").EnumerateArray().Select(c => c.GetString()).ToList());
        // the panel's Save with "an existing response column"
        await window.OnPanelCommandAsync("edit", "{\"i\":1,\"name\":\"\",\"value\":\"1\",\"judge\":\"existing\",\"col\":\"Title\"}");
        Assert.Equal([("eq", "Title", "1")], made);
        rows = System.Text.Json.JsonDocument.Parse(window.PanelJson(true)).RootElement.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal("Title", rows[1].GetProperty("col").GetString());
        // and back to the script, then to a new column
        await window.OnPanelCommandAsync("edit", "{\"i\":1,\"name\":\"\",\"value\":\"1\",\"judge\":\"script\",\"col\":\"\"}");
        Assert.Equal(string.Empty, System.Text.Json.JsonDocument.Parse(window.PanelJson(true)).RootElement.GetProperty("rows")[1].GetProperty("col").GetString());
        await window.OnPanelCommandAsync("edit", "{\"i\":1,\"name\":\"\",\"value\":\"1\",\"judge\":\"new\",\"col\":\"\"}");
        Assert.Equal(2, made.Count);
        window.Close();
    }

    private static (BrowserRecorderWindow Window, List<string> Columns, List<(string Name, string Value)> Added) WithColumns(params string[] existing)
    {
        var columns = existing.ToList(); var added = new List<(string, string)>();
        var window = new BrowserRecorderWindow
        {
            Workbook = new RecorderWorkbook
            {
                Step = "Login",
                ResponsePaths = () => [],
                EnsureColumn = (_, _, _) => false,
                OpenWizard = (_, _) => { },
                RequestColumns = () => columns,
                EnsureRequestColumn = (name, value) => { added.Add((name, value)); if (columns.Contains(name, StringComparer.OrdinalIgnoreCase)) return false; columns.Add(name); return true; },
            }
        };
        window.Show();
        return (window, columns, added);
    }

    [AvaloniaFact]
    public void A_field_can_be_bound_to_a_new_request_column_with_a_default_name_or_to_an_existing_one()
    {
        var (window, columns, added) = WithColumns("customer");
        window.OnRecorded(new RecordedAction("fill", new RecordedLocator("label", "User name"), "anna"));
        window.OnRecorded(new RecordedAction("expectvalue", new RecordedLocator("label", "Email"), "a@b.c"));
        Assert.Equal("User name", window.BindToNewRequestColumn(0));                  // the name comes from the field, the recorded value goes into the row
        Assert.Equal("User name", window.Actions[0].Column);
        Assert.Contains(("User name", "anna"), added);
        Assert.Contains("User name", columns);
        Assert.Contains("Runtime.Text(\"User name\")", window.Code);
        // an assert is bound the same way, and a name typed in the box that does not exist yet is created
        var boxes = window.GetVisualDescendants().OfType<TextBox>().Where(t => (t.Tag as string) == "rec-column").ToList();
        boxes[1].Text = "mail";
        boxes[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Input.InputElement.LostFocusEvent));
        Assert.Equal("mail", window.Actions[1].Column);
        Assert.Contains("mail", columns);
        Assert.Contains(("mail", "a@b.c"), added);
        // rebinding to an existing column adds nothing
        var before = columns.Count;
        boxes = window.GetVisualDescendants().OfType<TextBox>().Where(t => (t.Tag as string) == "rec-column").ToList();
        boxes[0].Text = "customer";
        boxes[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Input.InputElement.LostFocusEvent));
        Assert.Equal("customer", window.Actions[0].Column);
        Assert.Equal(before, columns.Count);
        // and the default name is never one that is taken
        window.OnRecorded(new RecordedAction("fill", new RecordedLocator("label", "User name"), "bo"));
        Assert.Equal("User name 2", window.BindToNewRequestColumn(2));
        window.Close();
    }

    [AvaloniaFact]
    public void The_filters_show_actions_with_values_and_a_text_filter_takes_terms_joined_by_and()
    {
        var window = new BrowserRecorderWindow();
        window.Show();
        window.OnRecorded(new RecordedAction("goto", null, "https://a.test"));
        window.OnRecorded(new RecordedAction("fill", new RecordedLocator("label", "User name"), "anna"));
        window.OnRecorded(new RecordedAction("click", new RecordedLocator("role", "Login", "button")));
        window.OnRecorded(new RecordedAction("expecttext", new RecordedLocator("css", "#welcome"), "Welcome anna"));
        var kind = window.GetVisualDescendants().OfType<ComboBox>().First(c => (c.Tag as string) == "rec-filter-kind");
        var text = window.GetVisualDescendants().OfType<TextBox>().First(t => (t.Tag as string) == "rec-filter");
        Assert.Equal([0, 1, 2, 3], window.ShownActions());
        kind.SelectedIndex = 2;   // inputs only
        Assert.Equal([0, 1], window.ShownActions());
        kind.SelectedIndex = 3;   // asserts only
        Assert.Equal([3], window.ShownActions());
        kind.SelectedIndex = 1;   // with a value
        Assert.Equal([0, 1, 3], window.ShownActions());
        kind.SelectedIndex = 0;
        text.Text = "anna";
        Assert.Equal([1, 3], window.ShownActions());
        text.Text = "ANNA & welcome";
        Assert.Equal([3], window.ShownActions());
        text.Text = "anna & nothing";
        Assert.Empty(window.ShownActions());
        window.Close();
    }

    [AvaloniaFact]
    public void Several_actions_can_be_selected_and_deleted_together_also_what_a_filter_shows()
    {
        var window = new BrowserRecorderWindow();
        window.Show();
        for (var i = 0; i < 4; i++) window.OnRecorded(new RecordedAction("fill", new RecordedLocator("label", "Field " + i), "v" + i));
        window.OnRecorded(new RecordedAction("click", new RecordedLocator("role", "Go", "button")));
        var ticks = window.GetVisualDescendants().OfType<CheckBox>().Where(c => (c.Tag as string) == "rec-select").ToList();
        ticks[0].IsChecked = true; ticks[2].IsChecked = true;
        Assert.Equal([0, 2], window.SelectedActions);
        var delete = window.GetVisualDescendants().OfType<Button>().First(b => (b.Tag as string) == "rec-delete-selected");
        Assert.True(delete.IsEnabled);
        delete.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(3, window.Actions.Count);
        Assert.DoesNotContain(window.Actions, a => a.Locator?.Value is "Field 0" or "Field 2");
        Assert.Empty(window.SelectedActions);
        // filter, select everything shown, delete
        window.GetVisualDescendants().OfType<TextBox>().First(t => (t.Tag as string) == "rec-filter").Text = "field";
        window.SelectShown();
        Assert.Equal(2, window.SelectedActions.Count);
        Assert.Equal(2, window.DeleteSelected());
        Assert.Single(window.Actions);
        Assert.Equal("click", window.Actions[0].Kind);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_browser_panel_can_delete_the_actions_after_the_point_recording_goes_on_from()
    {
        var window = new BrowserRecorderWindow();
        window.Show();
        foreach (var n in new[] { "A", "B", "C", "D" }) window.OnRecorded(new RecordedAction("click", new RecordedLocator("role", n, "button")));
        await window.OnPanelCommandAsync("deleterest", "");            // not recording from an action: nothing happens
        Assert.Equal(4, window.Actions.Count);
        window.RecordAfter(1);                                         // go on after B
        await window.OnPanelCommandAsync("deleterest", "");
        Assert.Equal(["A", "B"], window.Actions.Select(a => a.Locator!.Value));
        window.OnRecorded(new RecordedAction("click", new RecordedLocator("role", "E", "button")));   // new actions land after the cut
        Assert.Equal(["A", "B", "E"], window.Actions.Select(a => a.Locator!.Value));
        window.Close();
    }
}
