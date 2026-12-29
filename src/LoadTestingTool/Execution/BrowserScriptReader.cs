using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LoadTestingTool.Execution;

/// <summary>
/// The statement an action was read from. As long as the action still makes the line it made then (<see cref="Made"/>), the script keeps the statement exactly as it was written
/// (<see cref="Code"/>): opening and saving a recording changes nothing. <see cref="Lead"/> holds the person's own comment lines above it, which stay when the action is changed.
/// </summary>
public sealed record ActionSource(string Code, string Made, bool Checked, string Lead);

/// <summary>
/// Reads the lines of a saved Browser script back into recorded actions, so an old recording is edited as the list it was recorded as. A line is only taken when the action read from it
/// writes the same code again; anything else (a line written by hand) is left to be shown as code.
/// </summary>
public static class BrowserScriptReader
{
    private static readonly CSharpParseOptions Script = new(kind: SourceCodeKind.Script);

    /// <summary>The action a statement stands for, or null when it is not a line the recorder writes. <paramref name="opened"/> is the tab the action opened (0: none).</summary>
    public static RecordedAction? Read(string code, out int opened)
    {
        opened = 0;
        var root = (CompilationUnitSyntax)CSharpSyntaxTree.ParseText(code, Script).GetRoot();
        if (root.ContainsDiagnostics || root.Members.Count != 1 || root.Usings.Count > 0) return null;
        var lead = code[..root.Members[0].SpanStart].Trim();

        // var page2 = await page.RunAndWaitForPopupAsync(async () => { … });   the click inside is the action, and it opened a tab
        // (a declaration at the top of a script is a field)
        if (root.Members[0] is FieldDeclarationSyntax { Declaration.Variables: [{ Initializer.Value: AwaitExpressionSyntax { Expression: InvocationExpressionSyntax wrap } } variable] })
        {
            if (Member(wrap) is not ("RunAndWaitForPopupAsync", var opener) || PageOf(opener) is not { } from || PageOf(variable.Identifier.Text) is not { } tab || tab == 0) return null;
            if (wrap.ArgumentList.Arguments is not [{ Expression: ParenthesizedLambdaExpressionSyntax { Block.Statements: [var inner] } }]) return null;
            if (Action(inner, lead, inner.WithoutTrivia().ToString()) is not { Kind: "click" or "press" } action || action.Tab != from) return null;
            opened = tab;
            return action;
        }
        return root.Members[0] is GlobalStatementSyntax { Statement: var statement } ? Action(statement, lead, code[statement.SpanStart..].Trim()) : null;
    }

    /// <summary>True for <c>var page2 = context.Pages[1];</c>: a tab that opened by itself.</summary>
    public static int? OpenedByItself(string code) =>
        Regex.Match(code.Trim(), @"^var page(\d+) = context\.Pages\[(\d+)\];$") is { Success: true } m && int.Parse(m.Groups[1].Value) == int.Parse(m.Groups[2].Value) + 1 ? int.Parse(m.Groups[2].Value) : null;

    /// <summary>The locator an expression writes (<c>page.GetByRole(…).Nth(1)</c>); one the recorder would not write itself is kept as it is (strategy <c>raw</c>). Null: not an element of a page.</summary>
    public static RecordedLocator? Locator(string expression) => Locator(SyntaxFactory.ParseExpression(expression, options: Script));

    private static RecordedAction? Action(StatementSyntax statement, string lead, string code)
    {
        var (inner, isCheck) = (statement, false);
        // await Check("name", async () => await …, element);
        if (Call(statement) is { Expression: IdentifierNameSyntax { Identifier.Text: "Check" } } check)
        {
            if (check.ArgumentList.Arguments is not [_, { Expression: ParenthesizedLambdaExpressionSyntax { ExpressionBody: { } body } }, ..]) return null;
            inner = SyntaxFactory.ParseStatement(body.WithoutTrivia() + ";", options: Script);
            isCheck = true;
        }
        foreach (var candidate in Candidates(inner))
        {
            var action = candidate.Locator is { } l ? candidate with { Tab = l.Tab } : candidate;
            if (isCheck && (!BrowserCode.IsCheck(action.Kind) || !SameElement(statement, action))) continue;
            if (Plain(Retitled(BrowserCode.Line(action), inner)) != Plain(inner.WithoutTrivia().ToString())) continue;
            return action with { Source = new ActionSource(code, BrowserCode.Line(action, isCheck), isCheck, lead) };
        }
        return null;
    }

