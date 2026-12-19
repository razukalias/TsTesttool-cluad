using LoadTestingTool.Execution;
using LoadTestingTool.Execution.LocalAi;
using Xunit;

namespace WorkbookEditTests;

[Collection("LocalAiSettings")]
public class RecordingAdvisorTests
{
    private static readonly RecordedPage First = new("https://site/asp/start.asp", "Ärenden", "Meny\nÄrenden\nSök\nLogga ut\nVälkommen anna");
    private static readonly RecordedPage Last = new("https://site/asp/case/4711/sub.asp?id=9", "Underärende 2026/7937",
        "Meny\nÄrenden\nSök\nLogga ut\nUnderärendet är sparat\nStatus: Öppen\nHandläggare: anna\nSkapad 2026-12-19 17:30\nHjälp om formuläret\nBeskrivning: Test av underärende");

    private static readonly List<RecordedAction> Actions =
    [
        new("goto", null, "https://site/asp/start.asp"),
        new("fill", new RecordedLocator("label", "Beskrivning"), "Test av underärende"),
        new("click", new RecordedLocator("role", "Spara", "button")),
    ];

    [Fact]
    public void Candidates_are_the_new_lines_without_menus_typed_values_and_with_numbers_cut_away()
    {
        var lines = RecordingAdvisor.Candidates(Last, First, Actions);
        Assert.Contains("Underärendet är sparat", lines);
        Assert.Contains("Status: Öppen", lines);
        Assert.DoesNotContain("Meny", lines);                                         // on the first page too
        Assert.DoesNotContain(lines, l => l.Contains("Test av underärende"));        // what the person typed
        Assert.DoesNotContain(lines, l => l.StartsWith("Skapad"));                   // with the date cut away too little is left
        Assert.Equal("Underärende", RecordingAdvisor.Stable("Underärende 2026/7937"));
    }

    [Fact]
    public void The_rules_suggest_the_confirmation_the_status_the_title_and_the_address()
    {
        var checks = RecordingAdvisor.SuggestChecks(Last, First, Actions);
        Assert.Equal("seetext", checks[0].Action.Kind);
        Assert.Equal("Underärendet är sparat", checks[0].Action.Value);
        Assert.Contains(checks, c => c.Action.Kind == "seetext" && c.Action.Value == "Status: Öppen");
        Assert.Contains(checks, c => c.Action.Kind == "seetitle" && c.Action.Value == "Underärende");
        Assert.Contains(checks, c => c.Action.Kind == "seeurl" && c.Action.Value == "/asp/case/sub.asp");
        Assert.DoesNotContain(checks, c => c.ByModel);
    }

    [Fact]
    public void A_line_already_checked_and_an_error_text_are_not_suggested()
    {
        var actions = Actions.Append(new RecordedAction("seetext", null, "Underärendet är sparat")).ToList();
        var page = Last with { Text = Last.Text + "\nFelaktigt kontrollnummer" };
        var checks = RecordingAdvisor.SuggestChecks(page, First, actions);
        Assert.DoesNotContain(checks, c => c.Action.Value == "Underärendet är sparat");
        Assert.DoesNotContain(checks, c => c.Action.Value.Contains("Felaktigt"));
    }

    [Fact]
    public async Task The_model_chooses_among_the_page_lines_by_number_and_cannot_make_up_text()
    {
        var old = BuiltInEngine.Override;
        var folder = BuiltInModel.Folder;
        using var dir = new TempDir();
        BuiltInModel.Folder = dir.Combine("m"); Directory.CreateDirectory(BuiltInModel.Folder);
        var files = BuiltInModel.Files;
        BuiltInModel.Files = [];
        File.WriteAllText(Path.Combine(BuiltInModel.Folder, "installed.json"), "{}");
        try
        {
            var settings = new LocalAiSettings { Mode = LocalAiMode.LinkingAndExplanations };
            string? asked = null;
            BuiltInEngine.Override = (_, q, _) => { asked = q; return Task.FromResult("2, 99"); };
            var chosen = await RecordingAdvisor.SuggestChecksAsync(Last, First, Actions, settings);
            var lines = RecordingAdvisor.Candidates(Last, First, Actions);
            Assert.Equal(lines[1], chosen[0].Action.Value);   // number 2; 99 is not a line
            Assert.True(chosen[0].ByModel);
            Assert.Contains("1. " + lines[0], asked);
            BuiltInEngine.Override = (_, _, _) => Task.FromResult("I think the save worked.");
            var fallback = await RecordingAdvisor.SuggestChecksAsync(Last, First, Actions, settings);
            Assert.Equal("Underärendet är sparat", fallback[0].Action.Value);   // no numbers: the rules' choice
            Assert.False(fallback[0].ByModel);
            var off = await RecordingAdvisor.SuggestChecksAsync(Last, First, Actions, new LocalAiSettings());
            Assert.False(off[0].ByModel);
        }
        finally { BuiltInEngine.Override = old; BuiltInModel.Folder = folder; BuiltInModel.Files = files; }
    }

