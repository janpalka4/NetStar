using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Roslyn auto-completion provider pro C# nad sdíleným <see cref="CSharpWorkspaceService"/>.
/// Využívá přímo <see cref="SemanticModel.LookupSymbols"/> (bez závislosti na MEF/Features),
/// takže funguje spolehlivě i v izolovaném <c>AssemblyLoadContext</c> pluginu.
/// Podporuje členy po tečce (<c>Console.</c>, <c>obj.</c>), lokální proměnné, parametry,
/// metody, typy (včetně implicit usings) i běžná C# klíčová slova.
/// </summary>
public sealed class CSharpCompletionProvider : ICompletionProvider
{
    private static readonly string[] CommonKeywords =
    [
        "abstract", "as", "async", "await", "base", "bool", "break", "byte", "case", "catch",
        "char", "class", "const", "continue", "decimal", "default", "delegate", "do", "double",
        "else", "enum", "event", "false", "finally", "float", "for", "foreach", "get", "if",
        "in", "init", "int", "interface", "internal", "is", "lock", "long", "nameof", "namespace",
        "new", "null", "object", "out", "override", "params", "partial", "private", "protected",
        "public", "readonly", "record", "ref", "return", "sealed", "set", "short", "static",
        "string", "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong",
        "using", "var", "virtual", "void", "while", "yield"
    ];

    private readonly CSharpWorkspaceService _workspaceService;

    public CSharpCompletionProvider(CSharpWorkspaceService workspaceService)
    {
        _workspaceService = workspaceService ?? throw new ArgumentNullException(nameof(workspaceService));
    }

    public async Task<IReadOnlyList<CompletionItem>> GetCompletionsAsync(
        IDocument document,
        int position,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var text = document.GetText();
        var clampedPos = Math.Clamp(position, 0, text.Length);
        var prefix = ExtractIdentifierPrefix(text, clampedPos);
        var lookupPos = clampedPos - prefix.Length;

        var roslynDocument = _workspaceService.SyncDocument(document);
        var root = await roslynDocument.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var semanticModel = await roslynDocument.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || semanticModel is null)
        {
            return [];
        }

        // Nejsme v komentáři ani v řetězci.
        if (IsInCommentOrString(root, clampedPos))
        {
            return [];
        }

