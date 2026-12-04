using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace ApiTester.Services;

/// <summary>
/// Turns the Markdown that GitHub release notes use into a themed <see cref="FlowDocument"/>:
/// headings, paragraphs, bullet/numbered lists (nested), block quotes, fenced code, rules, and
/// inline bold, italic, strikethrough, code, and links.
/// </summary>
public static class MarkdownRenderer
{
    private static readonly Regex HeadingRegex = new(@"^\s{0,3}(#{1,6})\s+(.*?)\s*#*\s*$", RegexOptions.Compiled);
    private static readonly Regex RuleRegex = new(@"^\s{0,3}([-*_])(\s*\1){2,}\s*$", RegexOptions.Compiled);
    private static readonly Regex ListItemRegex = new(@"^(?<indent>[ \t]*)(?<marker>[-*+]|\d{1,9}[.)])[ \t]+(?<text>.*)$", RegexOptions.Compiled);
    private static readonly Regex FenceRegex = new(@"^\s{0,3}(```|~~~)", RegexOptions.Compiled);

    // Inline syntax, tried in priority order at each position.
    private static readonly Regex InlineRegex = new(
        @"\\(?<esc>[\\`*_{}\[\]()#+\-.!>~|])" +
        @"|(?<tick>`+)(?<code>.+?)\k<tick>" +
        @"|\[(?<linktext>[^\]]+)\]\((?<linkurl>[^)\s]+)(?:\s+""[^""]*"")?\)" +
        @"|<(?<auto>https?://[^>\s]+)>" +
        @"|\*\*(?<bold>.+?)\*\*|__(?<bold>.+?)__" +
        @"|~~(?<strike>.+?)~~" +
        @"|(?<![\*\w])\*(?<ital>[^*\s](?:[^*]*[^*\s])?)\*(?!\*)" +
        @"|(?<![\w_])_(?<ital>[^_\s](?:[^_]*[^_\s])?)_(?![\w_])" +
        @"|(?<bare>https?://[^\s<>\]]+)",
        RegexOptions.Compiled | RegexOptions.Singleline);

    public static FlowDocument Render(string? markdown, AppTheme theme)
    {
        var doc = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 13,
            Foreground = theme.PrimaryTextBrush,
            PagePadding = new Thickness(0),
            Background = Brushes.Transparent
        };

        var context = new Context(theme);
        var lines = (markdown ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var paragraph = new List<string>();
        var i = 0;

        void FlushParagraph()
        {
            if (paragraph.Count == 0)
                return;

            var block = new Paragraph { Margin = new Thickness(0, 0, 0, 8) };
            AddInlines(block.Inlines, JoinLines(paragraph), context);
            doc.Blocks.Add(block);
            paragraph.Clear();
        }

        while (i < lines.Length)
        {
            var line = lines[i];

            if (string.IsNullOrWhiteSpace(line))
            {
                FlushParagraph();
                i++;
                continue;
            }

            if (FenceRegex.IsMatch(line))
            {
                FlushParagraph();
                var fence = FenceRegex.Match(line).Groups[1].Value;
                var code = new List<string>();
                i++;
                while (i < lines.Length && !lines[i].TrimStart().StartsWith(fence, StringComparison.Ordinal))
                {
                    code.Add(lines[i]);
                    i++;
                }

                i++; // closing fence (or end of text)
                doc.Blocks.Add(new Paragraph(new Run(string.Join("\n", code)))
                {
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 12,
                    Background = context.CodeBackground,
                    Padding = new Thickness(8, 6, 8, 6),
                    Margin = new Thickness(0, 0, 0, 8)
                });
                continue;
            }

            var heading = HeadingRegex.Match(line);
            if (heading.Success)
            {
                FlushParagraph();
                var level = heading.Groups[1].Length;
                var block = new Paragraph
                {
                    FontWeight = FontWeights.SemiBold,
                    FontSize = level switch { 1 => 21, 2 => 18, 3 => 15.5, _ => 13.5 },
                    Margin = new Thickness(0, doc.Blocks.Count == 0 ? 0 : 10, 0, 6)
                };
                AddInlines(block.Inlines, heading.Groups[2].Value, context);
                doc.Blocks.Add(block);
                i++;
                continue;
            }

            if (RuleRegex.IsMatch(line))
            {
                FlushParagraph();
                doc.Blocks.Add(new BlockUIContainer(new System.Windows.Controls.Border
                {
                    Height = 1,
                    Background = context.RuleBrush,
                    Margin = new Thickness(0, 4, 0, 10)
                }));
                i++;
                continue;
            }

            if (line.TrimStart().StartsWith('>'))
            {
                FlushParagraph();
                var quote = new List<string>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith('>'))
                {
                    quote.Add(lines[i].TrimStart().TrimStart('>').Trim());
                    i++;
                }

                var block = new Paragraph
                {
                    Foreground = theme.SecondaryTextBrush,
                    BorderBrush = context.RuleBrush,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(10, 2, 0, 2),
                    Margin = new Thickness(0, 0, 0, 8)
                };
                AddInlines(block.Inlines, JoinLines(quote), context);
                doc.Blocks.Add(block);
                continue;
            }

            if (ListItemRegex.IsMatch(line))
            {
                FlushParagraph();
                doc.Blocks.Add(ParseList(lines, ref i, context));
                continue;
            }

            paragraph.Add(line);
            i++;
        }

