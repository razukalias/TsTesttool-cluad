using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

/// <summary>A saved recording is read back as the actions it was recorded as, and never rewritten by being opened.</summary>
public class BrowserScriptReaderTests
{
    private static readonly string[] Frames = [":is(iframe,frame)[name=\"FORM_FRAME\"]"];
    private static readonly string[] Plain = ["goto", "click", "fill", "upload", "check", "uncheck", "select", "press", "dialog", "drag", "note", "manual", "seetext", "seeurl", "seetitle", "popup"];
    public static IEnumerable<object[]> Kinds => Plain.Concat(RecordedAction.ExpectKinds).Concat(RecordedAction.WaitKinds).Distinct().Where(k => k != "popup").Select(k => new object[] { k });

    private static RecordedAction Sample(string kind, int tab, string column)
    {
        var page = kind is "goto" or "seetext" or "seeurl" or "seetitle" or "expecturlis" or "expecttitleis" or "waiturl" or "waitidle" or "withinidle" or "pause" or "dialog" or "expectarea";
        var value = kind switch { "expectcount" => "3", "waitidle" => "8", "pause" => "700", "withinvisible" or "withingone" or "withinidle" => "2500", "drag" => "0.5,0.5,0.25,0.5", "press" => "Enter", "expectmatch" => @"^\d{4}\\x$", "expecthidden" => "", _ => "Å \"x\" \\ 1" };
        var extra = kind switch { "expectattr" => "href", "expectcolour" => "background-color", "expectcount" => "li", "expectitems" or "expectvalues" or "expectselected" => "option", "dialog" => "dismiss", "expectarea" or "expectimage" => "1,2,30,40", _ => "" };
        var takes = RecordedAction.TakesValue(kind) && kind is not ("expectarea" or "expectimage") || kind is "press" or "expectcount" or "drag" || RecordedAction.WaitKinds.Contains(kind) && kind is not ("waitvisible" or "waithidden") || kind is "expectarea" or "expectimage";
        var action = new RecordedAction(kind, page ? null : new RecordedLocator("role", "Byt vy", "link", Frames, 1, tab), takes ? value : "", Extra: extra, Tab: kind is "pause" or "dialog" ? 0 : tab, To: kind == "drag" ? new RecordedLocator("css", "#to", Tab: tab) : null);
        return column.Length > 0 && RecordedAction.TakesValue(kind) && kind is not ("expectarea" or "expectimage") ? action with { Column = column, Value = "" } : action;
    }

    [Theory, MemberData(nameof(Kinds))]
    public void Every_line_the_recorder_writes_comes_back_as_the_same_action(string kind)
    {
        foreach (var tab in new[] { 0, 2 })
            foreach (var column in new[] { "", "case number" })
                foreach (var checks in new[] { false, true })
                {
                    var action = Sample(kind, tab, column);
                    var script = BrowserCode.Generate([action], checks);
                    var back = Assert.Single(BrowserCode.ParseScript(script));
                    var expected = kind == "dialog" ? action with { Value = "" } : action;
                    Assert.Equal((expected.Kind, expected.Value, expected.Column, expected.Extra, expected.Tab), (back.Kind, back.Value, back.Column, back.Extra, back.Tab));
                    Assert.Equal(action.Locator?.Code, back.Locator?.Code);
                    Assert.Equal(action.To?.Code, back.To?.Code);
                    Assert.Equal(kind == "dialog" ? expected.Describe() : action.Describe(), back.Describe());
                    Assert.Equal(script, BrowserCode.Generate([back], checks));
                    Assert.Equal(script, BrowserCode.Generate([back], !checks));   // how the line was written stays, whatever the setting is now
                }
    }

    [Fact]
    public void A_check_that_a_response_column_judges_comes_back_with_its_column()
    {
        foreach (var kind in RecordedAction.ExpectKinds.Append("seeurl").Append("seetitle").Append("seetext").Where(k => BrowserCode.ColumnVerb(k) is not null))
        {
            var script = BrowserCode.Generate([Sample(kind, 1, "") with { Output = "REGISTRATOR_TXT" }], true);
            var back = Assert.Single(BrowserCode.ParseScript(script));
            Assert.NotEqual("code", back.Kind);
            Assert.Equal("REGISTRATOR_TXT", back.Output);
            Assert.NotNull(BrowserCode.ColumnVerb(back.Kind));
            Assert.Equal(script, BrowserCode.Generate([back], true));
        }
    }

