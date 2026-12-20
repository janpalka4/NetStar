using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Provides Roslyn syntax and semantic diagnostics inside Razor <c>@code { ... }</c>,
/// <c>@functions { ... }</c>, and <c>@{ ... }</c> blocks by delegating each block to
/// <see cref="CSharpDiagnosticProvider"/> with the document's <c>@using</c> directives
/// (and inherited <c>_Imports.razor</c> / <c>_ViewImports.cshtml</c>) in scope.
/// </summary>
public sealed class RazorDiagnosticProvider : IDiagnosticProvider
{
    private readonly CSharpDiagnosticProvider _csharpDiagnostics;

    public RazorDiagnosticProvider(CSharpDiagnosticProvider csharpDiagnostics)
    {
        _csharpDiagnostics = csharpDiagnostics ?? throw new ArgumentNullException(nameof(csharpDiagnostics));
    }

    public async Task<DiagnosticResult> GetDiagnosticsAsync(IDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var text = document.GetText();
        var blocks = RazorCodeBlockHelper.FindCodeBlocks(text);
        if (blocks.Count == 0)
        {
            return new DiagnosticResult(document.Version, []);
        }

        var usingPreamble = RazorCodeBlockHelper.BuildUsingPreamble(text, document.FilePath);
        var diagnostics = new List<DiagnosticItem>();

        foreach (var block in blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var inner = text.Substring(block.InnerStart, block.InnerEnd - block.InnerStart);
            var wrapped = RazorCodeBlockHelper.BuildWrappedBlock(block, inner, usingPreamble, out var innerOffset, text, document.FilePath);
            var virtualDoc = new SliceDocument(
                $"razor-diag:{document.Id}:{block.InnerStart}",
                document.FilePath,
                wrapped,
                document.Version);

            var result = await _csharpDiagnostics
                .GetDiagnosticsAsync(virtualDoc, cancellationToken)
                .ConfigureAwait(false);

            var innerLength = inner.Length;
            foreach (var diag in result.Diagnostics)
            {
                var relStart = diag.Start - innerOffset;
                var relEnd = relStart + diag.Length;

                // Allow zero-length diagnostics at the exact end of the block (e.g. `var x = Activity.`).
                if (relStart < 0 || relStart > innerLength)
                {
                    continue;
                }

                var clampedLength = Math.Clamp(relEnd, relStart, innerLength) - relStart;
                diagnostics.Add(new DiagnosticItem(
                    diag.Id,
                    diag.Message,
                    block.InnerStart + relStart,
                    clampedLength,
                    diag.Severity));
            }
        }

        diagnostics.Sort((a, b) =>
        {
            var startCmp = a.Start.CompareTo(b.Start);
            return startCmp != 0 ? startCmp : b.Severity.CompareTo(a.Severity);
        });

        return new DiagnosticResult(document.Version, diagnostics);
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
