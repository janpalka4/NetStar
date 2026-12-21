using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Resolves Go to Definition (<c>Ctrl+Click</c>) for C# symbols using the Roslyn <see cref="SemanticModel"/>.
/// </summary>
public sealed class CSharpDefinitionProvider : IDefinitionProvider
{
    private readonly CSharpWorkspaceService _workspaceService;

    public CSharpDefinitionProvider(CSharpWorkspaceService workspaceService)
    {
        _workspaceService = workspaceService ?? throw new ArgumentNullException(nameof(workspaceService));
    }

    public async Task<DefinitionLocation?> GetDefinitionAsync(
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
            return null;
        }

        var clamped = Math.Clamp(position, 0, Math.Max(0, root.FullSpan.End - 1));
        var token = root.FindToken(clamped);
        if (!token.IsKind(SyntaxKind.IdentifierToken) && clamped > 0)
        {
            token = root.FindToken(clamped - 1);
        }

        if (token.Parent is null)
        {
            return null;
        }

        var symbol = semanticModel.GetDeclaredSymbol(token.Parent, cancellationToken);
        if (symbol is null)
        {
            var info = semanticModel.GetSymbolInfo(token.Parent, cancellationToken);
            symbol = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
        }

        if (symbol is null && token.Parent is IdentifierNameSyntax idSyntax)
        {
            symbol = semanticModel.GetTypeInfo(idSyntax, cancellationToken).Type;
        }

        if (symbol is null)
        {
            return null;
        }

        // Prefer non-stub source location (skip __NetStarXamlStubs.g.cs / __NetStarRazorStubs.g.cs if real code-behind exists)
        var sourceLocations = symbol.Locations
            .Where(l => l.IsInSource && l.SourceTree is not null)
            .OrderBy(l => IsGeneratedStubPath(l.SourceTree!.FilePath) ? 1 : 0)
            .ToList();

        var best = sourceLocations.FirstOrDefault();
        if (best is null || best.SourceTree is null)
        {
            return null;
        }

        var targetPath = best.SourceTree.FilePath;
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            targetPath = document.FilePath;
        }

        if (string.IsNullOrWhiteSpace(targetPath))
        {
            return null;
        }

        var lineSpan = best.GetLineSpan();
        return new DefinitionLocation(
            targetPath,
            lineSpan.StartLinePosition.Line + 1,
            lineSpan.StartLinePosition.Character + 1,
            symbol.Name);
    }

    private static bool IsGeneratedStubPath(string? filePath) =>
        !string.IsNullOrEmpty(filePath) &&
        (filePath.Contains("__NetStarXamlStubs.g.cs", StringComparison.OrdinalIgnoreCase) ||
         filePath.Contains("__NetStarRazorStubs.g.cs", StringComparison.OrdinalIgnoreCase) ||
         filePath.Contains("__NetStarImplicitUsings.g.cs", StringComparison.OrdinalIgnoreCase));
}