    /// <summary>The element handed to <c>Check</c> (for the frame drawn on the page) is the one that is checked.</summary>
    private static bool SameElement(StatementSyntax check, RecordedAction action) =>
        Call(check)!.ArgumentList.Arguments is var a && (a.Count == 2 ? action.Locator is null : a.Count == 3 && action.Locator is { } l && Plain(a[2].Expression.ToString()) == Plain(l.Code));

    /// <summary>The title of a <c>Timed</c> line is a description, which may have been worded differently: the one in the script counts.</summary>
    private static string Retitled(string made, StatementSyntax statement) =>
        Call(statement) is { Expression: IdentifierNameSyntax { Identifier.Text: "Timed" } } original && original.ArgumentList.Arguments.Count > 0
        && Call(SyntaxFactory.ParseStatement(made, options: Script)) is { } now && now.ArgumentList.Arguments.Count > 0
            ? made.Replace(now.ArgumentList.Arguments[0].ToString(), original.ArgumentList.Arguments[0].ToString()) : made;

    private static string Plain(string code) => CSharpSyntaxTree.ParseText(code, Script).GetRoot().NormalizeWhitespace().ToFullString().Trim();

    private static InvocationExpressionSyntax? Call(StatementSyntax statement) => statement is ExpressionStatementSyntax { Expression: var e } ? (e is AwaitExpressionSyntax a ? a.Expression : e) as InvocationExpressionSyntax : null;

    private static (string? Name, ExpressionSyntax? On) Member(InvocationExpressionSyntax call) => call.Expression switch
    {
        MemberAccessExpressionSyntax m => (m.Name.Identifier.Text, m.Expression), IdentifierNameSyntax i => (i.Identifier.Text, null), _ => (null, null),
    };

    private static int? PageOf(ExpressionSyntax? e) => e is IdentifierNameSyntax i ? PageOf(i.Identifier.Text) : null;
    private static int? PageOf(string name) => name == "page" ? 0 : Regex.Match(name, @"^page([2-9]|[1-9]\d+)$") is { Success: true } m ? int.Parse(m.Groups[1].Value) - 1 : null;

    private static string? Text(ExpressionSyntax? e) => e is LiteralExpressionSyntax { Token.Value: string s } ? s : null;
    private static ExpressionSyntax? Arg(InvocationExpressionSyntax call, int i) => i < call.ArgumentList.Arguments.Count ? call.ArgumentList.Arguments[i].Expression : null;

    /// <summary>A recorded value: the text itself, or the request column <c>Runtime.Text("column")</c> reads.</summary>
    private static (string Value, string Column)? Value(ExpressionSyntax? e) =>
        Text(e) is { } text ? (text, string.Empty)
        : e is InvocationExpressionSyntax c && c.Expression.ToString() == "Runtime.Text" && c.ArgumentList.Arguments.Count == 1 && Text(Arg(c, 0)) is { } column ? (string.Empty, column) : null;

    private static RecordedAction? With(string kind, RecordedLocator? locator, (string Value, string Column)? value, string extra = "", int tab = 0) =>
        value is { } v ? new RecordedAction(kind, locator, v.Value, v.Column, extra, tab) : null;

    /// <summary>What the statement could be. Each is checked afterwards by writing it again, so a guess that is not right costs nothing.</summary>
    private static IEnumerable<RecordedAction> Candidates(StatementSyntax statement) => Guesses(statement).OfType<RecordedAction>();

