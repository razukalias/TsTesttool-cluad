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

    /// <summary>1 = normal; the window's A+ / A- change it. Every text size of a page is multiplied by it.</summary>
    public double Scale { get; set; } = 1;

    /// <summary>The words of the search: where they occur in a page they are shown on a coloured background.</summary>
    public string[] Highlight { get; set; } = [];
    private static readonly IBrush FoundBack = DashboardStyle.Brush("#7A5C00");

    /// <summary>Where each heading (##, ###, ####) starts, so a link or a search hit can scroll to it.</summary>
    public Dictionary<string, Control> Anchors { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every piece of the page in order (a heading, a paragraph, a list item, a table row …) with its text, so the window can go to the
    /// exact place that holds some words: a field's row in a settings table, the sentence a search found.</summary>
    public List<(Control Control, string Text)> Blocks { get; } = [];

    /// <param name="navigate">Called with a link target: <c>page.md</c>, <c>page.md#section</c> or <c>#section</c>; an http(s) link is opened by the system.</param>
    public ManualRenderer(Action<string> navigate) => _navigate = navigate;

    public Control Render(ManualPage page)
    {
        Anchors.Clear();
        Blocks.Clear();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 8, 24) };
        var lines = page.Text.Split('\n');
        for (var i = 0; i < lines.Length;)
        {
            var line = lines[i];
            if (line.Trim().Length == 0) { i++; continue; }
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                var language = line[3..].Trim().ToLowerInvariant();
                var code = new List<string>();
                for (i++; i < lines.Length && !lines[i].StartsWith("```", StringComparison.Ordinal); i++) code.Add(lines[i]);
                i++;
                var codeBlock = language == "flow" ? Flow(code) : language == "mock" ? Mock(code) : CodeBlock(string.Join("\n", code));
                panel.Children.Add(codeBlock); Blocks.Add((codeBlock, string.Join("\n", code)));
            }
            else if (line.StartsWith("#", StringComparison.Ordinal))
            {
                var level = line.TakeWhile(c => c == '#').Count();
                var text = line[level..].Trim();
                var block = new TextBlock { FontWeight = FontWeight.SemiBold, Foreground = Heading, TextWrapping = TextWrapping.Wrap,
                    FontSize = (level == 1 ? 26 : level == 2 ? 19 : 15) * Scale, Margin = new Thickness(0, level == 1 ? 0 : level == 2 ? 20 : 10, 0, 2) };
                AddText(block.Inlines!, text, null);
                if (level >= 2) Anchors[ManualLibrary.UniqueSlug(text, seen)] = block;
                Blocks.Add((block, text));
                if (level == 2) { panel.Children.Add(new StackPanel { Children = { block, new Border { Height = 1, Background = DashboardStyle.Line, Margin = new Thickness(0, 4, 0, 0) } } }); }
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
                var callout = Callout(string.Join(" ", quote));
                panel.Children.Add(callout); Blocks.Add((callout, string.Join(" ", quote)));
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
                var paragraph = Paragraph(string.Join(" ", text));
                panel.Children.Add(paragraph); Blocks.Add((paragraph, string.Join(" ", text)));
            }
        }
        return panel;
    }

    private Control Paragraph(string markdown, double size = 13.5) => Inline(markdown, size, Text);

    /// <summary>
    /// A flow chart from a <c>```flow</c> block: one line is one box, "Title | what happens", joined by arrows downwards.
    /// <c>A || B</c> puts boxes side by side (alternatives or things that run at the same time); a line starting with <c>?</c> is a decision (amber);
    /// <c>~ text</c> is a note between boxes; <c>#</c> at the start of a title colours the box blue (start / end).
    /// </summary>
    private Control Flow(List<string> lines)
    {
        var column = new StackPanel { Spacing = 0, HorizontalAlignment = HorizontalAlignment.Center };
        var first = true;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('~'))
            {
                column.Children.Add(new TextBlock { Text = line[1..].Trim(), FontSize = 12 * Scale, Foreground = DashboardStyle.Muted, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 620, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 2) });
                continue;
            }
            if (!first) column.Children.Add(new TextBlock { Text = "▼", FontSize = 13 * Scale, Foreground = DashboardStyle.Muted, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3) });
            first = false;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var cell in line.Split("||", StringSplitOptions.TrimEntries))
            {
                var decision = cell.StartsWith('?');
                var start = cell.StartsWith('#');
                var text = cell.TrimStart('?', '#').Trim();
                var parts = text.Split('|', 2, StringSplitOptions.TrimEntries);
                var accent = decision ? "#FFB454" : start ? "#3291FF" : "#39D39B";
                var body = new StackPanel { Spacing = 2, Children = { new TextBlock { Text = parts[0], FontWeight = FontWeight.SemiBold, FontSize = 13 * Scale, Foreground = Heading, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center } } };
                if (parts.Length > 1) body.Children.Add(new TextBlock { Text = parts[1], FontSize = 12 * Scale, Foreground = Text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
                row.Children.Add(new Border
                {
                    Background = DashboardStyle.Brush("#13263A"), BorderBrush = DashboardStyle.Brush(accent), BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(decision ? 18 : 8),
                    Padding = new Thickness(14, 8), MaxWidth = 300, MinWidth = 120, Child = body
                });
            }
            column.Children.Add(row);
        }
        return new Border { Background = CodeBack, BorderBrush = DashboardStyle.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(16), Child = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Content = column } };
    }

    /// <summary>
    /// A drawn picture of a window from a <c>```mock</c> block, instead of a screenshot (which would be wrong after the next change).
    /// <c>title: Name</c> the window bar; <c>tabs: A | *B | C</c> tabs, * marks the open one; <c>[Run] [Stop]</c> buttons;
    /// <c>[x] text</c> / <c>[ ] text</c> a ticked / empty box; <c>(Label: value)</c> a text box; <c>| a | b |</c> table rows (the first is the header; ✓ green, ✗ red, ⚠ amber);
    /// <c>~ text</c> small grey text; <c>▸</c> lines are a tree (indent with spaces); <c>---</c> a divider; <c>left:</c> / <c>right:</c> start two panels side by side; any other line is text.
    /// </summary>
    private Control Mock(List<string> lines)
    {
        var title = "Window";
        var left = new StackPanel { Spacing = 6 };
        var right = new StackPanel { Spacing = 6 };
        var body = new StackPanel { Spacing = 6 };
        StackPanel target = body;
        var split = false;
        List<string>? table = null;
        void FlushTable()
        {
            if (table is null) return;
            target.Children.Add(MockTable(table)); table = null;
        }
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (line.Trim().Length == 0) { FlushTable(); continue; }
            if (line.TrimStart().StartsWith('|')) { (table ??= []).Add(line.Trim()); continue; }
            FlushTable();
            var text = line.Trim();
            if (text.StartsWith("title:", StringComparison.OrdinalIgnoreCase)) { title = text[6..].Trim(); continue; }
            if (text.Equals("left:", StringComparison.OrdinalIgnoreCase)) { split = true; target = left; continue; }
            if (text.Equals("right:", StringComparison.OrdinalIgnoreCase)) { split = true; target = right; continue; }
            if (text == "---") { target.Children.Add(new Border { Height = 1, Background = DashboardStyle.Line, Margin = new Thickness(0, 4) }); continue; }
            if (text.StartsWith("tabs:", StringComparison.OrdinalIgnoreCase))
            {
                var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
                foreach (var tab in text[5..].Split('|', StringSplitOptions.TrimEntries))
                {
                    var open = tab.StartsWith('*');
                    tabs.Children.Add(new Border
                    {
                        Padding = new Thickness(12, 5), CornerRadius = new CornerRadius(5, 5, 0, 0),
                        Background = open ? DashboardStyle.Brush("#1B3550") : DashboardStyle.Brush("#112033"),
                        BorderBrush = open ? DashboardStyle.Blue : DashboardStyle.Line, BorderThickness = new Thickness(0, 0, 0, open ? 2 : 1),
                        Child = new TextBlock { Text = tab.TrimStart('*').Trim(), FontSize = 12 * Scale, Foreground = open ? Heading : DashboardStyle.Muted }
                    });
                }
                target.Children.Add(tabs); continue;
            }
            if (text.StartsWith('~')) { target.Children.Add(new TextBlock { Text = text[1..].Trim(), FontSize = 11.5 * Scale, Foreground = DashboardStyle.Muted, TextWrapping = TextWrapping.Wrap }); continue; }
            if (text.StartsWith('▸') || text.StartsWith('▾') || text.StartsWith('·') || line.StartsWith("  ") && split)
            {
                var indent = line.Length - line.TrimStart().Length;
                target.Children.Add(MockLine(text, indent * 6, true)); continue;
            }
            target.Children.Add(MockLine(text, 0, false));
        }
        FlushTable();
        Control content = body;
        if (split)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,12,*") };
            var leftBox = new Border { Background = DashboardStyle.Brush("#0F1D2D"), BorderBrush = DashboardStyle.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(10), MinWidth = 210, Child = left };
            var rightBox = new Border { Background = DashboardStyle.Brush("#0F1D2D"), BorderBrush = DashboardStyle.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(10), Child = right };
            Grid.SetColumn(rightBox, 2); grid.Children.Add(leftBox); grid.Children.Add(rightBox);
            body.Children.Add(grid);
        }
        var bar = new Border { Background = DashboardStyle.Brush("#1B3550"), Padding = new Thickness(12, 6), CornerRadius = new CornerRadius(8, 8, 0, 0),
            Child = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 12.5 * Scale, Foreground = Heading }, new TextBlock { Text = "—  ▢  ✕", FontSize = 12 * Scale, Foreground = DashboardStyle.Muted, [Grid.ColumnProperty] = 1 } } } };
        var window = new StackPanel { Children = { bar, new Border { Background = DashboardStyle.Brush("#0B1622"), Padding = new Thickness(14), Child = content } } };
        return new Border { BorderBrush = DashboardStyle.Brush("#2E4A6B"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), ClipToBounds = true, MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left, Child = window };
    }

    private Control MockLine(string text, double indent, bool mono)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(indent, 0, 0, 0) };
        foreach (Match m in Regex.Matches(text, @"\[(x| )\]\s*([^\[(]*)|\[([^\]]+)\]|\(([^)]*:[^)]*)\)|[^\[(]+|[\[(]"))
        {
            if (m.Groups[1].Success)
            {
                var on = m.Groups[1].Value == "x";
                row.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Margin = new Thickness(0, 0, 12, 0), Children =
                {
                    new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(3), BorderBrush = DashboardStyle.Blue, BorderThickness = new Thickness(1.5), Background = on ? DashboardStyle.Blue : null,
                        Child = on ? new TextBlock { Text = "✓", FontSize = 10, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } : null },
                    new TextBlock { Text = m.Groups[2].Value.Trim(), FontSize = 12.5 * Scale, Foreground = Text, VerticalAlignment = VerticalAlignment.Center }
                } });
            }
            else if (m.Groups[3].Success)
                row.Children.Add(new Border { Background = DashboardStyle.Brush("#1D3C5E"), BorderBrush = DashboardStyle.Brush("#3B6EA5"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(11, 4), Margin = new Thickness(0, 0, 8, 0),
                    Child = new TextBlock { Text = m.Groups[3].Value, FontSize = 12.5 * Scale, Foreground = Heading } });
            else if (m.Groups[4].Success)
            {
                var parts = m.Groups[4].Value.Split(':', 2, StringSplitOptions.TrimEntries);
                row.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 12, 0), Children =
                {
                    new TextBlock { Text = parts[0], FontSize = 12 * Scale, Foreground = DashboardStyle.Muted, VerticalAlignment = VerticalAlignment.Center },
                    new Border { Background = DashboardStyle.Brush("#0A131E"), BorderBrush = DashboardStyle.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 3), MinWidth = 90,
                        Child = new TextBlock { Text = parts[1], FontSize = 12.5 * Scale, Foreground = Text } }
                } });
            }
            else row.Children.Add(MockText(m.Value, mono));
        }
        return row;
    }

    private TextBlock MockText(string text, bool mono)
    {
        var block = new TextBlock { FontSize = 12.5 * Scale, Foreground = Text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        if (mono) block.FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace");
        foreach (Match part in Regex.Matches(text, @"[✓✗⚠]|\(\d+\)|\b[TF]\b|[^✓✗⚠(]+|\("))
        {
            var run = new Run(part.Value);
            if (part.Value == "✓") run.Foreground = DashboardStyle.Green;
            else if (part.Value == "✗") run.Foreground = DashboardStyle.Red;
            else if (part.Value == "⚠") run.Foreground = DashboardStyle.Brush("#FFB454");
            else if (Regex.IsMatch(part.Value, @"^\(\d+\)$")) { run.Foreground = DashboardStyle.Green; run.FontWeight = FontWeight.SemiBold; }
            block.Inlines!.Add(run);
        }
        return block;
    }

    /// <summary>The cells of a table row; <c>\|</c> is a pipe inside a cell (as in GitHub's Markdown), not a cell border.</summary>
    internal static List<string> Cells(string row)
    {
        row = row.Trim();
        if (row.StartsWith('|')) row = row[1..];
        if (row.EndsWith('|') && !row.EndsWith("\\|", StringComparison.Ordinal)) row = row[..^1];
        return Regex.Split(row, @"(?<!\\)\|").Select(c => c.Replace("\\|", "|").Trim()).ToList();
    }

    private Control MockTable(List<string> rows)
    {
        var parsed = rows.Where(r => !Regex.IsMatch(r, @"^\|[\s:|-]+\|?$")).Select(Cells).ToList();
        var columns = parsed.Max(r => r.Count);
        var grid = new Grid();
        for (var c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto) { MinWidth = 70 });
        for (var r = 0; r < parsed.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (var c = 0; c < columns; c++)
            {
                var text = c < parsed[r].Count ? parsed[r][c] : string.Empty;
                var cell = new Border
                {
                    Padding = new Thickness(10, 5), BorderBrush = DashboardStyle.Line, BorderThickness = new Thickness(0, 0, 1, 1),
                    Background = r == 0 ? DashboardStyle.Brush("#16293D") : text.Contains('✗') ? DashboardStyle.Brush("#3A1A22") : text.Contains('✓') ? DashboardStyle.Brush("#12302A") : text.Contains('⚠') ? DashboardStyle.Brush("#3A2E12") : null,
                    Child = r == 0 ? new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, FontSize = 12 * Scale, Foreground = Heading } : MockText(text, false)
                };
                Grid.SetRow(cell, r); Grid.SetColumn(cell, c); grid.Children.Add(cell);
                if (c == 0) Blocks.Add((cell, string.Join(" | ", parsed[r])));
            }
        }
        return new Border { BorderBrush = DashboardStyle.Line, BorderThickness = new Thickness(1, 1, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Child = grid };
    }

    private Control CodeBlock(string code) => new Border
    {
        Background = CodeBack, BorderBrush = DashboardStyle.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8),
        Child = new SelectableTextBlock { Text = code, FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace"), FontSize = 12.5 * Scale, Foreground = CodeText }
    };

    private Control Callout(string markdown)
    {
        var match = Regex.Match(markdown, @"^\*\*(Tip|Warning|Example|Note)[:.]?\*\*:?\s*", RegexOptions.IgnoreCase);
        var kind = match.Success ? match.Groups[1].Value.ToLowerInvariant() : "note";
        var body = match.Success ? markdown[match.Length..] : markdown;
        var (accent, label) = kind switch { "tip" => ("#39D39B", "TIP"), "warning" => ("#FFB454", "WARNING"), "example" => ("#6DB6FF", "EXAMPLE"), _ => ("#8EA4BC", "NOTE") };
        var stack = new StackPanel { Spacing = 3, Children = { new TextBlock { Text = label, FontSize = 10.5 * Scale, FontWeight = FontWeight.Bold, Foreground = DashboardStyle.Brush(accent) }, Inline(body, 13, Text) } };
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
            row.Children.Add(new TextBlock { Text = depth > 0 ? "–" : marker, Foreground = DashboardStyle.Muted, FontSize = 13.5 * Scale, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 6, 0) });
            var body = Inline(match.Groups[3].Value, 13.5, Text); Grid.SetColumn(body, 1); row.Children.Add(body);
            stack.Children.Add(row);
            Blocks.Add((row, match.Groups[3].Value));
        }
        return stack;
    }

    private Control Table(List<string> rows)
    {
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
                if (c == 0 && r > 0) Blocks.Add((cell, string.Join(" | ", parsed[r])));
            }
        }
        return new Border { BorderBrush = DashboardStyle.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = grid };
    }

    /// <summary>**bold**, `code` and [text](link) inside one paragraph, list item or cell.</summary>
    private TextBlock Inline(string markdown, double size, IBrush color)
    {
        size *= Scale;
        var block = new SelectableTextBlock { FontSize = size, Foreground = color, TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.5 };
        foreach (Match part in Regex.Matches(markdown, @"\*\*(.+?)\*\*|`([^`]+)`|\[([^\]]+)\]\(([^)]+)\)|[^*`\[]+|[*`\[]"))
        {
            if (part.Groups[1].Success) AddText(block.Inlines!, part.Groups[1].Value, new Run { FontWeight = FontWeight.Bold, Foreground = Heading });
            else if (part.Groups[2].Success) AddText(block.Inlines!, part.Groups[2].Value, new Run { FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace"), Foreground = CodeText, Background = CodeBack });
            else if (part.Groups[3].Success)
            {
                var target = part.Groups[4].Value;
                var link = new TextBlock { Text = part.Groups[3].Value, Foreground = LinkColor, FontSize = size, TextDecorations = TextDecorations.Underline, Cursor = new Cursor(StandardCursorType.Hand) };
                link.PointerPressed += (_, _) => _navigate(target);
                block.Inlines!.Add(new InlineUIContainer(link));
            }
            else AddText(block.Inlines!, part.Value, null);
        }
        return block;
    }

    /// <summary>Adds <paramref name="text"/> as runs that look like <paramref name="style"/>, with the found words on a coloured background.</summary>
    private void AddText(InlineCollection inlines, string text, Run? style)
    {
        void Add(string piece, bool found)
        {
            if (piece.Length == 0) return;
            var run = new Run(piece);
            if (style is not null) { run.FontWeight = style.FontWeight; run.FontFamily = style.FontFamily; run.Foreground = style.Foreground; run.Background = style.Background; }
            if (found) { run.Background = FoundBack; run.Foreground = Heading; }
            inlines.Add(run);
        }
        if (Highlight.Length == 0) { Add(text, false); return; }
        var pattern = string.Join("|", Highlight.Where(w => w.Length > 0).Select(Regex.Escape));
        if (pattern.Length == 0) { Add(text, false); return; }
        var at = 0;
        foreach (Match m in Regex.Matches(text, pattern, RegexOptions.IgnoreCase))
        {
            Add(text[at..m.Index], false); Add(m.Value, true); at = m.Index + m.Length;
        }
        Add(text[at..], false);
    }
}