    [Fact]
    public void A_locator_by_position_or_a_made_up_id_gets_the_sturdiest_unique_choice()
    {
        var choices = new List<LocatorChoice>
        {
            new(new RecordedLocator("css", "td:nth-of-type(3) > input"), "position in the page (CSS path)", 1),
            new(new RecordedLocator("css", "input.field"), "class .field", 4),
            new(new RecordedLocator("label", "Handläggare"), "label \"Handläggare\"", 1),
            new(new RecordedLocator("css", "input[name=\"handlaggare\"]"), "name = handlaggare", 1),
        };
        var actions = new List<RecordedAction>
        {
            new("fill", new RecordedLocator("css", "td:nth-of-type(3) > input"), "anna", Choices: choices),
            new("click", new RecordedLocator("role", "Spara", "button")),
            new("fill", new RecordedLocator("css", "#ctl00_main_txt_4711"), "x", Choices: [new(new RecordedLocator("css", "#ctl00_main_txt_4711"), "id", 1), new(new RecordedLocator("placeholder", "Sök ärende"), "placeholder", 1)]),
            new("click", new RecordedLocator("css", "button.save", Index: 2), Choices: [new(new RecordedLocator("css", "button.save", Index: 2), "class", 3)]),
        };
        var review = RecordingAdvisor.ReviewLocators(actions);
        Assert.Equal(2, review.Count);
        Assert.Equal(0, review[0].Index);
        Assert.Equal("label", review[0].Better.Locator.Strategy);
        Assert.Contains("place in the page", review[0].Weak);
        Assert.Equal(2, review[1].Index);
        Assert.Equal("placeholder", review[1].Better.Locator.Strategy);
        Assert.Contains("made up", review[1].Weak);   // action 4 has nothing better: not suggested
        Assert.Contains("number 3 of several", RecordingAdvisor.Weakness(actions[3].Locator!));
    }

    /// <summary>The real model, where its files are (PHI4_DIR): it must pick the confirmation and the status, not the menu or the help text.</summary>
    [Fact]
    public async Task The_real_Phi_4_mini_picks_the_confirmation_on_a_Swedish_page()
    {
        if (Environment.GetEnvironmentVariable("PHI4_DIR") is not { Length: > 0 } source || !Directory.Exists(source)) return;
        var folder = BuiltInModel.Folder;
        BuiltInModel.Folder = source;
        var marker = Path.Combine(source, "installed.json");
        var made = !File.Exists(marker);
        if (made) File.WriteAllText(marker, "{}");
        try
        {
            var chosen = await RecordingAdvisor.SuggestChecksAsync(Last, First, Actions, new LocalAiSettings { Mode = LocalAiMode.LinkingAndExplanations });
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "phi4-checks.txt"), string.Join("\n", chosen.Select(c => $"{c.ByModel} {c.Text}")));
            Assert.True(chosen[0].ByModel);
            Assert.Contains(chosen, c => c.Action.Value == "Underärendet är sparat");
            Assert.DoesNotContain(chosen, c => c.Action.Value.Contains("Hjälp"));
        }
        finally { BuiltInEngine.Unload(); BuiltInModel.Folder = folder; if (made) File.Delete(marker); }
    }
}

