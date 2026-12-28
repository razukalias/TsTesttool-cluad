namespace LoadTestingTool.MockServer;

/// <summary>
/// A whole website made of mock routes, built to try the Browser recorder and Browser steps against: every kind of form control, content, dynamic behaviour,
/// dialogs, nested iframes (also across origins), shadow DOM, new tabs and popup windows, a sign-in, a table, error pages, downloads and the slow shop.
/// Every page is a route with a text/html body, so it can be read and changed in the Mock server window. Pages are under <c>basePath</c> (default /testsite).
/// </summary>
public static class MockTestSite
{
    public const string DefaultPath = "/testsite";

    /// <summary>The pages listed on the start page, in order: (path under the base path, link text).</summary>
    public static readonly (string Path, string Text)[] Pages =
    [
        ("/elements", "Form elements: every kind of input, select, checkbox, radio and button"),
        ("/content", "Content: headings, lists, a table, an image, links, text to check"),
        ("/dynamic", "Dynamic page: hover menu, late elements, double and right click, drag and drop, keys, scrolling"),
        ("/dialogs", "Dialogs: alert, confirm and prompt"),
        ("/frames", "Frames: iframes inside iframes, a frame from another origin, srcdoc and unnamed frames"),
        ("/shadow", "Shadow DOM: open, nested, slotted and closed"),
        ("/windows", "Windows: new tabs, popups without an address bar, self-closing and delayed popups"),
        ("/case", "Case card: locked fields and a small popup window that uploads several files"),
        ("/table", "Table: filter, sort, pages and row buttons"),
        ("/login", "Sign in (user demo, password demo)"),
        ("/errors", "Errors, redirects and flaky answers"),
        ("/downloads", "Downloads"),
        ("/slow", "Slow shop: late products, a button that works late, a sign-in that redirects"),
    ];

    private const string Css = """
        body{font-family:Segoe UI,Arial,sans-serif;margin:16px;max-width:900px}
        nav{margin-bottom:12px}
        label{display:block;margin:6px 0}
        input,select,textarea,button{margin:2px 6px 2px 0;padding:4px}
        fieldset{margin:10px 0}
        pre{background:#f3f3f3;padding:8px;min-height:1.5em}
        table{border-collapse:collapse}
        th,td{border:1px solid #999;padding:4px 10px;text-align:left}
        th{cursor:pointer;background:#eee}
        .box{border:1px solid #888;padding:8px;margin:8px 0}
        #submenu{position:absolute;background:#fff;border:1px solid #888;list-style:none;margin:0;padding:6px}
        #drag{display:inline-block;padding:8px;background:#cde;cursor:grab}
        #drop{display:inline-block;margin-left:20px;padding:20px;border:2px dashed #888}
        """;

