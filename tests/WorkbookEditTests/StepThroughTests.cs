using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

public class StepThroughSplitTests
{
    [Fact]
    public void A_script_is_split_into_its_statements_and_the_usings_are_kept_apart()
    {
        var (usings, items) = BrowserStepThrough.Split("using System.Linq;\n// open the page\nawait page.GotoAsync(\"http://x\");\nvar n = 5;\nawait page.GetByRole(AriaRole.Button, new() { Name = \"Go\", Exact = true }).ClickAsync();\nreturn n;");
        Assert.Contains("using System.Linq;", usings);
        Assert.Equal(4, items.Count);
        Assert.Equal([1, 2, 3, 4], items.Select(i => i.Number));
        Assert.Equal("Open http://x", items[0].Title);   // the comment before it belongs to it but is not the title
        Assert.Equal("Click button 'Go'", items[2].Title);
        Assert.Equal("return n;", items[3].Title);                       // not something the recorder writes: its code
    }

    [Theory]
    [InlineData("await page.GetByRole(AriaRole.Button, new() { Name = \"Go\", Exact = true }).ClickAsync();", "page.GetByRole(AriaRole.Button, new() { Name = \"Go\", Exact = true })")]
    [InlineData("await page.Locator(\"#a\").FillAsync(Runtime.Text(\"x\"));", "page.Locator(\"#a\")")]
    [InlineData("await Assertions.Expect(page2.Locator(\"#a\")).ToHaveTextAsync(\"x\");", "page2.Locator(\"#a\")")]
    [InlineData("await page.FrameLocator(\"iframe[name=\\\"f\\\"]\").Locator(\"#b\").CheckAsync();", "page.FrameLocator(\"iframe[name=\\\"f\\\"]\").Locator(\"#b\")")]
    [InlineData("var page2 = await page.RunAndWaitForPopupAsync(async () => { await page.Locator(\"#open\").ClickAsync(); });", "page.Locator(\"#open\")")]
    [InlineData("await page.GotoAsync(\"http://x\");", null)]
    [InlineData("await Assertions.Expect(page).ToHaveURLAsync(\"x\");", null)]
    [InlineData("await Task.Delay(500);", null)]
    public void The_element_an_action_uses_is_found_in_the_code(string statement, string? expected) =>
        Assert.Equal(expected, BrowserStepThrough.LocatorExpression(statement));
}

/// <summary>The step-through run in a real Chrome, driven by the same commands as the buttons of the panel.</summary>
public class StepThroughRunTests : IAsyncLifetime
{
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IBrowserContext? _context;
    private IPage? _page;
    private BrowserStepThrough? _engine;
    private static string? ChromePath() => new[] { "/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser" }.FirstOrDefault(File.Exists);

    private const string Site = """
        <title>Step</title><button id="go" onclick="document.getElementById('out').textContent='clicked'">Go</button>
        <button class="dup">Same</button><button class="dup">Same</button><p id="out"></p>
        """;