[Collection("LocalAiSettings")]
public class CheckFailureExplainTests
{
    [Fact]
    public void Failed_checks_are_grouped_by_check_and_how_they_failed()
    {
        var failures = new[]
        {
            ("r1", "Cases", FailureExplainer.CheckText("Status", "Ärende 4711 öppet", "Ärende 4712 öppet")),
            ("r2", "Cases", FailureExplainer.CheckText("Status", "Ärende 4711 öppet", "Ärende 4713 öppet")),
            ("r3", "Cases", FailureExplainer.CheckText("Status", "Öppen", "Väntar")),
            ("r4", "Cases", FailureExplainer.CheckText("Spara button", "visible", "Expected the visible to be true, but the element is not on the page.")),
            ("r5", "Cases", FailureExplainer.CheckText("Status light background", "green", "red #c62828")),
        };
        var groups = FailureExplainer.Explain(failures);
        var numbers = groups.Single(g => g.Cause.Contains("numbers"));
        Assert.Equal(2, numbers.Count);
        Assert.Equal("your test", numbers.Whose);
        Assert.Equal("check Status", numbers.Where);
        Assert.Equal(("Ärende 4711 öppet", "Ärende 4712 öppet"), numbers.Checks[0]);
        Assert.Contains(groups, g => g.Cause.Contains("another value") && g.Checks[0] == ("Öppen", "Väntar"));
        Assert.Contains(groups, g => g.Cause.Contains("was not there"));
        Assert.Contains(groups, g => g.Cause.Contains("colour"));
    }

    [Fact]
    public async Task Explain_in_words_for_a_check_shows_what_the_page_had_and_asks_with_expected_and_found()
    {
        var old = BuiltInEngine.Override;
        var folder = BuiltInModel.Folder; var files = BuiltInModel.Files;
        using var dir = new TempDir();
        BuiltInModel.Folder = dir.Combine("m"); Directory.CreateDirectory(BuiltInModel.Folder); BuiltInModel.Files = [];
        File.WriteAllText(Path.Combine(BuiltInModel.Folder, "installed.json"), "{}");
        try
        {
            string? asked = null;
            BuiltInEngine.Override = (_, q, _) => { asked = q; return Task.FromResult("Why: the case waits.\nTry: check the status first."); };
            var group = FailureExplainer.Explain([("r3", "Cases", FailureExplainer.CheckText("Status", "Öppen", "Väntar på handläggare"))])[0];
            var answer = await LocalLanguageModel.ExplainAsync(group, new LocalAiSettings { Mode = LocalAiMode.LinkingAndExplanations });
            Assert.True(answer.Ok);
            Assert.StartsWith("The page had: \"Väntar på handläggare\"", answer.Text);
            Assert.Contains("expected \"Öppen\" → found \"Väntar på handläggare\"", asked);
        }
        finally { BuiltInEngine.Override = old; BuiltInModel.Folder = folder; BuiltInModel.Files = files; }
    }
}

public class RecordedPageReadingTests
{
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    [Fact]
    public async Task The_last_page_is_read_with_the_text_of_every_frame()
    {
        if (!HasChrome) return;
        await using var recorder = new BrowserRecorder();
        var playwright = await Microsoft.Playwright.Playwright.CreateAsync();
        var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true, Args = ["--no-sandbox"] });
        using (playwright) await using (browser)
        {
            var context = await browser.NewContextAsync();
            await recorder.AttachAsync(context);
            await context.RouteAsync("http://f.test/**", r => r.FulfillAsync(new()
            {
                ContentType = "text/html; charset=utf-8",
                Body = r.Request.Url.EndsWith("/") ? "<html><head><title>Ärende</title></head><frameset cols=\"30%,70%\"><frame name=menu src=\"menu.asp\"><frame name=main src=\"main.asp\"></frameset></html>"
                    : r.Request.Url.EndsWith("menu.asp") ? "<body>Meny<br>Sök</body>" : "<body><p>Underärendet är sparat</p><p>Status: Öppen</p></body>",
            }));
            var page = await context.NewPageAsync();
            await page.GotoAsync("http://f.test/");
            await page.WaitForLoadStateAsync(Microsoft.Playwright.LoadState.NetworkIdle);
            var read = await recorder.ReadPageAsync();
            Assert.NotNull(read);
            Assert.Equal("Ärende", read!.Title);
            Assert.Contains("Underärendet är sparat", read.Text);
            Assert.Contains("Meny", read.Text);
            Assert.Equal("Underärendet är sparat", RecordingAdvisor.SuggestChecks(read, new RecordedPage("http://f.test/start", "Start", "Meny\nSök"), [])[0].Action.Value);
        }
    }
}