        var candidates = new List<(string Label, string Detail, int Priority)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void AddCandidate(string name, string detail, int priority)
        {
            if (string.IsNullOrWhiteSpace(name) || !seen.Add(name))
            {
                return;
            }

            if (name.StartsWith("<", StringComparison.Ordinal) || name.StartsWith("get_", StringComparison.Ordinal) || name.StartsWith("set_", StringComparison.Ordinal))
            {
                return;
            }

            if (!string.IsNullOrEmpty(prefix) &&
                !name.Contains(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            candidates.Add((name, detail, priority));
        }

        // Zjistíme, zda píšeme `using <namespace>` (bez `=` aliasu).
        var isUsingNamespaceOnly = IsUsingNamespaceContext(text, lookupPos);

        // Zjistíme, zda je před prefixem tečka (member access: Console.Wr / obj.To / System.IO.)
        var isMemberAccess = IsAfterDot(text, lookupPos);
        if (isMemberAccess)
        {
            var dotIndex = FindPreviousNonWhitespace(text, lookupPos - 1);
            if (dotIndex >= 0)
            {
                CollectMemberCompletions(root, semanticModel, dotIndex, lookupPos, isUsingNamespaceOnly, prefix, AddCandidate, cancellationToken);
            }
        }
        else if (isUsingNamespaceOnly)
        {
            foreach (var ns in semanticModel.Compilation.GlobalNamespace.GetNamespaceMembers())
            {
                cancellationToken.ThrowIfCancellationRequested();
                addNamespace(ns);
            }

            void addNamespace(INamespaceSymbol ns)
            {
                if (ns.IsGlobalNamespace)
                {
                    return;
                }

                AddCandidate(ns.Name, "Namespace", 0);
            }
        }
        else
        {
            var symbols = semanticModel.LookupSymbols(lookupPos);
            foreach (var symbol in symbols)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (symbol.IsImplicitlyDeclared && symbol.Kind is not SymbolKind.Local and not SymbolKind.Parameter)
                {
                    continue;
                }

                AddCandidate(symbol.Name, GetSymbolDetail(symbol), GetSymbolPriority(symbol));
            }

            foreach (var keyword in CommonKeywords)
            {
                AddCandidate(keyword, "Keyword", 4);
            }

            // Doplnění neimportovaných typů z referencovaných namespace (např. StringBuilder -> using System.Text;).
            if (prefix.Length >= 2)
            {
                var existingUsings = CSharpCodeActionProvider.GetExistingUsingNamespaces(root);
                foreach (var (typeName, nsName, namedType) in CSharpCodeActionProvider.EnumerateTypesByPrefix(
                             semanticModel.Compilation,
                             prefix,
                             cancellationToken))
                {
                    if (existingUsings.Contains(nsName) || seen.Contains(typeName))
                    {
                        continue;
                    }

                    seen.Add(typeName);
                    candidates.Add((typeName, $"{GetSymbolDetail(namedType)} · {nsName}", 6));
                }
            }
        }

        return candidates
            .OrderByDescending(c => !string.IsNullOrEmpty(prefix) && c.Label.StartsWith(prefix, StringComparison.Ordinal))
            .ThenByDescending(c => !string.IsNullOrEmpty(prefix) && c.Label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ThenBy(c => c.Priority)
            .ThenBy(c => c.Label, StringComparer.OrdinalIgnoreCase)
            .Select(c =>
            {
                var detailParts = c.Detail.Split(" · ", 2, StringSplitOptions.None);
                var detail = detailParts[0];
                var requiredNs = detailParts.Length == 2 ? detailParts[1] : null;
                return new CompletionItem(c.Label, c.Label, detail, requiredNs);
            })
            .ToList();
    }

    private static void CollectMemberCompletions(
        SyntaxNode root,
        SemanticModel semanticModel,
        int dotIndex,
        int lookupPos,
        bool namespacesOnly,
        string prefix,
        Action<string, string, int> addCandidate,
        CancellationToken cancellationToken)
    {
        var tokenBeforeDot = root.FindToken(Math.Max(0, dotIndex - 1));
        if (tokenBeforeDot.IsKind(SyntaxKind.DotToken))
        {
            tokenBeforeDot = tokenBeforeDot.GetPreviousToken();
        }

        var exprNode = tokenBeforeDot.Parent;
        while (exprNode is not null && exprNode is not ExpressionSyntax)
        {
            exprNode = exprNode.Parent;
        }

        if (exprNode is null)
        {
            return;
        }

        // Vybereme vnější výraz těsně před tečkou (např. `Console.Error` v `Console.Error.`).
        if (exprNode.Parent is MemberAccessExpressionSyntax ma &&
            ma.OperatorToken.SpanStart == dotIndex &&
            ma.Expression is ExpressionSyntax leftExpr)
        {
            exprNode = leftExpr;
        }
        else if (exprNode.Parent is QualifiedNameSyntax qn &&
                 qn.DotToken.SpanStart == dotIndex)
        {
            exprNode = qn.Left;
        }

        var symbolInfo = semanticModel.GetSymbolInfo(exprNode, cancellationToken);
        var containerSymbol = symbolInfo.Symbol ?? symbolInfo.CandidateSymbols.FirstOrDefault();

        if (containerSymbol is INamespaceOrTypeSymbol nsOrType)
        {
            if (namespacesOnly)
            {
                if (nsOrType is INamespaceSymbol ns)
                {
                    var matchedNamespace = false;
                    foreach (var childNs in ns.GetNamespaceMembers())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!string.IsNullOrEmpty(prefix) &&
                            childNs.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        {
                            matchedNamespace = true;
                        }

                        addCandidate(childNs.Name, "Namespace", 0);
                    }

                    // Pokud uživatel explicitně dopisuje název typu (např. `using System.IO.Stream`)
                    // a žádný podřízený namespace na tento prefix nezačíná, nabídneme i odpovídající typy.
                    if (!string.IsNullOrEmpty(prefix) && !matchedNamespace)
                    {
                        foreach (var type in ns.GetTypeMembers())
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (type.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal)
                            {
                                addCandidate(type.Name, GetSymbolDetail(type), 1);
                            }
                        }
                    }
                }

                return;
            }

            var includeInstance = nsOrType is INamedTypeSymbol && exprNode is ThisExpressionSyntax or BaseExpressionSyntax;
            foreach (var member in semanticModel.LookupSymbols(lookupPos, container: nsOrType, includeReducedExtensionMethods: true))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!includeInstance && nsOrType is ITypeSymbol && !member.IsStatic && member.Kind is not SymbolKind.NamedType)
                {
                    continue;
                }

