using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

/// <summary>Checks on lists and containers: item names, values and the selected one of a drop-down, list, radio group and table column.</summary>
public class ListAssertTests
{
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    private const string Page = """
        <select id='s'><option value='a'>Apple</option><option value='b' selected>Banana</option><option value='c'>Cherry</option></select>
        <ul id='u'><li>One</li><li>Two</li><li>Three</li></ul>
        <div id='g'><label><input type='radio' name='r' value='x'> Small</label><label><input type='radio' name='r' value='y' checked> Large</label></div>
        <div id='lb' role='listbox'><div role='option' aria-selected='false'>Red</div><div role='option' aria-selected='true'>Green</div></div>
        <table id='t'><thead><tr><th>Name</th><th>Qty</th></tr></thead><tbody><tr><td>Pen</td><td>3</td></tr><tr><td>Ink</td><td>7</td></tr></tbody></table>
        """;

    private static RecordedAction Act(string kind, string css, string value, string sel = "", string column = "", string output = "")
        => new(kind, new RecordedLocator("css", css), value, Column: column, Extra: sel, Output: output);

    private static async Task<StepResult> RunAsync(IEnumerable<RecordedAction> actions, bool checks = false)
    {
        var script = "await page.SetContentAsync(" + BrowserCode.Literal(Page) + ");\n" + string.Join("\n", actions.Select(a => BrowserCode.Line(a, checks)));
        return await new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "Lists", StepType = StepType.Browser, StepConfig = "{\"Channel\":\"chrome\"}" },
            Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), TemplateText = script, CancellationToken = CancellationToken.None
        });
    }

    [Fact]
    public async Task Names_values_and_the_selected_item_of_every_kind_of_list_pass()
    {
        if (!HasChrome) return;
        var result = await RunAsync([
            Act("expectitems", "#s", "Apple|Banana|Cherry", "option"),
            Act("expectvalues", "#s", "a|b|c", "option"),
            Act("expectselected", "#s", "Banana", "option"),
            Act("expectitems", "#u", "One|Two|Three", ":scope > li"),
            Act("expectitems", "#g", "Small|Large", "input[type=radio]"),
            Act("expectvalues", "#g", "x|y", "input[type=radio]"),
            Act("expectselected", "#g", "Large", "input[type=radio]"),
            Act("expectitems", "#lb", "Red|Green", "[role=option]"),
            Act("expectselected", "#lb", "Green", "[role=option]"),
            Act("expectitems", "#t", "Name|Qty", "thead th, thead td"),
            Act("expectitems", "#t", "Pen|Ink", "tbody tr > :nth-child(1)"),
            Act("expectitems", "#t", "3 | 7", "tbody tr > :nth-child(2)"),   // spaces around the bars do not matter
        ]);
        Assert.True(result.Succeeded, result.ErrorMessage);
    }

    [Fact]
    public async Task A_list_that_differs_fails_and_tells_what_was_expected_and_found()
    {
        if (!HasChrome) return;
        var result = await RunAsync([Act("expectitems", "#u", "One|Two|Four", ":scope > li")]);
        Assert.False(result.Succeeded);
        Assert.Contains("One|Two|Four", result.ErrorMessage);
        Assert.Contains("One|Two|Three", result.ErrorMessage);
    }

    [Fact]
    public async Task With_checks_a_wrong_list_is_a_fail_row_and_a_response_column_gets_the_value_it_judges()
    {
        if (!HasChrome) return;
        var rows = await RunAsync([Act("expectselected", "#s", "Cherry", "option")], checks: true);
        Assert.True(rows.Checks.Any(c => !c.Passed), "a fail row");
        var column = await RunAsync([Act("expectitems", "#u", "One|Two|Three", ":scope > li", output: "list")]);
        Assert.True(column.Succeeded, column.ErrorMessage);
        Assert.Equal("One|Two|Three", column.Outputs["list"]);
        Assert.Equal("eq", BrowserCode.ColumnVerb("expectitems"));
    }

    [Fact]
    public void The_action_list_describes_a_list_check()
    {
        Assert.Contains("names", Act("expectitems", "#u", "One|Two", ":scope > li").Describe());
        Assert.Contains("selected", Act("expectselected", "#s", "Banana", "option").Describe());
    }

    [Fact]
    public void A_pause_on_an_action_becomes_a_delay_line_right_after_it_and_shows_in_the_list()
    {
        var click = new RecordedAction("click", new RecordedLocator("css", "#go"), PauseMs: 750);
        var script = BrowserCode.GenerateMapped([click, new RecordedAction("click", new RecordedLocator("css", "#next"))]);
        Assert.Equal(3, script.Count);
        Assert.Contains("ClickAsync", script[0].Code);
        Assert.Equal("await Task.Delay(750);", script[1].Code);
        Assert.Equal(script[0].Action, script[1].Action);   // it belongs to the same action (the step-through shows them together)
        Assert.Equal(1, script[2].Action);
        Assert.Contains("pause 750 ms", click.Describe());
        Assert.DoesNotContain("Delay", string.Join("\n", BrowserCode.GenerateMapped([click with { PauseMs = 0 }]).Select(l => l.Code)));
    }
}
