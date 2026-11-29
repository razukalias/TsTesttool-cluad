using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace LoadTestingTool.UI.Manual;

/// <summary>
/// Turns one manual page (Markdown) into controls: headings, paragraphs, lists, tables, code blocks, links and the
/// "&gt; **Tip:** / **Warning:** / **Example:** / **Note:**" boxes. Only what the manual needs, so the look is decided here, in one place.
/// </summary>
public sealed class ManualRenderer
{
    private static readonly IBrush Text = DashboardStyle.Brush("#E3EDF9");
    private static readonly IBrush Heading = DashboardStyle.Brush("#FFFFFF");
    private static readonly IBrush CodeBack = DashboardStyle.Brush("#0B1622");
    private static readonly IBrush CodeText = DashboardStyle.Brush("#BFE3FF");
    private static readonly IBrush LinkColor = DashboardStyle.Brush("#6DB6FF");

    private readonly Action<string> _navigate;

    /// <summary>Where each "## " section starts, so a link or a search hit can scroll to it.</summary>
    public Dictionary<string, Control> Anchors { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="navigate">Called with a link target: <c>page.md</c>, <c>page.md#section</c> or <c>#section</c>; an http(s) link is opened by the system.</param>
    public ManualRenderer(Action<string> navigate) => _navigate = navigate;

    public Control Render(ManualPage page)
    {
        Anchors.Clear();
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 8, 24) };
        var lines = page.Text.Split('\n');
        for (var i = 0; i < lines.Length;)
        {
            var line = lines[i];
            if (line.Trim().Length == 0) { i++; continue; }
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                var code = new List<string>();
                for (i++; i < lines.Length && !lines[i].StartsWith("```", StringComparison.Ordinal); i++) code.Add(lines[i]);
                i++;
                panel.Children.Add(CodeBlock(string.Join("\n", code)));
            }
            else if (line.StartsWith("#", StringComparison.Ordinal))
            {
                var level = line.TakeWhile(c => c == '#').Count();
                var text = line[level..].Trim();
                var block = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, Foreground = Heading, TextWrapping = TextWrapping.Wrap,
                    FontSize = level == 1 ? 26 : level == 2 ? 19 : 15, Margin = new Thickness(0, level == 1 ? 0 : level == 2 ? 20 : 10, 0, 2) };
                if (level == 2) { Anchors[ManualLibrary.Slug(text)] = block; panel.Children.Add(new StackPanel { Children = { block, new Border { Height = 1, Background = DashboardStyle.Line, Margin = new Thickness(0, 4, 0, 0) } } }); Anchors[ManualLibrary.Slug(text)] = block; }
                else panel.Children.Add(block);
                i++;
            }
            else if (line.TrimStart().StartsWith("|", StringComparison.Ordinal))
            {
                var rows = new List<string>();
                for (; i < lines.Length && lines[i].TrimStart().StartsWith("|", StringComparison.Ordinal); i++) rows.Add(lines[i].Trim());
                panel.Children.Add(Table(rows));
            }
            else if (line.StartsWith(">", StringComparison.Ordinal))
            {
                var quote = new List<string>();
                for (; i < lines.Length && lines[i].StartsWith(">", StringComparison.Ordinal); i++) quote.Add(lines[i].TrimStart('>').Trim());
                panel.Children.Add(Callout(string.Join(" ", quote)));
            }
            else if (Regex.IsMatch(line, @"^\s*([*-]|\d+\.)\s+"))
            {
                var items = new List<string>();
                for (; i < lines.Length && Regex.IsMatch(lines[i], @"^\s*([*-]|\d+\.)\s+"); i++) items.Add(lines[i]);
                panel.Children.Add(List(items));
            }
            else
            {
                var text = new List<string>();
                for (; i < lines.Length && lines[i].Trim().Length > 0 && !lines[i].StartsWith("#") && !lines[i].StartsWith("```") && !lines[i].TrimStart().StartsWith("|") && !lines[i].StartsWith(">") && !Regex.IsMatch(lines[i], @"^\s*([*-]|\d+\.)\s+"); i++) text.Add(lines[i].Trim());
                panel.Children.Add(Paragraph(string.Join(" ", text)));
            }
        }
        return panel;
    }

    private Control Paragraph(string markdown, double size = 13.5) => Inline(markdown, size, Text);

    private Control CodeBlock(string code) => new Border
    {
        Background = CodeBack, BorderBrush = DashboardStyle.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8),
        Child = new SelectableTextBlock { Text = code, FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace"), FontSize = 12.5, Foreground = CodeText }
    };

    private Control Callout(string markdown)
    {
        var match = Regex.Match(markdown, @"^\*\*(Tip|Warning|Example|Note)[:.]?\*\*:?\s*", RegexOptions.IgnoreCase);
        var kind = match.Success ? match.Groups[1].Value.ToLowerInvariant() : "note";
        var body = match.Success ? markdown[match.Length..] : markdown;
        var (accent, label) = kind switch { "tip" => ("#39D39B", "TIP"), "warning" => ("#FFB454", "WARNING"), "example" => ("#6DB6FF", "EXAMPLE"), _ => ("#8EA4BC", "NOTE") };
        var stack = new StackPanel { Spacing = 3, Children = { new TextBlock { Text = label, FontSize = 10.5, FontWeight = FontWeight.Bold, Foreground = DashboardStyle.Brush(accent) }, Inline(body, 13, Text) } };
        return new Border { Background = DashboardStyle.Brush("#13263A"), BorderBrush = DashboardStyle.Brush(accent), BorderThickness = new Thickness(3, 0, 0, 0), CornerRadius = new CornerRadius(4), Padding = new Thickness(12, 8), Child = stack };
    }

    private Control List(List<string> items)
    {
        var stack = new StackPanel { Spacing = 4, Margin = new Thickness(4, 0, 0, 0) };
        var number = 0;
        foreach (var item in items)
        {
            var match = Regex.Match(item, @"^(\s*)([*-]|\d+\.)\s+(.*)$");
            var depth = match.Groups[1].Value.Length / 2;
            var marker = char.IsDigit(match.Groups[2].Value[0]) ? $"{++number}." : "•";
            if (depth > 0 && marker != "•") marker = "•";
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("22,*"), Margin = new Thickness(depth * 18, 0, 0, 0) };
            row.Children.Add(new TextBlock { Text = depth > 0 ? "–" : marker, Foreground = DashboardStyle.Muted, FontSize = 13.5, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 6, 0) });
            var body = Inline(match.Groups[3].Value, 13.5, Text); Grid.SetColumn(body, 1); row.Children.Add(body);
            stack.Children.Add(row);
        }
        return stack;
    }

    private Control Table(List<string> rows)
    {
        static List<string> Cells(string row) => row.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToList();
        var parsed = rows.Where(r => !Regex.IsMatch(r, @"^\|[\s:|-]+\|?$")).Select(Cells).ToList();
        if (parsed.Count == 0) return new Border();
        var columns = parsed.Max(r => r.Count);
        var grid = new Grid();
        for (var c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition(c == columns - 1 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto) { MinWidth = 60 });
        for (var r = 0; r < parsed.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (var c = 0; c < columns; c++)
            {
                var text = c < parsed[r].Count ? parsed[r][c] : string.Empty;
                var cell = new Border
                {
                    Padding = new Thickness(10, 6), BorderBrush = DashboardStyle.Line, BorderThickness = new Thickness(0, 0, 0, 1),
                    Background = r == 0 ? DashboardStyle.Brush("#16293D") : null,
                    Child = Inline(r == 0 ? $"**{text}**" : text, 12.5, Text)
                };
                Grid.SetRow(cell, r); Grid.SetColumn(cell, c); grid.Children.Add(cell);
            }
        }
        return new Border { BorderBrush = DashboardStyle.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = grid };
    }

    /// <summary>**bold**, `code` and [text](link) inside one paragraph, list item or cell.</summary>
    private TextBlock Inline(string markdown, double size, IBrush color)
    {
        var block = new SelectableTextBlock { FontSize = size, Foreground = color, TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.5 };
        foreach (Match part in Regex.Matches(markdown, @"\*\*(.+?)\*\*|`([^`]+)`|\[([^\]]+)\]\(([^)]+)\)|[^*`\[]+|[*`\[]"))
        {
            if (part.Groups[1].Success) block.Inlines!.Add(new Run(part.Groups[1].Value) { FontWeight = FontWeight.Bold, Foreground = Heading });
            else if (part.Groups[2].Success) block.Inlines!.Add(new Run(part.Groups[2].Value) { FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace"), Foreground = CodeText, Background = CodeBack });
            else if (part.Groups[3].Success)
            {
                var target = part.Groups[4].Value;
                var link = new TextBlock { Text = part.Groups[3].Value, Foreground = LinkColor, FontSize = size, TextDecorations = TextDecorations.Underline, Cursor = new Cursor(StandardCursorType.Hand) };
                link.PointerPressed += (_, _) => _navigate(target);
                block.Inlines!.Add(new InlineUIContainer(link));
            }
            else block.Inlines!.Add(new Run(part.Value));
        }
        return block;
    }
}
