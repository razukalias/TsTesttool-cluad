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
        var user = section.GetVisualDescendants().OfType<TextBox>().First(t => t.Watermark is { } w && w.StartsWith("Optional. Adds a WS-Security UsernameToken."));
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
}
