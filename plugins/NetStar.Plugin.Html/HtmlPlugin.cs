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
    public ICompletionProvider? CompletionProvider => null;
    public IDiagnosticProvider? DiagnosticProvider => null;
    public ISignatureHelpProvider? SignatureHelpProvider => null;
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
                if (pos < len && text[pos] == '/')
                {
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
}
