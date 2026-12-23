using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Additional ReSharper-style actions:
/// - Implement interface <b>explicitly</b>
/// - Convert <c>foreach</c> ↔ <c>for</c>
/// - Simplify LINQ (<c>.Where(p).FirstOrDefault()</c> → <c>.FirstOrDefault(p)</c>, <c>.Count() &gt; 0</c> → <c>.Any()</c>)
/// - Convert string concatenation (<c>+</c>) to string interpolation
/// - Suppress warning with <c>#pragma warning disable &lt;ID&gt;</c>
/// </summary>
public static class CSharpAdvancedActionsHelper
{
    public static void AddAdvancedActions(
        SyntaxNode root,
        SemanticModel semanticModel,
        string? filePath,
        string text,
        int position,
        List<CodeActionItem> actions,
        CancellationToken cancellationToken)
    {
        if (root.Span.Length == 0)
        {
            return;
        }

        var safePos = Math.Clamp(position, 0, Math.Max(0, root.Span.End - 1));
        var token = root.FindToken(safePos);
        var node = token.Parent;
        if (node is null)
        {
            return;
        }

        var lineEnding = GetLineEnding(text);

        // 1. Convert foreach <-> for.
        TryAddForEachToForAction(node, semanticModel, text, lineEnding, actions, cancellationToken);
        TryAddForToForEachAction(node, text, lineEnding, actions);

        // 2. Simplify LINQ.
        TryAddLinqSimplificationActions(node, text, actions);

        // 3. String concatenation (+) -> interpolation.
        TryAddStringConcatToInterpolationAction(node, text, actions);

        // 4. Implement interface explicitly.
        TryAddImplementInterfaceExplicitlyActions(node, semanticModel, text, position, lineEnding, actions, cancellationToken);

        // 5. Suppress warning on current line (`#pragma warning disable <ID>`).
        TryAddSuppressWarningAction(root, semanticModel, filePath, text, position, lineEnding, actions, cancellationToken);
    }

    private static void TryAddForEachToForAction(
        SyntaxNode node,
        SemanticModel semanticModel,
        string text,
        string lineEnding,
        List<CodeActionItem> actions,
        CancellationToken cancellationToken)
    {
        var foreachStmt = node.AncestorsAndSelf().OfType<ForEachStatementSyntax>().FirstOrDefault();
        if (foreachStmt is null)
        {
            return;
        }

        var exprText = text.Substring(foreachStmt.Expression.SpanStart, foreachStmt.Expression.Span.Length).Trim();
        var itemName = foreachStmt.Identifier.Text;
        var indent = GetLineIndentation(text, foreachStmt.SpanStart);
        var bodyIndent = indent + "    ";

        var exprType = semanticModel.GetTypeInfo(foreachStmt.Expression, cancellationToken).Type;
        var countProp = exprType is IArrayTypeSymbol ? "Length" : "Count";

        var innerStmts = foreachStmt.Statement is BlockSyntax block
            ? block.Statements.Select(s => $"{bodyIndent}{text.Substring(s.SpanStart, s.Span.Length).Trim()}").ToList()
            : [$"{bodyIndent}{text.Substring(foreachStmt.Statement.SpanStart, foreachStmt.Statement.Span.Length).Trim()}"];

        var replacement =
            $"for (var i = 0; i < {exprText}.{countProp}; i++){lineEnding}" +
            $"{indent}{{{lineEnding}" +
            $"{bodyIndent}var {itemName} = {exprText}[i];{lineEnding}" +
            $"{string.Join(lineEnding, innerStmts)}{lineEnding}" +
            $"{indent}}}";

        actions.Add(new CodeActionItem(
            "Convert 'foreach' to 'for'",
            [new TextEdit(foreachStmt.SpanStart, foreachStmt.Span.Length, replacement)],
            CodeActionScope.Single,
            Category: CodeActionCategory.Refactoring));
    }

    private static void TryAddForToForEachAction(
        SyntaxNode node,
        string text,
        string lineEnding,
        List<CodeActionItem> actions)
    {
        var forStmt = node.AncestorsAndSelf().OfType<ForStatementSyntax>().FirstOrDefault();
        if (forStmt?.Condition is not BinaryExpressionSyntax cond ||
            !cond.IsKind(SyntaxKind.LessThanExpression) ||
            cond.Right is not MemberAccessExpressionSyntax { Name.Identifier.Text: "Count" or "Length" } lenAccess ||
            forStmt.Declaration is not { Variables.Count: 1 } decl)
        {
            return;
        }

        var indexVar = decl.Variables[0].Identifier.Text;
        var collectionText = text.Substring(lenAccess.Expression.SpanStart, lenAccess.Expression.Span.Length).Trim();
        var indent = GetLineIndentation(text, forStmt.SpanStart);
        var bodyIndent = indent + "    ";

        var bodyText = text.Substring(forStmt.Statement.SpanStart, forStmt.Statement.Span.Length)
            .Replace($"{collectionText}[{indexVar}]", "item", StringComparison.Ordinal);

        var replacement = $"foreach (var item in {collectionText}){lineEnding}{indent}{bodyText}";
        actions.Add(new CodeActionItem(
            "Convert 'for' to 'foreach'",
            [new TextEdit(forStmt.SpanStart, forStmt.Span.Length, replacement)],
            CodeActionScope.Single,
            Category: CodeActionCategory.Refactoring));
    }

