using System.Text;
using NetStar.Sdk;

namespace NetStar.Plugin.Markdown;

/// <summary>
/// Parses Markdown into structured <see cref="PreviewBlock"/> items so the UI host can render
/// a live, theme-aware native preview without embedding a browser engine.
/// </summary>
public sealed class MarkdownPreviewProvider : IDocumentPreviewProvider
{
    public DocumentPreview BuildPreview(IDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Parse(document.GetText());
    }

    public static DocumentPreview Parse(string markdown)
    {
        var blocks = new List<PreviewBlock>();
        if (string.IsNullOrEmpty(markdown))
        {
            return new DocumentPreview(blocks);
        }

        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var i = 0;
        var orderedCounter = 0;

        while (i < lines.Length)
        {
            var raw = lines[i];
            var trimmed = raw.Trim();

            if (trimmed.Length == 0)
            {
                orderedCounter = 0;
                i++;
                continue;
            }

            // Fenced code block
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                orderedCounter = 0;
                var fence = trimmed[..3];
                var language = trimmed.Length > 3 ? trimmed[3..].Trim() : null;
                var codeBuilder = new StringBuilder();
                i++;
                while (i < lines.Length && !lines[i].TrimStart().StartsWith(fence, StringComparison.Ordinal))
                {
                    if (codeBuilder.Length > 0)
                    {
                        codeBuilder.Append('\n');
                    }

                    codeBuilder.Append(lines[i]);
                    i++;
                }

                if (i < lines.Length)
                {
                    i++; // Skip closing fence
                }

                blocks.Add(new PreviewCodeBlock(string.IsNullOrWhiteSpace(language) ? null : language, codeBuilder.ToString()));
                continue;
            }

            // Heading
            if (TryParseHeading(trimmed, out var level, out var headingText))
            {
                orderedCounter = 0;
                blocks.Add(new PreviewHeading(level, ParseInlines(headingText)));
                i++;
                continue;
            }

            // Horizontal rule
            if (IsHorizontalRule(trimmed))
            {
                orderedCounter = 0;
                blocks.Add(new PreviewHorizontalRule());
                i++;
                continue;
            }

            // Blockquote
            if (trimmed.StartsWith('>'))
            {
                orderedCounter = 0;
                var quoteLines = new List<string>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith('>'))
                {
                    var q = lines[i].TrimStart();
                    q = q.Length > 1 && q[1] == ' ' ? q[2..] : q[1..];
                    quoteLines.Add(q);
                    i++;
                }

                blocks.Add(new PreviewBlockQuote(ParseInlines(string.Join(" ", quoteLines))));
                continue;
            }

            // Table
            if (trimmed.Contains('|') && i + 1 < lines.Length && IsTableSeparator(lines[i + 1].Trim()))
            {
                orderedCounter = 0;
                var headers = SplitTableRow(trimmed).Select(ParseInlines).ToList();
                i += 2;
                var rows = new List<IReadOnlyList<IReadOnlyList<PreviewInline>>>();
                while (i < lines.Length && lines[i].Contains('|') && !string.IsNullOrWhiteSpace(lines[i]))
                {
                    rows.Add(SplitTableRow(lines[i].Trim()).Select(ParseInlines).ToList());
                    i++;
                }

                blocks.Add(new PreviewTable(headers, rows));
                continue;
            }

            // Unordered list item
            var leadingSpaces = CountLeadingSpaces(raw);
            var indentLevel = leadingSpaces / 2;
            var indentTrimmed = raw.TrimStart();

            if (indentTrimmed.Length >= 2 && indentTrimmed[0] is '-' or '*' or '+' && indentTrimmed[1] == ' ')
            {
                orderedCounter = 0;
                blocks.Add(new PreviewListItem(false, 0, indentLevel, ParseInlines(indentTrimmed[2..])));
                i++;
                continue;
            }

            // Ordered list item
            if (TryParseOrderedListItem(indentTrimmed, out var explicitIndex, out var itemText))
            {
                orderedCounter = orderedCounter == 0 ? explicitIndex : orderedCounter + 1;
                blocks.Add(new PreviewListItem(true, orderedCounter, indentLevel, ParseInlines(itemText)));
                i++;
                continue;
            }

            // Paragraph (combine consecutive plain lines)
            orderedCounter = 0;
            var paragraphLines = new List<string> { trimmed };
            i++;
            while (i < lines.Length)
            {
                var next = lines[i].Trim();
                if (next.Length == 0 ||
                    next.StartsWith('#') ||
                    next.StartsWith('>') ||
                    next.StartsWith("```", StringComparison.Ordinal) ||
                    next.StartsWith("~~~", StringComparison.Ordinal) ||
                    IsHorizontalRule(next) ||
                    (next.Length >= 2 && next[0] is '-' or '*' or '+' && next[1] == ' ') ||
                    TryParseOrderedListItem(next, out _, out _))
                {
                    break;
                }

                paragraphLines.Add(next);
                i++;
            }

