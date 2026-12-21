using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Discovers all usages (references) of a C# symbol across all documents in the Roslyn workspace.
/// </summary>
public sealed class CSharpReferencesProvider : IReferencesProvider
{
    private readonly CSharpWorkspaceService _workspaceService;

    public CSharpReferencesProvider(CSharpWorkspaceService workspaceService)
    {
        _workspaceService = workspaceService ?? throw new ArgumentNullException(nameof(workspaceService));
    }

    public async Task<IReadOnlyList<DefinitionLocation>> FindReferencesAsync(
        IDocument document,
        int position,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var roslynDoc = _workspaceService.SyncDocument(document);
        var root = await roslynDoc.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var semanticModel = await roslynDoc.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || semanticModel is null)
        {
            return [];
        }

        var clamped = Math.Clamp(position, 0, Math.Max(0, root.FullSpan.End - 1));
        var token = root.FindToken(clamped);
        if (!token.IsKind(SyntaxKind.IdentifierToken) && clamped > 0)
        {
            token = root.FindToken(clamped - 1);
        }

        if (token.Parent is null)
        {
            return [];
        }

        var targetSymbol = semanticModel.GetDeclaredSymbol(token.Parent, cancellationToken);
        if (targetSymbol is null)
        {
            var info = semanticModel.GetSymbolInfo(token.Parent, cancellationToken);
            targetSymbol = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
        }

        if (targetSymbol is null && token.Parent is IdentifierNameSyntax idSyntax)
        {
            targetSymbol = semanticModel.GetTypeInfo(idSyntax, cancellationToken).Type;
        }

        if (targetSymbol is null)
        {
            return [];
        }

        // Normalize constructed generic methods/types to their original definition when matching.
        var normalizedTarget = targetSymbol.OriginalDefinition;
        var targetName = targetSymbol.Name;
        var results = new List<DefinitionLocation>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var candidateDoc in roslynDoc.Project.Documents)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (IsGeneratedStubPath(candidateDoc.FilePath))
            {
                continue;
            }

            var candRoot = await candidateDoc.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            var candModel = await candidateDoc.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
            var sourceText = await candidateDoc.GetTextAsync(cancellationToken).ConfigureAwait(false);
            if (candRoot is null || candModel is null)
            {
                continue;
            }

            foreach (var identifier in candRoot.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                if (!string.Equals(identifier.Identifier.ValueText, targetName, StringComparison.Ordinal))
                {
                    continue;
                }

                var sym = candModel.GetSymbolInfo(identifier, cancellationToken).Symbol;
                if (sym is null)
                {
                    continue;
                }

                if (!SymbolEqualityComparer.Default.Equals(sym.OriginalDefinition, normalizedTarget) &&
                    !SymbolEqualityComparer.Default.Equals(sym, targetSymbol))
                {
                    continue;
                }

                var filePath = candidateDoc.FilePath;
                if (string.IsNullOrWhiteSpace(filePath))
                {
                    continue;
                }

                var lineSpan = identifier.GetLocation().GetLineSpan();
                var line = lineSpan.StartLinePosition.Line + 1;
                var col = lineSpan.StartLinePosition.Character + 1;
                var key = $"{filePath}:{line}:{col}";
                if (!seen.Add(key))
                {
                    continue;
                }

                var lineText = sourceText.Lines[lineSpan.StartLinePosition.Line].ToString().Trim();
                if (lineText.Length > 72)
                {
                    lineText = lineText[..69] + "...";
                }

                results.Add(new DefinitionLocation(filePath, line, col, lineText));
            }
        }

        return results
            .OrderBy(r => Path.GetFileName(r.FilePath), StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Line)
            .ThenBy(r => r.Column)
            .ToList();
    }

    private static bool IsGeneratedStubPath(string? filePath) =>
        !string.IsNullOrEmpty(filePath) &&
        (filePath.Contains("__NetStarXamlStubs.g.cs", StringComparison.OrdinalIgnoreCase) ||
         filePath.Contains("__NetStarRazorStubs.g.cs", StringComparison.OrdinalIgnoreCase) ||
         filePath.Contains("__NetStarImplicitUsings.g.cs", StringComparison.OrdinalIgnoreCase));
}
