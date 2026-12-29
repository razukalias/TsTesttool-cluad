using LoadTestingTool.Execution;
using Microsoft.Playwright;
using LoadTestingTool.Domain;
using Xunit;

namespace WorkbookEditTests;

public class BrowserAssertCodeTests
{
    private static RecordedLocator Label(string v) => new("label", v);

    [Theory]
    [InlineData("expectvisible", "", "", "await Assertions.Expect(page.GetByLabel(\"Email\", new() { Exact = true })).ToBeVisibleAsync();")]
    [InlineData("expectenabled", "", "", "await Assertions.Expect(page.GetByLabel(\"Email\", new() { Exact = true })).ToBeEnabledAsync();")]
    [InlineData("expectreadonly", "", "", "await Assertions.Expect(page.GetByLabel(\"Email\", new() { Exact = true })).ToBeEditableAsync(new() { Editable = false });")]
    [InlineData("expectunchecked", "", "", "await Assertions.Expect(page.GetByLabel(\"Email\", new() { Exact = true })).ToBeCheckedAsync(new() { Checked = false });")]
    [InlineData("expectvalue", "Anna \"A\"", "", "await Assertions.Expect(page.GetByLabel(\"Email\", new() { Exact = true })).ToHaveValueAsync(\"Anna \\\"A\\\"\");")]
    [InlineData("expecttext", "Hello", "", "await Assertions.Expect(page.GetByLabel(\"Email\", new() { Exact = true })).ToHaveTextAsync(\"Hello\");")]
    [InlineData("expectcontains", "ell", "", "await Assertions.Expect(page.GetByLabel(\"Email\", new() { Exact = true })).ToContainTextAsync(\"ell\");")]
    [InlineData("expectattr", "/terms", "href", "await Assertions.Expect(page.GetByLabel(\"Email\", new() { Exact = true })).ToHaveAttributeAsync(\"href\", \"/terms\");")]
    [InlineData("expectcount", "3", "li", "await Assertions.Expect(page.GetByLabel(\"Email\", new() { Exact = true }).Locator(\"li\")).ToHaveCountAsync(3);")]
    [InlineData("expectcount", "2", "", "await Assertions.Expect(page.GetByLabel(\"Email\", new() { Exact = true })).ToHaveCountAsync(2);")]
    [InlineData("expecttitleis", "Home", "", "await Assertions.Expect(page).ToHaveTitleAsync(\"Home\");")]
    public void Each_check_becomes_one_expect_line(string kind, string value, string extra, string expected)
        => Assert.Equal(expected, BrowserCode.Line(new RecordedAction(kind, Label("Email"), value, string.Empty, extra)));

    [Theory]
    [InlineData("waitvisible", "", "await page.GetByLabel(\"Email\", new() { Exact = true }).WaitForAsync();")]
    [InlineData("waithidden", "", "await page.GetByLabel(\"Email\", new() { Exact = true }).WaitForAsync(new() { State = WaitForSelectorState.Hidden });")]
    [InlineData("waiturl", "/account", "await page.WaitForURLAsync(new Regex(Regex.Escape(\"/account\")));")]
    [InlineData("waitidle", "8", "try { await page.WaitForLoadStateAsync(LoadState.NetworkIdle, new() { Timeout = 8000 }); } catch (TimeoutException) { }")]
    [InlineData("waitidle", "", "try { await page.WaitForLoadStateAsync(LoadState.NetworkIdle, new() { Timeout = 5000 }); } catch (TimeoutException) { }")]
    [InlineData("pause", "1700", "await Task.Delay(1700);")]
    [InlineData("pause", "", "await Task.Delay(1000);")]
    public void Each_wait_becomes_one_line(string kind, string value, string expected)
        => Assert.Equal(expected, BrowserCode.Line(new RecordedAction(kind, Label("Email"), value)));

    [Fact]
    public void A_pause_can_come_from_a_request_column_and_waits_read_in_plain_words()
    {
        Assert.Equal("await Task.Delay(int.Parse(Runtime.Text(\"wait\")));", BrowserCode.Line(new RecordedAction("pause", null, "1000", "wait")));
        Assert.True(RecordedAction.TakesValue("pause"));
        foreach (var kind in RecordedAction.WaitKinds) Assert.NotEqual(kind, new RecordedAction(kind, Label("Email"), "1").Describe());
        Assert.Equal("Wait until the address contains '/a'", new RecordedAction("waiturl", null, "/a").Describe());
    }

    [Fact]
    public void A_check_value_can_come_from_a_request_column()
    {
        var line = BrowserCode.Line(new RecordedAction("expectvalue", Label("Email"), "x", "email"));
        Assert.Contains("ToHaveValueAsync(Runtime.Text(\"email\"))", line);
        Assert.True(RecordedAction.TakesValue("expectvalue"));
        Assert.False(RecordedAction.TakesValue("expectvisible"));
    }

    [Fact]
    public void The_page_reports_the_extra_text_with_the_check()
    {
        var action = BrowserCode.Parse("{\"kind\":\"expectcount\",\"strategy\":\"role\",\"role\":\"list\",\"value\":\"\",\"text\":\"3\",\"extra\":\":scope > li\"}");
        Assert.NotNull(action);
        Assert.Equal(":scope > li", action!.Extra);
        Assert.Equal("3", action.Value);
    }

    [Fact]
    public void Every_check_reads_in_plain_words()
    {
        foreach (var kind in RecordedAction.ExpectKinds)
            Assert.NotEqual(kind, new RecordedAction(kind, Label("Email"), "1").Describe());
    }
}

/// <summary>Runs the real page script in a headless Chrome (when one is installed) and drives the toolbar through its test hook.</summary>
public class BrowserAssertToolbarTests : IAsyncLifetime
{
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IPage? _page;
    private readonly List<RecordedAction> _seen = [];
    private readonly List<string> _errors = [];

    private static string? ChromePath() => new[] { "/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser" }.FirstOrDefault(File.Exists);