    private static IEnumerable<RecordedAction?> Guesses(StatementSyntax statement)
    {
        if (statement is TryStatementSyntax)
        {
            var quiet = Regex.Match(statement.ToString(), @"await (page\d*)\.WaitForLoadStateAsync\(LoadState\.NetworkIdle, new\(\) \{ Timeout = (\d+) \}\)");
            if (quiet.Success && PageOf(quiet.Groups[1].Value) is { } p) yield return new RecordedAction("waitidle", null, (int.Parse(quiet.Groups[2].Value, CultureInfo.InvariantCulture) / 1000).ToString(CultureInfo.InvariantCulture), Tab: p);
            yield break;
        }
        if (Call(statement) is not { } call) yield break;
        var (name, on) = Member(call);
        var page = PageOf(on);
        var element = page is null && on is not null ? Locator(on) : null;
        ExpressionSyntax? A(int i) => Arg(call, i);

        if (on is null)
        {
            switch (name)
            {
                case "AnswerDialog": yield return new RecordedAction("dialog", Extra: A(0)?.ToString() == "false" ? "dismiss" : "accept"); break;
                case "Note" or "Manual": yield return With(name.ToLowerInvariant(), Locator(A(0)), Value(A(1))); break;
                case "Drag" when Locator(A(0)) is { } from && Locator(A(1)) is { } to: yield return new RecordedAction("drag", from, string.Join(",", call.ArgumentList.Arguments.Skip(2).Select(a => a.ToString())), To: to); break;
                case "Timed":
                    var limit = A(1)?.ToString() ?? string.Empty; var waited = A(2)?.ToString() ?? string.Empty;
                    if (waited.Contains("NetworkIdle", StringComparison.Ordinal)) { if (Regex.Match(waited, @"await (page\d*)\.") is { Success: true } w && PageOf(w.Groups[1].Value) is { } on2) yield return new RecordedAction("withinidle", null, limit, Tab: on2); }
                    else if (Locator(A(3)) is { } watched) yield return new RecordedAction(waited.Contains("Hidden", StringComparison.Ordinal) ? "withingone" : "withinvisible", watched, limit);
                    break;
                case "ExpectArea" when PageOf(A(0)) is { } p && Text(A(1)) is { } area && Text(A(2)) is { } where: yield return new RecordedAction("expectarea", null, area, Extra: where, Tab: p); break;
                case "ExpectImage" when PageOf(A(0)) is { } p && Text(A(1)) is { } image && Text(A(2)) is { } place: yield return new RecordedAction("expectimage", A(3) is null ? null : Locator(A(3)), image, Extra: place, Tab: p); break;
                case "ExpectColour": yield return With("expectcolour", Locator(A(0)), Value(A(1)), Text(A(2)) ?? string.Empty); break;
                case "ExpectItems": yield return With(ListKind(Text(A(2))), Locator(A(0)), Value(A(3)), Text(A(1)) ?? string.Empty); break;
                case "Capture" when Text(A(0)) is { } output: foreach (var read in Captured(A(1), Locator(A(2)))) yield return read with { Output = output }; break;
            }
            yield break;
        }
        if (on.ToString() == "Task" && name == "Delay")
        {
            if (A(0) is LiteralExpressionSyntax { Token.Value: int ms }) yield return new RecordedAction("pause", null, ms.ToString(CultureInfo.InvariantCulture));
            else if (A(0) is InvocationExpressionSyntax parse && parse.Expression.ToString() == "int.Parse") yield return With("pause", null, Value(Arg(parse, 0)));
            yield break;
        }
        if (on is InvocationExpressionSyntax expect && expect.Expression.ToString() == "Assertions.Expect") { foreach (var guess in Expected(name, Arg(expect, 0), call)) yield return guess; yield break; }
        if (page is { } tab)
        {
            if (name == "GotoAsync") yield return With("goto", null, Value(A(0)), tab: tab);
            else if (name == "WaitForURLAsync") yield return With("waiturl", null, Value(Escaped(A(0))), tab: tab);
            yield break;
        }
        if (element is null) yield break;
        switch (name)
        {
            case "ClickAsync": yield return new RecordedAction("click", element); break;
            case "CheckAsync": yield return new RecordedAction("check", element); break;
            case "UncheckAsync": yield return new RecordedAction("uncheck", element); break;
            case "FillAsync": yield return With("fill", element, Value(A(0))); break;
            case "SelectOptionAsync": yield return With("select", element, Value(A(0))); break;
            case "PressAsync": yield return With("press", element, Value(A(0))); break;
            case "WaitForAsync": yield return new RecordedAction(A(0) is null ? "waitvisible" : "waithidden", element); break;
            case "SetInputFilesAsync":
                yield return A(0) switch
                {
                    InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "Files" } } files => With("upload", element, Value(Arg(files, 0))),
                    ImplicitArrayCreationExpressionSyntax many when many.Initializer.Expressions.Select(Text).ToList() is var paths && paths.All(f => f is not null) => new RecordedAction("upload", element, string.Join("|", paths)),
                    var one => With("upload", element, Value(one)),
                };
                break;
        }
    }

    private static string ListKind(string? what) => what switch { "values" => "expectvalues", "selected" => "expectselected", _ => "expectitems" };

    /// <summary>The text inside <c>new Regex(Regex.Escape(…))</c>.</summary>
    private static ExpressionSyntax? Escaped(ExpressionSyntax? e) => Pattern(e) is InvocationExpressionSyntax c && c.Expression.ToString() == "Regex.Escape" ? Arg(c, 0) : null;
    private static ExpressionSyntax? Pattern(ExpressionSyntax? e) => e is ObjectCreationExpressionSyntax { ArgumentList.Arguments: [var only] } made && made.Type.ToString() == "Regex" ? only.Expression : null;

    private static IEnumerable<RecordedAction?> Expected(string? name, ExpressionSyntax? about, InvocationExpressionSyntax call)
    {
        var value = Value(Arg(call, 0));
        if (PageOf(about) is { } tab)
        {
            if (name == "ToHaveURLAsync") { yield return With("expecturlis", null, value, tab: tab); yield return With("seeurl", null, Value(Escaped(Arg(call, 0))), tab: tab); }
            if (name == "ToHaveTitleAsync") { yield return With("expecttitleis", null, value, tab: tab); yield return With("seetitle", null, Value(Escaped(Arg(call, 0))), tab: tab); }
            yield break;
        }
        if (name == "ToBeVisibleAsync" && about is InvocationExpressionSyntax shown && Member(shown) is ("GetByText", var where) && PageOf(where) is { } p) yield return With("seetext", null, Value(Arg(shown, 0)), tab: p);
        if (Locator(about) is not { } element) yield break;
        var options = call.ArgumentList.Arguments.Count > 0;
        switch (name)
        {
            case "ToBeVisibleAsync": yield return new RecordedAction("expectvisible", element); break;
            case "ToBeHiddenAsync": yield return new RecordedAction("expecthidden", element); break;
            case "ToBeEnabledAsync": yield return new RecordedAction("expectenabled", element); break;
            case "ToBeDisabledAsync": yield return new RecordedAction("expectdisabled", element); break;
            case "ToBeEditableAsync": yield return new RecordedAction(options ? "expectreadonly" : "expecteditable", element); break;
            case "ToBeCheckedAsync": yield return new RecordedAction(options ? "expectunchecked" : "expectchecked", element); break;
            case "ToBeEmptyAsync": yield return new RecordedAction("expectempty", element); break;
            case "ToHaveValueAsync": yield return With("expectvalue", element, value); break;
            case "ToHaveTextAsync": yield return With("expecttext", element, value); yield return With("expectmatch", element, Value(Pattern(Arg(call, 0)))); break;
            case "ToContainTextAsync": yield return With("expectcontains", element, value); break;
            case "ToHaveAttributeAsync": yield return With("expectattr", element, Value(Arg(call, 1)), Text(Arg(call, 0)) ?? string.Empty); break;
            case "ToHaveCountAsync": foreach (var (inside, selector) in Counted(about, element)) yield return new RecordedAction("expectcount", inside, Arg(call, 0)?.ToString() ?? "0", Extra: selector); break;
        }
    }

    /// <summary><c>list.Locator("li")</c> counts the li's in the list; <c>page.Locator("li")</c> is the element itself.</summary>
    private static IEnumerable<(RecordedLocator, string)> Counted(ExpressionSyntax? counted, RecordedLocator whole)
    {
        if (counted is InvocationExpressionSyntax c && Member(c) is ("Locator", { } holder) && Text(Arg(c, 0)) is { } selector && Locator(holder) is { } list) yield return (list, selector);
        yield return (whole, string.Empty);
    }

    /// <summary>The checks that read their value for a response column (see <c>BrowserCode.CaptureLine</c>).</summary>
    private static IEnumerable<RecordedAction> Captured(ExpressionSyntax? read, RecordedLocator? element)
    {
        var text = read?.ToString() ?? string.Empty;
        var page = Regex.Match(text, @"^(?:await )?(page\d*)\.") is { Success: true } m && PageOf(m.Groups[1].Value) is { } tab ? tab : 0;
        if (element is null) { foreach (var kind in new[] { "expecturlis", "expecttitleis", "seetext" }) yield return new RecordedAction(kind, Tab: page); yield break; }
        foreach (var kind in new[] { "expectvisible", "expecthidden", "expectenabled", "expectdisabled", "expecteditable", "expectreadonly", "expectchecked", "expectunchecked", "expectempty", "expectvalue", "expecttext", "expectcount" }) yield return new RecordedAction(kind, element);
        foreach (var literal in read!.DescendantNodes().OfType<LiteralExpressionSyntax>().Select(Text).OfType<string>().Distinct())
            foreach (var kind in new[] { "expectattr", "expectcolour", "expectcount", "expectitems", "expectvalues", "expectselected" }) yield return new RecordedAction(kind, element, Extra: literal);
    }

    private static RecordedLocator? Locator(ExpressionSyntax? e)
    {
        if (e is not InvocationExpressionSyntax and not MemberAccessExpressionSyntax) return null;
        var whole = e.WithoutTrivia().ToString();
        if (!Regex.IsMatch(whole, @"^page\d*\b")) return null;
        int? index = null;
        var at = e;
        if (at is MemberAccessExpressionSyntax { Name.Identifier.Text: "First" } first) { index = 0; at = first.Expression; }
        else if (at is InvocationExpressionSyntax nth && Member(nth) is ("Nth", { } before) && Arg(nth, 0) is LiteralExpressionSyntax { Token.Value: int n }) { index = n; at = before; }
        if (at is InvocationExpressionSyntax find && Member(find) is ({ } way, { } on))
        {
            var frames = new List<string>();
            while (on is InvocationExpressionSyntax frame && Member(frame) is ("FrameLocator", { } outer) && Text(Arg(frame, 0)) is { } selector) { frames.Insert(0, selector); on = outer; }
            if (PageOf(on) is { } tab)
            {
                var named = Arg(find, 1) is ImplicitObjectCreationExpressionSyntax { Initializer.Expressions: var set } ? set.OfType<AssignmentExpressionSyntax>().FirstOrDefault(s => s.Left.ToString() == "Name")?.Right : null;
                var strategy = way switch { "GetByRole" => "role", "GetByLabel" => "label", "GetByPlaceholder" => "placeholder", "GetByTestId" => "testid", "GetByText" => "text", "Locator" => "css", _ => null };
                var found = strategy is null ? null : strategy == "role"
                    ? new RecordedLocator("role", Text(named) ?? string.Empty, (Arg(find, 0) as MemberAccessExpressionSyntax)?.Name.Identifier.Text.ToLowerInvariant(), frames.Count > 0 ? frames : null, index, tab)
                    : new RecordedLocator(strategy, Text(Arg(find, 0)) ?? string.Empty, null, frames.Count > 0 ? frames : null, index, tab);
                if (found is not null && Plain(found.Code) == Plain(whole)) return found;
            }
        }
        return PageOf(Regex.Match(whole, @"^page\d*").Value) is { } own ? new RecordedLocator("raw", whole, Tab: own) : null;
    }
}
