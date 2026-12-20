using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Roslyn code action provider (Alt+Enter) pro C#.
/// Nabízí automatické doplnění chybějících <c>using</c> direktiv pro neidentifikované typy
/// na pozici kurzoru.
/// </summary>
public sealed class CSharpCodeActionProvider : ICodeActionProvider
{
    private readonly CSharpWorkspaceService _workspaceService;

    public CSharpCodeActionProvider(CSharpWorkspaceService workspaceService)
    {
        _workspaceService = workspaceService ?? throw new ArgumentNullException(nameof(workspaceService));
    }

    public async Task<IReadOnlyList<CodeActionItem>> GetCodeActionsAsync(
        IDocument document,
        int position,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var text = document.GetText();
        var clampedPos = Math.Clamp(position, 0, text.Length);

        var roslynDocument = _workspaceService.SyncDocument(document);
        var root = await roslynDocument.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var semanticModel = await roslynDocument.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || semanticModel is null)
        {
            return [];
        }

        var token = FindIdentifierTokenAt(root, clampedPos);
        if (token is null)
        {
            return [];
        }

        var identifierName = token.Value.Text;
        if (string.IsNullOrWhiteSpace(identifierName))
        {
            return [];
        }

        // Pokud symbol už existuje a je správně vyřešený, using netřeba nabízet.
        if (token.Value.Parent is SimpleNameSyntax simpleName)
        {
            var info = semanticModel.GetSymbolInfo(simpleName, cancellationToken);
            if (info.Symbol is not null && info.Symbol.Kind is not SymbolKind.ErrorType)
            {
                return [];
            }
        }

        var existingUsings = GetExistingUsingNamespaces(root);
        var matchingNamespaces = FindNamespacesContainingType(semanticModel.Compilation, identifierName, cancellationToken)
            .Where(ns => !existingUsings.Contains(ns))
            .OrderBy(ns => ns, StringComparer.Ordinal)
            .ToList();

        if (matchingNamespaces.Count == 0)
        {
            return [];
        }

        var insertOffset = FindUsingInsertOffset(root, text);
        var actions = new List<CodeActionItem>(matchingNamespaces.Count);
        foreach (var ns in matchingNamespaces)
        {
            var editText = BuildUsingInsertText(text, insertOffset, ns);
            actions.Add(new CodeActionItem($"using {ns};", [new TextEdit(insertOffset, 0, editText)]));
        }

        return actions;
    }

    public static IReadOnlyList<string> FindNamespacesContainingType(
        Compilation compilation,
        string typeName,
        CancellationToken cancellationToken)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<INamespaceSymbol>();
        stack.Push(compilation.GlobalNamespace);

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ns = stack.Pop();

            if (!ns.IsGlobalNamespace)
            {
                foreach (var type in ns.GetTypeMembers(typeName))
                {
                    if (type.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal)
                    {
                        result.Add(ns.ToDisplayString());
                        break;
                    }
                }
            }

            foreach (var childNs in ns.GetNamespaceMembers())
            {
                stack.Push(childNs);
            }
        }

        return result.ToList();
    }

    public static IEnumerable<(string TypeName, string Namespace, INamedTypeSymbol Symbol)> EnumerateTypesByPrefix(
        Compilation compilation,
        string prefix,
        CancellationToken cancellationToken)
    {
        var stack = new Stack<INamespaceSymbol>();
        stack.Push(compilation.GlobalNamespace);

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ns = stack.Pop();

            if (!ns.IsGlobalNamespace)
            {
                string? nsName = null;
                foreach (var type in ns.GetTypeMembers())
                {
                    if (type.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal))
                    {
                        continue;
                    }

                    if (!type.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    nsName ??= ns.ToDisplayString();
                    yield return (type.Name, nsName, type);
                }
            }

            foreach (var childNs in ns.GetNamespaceMembers())
            {
                stack.Push(childNs);
            }
        }
    }

    public static HashSet<string> GetExistingUsingNamespaces(SyntaxNode root)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (root is CompilationUnitSyntax unit)
        {
            foreach (var u in unit.Usings)
            {
                if (u.Name is not null && u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None))
                {
                    set.Add(u.Name.ToString());
                }
            }
        }

        return set;
    }

    public static int FindUsingInsertOffset(SyntaxNode root, string text)
    {
        if (root is CompilationUnitSyntax unit && unit.Usings.Count > 0)
        {
            var lastUsing = unit.Usings[^1];
            return Math.Min(lastUsing.Span.End, text.Length);
        }

        return 0;
    }

    public static string BuildUsingInsertText(string text, int insertOffset, string ns)
    {
        var lineEnding = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        if (insertOffset == 0)
        {
            return $"using {ns};{lineEnding}";
        }

        return $"{lineEnding}using {ns};";
    }

    private static SyntaxToken? FindIdentifierTokenAt(SyntaxNode root, int position)
    {
        var token = root.FindToken(Math.Min(position, Math.Max(0, root.Span.End - 1)));
        if (token.IsKind(SyntaxKind.IdentifierToken) && token.Span.Start <= position && position <= token.Span.End)
        {
            return token;
        }

        if (position > 0)
        {
            var prev = root.FindToken(position - 1);
            if (prev.IsKind(SyntaxKind.IdentifierToken) && prev.Span.Start <= position && position <= prev.Span.End)
            {
                return prev;
            }
        }

        return null;
    }
}
