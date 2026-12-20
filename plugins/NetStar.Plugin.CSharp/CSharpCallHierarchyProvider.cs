using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Roslyn-backed <see cref="ICallHierarchyProvider"/> for C# methods, constructors, and properties.
/// Operates statically on <see cref="CSharpWorkspaceService"/> (no active debugger required).
/// </summary>
public sealed class CSharpCallHierarchyProvider(CSharpWorkspaceService workspaceService) : ICallHierarchyProvider
{
    public string LanguageId => "csharp";

    public async Task<CallHierarchyItem?> PrepareAsync(
        IDocument document,
        int position,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);

        var roslynDoc = workspaceService.SyncDocument(document);
        var model = await roslynDoc.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        var root = await roslynDoc.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (model is null || root is null)
        {
            return null;
        }

        var clamped = Math.Clamp(position, 0, Math.Max(0, root.FullSpan.End - 1));
        var token = root.FindToken(clamped);
        var symbol = ResolveTargetSymbol(model, token, cancellationToken);
        if (symbol is null)
        {
            return null;
        }

        return CreateItem(symbol);
    }

    public async Task<IReadOnlyList<CallHierarchyCall>> GetIncomingCallsAsync(
        CallHierarchyItem item,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        var (solution, targetSymbol) = await ResolveSymbolFromItemAsync(item, cancellationToken).ConfigureAwait(false);
        if (solution is null || targetSymbol is null)
        {
            return [];
        }

        var callsByCaller = new Dictionary<string, (CallHierarchyItem Item, List<CallSiteLocation> Sites)>(StringComparer.Ordinal);
        var comparer = SymbolEqualityComparer.Default;

        foreach (var project in solution.Projects)
        {
            foreach (var doc in project.Documents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var model = await doc.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
                var root = await doc.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
                if (model is null || root is null)
                {
                    continue;
                }

                foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    var callee = model.GetSymbolInfo(invocation, cancellationToken).Symbol;
                    if (callee is null || !comparer.Equals(callee.OriginalDefinition, targetSymbol.OriginalDefinition))
                    {
                        continue;
                    }

                    var enclosing = model.GetEnclosingSymbol(invocation.SpanStart, cancellationToken);
                    if (enclosing is null)
                    {
                        continue;
                    }

                    AddOutgoing(callsByCaller, enclosing, invocation.GetLocation());
                }

                foreach (var creation in root.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
                {
                    var ctor = model.GetSymbolInfo(creation, cancellationToken).Symbol;
                    if (ctor is null || !comparer.Equals(ctor.OriginalDefinition, targetSymbol.OriginalDefinition))
                    {
                        continue;
                    }

                    var enclosing = model.GetEnclosingSymbol(creation.SpanStart, cancellationToken);
                    if (enclosing is null)
                    {
                        continue;
                    }

                    AddOutgoing(callsByCaller, enclosing, creation.GetLocation());
                }
            }
        }

        return callsByCaller.Values
            .Select(v => new CallHierarchyCall(v.Item, v.Sites))
            .ToList();
    }

    public async Task<IReadOnlyList<CallHierarchyCall>> GetOutgoingCallsAsync(
        CallHierarchyItem item,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        var (_, targetSymbol) = await ResolveSymbolFromItemAsync(item, cancellationToken).ConfigureAwait(false);
        if (targetSymbol is null)
        {
            return [];
        }

        var callsBySymbol = new Dictionary<string, (CallHierarchyItem Item, List<CallSiteLocation> Sites)>(StringComparer.Ordinal);

        foreach (var syntaxRef in targetSymbol.DeclaringSyntaxReferences)
        {
            var node = await syntaxRef.GetSyntaxAsync(cancellationToken).ConfigureAwait(false);
            var doc = workspaceService.GetDocumentByPath(syntaxRef.SyntaxTree.FilePath);
            if (doc is null)
            {
                continue;
            }

            var model = await doc.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
            if (model is null)
            {
                continue;
            }

            foreach (var invocation in node.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                var callee = model.GetSymbolInfo(invocation, cancellationToken).Symbol;
                if (callee is null)
                {
                    continue;
                }

                AddOutgoing(callsBySymbol, callee, invocation.GetLocation());
            }

            foreach (var creation in node.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
            {
                var ctor = model.GetSymbolInfo(creation, cancellationToken).Symbol;
                if (ctor is null)
                {
                    continue;
                }

                AddOutgoing(callsBySymbol, ctor, creation.GetLocation());
            }
        }

        return callsBySymbol.Values
            .Select(v => new CallHierarchyCall(v.Item, v.Sites))
            .ToList();
    }

    private static void AddOutgoing(
        Dictionary<string, (CallHierarchyItem Item, List<CallSiteLocation> Sites)> callsBySymbol,
        ISymbol callee,
        Location location)
    {
        var calleeItem = CreateItem(callee);
        if (calleeItem is null)
        {
            return;
        }

        var span = location.GetLineSpan();
        var site = new CallSiteLocation(
            span.Path,
            span.StartLinePosition.Line + 1,
            span.StartLinePosition.Character + 1);

        if (!callsBySymbol.TryGetValue(calleeItem.SymbolId, out var entry))
        {
            entry = (calleeItem, []);
            callsBySymbol[calleeItem.SymbolId] = entry;
        }

        if (!entry.Sites.Contains(site))
        {
            entry.Sites.Add(site);
        }
    }

    private async Task<(Solution? Solution, ISymbol? Symbol)> ResolveSymbolFromItemAsync(
        CallHierarchyItem item,
        CancellationToken cancellationToken)
    {
        var doc = workspaceService.GetDocumentByPath(item.FilePath);
        if (doc is null)
        {
            return (null, null);
        }

        var model = await doc.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        var root = await doc.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var text = await doc.GetTextAsync(cancellationToken).ConfigureAwait(false);
        if (model is null || root is null)
        {
            return (null, null);
        }

        var lineIdx = Math.Clamp(item.Line - 1, 0, Math.Max(0, text.Lines.Count - 1));
        var line = text.Lines[lineIdx];
        var colOffset = Math.Clamp(item.Column - 1, 0, line.Span.Length);
        var pos = line.Start + colOffset;
        var token = root.FindToken(Math.Clamp(pos, 0, Math.Max(0, root.FullSpan.End - 1)));
        var symbol = ResolveTargetSymbol(model, token, cancellationToken);
        return (doc.Project.Solution, symbol);
    }

    private static ISymbol? ResolveTargetSymbol(SemanticModel model, SyntaxToken token, CancellationToken cancellationToken)
    {
        var node = token.Parent;
        if (node is null)
        {
            return null;
        }

        var declared = model.GetDeclaredSymbol(node, cancellationToken);
        if (declared is IMethodSymbol or IPropertySymbol)
        {
            return declared;
        }

        var info = model.GetSymbolInfo(node, cancellationToken).Symbol;
        if (info is IMethodSymbol or IPropertySymbol)
        {
            return info;
        }

        return null;
    }

    private static CallHierarchyItem? CreateItem(ISymbol symbol)
    {
        var loc = symbol.Locations.FirstOrDefault(l => l.IsInSource) ?? symbol.Locations.FirstOrDefault();
        var span = loc?.GetLineSpan();
        var filePath = span?.Path ?? string.Empty;
        var line = span is { IsValid: true } ? span.Value.StartLinePosition.Line + 1 : 0;
        var col = span is { IsValid: true } ? span.Value.StartLinePosition.Character + 1 : 0;
        var display = symbol.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat);
        var id = symbol.GetDocumentationCommentId() ?? $"{symbol.ContainingType?.ToDisplayString()}.{symbol.Name}";

        return new CallHierarchyItem(
            SymbolId: id,
            Name: symbol.Name,
            DisplayName: display,
            Kind: symbol.Kind.ToString(),
            FilePath: filePath,
            Line: line,
            Column: col,
            ContainerName: symbol.ContainingType?.Name);
    }
}
