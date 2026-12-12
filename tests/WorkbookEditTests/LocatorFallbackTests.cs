using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

/// <summary>When the chosen way of finding an element finds nothing on a real site, the other saved ways are tried.</summary>
public class LocatorFallbackTests
{
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    private static RecordedAction Click(string chosen, params (string css, int count)[] others)
    {
        var all = new List<LocatorChoice> { new(new RecordedLocator("css", chosen), "chosen", 1) };
        all.AddRange(others.Select(o => new LocatorChoice(new RecordedLocator("css", o.css), o.css, o.count)));
        return new RecordedAction("click", new RecordedLocator("css", chosen), Choices: all);
    }

    [Fact]
    public void A_statement_with_other_unique_ways_tries_them_and_other_statements_are_left_alone()
    {
        var script = BrowserCode.Generate([Click("#gone", ("#real", 1), ("button", 3), ("#other", 1))]);
        var changed = BrowserCode.WithFallbacks(script);
        Assert.Contains("Found(await Pick(page.Locator(\"#gone\"), \"page.Locator(\\\"#gone\\\")\", (\"page.Locator(\\\"#real\\\")\", page.Locator(\"#real\")), (\"page.Locator(\\\"#other\\\")\", page.Locator(\"#other\")))).ClickAsync()", changed);
        Assert.DoesNotContain("\"button\"", changed.Replace("tst-choices", string.Empty).Split("Pick(")[1]);   // a way that matches 3 elements is not a fallback
        var plain = BrowserCode.Generate([new RecordedAction("click", new RecordedLocator("css", "#a"))]);
        Assert.Equal(plain, BrowserCode.WithFallbacks(plain));
        var absent = BrowserCode.Generate([new RecordedAction("waithidden", new RecordedLocator("css", "#spin"), Choices: [new(new RecordedLocator("css", "#spin"), "a", 1), new(new RecordedLocator("css", ".x"), "b", 1)])]);
        Assert.DoesNotContain("Pick(", BrowserCode.WithFallbacks(absent));   // waiting for something to go away: finding nothing is the answer
    }

    [Fact]
    public async Task A_run_uses_another_saved_way_when_the_chosen_one_finds_nothing_and_says_so()
    {
        if (!HasChrome) return;
        var script = "await page.SetContentAsync(\"<button id='real' onclick=\\\"document.title='clicked'\\\">Go</button>\");\n"
            + BrowserCode.Generate([Click("#gone", ("#real", 1))]);
        var step = new RequestStep { StepName = "Web", StepType = StepType.Browser, StepConfig = "{\"Channel\":\"chrome\",\"TimeoutSeconds\":30}" };
        var result = await new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest { Step = step, Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), TemplateText = script, CancellationToken = CancellationToken.None });
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal("clicked", Convert.ToString(result.Outputs["title"]));
        Assert.Contains(result.Checks, c => c.Passed && c.Name.Contains("another saved way", StringComparison.Ordinal));
    }
}

public class BooleanCaptureTests
{
    [Fact]
    public void A_yes_no_check_judged_by_a_column_reports_true_or_false_and_expects_true()
    {
        foreach (var (kind, read) in new[] { ("expectvisible", "IsVisibleAsync"), ("expecthidden", "IsHiddenAsync"), ("expectenabled", "IsEnabledAsync"), ("expectdisabled", "IsDisabledAsync"), ("expecteditable", "IsEditableAsync"), ("expectreadonly", "!(await"), ("expectchecked", "IsCheckedAsync"), ("expectunchecked", "!(await"), ("expectempty", "Length == 0") })
        {
            var action = new RecordedAction(kind, new RecordedLocator("css", "#x"), "", Output: "Flag");
            var line = BrowserCode.Line(action);
            Assert.StartsWith("await Capture(\"Flag\", ", line);
            Assert.Contains(read, line);
            Assert.Equal("eq", BrowserCode.ColumnVerb(kind));
            Assert.Equal("true", BrowserCode.ExpectedFor(action));
        }
        Assert.Equal("5", BrowserCode.ExpectedFor(new RecordedAction("expecttext", null, "5")));
    }
}
