using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Layered syntax highlighter for <c>.razor</c> and <c>.cshtml</c> files.
/// Combines Razor directives/expressions, HTML markup (with Blazor component styling),
/// embedded <c>&lt;style&gt;</c> CSS, and embedded C# via <see cref="CSharpSyntaxHighlighter"/>.
/// </summary>
public sealed class RazorSyntaxHighlighter : ISyntaxHighlightProvider
{
    private static readonly HashSet<string> RazorBlockDirectives = new(StringComparer.Ordinal)
    {
        "code", "functions"
    };

    private static readonly HashSet<string> RazorLineDirectives = new(StringComparer.Ordinal)
    {
        "page", "using", "inject", "model", "inherits", "implements", "layout",
        "attribute", "typeparam", "namespace", "rendermode", "preservewhitespace",
        "addTagHelper", "removeTagHelper", "tagHelperPrefix", "section", "allowAnonymous",
        "authorize"
    };

    private static readonly HashSet<string> RazorControlKeywords = new(StringComparer.Ordinal)
    {
        "if", "for", "foreach", "while", "switch", "try", "lock", "using"
    };

    private readonly CSharpSyntaxHighlighter _csharpHighlighter;

    public RazorSyntaxHighlighter(CSharpSyntaxHighlighter csharpHighlighter)
    {
        _csharpHighlighter = csharpHighlighter ?? throw new ArgumentNullException(nameof(csharpHighlighter));
    }

    public IReadOnlyList<HighlightSpan> GetSyntaxHighlights(IDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var text = document.GetText();
        var spans = new List<HighlightSpan>();
        HighlightRange(text, 0, text.Length, spans);
        return spans;
    }

    private void HighlightRange(string text, int startIndex, int endIndex, List<HighlightSpan> spans)
    {
        var i = startIndex;
        while (i < endIndex)
        {
            var c = text[i];

            // Razor comment: @* ... *@
            if (c == '@' && i + 1 < endIndex && text[i + 1] == '*')
            {
                var close = text.IndexOf("*@", i + 2, endIndex - (i + 2), StringComparison.Ordinal);
                var commentEnd = close >= 0 ? close + 2 : endIndex;
                spans.Add(new HighlightSpan(i, commentEnd - i, HighlightClassifications.Comment));
                i = commentEnd;
                continue;
            }

            // Escaped @@
            if (c == '@' && i + 1 < endIndex && text[i + 1] == '@')
            {
                spans.Add(new HighlightSpan(i, 2, HighlightClassifications.Punctuation));
                i += 2;
                continue;
            }

            // Razor constructs starting with '@'
            if (c == '@')
            {
                i = HighlightRazorConstruct(text, i, endIndex, spans);
                continue;
            }

            // HTML markup
            if (c == '<')
            {
                i = HighlightHtmlTag(text, i, endIndex, spans);
                continue;
            }

            i++;
        }
    }