        FlushParagraph();
        return doc;
    }

    // ------------------------------------------------------------------
    // Lists
    // ------------------------------------------------------------------

    private sealed class ListLevel
    {
        public required int Indent { get; init; }
        public required List List { get; init; }
        public ListItem? LastItem { get; set; }
        public Paragraph? LastParagraph { get; set; }
        public List<string> LastText { get; } = new();
    }

    private static List ParseList(string[] lines, ref int i, Context context)
    {
        List? root = null;
        var stack = new List<ListLevel>();

        while (i < lines.Length)
        {
            var line = lines[i];

            if (string.IsNullOrWhiteSpace(line))
            {
                // A blank line only continues the list when another list item follows it.
                var next = i + 1;
                while (next < lines.Length && string.IsNullOrWhiteSpace(lines[next]))
                    next++;

                if (next < lines.Length && ListItemRegex.IsMatch(lines[next]))
                {
                    i = next;
                    continue;
                }

                break;
            }

            var match = ListItemRegex.Match(line);
            if (!match.Success)
            {
                // Indented continuation of the previous item's text.
                if (stack.Count > 0 && (line.StartsWith(' ') || line.StartsWith('\t')) &&
                    !FenceRegex.IsMatch(line) && !HeadingRegex.IsMatch(line))
                {
                    var level = stack[^1];
                    level.LastText.Add(line.Trim());
                    RefreshParagraph(level, context);
                    i++;
                    continue;
                }

                break;
            }

            var indent = match.Groups["indent"].Value.Replace("\t", "    ").Length;
            var ordered = char.IsDigit(match.Groups["marker"].Value[0]);

            while (stack.Count > 0 && indent < stack[^1].Indent)
                stack.RemoveAt(stack.Count - 1);

            if (stack.Count == 0 || indent > stack[^1].Indent)
            {
                var list = new List
                {
                    MarkerStyle = ordered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                    Margin = new Thickness(0, stack.Count == 0 ? 0 : 2, 0, stack.Count == 0 ? 8 : 0),
                    Padding = new Thickness(20, 0, 0, 0),
                    MarkerOffset = 6
                };

                if (stack.Count == 0)
                    root = list;
                else
                    stack[^1].LastItem?.Blocks.Add(list);

                stack.Add(new ListLevel { Indent = indent, List = list });
            }

            var current = stack[^1];
            current.LastText.Clear();
            current.LastText.Add(match.Groups["text"].Value.Trim());
            current.LastParagraph = new Paragraph { Margin = new Thickness(0, 0, 0, 2) };
            current.LastItem = new ListItem(current.LastParagraph);
            current.List.ListItems.Add(current.LastItem);
            RefreshParagraph(current, context);
            i++;
        }

        return root ?? new List();
    }

    private static void RefreshParagraph(ListLevel level, Context context)
    {
        if (level.LastParagraph is null)
            return;

        level.LastParagraph.Inlines.Clear();
        AddInlines(level.LastParagraph.Inlines, JoinLines(level.LastText), context);
    }

    // Soft line breaks become spaces; a trailing backslash or two spaces is a hard break.
    private static string JoinLines(IReadOnlyList<string> lines)
    {
        var parts = new List<string>(lines.Count);
        for (var n = 0; n < lines.Count; n++)
        {
            var text = lines[n];
            var hardBreak = n < lines.Count - 1 && (text.EndsWith("  ", StringComparison.Ordinal) || text.EndsWith('\\'));
            text = text.TrimEnd().TrimEnd('\\');
            parts.Add(hardBreak ? text + "\n" : text + (n < lines.Count - 1 ? " " : string.Empty));
        }

        return string.Concat(parts).Trim();
    }

    // ------------------------------------------------------------------
    // Inline formatting
    // ------------------------------------------------------------------

    private static void AddInlines(InlineCollection target, string text, Context context)
    {
        var position = 0;
        foreach (Match match in InlineRegex.Matches(text))
        {
            if (match.Index > position)
                AddText(target, text[position..match.Index]);

            position = match.Index + match.Length;

            if (match.Groups["esc"].Success)
            {
                target.Add(new Run(match.Groups["esc"].Value));
            }
            else if (match.Groups["code"].Success)
            {
                target.Add(new Run(match.Groups["code"].Value.Trim())
                {
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 12,
                    Background = context.CodeBackground
                });
            }
            else if (match.Groups["linktext"].Success)
            {
                AddLink(target, match.Groups["linkurl"].Value, match.Groups["linktext"].Value, context);
            }
            else if (match.Groups["auto"].Success)
            {
                AddLink(target, match.Groups["auto"].Value, match.Groups["auto"].Value, context);
            }
            else if (match.Groups["bare"].Success)
            {
                var url = match.Groups["bare"].Value;
                var trimmed = url.TrimEnd('.', ',', ';', ':', '!', '?', ')');
                AddLink(target, trimmed, trimmed, context);
                if (trimmed.Length < url.Length)
                    target.Add(new Run(url[trimmed.Length..]));
            }
            else if (match.Groups["bold"].Success)
            {
                var span = new Bold();
                AddInlines(span.Inlines, match.Groups["bold"].Value, context);
                target.Add(span);
            }
            else if (match.Groups["strike"].Success)
            {
                var span = new Span { TextDecorations = TextDecorations.Strikethrough };
                AddInlines(span.Inlines, match.Groups["strike"].Value, context);
                target.Add(span);
            }
            else if (match.Groups["ital"].Success)
            {
                var span = new Italic();
                AddInlines(span.Inlines, match.Groups["ital"].Value, context);
                target.Add(span);
            }
        }

        if (position < text.Length)
            AddText(target, text[position..]);
    }

    private static void AddText(InlineCollection target, string text)
    {
        var parts = text.Split('\n');
        for (var n = 0; n < parts.Length; n++)
        {
            if (n > 0)
                target.Add(new LineBreak());
            if (parts[n].Length > 0)
                target.Add(new Run(parts[n]));
        }
    }

    private static void AddLink(InlineCollection target, string url, string text, Context context)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            // Only web links are made clickable; anything else shows as plain text.
            AddInlines(target, text, context);
            return;
        }

        var link = new Hyperlink { NavigateUri = uri, Foreground = context.LinkBrush, ToolTip = url };
        AddInlines(link.Inlines, text, context);
        link.RequestNavigate += (_, e) =>
        {
            e.Handled = true;
            OpenInBrowser(e.Uri);
        };
        link.Click += (_, _) => OpenInBrowser(uri);
        target.Add(link);
    }

    private static DateTime _lastOpen = DateTime.MinValue;

    private static void OpenInBrowser(Uri uri)
    {
        // Click and RequestNavigate can both fire for one click; open once.
        if ((DateTime.UtcNow - _lastOpen).TotalMilliseconds < 500)
            return;

        _lastOpen = DateTime.UtcNow;
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch
        {
            // Nothing useful to do if no browser can be launched.
        }
    }

    private sealed class Context
    {
        public Context(AppTheme theme)
        {
            LinkBrush = theme.AccentBrush;
            CodeBackground = theme.WindowBackgroundBrush;
            RuleBrush = theme.BorderBrush;
        }

        public Brush LinkBrush { get; }
        public Brush CodeBackground { get; }
        public Brush RuleBrush { get; }
    }
}
