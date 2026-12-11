using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using Microsoft.Playwright;

namespace LoadTestingTool.Execution;

/// <summary>Finds the element the failed action worked on and draws a red border around it, so the failure screenshot shows where it went wrong.</summary>
public static class FailedElement
{
    /// <summary>
    /// The part of an action that names the element, as code: <c>await page2.Locator("#save").ClickAsync();</c> gives <c>page2.Locator("#save")</c>;
    /// <c>await Assertions.Expect(page.Locator("#s")).ToHaveTextAsync("x");</c> gives <c>page.Locator("#s")</c>. Null when the action has no such part.
    /// </summary>
    public static string? LocatorExpression(string code)
    {
        var lines = code.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("//")).ToList();
        var statement = lines.LastOrDefault(l => l.Contains("Async(", StringComparison.Ordinal)) ?? string.Empty;
        statement = Regex.Replace(statement, @"^(await\s+|var\s+\w+\s*=\s*await\s+)", string.Empty).TrimEnd(';', ' ');
        if (statement.Length == 0) return null;
        var expect = Regex.Match(statement, @"^(?:Assertions\.)?Expect\(");
        if (expect.Success)
        {
            var close = Closing(statement, expect.Length - 1);
            return close > 0 ? statement[expect.Length..close].Trim() : null;
        }
        // the last call that ends in Async( and closes at the very end of the statement: what comes before it is the element
        for (var at = statement.Length - 1; at > 0; at--)
        {
            if (statement[at] != '.') continue;
            var m = Regex.Match(statement[at..], @"^\.\w+Async\(");
            if (!m.Success) continue;
            var close = Closing(statement, at + m.Length - 1);
            if (close == statement.Length - 1) { var head = statement[..at]; return Regex.IsMatch(head, @"\b(Locator|GetBy\w+|Nth|First|Last|Filter)\b") ? head : null; }
        }
        return null;
    }

    private static int Closing(string text, int open)
    {
        var depth = 0; var inString = false;
        for (var i = open; i < text.Length; i++)
        {
            var c = text[i];
            if (inString) { if (c == '\\') i++; else if (c == '"') inString = false; continue; }
            if (c == '"') inString = true;
            else if (c == '(') depth++;
            else if (c == ')' && --depth == 0) return i;
        }
        return -1;
    }

    /// <summary>Outlines the element of an action (scrolled into view), runs <paramref name="shoot"/>, and puts the page back as it was. True when the element was outlined; the shot is taken either way.</summary>
    public static async Task<bool> ShootWithBorderAsync(string code, BrowserGlobals globals, ScriptOptions options, Func<Task> shoot)
    {
        ILocator? locator = null;
        try
        {
            var expression = LocatorExpression(code);
            if (expression is not null)
            {
                var tabs = Regex.Matches(expression, @"\bpage(\d+)\b").Select(m => int.Parse(m.Groups[1].Value)).Where(n => n >= 2).Distinct();
                var prefix = string.Concat(tabs.Select(n => $"var page{n} = Tab({n - 1});\n"));
                var value = await CSharpScript.EvaluateAsync<object?>(prefix + CSharpScriptStepExecutor.ExpandRuntimePlaceholders(expression), options, globals, typeof(BrowserGlobals));
                if (value is ILocator found && await found.CountAsync() > 0) locator = found.First;
            }
        }
        catch (Exception) { locator = null; }
        if (locator is null) { await shoot(); return false; }
        var drawn = false;
        try
        {
            await locator.EvaluateAsync("e => { e.scrollIntoView({block: 'center', inline: 'center'}); e.__tst = [e.style.outline, e.style.outlineOffset, e.style.boxShadow]; e.style.outline = '4px solid red'; e.style.outlineOffset = '2px'; e.style.boxShadow = '0 0 0 6px rgba(255,0,0,0.25)'; }", null, new() { Timeout = 2000 });
            drawn = true;
        }
        catch (Exception) { }
        try { await shoot(); }
        finally
        {
            if (drawn) try { await locator.EvaluateAsync("e => { if (e.__tst) { e.style.outline = e.__tst[0]; e.style.outlineOffset = e.__tst[1]; e.style.boxShadow = e.__tst[2]; } }", null, new() { Timeout = 2000 }); } catch (Exception) { }
        }
        return drawn;
    }

    /// <summary>Draws the border on the element of the failed action. False when it could not (no element in the action, element not on the page, or the page is gone).</summary>
    public static async Task<bool> MarkAsync(string code, BrowserGlobals globals, ScriptOptions options, CancellationToken cancel)
    {
        try
        {
            var expression = LocatorExpression(code);
            if (expression is null) return false;
            var tabs = Regex.Matches(expression, @"\bpage(\d+)\b").Select(m => int.Parse(m.Groups[1].Value)).Where(n => n >= 2).Distinct();
            var prefix = string.Concat(tabs.Select(n => $"var page{n} = Tab({n - 1});\n"));
            var value = await CSharpScript.EvaluateAsync<object?>(prefix + CSharpScriptStepExecutor.ExpandRuntimePlaceholders(expression), options, globals, typeof(BrowserGlobals), cancel);
            if (value is not ILocator locator || await locator.CountAsync() == 0) return false;
            await locator.First.EvaluateAsync("e => { e.scrollIntoView({block: 'center', inline: 'center'}); e.style.outline = '4px solid red'; e.style.outlineOffset = '2px'; e.style.boxShadow = '0 0 0 6px rgba(255,0,0,0.25)'; }", null, new() { Timeout = 3000 });
            return true;
        }
        catch (Exception) { return false; }
    }
}
