using NetStar.Sdk;

namespace NetStar.Plugin.Xaml;

/// <summary>
/// Layered syntax highlighter that runs on top of base XML highlighting (<c>BaseLanguageId = "xml"</c>).
/// Adds semantic coloring for markup extensions (<c>{Binding ...}</c>, <c>{StaticResource ...}</c>),
/// <c>x:</c> directives, and property-element tags (<c>&lt;Grid.RowDefinitions&gt;</c>).
/// </summary>
public sealed class XamlSyntaxHighlighter : ISyntaxHighlightProvider
{
    public IReadOnlyList<HighlightSpan> GetSyntaxHighlights(IDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Highlight(document.GetText());
    }

    public static IReadOnlyList<HighlightSpan> Highlight(string text)
    {
        var spans = new List<HighlightSpan>();
        var i = 0;
        var len = text.Length;

        while (i < len)
        {
            if (text[i] != '<')
            {
                i++;
                continue;
            }

            // Skip comments, CDATA, PI, DOCTYPE
            if (Matches(text, i, "<!--"))
            {
                var end = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                i = end >= 0 ? end + 3 : len;
                continue;
            }

            if (Matches(text, i, "<![CDATA["))
            {
                var end = text.IndexOf("]]>", i + 9, StringComparison.Ordinal);
                i = end >= 0 ? end + 3 : len;
                continue;
            }

            if (i + 1 < len && (text[i + 1] == '?' || text[i + 1] == '!'))
            {
                var end = text.IndexOf('>', i + 2);
                i = end >= 0 ? end + 1 : len;
                continue;
            }

            // Inside opening or closing tag
            var pos = i + 1;
            if (pos < len && text[pos] == '/')
            {
                pos++;
            }

            var nameStart = pos;
            while (pos < len && IsNameChar(text[pos]))
            {
                pos++;
            }

            // Highlight property element dot suffix (e.g. Grid.RowDefinitions)
            var dotIdx = text.IndexOf('.', nameStart, pos - nameStart);
            if (dotIdx > nameStart && dotIdx + 1 < pos)
            {
                spans.Add(new HighlightSpan(dotIdx, 1, HighlightClassifications.Punctuation));
                spans.Add(new HighlightSpan(dotIdx + 1, pos - (dotIdx + 1), HighlightClassifications.Property));
            }

            i = pos;

            // Scan attributes inside tag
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
                    i++;
                    break;
                }

                if (text[i] == '/' && i + 1 < len && text[i + 1] == '>')
                {
                    i += 2;
                    break;
                }

                var attrStart = i;
                while (i < len && IsNameChar(text[i]))
                {
                    i++;
                }

                if (i == attrStart)
                {
                    i++;
                    continue;
                }

                var attrName = text.AsSpan(attrStart, i - attrStart);
                if (attrName.StartsWith("x:".AsSpan(), StringComparison.Ordinal))
                {
                    spans.Add(new HighlightSpan(attrStart, 2, HighlightClassifications.Keyword));
                }
                else if (attrName.StartsWith("xmlns".AsSpan(), StringComparison.Ordinal))
                {
                    spans.Add(new HighlightSpan(attrStart, i - attrStart, HighlightClassifications.Keyword));
                }
                else
                {
                    var attrDot = attrName.IndexOf('.');
                    if (attrDot > 0)
                    {
                        spans.Add(new HighlightSpan(attrStart, attrDot, HighlightClassifications.Type));
                        spans.Add(new HighlightSpan(attrStart + attrDot, 1, HighlightClassifications.Punctuation));
                        spans.Add(new HighlightSpan(attrStart + attrDot + 1, attrName.Length - attrDot - 1, HighlightClassifications.Attribute));
                    }
                }

                while (i < len && char.IsWhiteSpace(text[i]))
                {
                    i++;
                }

                if (i < len && text[i] == '=')
                {
                    i++;
                    while (i < len && char.IsWhiteSpace(text[i]))
                    {
                        i++;
                    }

                    if (i < len && (text[i] == '"' || text[i] == '\''))
                    {
                        var quote = text[i];
                        var valStart = i + 1;
                        var valEnd = text.IndexOf(quote, valStart);
                        if (valEnd < 0)
                        {
                            valEnd = len;
                        }

                        var valueSpan = text.AsSpan(valStart, valEnd - valStart);
                        var trimmed = valueSpan.TrimStart();
                        if (trimmed.StartsWith("{".AsSpan(), StringComparison.Ordinal) &&
                            !trimmed.StartsWith("{}".AsSpan(), StringComparison.Ordinal))
                        {
                            HighlightMarkupExtension(text, valStart, valEnd, spans);
                        }

                        i = valEnd < len ? valEnd + 1 : len;
                    }
                }
            }
        }

        return spans;
    }

    private static void HighlightMarkupExtension(string text, int start, int end, List<HighlightSpan> spans)
    {
        var i = start;
        while (i < end && char.IsWhiteSpace(text[i]))
        {
            i++;
        }

        if (i >= end || text[i] != '{')
        {
            return;
        }

        // Recursively highlight nested { ... }
        spans.Add(new HighlightSpan(i, 1, HighlightClassifications.Punctuation));
        i++;

        while (i < end && char.IsWhiteSpace(text[i]))
        {
            i++;
        }

        // Extension name (e.g. Binding, StaticResource, x:Type)
        var extStart = i;
        while (i < end && IsNameChar(text[i]))
        {
            i++;
        }

        if (i > extStart)
        {
            spans.Add(new HighlightSpan(extStart, i - extStart, HighlightClassifications.Type));
        }

        while (i < end)
        {
            while (i < end && (char.IsWhiteSpace(text[i]) || text[i] == ','))
            {
                if (text[i] == ',')
                {
                    spans.Add(new HighlightSpan(i, 1, HighlightClassifications.Punctuation));
                }

                i++;
            }

            if (i >= end)
            {
                break;
            }

            if (text[i] == '}')
            {
                spans.Add(new HighlightSpan(i, 1, HighlightClassifications.Punctuation));
                i++;
                continue;
            }

            if (text[i] == '{')
            {
                var nestedEnd = FindMatchingBrace(text, i, end);
                HighlightMarkupExtension(text, i, nestedEnd, spans);
                i = nestedEnd;
                continue;
            }

            // Parameter or positional value
            var tokStart = i;
            while (i < end && !char.IsWhiteSpace(text[i]) && text[i] != ',' && text[i] != '=' && text[i] != '}' && text[i] != '{')
            {
                i++;
            }

            var tokEnd = i;
            var afterWs = i;
            while (afterWs < end && char.IsWhiteSpace(text[afterWs]))
            {
                afterWs++;
            }

            if (afterWs < end && text[afterWs] == '=')
            {
                if (tokEnd > tokStart)
                {
                    spans.Add(new HighlightSpan(tokStart, tokEnd - tokStart, HighlightClassifications.Property));
                }

                spans.Add(new HighlightSpan(afterWs, 1, HighlightClassifications.Punctuation));
                i = afterWs + 1;
            }
            else if (tokEnd == tokStart)
            {
                i++;
            }
        }
    }

    private static int FindMatchingBrace(string text, int openIndex, int limit)
    {
        var depth = 0;
        for (var i = openIndex; i < limit; i++)
        {
            if (text[i] == '{')
            {
                depth++;
            }
            else if (text[i] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return i + 1;
                }
            }
        }

        return limit;
    }

    private static bool Matches(string text, int index, string value) =>
        index + value.Length <= text.Length &&
        string.CompareOrdinal(text, index, value, 0, value.Length) == 0;

    private static bool IsNameChar(char c) =>
        char.IsLetterOrDigit(c) || c is '_' or '-' or ':' or '.';
}