    private int HighlightRazorConstruct(string text, int atIndex, int endIndex, List<HighlightSpan> spans)
    {
        var next = atIndex + 1;
        if (next >= endIndex)
        {
            return next;
        }

        // Code block: @{ ... }
        if (text[next] == '{')
        {
            spans.Add(new HighlightSpan(atIndex, 1, HighlightClassifications.Keyword));
            var closeBrace = FindMatchingDelimiter(text, next, endIndex, '{', '}');
            var innerStart = next + 1;
            var innerEnd = closeBrace >= 0 ? closeBrace : endIndex;
            spans.Add(new HighlightSpan(next, 1, HighlightClassifications.Punctuation));
            HighlightCSharpSlice(text, innerStart, innerEnd, spans);
            if (closeBrace >= 0)
            {
                spans.Add(new HighlightSpan(closeBrace, 1, HighlightClassifications.Punctuation));
                return closeBrace + 1;
            }

            return endIndex;
        }

        // Explicit expression: @( ... )
        if (text[next] == '(')
        {
            spans.Add(new HighlightSpan(atIndex, 1, HighlightClassifications.Keyword));
            var closeParen = FindMatchingDelimiter(text, next, endIndex, '(', ')');
            var innerStart = next + 1;
            var innerEnd = closeParen >= 0 ? closeParen : endIndex;
            spans.Add(new HighlightSpan(next, 1, HighlightClassifications.Punctuation));
            HighlightCSharpSlice(text, innerStart, innerEnd, spans);
            if (closeParen >= 0)
            {
                spans.Add(new HighlightSpan(closeParen, 1, HighlightClassifications.Punctuation));
                return closeParen + 1;
            }

            return endIndex;
        }

        if (!IsIdentStart(text[next]))
        {
            return next;
        }

        var identEnd = next;
        while (identEnd < endIndex && IsIdentChar(text[identEnd]))
        {
            identEnd++;
        }

        var word = text.Substring(next, identEnd - next);

        // @code { ... } / @functions { ... }
        if (RazorBlockDirectives.Contains(word))
        {
            spans.Add(new HighlightSpan(atIndex, identEnd - atIndex, HighlightClassifications.Keyword));
            var pos = SkipWhitespace(text, identEnd, endIndex);
            if (pos < endIndex && text[pos] == '{')
            {
                var closeBrace = FindMatchingDelimiter(text, pos, endIndex, '{', '}');
                var innerEnd = closeBrace >= 0 ? closeBrace : endIndex;
                spans.Add(new HighlightSpan(pos, 1, HighlightClassifications.Punctuation));
                HighlightCSharpSlice(text, pos + 1, innerEnd, spans);
                if (closeBrace >= 0)
                {
                    spans.Add(new HighlightSpan(closeBrace, 1, HighlightClassifications.Punctuation));
                    return closeBrace + 1;
                }

                return endIndex;
            }

            return identEnd;
        }

        // Line directives (@page "/x", @using Foo.Bar, @inject IFoo Foo, @model Bar, ...)
        if (RazorLineDirectives.Contains(word))
        {
            spans.Add(new HighlightSpan(atIndex, identEnd - atIndex, HighlightClassifications.Keyword));
            var lineEnd = text.IndexOf('\n', identEnd, endIndex - identEnd);
            var sliceEnd = lineEnd >= 0 ? lineEnd : endIndex;
            HighlightCSharpSlice(text, identEnd, sliceEnd, spans);
            return sliceEnd;
        }

        // Control flow (@if (...) { ... }, @foreach (...) { ... }, ...)
        if (RazorControlKeywords.Contains(word))
        {
            spans.Add(new HighlightSpan(atIndex, identEnd - atIndex, HighlightClassifications.Keyword));
            var pos = SkipWhitespace(text, identEnd, endIndex);
            if (pos < endIndex && text[pos] == '(')
            {
                var closeParen = FindMatchingDelimiter(text, pos, endIndex, '(', ')');
                var parenEnd = closeParen >= 0 ? closeParen : endIndex;
                spans.Add(new HighlightSpan(pos, 1, HighlightClassifications.Punctuation));
                HighlightCSharpSlice(text, pos + 1, parenEnd, spans);
                if (closeParen >= 0)
                {
                    spans.Add(new HighlightSpan(closeParen, 1, HighlightClassifications.Punctuation));
                    pos = SkipWhitespace(text, closeParen + 1, endIndex);
                }
                else
                {
                    return endIndex;
                }
            }

            if (pos < endIndex && text[pos] == '{')
            {
                var closeBrace = FindMatchingDelimiter(text, pos, endIndex, '{', '}');
                var innerEnd = closeBrace >= 0 ? closeBrace : endIndex;
                spans.Add(new HighlightSpan(pos, 1, HighlightClassifications.Punctuation));
                HighlightRange(text, pos + 1, innerEnd, spans);
                if (closeBrace >= 0)
                {
                    spans.Add(new HighlightSpan(closeBrace, 1, HighlightClassifications.Punctuation));
                    return closeBrace + 1;
                }

                return endIndex;
            }

            return identEnd;
        }

        // Implicit C# expression: @Foo.Bar(x)
        spans.Add(new HighlightSpan(atIndex, 1, HighlightClassifications.Keyword));
        var exprEnd = identEnd;
        while (exprEnd < endIndex)
        {
            if (text[exprEnd] == '.' && exprEnd + 1 < endIndex && IsIdentStart(text[exprEnd + 1]))
            {
                exprEnd++;
                while (exprEnd < endIndex && IsIdentChar(text[exprEnd]))
                {
                    exprEnd++;
                }

                continue;
            }

            if (text[exprEnd] is '(' or '[')
            {
                var open = text[exprEnd];
                var close = open == '(' ? ')' : ']';
                var match = FindMatchingDelimiter(text, exprEnd, endIndex, open, close);
                if (match >= 0)
                {
                    exprEnd = match + 1;
                    continue;
                }
            }

            break;
        }

        HighlightCSharpSlice(text, next, exprEnd, spans);
        return exprEnd;
    }

