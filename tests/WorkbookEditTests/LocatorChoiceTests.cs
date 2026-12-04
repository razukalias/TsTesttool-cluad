using LoadTestingTool.Execution;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

public class LocatorChoiceParseTests
{
    private const string Json = """
        {"kind":"click","strategy":"css","value":"input[name=\"q\"]","index":1,
         "alts":[{"label":"class .b","strategy":"css","role":"","value":"input.b","count":1,"index":0},
                 {"label":"name = q","strategy":"css","role":"","value":"input[name=\"q\"]","count":2,"index":1}]}
        """;

    [Fact]
    public void The_alternatives_the_page_reports_become_choices_with_their_match_counts()
    {
        var action = BrowserCode.Parse(Json)!;
        Assert.Equal(2, action.Choices!.Count);
        Assert.True(action.Choices[0].Unique);
        Assert.Contains("1 match, unique", action.Choices[0].Text);
        Assert.Contains("2 matches, number 2 used", action.Choices[1].Text);
        Assert.Equal("page.Locator(\"input.b\")", action.Choices[0].Locator.Code);
        Assert.Equal("page.Locator(\"input[name=\\\"q\\\"]\").Nth(1)", action.Choices[1].Locator.Code);
    }

    [Fact]
    public void Choosing_another_way_keeps_the_frames_and_the_tab_of_the_action()
    {
        var action = BrowserCode.Parse(Json)! with { Tab = 1, Locator = new RecordedLocator("css", "x", null, ["iframe[name=\"pay\"]"], null, 1) };
        var chosen = action.WithChoice(action.Choices![0]);
        Assert.Equal("page2.FrameLocator(\"iframe[name=\\\"pay\\\"]\").Locator(\"input.b\")", chosen.Locator!.Code);
        Assert.Equal(action.Choices, chosen.Choices);   // the list stays, so another choice can be made later
    }

    [Fact]
    public void A_single_way_is_not_offered_as_a_choice() =>
        Assert.Null(BrowserCode.Parse("""{"kind":"click","strategy":"css","value":"#a","alts":[{"label":"id = a","strategy":"css","value":"#a","count":1,"index":0}]}""")!.Choices);
}

/// <summary>The recorded page lists every attribute that finds the element, with the number of matches (run in a real Chrome).</summary>
public class LocatorChoiceBrowserTests : IAsyncLifetime
{
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IPage? _page;
    private readonly List<RecordedAction> _seen = [];
    private static string? ChromePath() => new[] { "/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser" }.FirstOrDefault(File.Exists);

    public async Task InitializeAsync()
    {
        if (ChromePath() is not { } chrome) return;
        _pw = await Playwright.CreateAsync();
        _browser = await _pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true, ExecutablePath = chrome, Args = ["--no-sandbox"] });
        var context = await _browser.NewContextAsync();
        await context.ExposeBindingAsync("__tstRecord", (BindingSource source, string json) => { if (BrowserRecorder.ActionFromFrame(source.Frame, json) is { } a) lock (_seen) _seen.Add(a); });
        await context.AddInitScriptAsync(BrowserRecorder.RecorderScript);
        _page = await context.NewPageAsync();
        await _page.GotoAsync("data:text/html;charset=utf-8," + Uri.EscapeDataString("""
            <title>Choices</title>
            <input name="q" type="text" class="field first" title="First search">
            <input name="q" type="text" class="field second" title="Second search">
            <div id="box"><span class="tag" data-kind="a">same</span><span class="tag" data-kind="b">same</span></div>
            """));
    }

    public async Task DisposeAsync() { if (_browser is not null) await _browser.CloseAsync(); _pw?.Dispose(); }

    private async Task<RecordedAction> Next(Func<Task> act)
    {
        int before; lock (_seen) before = _seen.Count;
        await act();
        for (var i = 0; i < 100; i++) { lock (_seen) { if (_seen.Count > before) return _seen[^1]; } await Task.Delay(50); }
        throw new Xunit.Sdk.XunitException("nothing was recorded");
    }

    [Fact]
    public async Task An_input_that_shares_its_name_offers_the_attributes_that_tell_it_apart()
    {
        if (_page is null) return;
        var click = await Next(async () => { await _page.Locator("input.second").FillAsync("x"); await _page.Keyboard.PressAsync("Tab"); });
        var choices = click.Choices!;
        Assert.Contains(choices, c => c.Label == "name = q" && c.Count == 2 && c.Locator.Index == 1);         // shared: needs a position
        Assert.Contains(choices, c => c.Label == "title = Second search" && c.Unique);                         // unique
        Assert.Contains(choices, c => c.Label == "class .field.second" && c.Unique);
        Assert.Contains(choices, c => c.Label == "class .field" && c.Count == 2);
        Assert.Contains(choices, c => c.Label.StartsWith("name + type") && c.Unique);
        Assert.Contains(choices, c => c.Label.StartsWith("position in the page"));
        Assert.True(choices[0].Unique);                                                                         // the unique ones come first
        var pick = choices.First(c => c.Label == "title = Second search");
        var chosen = click.WithChoice(pick);
        Assert.Equal("input[title=\"Second search\"]", chosen.Locator!.Value);
        Assert.Equal(1, await _page.Locator(chosen.Locator.Value).CountAsync());
        Assert.Equal("second", await _page.Locator(chosen.Locator.Value).EvaluateAsync<string>("e => e.classList[1]"));
    }

    [Fact]
    public async Task Data_attributes_and_classes_are_offered_for_elements_that_have_no_id()
    {
        if (_page is null) return;
        var click = await Next(() => _page.Locator("span[data-kind=b]").ClickAsync());
        var choices = click.Choices!;
        Assert.Contains(choices, c => c.Label == "data-kind = b" && c.Unique);
        Assert.Contains(choices, c => c.Label == "class .tag" && c.Count == 2 && c.Locator.Index == 1);
        Assert.Contains(choices, c => c.Label == "text \"same\"" && c.Count == 2);
    }

    [Fact]
    public async Task The_chosen_locator_is_what_the_script_says()
    {
        if (_page is null) return;
        var click = await Next(async () => { await _page.Locator("input.first").FillAsync("x"); await _page.Keyboard.PressAsync("Tab"); });
        var code = string.Join("\n", BrowserCode.Generate([click.WithChoice(click.Choices!.First(c => c.Label == "title = First search"))]).Split('\n').Where(l => !l.StartsWith("// tst-choices:")));   // the saved list of ways is not the statement
        Assert.Equal("await page.Locator(\"input[title=\\\"First search\\\"]\").FillAsync(\"x\");", code);
    }
}