                addCandidate(member.Name, GetSymbolDetail(member), GetSymbolPriority(member));
            }

            return;
        }

        if (namespacesOnly)
        {
            return;
        }

        var typeInfo = semanticModel.GetTypeInfo(exprNode, cancellationToken);
        var receiverType = typeInfo.Type ?? typeInfo.ConvertedType;
        if (receiverType is null)
        {
            return;
        }

        foreach (var member in semanticModel.LookupSymbols(lookupPos, container: receiverType, includeReducedExtensionMethods: true))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (member.IsStatic || member.Kind is SymbolKind.NamedType)
            {
                continue;
            }

            addCandidate(member.Name, GetSymbolDetail(member), GetSymbolPriority(member));
        }
    }

    public static string ExtractIdentifierPrefix(string text, int position)
    {
        if (string.IsNullOrEmpty(text) || position <= 0)
        {
            return string.Empty;
        }

        var end = Math.Min(position, text.Length);
        var start = end;
        while (start > 0 && IsIdentifierChar(text[start - 1]))
        {
            start--;
        }

        return start < end ? text[start..end] : string.Empty;
    }

    private static bool IsUsingNamespaceContext(string text, int lookupPos)
    {
        if (lookupPos <= 0 || string.IsNullOrEmpty(text))
        {
            return false;
        }

        var lineStart = lookupPos;
        while (lineStart > 0 && text[lineStart - 1] is not '\n' and not '\r' and not ';' and not '{' and not '}')
        {
            lineStart--;
        }

        var segment = text[lineStart..Math.Min(lookupPos, text.Length)].TrimStart();
        if (segment.StartsWith("global", StringComparison.Ordinal) &&
            segment.Length > 6 &&
            char.IsWhiteSpace(segment[6]))
        {
            segment = segment[6..].TrimStart();
        }

        if (!segment.StartsWith("using", StringComparison.Ordinal) ||
            segment.Length <= 5 ||
            !char.IsWhiteSpace(segment[5]))
        {
            return false;
        }

        var afterUsing = segment[5..].TrimStart();
        // `using static ...` povoluje i typy; alias `using X = ...` také není čistý namespace.
        if (afterUsing.StartsWith("static", StringComparison.Ordinal) &&
            afterUsing.Length > 6 &&
            char.IsWhiteSpace(afterUsing[6]))
        {
            return false;
        }

        if (afterUsing.Contains('=') || afterUsing.Contains('('))
        {
            return false;
        }

        return true;
    }

    private static bool IsAfterDot(string text, int position)
    {
        var prev = FindPreviousNonWhitespace(text, position - 1);
        return prev >= 0 && text[prev] == '.';
    }

    private static int FindPreviousNonWhitespace(string text, int index)
    {
        var i = Math.Min(index, text.Length - 1);
        while (i >= 0 && char.IsWhiteSpace(text[i]))
        {
            i--;
        }

        return i;
    }

    private static bool IsInCommentOrString(SyntaxNode root, int position)
    {
        var token = root.FindToken(Math.Max(0, position > 0 ? position - 1 : 0));
        if (token.Kind() is SyntaxKind.StringLiteralToken
            or SyntaxKind.CharacterLiteralToken
            or SyntaxKind.InterpolatedStringTextToken
            or SyntaxKind.SingleLineRawStringLiteralToken
            or SyntaxKind.MultiLineRawStringLiteralToken)
        {
            return position > token.SpanStart && position < token.Span.End;
        }

        var trivia = root.FindTrivia(Math.Max(0, position > 0 ? position - 1 : 0));
        return trivia.Kind() is SyntaxKind.SingleLineCommentTrivia
            or SyntaxKind.MultiLineCommentTrivia
            or SyntaxKind.SingleLineDocumentationCommentTrivia
            or SyntaxKind.MultiLineDocumentationCommentTrivia;
    }

    private static string GetSymbolDetail(ISymbol symbol) => symbol switch
    {
        IMethodSymbol => "Method",
        IPropertySymbol => "Property",
        IFieldSymbol => "Field",
        IEventSymbol => "Event",
        ILocalSymbol => "Local",
        IParameterSymbol => "Parameter",
        INamedTypeSymbol nt => nt.TypeKind.ToString(),
        INamespaceSymbol => "Namespace",
        _ => symbol.Kind.ToString()
    };

    private static int GetSymbolPriority(ISymbol symbol) => symbol.Kind switch
    {
        SymbolKind.Local => 0,
        SymbolKind.Parameter => 0,
        SymbolKind.Property => 1,
        SymbolKind.Field => 1,
        SymbolKind.Method => 2,
        SymbolKind.NamedType => 3,
        SymbolKind.Namespace => 5,
        _ => 4
    };

    private static bool IsIdentifierChar(char c) =>
        char.IsLetterOrDigit(c) || c == '_';
}
