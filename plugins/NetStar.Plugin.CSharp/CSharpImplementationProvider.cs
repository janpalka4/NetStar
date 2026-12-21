using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Discovers concrete implementations of C# interfaces, interface members (methods, properties, events),
/// and overrides of abstract/virtual members across all documents in the Roslyn workspace.
/// </summary>
public sealed class CSharpImplementationProvider : IImplementationProvider
{
    private readonly CSharpWorkspaceService _workspaceService;

    public CSharpImplementationProvider(CSharpWorkspaceService workspaceService)
    {
        _workspaceService = workspaceService ?? throw new ArgumentNullException(nameof(workspaceService));
    }

    public async Task<IReadOnlyList<DefinitionLocation>> GetImplementationsAsync(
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
            return [];
        }

        var project = roslynDoc.Project;
        var results = new List<DefinitionLocation>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var candidateDoc in project.Documents)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (IsGeneratedStubPath(candidateDoc.FilePath))
            {
                continue;
            }

            var candRoot = await candidateDoc.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            var candModel = await candidateDoc.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
            if (candRoot is null || candModel is null)
            {
                continue;
            }

            foreach (var typeDecl in candRoot.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (candModel.GetDeclaredSymbol(typeDecl, cancellationToken) is not INamedTypeSymbol candidateType)
                {
                    continue;
                }

                if (candidateType.TypeKind is not (TypeKind.Class or TypeKind.Struct))
                {
                    continue;
                }

                ISymbol? targetSymbol = null;

                if (symbol is INamedTypeSymbol iface && iface.TypeKind == TypeKind.Interface)
                {
                    if (!SymbolEqualityComparer.Default.Equals(candidateType, iface) &&
                        candidateType.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, iface)))
                    {
                        targetSymbol = candidateType;
                    }
                }
                else if (symbol.ContainingType?.TypeKind == TypeKind.Interface)
                {
                    var ifaceType = symbol.ContainingType;
                    if (candidateType.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, ifaceType)))
                    {
                        var impl = candidateType.FindImplementationForInterfaceMember(symbol);
                        if (impl is not null &&
                            SymbolEqualityComparer.Default.Equals(impl.ContainingType, candidateType))
                        {
                            targetSymbol = impl;
                        }
                    }
                }
                else if (symbol.IsVirtual || symbol.IsAbstract || symbol.IsOverride)
                {
                    targetSymbol = FindOverridingMember(candidateType, symbol);
                }

                if (targetSymbol is null)
                {
                    continue;
                }

                var loc = targetSymbol.Locations.FirstOrDefault(l => l.IsInSource && l.SourceTree is not null);
                if (loc?.SourceTree is null)
                {
                    continue;
                }

                var filePath = loc.SourceTree.FilePath;
                if (string.IsNullOrWhiteSpace(filePath) || IsGeneratedStubPath(filePath))
                {
                    continue;
                }

                var lineSpan = loc.GetLineSpan();
                var line = lineSpan.StartLinePosition.Line + 1;
                var col = lineSpan.StartLinePosition.Character + 1;
                var key = $"{filePath}:{line}:{col}";
                if (!seen.Add(key))
                {
                    continue;
                }

                var displayName = symbol is INamedTypeSymbol
                    ? candidateType.Name
                    : $"{candidateType.Name}.{targetSymbol.Name}";

                results.Add(new DefinitionLocation(filePath, line, col, displayName));
            }
        }

        return results
            .OrderBy(r => Path.GetFileName(r.FilePath), StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Line)
            .ToList();
    }

    private static ISymbol? FindOverridingMember(INamedTypeSymbol candidateType, ISymbol baseMember)
    {
        foreach (var member in candidateType.GetMembers(baseMember.Name))
        {
            if (!member.IsOverride)
            {
                continue;
            }

            var overridden = member switch
            {
                IMethodSymbol m => (ISymbol?)m.OverriddenMethod,
                IPropertySymbol p => p.OverriddenProperty,
                IEventSymbol e => e.OverriddenEvent,
                _ => null
            };

            while (overridden is not null)
            {
                if (SymbolEqualityComparer.Default.Equals(overridden, baseMember))
                {
                    return member;
                }

                overridden = overridden switch
                {
                    IMethodSymbol m => (ISymbol?)m.OverriddenMethod,
                    IPropertySymbol p => p.OverriddenProperty,
                    IEventSymbol e => e.OverriddenEvent,
                    _ => null
                };
            }
        }

        return null;
    }

    private static bool IsGeneratedStubPath(string? filePath) =>
        !string.IsNullOrEmpty(filePath) &&
        (filePath.Contains("__NetStarXamlStubs.g.cs", StringComparison.OrdinalIgnoreCase) ||
         filePath.Contains("__NetStarRazorStubs.g.cs", StringComparison.OrdinalIgnoreCase) ||
         filePath.Contains("__NetStarImplicitUsings.g.cs", StringComparison.OrdinalIgnoreCase));
}
