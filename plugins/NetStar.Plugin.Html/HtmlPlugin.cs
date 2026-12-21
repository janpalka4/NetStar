using NetStar.Sdk;

namespace NetStar.Plugin.Html;

public sealed class HtmlPlugin : IPlugin
{
    public string Id => "netstar.plugin.html";
    public string Name => "HTML Format Support";
    public Version Version => new(0, 1, 0);

    public void Initialize(IPluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.RegisterLanguageProvider(new HtmlLanguageProvider());
    }

    public void Shutdown() { }
}

public sealed class HtmlLanguageProvider : ILanguageProvider
{
    public string LanguageId => "html";
    public IReadOnlyCollection<string> FileExtensions { get; } = [".html", ".htm", ".xhtml"];

    public ISyntaxHighlightProvider? SyntaxHighlightProvider { get; } = new HtmlSyntaxHighlighter();
    public ISemanticHighlightProvider? SemanticHighlightProvider => null;
    public ICompletionProvider? CompletionProvider { get; } = new HtmlCompletionProvider();
    public IDiagnosticProvider? DiagnosticProvider => null;
    public ISignatureHelpProvider? SignatureHelpProvider => null;
    public IDocumentFormattingProvider? FormattingProvider { get; } = new HtmlDocumentFormatter();
}

public sealed class HtmlSyntaxHighlighter : ISyntaxHighlightProvider
{
    public IReadOnlyList<HighlightSpan> GetSyntaxHighlights(IDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var text = document.GetText();
        var spans = new List<HighlightSpan>();
        var i = 0;
        var len = text.Length;

        while (i < len)
        {
            if (text[i] == '<')
            {
                if (Matches(text, i, "<!--"))
                {
                    var end = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                    var spanEnd = end >= 0 ? end + 3 : len;
                    spans.Add(new HighlightSpan(i, spanEnd - i, HighlightClassifications.Comment));
                    i = spanEnd;
                    continue;
                }

                if (i + 1 < len && text[i + 1] == '!')
                {
                    var end = text.IndexOf('>', i + 2);
                    var spanEnd = end >= 0 ? end + 1 : len;
                    spans.Add(new HighlightSpan(i, spanEnd - i, HighlightClassifications.Keyword));
                    i = spanEnd;
                    continue;
                }

                var tagStart = i;
                var pos = i + 1;
                var isClosingTag = false;
                if (pos < len && text[pos] == '/')
                {
                    isClosingTag = true;
                    pos++;
                }

                var nameStart = pos;
                while (pos < len && IsTagNameChar(text[pos]))
                {
                    pos++;
                }

                if (pos == nameStart)
                {
                    i++;
                    continue;
                }

                var tagName = text.Substring(nameStart, pos - nameStart);
                var isSelfClosing = false;
                spans.Add(new HighlightSpan(tagStart, pos - tagStart, HighlightClassifications.Tag));
                i = pos;

                while (i < len)
                {
                    while (i < len && char.IsWhiteSpace(text[i]))
                    {
                        i++;
                    }

                    if (i >= len)
                    {
                        break;
                    }

                    if (text[i] == '>')
                    {
                        spans.Add(new HighlightSpan(i, 1, HighlightClassifications.Tag));
                        i++;
                        break;
                    }

                    if (text[i] == '/' && i + 1 < len && text[i + 1] == '>')
                    {
                        spans.Add(new HighlightSpan(i, 2, HighlightClassifications.Tag));
                        isSelfClosing = true;
                        i += 2;
                        break;
                    }

                    var attrStart = i;
                    while (i < len && IsTagNameChar(text[i]))
                    {
                        i++;
                    }

                    if (i > attrStart)
                    {
                        spans.Add(new HighlightSpan(attrStart, i - attrStart, HighlightClassifications.Attribute));
                    }
                    else
                    {
                        i++;
                        continue;
                    }

                    while (i < len && char.IsWhiteSpace(text[i]))
                    {
                        i++;
                    }

                    if (i < len && text[i] == '=')
                    {
                        spans.Add(new HighlightSpan(i, 1, HighlightClassifications.Punctuation));
                        i++;
                        while (i < len && char.IsWhiteSpace(text[i]))
                        {
                            i++;
                        }

                        if (i < len && (text[i] == '"' || text[i] == '\''))
                        {
                            var quote = text[i];
                            var valStart = i;
                            i++;
                            while (i < len && text[i] != quote)
                            {
                                i++;
                            }

                            if (i < len)
                            {
                                i++;
                            }

                            spans.Add(new HighlightSpan(valStart, i - valStart, HighlightClassifications.String));
                        }
                        else
                        {
                            var valStart = i;
                            while (i < len && !char.IsWhiteSpace(text[i]) && text[i] != '>')
                            {
                                i++;
                            }

                            if (i > valStart)
                            {
                                spans.Add(new HighlightSpan(valStart, i - valStart, HighlightClassifications.String));
                            }
                        }
                    }
                }

                if (!isClosingTag &&
                    !isSelfClosing &&
                    string.Equals(tagName, "style", StringComparison.OrdinalIgnoreCase))
                {
                    var closeIdx = text.IndexOf("</style", i, StringComparison.OrdinalIgnoreCase);
                    var contentEnd = closeIdx >= 0 ? closeIdx : len;
                    HighlightEmbeddedCss(text, i, contentEnd, spans);
                    i = contentEnd;
                }

                continue;
            }

            if (text[i] == '&')
            {
                var semi = text.IndexOf(';', i + 1);
                if (semi > i + 1 && semi - i <= 12)
                {
                    var valid = true;
                    for (var k = i + 1; k < semi; k++)
                    {
                        var ch = text[k];
                        if (!char.IsLetterOrDigit(ch) && ch != '#')
                        {
                            valid = false;
                            break;
                        }
                    }

                    if (valid)
                    {
                        spans.Add(new HighlightSpan(i, semi - i + 1, HighlightClassifications.Number));
                        i = semi + 1;
                        continue;
                    }
                }
            }

            i++;
        }

        return spans;
    }

