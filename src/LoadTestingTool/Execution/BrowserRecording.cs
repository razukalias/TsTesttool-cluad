using System.Text;
using System.Text.Json;
using Microsoft.Playwright;

namespace LoadTestingTool.Execution;

/// <summary>How an element is found: the strategy and the text that goes with it (role + name, label, placeholder, test id, text or a CSS selector).</summary>
public sealed record RecordedLocator(string Strategy, string Value, string? Role = null, IReadOnlyList<string>? Frames = null)
{
    /// <summary>What the locator methods are called on: the page, or <c>page.FrameLocator("iframe[name=\"pay\"]")…</c> for an element inside frames.</summary>
    public string Root => Frames is { Count: > 0 } ? "page" + string.Concat(Frames.Select(f => $".FrameLocator({BrowserCode.Literal(f)})")) : "page";

    /// <summary>The Playwright C# that finds the element, e.g. <c>page.GetByRole(AriaRole.Button, new() { Name = "Login" })</c>.</summary>
    public string Code => Strategy switch
    {
        "role" => $"{Root}.GetByRole(AriaRole.{RoleName(Role)}{(Value.Length == 0 ? string.Empty : $", new() {{ Name = {BrowserCode.Literal(Value)} }}")})",
        "label" => $"{Root}.GetByLabel({BrowserCode.Literal(Value)})",
        "placeholder" => $"{Root}.GetByPlaceholder({BrowserCode.Literal(Value)})",
        "testid" => $"{Root}.GetByTestId({BrowserCode.Literal(Value)})",
        "text" => $"{Root}.GetByText({BrowserCode.Literal(Value)})",
        _ => $"{Root}.Locator({BrowserCode.Literal(Value)})",
    };

    private static string RoleName(string? role)
    {
        var text = (role ?? "button").Trim();
        return text.Length == 0 ? "Button" : string.Concat(text.Split('-', ' ').Select(w => char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant()));
    }
}

/// <summary>One step of a recording: <c>goto</c>, <c>click</c>, <c>fill</c>, <c>check</c>, <c>uncheck</c>, <c>select</c>, <c>press</c> or a check (<c>seetext</c>, <c>seeurl</c>, <c>seetitle</c>).</summary>
public sealed record RecordedAction(string Kind, RecordedLocator? Locator = null, string Value = "", string Column = "")
{
    /// <summary>A short description for the list: "Click button 'Login'".</summary>
    public string Describe()
    {
        var target = Locator is null ? string.Empty : Locator.Strategy switch
        {
            "role" => $"{Locator.Role} '{Locator.Value}'", "label" => $"field '{Locator.Value}'", "placeholder" => $"field '{Locator.Value}'",
            "testid" => $"test id '{Locator.Value}'", "text" => $"text '{Locator.Value}'", _ => Locator.Value,
        };
        var shown = Column.Length > 0 ? $"_{Column}_" : $"'{Value}'";
        return Kind switch
        {
            "goto" => $"Open {Value}", "click" => $"Click {target}", "fill" => $"Type {shown} in {target}", "check" => $"Tick {target}", "uncheck" => $"Untick {target}",
            "select" => $"Choose {shown} in {target}", "press" => $"Press {Value} in {target}",
            "seetext" => $"Check the page shows '{Value}'", "seeurl" => $"Check the address contains '{Value}'", "seetitle" => $"Check the title contains '{Value}'",
            _ => Kind,
        };
    }
}

