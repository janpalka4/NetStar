using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Provides Roslyn semantic highlighting inside Razor <c>@code { ... }</c>,
/// <c>@functions { ... }</c>, and <c>@{ ... }</c> blocks by delegating each block
/// to <see cref="CSharpSemanticHighlightProvider"/>.
/// </summary>
public sealed class RazorSemanticHighlightProvider : ISemanticHighlightProvider
{
    private readonly CSharpSemanticHighlightProvider _csharpSemantic;

    public RazorSemanticHighlightProvider(CSharpSemanticHighlightProvider csharpSemantic)
    {
        _csharpSemantic = csharpSemantic ?? throw new ArgumentNullException(nameof(csharpSemantic));
    }

    public event EventHandler? HighlightsInvalidated
    {
        add => _csharpSemantic.HighlightsInvalidated += value;
        remove => _csharpSemantic.HighlightsInvalidated -= value;
    }

    public async Task<SemanticHighlightResult> GetHighlightsAsync(
        IDocument document,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        var text = document.GetText();
        var blocks = RazorCodeBlockHelper.FindCodeBlocks(text);
        if (blocks.Count == 0)
        {
            return new SemanticHighlightResult(document.Version, []);
        }

        var usingPreamble = RazorCodeBlockHelper.BuildUsingPreamble(text, document.FilePath);
        var spans = new List<HighlightSpan>();
        foreach (var block in blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var inner = text.Substring(block.InnerStart, block.InnerEnd - block.InnerStart);
            var wrapped = RazorCodeBlockHelper.BuildWrappedBlock(block, inner, usingPreamble, out var prefixLen, text, document.FilePath);
            var virtualDoc = new SliceDocument(
                $"razor-sem:{document.Id}:{block.InnerStart}",
                document.FilePath,
                wrapped,
                document.Version);

            var result = await _csharpSemantic
                .GetHighlightsAsync(virtualDoc, cancellationToken)
                .ConfigureAwait(false);

            var innerLength = inner.Length;
            foreach (var span in result.Spans)
            {
                var relStart = span.Start - prefixLen;
                var relEnd = relStart + span.Length;
                if (relStart < 0 || relEnd > innerLength || span.Length <= 0)
                {
                    continue;
                }

                spans.Add(new HighlightSpan(block.InnerStart + relStart, span.Length, span.Classification));
            }
        }

        return new SemanticHighlightResult(document.Version, spans);
    }

    private sealed class SliceDocument(string id, string filePath, string text, int version) : IDocument
    {
        public string Id => id;
        public string FilePath => filePath;
        public string LanguageId => "csharp";
        public int Version => version;
        public string GetText() => text;
    }
}