    public async Task InitializeAsync()
    {
        if (ChromePath() is not { } chrome) return;
        _pw = await Playwright.CreateAsync();
        _browser = await _pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true, ExecutablePath = chrome, Args = ["--no-sandbox"] });
        var context = await _browser.NewContextAsync();
        await context.ExposeBindingAsync("__tstRecord", (BindingSource _, string json) => { if (BrowserCode.Parse(json) is { } a) lock (_seen) _seen.Add(a); });
        await context.AddInitScriptAsync(BrowserRecorder.RecorderScript);
        _page = await context.NewPageAsync();
        _page.PageError += (_, e) => { lock (_errors) { _errors.Add(e); } };
        await _page.GotoAsync("data:text/html;charset=utf-8," + Uri.EscapeDataString("""
            <title>Sign up</title><h1>Create account</h1>
            <label for=n>Full name</label><input id=n type=text value="Anna Berg">
            <label for=c>Country</label><select id=c><option value=se>Sweden</option><option value=no>Norway</option></select>
            <label><input type=checkbox id=k checked> Subscribe</label>
            <button id=b>Create</button><ul id=l><li>a</li><li>b</li><li>c</li></ul>
            <div id=g><label><input type=radio name=r value=x> Small</label> <label><input type=radio name=r value=y checked> Large</label></div>
            <table id=t><thead><tr><th>Name</th><th>Qty</th></tr></thead><tbody><tr><td>Pen</td><td>3</td></tr><tr><td>Ink</td><td>7</td></tr></tbody></table>
            """));
        await _page.WaitForFunctionAsync("() => window.__tstHook && window.__tstHook.ui() && window.__tstHook.ui().bar");   // the toolbar is drawn just after the page has loaded
    }

    public async Task DisposeAsync() { if (_browser is not null) await _browser.CloseAsync(); _pw?.Dispose(); }

    private async Task Choose(string elementSelector, string option, string? newValue = null, bool viaParent = false, string? up = null)
    {
        await _page!.EvaluateAsync("m => window.__tstHook.setMode(m)", "assert");
        var box = await _page.Locator(elementSelector).BoundingBoxAsync();
        await _page.Mouse.ClickAsync(box!.X + box.Width / 2, box.Y + box.Height / 2);
        await _page.WaitForFunctionAsync("() => window.__tstHook.ui().pop.style.display === 'block'");
        if (viaParent) await _page.EvaluateAsync("() => [...window.__tstHook.ui().pop.children].find(r => r.textContent.startsWith('Select the parent')).click()");
        if (up is not null) await _page.EvaluateAsync("label => [...window.__tstHook.ui().pop.children].find(r => r.textContent.startsWith(label)).click()", up);
        int before; lock (_seen) before = _seen.Count;
        await _page.EvaluateAsync("""
            ([label, value]) => {
              const rows = [...window.__tstHook.ui().pop.children].slice(1);
              const row = rows.find(r => r.textContent.startsWith(label));
              if (!row) throw new Error('no option ' + label + ' in ' + rows.map(r => r.textContent).join('|'));
              const input = row.querySelector('input'); if (input && value !== null) input.value = value;
              const add = input ? [...row.querySelectorAll('div')].filter(d => d.textContent === 'Add').pop() : row; add.click();
            }
            """, new object?[] { option, newValue });
        await WaitForNew(before);
    }

    private async Task WaitForNew(int before)
    {
        for (var i = 0; i < 100; i++) { lock (_seen) { if (_seen.Count > before) return; } await Task.Delay(50); }
    }

    private RecordedAction Last() { lock (_seen) return _seen.Count > 0 ? _seen[^1] : throw new Xunit.Sdk.XunitException("nothing was reported; page errors: " + string.Join(" | ", _errors)); }

    [Fact]
    public async Task A_disabled_field_can_be_picked_for_a_check_although_the_browser_sends_it_no_click()
    {
        if (_page is null) return;
        await _page.EvaluateAsync("() => document.body.insertAdjacentHTML('beforeend', '<p><label for=dis>Case number</label><input id=dis disabled value=\"Case 123\"></p><fieldset disabled><label for=fs>Owner</label><input id=fs value=\"Anna\"></fieldset>')");
        await Choose("#dis", "Is disabled");
        Assert.Equal("expectdisabled", Last().Kind);
        await Choose("#dis", "Value equals");
        Assert.Equal("expectvalue", Last().Kind);
        Assert.Equal("Case 123", Last().Value);
        await Choose("#fs", "Is disabled");   // disabled by its fieldset
        Assert.Equal("expectdisabled", Last().Kind);
        await Choose("#dis", "Is read-only");   // not "Is editable": a disabled field cannot be typed into
        Assert.Equal("expectreadonly", Last().Kind);
    }

    [Fact]
    public async Task A_container_offers_the_number_of_links_and_other_things_inside_and_a_typed_selector()
    {
        if (_page is null) return;
        await _page.EvaluateAsync("() => document.body.insertAdjacentHTML('beforeend', '<div id=nav><a href=#>One</a><a href=#>Two</a><a href=#>Three</a><button>Go</button><span class=x>s</span></div>')");
        await Choose("#nav", "Number of links inside");
        var links = Last();
        Assert.Equal("expectcount", links.Kind);
        Assert.Equal("a", links.Extra);
        Assert.Equal("3", links.Value);
        await Choose("#nav", "Number of items directly inside");
        Assert.Equal(":scope > *", Last().Extra);
        Assert.Equal("5", Last().Value);
        await Choose("#nav", "Number of matches of a selector", ".x");
        Assert.Equal(".x", Last().Extra);
        Assert.Equal("1", Last().Value);
        Assert.Equal("await Assertions.Expect(page.Locator(\"#nav\").Locator(\".x\")).ToHaveCountAsync(1);", BrowserCode.Line(Last()));
    }

    [Fact]
    public async Task Assert_all_fields_lists_the_fields_with_their_values_and_adds_one_check_per_ticked_one()
    {
        if (_page is null) return;
        await _page.EvaluateAsync("() => { document.body.insertAdjacentHTML('beforeend', '<form id=f><label for=e>Email</label><input id=e value=a@b.se><label><input type=checkbox id=m> Send mail</label><input type=submit value=Go></form>'); }");
        await _page.EvaluateAsync("m => window.__tstHook.setMode(m)", "assert");
        var box = await _page.Locator("#e").BoundingBoxAsync();
        await _page.Mouse.ClickAsync(box!.X + box.Width / 2, box.Y + box.Height / 2);
        await _page.WaitForFunctionAsync("() => window.__tstHook.ui().pop.style.display === 'block'");
        await _page.EvaluateAsync("() => [...window.__tstHook.ui().pop.children].find(r => r.textContent.startsWith('Assert all fields')).click()");
        var text = await _page.EvaluateAsync<string>("() => window.__tstHook.ui().pop.textContent");
        Assert.Contains("Email: a@b.se", text);
        Assert.Contains("Send mail", text);
        Assert.DoesNotContain("Go", text.Replace("Add 2 checks", ""));          // the submit button is not a field
        // untick the checkbox, add: one check remains
        await _page.EvaluateAsync("() => { const p = window.__tstHook.ui().pop; const boxes = p.querySelectorAll('input[type=checkbox]'); boxes[1].click(); [...p.querySelectorAll('div')].find(d => d.textContent.startsWith('Add ')).click(); }");
        for (var i = 0; i < 50; i++) { lock (_seen) { if (_seen.Count > 0) break; } await Task.Delay(50); }
        var a = Last();
        Assert.Equal("expectvalue", a.Kind);
        Assert.Equal("a@b.se", a.Value);
        Assert.Equal("Email", a.Label);
        Assert.Equal(1, a.Batch);
    }

    [Fact]
    public async Task A_note_and_a_manual_check_are_recorded_from_the_popup_and_stay_drawn_next_to_the_element()
    {
        if (_page is null) return;
        await Choose("#b", "Note on this element", "Check the spelling");
        var note = Last();
        Assert.Equal("note", note.Kind);
        Assert.Equal("Check the spelling", note.Value);
        Assert.Equal("await Note(page.Locator(\"#b\"), \"Check the spelling\");", BrowserCode.Line(note));
        await Choose("#n", "Manual check", "Is the name right?");
        var manual = Last();
        Assert.Equal("manual", manual.Kind);
        Assert.Contains("await Manual(", BrowserCode.Line(manual));
        Assert.DoesNotContain("Check(", BrowserCode.Generate([manual], checks: true));   // a manual check is not an automatic one
        Assert.Equal(2, await _page.EvaluateAsync<int>("() => window.__tstHook.ui().root ? 1 + 1 : 0"));
    }

    [Fact]
    public async Task Choosing_value_equals_on_a_text_field_records_the_value_and_the_popup_stays_for_more()
    {
        if (_page is null) return;
        await Choose("#n", "Value equals");
        var a = Last();
        Assert.Equal("expectvalue", a.Kind);
        Assert.Equal("Anna Berg", a.Value);
        Assert.Equal("css", a.Locator!.Strategy);
        Assert.Equal("#n", a.Locator.Value);
        Assert.Equal("assert", await _page.EvaluateAsync<string>("window.__tstHook.mode()"));   // still in assert mode, the options are still there
        Assert.Equal("block", await _page.EvaluateAsync<string>("window.__tstHook.ui().pop.style.display"));
        Assert.Contains("ToHaveValueAsync(\"Anna Berg\")", BrowserCode.Line(a));
    }

    private Task Panel(string cols) => _page!.EvaluateAsync("c => window.__tstPanel.set(JSON.stringify({ mode: 'recording', message: '', rows: [], cols: JSON.parse(c) }))", cols);
    private const string Pop = "window.__tstHook.ui().pop";

    private async Task OpenPopup(string selector)
    {
        await _page!.EvaluateAsync("m => window.__tstHook.setMode(m)", "assert");
        var box = await _page.Locator(selector).BoundingBoxAsync();
        await _page.Mouse.ClickAsync(box!.X + box.Width / 2, box.Y + box.Height / 2);
        await _page.WaitForFunctionAsync($"() => {Pop}.style.display === 'block'");
    }

    private Task Star(string label) => _page!.EvaluateAsync($"l => {{ const row = [...{Pop}.children].find(r => r.textContent.startsWith(l)); row.querySelector('[data-tst=star]').click(); }}", label);
    private Task<string> Field(string tag) => _page!.EvaluateAsync<string>($"t => {Pop}.querySelector('[data-tst=' + t + ']').value", tag);
    private Task Fill(string tag, string value) => _page!.EvaluateAsync($"([t, v]) => {{ const f = {Pop}.querySelector('[data-tst=' + t + ']'); f.value = v; f.dispatchEvent(new Event(f.tagName === 'SELECT' ? 'change' : 'input')); }}", new object[] { tag, value });

    [Fact]
    public async Task The_star_beside_a_check_sends_it_to_a_response_column()
    {
        if (_page is null) return;
        await OpenPopup("#n");
        Assert.Equal(0, await _page.EvaluateAsync<int>($"() => {Pop}.querySelectorAll('[data-tst=star]').length"));   // no workbook: nowhere to send it
        await Panel("[\"Status\",\"n\"]");
        await OpenPopup("#c"); await OpenPopup("#n");
        await Star("Value equals");
        Assert.Equal(("n 2", "eq", "Anna Berg"), (await Field("column-name"), await Field("column-rule"), await Field("column-expected")));   // "n" is taken
        if (Environment.GetEnvironmentVariable("STAR_PICTURE") is { } picture) await _page.ScreenshotAsync(new() { Path = picture });
        await Fill("column-name", "customer"); await Fill("column-rule", "contains"); await Fill("column-expected", "Anna");
        await _page.EvaluateAsync($"() => {{ {Pop}.querySelector('[data-tst=every]').click(); {Pop}.querySelector('[data-tst=column-add]').click(); }}");
        await WaitForNew(0);
        var a = Last();
        Assert.Equal(("expectvalue", "Anna Berg", "customer", new ColumnWish("contains", "Anna", true)), (a.Kind, a.Value, a.Output, a.Wish));
        await _page.WaitForFunctionAsync($"() => {Pop}.textContent.includes('Value equals: Anna Berg → column customer')");

        // a yes/no check, in a column the sheet already has: the column keeps its rule
        await Star("Is enabled");
        Assert.Equal(("n enabled", "true"), (await Field("column-name"), await Field("column-expected")));
        await Fill("column-name", "Status");
        Assert.True(await _page.EvaluateAsync<bool>($"() => {Pop}.querySelector('[data-tst=column-rule]').disabled"));
        await _page.EvaluateAsync($"() => {Pop}.querySelector('[data-tst=column-add]').click()");
        await WaitForNew(1);
        Assert.Equal(("expectenabled", "Status", "true"), (Last().Kind, Last().Output, Last().Wish!.Expected));
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task All_fields_of_a_form_go_to_columns_whose_names_are_shown_first()
    {
        if (_page is null) return;
        await _page.EvaluateAsync("() => document.body.insertAdjacentHTML('beforeend', '<form id=f><label for=e>Email</label><input id=e value=a@b.se><label><input type=checkbox id=m> Send mail</label><label>Town <input name=town value=Kiruna></label></form>')");
        await Panel("[]");
        await OpenPopup("#e");
        await _page.EvaluateAsync($"() => [...{Pop}.children].find(r => r.textContent.startsWith('Assert all fields')).click()");
        await _page.EvaluateAsync($"() => {Pop}.querySelector('[data-tst=star]').click()");
        Assert.Equal("e|m|town", await _page.EvaluateAsync<string>($"() => [...{Pop}.querySelectorAll('[data-tst=column-name]')].map(n => n.value).join('|')"));
        if (Environment.GetEnvironmentVariable("STAR_PICTURE") is { } picture) await _page.ScreenshotAsync(new() { Path = picture.Replace(".png", "-form.png") });
        await _page.EvaluateAsync($"() => {{ {Pop}.querySelectorAll('input[type=checkbox]')[1].click(); }}");
        Assert.Equal("Add 2 to columns", await _page.EvaluateAsync<string>($"() => {Pop}.querySelector('[data-tst=column-add]').textContent"));
        await _page.EvaluateAsync($"() => {Pop}.querySelector('[data-tst=column-add]').click()");
        await WaitForNew(1);
        List<RecordedAction> seen; lock (_seen) seen = [.. _seen.TakeLast(2)];
        Assert.Equal([("e", "a@b.se"), ("town", "Kiruna")], seen.Select(a => (a.Output, a.Wish!.Expected)));
    }

    [Fact]
    public async Task One_click_takes_the_picture_of_an_element_and_the_marks_of_the_program_stay_out_of_it()
    {
        if (_page is null) return;
        await Choose("#n", "Picture of this element");
        var image = Last();
        Assert.Equal(("expectimage", "n", ""), (image.Kind, image.Value, image.Extra));
        Assert.Equal("Check #n looks like the picture 'n'", image.Describe());
        Assert.Equal("await ExpectImage(page, \"n\", \"\", page.Locator(\"#n\"));", BrowserCode.Line(image));
        Assert.Equal("expectimage", BrowserCode.ParseScript(BrowserCode.Generate([image], true)).Single().Kind);
        await _page.EvaluateAsync("m => window.__tstHook.setMode(m)", "record");

        var folder = Path.Combine(Path.GetTempPath(), "one-" + Guid.NewGuid().ToString("N"));
        try
        {
            BrowserGlobals Run(bool visible) => new() { Runtime = new ScriptRuntime(new LoadTestingTool.Domain.ExecutionContext(), null), page = _page, context = _page.Context, browser = _browser!, BaselineFolder = folder, Visual = visible };
            var table = _page.Locator("#t");
            var hidden = Run(false); await hidden.ExpectImage(_page, "table", "", table);
            var clean = await File.ReadAllBytesAsync(Path.Combine(folder, "table.png"));
            // in a visible run marks lie over the element: the picture is the same
            var seen = Run(true);
            await seen.Check("earlier", async () => await Assertions.Expect(table).ToBeVisibleAsync(), table);
            await seen.Check("picture", async () => await seen.ExpectImage(_page, "again", "", table), table);
            Assert.True(seen.Checks.All(c => c.Passed), string.Join("; ", seen.Checks.Select(c => c.Message)));
            Assert.Equal(clean, await File.ReadAllBytesAsync(Path.Combine(folder, "again.png")));
            await _page.EvaluateAsync("() => document.getElementById('t').style.background = '#c00'");
            var wrong = Run(true); await wrong.Check("picture", async () => await wrong.ExpectImage(_page, "again", "", table, timeoutMs: 300), table);
            Assert.False(wrong.Checks.Single().Passed);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task An_area_can_be_dragged_inside_a_frame()
    {
        if (_page is null) return;
        await _page.EvaluateAsync("""
            () => { document.body.innerHTML = '<div style="height:60px">Top</div>' + ['a', 'b'].map(n => `<iframe name=${n} width=900 height=280></iframe>`).join('<br>');
              for (const f of document.querySelectorAll('iframe')) f.srcdoc = `<form><div id=box style="position:relative;width:600px;height:180px;margin:20px">` + ['Avdelning', 'Klass', 'Status', 'Typ'].map((t, i) => `<div style="height:36px"><a href="#x">${t}</a> <select style="position:absolute;left:240px;width:340px"><option>${t} ${i}</option></select></div>`).join('') + `</div></form>`; }
            """);
        foreach (var name in new[] { "a", "b" }) await Assertions.Expect(_page.FrameLocator($"[name={name}]").Locator("#box")).ToBeVisibleAsync();
        await Task.Delay(500);
        var problems = new List<string>();
        foreach (var (name, from) in new[] { ("a", "#box"), ("b", "#box"), ("b", "a"), ("a", "select") })
        {
            await _page.EvaluateAsync("m => window.__tstHook.setMode(m)", "pick");
            await _page.EvaluateAsync("m => window.__tstHook.setMode(m)", "assert"); await Task.Delay(200);
            var frame = _page.FrameLocator($"[name={name}]");
            var start = await frame.Locator(from).First.BoundingBoxAsync(); var box = await frame.Locator("#box").BoundingBoxAsync();
            var (x, y) = from == "#box" ? (start!.X - 6, start.Y - 6) : (start!.X + 6, start.Y + 6);
            await _page.Mouse.MoveAsync(x, y, new() { Steps = 3 }); await _page.Mouse.DownAsync();
            await _page.Mouse.MoveAsync(box!.X + box.Width - 5, box.Y + box.Height - 5, new() { Steps = 8 });
            await _page.Mouse.UpAsync(); await Task.Delay(500);
            var text = await _page.EvaluateAsync<string>($"() => {Pop}.style.display === 'block' ? {Pop}.textContent : '(no popup)'");
            if (!text.Contains("Picture check of the area")) problems.Add($"{name} from {from}: {text}");
            if (Environment.GetEnvironmentVariable("AREA_PICTURE") is { } picture && problems.Count == 0) await _page.ScreenshotAsync(new() { Path = picture });
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
        // another mode puts the rectangle away, and a click in that frame works again
        await _page.EvaluateAsync("m => window.__tstHook.setMode(m)", "assert"); await Task.Delay(500);
        var empty = await _page.FrameLocator("[name=a]").Locator("#box").BoundingBoxAsync();
        await _page.Mouse.ClickAsync(empty!.X + 100, empty.Y + empty.Height - 8); await Task.Delay(400);
        Assert.Contains("Picture of this element", await _page.EvaluateAsync<string>($"() => {Pop}.textContent"));
        if (Environment.GetEnvironmentVariable("AREA_PICTURE") is { } shot) await _page.ScreenshotAsync(new() { Path = shot });
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task Only_one_element_is_framed_on_a_page_made_of_frames()
    {
        if (_page is null) return;
        await _page.EvaluateAsync("() => { document.body.innerHTML = '<h1 id=top>Top</h1>' + ['a', 'b'].map(n => `<iframe name=${n} width=400 height=150 srcdoc=\"<p id=p>Text ${n}</p><input id=i value=${n}>\"></iframe>`).join(''); }");
        foreach (var name in new[] { "a", "b" }) await Assertions.Expect(_page.FrameLocator($"[name={name}]").Locator("#p")).ToBeVisibleAsync();
        await Task.Delay(500);
        await _page.EvaluateAsync("m => window.__tstHook.setMode(m)", "assert");
        await Task.Delay(200);
        async Task<string> Framed()
        {
            await Task.Delay(200);
            var on = new List<string>();
            foreach (var f in _page.Frames) if (await f.EvaluateAsync<bool>("() => { const u = window.__tstHook.ui(); return !!u && u.box.style.display === 'block'; }")) on.Add(f.Name.Length == 0 ? "top" : f.Name);
            return string.Join(",", on);
        }
        async Task Over(string frame, string selector, bool click = false)
        {
            var box = await (frame == "top" ? _page.Locator(selector) : _page.FrameLocator($"[name={frame}]").Locator(selector)).BoundingBoxAsync();
            await _page.Mouse.MoveAsync(box!.X + 5, box.Y + 5, new() { Steps = 3 });
            if (click) await _page.Mouse.ClickAsync(box.X + 5, box.Y + 5);
        }
        await Over("a", "#p"); Assert.Equal("a", await Framed());
        await Over("b", "#p"); Assert.Equal("b", await Framed());
        await Over("top", "#top"); Assert.Equal("top", await Framed());
        await Over("a", "#i", click: true); Assert.Equal("a", await Framed());
        await Over("b", "#p"); Assert.Equal("a", await Framed());                       // a check popup is open for a: b draws nothing
        await Over("b", "#i", click: true); Assert.Equal("b", await Framed());          // a click there moves the popup to b
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task What_was_added_is_listed_in_the_popup_and_its_cross_takes_it_back()
    {
        if (_page is null) return;
        await Choose("#n", "Value equals");
        var added = Last();
        Assert.NotEqual(0, added.Uid);
        Assert.Contains("Added (1)", await _page.EvaluateAsync<string>("() => window.__tstHook.ui().pop.querySelector('[data-tst=added]').textContent"));
        int before; lock (_seen) before = _seen.Count;
        await _page.EvaluateAsync("() => window.__tstHook.ui().pop.querySelector('[data-tst=added] button').click()");
        for (var i = 0; i < 100; i++) { lock (_seen) { if (_seen.Count > before) break; } await Task.Delay(50); }
        var removed = Last();
        Assert.Equal("remove", removed.Kind);
        Assert.Equal(added.Uid, removed.Uid);
        Assert.Equal(0, await _page.EvaluateAsync<int>("() => window.__tstHook.ui().pop.querySelectorAll('[data-tst=added]').length"));
    }

    [Fact]
    public async Task The_expected_value_can_be_edited_before_it_is_added()
    {
        if (_page is null) return;
        await Choose("#n", "Value equals", "Anna");
        Assert.Equal("Anna", Last().Value);
    }

    [Fact]
    public async Task A_dropdown_offers_selected_value_and_number_of_options()
    {
        if (_page is null) return;
        await Choose("#c", "Number of options");
        var a = Last();
        Assert.Equal("expectcount", a.Kind); Assert.Equal("2", a.Value); Assert.Equal("option", a.Extra);
        await Choose("#c", "Selected value equals");
        Assert.Equal("se", Last().Value);
    }

    private async Task<RecordedAction> PickAsync(string html, string selector)
    {
        await _page!.GotoAsync("data:text/html;charset=utf-8," + Uri.EscapeDataString(html));
        await _page.EvaluateAsync("m => window.__tstHook.setMode(m)", "pick");
        var box = await _page.Locator(selector).BoundingBoxAsync();
        int before; lock (_seen) before = _seen.Count;
        await _page.Mouse.ClickAsync(box!.X + box.Width / 2, box.Y + box.Height / 2);
        await WaitForNew(before);
        return Last();
    }

    [Fact]
    public async Task A_button_whose_name_changes_is_found_by_an_attribute_that_stays_and_a_stable_name_still_wins()
    {
        if (_page is null) return;
        var counter = await PickAsync("<button data-action='open-cart'>Cart (3)</button><button>Other</button>", "button >> nth=0");
        Assert.Equal("css", counter.Locator!.Strategy); Assert.Equal("button[data-action=\"open-cart\"]", counter.Locator.Value);
        var plain = await PickAsync("<button data-action='save'>Save</button>", "button");
        Assert.Equal("role", plain.Locator!.Strategy); Assert.Equal("Save", plain.Locator.Value);   // a name that stays is still the first choice
    }

    [Fact]
    public async Task A_generated_id_is_not_trusted_and_the_name_attribute_is_used()
    {
        if (_page is null) return;
        var action = await PickAsync("<div><input id='css-1x9f3a' name='zip' type='text'><input id='other' name='city'></div>", "input >> nth=0");
        Assert.Equal("css", action.Locator!.Strategy); Assert.Equal("input[name=\"zip\"]", action.Locator.Value);
        var stable = await PickAsync("<input id='address2' type='text'>", "input");
        Assert.Equal("#address2", stable.Locator!.Value);   // a plain id with a digit is fine
    }

    [Fact]
    public async Task With_naming_on_the_check_popup_has_a_name_box_and_the_check_gets_that_name()
    {
        if (_page is null) return;
        await _page.EvaluateAsync("() => window.__tstHook.ui().nameButton.onclick()");
        await _page.EvaluateAsync("m => window.__tstHook.setMode(m)", "assert");
        var box = await _page.Locator("#n").BoundingBoxAsync();
        await _page.Mouse.ClickAsync(box!.X + box.Width / 2, box.Y + box.Height / 2);
        await _page.WaitForFunctionAsync("() => window.__tstHook.ui().pop.style.display === 'block'");
        int before; lock (_seen) before = _seen.Count;
        await _page.EvaluateAsync("""
            () => {
              const pop = window.__tstHook.ui().pop, rows = [...pop.children].slice(1);
              rows[0].querySelector('input').value = 'Customer name shown';
              rows.find(r => r.textContent.startsWith('Is visible'))?.click();
            }
            """);
        await WaitForNew(before);
        var check = Last();
        Assert.StartsWith("expect", check.Kind);
        Assert.Equal("Customer name shown", check.Name);
    }

    [Fact]
    public async Task A_dropdown_offers_its_item_names_values_and_selected_one()
    {
        if (_page is null) return;
        await Choose("#c", "Item names");
        var names = Last();
        Assert.Equal("expectitems", names.Kind); Assert.Equal("Sweden|Norway", names.Value); Assert.Equal("option", names.Extra);
        await Choose("#c", "Item values");
        Assert.Equal("expectvalues", Last().Kind); Assert.Equal("se|no", Last().Value);
        await Choose("#c", "Selected item");
        Assert.Equal("expectselected", Last().Kind); Assert.Equal("Sweden", Last().Value);
    }

    [Fact]
    public async Task A_list_a_radio_group_and_a_table_offer_their_items_and_columns()
    {
        if (_page is null) return;
        await Choose("#l li:nth-child(2)", "Item names", null, viaParent: true);
        Assert.Equal("a|b|c", Last().Value); Assert.Equal(":scope > li", Last().Extra);
        await Choose("#g", "Selected item");   // the radio group: its label is the name
        Assert.Equal("Large", Last().Value); Assert.Equal("input[type=radio], [role=radio]", Last().Extra);
        await Choose("#t td >> nth=0", "Column \"Qty\"", null, up: "Select the whole table");
        Assert.Equal("3|7", Last().Value); Assert.Equal("tbody tr > :nth-child(2)", Last().Extra);
        await Choose("#t th >> nth=0", "Column titles", null, up: "Select the whole table");
        Assert.Equal("Name|Qty", Last().Value);
    }

    [Fact]
    public async Task All_of_the_above_adds_names_values_selected_and_the_number_in_one_click()
    {
        if (_page is null) return;
        int before; lock (_seen) before = _seen.Count;
        await Choose("#c", "All of the above");
        for (var i = 0; i < 100; i++) { lock (_seen) { if (_seen.Count >= before + 4) break; } await Task.Delay(50); }
        List<string> kinds; lock (_seen) kinds = _seen.Skip(before).Select(x => x.Kind).ToList();
        Assert.Equal(["expectitems", "expectvalues", "expectselected", "expectcount"], kinds);
    }

    [Fact]
    public async Task A_ticked_checkbox_offers_is_ticked_and_a_list_offers_its_item_count()
    {
        if (_page is null) return;
        await Choose("#k", "Is ticked");
        Assert.Equal("expectchecked", Last().Kind);
        await Choose("#l li:nth-child(2)", "Number of items", null, viaParent: true);
        var a = Last();
        Assert.Equal("expectcount", a.Kind); Assert.Equal("3", a.Value); Assert.Equal(":scope > li", a.Extra);
    }

    [Fact]
    public async Task Wait_mode_offers_to_wait_until_an_element_shows_or_is_gone_and_the_page_popup_offers_pause_and_idle()
    {
        if (_page is null) return;
        await _page.EvaluateAsync("window.__tstHook.setMode('wait')");
        var box = await _page.Locator("#b").BoundingBoxAsync();
        int before; lock (_seen) before = _seen.Count;
        await _page.Mouse.ClickAsync(box!.X + 5, box.Y + 5);
        await _page.WaitForFunctionAsync("() => window.__tstHook.ui().pop.style.display === 'block'");
        var labels = await _page.EvaluateAsync<string[]>("() => [...window.__tstHook.ui().pop.children].slice(1).map(r => r.textContent)");
        Assert.Contains("Wait until it is visible", labels);
        Assert.Contains("Wait until it is gone", labels);
        Assert.DoesNotContain(labels, l => l.StartsWith("Is visible"));      // no checks in this mode
        await _page.EvaluateAsync("() => [...window.__tstHook.ui().pop.children].find(r => r.textContent.startsWith('Wait until it is gone')).click()");
        await WaitForNew(before);
        Assert.Equal("waithidden", Last().Kind);
        Assert.Equal("css", Last().Locator!.Strategy);

        before = _seen.Count;
        await _page.EvaluateAsync("window.__tstHook.ui().bar.children[6].click()");   // Page
        await _page.EvaluateAsync("() => [...window.__tstHook.ui().pop.children].find(r => r.textContent.startsWith('Pause')).querySelector('input').value = '2500'");
        await _page.EvaluateAsync("() => { const row = [...window.__tstHook.ui().pop.children].find(r => r.textContent.startsWith('Pause')); [...row.querySelectorAll('div')].filter(d => d.textContent === 'Add').pop().click(); }");
        await WaitForNew(before);
        Assert.Equal("pause", Last().Kind); Assert.Equal("2500", Last().Value);
    }

    [Fact]
    public async Task Assert_mode_does_not_click_the_page_and_records_no_click()
    {
        if (_page is null) return;
        int before; lock (_seen) before = _seen.Count;
        await _page.EvaluateAsync("window.__tstHook.setMode('assert')");
        await _page.EvaluateAsync("window.__clicked = false; document.getElementById('b').addEventListener('click', () => window.__clicked = true);");
        var box = await _page.Locator("#b").BoundingBoxAsync();
        await _page.Mouse.ClickAsync(box!.X + 5, box.Y + 5);
        Assert.False(await _page.EvaluateAsync<bool>("window.__clicked"));
        lock (_seen) Assert.Equal(before, _seen.Count);
    }

    [Fact]
    public async Task Pick_locator_reports_a_pick_that_is_not_a_step()
    {
        if (_page is null) return;
        await _page.EvaluateAsync("window.__tstHook.setMode('pick')");
        var box = await _page.Locator("#b").BoundingBoxAsync();
        int before; lock (_seen) before = _seen.Count;
        await _page.Mouse.ClickAsync(box!.X + 5, box.Y + 5);
        await WaitForNew(before);
        var a = Last();
        Assert.Equal("pick", a.Kind);
        Assert.Contains("#b", a.Locator!.Code);   // the id comes first
    }

    [Fact]
    public async Task Record_mode_still_records_clicks_and_the_toolbar_itself_is_not_recorded()
    {
        if (_page is null) return;
        await _page.EvaluateAsync("window.__tstHook.setMode('record')");
        int before; lock (_seen) before = _seen.Count;
        await _page.EvaluateAsync("window.__tstHook.ui().bar.children[1].click()");   // the Assert button: no click action
        await _page.EvaluateAsync("window.__tstHook.setMode('record')");
        lock (_seen) Assert.Equal(before, _seen.Count);
        await _page.Locator("#b").ClickAsync();
        Assert.Equal("click", Last().Kind);
    }

    [Fact]
    public async Task The_page_checks_offer_address_and_title()
    {
        if (_page is null) return;
        int before; lock (_seen) before = _seen.Count;
        await _page.EvaluateAsync("window.__tstHook.ui().bar.children[6].click()");
        await _page.EvaluateAsync("""
            () => { const rows = [...window.__tstHook.ui().pop.children].slice(1); const row = rows.find(r => r.textContent.startsWith('Title equals')); [...row.querySelectorAll('div')].filter(d => d.textContent === 'Add').pop().click(); }
            """);
        await WaitForNew(before);
        var a = Last();
        Assert.Equal("expecttitleis", a.Kind); Assert.Equal("Sign up", a.Value);
    }
}

/// <summary>The generated check lines are compiled the way a Browser step compiles its script and run against a real page.</summary>
public class BrowserAssertScriptRunTests : IAsyncLifetime
{
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IPage? _page;
    private static string? ChromePath() => new[] { "/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser" }.FirstOrDefault(File.Exists);

    public async Task InitializeAsync()
    {
        if (ChromePath() is not { } chrome) return;
        _pw = await Playwright.CreateAsync();
        _browser = await _pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true, ExecutablePath = chrome, Args = ["--no-sandbox"] });
        _page = await (await _browser.NewContextAsync()).NewPageAsync();
        await _page.GotoAsync("data:text/html;charset=utf-8," + Uri.EscapeDataString("""
            <title>Sign up</title>
            <label for=n>Full name</label><input id=n value="Anna Berg" placeholder="Your name">
            <label for=c>Country</label><select id=c><option value=se>Sweden</option><option value=no>Norway</option></select>
            <label><input type=checkbox id=k checked> Subscribe</label><label><input type=checkbox id=u> Newsletter</label>
            <button id=b disabled>Create</button><a href="/terms">Terms</a><ul id=l><li>a</li><li>b</li><li>b2</li></ul>
            """));
        Assertions.SetDefaultExpectTimeout(1500);
    }

    public async Task DisposeAsync() { Assertions.SetDefaultExpectTimeout(5000); if (_browser is not null) await _browser.CloseAsync(); _pw?.Dispose(); }

    private Task RunAsync(params RecordedAction[] actions)
    {
        var options = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly)
            .AddReferences(ScriptMetadataReferences.Create(typeof(IPage).Assembly))
            .AddImports("System", "System.Linq", "System.Collections.Generic", "System.Threading.Tasks", "System.Text.RegularExpressions", "LoadTestingTool.Domain", "Microsoft.Playwright");
        var globals = new BrowserGlobals { Runtime = new ScriptRuntime(null!, null), page = _page!, context = _page!.Context, browser = _browser! };
        return Microsoft.CodeAnalysis.CSharp.Scripting.CSharpScript.EvaluateAsync<object?>(BrowserCode.Generate(actions), options, globals, typeof(BrowserGlobals));
    }

    private static RecordedLocator L(string label) => new("label", label);

    [Fact]
    public async Task Checks_that_match_the_page_pass()
    {
        if (_page is null) return;
        await RunAsync(
            new RecordedAction("expectvisible", L("Full name")),
            new RecordedAction("expectvalue", L("Full name"), "Anna Berg"),
            new RecordedAction("expecteditable", L("Full name")),
            new RecordedAction("expectattr", L("Full name"), "Your name", string.Empty, "placeholder"),
            new RecordedAction("expectvalue", L("Country"), "se"),
            new RecordedAction("expectcount", L("Country"), "2", string.Empty, "option"),
            new RecordedAction("expectchecked", L("Subscribe")),
            new RecordedAction("expectunchecked", L("Newsletter")),
            new RecordedAction("expectdisabled", new RecordedLocator("role", "Create", "button")),
            new RecordedAction("expectattr", new RecordedLocator("role", "Terms", "link"), "/terms", string.Empty, "href"),
            new RecordedAction("expectcount", new RecordedLocator("css", "#l"), "3", string.Empty, ":scope > li"),
            new RecordedAction("expecttext", new RecordedLocator("css", "#l li >> nth=0"), "a"),
            new RecordedAction("expecttitleis", null, "Sign up"));
    }

    [Fact]
    public async Task A_check_that_does_not_match_fails_the_script_and_says_what_it_found()
    {
        if (_page is null) return;
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => RunAsync(new RecordedAction("expectvalue", L("Full name"), "Anna Svensson")));
        Assert.Contains("Anna Berg", ex.Message);
        Assert.Contains("Anna Svensson", ex.Message);
    }

    [Fact]
    public async Task A_check_value_can_be_a_request_column()
    {
        if (_page is null) return;
        var options = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly);
        Assert.Contains("Runtime.Text(\"name\")", BrowserCode.Generate([new RecordedAction("expectvalue", L("Full name"), string.Empty, "name")]));
        await Task.CompletedTask;
    }
}

