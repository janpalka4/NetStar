using NetStar.Sdk;

namespace NetStar.Plugin.Yaml;

public sealed class YamlPlugin : IPlugin
{
    public string Id => "netstar.plugin.yaml";
    public string Name => "YAML Format Support";
    public Version Version => new(0, 1, 0);

    public void Initialize(IPluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.RegisterLanguageProvider(new YamlLanguageProvider());
    }

    public void Shutdown() { }
}

public sealed class YamlLanguageProvider : ILanguageProvider
{
    public string LanguageId => "yaml";
    public IReadOnlyCollection<string> FileExtensions { get; } = [".yml", ".yaml"];

    public ISyntaxHighlightProvider? SyntaxHighlightProvider { get; } = new YamlSyntaxHighlighter();
    public ISemanticHighlightProvider? SemanticHighlightProvider => null;
    public ICompletionProvider? CompletionProvider => null;
    public IDiagnosticProvider? DiagnosticProvider => null;
    public ISignatureHelpProvider? SignatureHelpProvider => null;
}

public sealed class YamlSyntaxHighlighter : ISyntaxHighlightProvider
{
    private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "true", "false", "null", "yes", "no", "on", "off", "~"
    };

    public IReadOnlyList<HighlightSpan> GetSyntaxHighlights(IDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var text = document.GetText();
        var spans = new List<HighlightSpan>();
        var len = text.Length;
        var lineStart = 0;

        while (lineStart < len)
        {
            var lineEnd = lineStart;
            while (lineEnd < len && text[lineEnd] != '\n' && text[lineEnd] != '\r')
            {
                lineEnd++;
            }

            HighlightLine(text, lineStart, lineEnd, spans);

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

    private static void HighlightLine(string text, int lineStart, int lineEnd, List<HighlightSpan> spans)
    {
        var i = lineStart;
        while (i < lineEnd && (text[i] == ' ' || text[i] == '\t'))
        {
            i++;
        }

        if (i >= lineEnd)
        {
            return;
        }

        // Full-line comment
        if (text[i] == '#')
        {
            spans.Add(new HighlightSpan(i, lineEnd - i, HighlightClassifications.Comment));
            return;
        }

        // Document markers --- or ...
        var trimmedLen = lineEnd - i;
        if (trimmedLen == 3 && (string.CompareOrdinal(text, i, "---", 0, 3) == 0 ||
                                string.CompareOrdinal(text, i, "...", 0, 3) == 0))
        {
            spans.Add(new HighlightSpan(i, 3, HighlightClassifications.Punctuation));
            return;
        }

        // List dash `- `
        if (text[i] == '-' && (i + 1 == lineEnd || text[i + 1] == ' '))
        {
            spans.Add(new HighlightSpan(i, 1, HighlightClassifications.Punctuation));
            i++;
            while (i < lineEnd && text[i] == ' ')
            {
                i++;
            }
        }

        // Check for key: value on this line (outside quotes/comments)
        var colonIndex = FindMappingColon(text, i, lineEnd);
        if (colonIndex > i)
        {
            var keyEnd = colonIndex;
            while (keyEnd > i && char.IsWhiteSpace(text[keyEnd - 1]))
            {
                keyEnd--;
            }

            if (keyEnd > i)
            {
                spans.Add(new HighlightSpan(i, keyEnd - i, HighlightClassifications.Property));
            }

            spans.Add(new HighlightSpan(colonIndex, 1, HighlightClassifications.Punctuation));
            i = colonIndex + 1;
        }

        HighlightValue(text, i, lineEnd, spans);
    }

    private static int FindMappingColon(string text, int start, int end)
    {
        var inSingle = false;
        var inDouble = false;

        for (var i = start; i < end; i++)
        {
            var c = text[i];
            if (c == '\\' && inDouble && i + 1 < end)
            {
                i++;
                continue;
            }

            if (c == '\'' && !inDouble)
            {
                inSingle = !inSingle;
            }
            else if (c == '"' && !inSingle)
            {
                inDouble = !inDouble;
            }
            else if (c == '#' && !inSingle && !inDouble && (i == start || text[i - 1] == ' '))
            {
                return -1;
            }
            else if (c == ':' && !inSingle && !inDouble && (i + 1 == end || char.IsWhiteSpace(text[i + 1])))
            {
                return i;
            }
        }

        return -1;
    }

    private static void HighlightValue(string text, int start, int end, List<HighlightSpan> spans)
    {
        var i = start;
        while (i < end)
        {
            var c = text[i];

            if (c == '#' && (i == start || char.IsWhiteSpace(text[i - 1])))
            {
                spans.Add(new HighlightSpan(i, end - i, HighlightClassifications.Comment));
                return;
            }

            if (c is '"' or '\'')
            {
                var quote = c;
                var qStart = i;
                i++;
                while (i < end)
                {
                    if (quote == '"' && text[i] == '\\' && i + 1 < end)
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

                spans.Add(new HighlightSpan(qStart, i - qStart, HighlightClassifications.String));
                continue;
            }

            if (c is '&' or '*')
            {
                var aStart = i;
                i++;
                while (i < end && !char.IsWhiteSpace(text[i]) && text[i] is not (',' or ']' or '}'))
                {
                    i++;
                }

                if (i > aStart + 1)
                {
                    spans.Add(new HighlightSpan(aStart, i - aStart, HighlightClassifications.Type));
                    continue;
                }
            }

            if (c == '!')
            {
                var tStart = i;
                i++;
                while (i < end && !char.IsWhiteSpace(text[i]))
                {
                    i++;
                }

                if (i > tStart + 1)
                {
                    spans.Add(new HighlightSpan(tStart, i - tStart, HighlightClassifications.Tag));
                    continue;
                }
            }

            if (!char.IsWhiteSpace(c))
            {
                var tokStart = i;
                while (i < end && !char.IsWhiteSpace(text[i]) && text[i] is not (',' or '[' or ']' or '{' or '}'))
                {
                    i++;
                }

                var tok = text.Substring(tokStart, i - tokStart);
                if (Keywords.Contains(tok))
                {
                    spans.Add(new HighlightSpan(tokStart, i - tokStart, HighlightClassifications.Keyword));
                }
                else if (double.TryParse(tok, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
                {
                    spans.Add(new HighlightSpan(tokStart, i - tokStart, HighlightClassifications.Number));
                }

                continue;
            }

            i++;
        }
    }
}
