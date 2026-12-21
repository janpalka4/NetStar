using NetStar.Sdk;

namespace NetStar.Plugin.Csv;

public sealed class CsvPlugin : IPlugin
{
    public string Id => "netstar.plugin.csv";
    public string Name => "CSV Rainbow Format Support";
    public Version Version => new(0, 1, 0);

    public void Initialize(IPluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.RegisterLanguageProvider(new CsvLanguageProvider());
    }

    public void Shutdown() { }
}

public sealed class CsvLanguageProvider : ILanguageProvider
{
    public string LanguageId => "csv";
    public IReadOnlyCollection<string> FileExtensions { get; } = [".csv", ".tsv"];

    public ISyntaxHighlightProvider? SyntaxHighlightProvider { get; } = new CsvRainbowSyntaxHighlighter();
    public ISemanticHighlightProvider? SemanticHighlightProvider => null;
    public ICompletionProvider? CompletionProvider => null;
    public IDiagnosticProvider? DiagnosticProvider => null;
    public ISignatureHelpProvider? SignatureHelpProvider => null;
}

/// <summary>
/// Highlights CSV/TSV files with rainbow column coloring (<c>syntax.rainbow0</c>..`syntax.rainbow6`).
/// Respects quoted fields so embedded delimiters do not shift column colors.
/// </summary>
public sealed class CsvRainbowSyntaxHighlighter : ISyntaxHighlightProvider
{
    public IReadOnlyList<HighlightSpan> GetSyntaxHighlights(IDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var text = document.GetText();
        var spans = new List<HighlightSpan>();
        var len = text.Length;
        if (len == 0)
        {
            return spans;
        }

        var palette = HighlightClassifications.Rainbow;
        var delimiter = DetectDelimiter(document.FilePath, text);
        var i = 0;

        while (i < len)
        {
            var colIndex = 0;
            var fieldStart = i;
            var inQuotes = false;

            while (i < len)
            {
                var c = text[i];

                if (c == '"')
                {
                    if (inQuotes && i + 1 < len && text[i + 1] == '"')
                    {
                        i += 2;
                        continue;
                    }

                    inQuotes = !inQuotes;
                    i++;
                    continue;
                }

                if (!inQuotes && (c == '\n' || c == '\r'))
                {
                    break;
                }

                if (!inQuotes && c == delimiter)
                {
                    if (i > fieldStart)
                    {
                        spans.Add(new HighlightSpan(fieldStart, i - fieldStart, palette[colIndex % palette.Count]));
                    }

                    spans.Add(new HighlightSpan(i, 1, HighlightClassifications.Punctuation));
                    colIndex++;
                    i++;
                    fieldStart = i;
                    continue;
                }

                i++;
            }

            if (i > fieldStart)
            {
                spans.Add(new HighlightSpan(fieldStart, i - fieldStart, palette[colIndex % palette.Count]));
            }

            if (i < len && text[i] == '\r' && i + 1 < len && text[i + 1] == '\n')
            {
                i += 2;
            }
            else if (i < len)
            {
                i++;
            }
        }

        return spans;
    }

    private static char DetectDelimiter(string? filePath, string text)
    {
        if (string.Equals(Path.GetExtension(filePath), ".tsv", StringComparison.OrdinalIgnoreCase))
        {
            return '\t';
        }

        var firstLineEnd = text.IndexOfAny(['\r', '\n']);
        var sample = firstLineEnd >= 0 ? text[..firstLineEnd] : text;
        var commas = sample.Count(c => c == ',');
        var semis = sample.Count(c => c == ';');
        var tabs = sample.Count(c => c == '\t');

        if (tabs > commas && tabs > semis) return '\t';
        if (semis > commas) return ';';
        return ',';
    }
}