    public static List<MockRoute> Routes(string basePath = DefaultPath)
    {
        var b = "/" + basePath.Trim().Trim('/');
        var routes = new List<MockRoute>();

        string Doc(string title, string body, string script = "", bool nav = true) =>
            "<!doctype html><html lang='en'><head><meta charset='utf-8'><title>" + title + "</title><style>" + Css + "</style></head><body>"
            + (nav ? "<nav><a id='home' href='{B}'>Test site home</a></nav>" : "") + body
            + (script.Length > 0 ? "<script>" + script + "</script>" : "") + "</body></html>";

        void Page(string name, string path, string html, int status = 200, string method = "GET", int delayMs = 0, List<MockHeader>? headers = null, string contentType = "text/html; charset=utf-8") =>
            routes.Add(new MockRoute
            {
                Method = method, Path = b + path,
                Response = new MockResponse { Status = status, ContentType = contentType, Body = html.Replace("{B}", b), DelayMs = delayMs, Headers = headers ?? [] }
            });

        // ---------------------------------------------------------------- start
        Page("start", "", Doc("Browser test site",
            "<h1>Browser test site</h1><p>Pages to try the Browser recorder and Browser steps on.</p><ul>"
            + string.Concat(Pages.Select(p => "<li><a href='{B}" + p.Path + "'>" + p.Text + "</a></li>")) + "</ul>", nav: false));

        // ---------------------------------------------------------------- form elements
        Page("form elements", "/elements", Doc("Form elements", """
            <h1>Form elements</h1>
            <form id="f" data-testid="main-form">
              <label for="name">Name</label><input id="name" name="name" placeholder="Your name">
              <label>Password <input type="password" id="pwd" name="pwd"></label>
              <label>Email <input type="email" id="email" name="email" placeholder="you@example.com"></label>
              <label>Age <input type="number" id="age" name="age" min="0" max="120"></label>
              <label>Website <input type="url" id="url" name="url"></label>
              <label>Search <input type="search" id="search" name="search"></label>
              <label>Birthday <input type="date" id="birthday" name="birthday"></label>
              <label>Alarm <input type="time" id="alarm" name="alarm"></label>
              <label>Colour <input type="color" id="colour" name="colour" value="#336699"></label>
              <label>Volume <input type="range" id="volume" name="volume" min="0" max="10" value="5"> <output id="volume-out">5</output></label>
              <label>Comments <textarea id="comments" name="comments" rows="3" cols="30"></textarea></label>
              <label>City (suggestions) <input id="city" name="city" list="cities"></label>
              <datalist id="cities"><option value="Stockholm"><option value="Gothenburg"><option value="Malmö"></datalist>
              <label>Read-only <input id="readonly" value="cannot change" readonly></label>
              <label>Disabled <input id="disabled" value="disabled" disabled></label>
              <input type="hidden" id="token" name="token" value="secret-123">
              <fieldset><legend>Options</legend>
                <label><input type="checkbox" id="newsletter" name="newsletter" checked> Newsletter</label>
                <label><input type="checkbox" id="terms" name="terms"> I accept the terms</label>
              </fieldset>
              <fieldset><legend>Size</legend>
                <label><input type="radio" name="size" value="small"> Small</label>
                <label><input type="radio" name="size" value="medium" checked> Medium</label>
                <label><input type="radio" name="size" value="large"> Large</label>
              </fieldset>
              <label>Country <select id="country" name="country"><option value="">Choose…</option><option value="se">Sweden</option><option value="no">Norway</option><option value="dk">Denmark</option></select></label>
              <label>Toppings <select id="toppings" name="toppings" multiple size="3"><option>Cheese</option><option>Ham</option><option>Mushrooms</option></select></label>
              <label>Attachment <input type="file" id="attachment" name="attachment" multiple></label>
              <p>File chosen: <span id="file-name">none</span></p>
              <button type="submit" id="save">Save</button>
              <button type="reset" id="reset">Reset</button>
              <input type="button" id="plain" value="Plain input button">
              <input type="submit" id="send" value="Send">
              <a href="#" role="button" id="link-button">Link that is a button</a>
              <div role="button" tabindex="0" id="div-button">Div that is a button</div>
              <button type="button" id="icon-button" aria-label="Close dialog" title="Close">✕</button>
            </form>
            <p>Last click: <span id="clicked"></span></p>
            <h2>Result</h2><pre id="result"></pre><p id="status" role="status"></p>
            """, """
            var f = document.getElementById('f'), result = document.getElementById('result');
            f.addEventListener('submit', function (e) {
              e.preventDefault();
              var data = {}; new FormData(f).forEach(function (v, k) { var x = (v && v.name !== undefined) ? v.name : v; if (k in data) { data[k] = [].concat(data[k], x); } else { data[k] = x; } });
              result.textContent = JSON.stringify(data, null, 1);
              document.getElementById('status').textContent = 'Saved';
            });
            f.addEventListener('reset', function () { result.textContent = ''; document.getElementById('status').textContent = 'Form cleared'; });
            document.getElementById('volume').addEventListener('input', function (e) { document.getElementById('volume-out').textContent = e.target.value; });
            document.getElementById('attachment').addEventListener('change', function (e) { document.getElementById('file-name').textContent = Array.prototype.map.call(e.target.files, function (x) { return x.name; }).join(', '); });
            ['plain', 'link-button', 'div-button', 'icon-button'].forEach(function (id) { document.getElementById(id).addEventListener('click', function (e) { e.preventDefault(); document.getElementById('clicked').textContent = id; }); });
            """));

        // ---------------------------------------------------------------- content to read and check
        Page("content", "/content", Doc("Content", """
            <h1 id="main-title">Content page</h1>
            <h2>Section one</h2>
            <p id="intro">This paragraph has <strong>bold</strong>, <em>italic</em> and <a href="{B}/elements">a link to the form</a>.</p>
            <p id="special">Quotes "double" and 'single', ampersand &amp; and unicode åäö — ✓ €100.</p>
            <ul id="fruit"><li>Apple</li><li>Pear</li><li>Plum</li></ul>
            <ol id="steps"><li>First</li><li>Second</li><li>Third</li></ol>
            <h2>Section two</h2>
            <table id="orders" aria-label="Orders"><thead><tr><th>Id</th><th>Customer</th><th>Total</th></tr></thead>
              <tbody><tr><td>1001</td><td>Anna</td><td>120.50</td></tr><tr><td>1002</td><td>Bo</td><td>75.00</td></tr><tr><td>1003</td><td>Cecilia</td><td>310.25</td></tr></tbody></table>
            <p><img id="logo" alt="Company logo" width="80" height="40" src="data:image/svg+xml;utf8,%3Csvg xmlns='http://www.w3.org/2000/svg' width='80' height='40'%3E%3Crect width='80' height='40' fill='%23336699'/%3E%3C/svg%3E"></p>
            <p><abbr title="HyperText Markup Language" id="abbr">HTML</abbr> with a tooltip, <span title="Tooltip text" id="tip">hover me</span>.</p>
            <p><a id="mail" href="mailto:test@example.com">Send mail</a> · <a id="anchor" href="#section-end">Jump to the end</a></p>
            <div style="height:900px"></div><h2 id="section-end">The end</h2>
            """));

        // ---------------------------------------------------------------- dynamic behaviour
        Page("dynamic", "/dynamic", Doc("Dynamic page", """
            <h1>Dynamic page</h1>
            <div class="box"><h3>Hover menu</h3>
              <div id="menu"><button id="menu-btn">Products</button><ul id="submenu" hidden><li><a href="#" id="menu-fruit">Fruit</a></li><li><a href="#" id="menu-veg">Vegetables</a></li></ul></div>
              <p id="menu-result"></p></div>
            <div class="box"><h3>Show and hide</h3><button id="toggle">Show details</button><div id="panel" hidden>Here are the details.</div></div>
            <div class="box"><h3>Add and remove</h3><button id="add">Add item</button><ul id="list"></ul></div>
            <div class="box"><h3>Late arrivals</h3>
              <p id="spinner">Loading…</p><p id="late-text" hidden>This text appeared after 2 seconds.</p>
              <button id="late-enable" disabled>Enabled after 2 seconds</button><p id="late-result"></p>
              <p>Counter: <span id="counter">0</span> (one more every second)</p></div>
            <div class="box"><h3>Mouse</h3>
              <button id="dbl">Double-click me</button> <span id="dbl-result"></span>
              <div id="ctx" style="display:inline-block;padding:8px;border:1px solid #888">Right-click me</div> <span id="ctx-result"></span>
              <p><span id="drag" draggable="true">Drag me</span><span id="drop">Drop here</span> <span id="drop-result"></span></p></div>
            <div class="box"><h3>Keyboard</h3><label>Press keys here <input id="keys"></label> Last key: <span id="key-result"></span></div>
            <div class="box"><h3>Scrolling</h3><div style="height:1200px;background:linear-gradient(#fff,#cde)"></div><button id="bottom">Button at the bottom</button><p id="bottom-result"></p></div>
            """, """
            function $(id) { return document.getElementById(id); }
            var menu = $('menu'), sub = $('submenu');
            menu.addEventListener('mouseenter', function () { sub.hidden = false; }); menu.addEventListener('mouseleave', function () { sub.hidden = true; });
            ['menu-fruit', 'menu-veg'].forEach(function (id) { $(id).addEventListener('click', function (e) { e.preventDefault(); $('menu-result').textContent = 'Chose ' + e.target.textContent; sub.hidden = true; }); });
            $('toggle').addEventListener('click', function () { $('panel').hidden = !$('panel').hidden; $('toggle').textContent = $('panel').hidden ? 'Show details' : 'Hide details'; });
            var n = 0; $('add').addEventListener('click', function () { n++; var li = document.createElement('li'); li.innerHTML = 'Item ' + n + ' <button class="remove">Remove</button>'; li.querySelector('button').addEventListener('click', function () { li.remove(); }); $('list').appendChild(li); });
            setTimeout(function () { $('spinner').textContent = 'Loaded'; $('late-text').hidden = false; $('late-enable').disabled = false; }, 2000);
            $('late-enable').addEventListener('click', function () { $('late-result').textContent = 'Clicked after it became enabled'; });
            var c = 0; setInterval(function () { c++; $('counter').textContent = c; }, 1000);
            $('dbl').addEventListener('dblclick', function () { $('dbl-result').textContent = 'Double-clicked'; });
            $('ctx').addEventListener('contextmenu', function (e) { e.preventDefault(); $('ctx-result').textContent = 'Right-clicked'; });
            $('drag').addEventListener('dragstart', function (e) { e.dataTransfer.setData('text/plain', 'drag'); });
            $('drop').addEventListener('dragover', function (e) { e.preventDefault(); }); $('drop').addEventListener('drop', function (e) { e.preventDefault(); $('drop-result').textContent = 'Dropped'; });
            $('keys').addEventListener('keydown', function (e) { $('key-result').textContent = e.key; });
            $('bottom').addEventListener('click', function () { $('bottom-result').textContent = 'Bottom button clicked'; });
            """));

        // ---------------------------------------------------------------- dialogs
        Page("dialogs", "/dialogs", Doc("Dialogs", """
            <h1>Dialogs</h1>
            <button id="alert">Show alert</button> <button id="confirm">Show confirm</button> <button id="prompt">Show prompt</button>
            <p>Result: <span id="result"></span></p>
            """, """
            var r = document.getElementById('result');
            document.getElementById('alert').addEventListener('click', function () { alert('Hello from the alert'); r.textContent = 'Alert closed'; });
            document.getElementById('confirm').addEventListener('click', function () { r.textContent = confirm('Do you want to continue?') ? 'Confirmed' : 'Cancelled'; });
            document.getElementById('prompt').addEventListener('click', function () { var v = prompt('What is your name?', 'Anna'); r.textContent = v === null ? 'Prompt cancelled' : 'Hello ' + v; });
            """));

        // ---------------------------------------------------------------- nested frames
        Page("frames", "/frames", Doc("Frames", """
            <h1>Frames</h1>
            <button id="outer-button">Outer button</button> <span id="outer-result"></span>
            <h3>Three levels deep (level1 → level2 → level3)</h3>
            <iframe name="level1" id="level1" src="{B}/frames/level1" width="640" height="470"></iframe>
            <h3>From another origin (localhost, when this page is opened by 127.0.0.1)</h3>
            <iframe name="cross" id="cross" width="520" height="190"></iframe>
            <h3>srcdoc frame</h3>
            <iframe name="inline" srcdoc="&lt;button id='sd-button' onclick=&quot;document.getElementById('sd-result').textContent='srcdoc clicked'&quot;&gt;In srcdoc&lt;/button&gt; &lt;span id='sd-result'&gt;&lt;/span&gt;" width="400" height="60"></iframe>
            <h3>A frame with neither name nor id</h3>
            <iframe src="{B}/frames/plain" width="400" height="90"></iframe>
            """, """
            document.getElementById('outer-button').addEventListener('click', function () { document.getElementById('outer-result').textContent = 'Outer clicked'; });
            var host = location.hostname === '127.0.0.1' ? 'localhost' : location.hostname;
            document.getElementById('cross').src = location.protocol + '//' + host + ':' + location.port + '{B}/frames/level3';
            """));
        Page("frame level 1", "/frames/level1", Doc("Level 1", """
            <h2>Level 1</h2><label>Name <input id="l1-name"></label> <button id="l1-button">Level 1 button</button> <span id="l1-result"></span>
            <iframe name="level2" id="level2" src="{B}/frames/level2" width="580" height="330"></iframe>
            """, "document.getElementById('l1-button').addEventListener('click', function () { document.getElementById('l1-result').textContent = 'Level 1 clicked'; });", nav: false));
        Page("frame level 2", "/frames/level2", Doc("Level 2", """
            <h2>Level 2</h2><label><input type="checkbox" id="l2-check"> Level 2 checkbox</label> <button id="l2-button">Level 2 button</button> <span id="l2-result"></span>
            <iframe name="level3" id="level3" src="{B}/frames/level3" width="520" height="190"></iframe>
            """, "document.getElementById('l2-button').addEventListener('click', function () { document.getElementById('l2-result').textContent = 'Level 2 clicked'; });", nav: false));
        Page("frame level 3", "/frames/level3", Doc("Level 3", """
            <h2>Level 3 (innermost)</h2><label>Text <input id="l3-text" placeholder="Type here"></label>
            <label>Colour <select id="l3-colour"><option>Red</option><option>Green</option><option>Blue</option></select></label>
            <button id="l3-save">Save in level 3</button> <span id="l3-result"></span>
            """, "document.getElementById('l3-save').addEventListener('click', function () { document.getElementById('l3-result').textContent = 'Saved: ' + document.getElementById('l3-text').value; });", nav: false));
        Page("frame without a name", "/frames/plain", Doc("Plain frame", "<button id='plain-button' onclick=\"document.getElementById('plain-result').textContent='Plain frame clicked'\">Button in the plain frame</button> <span id='plain-result'></span>", nav: false));

        // ---------------------------------------------------------------- shadow DOM
        Page("shadow DOM", "/shadow", Doc("Shadow DOM", """
            <h1>Shadow DOM</h1>
            <h3>Open shadow root</h3><user-card id="card"></user-card>
            <h3>Shadow inside shadow</h3><outer-box id="outer"></outer-box>
            <h3>Slotted text</h3><fancy-button id="fancy">Text from the page</fancy-button>
            <h3>Closed shadow root (cannot be reached by the recorder)</h3><secret-box id="secret"></secret-box>
            <p>Event log: <span id="shadow-log"></span></p>
            """, """
            function log(t) { document.getElementById('shadow-log').textContent = t; }
            customElements.define('user-card', class extends HTMLElement { connectedCallback() {
              var s = this.attachShadow({ mode: 'open' });
              s.innerHTML = '<label>Card name <input id="sh-name" placeholder="Name on the card"></label> <label><input type="checkbox" id="sh-vip"> VIP</label> <button id="sh-save">Save card</button> <p class="out"></p>';
              s.getElementById('sh-save').addEventListener('click', function () { s.querySelector('.out').textContent = 'Saved ' + s.getElementById('sh-name').value; log('card saved'); });
            } });
            customElements.define('inner-box', class extends HTMLElement { connectedCallback() {
              var s = this.attachShadow({ mode: 'open' });
              s.innerHTML = '<button id="inner-button">Inner shadow button</button> <span class="out"></span>';
              s.getElementById('inner-button').addEventListener('click', function () { s.querySelector('.out').textContent = 'Inner clicked'; log('inner clicked'); });
            } });
            customElements.define('outer-box', class extends HTMLElement { connectedCallback() {
              var s = this.attachShadow({ mode: 'open' });
              s.innerHTML = '<div style="border:1px solid #888;padding:6px">Outer shadow <inner-box></inner-box></div>';
            } });
            customElements.define('fancy-button', class extends HTMLElement { connectedCallback() {
              var s = this.attachShadow({ mode: 'open' });
              s.innerHTML = '<button id="fancy-inner"><slot></slot></button>';
              s.getElementById('fancy-inner').addEventListener('click', function () { log('fancy clicked'); });
            } });
            customElements.define('secret-box', class extends HTMLElement { connectedCallback() {
              var s = this.attachShadow({ mode: 'closed' });
              s.innerHTML = '<button id="secret-button">Button in a closed shadow</button>';
              s.getElementById('secret-button').addEventListener('click', function () { log('secret clicked'); });
            } });
            """));

        // ---------------------------------------------------------------- tabs and popups
        Page("windows", "/windows", Doc("Windows", """
            <h1>New tabs and windows</h1>
            <ul>
              <li><a id="link-blank" href="{B}/popup/page" target="_blank">Link in a new tab (target=_blank)</a></li>
              <li><a id="link-noopener" href="{B}/popup/page" target="_blank" rel="noopener noreferrer">Link in a new tab (noopener)</a></li>
              <li><a id="link-same" href="{B}/popup/page">Link in the same tab</a></li>
              <li><button id="open-tab">Open a tab with window.open</button></li>
              <li><button id="open-popup">Open a popup window (no address bar, no toolbar)</button></li>
              <li><button id="open-auto-close">Open a popup that closes itself after 3 seconds</button></li>
              <li><button id="open-delayed">Open a tab 2 seconds after the click</button></li>
              <li><button id="open-two">Open two popups at once</button></li>
              <li><button id="open-form">Open a popup with a form that answers this page</button></li>
            </ul>
            <p>Answer from the popup: <span id="from-popup">nothing yet</span></p>
            """, """
            var features = 'popup=yes,width=420,height=320,location=no,toolbar=no,menubar=no,status=no,scrollbars=yes';
            function $(id) { return document.getElementById(id); }
            $('open-tab').addEventListener('click', function () { window.open('{B}/popup/page', '_blank'); });
            $('open-popup').addEventListener('click', function () { window.open('{B}/popup/page', 'popup1', features); });
            $('open-auto-close').addEventListener('click', function () { window.open('{B}/popup/auto-close', 'popup2', features); });
            $('open-delayed').addEventListener('click', function () { setTimeout(function () { window.open('{B}/popup/page', '_blank'); }, 2000); });
            $('open-two').addEventListener('click', function () { window.open('{B}/popup/page?n=1', 'popupA', features); window.open('{B}/popup/page?n=2', 'popupB', features); });
            $('open-form').addEventListener('click', function () { window.open('{B}/popup/form', 'popup3', features); });
            window.addEventListener('message', function (e) { $('from-popup').textContent = String(e.data); });
            """));
        Page("popup page", "/popup/page", Doc("Popup page", """
            <h2 id="popup-title">Popup page</h2><button id="popup-button">Popup button</button> <span id="popup-result"></span>
            <p><button id="popup-close">Close this window</button></p>
            """, """
            document.getElementById('popup-button').addEventListener('click', function () { document.getElementById('popup-result').textContent = 'Popup clicked'; });
            document.getElementById('popup-close').addEventListener('click', function () { window.close(); });
            """, nav: false));
        Page("popup that closes itself", "/popup/auto-close", Doc("Closing soon", """
            <h2>This window closes itself in <span id="left">3</span> seconds</h2><button id="auto-button">Button</button>
            """, "var n = 3; setInterval(function () { n--; document.getElementById('left').textContent = n; if (n <= 0) { window.close(); } }, 1000);", nav: false));
        Page("popup with a form", "/popup/form", Doc("Popup form", """
            <h2>Tell the main window</h2><label>Message <input id="popup-message"></label> <button id="popup-send">Send and close</button>
            """, "document.getElementById('popup-send').addEventListener('click', function () { if (window.opener) { window.opener.postMessage('Popup said: ' + document.getElementById('popup-message').value, '*'); } window.close(); });", nav: false));

        // ---------------------------------------------------------------- a case card with locked fields and a small upload window, as many older sites have
        Page("case card", "/case", Doc("Case card", """
            <h1>Case card</h1>
            <label>Case number <input id="case-number" value="4711" disabled></label>
            <label>Handled by <input id="handler" value="Anna Berg" readonly></label>
            <label>Subject <input id="subject"></label>
            <p><button id="attach">Attach files</button> Attached: <span id="attached">none</span></p>
            <p><button id="save-case" disabled>Save case</button></p>
            <p id="case-result" role="status"></p>
            """, """
            function $(id) { return document.getElementById(id); }
            var files = [];
            $('attach').addEventListener('click', function () { window.open('{B}/case/attach', 'attach', 'popup=yes,width=360,height=240,location=no,toolbar=no,menubar=no,status=no,scrollbars=no'); });
            window.addEventListener('message', function (e) {
              if (e.origin !== location.origin || !e.data || !Array.isArray(e.data.files)) { return; }
              files = e.data.files; $('attached').textContent = files.join(', ') || 'none'; $('save-case').disabled = files.length === 0;
            });
            $('save-case').addEventListener('click', function () { $('case-result').textContent = 'Case ' + $('case-number').value + ' saved: ' + $('subject').value + ', ' + files.length + ' files'; });
            """));
        Page("case card: upload window", "/case/attach", Doc("Attach files", """
            <style>body{overflow:hidden;margin:10px}</style>
            <h2>Attach files</h2>
            <label>Files <input type="file" id="case-files" multiple></label>
            <p>Choose one or more files, then press Upload. Nothing is sent: only the names are shown.</p>
            <div style="height:120px"></div>
            <button id="upload">Upload</button> <button id="done" disabled>Done</button>
            <p id="upload-status" role="status"></p>
            """, """
            function $(id) { return document.getElementById(id); }
            var names = [];
            $('upload').addEventListener('click', function () {
              names = Array.prototype.map.call($('case-files').files, function (f) { return f.name; });
              if (names.length === 0) { $('upload-status').textContent = 'Choose a file first'; return; }
              $('upload-status').textContent = 'Uploading…';
              setTimeout(function () { $('upload-status').textContent = names.length + ' files uploaded'; $('done').disabled = false; }, 800);
            });
            $('done').addEventListener('click', function () { if (window.opener) { window.opener.postMessage({ files: names }, location.origin); } window.close(); });
            """, nav: false));

        // ---------------------------------------------------------------- table
        Page("table", "/table", Doc("Table", """
            <h1>Table</h1>
            <label>Filter <input id="filter" placeholder="Type a customer"></label>
            <table id="grid"><thead><tr><th id="h-id">Id</th><th id="h-customer">Customer</th><th id="h-total">Total</th><th>Action</th></tr></thead><tbody></tbody></table>
            <p><button id="prev">Previous</button> <span id="page-info"></span> <button id="next">Next</button></p>
            <p id="picked"></p>
            """, """
            var names = ['Anna', 'Bo', 'Cecilia', 'David', 'Eva', 'Filip', 'Greta', 'Hans', 'Ida', 'Jonas'];
            var rows = []; for (var i = 1; i <= 30; i++) { rows.push({ id: 1000 + i, customer: names[i % names.length], total: ((i * 37) % 500) + 0.5 }); }
            var page = 0, size = 10, sortKey = 'id', dir = 1;
            function view() { var q = document.getElementById('filter').value.toLowerCase(); return rows.filter(function (r) { return r.customer.toLowerCase().indexOf(q) >= 0; }).sort(function (a, b) { return a[sortKey] > b[sortKey] ? dir : a[sortKey] < b[sortKey] ? -dir : 0; }); }
            function draw() {
              var v = view(), pages = Math.max(1, Math.ceil(v.length / size)); if (page >= pages) { page = pages - 1; }
              var body = document.querySelector('#grid tbody'); body.innerHTML = '';
              v.slice(page * size, page * size + size).forEach(function (r) {
                var tr = document.createElement('tr'); tr.innerHTML = '<td>' + r.id + '</td><td>' + r.customer + '</td><td>' + r.total + '</td><td><button class="pick">Pick</button></td>';
                tr.querySelector('.pick').addEventListener('click', function () { document.getElementById('picked').textContent = 'Picked order ' + r.id; }); body.appendChild(tr);
              });
              document.getElementById('page-info').textContent = 'Page ' + (page + 1) + ' of ' + pages;
              document.getElementById('prev').disabled = page === 0; document.getElementById('next').disabled = page >= pages - 1;
            }
            document.getElementById('filter').addEventListener('input', function () { page = 0; draw(); });
            document.getElementById('prev').addEventListener('click', function () { page--; draw(); });
            document.getElementById('next').addEventListener('click', function () { page++; draw(); });
            [['h-id', 'id'], ['h-customer', 'customer'], ['h-total', 'total']].forEach(function (h) { document.getElementById(h[0]).addEventListener('click', function () { dir = sortKey === h[1] ? -dir : 1; sortKey = h[1]; draw(); }); });
            draw();
            """));

        // ---------------------------------------------------------------- sign in
        Page("sign in", "/login", Doc("Sign in", """
            <h1>Sign in</h1>
            <form id="login"><label>User name <input id="user" name="user" autocomplete="off"></label>
            <label>Password <input id="password" name="password" type="password" autocomplete="off"></label>
            <button type="submit" id="login-button">Sign in</button></form>
            <p id="login-message" role="alert"></p><p>Use user <b>demo</b> and password <b>demo</b>.</p>
            """, """
            document.getElementById('login').addEventListener('submit', function (e) {
              e.preventDefault(); var m = document.getElementById('login-message'); m.textContent = 'Signing in…';
              fetch('{B}/api/login', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ username: document.getElementById('user').value, password: document.getElementById('password').value }) })
                .then(function (r) { if (r.ok) { sessionStorage.setItem('signedIn', document.getElementById('user').value); m.textContent = 'Welcome'; setTimeout(function () { location.href = '{B}/account'; }, 600); } else { m.textContent = 'Wrong user name or password'; } })
                .catch(function () { m.textContent = 'Could not reach the server'; });
            });
            """));
        Page("account", "/account", Doc("Account", """
            <h1 id="account-title">Your account</h1><p id="who"></p><p><button id="logout">Sign out</button></p>
            """, """
            var u = sessionStorage.getItem('signedIn');
            document.getElementById('who').textContent = u ? 'Signed in as ' + u : 'You are not signed in';
            if (!u) { document.getElementById('account-title').textContent = 'Please sign in'; }
            document.getElementById('logout').addEventListener('click', function () { sessionStorage.removeItem('signedIn'); location.href = '{B}/login'; });
            """));
        routes.Add(new MockRoute
        {
            Name = "Test site: sign in accepted", Method = "POST", Path = b + "/api/login",
            Conditions = [new MockCondition { Source = "json", Name = "username", Op = "equals", Value = "demo" }, new MockCondition { Source = "json", Name = "password", Op = "equals", Value = "demo" }],
            Response = new MockResponse { Body = "{\"ok\":true,\"user\":\"demo\"}", DelayMs = 400 }
        });
        routes.Add(new MockRoute { Name = "Test site: sign in refused", Method = "POST", Path = b + "/api/login", Response = new MockResponse { Status = 401, Body = "{\"error\":\"wrong user name or password\"}", DelayMs = 400 } });

        // ---------------------------------------------------------------- errors and redirects
        Page("errors", "/errors", Doc("Errors", """
            <h1>Errors, redirects and flaky answers</h1><ul>
            <li><a id="e404" href="{B}/status/404">A page that does not exist (404)</a></li>
            <li><a id="e500" href="{B}/status/500">Server error (500)</a></li>
            <li><a id="e503" href="{B}/status/503">Busy server (503 after 2 seconds)</a></li>
            <li><a id="redirect" href="{B}/redirect">Redirect to the form page (302)</a></li>
            <li><a id="flaky" href="{B}/status/flaky">Fails about every second time (500)</a></li>
            <li><a id="broken-image" href="{B}/broken-image">A page with an image that is missing</a></li></ul>
            """));
        Page("status 500", "/status/500", Doc("Server error", "<h1>500 Server error</h1><p id='error-text'>Something went wrong on the server.</p>"), status: 500);
        Page("status 503", "/status/503", Doc("Busy", "<h1>503 Service unavailable</h1><p id='error-text'>The server is busy, try again later.</p>"), status: 503, delayMs: 2000);
        Page("redirect", "/redirect", "", status: 302, headers: [new MockHeader { Name = "Location", Value = b + "/elements" }]);
        routes.Add(new MockRoute
        {
            Name = "Test site: flaky page", Method = "GET", Path = b + "/status/flaky", FailurePercent = 50,
            Response = new MockResponse { ContentType = "text/html; charset=utf-8", Body = Doc("Flaky", "<h1>It worked this time</h1>").Replace("{B}", b) }
        });
        Page("broken image", "/broken-image", Doc("Broken image", "<h1>Broken image</h1><img id='missing' alt='Missing picture' src='{B}/images/missing.png'><p id='after-image'>The text after the image.</p>"));

        // ---------------------------------------------------------------- downloads
        Page("downloads", "/downloads", Doc("Downloads", """
            <h1>Downloads</h1><ul>
            <li><a id="dl-text" href="{B}/files/report.txt" download>report.txt</a></li>
            <li><a id="dl-csv" href="{B}/files/orders.csv" download>orders.csv</a></li></ul>
            """));
        Page("download report", "/files/report.txt", "Test report\nLine two\nLine three\n", contentType: "text/plain; charset=utf-8",
            headers: [new MockHeader { Name = "Content-Disposition", Value = "attachment; filename=\"report.txt\"" }]);
        Page("download orders", "/files/orders.csv", "id,customer,total\n1001,Anna,120.50\n1002,Bo,75.00\n", contentType: "text/csv; charset=utf-8",
            headers: [new MockHeader { Name = "Content-Disposition", Value = "attachment; filename=\"orders.csv\"" }]);

        // ---------------------------------------------------------------- the slow shop lives under /slow
        routes.AddRange(MockRouteTemplates.SlowWebsite(b + "/slow"));
        return routes;
    }
}
