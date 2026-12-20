using System.Text;
using NetStar.Sdk;

namespace NetStar.Plugin.Html;

/// <summary>
/// Formats HTML documents with consistent indentation, void-element awareness,
/// preserved <c>&lt;pre&gt;</c> / <c>&lt;textarea&gt;</c> / <c>&lt;script&gt;</c> blocks,
/// and clean formatting of embedded <c>&lt;style&gt;</c> CSS blocks.
/// </summary>
public sealed class HtmlDocumentFormatter : IDocumentFormattingProvider
{
    private static readonly HashSet<string> VoidElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input",
        "link", "meta", "param", "source", "track", "wbr"
    };

    private static readonly HashSet<string> RawElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "pre", "textarea", "script"
    };

    public Task<string?> FormatDocumentAsync(
        IDocument document,
        FormattingOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var formatted = Format(document.GetText(), options);
        return Task.FromResult<string?>(formatted);
    }

    public static string Format(string source, FormattingOptions options)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return source;
        }

        var indentUnit = options.InsertSpaces
            ? new string(' ', Math.Max(1, options.TabSize))
            : "\t";

        var tokens = Tokenize(source);
        var sb = new StringBuilder(source.Length + 64);
        var depth = 0;

        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];

            switch (token.Kind)
            {
                case TokenKind.Comment:
                case TokenKind.Declaration:
                    AppendLine(sb, depth, indentUnit, token.Raw.Trim());
                    break;

                case TokenKind.ClosingTag:
                    depth = Math.Max(0, depth - 1);
                    AppendLine(sb, depth, indentUnit, token.Raw.Trim());
                    break;

                case TokenKind.SelfClosingTag:
                    AppendLine(sb, depth, indentUnit, token.Raw.Trim());
                    break;

                case TokenKind.OpeningTag:
                {
                    var isVoid = VoidElements.Contains(token.TagName);
                    var tagText = token.Raw.Trim();

                    // Keep simple single-line `<tag>short text</tag>` pairs compact on one line.
                    if (!isVoid &&
                        i + 2 < tokens.Count &&
                        tokens[i + 1].Kind == TokenKind.Text &&
                        tokens[i + 2].Kind == TokenKind.ClosingTag &&
                        string.Equals(tokens[i + 2].TagName, token.TagName, StringComparison.OrdinalIgnoreCase))
                    {
                        var innerText = tokens[i + 1].Raw.Trim();
                        if (!innerText.Contains('\n') && innerText.Length <= 80)
                        {
                            AppendLine(sb, depth, indentUnit, $"{tagText}{innerText}{tokens[i + 2].Raw.Trim()}");
                            i += 2;
                            break;
                        }
                    }

                    // Embedded <style>...</style>
                    if (!isVoid &&
                        string.Equals(token.TagName, "style", StringComparison.OrdinalIgnoreCase) &&
                        i + 2 < tokens.Count &&
                        tokens[i + 1].Kind == TokenKind.RawContent &&
                        tokens[i + 2].Kind == TokenKind.ClosingTag)
                    {
                        AppendLine(sb, depth, indentUnit, tagText);
                        var cssFormatted = FormatSimpleCss(tokens[i + 1].Raw, depth + 1, indentUnit);
                        if (cssFormatted.Length > 0)
                        {
                            sb.Append(cssFormatted);
                        }

                        AppendLine(sb, depth, indentUnit, tokens[i + 2].Raw.Trim());
                        i += 2;
                        break;
                    }

                    // Raw elements (<pre>, <textarea>, <script>)
                    if (!isVoid &&
                        RawElements.Contains(token.TagName) &&
                        i + 2 < tokens.Count &&
                        tokens[i + 1].Kind == TokenKind.RawContent &&
                        tokens[i + 2].Kind == TokenKind.ClosingTag)
                    {
                        AppendLine(sb, depth, indentUnit, tagText);
                        var raw = tokens[i + 1].Raw.TrimEnd();
                        if (!string.IsNullOrWhiteSpace(raw))
                        {
                            sb.Append(raw.TrimStart('\r', '\n'));
                            sb.Append('\n');
                        }

                        AppendLine(sb, depth, indentUnit, tokens[i + 2].Raw.Trim());
                        i += 2;
                        break;
                    }

                    AppendLine(sb, depth, indentUnit, tagText);
                    if (!isVoid)
                    {
                        depth++;
                    }

                    break;
                }

                case TokenKind.Text:
                {
                    var trimmed = token.Raw.Trim();
                    if (trimmed.Length > 0)
                    {
                        AppendLine(sb, depth, indentUnit, trimmed);
                    }

                    break;
                }
            }
        }

        return sb.ToString().TrimEnd('\r', '\n');
    }

    private static string FormatSimpleCss(string css, int baseDepth, string indentUnit)
    {
        var sb = new StringBuilder();
        var depth = baseDepth;
        var current = new StringBuilder();

        void Flush(string? suffix = null)
        {
            var line = current.ToString().Trim();
            current.Clear();
            if (line.Length > 0 || suffix is not null)
            {
                AppendIndent(sb, depth, indentUnit);
                sb.Append(line);
                if (suffix is not null)
                {
                    sb.Append(suffix);
                }

                sb.Append('\n');
            }
        }

        for (var i = 0; i < css.Length; i++)
        {
            var c = css[i];
            if (c == '{')
            {
                Flush(" {");
                depth++;
            }
            else if (c == '}')
            {
                var leftover = current.ToString().Trim();
                current.Clear();
                if (leftover.Length > 0)
                {
                    AppendIndent(sb, depth, indentUnit);
                    sb.Append(leftover);
                    sb.Append('\n');
                }

                depth = Math.Max(baseDepth, depth - 1);
                AppendIndent(sb, depth, indentUnit);
                sb.Append("}\n");
            }
            else if (c == ';')
            {
                Flush(";");
            }
            else if (c is '\r' or '\n')
            {
                if (current.Length > 0 && current[^1] != ' ')
                {
                    current.Append(' ');
                }
            }
            else
            {
                if (char.IsWhiteSpace(c))
                {
                    if (current.Length > 0 && current[^1] != ' ')
                    {
                        current.Append(' ');
                    }
                }
                else
                {
                    current.Append(c);
                }
            }
        }

        var tail = current.ToString().Trim();
        if (tail.Length > 0)
        {
            AppendIndent(sb, depth, indentUnit);
            sb.Append(tail);
            sb.Append('\n');
        }

        return sb.ToString();
    }

    private static List<HtmlToken> Tokenize(string source)
    {
        var tokens = new List<HtmlToken>();
        var i = 0;
        var len = source.Length;

        while (i < len)
        {
            if (source[i] == '<')
            {
                if (Matches(source, i, "<!--"))
                {
                    var end = source.IndexOf("-->", i + 4, StringComparison.Ordinal);
                    var tokenEnd = end >= 0 ? end + 3 : len;
                    tokens.Add(new HtmlToken(TokenKind.Comment, string.Empty, source.Substring(i, tokenEnd - i)));
                    i = tokenEnd;
                    continue;
                }

                if (i + 1 < len && source[i + 1] == '!')
                {
                    var end = source.IndexOf('>', i + 2);
                    var tokenEnd = end >= 0 ? end + 1 : len;
                    tokens.Add(new HtmlToken(TokenKind.Declaration, string.Empty, source.Substring(i, tokenEnd - i)));
                    i = tokenEnd;
                    continue;
                }

                var gt = FindTagEnd(source, i + 1);
                if (gt < 0)
                {
                    tokens.Add(new HtmlToken(TokenKind.Text, string.Empty, source.Substring(i)));
                    break;
                }

                var raw = source.Substring(i, gt - i + 1);
                var isClosing = raw.StartsWith("</", StringComparison.Ordinal);
                var isSelfClosing = raw.EndsWith("/>", StringComparison.Ordinal);
                var tagName = ExtractTagName(raw, isClosing);

                var kind = isClosing
                    ? TokenKind.ClosingTag
                    : isSelfClosing
                        ? TokenKind.SelfClosingTag
                        : TokenKind.OpeningTag;

                tokens.Add(new HtmlToken(kind, tagName, raw));
                i = gt + 1;

                if (kind == TokenKind.OpeningTag &&
                    (string.Equals(tagName, "style", StringComparison.OrdinalIgnoreCase) ||
                     RawElements.Contains(tagName)))
                {
                    var closeMarker = $"</{tagName}";
                    var closeIdx = source.IndexOf(closeMarker, i, StringComparison.OrdinalIgnoreCase);
                    var rawEnd = closeIdx >= 0 ? closeIdx : len;
                    tokens.Add(new HtmlToken(TokenKind.RawContent, tagName, source.Substring(i, rawEnd - i)));
                    i = rawEnd;
                }

                continue;
            }

            var nextLt = source.IndexOf('<', i);
            var textEnd = nextLt >= 0 ? nextLt : len;
            tokens.Add(new HtmlToken(TokenKind.Text, string.Empty, source.Substring(i, textEnd - i)));
            i = textEnd;
        }

        return tokens;
    }

    private static int FindTagEnd(string source, int start)
    {
        char? quote = null;
        for (var i = start; i < source.Length; i++)
        {
            var c = source[i];
            if (quote is not null)
            {
                if (c == quote.Value) quote = null;
                continue;
            }

            if (c is '"' or '\'') quote = c;
            else if (c == '>') return i;
        }

        return -1;
    }

    private static string ExtractTagName(string raw, bool isClosing)
    {
        var i = isClosing ? 2 : 1;
        while (i < raw.Length && char.IsWhiteSpace(raw[i])) i++;
        var start = i;
        while (i < raw.Length && (char.IsLetterOrDigit(raw[i]) || raw[i] is '-' or '_' or ':' or '.')) i++;
        return raw.Substring(start, i - start);
    }

    private static void AppendLine(StringBuilder sb, int depth, string indentUnit, string content)
    {
        AppendIndent(sb, depth, indentUnit);
        sb.Append(content);
        sb.Append('\n');
    }

    private static void AppendIndent(StringBuilder sb, int depth, string indentUnit)
    {
        for (var d = 0; d < depth; d++)
        {
            sb.Append(indentUnit);
        }
    }

    private static bool Matches(string text, int index, string value) =>
        index + value.Length <= text.Length &&
        string.CompareOrdinal(text, index, value, 0, value.Length) == 0;

    private enum TokenKind
    {
        Declaration,
        Comment,
        OpeningTag,
        ClosingTag,
        SelfClosingTag,
        Text,
        RawContent
    }

    private readonly record struct HtmlToken(TokenKind Kind, string TagName, string Raw);
}