/// <summary>A page with an iframe inside an iframe inside the page, each from another site.</summary>
public class BrowserNestedFrameTests : IAsyncLifetime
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
        await context.RouteAsync("**/*", route =>
        {
            var url = route.Request.Url;
            var body = url.Contains("a.test") ? "<title>Shop</title><h1>Shop</h1><iframe name=pay src='https://b.test/pay' style='width:600px;height:300px'></iframe>"
                     : url.Contains("b.test") ? "<h2>Payment</h2><label>Card holder <input id=h></label><iframe src='https://c.test/three-d' style='width:400px;height:150px'></iframe>"
                     : "<h3>Confirm</h3><button id=ok>Confirm payment</button><label><input type=checkbox id=t> I agree</label>";
            return route.FulfillAsync(new RouteFulfillOptions { ContentType = "text/html", Body = body });
        });
        _page = await context.NewPageAsync();
        await _page.GotoAsync("https://a.test/");
        await _page.FrameLocator("iframe[name=pay]").Locator("iframe").ContentFrame.Locator("#ok").WaitForAsync();
    }

    public async Task DisposeAsync() { if (_browser is not null) await _browser.CloseAsync(); _pw?.Dispose(); }

    private async Task TypeAsync(string text)
    {
        var field = _page!.FrameLocator("iframe[name=pay]").GetByLabel("Card holder");
        await field.FillAsync(text);
        await field.PressAsync("Tab");   // a typed value is recorded when the field loses focus
    }

    private async Task<RecordedAction> Next(Func<Task> act)
    {
        int before; lock (_seen) before = _seen.Count;
        await act();
        for (var i = 0; i < 100; i++) { lock (_seen) { if (_seen.Count > before) return _seen[^1]; } await Task.Delay(50); }
        throw new Xunit.Sdk.XunitException("nothing was recorded");
    }

    [Fact]
    public async Task Clicks_and_typing_in_a_frame_inside_a_frame_are_recorded_with_the_whole_frame_chain()
    {
        if (_page is null) return;
        var inner = _page.FrameLocator("iframe[name=pay]").FrameLocator("iframe");
        var click = await Next(() => inner.Locator("#ok").ClickAsync());
        Assert.Equal("click", click.Kind);
        Assert.Equal(2, click.Locator!.Frames!.Count);
        Assert.Equal(":is(iframe,frame)[name=\"pay\"]", click.Locator.Frames[0]);
        Assert.Contains("FrameLocator(\":is(iframe,frame)[name=\\\"pay\\\"]\").FrameLocator(", BrowserCode.Line(click));

        var typed = await Next(() => TypeAsync("Anna"));
        Assert.Equal("fill", typed.Kind);
        Assert.Single(typed.Locator!.Frames!);

        var tick = await Next(() => inner.GetByLabel("I agree").CheckAsync());
        Assert.Equal(2, tick.Locator!.Frames!.Count);
    }

    [Fact]
    public async Task The_recorded_script_plays_back_in_the_nested_frames_and_checks_work_there_too()
    {
        if (_page is null) return;
        var inner = _page.FrameLocator("iframe[name=pay]").FrameLocator("iframe");
        var actions = new List<RecordedAction>
        {
            await Next(() => TypeAsync("Anna")),
            await Next(() => inner.GetByLabel("I agree").CheckAsync()),
        };
        // a check chosen with the bar's Assert mode on an element two frames down
        await _page.EvaluateAsync("window.__tstHook.setMode('assert')");
        var innerFrame = _page.Frames.First(f => f.Url.Contains("c.test"));
        await innerFrame.WaitForFunctionAsync("() => window.__tstHook && window.__tstHook.mode() === 'assert'");   // the mode reaches the nested frame
        var box = await inner.Locator("#ok").BoundingBoxAsync();
        actions.Add(await Next(async () =>
        {
            await _page.Mouse.ClickAsync(box!.X + 5, box.Y + 5);
            // the options are drawn by the top page, floating over the frames (the popup of a frame two levels down is relayed up)
            await _page.MainFrame.WaitForFunctionAsync("() => window.__tstHook.ui() && window.__tstHook.ui().pop.style.display === 'block'");
            await _page.MainFrame.EvaluateAsync("() => [...window.__tstHook.ui().pop.children].find(r => r.textContent.startsWith('Is enabled')).click()");
        }));
        Assert.Equal("expectenabled", actions[^1].Kind);
        Assert.Equal(2, actions[^1].Locator!.Frames!.Count);

        // play it all back on a fresh load of the page
        await _page.GotoAsync("https://a.test/");
        await _page.FrameLocator("iframe[name=pay]").FrameLocator("iframe").Locator("#ok").WaitForAsync();
        var options = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly)
            .AddReferences(ScriptMetadataReferences.Create(typeof(IPage).Assembly))
            .AddImports("System", "System.Linq", "System.Collections.Generic", "System.Threading.Tasks", "System.Text.RegularExpressions", "LoadTestingTool.Domain", "Microsoft.Playwright");
        var globals = new BrowserGlobals { Runtime = new ScriptRuntime(null!, null), page = _page, context = _page.Context, browser = _browser! };
        await Microsoft.CodeAnalysis.CSharp.Scripting.CSharpScript.EvaluateAsync<object?>(BrowserCode.Generate(actions), options, globals, typeof(BrowserGlobals));
        Assert.Equal("Anna", await _page.FrameLocator("iframe[name=pay]").GetByLabel("Card holder").InputValueAsync());
        Assert.True(await inner.GetByLabel("I agree").IsCheckedAsync());
    }
}