    /// <summary>The script on the person's own screen: a tab that opens, frames, checks.</summary>
    private const string Own = """
        await page.GotoAsync("https://site.test/Asp/NotLoggedInForm.asp");
        // tst-choices: [{"c":"page.Locator(\"#SUBMIT\")","l":"id = SUBMIT","n":1},{"c":"page.GetByRole(AriaRole.Button, new() { Name = \"Logga in\", Exact = true })","l":"role button named \"Logga in\"","n":1}]
        var page2 = await page.RunAndWaitForPopupAsync(async () => { await page.Locator("#SUBMIT").ClickAsync(); });
        await page2.FrameLocator(":is(iframe,frame)[name=\"FORM_FRAME\"]").GetByRole(AriaRole.Link, new() { Name = "Körkort", Exact = true }).ClickAsync();
        // tst-name: The case
        // tst-action: wait=500 retry=2
        await page2.GotoAsync("https://site.test/ASP/StandardMandatoryCaseForm.asp?DIARYREF=2&CASEREF=218625&CACHED=1");
        await Check("Check #REGISTRATOR_TXT is disabled", async () => await Assertions.Expect(page2.FrameLocator(":is(iframe,frame)[name=\"FORM_FRAME\"]").Locator("#REGISTRATOR_TXT")).ToBeDisabledAsync(), page2.FrameLocator(":is(iframe,frame)[name=\"FORM_FRAME\"]").Locator("#REGISTRATOR_TXT"));
        """;

    [Fact]
    public void A_recording_with_a_new_tab_frames_and_checks_reads_as_it_was_recorded()
    {
        var script = Own.ReplaceLineEndings();
        var back = BrowserCode.ParseScript(script);
        Assert.Equal(["goto", "click", "popup", "click", "goto", "expectdisabled"], back.Select(a => a.Kind));
        Assert.Equal(["Click #SUBMIT", "Click link 'Körkort'"], back.Where(a => a.Kind == "click").Select(a => a.Describe()));
        Assert.Equal((1, "The case", 500, 2), (back[4].Tab, back[4].Name, back[4].Wait, back[4].Retry));
        Assert.True(back[1].Choices![0].Same(back[1].Locator));
        Assert.Equal(script, BrowserCode.Generate(back, true));

        // one change rewrites that line only
        back[4] = back[4] with { Value = "", Column = "address" };
        var changed = BrowserCode.Generate(back, true);
        Assert.Contains("await page2.GotoAsync(Runtime.Text(\"address\"));", changed);
        Assert.Equal(1, script.Split('\n').Zip(changed.Split('\n')).Count(p => p.First != p.Second));
        back[1] = back[1].WithChoice(back[1].Choices![1]);
        Assert.Contains("RunAndWaitForPopupAsync(async () => { await page.GetByRole(AriaRole.Button, new() { Name = \"Logga in\", Exact = true }).ClickAsync(); });", BrowserCode.Generate(back, true));
    }

    [Theory]
    [InlineData("await page.Locator(\"#a\").ClickAsync(new() { Timeout = 300 });")]
    [InlineData("if (Runtime.Text(\"a\") == \"1\") { await page.Locator(\"#a\").ClickAsync(); }")]
    [InlineData("var n = await page.Locator(\"li\").CountAsync();")]
    [InlineData("await Check(\"Two things\", async () => { await page.Locator(\"#a\").ClickAsync(); });")]
    [InlineData("await Check(\"A\", async () => await Assertions.Expect(page.Locator(\"#a\")).ToBeVisibleAsync(), page.Locator(\"#other\"));")]
    [InlineData("var page2 = Tab(1);")]
    [InlineData("int Twice(int n) => n * 2;")]
    [InlineData("this is not code")]
    public void A_line_written_by_hand_stays_code(string line)
    {
        var back = BrowserCode.ParseScript(line);
        Assert.All(back, a => Assert.Equal("code", a.Kind));
        Assert.Equal(string.Join("", line.Where(c => !char.IsWhiteSpace(c))), string.Join("", BrowserCode.Generate(back).Where(c => !char.IsWhiteSpace(c))));
    }

    [Fact]
    public void An_element_found_in_a_way_of_ones_own_is_still_a_readable_action_and_comments_stay()
    {
        var script = "// the first row only\nawait page.Locator(\"tr\").Filter(new() { HasText = \"A\" }).First.ClickAsync();\nawait page.Locator( \"#b\" ).FillAsync(\"x\"); // why\n// the end".ReplaceLineEndings();
        var back = BrowserCode.ParseScript(script);
        Assert.Equal(["click", "fill", "code"], back.Select(a => a.Kind));
        Assert.Equal(script, BrowserCode.Generate(back));
        back[0] = back[0] with { Locator = new RecordedLocator("css", "#row") };
        Assert.StartsWith("// the first row only", BrowserCode.Generate(back));
        Assert.Contains("await page.Locator(\"#row\").ClickAsync();", BrowserCode.Generate(back));
    }
}
