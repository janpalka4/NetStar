using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Roslyn inlay hint provider pro C#: za klíčovým slovem <c>var</c> vrací skutečný odvozený typ
/// (včetně deklarací lokálních proměnných i <c>foreach (var ...)</c>).
/// </summary>
public sealed class CSharpInlayHintProvider : IInlayHintProvider
{
    private readonly CSharpWorkspaceService _workspaceService;

    public CSharpInlayHintProvider(CSharpWorkspaceService workspaceService)
    {
        _workspaceService = workspaceService ?? throw new ArgumentNullException(nameof(workspaceService));
    }

    public async Task<InlayHintResult> GetInlayHintsAsync(IDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var version = document.Version;
        var roslynDocument = _workspaceService.SyncDocument(document);
        var root = await roslynDocument.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var semanticModel = await roslynDocument.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || semanticModel is null)
        {
            return new InlayHintResult(version, []);
        }

        var hints = new List<InlayHint>();

        foreach (var node in root.DescendantNodes())
        {
            cancellationToken.ThrowIfCancellationRequested();

            switch (node)
            {
                case VariableDeclarationSyntax varDecl when varDecl.Type.IsVar:
                {
                    var typeSymbol = semanticModel.GetTypeInfo(varDecl.Type, cancellationToken).Type;
                    if (TryFormatType(typeSymbol, out var label))
                    {
                        hints.Add(new InlayHint(varDecl.Type.Span.End, label));
                    }

                    break;
                }

                case ForEachStatementSyntax forEach when forEach.Type.IsVar:
                {
                    var elementType = semanticModel.GetForEachStatementInfo(forEach).ElementType;
                    if (TryFormatType(elementType, out var label))
                    {
                        hints.Add(new InlayHint(forEach.Type.Span.End, label));
                    }

                    break;
                }
            }
        }

        hints.Sort(static (a, b) => a.Position.CompareTo(b.Position));
        return new InlayHintResult(version, hints);
    }

    private static readonly SymbolDisplayFormat InlayHintFormat =
        SymbolDisplayFormat.MinimallyQualifiedFormat.RemoveMiscellaneousOptions(
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static bool TryFormatType(ITypeSymbol? typeSymbol, out string label)
    {
        if (typeSymbol is null || typeSymbol.TypeKind is TypeKind.Error or TypeKind.Unknown)
        {
            label = string.Empty;
            return false;
        }

        label = typeSymbol.ToDisplayString(InlayHintFormat);
        return !string.IsNullOrWhiteSpace(label);
    }
}
