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
/// Highlights CSV/TSV files with rainbow row coloring (<c>syntax.rainbow0</c>..`syntax.rainbow6`).
/// </summary>
public sealed class CsvRainbowSyntaxHighlighter : ISyntaxHighlightProvider
{
    public IReadOnlyList<HighlightSpan> GetSyntaxHighlights(IDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var text = document.GetText();
        var spans = new List<HighlightSpan>();
        var len = text.Length;
        var palette = HighlightClassifications.Rainbow;
        var lineStart = 0;
        var rowIndex = 0;

        while (lineStart < len)
        {
            var lineEnd = lineStart;
            while (lineEnd < len && text[lineEnd] != '\n' && text[lineEnd] != '\r')
            {
                lineEnd++;
            }

            if (lineEnd > lineStart)
            {
                var classification = palette[rowIndex % palette.Count];
                spans.Add(new HighlightSpan(lineStart, lineEnd - lineStart, classification));
                rowIndex++;
            }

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
}