    private int HighlightHtmlTag(string text, int i, int endIndex, List<HighlightSpan> spans)
    {
        if (Matches(text, i, "<!--"))
        {
            var end = text.IndexOf("-->", i + 4, endIndex - (i + 4), StringComparison.Ordinal);
            var spanEnd = end >= 0 ? end + 3 : endIndex;
            spans.Add(new HighlightSpan(i, spanEnd - i, HighlightClassifications.Comment));
            return spanEnd;
        }

        if (i + 1 < endIndex && text[i + 1] == '!')
        {
            var end = text.IndexOf('>', i + 2, endIndex - (i + 2));
            var spanEnd = end >= 0 ? end + 1 : endIndex;
            spans.Add(new HighlightSpan(i, spanEnd - i, HighlightClassifications.Keyword));
            return spanEnd;
        }

        var tagStart = i;
        var pos = i + 1;
        var isClosingTag = false;
        if (pos < endIndex && text[pos] == '/')
        {
            isClosingTag = true;
            pos++;
        }

        var nameStart = pos;
        while (pos < endIndex && IsTagNameChar(text[pos]))
        {
            pos++;
        }

        if (pos == nameStart)
        {
            return i + 1;
        }

        var tagName = text.Substring(nameStart, pos - nameStart);
        var isComponent = tagName.Length > 0 && char.IsUpper(tagName[0]);
        var tagClassification = isComponent ? HighlightClassifications.Type : HighlightClassifications.Tag;
        spans.Add(new HighlightSpan(tagStart, pos - tagStart, tagClassification));
        i = pos;

        var isSelfClosing = false;
        while (i < endIndex)
        {
            i = SkipWhitespace(text, i, endIndex);
            if (i >= endIndex)
            {
                break;
            }

            if (text[i] == '>')
            {
                spans.Add(new HighlightSpan(i, 1, tagClassification));
                i++;
                break;
            }

            if (text[i] == '/' && i + 1 < endIndex && text[i + 1] == '>')
            {
                spans.Add(new HighlightSpan(i, 2, tagClassification));
                isSelfClosing = true;
                i += 2;
                break;
            }

            var attrStart = i;
            if (text[i] == '@')
            {
                i++;
            }

            while (i < endIndex && IsTagNameChar(text[i]))
            {
                i++;
            }

            if (i > attrStart)
            {
                var attrClass = text[attrStart] == '@'
                    ? HighlightClassifications.Keyword
                    : HighlightClassifications.Attribute;
                spans.Add(new HighlightSpan(attrStart, i - attrStart, attrClass));
            }
            else
            {
                i++;
                continue;
            }

            i = SkipWhitespace(text, i, endIndex);
            if (i < endIndex && text[i] == '=')
            {
                spans.Add(new HighlightSpan(i, 1, HighlightClassifications.Punctuation));
                i = SkipWhitespace(text, i + 1, endIndex);
                if (i < endIndex && (text[i] == '"' || text[i] == '\''))
                {
                    var quote = text[i];
                    var valStart = i;
                    i++;
                    while (i < endIndex && text[i] != quote)
                    {
                        i++;
                    }

                    var valEnd = i < endIndex ? i + 1 : endIndex;
                    spans.Add(new HighlightSpan(valStart, valEnd - valStart, HighlightClassifications.String));
                    i = valEnd;
                }
                else
                {
                    var valStart = i;
                    while (i < endIndex && !char.IsWhiteSpace(text[i]) && text[i] != '>')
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
            var closeIdx = text.IndexOf("</style", i, endIndex - i, StringComparison.OrdinalIgnoreCase);
            var contentEnd = closeIdx >= 0 ? closeIdx : endIndex;
            HighlightEmbeddedCss(text, i, contentEnd, spans);
            return contentEnd;
        }

        return i;
    }

    private void HighlightCSharpSlice(string text, int startIndex, int endIndex, List<HighlightSpan> spans)
    {
        if (endIndex <= startIndex)
        {
            return;
        }

        var slice = text.Substring(startIndex, endIndex - startIndex);
        var csharpSpans = _csharpHighlighter.GetSyntaxHighlights(new SliceDocument(slice));
        foreach (var span in csharpSpans)
        {
            spans.Add(new HighlightSpan(startIndex + span.Start, span.Length, span.Classification));
        }
    }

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
                    if (text[i] == '\\' && i + 1 < endIndex) { i += 2; continue; }
                    if (text[i] == quote) { i++; break; }
                    i++;
                }

                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.String));
                continue;
            }

            if (c == '@')
            {
                var start = i;
                i++;
                while (i < endIndex && IsCssIdentChar(text[i])) i++;
                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Keyword));
                continue;
            }

            if (c == '#')
            {
                var start = i;
                i++;
                while (i < endIndex && IsCssIdentChar(text[i])) i++;
                var isColor = braceDepth > 0 && IsHex(text.AsSpan(start + 1, i - start - 1));
                spans.Add(new HighlightSpan(start, i - start, isColor ? HighlightClassifications.Method : HighlightClassifications.Type));
                continue;
            }

            if (c == '.' && i + 1 < endIndex && (char.IsLetter(text[i + 1]) || text[i + 1] is '_' or '-'))
            {
                var start = i;
                i++;
                while (i < endIndex && IsCssIdentChar(text[i])) i++;
                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Type));
                continue;
            }

            if (char.IsDigit(c))
            {
                var start = i;
                while (i < endIndex && (char.IsDigit(text[i]) || text[i] == '.')) i++;
                while (i < endIndex && (char.IsLetter(text[i]) || text[i] == '%')) i++;
                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Number));
                continue;
            }

            if (c == '{') { braceDepth++; spans.Add(new HighlightSpan(i++, 1, HighlightClassifications.Punctuation)); continue; }
            if (c == '}') { braceDepth = Math.Max(0, braceDepth - 1); spans.Add(new HighlightSpan(i++, 1, HighlightClassifications.Punctuation)); continue; }
            if (c is ':' or ';' or ',') { spans.Add(new HighlightSpan(i++, 1, HighlightClassifications.Punctuation)); continue; }

            if (char.IsLetter(c) || c is '_' or '-')
            {
                var start = i;
                while (i < endIndex && IsCssIdentChar(text[i])) i++;
                var lookahead = SkipWhitespace(text, i, endIndex);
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

    private static int FindMatchingDelimiter(string text, int openIndex, int endIndex, char open, char close)
    {
        var depth = 0;
        var i = openIndex;
        while (i < endIndex)
        {
            var c = text[i];
            if (c is '"' or '\'')
            {
                var quote = c;
                i++;
                while (i < endIndex)
                {
                    if (text[i] == '\\' && i + 1 < endIndex) { i += 2; continue; }
                    if (text[i] == quote) { i++; break; }
                    i++;
                }

                continue;
            }

            if (c == '/' && i + 1 < endIndex && text[i + 1] == '/')
            {
                var nl = text.IndexOf('\n', i + 2, endIndex - (i + 2));
                i = nl >= 0 ? nl + 1 : endIndex;
                continue;
            }

            if (c == '/' && i + 1 < endIndex && text[i + 1] == '*')
            {
                var end = text.IndexOf("*/", i + 2, endIndex - (i + 2), StringComparison.Ordinal);
                i = end >= 0 ? end + 2 : endIndex;
                continue;
            }

            if (c == open)
            {
                depth++;
            }
            else if (c == close)
            {
                depth--;
                if (depth == 0)
                {
                    return i;
                }
            }

            i++;
        }

        return -1;
    }

    private static int SkipWhitespace(string text, int i, int endIndex)
    {
        while (i < endIndex && char.IsWhiteSpace(text[i]))
        {
            i++;
        }

        return i;
    }

    private static bool Matches(string text, int index, string value) =>
        index + value.Length <= text.Length &&
        string.CompareOrdinal(text, index, value, 0, value.Length) == 0;

    private static bool IsTagNameChar(char c) =>
        char.IsLetterOrDigit(c) || c is '_' or '-' or ':' or '.';

    private static bool IsCssIdentChar(char c) =>
        char.IsLetterOrDigit(c) || c is '_' or '-';

    private static bool IsIdentStart(char c) =>
        char.IsLetter(c) || c == '_';

    private static bool IsIdentChar(char c) =>
        char.IsLetterOrDigit(c) || c == '_';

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

    private sealed class SliceDocument(string text) : IDocument
    {
        public string Id => "razor-slice";
        public string FilePath => string.Empty;
        public string LanguageId => "csharp";
        public int Version => 0;
        public string GetText() => text;
    }
}
