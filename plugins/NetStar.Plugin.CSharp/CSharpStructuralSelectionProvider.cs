using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Builds an ordered chain of enclosing C# AST node ranges for structural Expand/Shrink Selection
/// (<c>Ctrl+W</c> / <c>Ctrl+Shift+W</c>).
/// </summary>
public sealed class CSharpStructuralSelectionProvider : IStructuralSelectionProvider
{
    private readonly CSharpWorkspaceService _workspaceService;

    public CSharpStructuralSelectionProvider(CSharpWorkspaceService workspaceService)
    {
        _workspaceService = workspaceService ?? throw new ArgumentNullException(nameof(workspaceService));
    }

    public async Task<IReadOnlyList<SelectionRange>> GetSelectionChainAsync(
        IDocument document,
        int selectionStart,
        int selectionEnd,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var roslynDoc = _workspaceService.SyncDocument(document);
        var root = await roslynDoc.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || root.Span.Length == 0)
        {
            return [];
        }

        var start = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, Math.Max(0, root.Span.End - 1));
        var end = Math.Clamp(Math.Max(selectionStart, selectionEnd), start, root.Span.End);
        var span = TextSpan.FromBounds(start, end);

        var chain = new List<SelectionRange>();
        var seen = new HashSet<(int Start, int Length)>();

        void AddRange(TextSpan s)
        {
            if (s.Length <= 0)
            {
                return;
            }

            if (seen.Add((s.Start, s.Length)))
            {
                chain.Add(new SelectionRange(s.Start, s.Length));
            }
        }

        if (start == end)
        {
            var token = root.FindToken(start);
            AddRange(token.Span);
        }

        SyntaxNode? current = root.FindNode(span, findInsideTrivia: false, getInnermostNodeForTie: true);
        while (current is not null)
        {
            AddRange(current.Span);
            current = current.Parent;
        }

        return chain;
    }
}
