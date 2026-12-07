using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

/// <summary>A node editor: connection points are dragged to each other to draw a line, a node is dragged to a new place. The recorder records each drag as one action and the script does it again.</summary>
public class DragRecordingTests : IAsyncLifetime
{
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IPage? _page;
    private BrowserRecorder? _recorder;
    private readonly List<RecordedAction> _actions = [];
    private readonly List<string> _log = [];
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    // two nodes with a connection point each, drawn on a canvas; a line is made when a point is released over another point (mouse events only, as the editors do)
    private const string Editor = """
        <style>body{margin:0} #canvas{position:relative;width:700px;height:420px;background:#f3f3f3} .node{position:absolute;width:140px;height:60px;background:#fff;border:1px solid #888;border-radius:8px;left:60px}
        .handle{position:absolute;right:-8px;top:22px;width:14px;height:14px;border-radius:50%;background:#999} .in{left:-8px;right:auto} svg{position:absolute;left:0;top:0;width:700px;height:420px;pointer-events:none}</style>
        <div id=canvas data-testid=canvas><svg id=lines></svg>
        <div class=node id=n1 data-id=start style="top:40px">Start<div class=handle data-handleid=out></div></div>
        <div class=node id=n2 data-id=message style="top:260px;left:300px">Message<div class="handle in" data-handleid=in></div></div></div>
        <script>
        let from = null, moving = null, off = null;
        document.addEventListener('mousedown', e => { if (e.target.classList.contains('handle')) from = e.target; else if (e.target.classList.contains('node')) { moving = e.target; const r = e.target.getBoundingClientRect(); off = [e.clientX - r.left, e.clientY - r.top]; } });
        document.addEventListener('mousemove', e => { if (moving) { const c = document.getElementById('canvas').getBoundingClientRect(); moving.style.left = (e.clientX - c.left - off[0]) + 'px'; moving.style.top = (e.clientY - c.top - off[1]) + 'px'; } });
        document.addEventListener('mouseup', e => {
          if (from && e.target.classList.contains('handle') && e.target !== from) {
            const a = from.getBoundingClientRect(), b = e.target.getBoundingClientRect();
            document.getElementById('lines').insertAdjacentHTML('beforeend', `<line x1="${a.x}" y1="${a.y}" x2="${b.x}" y2="${b.y}" stroke="black"/>`);
          }
          from = null; moving = null;
        });
        </script>
        """;