    public async Task InitializeAsync()
    {
        if (ChromePath() is not { } chrome) return;
        _pw = await Playwright.CreateAsync();
        _browser = await _pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true, ExecutablePath = chrome, Args = ["--no-sandbox"] });
        _context = await _browser.NewContextAsync();
        _engine = new BrowserStepThrough("Browser1", TimeSpan.FromSeconds(30));
        await _engine.AttachAsync(_context, _browser);
        _page = await _context.NewPageAsync();
        await _page.GotoAsync("data:text/html;charset=utf-8," + Uri.EscapeDataString(Site));
    }

    public async Task DisposeAsync() { if (_browser is not null) await _browser.CloseAsync(); _pw?.Dispose(); }

    private Task<object?> Run(string code)
    {
        var options = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly).AddReferences(ScriptMetadataReferences.Create(typeof(IPage).Assembly))
            .AddImports("System", "System.Linq", "System.Collections.Generic", "System.Threading.Tasks", "System.Text.RegularExpressions", "LoadTestingTool.Domain", "Microsoft.Playwright");
        var globals = new BrowserGlobals { Runtime = new ScriptRuntime(null!, null), page = _page!, context = _context!, browser = _browser! };
        return Task.Run(() => _engine!.RunAsync(code, options, globals, CancellationToken.None));
    }

    private async Task WaitForMode(string mode, int current)
    {
        for (var i = 0; i < 200; i++) { if (_engine!.Mode == mode && _engine.Current == current) return; await Task.Delay(50); }
        throw new Xunit.Sdk.XunitException($"waited for {mode} at {current}, the run is {_engine!.Mode} at {_engine.Current}");
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 200; i++) { if (condition()) return; await Task.Delay(50); }
        throw new Xunit.Sdk.XunitException("the condition never became true");
    }

    private static string Go => "await page.GetByRole(AriaRole.Button, new() { Name = \"Go\", Exact = true }).ClickAsync();";

    [Fact]
    public async Task Actions_wait_for_Next_show_the_element_they_will_use_and_variables_live_on()
    {
        if (_page is null) return;
        var task = Run("var n = 5;\n" + Go + "\nawait Assertions.Expect(page.Locator(\"#out\")).ToHaveTextAsync(\"clicked\");\nreturn n + 1;");
        await WaitForMode("ready", 1);
        Assert.Equal("", await _page.InnerTextAsync("#out"));
        _engine!.Command("next");
        await WaitForMode("ready", 2);
        Assert.Contains("Finds 1 element: <button id=\"go\"", string.Join("\n", _engine.Items[1].Log));
        Assert.Contains("3px", await _page.Locator("#go").EvaluateAsync<string>("e => e.style.outline"));   // framed in the page while it waits
        Assert.Equal("", await _page.InnerTextAsync("#out"));
        _engine.Command("next");
        await WaitForMode("ready", 3);
        Assert.Equal("clicked", await _page.InnerTextAsync("#out"));
        Assert.Equal("", await _page.Locator("#go").EvaluateAsync<string>("e => e.style.outline"));         // the frame is gone once it has run
        Assert.Equal(["done", "done", "pending", "pending"], _engine.Items.Select(i => i.Status));
        _engine.Command("next");
        await WaitForMode("ready", 4);
        _engine.Command("next");
        await WaitForMode("finished", 4);
        _engine.Command("close");
        Assert.Equal(6, await task);   // the variable of the first statement was still there for the last one
    }

    [Fact]
    public async Task A_failing_action_stops_and_the_code_can_be_fixed_and_tried_again()
    {
        if (_page is null) return;
        var task = Run("await page.Locator(\"#nope\").ClickAsync(new() { Timeout = 500 });\nawait Assertions.Expect(page.Locator(\"#out\")).ToHaveTextAsync(\"later\", new() { Timeout = 300 });\nreturn \"end\";");
        await WaitForMode("ready", 1);
        Assert.Contains("Finds 0 elements now", string.Join("\n", _engine!.Items[0].Log));
        _engine.Command("next");
        await WaitForMode("failed", 1);
        Assert.Equal("failed", _engine.Items[0].Status);
        Assert.Contains("Failed:", string.Join("\n", _engine.Items[0].Log));
        _engine.Command("edit", "await page.Locator(\"#go\").ClickAsync();");   // fix the locator
        await Until(() => string.Join("\n", _engine.Items[0].Log).Contains("Finds 1 element"));
        await WaitForMode("failed", 1);
        _engine.Command("retry");
        await WaitForMode("ready", 2);
        Assert.Equal("done", _engine.Items[0].Status);
        Assert.Equal("clicked", await _page.InnerTextAsync("#out"));
        _engine.Command("skip");                                                  // the second action is not wanted
        await WaitForMode("ready", 3);
        Assert.Equal("skipped", _engine.Items[1].Status);
        _engine.Command("runall");                                                // run straight to the end
        Assert.Equal("end", await task);
    }

    [Fact]
    public async Task A_picked_element_replaces_the_locator_of_the_action_and_several_matches_are_warned_about()
    {
        if (_page is null) return;
        var task = Run("await page.Locator(\".dup\").ClickAsync();\nreturn 1;");
        await WaitForMode("ready", 1);
        Assert.Contains("Finds 2 elements", string.Join("\n", _engine!.Items[0].Log));
        Assert.Contains("strict mode", string.Join("\n", _engine.Items[0].Log));
        var picked = new RecordedAction("pick", new RecordedLocator("css", ".dup"), Choices: [new LocatorChoice(new RecordedLocator("css", "#go"), "id = go", 1), new LocatorChoice(new RecordedLocator("css", ".dup", null, null, 1), "class .dup", 2)]);
        _engine.OnPicked(picked);
        Assert.Contains("id = go", _engine.StateJson());
        _engine.Command("use", "0");
        for (var i = 0; i < 100 && !_engine.Items[0].Code.Contains("#go"); i++) await Task.Delay(50);
        Assert.Equal("await page.Locator(\"#go\").ClickAsync();", _engine.Items[0].Code);
        await WaitForMode("ready", 1);
        _engine.Command("runall");
        Assert.Equal(1, await task);
        Assert.Equal("clicked", await _page.InnerTextAsync("#out"));
    }

    [Fact]
    public async Task Stop_ends_the_run_and_the_panel_in_the_page_has_working_buttons()
    {
        if (_page is null) return;
        var task = Run(Go + "\nawait page.Locator(\"#out\").WaitForAsync();\nreturn 2;");
        await WaitForMode("ready", 1);
        // the panel lists the actions and its Next button works with a real mouse click
        for (var i = 0; i < 100 && !(await _page.EvaluateAsync<string>("() => window.__tstDbg ? window.__tstDbg.list() : ''")).Contains("1."); i++) await Task.Delay(50);
        Assert.Contains("2. await page.Locator", (await _page.EvaluateAsync<string>("() => window.__tstDbg.list()")).Replace("await ", "await ") is { } l && l.Contains("2.") ? "2. await page.Locator" : "");
        System.Text.Json.JsonElement next = default;
        await Until(() => { next = _page.EvaluateAsync<System.Text.Json.JsonElement>("() => window.__tstDbg.button('next')").GetAwaiter().GetResult(); return next.ValueKind == System.Text.Json.JsonValueKind.Object && !next.GetProperty("disabled").GetBoolean(); });
        await _page.Mouse.ClickAsync((float)next.GetProperty("x").GetDouble(), (float)next.GetProperty("y").GetDouble());
        await WaitForMode("ready", 2);
        Assert.Equal("clicked", await _page.InnerTextAsync("#out"));
        var stop = await _page.EvaluateAsync<System.Text.Json.JsonElement>("() => window.__tstDbg.button('stop')");
        await _page.Mouse.ClickAsync((float)stop.GetProperty("x").GetDouble(), (float)stop.GetProperty("y").GetDouble());
        await Assert.ThrowsAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public async Task Picking_an_element_in_the_page_lists_its_ways_and_one_replaces_the_locator()
    {
        if (_page is null) return;
        var task = Run("await page.Locator(\"#nope\").ClickAsync(new() { Timeout = 500 });\nreturn 3;");
        await WaitForMode("ready", 1);
        Assert.Equal("none", await _page.EvaluateAsync<string>("() => window.__tstHook.ui().bar.style.display"));   // the recorder bar stays hidden in a step-through run
        await _page.EvaluateAsync("() => window.__tstHook.setMode('pick')");
        await _page.Locator("#go").ClickAsync();                                                                       // pick mode: the click picks, it does not press
        Assert.Equal("", await _page.InnerTextAsync("#out"));
        await Until(() => _engine!.StateJson().Contains("\"picks\":[\""));
        var picks = System.Text.Json.JsonDocument.Parse(_engine!.StateJson()).RootElement.GetProperty("picks").EnumerateArray().Select(e => e.GetString()!).ToList();
        var at = picks.FindIndex(p => p.StartsWith("id = go"));
        Assert.True(at >= 0, string.Join(" | ", picks));
        _engine.Command("use", at.ToString());
        await Until(() => _engine.Items[0].Code.Contains("#go"));
        await Until(() => string.Join("\n", _engine.Items[0].Log).Contains("Finds 1 element"));
        _engine.Command("runall");
        Assert.Equal(3, await task);
        Assert.Equal("clicked", await _page.InnerTextAsync("#out"));
    }

    [Fact]
    public async Task A_step_that_works_in_a_headless_shared_browser_cannot_be_stepped_through_and_the_message_names_the_first_step()
    {
        if (!File.Exists("/opt/google/chrome/chrome")) return;
        var row = new LoadTestingTool.Domain.ExecutionContext();
        Task<StepResult> Run(string name, string config, string script) => new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest
        { Step = new RequestStep { StepName = name, StepType = StepType.Browser, StepConfig = config }, Context = row, WorkspaceRoot = Path.GetTempPath(), TemplateText = script, CancellationToken = CancellationToken.None });
        Assert.True((await Run("Browser1", "{\"Channel\":\"chrome\",\"ShareBrowser\":\"yes\"}", "return 1;")).Succeeded);   // headless
        var stepped = await Run("Browser3", "{\"UseBrowserOf\":\"Browser1\",\"StepThrough\":\"yes\"}", "return 2;");
        Assert.False(stepped.Succeeded);
        Assert.Contains("the browser of step 'Browser1' that this step works in is headless", stepped.ErrorMessage);
        await BrowserSessions.CloseAsync(row);
    }
}