    private static void TryAddLinqSimplificationActions(
        SyntaxNode node,
        string text,
        List<CodeActionItem> actions)
    {
        var inv = node.AncestorsAndSelf().OfType<InvocationExpressionSyntax>().FirstOrDefault();
        if (inv?.Expression is not MemberAccessExpressionSyntax ma)
        {
            return;
        }

        // `.Where(predicate).FirstOrDefault()` -> `.FirstOrDefault(predicate)`
        if (ma.Name.Identifier.Text is "FirstOrDefault" or "First" or "SingleOrDefault" or "Single" or "Any" or "Count" &&
            inv.ArgumentList.Arguments.Count == 0 &&
            ma.Expression is InvocationExpressionSyntax inner &&
            inner.Expression is MemberAccessExpressionSyntax innerMa &&
            innerMa.Name.Identifier.Text == "Where" &&
            inner.ArgumentList.Arguments.Count == 1)
        {
            var source = text.Substring(innerMa.Expression.SpanStart, innerMa.Expression.Span.Length).Trim();
            var predicate = text.Substring(inner.ArgumentList.Arguments[0].SpanStart, inner.ArgumentList.Arguments[0].Span.Length).Trim();
            var replacement = $"{source}.{ma.Name.Identifier.Text}({predicate})";
            actions.Add(new CodeActionItem(
                $"Simplify to '.{ma.Name.Identifier.Text}(...)'",
                [new TextEdit(inv.SpanStart, inv.Span.Length, replacement)],
                CodeActionScope.Single,
                Category: CodeActionCategory.Refactoring));
        }

        // `.Count() > 0` / `.Count() == 0` -> `.Any()` / `!.Any()`
        if (ma.Name.Identifier.Text == "Count" &&
            inv.ArgumentList.Arguments.Count == 0 &&
            inv.Parent is BinaryExpressionSyntax bin &&
            bin.Right is LiteralExpressionSyntax { Token.ValueText: "0" })
        {
            var source = text.Substring(ma.Expression.SpanStart, ma.Expression.Span.Length).Trim();
            string? replacement = bin.Kind() switch
            {
                SyntaxKind.GreaterThanExpression or SyntaxKind.NotEqualsExpression => $"{source}.Any()",
                SyntaxKind.EqualsExpression => $"!{source}.Any()",
                _ => null
            };
            if (replacement is not null)
            {
                actions.Add(new CodeActionItem(
                    $"Replace with '{replacement}'",
                    [new TextEdit(bin.SpanStart, bin.Span.Length, replacement)],
                    CodeActionScope.Single,
                    Category: CodeActionCategory.Refactoring));
            }
        }
    }

    private static void TryAddStringConcatToInterpolationAction(
        SyntaxNode node,
        string text,
        List<CodeActionItem> actions)
    {
        var bin = node.AncestorsAndSelf().OfType<BinaryExpressionSyntax>()
            .LastOrDefault(b => b.IsKind(SyntaxKind.AddExpression));
        if (bin is null)
        {
            return;
        }

        var parts = new List<ExpressionSyntax>();
        void Flatten(ExpressionSyntax e)
        {
            if (e is BinaryExpressionSyntax b && b.IsKind(SyntaxKind.AddExpression))
            {
                Flatten(b.Left);
                Flatten(b.Right);
            }
            else
            {
                parts.Add(e);
            }
        }

        Flatten(bin);
        if (parts.Count < 2 ||
            !parts.Any(p => p is LiteralExpressionSyntax l && l.IsKind(SyntaxKind.StringLiteralExpression)) ||
            !parts.Any(p => p is not LiteralExpressionSyntax))
        {
            return;
        }

        var sb = new StringBuilder();
        sb.Append("$\"");
        foreach (var part in parts)
        {
            if (part is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression))
            {
                sb.Append(lit.Token.ValueText
                    .Replace("\\", "\\\\", StringComparison.Ordinal)
                    .Replace("\"", "\\\"", StringComparison.Ordinal)
                    .Replace("{", "{{", StringComparison.Ordinal)
                    .Replace("}", "}}", StringComparison.Ordinal));
            }
            else
            {
                sb.Append('{').Append(text.Substring(part.SpanStart, part.Span.Length).Trim()).Append('}');
            }
        }