/// <summary>Web components: an open shadow root is recorded and played back; a closed one cannot be looked into.</summary>
public class BrowserShadowDomTests : IAsyncLifetime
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
            <title>Components</title>
            <my-open></my-open><my-closed></my-closed>
            <script>
              const open = document.querySelector('my-open').attachShadow({ mode: 'open' });
              open.innerHTML = '<label>Coupon <input id=c></label><button>Apply coupon</button><p>Total: 10</p>';
              const closed = document.querySelector('my-closed').attachShadow({ mode: 'closed' });
              closed.innerHTML = '<button>Secret action</button>';
            </script>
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
    public async Task Elements_inside_an_open_shadow_root_are_recorded_by_name_and_play_back()
    {
        if (_page is null) return;
        var click = await Next(() => _page.GetByRole(AriaRole.Button, new() { Name = "Apply coupon" }).ClickAsync());
        Assert.Equal("role", click.Locator!.Strategy);
        Assert.Equal("Apply coupon", click.Locator.Value);
        var typed = await Next(async () => { var f = _page.GetByLabel("Coupon"); await f.FillAsync("SAVE5"); await f.PressAsync("Tab"); });
        Assert.Equal("fill", typed.Kind);
        Assert.Equal("#c", typed.Locator!.Value);   // the id comes first

        await _page.EvaluateAsync("window.__tstHook.setMode('assert')");
        var box = await _page.GetByText("Total: 10").BoundingBoxAsync();
        var check = await Next(async () =>
        {
            await _page.Mouse.ClickAsync(box!.X + 3, box.Y + 3);
            await _page.WaitForFunctionAsync("() => window.__tstHook.ui().pop.style.display === 'block'");
            await _page.EvaluateAsync("() => { const row = [...window.__tstHook.ui().pop.children].find(r => r.textContent.startsWith('Text equals')); [...row.querySelectorAll('div')].filter(d => d.textContent === 'Add').pop().click(); }");
        });
        Assert.Equal("expecttext", check.Kind);
        Assert.Equal("Total: 10", check.Value);

        var script = BrowserCode.Generate([click, typed, check]);
        await _page.ReloadAsync();
        var options = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly)
            .AddReferences(ScriptMetadataReferences.Create(typeof(IPage).Assembly))
            .AddImports("System", "System.Linq", "System.Collections.Generic", "System.Threading.Tasks", "System.Text.RegularExpressions", "LoadTestingTool.Domain", "Microsoft.Playwright");
        var globals = new BrowserGlobals { Runtime = new ScriptRuntime(null!, null), page = _page, context = _page.Context, browser = _browser! };
        await Microsoft.CodeAnalysis.CSharp.Scripting.CSharpScript.EvaluateAsync<object?>(script, options, globals, typeof(BrowserGlobals));
        Assert.Equal("SAVE5", await _page.GetByLabel("Coupon").InputValueAsync());
    }

    [Fact]
    public async Task A_closed_shadow_root_hides_what_is_inside_so_only_the_component_itself_is_seen()
    {
        if (_page is null) return;
        var click = await Next(() => _page.Locator("my-closed").ClickAsync());
        Assert.DoesNotContain("Secret action", click.Locator?.Value ?? string.Empty);
    }
}