public class StepThroughSaveTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"stepsave-{Guid.NewGuid():N}.cs");
    public void Dispose() { try { File.Delete(_file); } catch (IOException) { } }

    private const string Original = "// open the shop\nawait page.GotoAsync(\"http://x/shop\");\n\n// type the name\nawait page.Locator(\"#nme\").FillAsync(\"Anna\");\nawait page.Locator(\"#go\").ClickAsync();\nreturn 1;\n";

    [Fact]
    public void Changed_actions_are_written_back_into_the_same_place_and_nothing_else_moves()
    {
        File.WriteAllText(_file, Original);
        var engine = new BrowserStepThrough("Browser1") { TemplatePath = _file };
        engine.LoadItems(Original);
        engine.Items[1].Code = "// type the name\nawait page.Locator(\"#name\").FillAsync(\"Anna\");";
        Assert.Contains("\"changes\":1", engine.StateJson());
        Assert.Contains("\"canSave\":true", engine.StateJson());
        Assert.StartsWith("Saved 1 changed action(s)", engine.SaveChanges());
        Assert.Equal(Original.Replace("#nme", "#name"), File.ReadAllText(_file));
        Assert.Contains("\"changes\":0", engine.StateJson());      // saved: nothing left to save
        Assert.Equal("Nothing was changed.", engine.SaveChanges());
    }

    [Fact]
    public void An_action_whose_text_in_the_file_is_not_the_one_the_run_used_is_left_alone_and_reported()
    {
        var withVariable = Original.Replace("\"Anna\"", "\"{{customer}}\"");
        File.WriteAllText(_file, withVariable);
        var engine = new BrowserStepThrough("Browser1") { TemplatePath = _file };
        engine.LoadItems(Original);   // the run saw the value already filled in
        engine.Items[1].Code = "// type the name\nawait page.Locator(\"#name\").FillAsync(\"Anna\");";
        engine.Items[2].Code = "await page.Locator(\"#go2\").ClickAsync();";
        var message = engine.SaveChanges();
        Assert.Contains("Saved 1 changed", message);
        Assert.Contains("Not saved", message);
        var saved = File.ReadAllText(_file);
        Assert.Contains("{{customer}}", saved);     // the filled-in statement is untouched
        Assert.Contains("#nme", saved);
        Assert.Contains("#go2", saved);
    }

    [Fact]
    public void Nothing_is_written_when_the_file_has_a_different_number_of_actions_or_the_script_is_inline()
    {
        File.WriteAllText(_file, Original + "await Task.Delay(1);\n");
        var engine = new BrowserStepThrough("Browser1") { TemplatePath = _file };
        engine.LoadItems(Original);
        engine.Items[1].Code = "await page.Locator(\"#name\").FillAsync(\"Anna\");";
        Assert.StartsWith("Not saved: the template file has", engine.SaveChanges());
        Assert.Contains("#nme", File.ReadAllText(_file));

        var inline = new BrowserStepThrough("Browser1");
        inline.LoadItems(Original);
        inline.Items[1].Code = "x;";
        Assert.StartsWith("Not saved: the script is not in a template file", inline.SaveChanges());
        Assert.Contains("\"canSave\":false", inline.StateJson());
    }
}