/// <summary>Turns recorded actions into the Playwright C# a Browser step runs. A value taken from a request column becomes <c>Runtime.Text("column")</c>.</summary>
public static class BrowserCode
{
    /// <summary>A CSS selector for the iframe element that holds a frame: by its name, else by the start of its address.</summary>
    public static string FrameSelector(string name, string url)
    {
        if (name.Trim().Length > 0) return $"iframe[name=\"{name.Replace("\"", "\\\"")}\"]";
        var clean = url.Split('?', '#')[0];
        return clean.Length == 0 || clean.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ? "iframe" : $"iframe[src*=\"{clean[(clean.IndexOf("//", StringComparison.Ordinal) is var i and >= 0 ? i + 2 : 0)..].Replace("\"", "")}\"]";
    }

    public static string Literal(string value)
    {
        var text = new StringBuilder("\"");
        foreach (var c in value)
            text.Append(c switch { '\\' => "\\\\", '"' => "\\\"", '\n' => "\\n", '\r' => "\\r", '\t' => "\\t", _ when c < ' ' => $"\\u{(int)c:x4}", _ => c.ToString() });
        return text.Append('"').ToString();
    }

    private static string ValueOf(RecordedAction a) => a.Column.Trim().Length > 0 ? $"Runtime.Text({Literal(a.Column.Trim())})" : Literal(a.Value);

    public static string Line(RecordedAction a)
    {
        var loc = a.Locator?.Code ?? "page.Locator(\"body\")";
        return a.Kind switch
        {
            "goto" => $"await page.GotoAsync({ValueOf(a)});",
            "click" => $"await {loc}.ClickAsync();",
            "fill" => $"await {loc}.FillAsync({ValueOf(a)});",
            "check" => $"await {loc}.CheckAsync();",
            "uncheck" => $"await {loc}.UncheckAsync();",
            "select" => $"await {loc}.SelectOptionAsync({ValueOf(a)});",
            "press" => $"await {loc}.PressAsync({Literal(a.Value)});",
            "seetext" => $"await Assertions.Expect(page.GetByText({ValueOf(a)})).ToBeVisibleAsync();",
            "seeurl" => $"await Assertions.Expect(page).ToHaveURLAsync(new Regex(Regex.Escape({ValueOf(a)})));",
            "seetitle" => $"await Assertions.Expect(page).ToHaveTitleAsync(new Regex(Regex.Escape({ValueOf(a)})));",
            _ => $"// {a.Kind}",
        };
    }

    public static string Generate(IEnumerable<RecordedAction> actions)
    {
        var lines = actions.Select(Line).ToList();
        return lines.Count == 0 ? "// Nothing recorded yet." : string.Join(Environment.NewLine, lines);
    }

    /// <summary>Reads what the page script reports: <c>{"kind":"click","strategy":"role","role":"button","value":"Login"}</c>.</summary>
    public static RecordedAction? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string Get(string name) => root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? string.Empty : string.Empty;
            var kind = Get("kind");
            if (kind.Length == 0) return null;
            var locator = Get("strategy").Length == 0 ? null : new RecordedLocator(Get("strategy"), Get("value"), Get("role").Length == 0 ? null : Get("role"));
            // a password is never written into the script: its value is read from a request column (named password) when the step runs
            return new RecordedAction(kind, locator, Get("secret") == "true" ? string.Empty : Get("text"), Get("secret") == "true" ? "password" : string.Empty);
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>
/// Opens a visible browser and reports what the person does in it as <see cref="RecordedAction"/>s: clicks, typing, ticking, choosing and Enter. A small script in every page
/// works out the best locator (test id, role and name, label, placeholder, id, then a CSS path).
/// </summary>
public sealed class BrowserRecorder : IAsyncDisposable
{
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private IBrowserContext? _context;
    private string? _lastFill;
    private bool _stopping;

    /// <summary>Raised for each action, on a background thread.</summary>
    public event Action<RecordedAction>? Recorded;
    /// <summary>Raised when the person closes the browser window.</summary>
    public event Action? Closed;

