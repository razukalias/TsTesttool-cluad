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

    // a flow editor with several nodes whose connection points look alike (React Flow style: data-nodeid + data-handleid); the editor puts the node it touches last in the page
    private static string Flow(bool reverse)
    {
        var nodes = new[] { ("a", 40), ("b", 160), ("c", 280) };
        if (reverse) Array.Reverse(nodes);
        var html = string.Concat(nodes.Select(n => $"<div class=node data-id={n.Item1} style=\"top:{n.Item2}px\">{n.Item1}<div class=handle data-nodeid={n.Item1} data-handleid=out data-handlepos=right></div><div class='handle in' data-nodeid={n.Item1} data-handleid=in data-handlepos=left></div></div>"));
        return """
            <style>body{margin:0} #canvas{position:relative;width:900px;height:600px;background:#f3f3f3} .node{position:absolute;width:140px;height:60px;background:#fff;border:1px solid #888;left:60px}
            .handle{position:absolute;right:-8px;top:22px;width:14px;height:14px;border-radius:50%;background:#999} .in{left:-8px;right:auto}</style>
            <div id=canvas class=pane>
            """ + html + """
            </div><div id=lines></div>
            <script>
            let from = null;
            document.addEventListener('mousedown', e => { if (e.target.classList.contains('handle')) from = e.target; const n = e.target.closest('.node'); if (n) n.parentElement.appendChild(n); });
            document.addEventListener('mouseup', e => {
              if (from && e.target.classList.contains('handle') && e.target !== from) document.getElementById('lines').insertAdjacentHTML('beforeend', `<i data-from="${from.dataset.nodeid}" data-to="${e.target.dataset.nodeid}" data-end="${e.target.dataset.handleid}"></i>`);
              else if (from && e.target.id === 'canvas') document.getElementById('lines').insertAdjacentHTML('beforeend', `<i data-from="${from.dataset.nodeid}" data-drop="${Math.round(e.clientX)},${Math.round(e.clientY)}"></i>`);
              from = null;
            });
            </script>
            """;
    }

    private async Task LoadFlowAsync(bool reverse)
    {
        await _page!.GotoAsync("data:text/html;charset=utf-8," + Uri.EscapeDataString(Flow(reverse)));
        await _page.WaitForFunctionAsync("() => !!window.__tstHook && !!window.__tstHook.ui()");
    }

    [Fact]
    public async Task A_connection_point_is_found_by_its_node_and_handle_so_the_line_is_drawn_between_the_same_nodes_when_the_editor_orders_its_nodes_differently()
    {
        if (_page is null) return;
        await LoadFlowAsync(false);
        await DragByHandAsync("[data-nodeid=b][data-handleid=out]", "[data-nodeid=c][data-handleid=in]");
        var drag = await WaitDragAsync(1);
        var from = drag.Locator!.Value; var to = drag.To!.Value;
        Assert.Contains("data-nodeid=\"b\"", from); Assert.Contains("data-nodeid=\"c\"", to);   // the node and the handle, not "the third dot on the page"
        Assert.DoesNotContain("nth", from, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain(">", from);
        var line = BrowserCode.Line(drag);
        Assert.EndsWith("0.5, 0.5, 0.5, 0.5);", line);

        // the same page with the nodes in another order in the page: the recorded line still connects b to c
        var result = await new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "Flow", StepType = StepType.Browser, StepConfig = "{\"Channel\":\"chrome\"}" },
            Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), CancellationToken = CancellationToken.None,
            TemplateText = "await page.GotoAsync(\"data:text/html;charset=utf-8,\" + Uri.EscapeDataString(" + BrowserCode.Literal(Flow(true)) + "));\n" + line + "\nreturn await page.Locator(\"i\").First.GetAttributeAsync(\"data-from\") + \"-\" + await page.Locator(\"i\").First.GetAttributeAsync(\"data-to\");"
        });
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal("\"b-c\"", result.ResponseText);
    }

    [Fact]
    public async Task A_drop_on_the_big_canvas_is_remembered_in_pixels_from_its_corner()
    {
        if (_page is null) return;
        await LoadFlowAsync(false);
        var handle = await CenterAsync("[data-nodeid=a][data-handleid=out]");
        await _page.Mouse.MoveAsync(handle.X, handle.Y); await _page.Mouse.DownAsync();
        await _page.Mouse.MoveAsync(600, 450, new() { Steps = 10 }); await _page.Mouse.UpAsync();
        var drag = await WaitDragAsync(1);
        var parts = drag.Value.Split(',');
        Assert.Equal("0.500", parts[0]);   // the dot: its middle
        Assert.Equal("600", parts[2]); Assert.Equal("450", parts[3]);   // the canvas: pixels from its top left corner (it starts at 0,0)
        var line = BrowserCode.Line(drag);
        Assert.EndsWith("0.5, 0.5, 600, 450);", line);
        var result = await new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "Flow", StepType = StepType.Browser, StepConfig = "{\"Channel\":\"chrome\"}" },
            Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), CancellationToken = CancellationToken.None,
            TemplateText = "await page.GotoAsync(\"data:text/html;charset=utf-8,\" + Uri.EscapeDataString(" + BrowserCode.Literal(Flow(false)) + "));\n" + line + "\nreturn await page.Locator(\"i\").First.GetAttributeAsync(\"data-drop\");"
        });
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal("\"600,450\"", result.ResponseText);
    }

    // a palette on the left with items that use the browser's own drag and drop (draggable="true"): the browser sends dragstart and drop, no mouse-move and no mouse-up
    private const string Palette = """
        <style>body{margin:0} #palette{position:absolute;left:0;top:0;width:160px} .item{margin:10px;padding:14px;border:1px solid #888;background:#eef;cursor:grab} #canvas{position:absolute;left:200px;top:0;width:600px;height:500px;background:#f3f3f3}</style>
        <div id=palette><div class=item draggable=true data-type=message>Message</div><div class=item draggable=true data-type=condition>Condition</div></div>
        <div id=canvas data-testid=canvas></div><div id=made></div>
        <script>
        document.querySelectorAll('.item').forEach(i => i.addEventListener('dragstart', e => e.dataTransfer.setData('text/plain', i.dataset.type)));
        const c = document.getElementById('canvas');
        c.addEventListener('dragover', e => e.preventDefault());
        c.addEventListener('drop', e => { e.preventDefault(); const r = c.getBoundingClientRect(); document.getElementById('made').insertAdjacentHTML('beforeend', `<i data-type="${e.dataTransfer.getData('text/plain')}" data-at="${Math.round(e.clientX - r.left)},${Math.round(e.clientY - r.top)}"></i>`); });
        </script>
        """;

    [Fact]
    public async Task An_item_dragged_from_a_palette_with_the_browsers_own_drag_and_drop_is_one_drag_action_that_makes_the_node_again()
    {
        if (_page is null) return;
        await _page.GotoAsync("data:text/html;charset=utf-8," + Uri.EscapeDataString(Palette));
        await _page.WaitForFunctionAsync("() => !!window.__tstHook && !!window.__tstHook.ui()");
        var a = await CenterAsync("[data-type=condition]");
        await _page.Mouse.MoveAsync(a.X, a.Y); await _page.Mouse.DownAsync();
        await _page.Mouse.MoveAsync(500, 200, new() { Steps = 12 }); await _page.Mouse.UpAsync();
        Assert.Equal(1, await _page.Locator("#made i").CountAsync());   // the page really got the drop
        var drag = await WaitDragAsync(1);
        Assert.Contains("condition", drag.Locator!.Value, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, _actions.Count(x => x.Kind == "drag"));
        Assert.NotNull(drag.To);
        var line = BrowserCode.Line(drag);
        var result = await new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "Palette", StepType = StepType.Browser, StepConfig = "{\"Channel\":\"chrome\"}" },
            Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), CancellationToken = CancellationToken.None,
            TemplateText = "await page.GotoAsync(\"data:text/html;charset=utf-8,\" + Uri.EscapeDataString(" + BrowserCode.Literal(Palette) + "));\n" + line + "\nreturn await page.Locator(\"#made i\").First.GetAttributeAsync(\"data-type\") + \"@\" + await page.Locator(\"#made i\").First.GetAttributeAsync(\"data-at\");"
        });
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.StartsWith("\"condition@", result.ResponseText);
    }

    // a diagram editor in the style of Blazor.Diagrams: every node and port gets a new GUID at each start, the parts are told apart by classes (diagram-node, diagram-port, left/right) and the title of the node,
    // the page works with pointer events and cancels pointerdown (so the browser sends no mouse events for the press), and it puts the node it touches last in the page
    private static string Blazor(bool reverse)
    {
        var nodes = new[] { ("Start", 40), ("Message", 160), ("End", 280) };
        if (reverse) Array.Reverse(nodes);
        var html = string.Concat(nodes.Select(n => $"<div class='diagram-node default-node' data-nodeid='{Guid.NewGuid()}' style='top:{n.Item2}px'><div class='title'>{n.Item1}</div><div class='diagram-port default-port right' data-portid='{Guid.NewGuid()}'></div><div class='diagram-port default-port left' data-portid='{Guid.NewGuid()}'></div></div>"));
        return """
            <style>body{margin:0} .diagram-canvas{position:relative;width:900px;height:600px;background:#f3f3f3} .diagram-node{position:absolute;left:60px;width:140px;height:60px;background:#fff;border:1px solid #888}
            .diagram-port{position:absolute;top:22px;width:14px;height:14px;border-radius:50%;background:#999} .right{right:-8px} .left{left:-8px}</style>
            <div class='diagram-canvas'>
            """ + html + """
            </div><div id=lines></div>
            <script>
            let from = null;
            document.querySelectorAll('.diagram-port').forEach(p => { });
            document.addEventListener('pointerdown', e => { const n = e.target.closest('.diagram-node'); if (e.target.classList.contains('diagram-port')) from = e.target; if (n) n.parentElement.appendChild(n); e.preventDefault(); });
            document.addEventListener('pointerup', e => {
              if (from && e.target.classList.contains('diagram-port') && e.target !== from) {
                const title = p => p.closest('.diagram-node').querySelector('.title').textContent;
                document.getElementById('lines').insertAdjacentHTML('beforeend', `<i data-from="${title(from)}:${from.classList.contains('right') ? 'right' : 'left'}" data-to="${title(e.target)}:${e.target.classList.contains('right') ? 'right' : 'left'}"></i>`);
              }
              from = null;
            });
            </script>
            """;
    }

    [Fact]
    public async Task A_port_of_a_node_with_a_new_guid_at_every_start_is_found_by_the_title_of_its_node_and_the_press_is_seen_although_the_page_cancels_it()
    {
        if (_page is null) return;
        await _page.GotoAsync("data:text/html;charset=utf-8," + Uri.EscapeDataString(Blazor(false)));
        await _page.WaitForFunctionAsync("() => !!window.__tstHook && !!window.__tstHook.ui()");
        await DragByHandAsync(".diagram-node:has(.title:text-is('Start')) .diagram-port.right", ".diagram-node:has(.title:text-is('Message')) .diagram-port.left");
        var drag = await WaitDragAsync(1);
        Assert.Contains("Start", drag.Locator!.Value); Assert.Contains("diagram-port", drag.Locator.Value);   // the node by its title, not by a GUID or its place
        Assert.Contains("Message", drag.To!.Value);
        Assert.DoesNotMatch("[0-9a-f]{8}-[0-9a-f]{4}", drag.Locator.Value + drag.To.Value);   // no GUID in it
        var line = BrowserCode.Line(drag);

        // a new start: new GUIDs and the nodes in the opposite order in the page
        var result = await new BrowserStepExecutor().ExecuteAsync(new StepExecutionRequest
        {
            Step = new RequestStep { StepName = "Blazor", StepType = StepType.Browser, StepConfig = "{\"Channel\":\"chrome\"}" },
            Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), CancellationToken = CancellationToken.None,
            TemplateText = "await page.GotoAsync(\"data:text/html;charset=utf-8,\" + Uri.EscapeDataString(" + BrowserCode.Literal(Blazor(true)) + "));\n" + line + "\nreturn await page.Locator(\"i\").First.GetAttributeAsync(\"data-from\") + \"|\" + await page.Locator(\"i\").First.GetAttributeAsync(\"data-to\");"
        });
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal("\"Start:right|Message:left\"", result.ResponseText);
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