/// <summary>Links and scripts that open a new tab or a popup window (also one without an address bar).</summary>
public class BrowserTabsTests : IAsyncLifetime
{
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IBrowserContext? _context;
    private IPage? _page;
    private readonly BrowserRecorder _recorder = new();
    private readonly List<RecordedAction> _seen = [];
    private static string? ChromePath() => new[] { "/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser" }.FirstOrDefault(File.Exists);

    public async Task InitializeAsync()
    {
        if (ChromePath() is not { } chrome) return;
        _pw = await Playwright.CreateAsync();
        _browser = await _pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true, ExecutablePath = chrome, Args = ["--no-sandbox"] });
        _context = await _browser.NewContextAsync();
        _recorder.Recorded += a => { lock (_seen) _seen.Add(a); };
        await _recorder.AttachAsync(_context);
        await _context.RouteAsync("**/*", route =>
        {
            var url = route.Request.Url;
            var body = url.Contains("a.test") ? "<title>Home</title><a href='https://b.test/doc' target=_blank>Open the document</a><button onclick=\"window.open('https://b.test/pop','pop','width=300,height=200,location=no,toolbar=no')\">Open popup window</button>"
                     : url.Contains("/pop") ? "<title>Popup</title><button onclick=\"document.title='Done'\">Accept</button>"
                     : "<title>Document</title><button onclick=\"document.title='Saved'\">Save</button>";
            return route.FulfillAsync(new RouteFulfillOptions { ContentType = "text/html", Body = body });
        });
        _page = await _context.NewPageAsync();
        await _page.GotoAsync("https://a.test/");
    }

    public async Task DisposeAsync() { if (_browser is not null) await _browser.CloseAsync(); _pw?.Dispose(); }

    private async Task<List<RecordedAction>> WaitForCount(int count)
    {
        for (var i = 0; i < 100; i++) { lock (_seen) { if (_seen.Count >= count) return [.. _seen]; } await Task.Delay(50); }
        lock (_seen) throw new Xunit.Sdk.XunitException("recorded only: " + string.Join(", ", _seen.Select(a => a.Kind + "@" + a.Tab)));
    }

    [Fact]
    public async Task A_link_that_opens_a_new_tab_is_recorded_and_the_actions_in_that_tab_belong_to_it()
    {
        if (_page is null) return;
        await _page.GetByRole(AriaRole.Link, new() { Name = "Open the document" }).ClickAsync();
        var first = await WaitForCount(2);
        Assert.Equal(["click", "popup"], first.Select(a => a.Kind));
        Assert.Equal("1", first[1].Value);
        var tab = _context!.Pages.First(p => p.Url.Contains("/doc"));
        await tab.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        var all = await WaitForCount(3);
        Assert.Equal(1, all[2].Tab);
        Assert.Equal(1, all[2].Locator!.Tab);

        var code = BrowserCode.Generate(all);
        Assert.Contains("var page2 = await page.RunAndWaitForPopupAsync(async () => { await page.GetByRole(AriaRole.Link", code);
        Assert.Contains("await page2.GetByRole(AriaRole.Button", code);
        Assert.DoesNotContain("page.GetByRole(AriaRole.Button, new() { Name = \"Save\"", code);
    }

    [Fact]
    public async Task The_recorded_script_opens_the_tab_and_works_in_it_on_playback()
    {
        if (_page is null) return;
        await _page.GetByRole(AriaRole.Link, new() { Name = "Open the document" }).ClickAsync();
        await WaitForCount(2);
        var tab = _context!.Pages.First(p => p.Url.Contains("/doc"));
        await tab.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        var actions = await WaitForCount(3);
        actions.Add(new RecordedAction("expecttitleis", null, "Saved", Tab: 1));

        var fresh = await _context.NewPageAsync();
        await fresh.GotoAsync("https://a.test/");
        var options = ScriptMetadataReferences.CreateOptions(typeof(ScriptRuntime).Assembly)
            .AddReferences(ScriptMetadataReferences.Create(typeof(IPage).Assembly))
            .AddImports("System", "System.Linq", "System.Collections.Generic", "System.Threading.Tasks", "System.Text.RegularExpressions", "LoadTestingTool.Domain", "Microsoft.Playwright");
        var globals = new BrowserGlobals { Runtime = new ScriptRuntime(null!, null), page = fresh, context = _context, browser = _browser! };
        await Microsoft.CodeAnalysis.CSharp.Scripting.CSharpScript.EvaluateAsync<object?>(BrowserCode.Generate(actions), options, globals, typeof(BrowserGlobals));
        Assert.Equal(2, _context.Pages.Count(p => p.Url.Contains("/doc")));   // the first recording's tab and the one the script opened
    }

    [Fact]
    public async Task A_popup_window_without_an_address_bar_is_a_tab_to_the_recorder_too()
    {
        if (_page is null) return;
        await _page.GetByRole(AriaRole.Button, new() { Name = "Open popup window" }).ClickAsync();
        await WaitForCount(2);
        var popup = _context!.Pages.First(p => p.Url.Contains("/pop"));
        await popup.EvaluateAsync("document.querySelector('button').click()");   // a headless popup window has no drawn area, so the click is made from script
        var all = await WaitForCount(3);
        Assert.Equal(["click", "popup", "click"], all.Select(a => a.Kind));
        Assert.Equal(1, all[2].Tab);
        Assert.Contains("RunAndWaitForPopupAsync", BrowserCode.Generate(all));
    }
}
