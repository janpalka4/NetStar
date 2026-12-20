using NetStar.Sdk;

namespace NetStar.Plugin.Markdown;

public sealed class MarkdownPlugin : IPlugin
{
    public string Id => "netstar.plugin.markdown";
    public string Name => "Markdown Format & Preview";
    public Version Version => new(0, 1, 0);

    public void Initialize(IPluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.RegisterLanguageProvider(new MarkdownLanguageProvider());
    }

    public void Shutdown() { }
}

public sealed class MarkdownLanguageProvider : ILanguageProvider
{
    public string LanguageId => "markdown";
    public IReadOnlyCollection<string> FileExtensions { get; } = [".md", ".markdown", ".mdx"];

    public ISyntaxHighlightProvider? SyntaxHighlightProvider { get; } = new MarkdownSyntaxHighlighter();
    public ISemanticHighlightProvider? SemanticHighlightProvider => null;
    public ICompletionProvider? CompletionProvider => null;
    public IDiagnosticProvider? DiagnosticProvider => null;
    public ISignatureHelpProvider? SignatureHelpProvider => null;
    public IDocumentPreviewProvider? PreviewProvider { get; } = new MarkdownPreviewProvider();
}

public sealed class MarkdownSyntaxHighlighter : ISyntaxHighlightProvider
{
    public IReadOnlyList<HighlightSpan> GetSyntaxHighlights(IDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var text = document.GetText();
        var spans = new List<HighlightSpan>();
        var len = text.Length;
        var lineStart = 0;
        var inCodeFence = false;

        while (lineStart < len)
        {
            var lineEnd = lineStart;
            while (lineEnd < len && text[lineEnd] != '\n' && text[lineEnd] != '\r')
            {
                lineEnd++;
            }

            HighlightLine(text, lineStart, lineEnd, ref inCodeFence, spans);

            if (lineEnd < len && text[lineEnd] == '\r' && lineEnd + 1 < len && text[lineEnd + 1] == '\n')
            {
                lineStart = lineEnd + 2;
            }
            else
            {
                lineStart = lineEnd + 1;
            }
        }

        return spans;
    }

    private static void HighlightLine(string text, int start, int end, ref bool inCodeFence, List<HighlightSpan> spans)
    {
        var lineLen = end - start;
        if (lineLen == 0)
        {
            return;
        }

        var trimmedStart = start;
        while (trimmedStart < end && text[trimmedStart] == ' ')
        {
            trimmedStart++;
        }

        // Fenced code block ``` or ~~~
        if (end - trimmedStart >= 3 &&
            ((text[trimmedStart] == '`' && text[trimmedStart + 1] == '`' && text[trimmedStart + 2] == '`') ||
             (text[trimmedStart] == '~' && text[trimmedStart + 1] == '~' && text[trimmedStart + 2] == '~')))
        {
            spans.Add(new HighlightSpan(trimmedStart, end - trimmedStart, HighlightClassifications.String));
            inCodeFence = !inCodeFence;
            return;
        }

        if (inCodeFence)
        {
            spans.Add(new HighlightSpan(start, lineLen, HighlightClassifications.String));
            return;
        }

        // Headings # ...
        if (trimmedStart < end && text[trimmedStart] == '#')
        {
            var hashEnd = trimmedStart;
            while (hashEnd < end && text[hashEnd] == '#')
            {
                hashEnd++;
            }

            if (hashEnd < end && text[hashEnd] == ' ')
            {
                spans.Add(new HighlightSpan(trimmedStart, end - trimmedStart, HighlightClassifications.Tag));
                return;
            }
        }

        // Horizontal rule --- / *** / ___
        if (IsHorizontalRule(text, trimmedStart, end))
        {
            spans.Add(new HighlightSpan(trimmedStart, end - trimmedStart, HighlightClassifications.Punctuation));
            return;
        }

        // Blockquote > ...
        if (trimmedStart < end && text[trimmedStart] == '>')
        {
            spans.Add(new HighlightSpan(trimmedStart, end - trimmedStart, HighlightClassifications.Comment));
            return;
        }

        // List marker (-, *, +, or 1.)
        var inlineStart = trimmedStart;
        if (trimmedStart + 1 < end && text[trimmedStart] is '-' or '*' or '+' && text[trimmedStart + 1] == ' ')
        {
            spans.Add(new HighlightSpan(trimmedStart, 1, HighlightClassifications.Number));
            inlineStart = trimmedStart + 2;
        }
        else if (trimmedStart < end && char.IsDigit(text[trimmedStart]))
        {
            var d = trimmedStart;
            while (d < end && char.IsDigit(text[d]))
            {
                d++;
            }

            if (d + 1 < end && text[d] == '.' && text[d + 1] == ' ')
            {
                spans.Add(new HighlightSpan(trimmedStart, d - trimmedStart + 1, HighlightClassifications.Number));
                inlineStart = d + 2;
            }
        }

        HighlightInline(text, inlineStart, end, spans);
    }

    private static void HighlightInline(string text, int start, int end, List<HighlightSpan> spans)
    {
        var i = start;
        while (i < end)
        {
            var c = text[i];

            // Inline code `...`
            if (c == '`')
            {
                var close = text.IndexOf('`', i + 1, end - (i + 1));
                if (close > i)
                {
                    spans.Add(new HighlightSpan(i, close - i + 1, HighlightClassifications.String));
                    i = close + 1;
                    continue;
                }
            }

            // Link [label](url)
            if (c == '[')
            {
                var closeBracket = text.IndexOf(']', i + 1, end - (i + 1));
                if (closeBracket > i && closeBracket + 1 < end && text[closeBracket + 1] == '(')
                {
                    var closeParen = text.IndexOf(')', closeBracket + 2, end - (closeBracket + 2));
                    if (closeParen > closeBracket + 1)
                    {
                        spans.Add(new HighlightSpan(i, closeBracket - i + 1, HighlightClassifications.Type));
                        spans.Add(new HighlightSpan(closeBracket + 1, closeParen - closeBracket, HighlightClassifications.Property));
                        i = closeParen + 1;
                        continue;
                    }
                }
            }

            // Bold **...**
            if (c == '*' && i + 1 < end && text[i + 1] == '*')
            {
                var close = text.IndexOf("**", i + 2, end - (i + 2), StringComparison.Ordinal);
                if (close > i + 1)
                {
                    spans.Add(new HighlightSpan(i, close - i + 2, HighlightClassifications.Attribute));
                    i = close + 2;
                    continue;
                }
            }

            // Italic *...*
            if (c == '*')
            {
                var close = text.IndexOf('*', i + 1, end - (i + 1));
                if (close > i + 1)
                {
                    spans.Add(new HighlightSpan(i, close - i + 1, HighlightClassifications.Keyword));
                    i = close + 1;
                    continue;
                }
            }

            i++;
        }
    }

    private static bool IsHorizontalRule(string text, int start, int end)
    {
        var count = 0;
        char? marker = null;
        for (var i = start; i < end; i++)
        {
            var c = text[i];
            if (c == ' ')
            {
                continue;
            }

            if (c is not ('-' or '*' or '_'))
            {
                return false;
            }

            if (marker is null)
            {
                marker = c;
            }
            else if (marker != c)
            {
                return false;
            }

            count++;
        }

        return count >= 3;
    }
}
