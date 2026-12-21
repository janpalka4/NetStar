using NetStar.Sdk;

namespace NetStar.Plugin.Css;

public sealed class CssPlugin : IPlugin
{
    public string Id => "netstar.plugin.css";
    public string Name => "CSS Format Support";
    public Version Version => new(0, 1, 0);

    public void Initialize(IPluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.RegisterLanguageProvider(new CssLanguageProvider());
    }

    public void Shutdown() { }
}

public sealed class CssLanguageProvider : ILanguageProvider
{
    public string LanguageId => "css";
    public IReadOnlyCollection<string> FileExtensions { get; } = [".css"];

    public ISyntaxHighlightProvider? SyntaxHighlightProvider { get; } = new CssSyntaxHighlighter();
    public ISemanticHighlightProvider? SemanticHighlightProvider => null;
    public ICompletionProvider? CompletionProvider { get; } = new CssCompletionProvider();
    public IDiagnosticProvider? DiagnosticProvider => null;
    public ISignatureHelpProvider? SignatureHelpProvider => null;
    public IDocumentFormattingProvider? FormattingProvider { get; } = new CssDocumentFormatter();
}

public sealed class CssSyntaxHighlighter : ISyntaxHighlightProvider
{
    public IReadOnlyList<HighlightSpan> GetSyntaxHighlights(IDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var text = document.GetText();
        var spans = new List<HighlightSpan>();
        var i = 0;
        var len = text.Length;
        var braceDepth = 0;

        while (i < len)
        {
            var c = text[i];

            // Block comment /* ... */
            if (c == '/' && i + 1 < len && text[i + 1] == '*')
            {
                var start = i;
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end >= 0 ? end + 2 : len;
                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Comment));
                continue;
            }

            // Strings
            if (c is '"' or '\'')
            {
                var quote = c;
                var start = i;
                i++;
                while (i < len)
                {
                    if (text[i] == '\\' && i + 1 < len)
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

            // At-rules (@media, @import, @keyframes, ...)
            if (c == '@')
            {
                var start = i;
                i++;
                while (i < len && IsIdentChar(text[i]))
                {
                    i++;
                }

                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Keyword));
                continue;
            }

            // Hex colors (#fff, #fafafa) or ID selectors (#app)
            if (c == '#')
            {
                var start = i;
                i++;
                while (i < len && IsIdentChar(text[i]))
                {
                    i++;
                }

                var isColor = braceDepth > 0 && IsHex(text.AsSpan(start + 1, i - start - 1));
                spans.Add(new HighlightSpan(start, i - start, isColor ? HighlightClassifications.Method : HighlightClassifications.Type));
                continue;
            }

            // Class selectors (.btn) when outside declaration values
            if (c == '.' && i + 1 < len && (char.IsLetter(text[i + 1]) || text[i + 1] == '_' || text[i + 1] == '-'))
            {
                var start = i;
                i++;
                while (i < len && IsIdentChar(text[i]))
                {
                    i++;
                }

                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Type));
                continue;
            }

            // Numbers + CSS units
            if (char.IsDigit(c))
            {
                var start = i;
                while (i < len && (char.IsDigit(text[i]) || text[i] == '.'))
                {
                    i++;
                }

                while (i < len && (char.IsLetter(text[i]) || text[i] == '%'))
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

            if (IsIdentStart(c))
            {
                var start = i;
                while (i < len && IsIdentChar(text[i]))
                {
                    i++;
                }

                var lookahead = i;
                while (lookahead < len && char.IsWhiteSpace(text[lookahead]))
                {
                    lookahead++;
                }

                if (braceDepth > 0 && lookahead < len && text[lookahead] == ':')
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

        return spans;
    }

    private static bool IsIdentStart(char c) => char.IsLetter(c) || c is '_' or '-';
    private static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '-';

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