            blocks.Add(new PreviewParagraph(ParseInlines(string.Join(" ", paragraphLines))));
        }

        return new DocumentPreview(blocks);
    }

    public static IReadOnlyList<PreviewInline> ParseInlines(string text)
    {
        var result = new List<PreviewInline>();
        if (string.IsNullOrEmpty(text))
        {
            return result;
        }

        var buffer = new StringBuilder();
        var i = 0;

        void FlushText()
        {
            if (buffer.Length > 0)
            {
                result.Add(new PreviewInline(buffer.ToString(), PreviewInlineKind.Text));
                buffer.Clear();
            }
        }

        while (i < text.Length)
        {
            var c = text[i];

            // Inline code `...`
            if (c == '`')
            {
                var close = text.IndexOf('`', i + 1);
                if (close > i)
                {
                    FlushText();
                    result.Add(new PreviewInline(text[(i + 1)..close], PreviewInlineKind.Code));
                    i = close + 1;
                    continue;
                }
            }

            // Bold **...**
            if (c == '*' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var close = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (close > i + 1)
                {
                    FlushText();
                    result.Add(new PreviewInline(text[(i + 2)..close], PreviewInlineKind.Bold));
                    i = close + 2;
                    continue;
                }
            }

            // Italic *...*
            if (c == '*')
            {
                var close = text.IndexOf('*', i + 1);
                if (close > i + 1)
                {
                    FlushText();
                    result.Add(new PreviewInline(text[(i + 1)..close], PreviewInlineKind.Italic));
                    i = close + 1;
                    continue;
                }
            }

            // Link [label](url)
            if (c == '[')
            {
                var closeBracket = text.IndexOf(']', i + 1);
                if (closeBracket > i && closeBracket + 1 < text.Length && text[closeBracket + 1] == '(')
                {
                    var closeParen = text.IndexOf(')', closeBracket + 2);
                    if (closeParen > closeBracket + 1)
                    {
                        FlushText();
                        var label = text[(i + 1)..closeBracket];
                        var url = text[(closeBracket + 2)..closeParen];
                        result.Add(new PreviewInline(label, PreviewInlineKind.Link, url));
                        i = closeParen + 1;
                        continue;
                    }
                }
            }

            buffer.Append(c);
            i++;
        }

        FlushText();
        return result;
    }

    private static bool TryParseHeading(string trimmed, out int level, out string text)
    {
        level = 0;
        text = string.Empty;
        while (level < trimmed.Length && level < 6 && trimmed[level] == '#')
        {
            level++;
        }

        if (level > 0 && level < trimmed.Length && trimmed[level] == ' ')
        {
            text = trimmed[(level + 1)..].Trim();
            return true;
        }

        level = 0;
        return false;
    }

    private static bool TryParseOrderedListItem(string text, out int index, out string itemText)
    {
        index = 0;
        itemText = string.Empty;
        var i = 0;
        while (i < text.Length && char.IsDigit(text[i]))
        {
            i++;
        }

        if (i > 0 && i + 1 < text.Length && text[i] == '.' && text[i + 1] == ' ')
        {
            int.TryParse(text[..i], out index);
            itemText = text[(i + 2)..];
            return true;
        }

        return false;
    }

    private static bool IsHorizontalRule(string trimmed)
    {
        if (trimmed.Length < 3)
        {
            return false;
        }

        char? marker = null;
        var count = 0;
        foreach (var c in trimmed)
        {
            if (c == ' ')
            {
                continue;
            }

            if (c is not ('-' or '*' or '_'))
            {
                return false;
            }

            marker ??= c;
            if (marker != c)
            {
                return false;
            }

            count++;
        }

        return count >= 3;
    }

    private static bool IsTableSeparator(string trimmed)
    {
        if (!trimmed.Contains('-'))
        {
            return false;
        }

        foreach (var c in trimmed)
        {
            if (c is not ('|' or '-' or ':' or ' '))
            {
                return false;
            }
        }

        return true;
    }

    private static List<string> SplitTableRow(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.StartsWith('|'))
        {
            trimmed = trimmed[1..];
        }

        if (trimmed.EndsWith('|'))
        {
            trimmed = trimmed[..^1];
        }

        return trimmed.Split('|').Select(cell => cell.Trim()).ToList();
    }

    private static int CountLeadingSpaces(string line)
    {
        var count = 0;
        foreach (var c in line)
        {
            if (c == ' ')
            {
                count++;
            }
            else if (c == '\t')
            {
                count += 2;
            }
            else
            {
                break;
            }
        }

        return count;
    }
}
