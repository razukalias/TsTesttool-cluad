namespace LoadTestingTool.MockServer;

/// <summary>
/// A website made like the old case-handling systems: a frameset with a top bar, a left menu, a centre, a right panel and a bottom status bar,
/// and in every one of them a small form and an iframe (the centre has an iframe in an iframe, the right side one from another origin).
/// It is there to try the Browser recorder's toolbar, popups and asserts in narrow and thin frames and in frames inside frames.
/// </summary>
public static class MockFramesetSite
{
    public const string DefaultPath = "/framesite";

    /// <summary>The frames and what each one holds, for the start text and for tests: (name, path under the base path, what it has).</summary>
    public static readonly (string Name, string Path, string Holds)[] Frames =
    [
        ("TOP_FRAME", "/top", "a thin bar (70 px): a search box, Search and Clear buttons, the status line; an iframe 'topInner' with a quick-find box"),
        ("LEFT_FRAME", "/left", "a narrow menu (170 px): links that open pages in the centre, a filter checkbox and a select; an a list of five case links that each open a card in a popup window; an iframe 'leftInner' with a recent-items list"),
        ("CENTER_FRAME", "/center", "the case form (text, area, select, radios, checkbox, Save), a table with row buttons; an iframe 'partiesFrame' with a list of people and in it an iframe 'detailFrame'"),
        ("RIGHT_FRAME", "/right", "a narrow details panel (190 px): read-only values, Refresh; an iframe 'notesFrame' from another origin with a note box"),
        ("BOTTOM_FRAME", "/bottom", "a thin status bar (60 px): a log and Clear log; an iframe 'countersFrame' with + and - counters"),
    ];

    private const string Css = """
        body{font-family:Segoe UI,Arial,sans-serif;margin:6px;font-size:13px}
        label{display:block;margin:4px 0}
        input,select,textarea,button{margin:2px 4px 2px 0;padding:3px}
        fieldset{margin:6px 0}
        pre{background:#f3f3f3;padding:6px;min-height:1.2em;margin:4px 0}
        table{border-collapse:collapse}
        th,td{border:1px solid #999;padding:3px 8px;text-align:left}
        .bar{display:flex;gap:8px;align-items:center;flex-wrap:nowrap;white-space:nowrap;overflow:hidden}
        iframe{border:1px solid #888;width:100%;display:block;margin-top:6px}
        h3{margin:4px 0}
        """;