        sb.Append('"');
        actions.Add(new CodeActionItem(
            "Convert concatenation to string interpolation",
            [new TextEdit(bin.SpanStart, bin.Span.Length, sb.ToString())],
            CodeActionScope.Single,
            Category: CodeActionCategory.Refactoring));
    }

    private static void TryAddImplementInterfaceExplicitlyActions(
        SyntaxNode node,
        SemanticModel semanticModel,
        string text,
        int position,
        string lineEnding,
        List<CodeActionItem> actions,
        CancellationToken cancellationToken)
    {
        var typeDecl = node.AncestorsAndSelf().OfType<TypeDeclarationSyntax>().FirstOrDefault();
        if (typeDecl?.BaseList is null || typeDecl.BaseList.Types.Count == 0)
        {
            return;
        }

        if (position < typeDecl.Identifier.SpanStart || position > typeDecl.BaseList.Span.End)
        {
            return;
        }

        if (semanticModel.GetDeclaredSymbol(typeDecl, cancellationToken) is not INamedTypeSymbol classSymbol ||
            classSymbol.TypeKind is not (TypeKind.Class or TypeKind.Struct))
        {
            return;
        }

        var insertPos = typeDecl.CloseBraceToken.SpanStart;
        var classIndent = GetLineIndentation(text, typeDecl.SpanStart);
        var memberIndent = classIndent + "    ";
        var bodyIndent = memberIndent + "    ";
        var format = SymbolDisplayFormat.MinimallyQualifiedFormat
            .WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

        foreach (var iface in classSymbol.AllInterfaces)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ifaceName = iface.ToMinimalDisplayString(semanticModel, insertPos, format);
            var stubs = new List<string>();

            foreach (var member in iface.GetMembers())
            {
                if (member.IsStatic || !member.IsAbstract)
                {
                    continue;
                }

                if (classSymbol.FindImplementationForInterfaceMember(member) is not null)
                {
                    continue;
                }

                if (member is IMethodSymbol { MethodKind: MethodKind.Ordinary } m)
                {
                    var ret = m.ReturnType.ToMinimalDisplayString(semanticModel, insertPos, format);
                    var parms = string.Join(", ", m.Parameters.Select(p => $"{p.Type.ToMinimalDisplayString(semanticModel, insertPos, format)} {p.Name}"));
                    stubs.Add(
                        $"{memberIndent}{ret} {ifaceName}.{m.Name}({parms}){lineEnding}" +
                        $"{memberIndent}{{{lineEnding}" +
                        $"{bodyIndent}throw new System.NotImplementedException();{lineEnding}" +
                        $"{memberIndent}}}");
                }
                else if (member is IPropertySymbol p && !p.IsIndexer)
                {
                    var pType = p.Type.ToMinimalDisplayString(semanticModel, insertPos, format);
                    var acc = new List<string>();
                    if (p.GetMethod is not null) acc.Add($"{bodyIndent}get => throw new System.NotImplementedException();");
                    if (p.SetMethod is not null) acc.Add($"{bodyIndent}set => throw new System.NotImplementedException();");
                    stubs.Add($"{memberIndent}{pType} {ifaceName}.{p.Name}{lineEnding}{memberIndent}{{{lineEnding}{string.Join(lineEnding, acc)}{lineEnding}{memberIndent}}}");
                }
            }

            if (stubs.Count > 0)
            {
                var content = $"{lineEnding}{string.Join($"{lineEnding}{lineEnding}", stubs)}{lineEnding}{classIndent}";
                var editStart = insertPos;
                while (editStart > typeDecl.OpenBraceToken.Span.End && (text[editStart - 1] == ' ' || text[editStart - 1] == '\t'))
                {
                    editStart--;
                }

                actions.Add(new CodeActionItem(
                    $"Implement interface '{ifaceName}' explicitly",
                    [new TextEdit(editStart, insertPos - editStart, content)],
                    CodeActionScope.Single,
                    Category: CodeActionCategory.Generate));
            }
        }
    }

    private static void TryAddSuppressWarningAction(
        SyntaxNode root,
        SemanticModel semanticModel,
        string? filePath,
        string text,
        int position,
        string lineEnding,
        List<CodeActionItem> actions,
        CancellationToken cancellationToken)
    {
        var lineStart = position;
        while (lineStart > 0 && text[lineStart - 1] != '\n')
        {
            lineStart--;
        }

        var lineEnd = text.IndexOf('\n', position);
        if (lineEnd < 0)
        {
            lineEnd = text.Length;
        }

        var diags = new List<DiagnosticItem>();
        var seen = new HashSet<(string, int, int, NetStar.Sdk.DiagnosticSeverity)>();
        CSharpCleanCodeAnalyzer.Analyze(root, semanticModel, filePath, diags, seen, text.Length, cancellationToken);
        var nsDiag = CSharpNamespaceHelper.GetNamespaceDiagnostic(root, filePath);
        if (nsDiag is not null)
        {
            diags.Add(nsDiag);
        }

        var diagOnLine = diags.FirstOrDefault(d => d.Start >= lineStart && d.Start <= lineEnd && d.Id.StartsWith("NS", StringComparison.Ordinal));
        if (diagOnLine is null)
        {
            return;
        }

        var indent = GetLineIndentation(text, lineStart);
        var edits = new List<TextEdit>
        {
            new(lineEnd, 0, $"{lineEnding}{indent}#pragma warning restore {diagOnLine.Id}"),
            new(lineStart, 0, $"#pragma warning disable {diagOnLine.Id}{lineEnding}")
        };

        actions.Add(new CodeActionItem(
            $"Suppress '{diagOnLine.Id}' with #pragma",
            edits,
            CodeActionScope.Single,
            Category: CodeActionCategory.QuickFix));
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
}
