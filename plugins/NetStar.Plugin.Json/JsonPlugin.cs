using NetStar.Sdk;

namespace NetStar.Plugin.Json;

public sealed class JsonPlugin : IPlugin
{
    public string Id => "netstar.plugin.json";
    public string Name => "JSON Format Support";
    public Version Version => new(0, 1, 0);

    public void Initialize(IPluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.RegisterLanguageProvider(new JsonLanguageProvider());
    }

    public void Shutdown() { }
}

public sealed class JsonLanguageProvider : ILanguageProvider
{
    public string LanguageId => "json";
    public IReadOnlyCollection<string> FileExtensions { get; } = [".json", ".jsonc", ".json5", ".webmanifest"];

    public ISyntaxHighlightProvider? SyntaxHighlightProvider { get; } = new JsonSyntaxHighlighter();
    public ISemanticHighlightProvider? SemanticHighlightProvider => null;
    public ICompletionProvider? CompletionProvider => null;
    public IDiagnosticProvider? DiagnosticProvider => null;
    public ISignatureHelpProvider? SignatureHelpProvider => null;
    public IDocumentFormattingProvider? FormattingProvider { get; } = new JsonDocumentFormatter();
}

public sealed class JsonSyntaxHighlighter : ISyntaxHighlightProvider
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
            var c = text[i];

            // Line comment (JSONC)
            if (c == '/' && i + 1 < len && text[i + 1] == '/')
            {
                var start = i;
                i += 2;
                while (i < len && text[i] != '\n' && text[i] != '\r')
                {
                    i++;
                }

                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Comment));
                continue;
            }

            // Block comment (JSONC)
            if (c == '/' && i + 1 < len && text[i + 1] == '*')
            {
                var start = i;
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end >= 0 ? end + 2 : len;
                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Comment));
                continue;
            }

            // String or property key
            if (c == '"')
            {
                var start = i;
                i++;
                while (i < len)
                {
                    if (text[i] == '\\' && i + 1 < len)
                    {
                        i += 2;
                        continue;
                    }

                    if (text[i] == '"')
                    {
                        i++;
                        break;
                    }

                    if (text[i] == '\n')
                    {
                        break;
                    }

                    i++;
                }

                var lookahead = i;
                while (lookahead < len && char.IsWhiteSpace(text[lookahead]))
                {
                    lookahead++;
                }

                var isKey = lookahead < len && text[lookahead] == ':';
                spans.Add(new HighlightSpan(start, i - start, isKey ? HighlightClassifications.Property : HighlightClassifications.String));
                continue;
            }

            // Numbers
            if (char.IsDigit(c) || (c == '-' && i + 1 < len && char.IsDigit(text[i + 1])))
            {
                var start = i;
                i++;
                while (i < len && (char.IsDigit(text[i]) || text[i] is '.' or 'e' or 'E' or '+' or '-'))
                {
                    i++;
                }

                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Number));
                continue;
            }

            // Keywords: true, false, null
            if (char.IsLetter(c))
            {
                var start = i;
                while (i < len && char.IsLetterOrDigit(text[i]))
                {
                    i++;
                }

                var word = text.AsSpan(start, i - start);
                if (word.SequenceEqual("true") || word.SequenceEqual("false") || word.SequenceEqual("null"))
                {
                    spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Keyword));
                }

                continue;
            }

            if (c is '{' or '}' or '[' or ']' or ':' or ',')
            {
                spans.Add(new HighlightSpan(i, 1, HighlightClassifications.Punctuation));
            }

            i++;
        }

        return spans;
    }
}