    /// <param name="frameDelayMs">0 = every page answers at once. Above 0 every frame page (not the frameset itself and not the start text) answers after a random time between half of this and this many milliseconds,
    /// so frames arrive one after the other, nested frames after the frame that holds them, like a slow real site.</param>
    public static List<MockRoute> Routes(string basePath = DefaultPath, int frameDelayMs = 0)
    {
        var b = "/" + basePath.Trim().Trim('/');
        var routes = new List<MockRoute>();

        string Doc(string title, string body, string script = "") =>
            "<!doctype html><html lang='en'><head><meta charset='utf-8'><title>" + title + "</title><style>" + Css + "</style></head><body>"
            + body + (script.Length > 0 ? "<script>" + script + "</script>" : "") + "</body></html>";

        void Page(string name, string path, string html) =>
            routes.Add(new MockRoute
            {
                Method = "GET", Path = b + path,
                Response = new MockResponse
                {
                    Status = 200, ContentType = "text/html; charset=utf-8", Body = html.Replace("{B}", b),
                    DelayMs = frameDelayMs > 0 && path != "/start" ? frameDelayMs / 2 : 0, DelayMaxMs = frameDelayMs > 0 && path != "/start" ? frameDelayMs : 0
                }
            });

        // what a frame writes to the bottom status log (the frames are on one origin, so they can reach each other as old sites do)
        const string Log = "function say(t){try{var d=top.frames['BOTTOM_FRAME'].document.getElementById('log');d.textContent=t+'\\n'+d.textContent;}catch(e){}}"
            + "function status(t){try{top.frames['TOP_FRAME'].document.getElementById('status').textContent=t;}catch(e){}}";

        // ---------------------------------------------------------------- the frameset
        routes.Add(new MockRoute
        {
            Method = "GET", Path = b,
            Response = new MockResponse
            {
                ContentType = "text/html; charset=utf-8",
                Body = "<html><head><title>Case system (frameset)</title></head>"
                    + "<frameset rows='70,*,60' border='1'><frame name='TOP_FRAME' src='{B}/top'>"
                    + "<frameset cols='170,*,190'><frame name='LEFT_FRAME' src='{B}/left'><frame name='CENTER_FRAME' src='{B}/center'><frame name='RIGHT_FRAME' src='{B}/right'></frameset>"
                    + "<frame name='BOTTOM_FRAME' src='{B}/bottom'></frameset></html>"
            }
        });
        routes[0].Response.Body = routes[0].Response.Body.Replace("{B}", b);

        // ---------------------------------------------------------------- top: a thin bar
        Page("top", "/top", Doc("Top", """
            <div class="bar"><b>Case system</b>
              <label>Search <input id="q" name="q" placeholder="case or name"></label>
              <button id="search">Search</button><button id="clear">Clear</button>
              <a id="help" href="#" onclick="return false">Help</a>
              <span>Status: <b id="status">Ready</b></span></div>
            <iframe name="topInner" id="topInner" src="{B}/top/quick" style="height:26px;border:0"></iframe>
            """, Log + """
            document.getElementById('search').onclick = function () { var v = document.getElementById('q').value; status('Searched ' + v); say('search ' + v); };
            document.getElementById('clear').onclick = function () { document.getElementById('q').value = ''; status('Ready'); };
            """));
        Page("top quick find", "/top/quick", Doc("Quick find", """
            <label style="display:inline">Quick find <input id="quick" name="quick" placeholder="id"></label><button id="go-quick">Go</button> <span id="quick-result"></span>
            """, """
            document.getElementById('go-quick').onclick = function () { document.getElementById('quick-result').textContent = 'Found ' + document.getElementById('quick').value; };
            """));

        // ---------------------------------------------------------------- left: a narrow menu
        Page("left", "/left", Doc("Menu", """
            <h3>Menu</h3>
            <p><a id="m-cases" href="{B}/cases" target="CENTER_FRAME">Cases</a><br><a id="m-meetings" href="{B}/meetings" target="CENTER_FRAME">Meetings</a><br><a id="m-reports" href="{B}/reports" target="CENTER_FRAME">Reports</a><br><a id="m-home" href="{B}/center" target="CENTER_FRAME">Case form</a></p>
            <h3>Cases</h3>
            <ul id="case-list" style="padding-left:16px;margin:2px 0">
              <li><a href="{B}/card?id=927" class="case-link" data-id="927">TSAFR 2026/927</a></li>
              <li><a href="{B}/card?id=926" class="case-link" data-id="926">TSAFR 2026/926</a></li>
              <li><a href="{B}/card?id=925" class="case-link" data-id="925">TSAFR 2026/925</a></li>
              <li><a href="{B}/card?id=924" class="case-link" data-id="924">TSAFR 2026/924</a></li>
              <li><a href="{B}/card?id=923" class="case-link" data-id="923">TSAFR 2026/923</a></li>
            </ul>
            <label><input type="checkbox" id="only-mine"> Only mine</label>
            <label>Department <select id="dept"><option>All</option><option>Economy</option><option>Legal</option><option>IT</option></select></label>
            <iframe name="leftInner" id="leftInner" src="{B}/left/recent" style="height:110px"></iframe>
            """, Log + """
            // every case opens as a card in its own popup window (one window per case, opened again when clicked again)
            document.querySelectorAll('.case-link').forEach(function (a) { a.onclick = function (e) { e.preventDefault(); window.open(a.href, 'card' + a.dataset.id, 'popup=yes,width=760,height=640,left=120,top=60'); say('open card ' + a.dataset.id); }; });
            document.getElementById('only-mine').onchange = function (e) { say('only mine ' + e.target.checked); };
            document.getElementById('dept').onchange = function (e) { say('department ' + e.target.value); };
            """));
        Page("left recent items", "/left/recent", Doc("Recent", """
            <h3>Recent</h3><ul id="recent"><li><a href="#" class="recent-link" data-id="927">TSAFR 2026/927</a></li><li><a href="#" class="recent-link" data-id="926">TSAFR 2026/926</a></li><li><a href="#" class="recent-link" data-id="925">TSAFR 2026/925</a></li></ul>
            <p>Opened: <span id="opened">none</span></p>
            """, """
            document.querySelectorAll('.recent-link').forEach(function (a) { a.onclick = function (e) { e.preventDefault(); document.getElementById('opened').textContent = a.dataset.id; }; });
            """));

        // ---------------------------------------------------------------- centre: the case form, with frames in frames
        Page("centre", "/center", Doc("Case", """
            <h3>Case: <span id="case-title">TSAFR 2026/927</span></h3>
            <form id="case-form">
              <label for="subject">Subject*</label><textarea id="subject" name="subject" rows="2" cols="40">Application EDI (electronic notices)</textarea>
              <label>Registrar <input id="registrar" name="registrar" value="svcAHS-MetaSvc-U" readonly></label>
              <label>Handler <select id="handler" name="handler"><option>&lt;EDI&gt;</option><option>Anna Berg</option><option>Bo Carlsson</option></select></label>
              <label>Status <select id="case-status" name="status"><option>Registered</option><option>In progress</option><option>Closed</option></select></label>
              <fieldset><legend>Priority</legend><label><input type="radio" name="priority" value="low"> Low</label><label><input type="radio" name="priority" value="normal" checked> Normal</label><label><input type="radio" name="priority" value="high"> High</label></fieldset>
              <label><input type="checkbox" id="confidential" name="confidential"> Confidential</label>
              <button type="submit" id="save-case">Save</button><button type="reset" id="reset-case">Reset</button>
            </form>
            <p id="saved" role="status"></p><pre id="case-result"></pre>
            <table id="actions"><thead><tr><th>Id</th><th>Action</th><th>Owner</th><th></th></tr></thead><tbody>
              <tr><td>1</td><td>Register</td><td>Anna</td><td><button class="open-row" data-id="1">Open</button></td></tr>
              <tr><td>2</td><td>Investigate</td><td>Bo</td><td><button class="open-row" data-id="2">Open</button></td></tr></tbody></table>
            <iframe name="partiesFrame" id="partiesFrame" src="{B}/center/parties" style="height:230px"></iframe>
            """, Log + """
            var f = document.getElementById('case-form');
            f.onsubmit = function (e) { e.preventDefault(); var d = {}; new FormData(f).forEach(function (v, k) { d[k] = v; }); document.getElementById('case-result').textContent = JSON.stringify(d, null, 1); document.getElementById('saved').textContent = 'Saved'; status('Case saved'); say('case saved'); };
            f.onreset = function () { document.getElementById('saved').textContent = 'Reset'; };
            document.querySelectorAll('.open-row').forEach(function (b) { b.onclick = function () { say('open action ' + b.dataset.id); }; });
            """));
        Page("parties (a frame in the centre)", "/center/parties", Doc("Parties", """
            <h3>Parties</h3>
            <p><span id="party-label">Counterparts:</span> <a href="#" class="party" data-name="Tammie Nygren">Tammie Nygren</a> · <a href="#" class="party" data-name="Oskar Lind">Oskar Lind</a> · <a href="#" class="party" data-name="Eva Holm">Eva Holm</a></p>
            <p>Chosen: <span id="chosen">none</span></p>
            <iframe name="detailFrame" id="detailFrame" src="{B}/center/parties/detail" style="height:100px"></iframe>
            """, """
            document.querySelectorAll('.party').forEach(function (a) { a.onclick = function (e) { e.preventDefault(); document.getElementById('chosen').textContent = a.dataset.name; var d = document.getElementById('detailFrame').contentWindow; d.postMessage({ name: a.dataset.name }, '*'); }; });
            """));
        Page("party detail (a frame in a frame in the centre)", "/center/parties/detail", Doc("Party detail", """
            <h3>Detail</h3><label>Role <select id="role"><option>Applicant</option><option>Witness</option><option>Counsel</option></select></label>
            <label>Phone <input id="phone" name="phone" placeholder="+46…"></label><button id="add-party">Add party</button>
            <p>Showing: <b id="who">nobody</b> <span id="added"></span></p>
            """, """
            window.addEventListener('message', function (e) { if (e.data && e.data.name) document.getElementById('who').textContent = e.data.name; });
            document.getElementById('add-party').onclick = function () { document.getElementById('added').textContent = 'Added ' + document.getElementById('role').value + ' ' + document.getElementById('phone').value; };
            """));
        foreach (var (path, title) in new[] { ("/cases", "Cases"), ("/meetings", "Meetings"), ("/reports", "Reports") })
            Page(title.ToLowerInvariant() + " (opened from the menu)", path, Doc(title, "<h3 id='page-title'>" + title + "</h3><p>This page was opened from the menu, into the centre frame.</p><button id='page-button'>" + title + " action</button> <span id='page-result'></span>",
                "document.getElementById('page-button').onclick = function () { document.getElementById('page-result').textContent = '" + title + " done'; };"));

        // ---------------------------------------------------------------- right: details, and a frame from another origin
        Page("right", "/right", Doc("Details", """
            <h3>Details</h3>
            <dl id="details"><dt>Opened</dt><dd id="d-opened">2026-11-30</dd><dt>Department</dt><dd id="d-dept">Economy</dd><dt>Class</dt><dd id="d-class">18.01.01</dd></dl>
            <button id="refresh">Refresh</button> <span id="refreshed"></span>
            <iframe name="notesFrame" id="notesFrame" style="height:170px"></iframe>
            """, Log + """
            document.getElementById('refresh').onclick = function () { document.getElementById('refreshed').textContent = 'Updated ' + new Date().getSeconds(); say('refresh'); };
            // the notes come from the same server under another name: a frame from another origin (localhost <-> 127.0.0.1)
            var other = location.hostname === 'localhost' ? '127.0.0.1' : 'localhost';
            document.getElementById('notesFrame').src = location.protocol + '//' + other + ':' + location.port + '{B}/right/notes';
            """));
        Page("notes (another origin)", "/right/notes", Doc("Notes", """
            <h3>Notes</h3><label>New note <textarea id="note" name="note" rows="2" cols="16"></textarea></label><button id="add-note">Add note</button>
            <ul id="notes"></ul><p>Origin: <span id="origin"></span></p>
            """, """
            document.getElementById('origin').textContent = location.hostname;
            document.getElementById('add-note').onclick = function () { var li = document.createElement('li'); li.textContent = document.getElementById('note').value; document.getElementById('notes').appendChild(li); };
            """));

        // ---------------------------------------------------------------- bottom: a thin status bar
        Page("bottom", "/bottom", Doc("Status", """
            <div class="bar"><b>Log</b><button id="clear-log">Clear log</button><label style="display:inline"><input type="checkbox" id="autoscroll" checked> Follow</label><pre id="log" style="margin:0;height:1.3em;overflow:hidden;flex:1"></pre></div>
            <iframe name="countersFrame" id="countersFrame" src="{B}/bottom/counters" style="height:28px;border:0"></iframe>
            """, """
            document.getElementById('clear-log').onclick = function () { document.getElementById('log').textContent = ''; };
            """));
        Page("counters (a frame in the bottom bar)", "/bottom/counters", Doc("Counters", """
            <button id="minus">−</button><b id="count">0</b><button id="plus">+</button>
            """, """
            var n = 0; function show() { document.getElementById('count').textContent = n; }
            document.getElementById('plus').onclick = function () { n++; show(); }; document.getElementById('minus').onclick = function () { n--; show(); };
            """));


        // ---------------------------------------------------------------- the card: a popup window made of several iframes
        const string CardId = "var id = new URLSearchParams(location.search).get('id') || '927';";
        Page("card (popup window)", "/card", Doc("Case card", """
            <h3 style="margin:2px 0">Case card <span id="card-id"></span></h3>
            <iframe name="cardHeader" id="cardHeader" style="height:70px"></iframe>
            <div style="display:flex;gap:6px">
              <iframe name="cardForm" id="cardForm" style="height:250px;flex:1"></iframe>
              <iframe name="cardNotes" id="cardNotes" style="height:250px;flex:1"></iframe>
            </div>
            <iframe name="cardParties" id="cardParties" src="{B}/center/parties" style="height:210px"></iframe>
            <button id="close-card">Close card</button> <span id="card-state"></span>
            """, CardId + """
            document.getElementById('card-id').textContent = id;
            document.title = 'Card ' + id;
            document.getElementById('cardHeader').src = '{B}/card/header?id=' + id;
            document.getElementById('cardForm').src = '{B}/card/form?id=' + id;
            document.getElementById('cardNotes').src = '{B}/card/history?id=' + id;
            document.getElementById('close-card').onclick = function () { window.close(); };
            """));
        Page("card header", "/card/header", Doc("Card header", """
            <div class="bar"><b id="h-title"></b> <span>Status: <b id="h-status">Registered</b></span> <span>Owner: <b>Anna Berg</b></span></div>
            <button id="h-assign">Assign to me</button> <span id="h-result"></span>
            """, CardId + """
            document.getElementById('h-title').textContent = 'TSAFR 2026/' + id;
            document.getElementById('h-assign').onclick = function () { document.getElementById('h-result').textContent = 'Assigned'; document.getElementById('h-status').textContent = 'In progress'; };
            """));
        Page("card form", "/card/form", Doc("Card form", """
            <label>Subject <input id="c-subject" name="subject" value="Application EDI"></label>
            <label>Handler <select id="c-handler"><option>Anna Berg</option><option>Bo Carlsson</option></select></label>
            <label><input type="checkbox" id="c-confidential"> Confidential</label>
            <label><input type="radio" name="c-prio" value="normal" checked> Normal</label><label><input type="radio" name="c-prio" value="high"> High</label>
            <button id="c-save">Save card</button> <span id="c-saved" role="status"></span>
            """, CardId + """
            document.getElementById('c-save').onclick = function () { document.getElementById('c-saved').textContent = 'Saved ' + id; };
            """));
        Page("card history", "/card/history", Doc("Card history", """
            <h3>History</h3><table id="history"><tr><th>When</th><th>What</th></tr><tr><td>2026-11-30</td><td>Registered</td></tr><tr><td>2026-12-01</td><td>Assigned</td></tr></table>
            <label>Comment <input id="comment" name="comment"></label><button id="add-comment">Add</button>
            """, """
            document.getElementById('add-comment').onclick = function () { var r = document.getElementById('history').insertRow(); r.insertCell().textContent = 'now'; r.insertCell().textContent = document.getElementById('comment').value; };
            """));

        // ---------------------------------------------------------------- a start page that explains it
        Page("start", "/start", Doc("Frameset site", "<h2>Frameset site</h2><p><a id='open' href='{B}'>Open the site</a></p><ul>"
            + string.Concat(Frames.Select(f => "<li><b>" + f.Name + "</b> (" + "{B}" + f.Path + "): " + f.Holds + "</li>")) + "</ul>"));
        return routes;
    }
}