    private static bool Matches(string text, int index, string value) =>
        index + value.Length <= text.Length &&
        string.CompareOrdinal(text, index, value, 0, value.Length) == 0;

    private static bool IsTagNameChar(char c) =>
        char.IsLetterOrDigit(c) || c is '_' or '-' or ':' or '.';

    private static void HighlightEmbeddedCss(string text, int startIndex, int endIndex, List<HighlightSpan> spans)
    {
        var i = startIndex;
        var braceDepth = 0;

        while (i < endIndex)
        {
            var c = text[i];

            if (c == '/' && i + 1 < endIndex && text[i + 1] == '*')
            {
                var start = i;
                var end = text.IndexOf("*/", i + 2, endIndex - (i + 2), StringComparison.Ordinal);
                i = end >= 0 ? end + 2 : endIndex;
                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Comment));
                continue;
            }

            if (c is '"' or '\'')
            {
                var quote = c;
                var start = i;
                i++;
                while (i < endIndex)
                {
                    if (text[i] == '\\' && i + 1 < endIndex)
                    {
                        i += 2;
                        continue;
                    }

                    if (text[i] == quote)
                    {
                        i++;
                        break;
                    }

                    i++;
                }

                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.String));
                continue;
            }

            if (c == '@')
            {
                var start = i;
                i++;
                while (i < endIndex && IsCssIdentChar(text[i]))
                {
                    i++;
                }

                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Keyword));
                continue;
            }

            if (c == '#')
            {
                var start = i;
                i++;
                while (i < endIndex && IsCssIdentChar(text[i]))
                {
                    i++;
                }

                var isColor = braceDepth > 0 && IsHex(text.AsSpan(start + 1, i - start - 1));
                spans.Add(new HighlightSpan(start, i - start, isColor ? HighlightClassifications.Method : HighlightClassifications.Type));
                continue;
            }

            if (c == '.' && i + 1 < endIndex && (char.IsLetter(text[i + 1]) || text[i + 1] == '_' || text[i + 1] == '-'))
            {
                var start = i;
                i++;
                while (i < endIndex && IsCssIdentChar(text[i]))
                {
                    i++;
                }

                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Type));
                continue;
            }

            if (char.IsDigit(c))
            {
                var start = i;
                while (i < endIndex && (char.IsDigit(text[i]) || text[i] == '.'))
                {
                    i++;
                }

                while (i < endIndex && (char.IsLetter(text[i]) || text[i] == '%'))
                {
                    i++;
                }

                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Number));
                continue;
            }

            if (c == '{')
            {
                braceDepth++;
                spans.Add(new HighlightSpan(i, 1, HighlightClassifications.Punctuation));
                i++;
                continue;
            }

            if (c == '}')
            {
                braceDepth = Math.Max(0, braceDepth - 1);
                spans.Add(new HighlightSpan(i, 1, HighlightClassifications.Punctuation));
                i++;
                continue;
            }

            if (c is ':' or ';' or ',')
            {
                spans.Add(new HighlightSpan(i, 1, HighlightClassifications.Punctuation));
                i++;
                continue;
            }

            if (char.IsLetter(c) || c is '_' or '-')
            {
                var start = i;
                while (i < endIndex && IsCssIdentChar(text[i]))
                {
                    i++;
                }

                var lookahead = i;
                while (lookahead < endIndex && char.IsWhiteSpace(text[lookahead]))
                {
                    lookahead++;
                }

                if (braceDepth > 0 && lookahead < endIndex && text[lookahead] == ':')
                {
                    spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Property));
                }
                else if (braceDepth == 0)
                {
                    spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Tag));
                }

                continue;
            }

            i++;
        }
    }

    private static bool IsCssIdentChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '-';

    private static bool IsHex(ReadOnlySpan<char> span)
    {
        if (span.Length is not (3 or 4 or 6 or 8))
        {
            return false;
        }

        foreach (var ch in span)
        {
            if (!Uri.IsHexDigit(ch))
            {
                return false;
            }
        }

        return true;
    }
}
