using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Roslyn code action provider (Alt+Enter) pro C#.
/// Nabízí rychlé opravy a refaktoringy:
/// - doplnění chybějících <c>using</c> direktiv,
/// - převedení <c>var</c> na explicitní typ,
/// - doplnění složených závorek těla podmínky / cyklu (<c>if</c>, <c>else</c>, <c>for</c>, <c>foreach</c>, <c>while</c>),
/// - rozdělení / spojení parametrů a argumentů (Chop / Join line).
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

        var actions = new List<CodeActionItem>();

        // 1. Add missing `using <Namespace>;` for unresolved identifier at caret.
        AddMissingUsingActions(root, semanticModel, text, clampedPos, actions, cancellationToken);

        // 2. Convert `var` to explicit type.
        TryAddExplicitTypeAction(root, semanticModel, clampedPos, actions, cancellationToken);

        // 3. Add braces to single-statement condition/loop bodies (`if`, `else`, `for`, `foreach`, `while`).
        TryAddBracesAction(root, text, clampedPos, actions);

        // 4. Chop (multi-line) / Join (single-line) parameter lists, argument lists, and initializers.
        TryAddWrapOrChopActions(root, text, clampedPos, actions);

        return actions;
    }

    private static void AddMissingUsingActions(
        SyntaxNode root,
        SemanticModel semanticModel,
        string text,
        int clampedPos,
        List<CodeActionItem> actions,
        CancellationToken cancellationToken)
    {
        var token = FindIdentifierTokenAt(root, clampedPos);
        if (token is null)
        {
            return;
        }

        var identifierName = token.Value.Text;
        if (string.IsNullOrWhiteSpace(identifierName))
        {
            return;
        }

        // Pokud symbol už existuje a je správně vyřešený, using netřeba nabízet.
        if (token.Value.Parent is SimpleNameSyntax simpleName)
        {
            var info = semanticModel.GetSymbolInfo(simpleName, cancellationToken);
            if (info.Symbol is not null && info.Symbol.Kind is not SymbolKind.ErrorType)
            {
                return;
            }
        }

        var existingUsings = GetExistingUsingNamespaces(root);
        var matchingNamespaces = FindNamespacesContainingType(semanticModel.Compilation, identifierName, cancellationToken)
            .Where(ns => !existingUsings.Contains(ns))
            .OrderBy(ns => ns, StringComparer.Ordinal)
            .ToList();

        if (matchingNamespaces.Count == 0)
        {
            return;
        }

        var insertOffset = FindUsingInsertOffset(root, text);
        foreach (var ns in matchingNamespaces)
        {
            var editText = BuildUsingInsertText(text, insertOffset, ns);
            actions.Add(new CodeActionItem($"using {ns};", [new TextEdit(insertOffset, 0, editText)]));
        }
    }

    private static void TryAddExplicitTypeAction(
        SyntaxNode root,
        SemanticModel semanticModel,
        int position,
        List<CodeActionItem> actions,
        CancellationToken cancellationToken)
    {
        var token = root.FindToken(Math.Min(position, Math.Max(0, root.Span.End - 1)));
        var declaration = token.Parent?.AncestorsAndSelf().OfType<VariableDeclarationSyntax>().FirstOrDefault();
        if (declaration is null && position > 0)
        {
            var prevToken = root.FindToken(position - 1);
            declaration = prevToken.Parent?.AncestorsAndSelf().OfType<VariableDeclarationSyntax>().FirstOrDefault();
        }

        if (declaration is null || !declaration.Type.IsVar)
        {
            return;
        }

        // Only offer when caret is on `var` or on the variable declaration line (name / type).
        var varSpan = declaration.Type.Span;
        var declStart = varSpan.Start;
        var declEnd = declaration.Variables.Count > 0 ? declaration.Variables[0].Identifier.Span.End : varSpan.End;
        if (position < declStart || position > declEnd)
        {
            return;
        }

        var typeInfo = semanticModel.GetTypeInfo(declaration.Type, cancellationToken);
        var typeSymbol = typeInfo.Type;
        if (typeSymbol is null ||
            typeSymbol.TypeKind == TypeKind.Error ||
            typeSymbol.IsAnonymousType ||
            typeSymbol.Kind == SymbolKind.TypeParameter && string.IsNullOrEmpty(typeSymbol.Name))
        {
            return;
        }

        // For non-null initializers (e.g. `var items = new List<int>();`), avoid emitting a redundant `?`.
        if (typeSymbol.IsReferenceType &&
            typeSymbol.NullableAnnotation == NullableAnnotation.Annotated &&
            declaration.Variables.Count == 1 &&
            declaration.Variables[0].Initializer?.Value is BaseObjectCreationExpressionSyntax or ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax or CollectionExpressionSyntax)
        {
            typeSymbol = typeSymbol.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
        }

        var display = typeSymbol.ToMinimalDisplayString(semanticModel, varSpan.Start, SymbolDisplayFormat.MinimallyQualifiedFormat);
        if (string.IsNullOrWhiteSpace(display) || string.Equals(display, "var", StringComparison.Ordinal))
        {
            return;
        }

        actions.Add(new CodeActionItem(
            $"Use explicit type '{display}'",
            [new TextEdit(varSpan.Start, varSpan.Length, display)]));
    }

    private static void TryAddBracesAction(
        SyntaxNode root,
        string text,
        int position,
        List<CodeActionItem> actions)
    {
        var safePos = Math.Min(position, Math.Max(0, root.Span.End - 1));
        var token = root.FindToken(safePos);
        var node = token.Parent;
        if (node is null)
        {
            return;
        }

        var lineEnding = GetLineEnding(text);
        var statementOwner = node.AncestorsAndSelf().FirstOrDefault(n =>
            n is IfStatementSyntax or ElseClauseSyntax or ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax);

        if (statementOwner is null)
        {
            return;
        }

        StatementSyntax? body = statementOwner switch
        {
            IfStatementSyntax ifStmt => ifStmt.Statement,
            ElseClauseSyntax elseClause => elseClause.Statement,
            ForStatementSyntax forStmt => forStmt.Statement,
            ForEachStatementSyntax foreachStmt => foreachStmt.Statement,
            WhileStatementSyntax whileStmt => whileStmt.Statement,
            _ => null
        };

        // Do not suggest wrapping `else if (...)` into `else { if (...) }`.
        if (statementOwner is ElseClauseSyntax && body is IfStatementSyntax)
        {
            return;
        }

        if (body is null || body is BlockSyntax)
        {
            return;
        }

        var label = statementOwner switch
        {
            IfStatementSyntax => "if",
            ElseClauseSyntax => "else",
            ForStatementSyntax => "for",
            ForEachStatementSyntax => "foreach",
            WhileStatementSyntax => "while",
            _ => "statement"
        };

        var headerIndent = GetLineIndentation(text, statementOwner.SpanStart);
        var innerIndent = headerIndent + "    ";

        if (body is EmptyStatementSyntax)
        {
            var replacement = $"{lineEnding}{headerIndent}{{{lineEnding}{innerIndent}{lineEnding}{headerIndent}}}";
            var replaceStart = body.SpanStart;
            actions.Add(new CodeActionItem(
                $"Add braces to '{label}'",
                [new TextEdit(replaceStart, body.Span.Length, replacement)]));
            return;
        }

        var headerClosePos = statementOwner switch
        {
            IfStatementSyntax ifStmt => ifStmt.CloseParenToken.Span.End,
            ElseClauseSyntax elseClause => elseClause.ElseKeyword.Span.End,
            ForStatementSyntax forStmt => forStmt.CloseParenToken.Span.End,
            ForEachStatementSyntax foreachStmt => foreachStmt.CloseParenToken.Span.End,
            WhileStatementSyntax whileStmt => whileStmt.CloseParenToken.Span.End,
            _ => statementOwner.SpanStart
        };

        var bodyText = text.Substring(body.SpanStart, body.Span.Length).Trim();
        var wrapped = $"{lineEnding}{headerIndent}{{{lineEnding}{innerIndent}{bodyText}{lineEnding}{headerIndent}}}";
        var editLength = body.Span.End - headerClosePos;
        actions.Add(new CodeActionItem(
            $"Add braces to '{label}'",
            [new TextEdit(headerClosePos, editLength, wrapped)]));
    }

    private static void TryAddWrapOrChopActions(
        SyntaxNode root,
        string text,
        int position,
        List<CodeActionItem> actions)
    {
        var safePos = Math.Min(position, Math.Max(0, root.Span.End - 1));
        var token = root.FindToken(safePos);
        var node = token.Parent;
        if (node is null)
        {
            return;
        }

        SyntaxNode? listNode = node.AncestorsAndSelf().FirstOrDefault(n =>
            n is ParameterListSyntax { Parameters.Count: >= 2 } or
                 ArgumentListSyntax { Arguments.Count: >= 2 } or
                 InitializerExpressionSyntax { Expressions.Count: >= 2 });

        if (listNode is null)
        {
            return;
        }

        var (openEnd, closeStart, items, isBraced) = listNode switch
        {
            ParameterListSyntax pl => (
                pl.OpenParenToken.Span.End,
                pl.CloseParenToken.SpanStart,
                pl.Parameters.Select(p => text.Substring(p.SpanStart, p.Span.Length).Trim()).ToList(),
                false),
            ArgumentListSyntax al => (
                al.OpenParenToken.Span.End,
                al.CloseParenToken.SpanStart,
                al.Arguments.Select(a => text.Substring(a.SpanStart, a.Span.Length).Trim()).ToList(),
                false),
            InitializerExpressionSyntax ie => (
                ie.OpenBraceToken.Span.End,
                ie.CloseBraceToken.SpanStart,
                ie.Expressions.Select(e => text.Substring(e.SpanStart, e.Span.Length).Trim()).ToList(),
                true),
            _ => (0, 0, [], false)
        };

        if (items.Count < 2 || closeStart < openEnd)
        {
            return;
        }

        var spanLength = closeStart - openEnd;
        var currentInner = text.Substring(openEnd, spanLength);
        var isMultiline = currentInner.Contains('\n');
        var lineEnding = GetLineEnding(text);
        var baseIndent = GetLineIndentation(text, listNode.SpanStart);
        var itemIndent = baseIndent + "    ";

        if (!isMultiline)
        {
            var sep = $",{lineEnding}{itemIndent}";
            var chopped = $"{lineEnding}{itemIndent}{string.Join(sep, items)}{lineEnding}{baseIndent}";
            actions.Add(new CodeActionItem("Chop line (multi-line)", [new TextEdit(openEnd, spanLength, chopped)]));
        }
        else
        {
            var joined = isBraced
                ? $" {string.Join(", ", items)} "
                : string.Join(", ", items);
            actions.Add(new CodeActionItem("Wrap line (single-line)", [new TextEdit(openEnd, spanLength, joined)]));
        }
    }

    private static string GetLineEnding(string text) =>
        text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    private static string GetLineIndentation(string text, int offset)
    {
        var lineStart = offset;
        while (lineStart > 0 && text[lineStart - 1] != '\n')
        {
            lineStart--;
        }

        var i = lineStart;
        while (i < text.Length && (text[i] == ' ' || text[i] == '\t'))
        {
            i++;
        }

        return text.Substring(lineStart, i - lineStart);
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