    public async Task StartAsync(string url, string browserName = "chromium", string? channel = null)
    {
        _playwright = await Playwright.CreateAsync();
        var type = browserName.Trim().ToLowerInvariant() switch { "firefox" => _playwright.Firefox, "webkit" => _playwright.Webkit, _ => _playwright.Chromium };
        _browser = await type.LaunchAsync(new BrowserTypeLaunchOptions { Headless = false, Channel = string.IsNullOrWhiteSpace(channel) ? null : channel });
        _context = await _browser.NewContextAsync(new BrowserNewContextOptions { ViewportSize = ViewportSize.NoViewport });
        await _context.ExposeBindingAsync("__tstRecord", (BindingSource source, string json) =>
        {
            if (BrowserCode.Parse(json) is not { } parsed) return;
            var frames = new List<string>();
            for (var frame = source.Frame; frame is { ParentFrame: not null }; frame = frame.ParentFrame) frames.Insert(0, BrowserCode.FrameSelector(frame.Name, frame.Url));
            var action = frames.Count > 0 && parsed.Locator is { } found ? parsed with { Locator = found with { Frames = frames } } : parsed;
            // typing then Enter reports the same fill twice (the Enter and the later change): keep one
            var key = action.Kind == "fill" ? BrowserCode.Line(action) : null;
            if (key is not null && key == _lastFill) return;
            if (action.Kind != "press") _lastFill = key;
            Recorded?.Invoke(action);
        });
        await _context.AddInitScriptAsync(RecorderScript);
        _browser.Disconnected += (_, _) => { if (!_stopping) Closed?.Invoke(); };
        var page = await _context.NewPageAsync();
        if (url.Trim().Length > 0)
        {
            Recorded?.Invoke(new RecordedAction("goto", null, url.Trim()));
            await page.GotoAsync(url.Trim());
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stopping = true;
        try { if (_browser is not null) await _browser.CloseAsync(); } catch (PlaywrightException) { }
        _playwright?.Dispose();
    }

    /// <summary>Runs in every page and frame of the recorded browser.</summary>
    public const string RecorderScript = """
        (() => {
          if (window.__tstRecorderOn) return; window.__tstRecorderOn = true;
          const send = o => { try { window.__tstRecord(JSON.stringify(o)); } catch (e) {} };
          const clean = t => (t || '').replace(/\s+/g, ' ').trim();
          const roleOf = el => {
            const explicit = el.getAttribute('role'); if (explicit) return explicit;
            const tag = el.tagName.toLowerCase(), type = (el.getAttribute('type') || 'text').toLowerCase();
            if (tag === 'a' && el.hasAttribute('href')) return 'link';
            if (tag === 'button' || (tag === 'input' && ['button','submit','reset'].includes(type))) return 'button';
            if (tag === 'input' && type === 'checkbox') return 'checkbox';
            if (tag === 'input' && type === 'radio') return 'radio';
            if (tag === 'select') return 'combobox';
            if (tag === 'textarea' || (tag === 'input' && !['hidden','file','image','range','color'].includes(type))) return 'textbox';
            if (/^h[1-6]$/.test(tag)) return 'heading';
            return '';
          };
          const labelOf = el => {
            if (el.getAttribute('aria-label')) return clean(el.getAttribute('aria-label'));
            if (el.id) { const l = document.querySelector('label[for="' + CSS.escape(el.id) + '"]'); if (l) return clean(l.innerText); }
            const wrap = el.closest('label'); if (wrap) return clean(wrap.innerText);
            return '';
          };
          const cssPath = el => {
            const parts = [];
            for (let n = el, depth = 0; n && n.nodeType === 1 && depth < 4; n = n.parentElement, depth++) {
              if (n.id && !/\d{3,}/.test(n.id)) { parts.unshift('#' + CSS.escape(n.id)); break; }
              let part = n.tagName.toLowerCase();
              const same = n.parentElement ? [...n.parentElement.children].filter(c => c.tagName === n.tagName) : [];
              if (same.length > 1) part += ':nth-of-type(' + (same.indexOf(n) + 1) + ')';
              parts.unshift(part);
            }
            return parts.join(' > ');
          };
          const locate = el => {
            for (const attr of ['data-testid','data-test','data-qa','data-cy']) { const v = el.getAttribute(attr); if (v) return { strategy: 'testid', value: v }; }
            const role = roleOf(el), tag = el.tagName.toLowerCase();
            if (['button','link','heading','checkbox','radio'].includes(role)) {
              const name = clean(el.getAttribute('aria-label') || labelOf(el) || el.innerText || el.value || el.title);
              if (name && name.length <= 60) return { strategy: 'role', role, value: name };
            }
            if (['textbox','combobox','checkbox','radio'].includes(role)) {
              const label = labelOf(el); if (label) return { strategy: 'label', value: label };
              if (el.placeholder) return { strategy: 'placeholder', value: el.placeholder };
            }
            if (el.id && !/\d{3,}/.test(el.id)) return { strategy: 'css', value: '#' + CSS.escape(el.id) };
            if (!role) { const text = clean(el.innerText); if (text && text.length <= 40 && el.children.length === 0) return { strategy: 'text', value: text }; }
            return { strategy: 'css', value: cssPath(el) };
          };
          const clickable = el => el.closest('a[href], button, input[type=button], input[type=submit], input[type=reset], [role=button], [role=link], [role=menuitem], [role=tab], summary') || el;
          const isField = el => ['INPUT','TEXTAREA','SELECT'].includes(el.tagName);
          document.addEventListener('click', e => {
            const el = e.composedPath()[0]; if (!(el instanceof Element)) return;
            const target = clickable(el);
            if (target.tagName === 'SELECT' || target.tagName === 'OPTION' || (target.tagName === 'TEXTAREA')) return;
            if (target.tagName === 'INPUT' && !['button','submit','reset','image'].includes((target.type || '').toLowerCase())) return;   // fields are recorded by what is typed or ticked
            send({ kind: 'click', ...locate(target) });
          }, true);
          document.addEventListener('change', e => {
            const el = e.composedPath()[0]; if (!(el instanceof Element) || !isField(el)) return;
            const type = (el.type || '').toLowerCase();
            if (el.tagName === 'SELECT') send({ kind: 'select', ...locate(el), text: el.selectedOptions[0] ? (el.selectedOptions[0].label || el.value) : el.value });
            else if (type === 'checkbox') send({ kind: el.checked ? 'check' : 'uncheck', ...locate(el) });
            else if (type === 'radio') send({ kind: 'check', ...locate(el) });
            else if (type !== 'file') send({ kind: 'fill', ...locate(el), text: type === 'password' ? '' : el.value, secret: type === 'password' ? 'true' : '' });
          }, true);
          document.addEventListener('keydown', e => {
            const el = e.composedPath()[0]; if (!(el instanceof Element)) return;
            if (e.key === 'Enter' && isField(el) && el.tagName !== 'TEXTAREA' && ['text','password','email','search','tel','url','number'].includes((el.type || 'text').toLowerCase())) {
              const secret = (el.type || '').toLowerCase() === 'password';
              send({ kind: 'fill', ...locate(el), text: secret ? '' : el.value, secret: secret ? 'true' : '' });
              send({ kind: 'press', ...locate(el), text: 'Enter' });
            }
          }, true);
        })();
        """;
}