    public async Task InitializeAsync()
    {
        if (!HasChrome) return;
        _pw = await Playwright.CreateAsync();
        _browser = await _pw.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true, Args = ["--no-sandbox"] });
        var context = await _browser.NewContextAsync();
        _recorder = new BrowserRecorder();
        _recorder.Recorded += a => { lock (_actions) _actions.Add(a); };
        await _recorder.AttachAsync(context);
        _page = await context.NewPageAsync();
        _page.PageError += (_, m) => _log.Add("ERR " + m); _page.Console += (_, m) => _log.Add("JS " + m.Text);
        await _page.GotoAsync("data:text/html;charset=utf-8," + Uri.EscapeDataString(Editor));
        await _page.WaitForFunctionAsync("() => !!window.__tstHook && !!window.__tstHook.ui()");
    }

    public async Task DisposeAsync() { if (_recorder is not null) await _recorder.DisposeAsync(); if (_browser is not null) await _browser.CloseAsync(); _pw?.Dispose(); }

    private async Task<(float X, float Y)> CenterAsync(string selector) { var b = await _page!.Locator(selector).BoundingBoxAsync(); return ((float)(b!.X + b.Width / 2), (float)(b.Y + b.Height / 2)); }

    private async Task DragByHandAsync(string from, string to, int steps = 12)
    {
        var a = await CenterAsync(from); var b = await CenterAsync(to);
        await _page!.Mouse.MoveAsync(a.X, a.Y); await _page.Mouse.DownAsync();
        await _page.Mouse.MoveAsync(b.X, b.Y, new() { Steps = steps }); await _page.Mouse.UpAsync();
    }

    private async Task<RecordedAction> WaitDragAsync(int count)
    {
        for (var i = 0; i < 100; i++) { lock (_actions) { var drags = _actions.Where(a => a.Kind == "drag").ToList(); if (drags.Count >= count) return drags[count - 1]; } await Task.Delay(50); }
        throw new Xunit.Sdk.XunitException("no drag was recorded; log: " + string.Join(" | ", _log) + "; got: " + string.Join(", ", _actions.Select(a => a.Kind)));
    }

    [Fact]
    public async Task A_line_drawn_from_one_connection_point_to_another_is_one_drag_action_that_draws_it_again()
    {
        if (_page is null) return;
        await DragByHandAsync("[data-handleid=out]", "[data-handleid=in]");
        var drag = await WaitDragAsync(1);
        Assert.Equal(1, await _page.Locator("line").CountAsync());
        Assert.Contains("handleid", drag.Locator!.Value + drag.Choices?.FirstOrDefault()?.Locator.Value, StringComparison.OrdinalIgnoreCase);   // found by the attribute the editor gives its points
        Assert.NotNull(drag.To);
        lock (_actions) Assert.DoesNotContain(_actions, a => a.Kind == "click");   // the mouse-up is no click
        var line = BrowserCode.Line(drag);
        Assert.StartsWith("await Drag(", line);
        Assert.Contains("Drag", drag.Describe());
        // the recorded line does it again on a fresh page
        var result = await new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "Drag", StepType = StepType.Browser, StepConfig = "{\"Channel\":\"chrome\"}" },
            Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), CancellationToken = CancellationToken.None,
            TemplateText = "await page.GotoAsync(\"data:text/html;charset=utf-8,\" + Uri.EscapeDataString(" + BrowserCode.Literal(Editor) + "));\n" + line + "\nreturn await page.Locator(\"line\").CountAsync();"
        });
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal("1", result.ResponseText);
    }

    [Fact]
    public async Task A_node_dragged_to_a_new_place_is_one_drag_to_the_canvas_and_not_also_a_click()
    {
        if (_page is null) return;
        await _page.Mouse.MoveAsync(100, 70); await _page.Mouse.DownAsync();
        await _page.Mouse.MoveAsync(400, 200, new() { Steps = 10 }); await _page.Mouse.UpAsync();
        var drag = await WaitDragAsync(1);
        await Task.Delay(400);
        lock (_actions) Assert.DoesNotContain(_actions, a => a.Kind == "click");
        Assert.NotNull(drag.To);
        var parts = drag.Value.Split(',');
        Assert.Equal(4, parts.Length);   // where in the node it was taken, where in the target it was dropped
    }

    [Fact]
    public async Task A_drag_of_selected_text_or_a_plain_click_is_not_a_drag()
    {
        if (_page is null) return;
        var b = await _page.Locator("#n2").BoundingBoxAsync();
        await _page.Mouse.ClickAsync((float)(b!.X + 40), (float)(b.Y + 20));
        await Task.Delay(400);
        lock (_actions) { Assert.DoesNotContain(_actions, a => a.Kind == "drag"); Assert.Contains(_actions, a => a.Kind == "click"); }
    }

    [Fact]
    public void A_drag_reads_in_plain_words_and_keeps_its_spots_in_the_line()
    {
        var action = new RecordedAction("drag", new RecordedLocator("css", "#a"), "0.25,0.5,1,0", To: new RecordedLocator("role", "Message", "button"));
        Assert.Equal("Drag #a to button 'Message'", action.Describe());
        Assert.Equal("await Drag(page.Locator(\"#a\"), " + action.To!.Code + ", 0.25, 0.5, 1, 0);", BrowserCode.Line(action));
        Assert.Contains("await Task.Delay(300);", BrowserCode.Generate([action with { PauseMs = 300 }]));
    }
}
