using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.FindSymbols;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Checks all references to a C# symbol across the workspace before deleting it (<c>Alt+Delete</c>).
/// </summary>
public sealed class CSharpSafeDeleteProvider : ISafeDeleteProvider
{
    private readonly CSharpWorkspaceService _workspaceService;

    public CSharpSafeDeleteProvider(CSharpWorkspaceService workspaceService)
    {
        _workspaceService = workspaceService ?? throw new ArgumentNullException(nameof(workspaceService));
    }

    public async Task<SafeDeleteCheckResult?> CheckSafeDeleteAsync(
        IDocument document,
        int position,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var roslynDoc = _workspaceService.SyncDocument(document);
        var root = await roslynDoc.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var semanticModel = await roslynDoc.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || semanticModel is null || root.Span.Length == 0)
        {
            return null;
        }

        var safePos = Math.Clamp(position, 0, Math.Max(0, root.Span.End - 1));
        var token = root.FindToken(safePos);
        if (!token.IsKind(SyntaxKind.IdentifierToken) || token.Parent is null)
        {
            return null;
        }

        var symbol = semanticModel.GetDeclaredSymbol(token.Parent, cancellationToken)
                     ?? semanticModel.GetSymbolInfo(token.Parent, cancellationToken).Symbol;
        if (symbol is null || symbol.Locations.All(l => !l.IsInSource))
        {
            return null;
        }

        var solution = _workspaceService.CurrentSolution;
        var refs = await SymbolFinder.FindReferencesAsync(symbol, solution, cancellationToken).ConfigureAwait(false);
        var locations = new List<DefinitionLocation>();
        var seen = new HashSet<(string Path, int Line, int Col)>();

        foreach (var group in refs)
        {
            foreach (var loc in group.Locations)
            {
                if (!loc.Location.IsInSource)
                {
                    continue;
                }

                var path = loc.Document.FilePath ?? loc.Location.SourceTree?.FilePath ?? string.Empty;
                var lineSpan = loc.Location.GetLineSpan();
                var line = lineSpan.StartLinePosition.Line + 1;
                var col = lineSpan.StartLinePosition.Character + 1;
                if (seen.Add((path, line, col)))
                {
                    locations.Add(new DefinitionLocation(path, line, col, symbol.Name));
                }
            }
        }

        var deleteEdits = new List<TextEdit>();
        var text = document.GetText();
        var memberDecl = token.Parent.AncestorsAndSelf().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MemberDeclarationSyntax>().FirstOrDefault();
        if (memberDecl is not null)
        {
            var deleteStart = memberDecl.SpanStart;
            var deleteEnd = memberDecl.Span.End;
            while (deleteEnd < text.Length && (text[deleteEnd] == '\r' || text[deleteEnd] == '\n'))
            {
                deleteEnd++;
            }

            while (deleteStart > 0 && (text[deleteStart - 1] == ' ' || text[deleteStart - 1] == '\t'))
            {
                deleteStart--;
            }

            deleteEdits.Add(new TextEdit(deleteStart, deleteEnd - deleteStart, string.Empty));
        }

        return new SafeDeleteCheckResult(
            symbol.Name,
            symbol.Kind.ToString(),
            token.SpanStart,
            token.Span.Length,
            locations,
            CanDeleteSafely: locations.Count == 0,
            DeleteEdits: deleteEdits.Count > 0 ? deleteEdits : null);
    }
}
