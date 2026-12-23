using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Phase 2 ReSharper-style context refactorings for <c>Ctrl+.</c> / <c>Alt+Enter</c>.
/// </summary>
public static class CSharpRefactoringHelper
{
    public static void AddContextRefactorings(
        SyntaxNode root,
        SemanticModel semanticModel,
        string text,
        int selectionStart,
        int selectionEnd,
        List<CodeActionItem> actions,
        CancellationToken cancellationToken)
    {
        if (root.Span.Length == 0)
        {
            return;
        }

        var position = selectionEnd;
        var safePos = Math.Clamp(position, 0, Math.Max(0, root.Span.End - 1));
        var token = root.FindToken(safePos);
        var node = token.Parent;
        if (node is null)
        {
            return;
        }

        var lineEnding = GetLineEnding(text);

        // 1. Explicit type -> `var`.
        TryAddUseVarAction(node, position, actions);

        // 2. Target-typed `new()`.
        TryAddTargetTypedNewAction(node, actions);

        // 3. Collection expression `[...]`.
        TryAddCollectionExpressionAction(node, text, actions);

        // 4. Invert `if` statement.
        TryAddInvertIfAction(node, text, lineEnding, actions);

        // 5. `if` / `else` <-> ternary expression.
        TryAddIfToTernaryAction(node, text, actions);
        TryAddTernaryToIfAction(node, text, lineEnding, actions);

        // 6. Remove redundant braces around single statement.
        TryAddRemoveBracesAction(node, text, lineEnding, actions);

        // 7. Block body <-> expression body (`=>`).
        TryAddExpressionBodyToggleAction(node, text, lineEnding, actions);

        // 8. `string.Format(...)` -> string interpolation.
        TryAddStringFormatToInterpolationAction(node, text, actions);

        // 9. Add `ArgumentNullException.ThrowIfNull(param);`.
        TryAddNullCheckAction(node, semanticModel, text, lineEnding, actions, cancellationToken);

        // 10. Make private field `readonly` (NS0011 fix).
        TryAddMakeReadonlyAction(node, actions);

        // 11. Rename to match naming convention (NS0012 fix).
        TryAddNamingConventionFixAction(node, actions);

        // 12. Introduce local variable from selected expression.
        if (selectionEnd > selectionStart)
        {
            TryAddIntroduceVariableAction(root, text, lineEnding, selectionStart, selectionEnd, actions);
        }

        // 13. Inline single-assignment local variable.
        TryAddInlineVariableAction(node, text, actions);
    }

    public static IReadOnlyList<TextEdit> CreateUseVarEditsForDocument(SyntaxNode root)
    {
        var edits = new List<TextEdit>();
        foreach (var varDecl in root.DescendantNodes().OfType<VariableDeclarationSyntax>())
        {
            if (CanConvertExplicitTypeToVar(varDecl))
            {
                edits.Add(new TextEdit(varDecl.Type.SpanStart, varDecl.Type.Span.Length, "var"));
            }
        }

        return edits.OrderByDescending(e => e.Start).ToList();
    }

    private static bool CanConvertExplicitTypeToVar(VariableDeclarationSyntax varDecl)
    {
        if (varDecl.Type.IsVar ||
            varDecl.Variables.Count != 1 ||
            varDecl.Parent is not LocalDeclarationStatementSyntax localDecl ||
            localDecl.IsConst)
        {
            return false;
        }

        var initializer = varDecl.Variables[0].Initializer?.Value;
        return initializer is not null
               and not LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NullLiteralExpression or (int)SyntaxKind.DefaultLiteralExpression }
               and not ImplicitObjectCreationExpressionSyntax
               and not CollectionExpressionSyntax;
    }

    private static void TryAddUseVarAction(SyntaxNode node, int position, List<CodeActionItem> actions)
    {
        var varDecl = node.AncestorsAndSelf().OfType<VariableDeclarationSyntax>().FirstOrDefault();
        if (varDecl is null || !CanConvertExplicitTypeToVar(varDecl))
        {
            return;
        }

        var declEnd = varDecl.Variables[0].Identifier.Span.End;
        if (position < varDecl.Type.SpanStart || position > declEnd)
        {
            return;
        }

        actions.Add(new CodeActionItem(
            "Use 'var'",
            [new TextEdit(varDecl.Type.SpanStart, varDecl.Type.Span.Length, "var")],
            CodeActionScope.Single,
            Category: CodeActionCategory.Refactoring));
    }

    private static void TryAddTargetTypedNewAction(SyntaxNode node, List<CodeActionItem> actions)
    {
        var objCreate = node.AncestorsAndSelf().OfType<ObjectCreationExpressionSyntax>().FirstOrDefault();
        if (objCreate is null)
        {
            return;
        }

        var varDecl = objCreate.Ancestors().OfType<VariableDeclarationSyntax>().FirstOrDefault();
        if (varDecl is null || varDecl.Type.IsVar || varDecl.Variables.Count != 1)
        {
            return;
        }

        if (!string.Equals(varDecl.Type.ToString().Trim(), objCreate.Type.ToString().Trim(), StringComparison.Ordinal))
        {
            return;
        }

        var args = objCreate.ArgumentList?.ToString() ?? "()";
        var init = objCreate.Initializer is not null ? $" {objCreate.Initializer}" : string.Empty;
        actions.Add(new CodeActionItem(
            "Use target-typed 'new()'",
            [new TextEdit(objCreate.SpanStart, objCreate.Span.Length, $"new{args}{init}")],
            CodeActionScope.Single,
            Category: CodeActionCategory.Refactoring));
    }

    private static void TryAddCollectionExpressionAction(SyntaxNode node, string text, List<CodeActionItem> actions)
    {
        var objCreate = node.AncestorsAndSelf().OfType<ObjectCreationExpressionSyntax>().FirstOrDefault();
        if (objCreate?.Initializer is { } init && init.IsKind(SyntaxKind.CollectionInitializerExpression))
        {
            var typeName = objCreate.Type.ToString();
            if (typeName.StartsWith("List<", StringComparison.Ordinal) ||
                typeName.StartsWith("HashSet<", StringComparison.Ordinal) ||
                typeName.StartsWith("System.Collections.Generic.List<", StringComparison.Ordinal))
            {
                var items = init.Expressions.Select(e => text.Substring(e.SpanStart, e.Span.Length).Trim());
                var replacement = $"[{string.Join(", ", items)}]";
                actions.Add(new CodeActionItem(
                    "Use collection expression '[...]'",
                    [new TextEdit(objCreate.SpanStart, objCreate.Span.Length, replacement)],
                    CodeActionScope.Single,
                    Category: CodeActionCategory.Refactoring));
            }
        }
    }

    private static void TryAddInvertIfAction(SyntaxNode node, string text, string lineEnding, List<CodeActionItem> actions)
    {
        var ifStmt = node.AncestorsAndSelf().OfType<IfStatementSyntax>().FirstOrDefault();
        if (ifStmt is null)
        {
            return;
        }

        var negated = NegateExpression(ifStmt.Condition);
        var indent = GetLineIndentation(text, ifStmt.SpanStart);

        if (ifStmt.Else is not null && ifStmt.Else.Statement is not IfStatementSyntax)
        {
            var thenText = text.Substring(ifStmt.Statement.SpanStart, ifStmt.Statement.Span.Length);
            var elseText = text.Substring(ifStmt.Else.Statement.SpanStart, ifStmt.Else.Statement.Span.Length);
            var replacement = $"if ({negated}){lineEnding}{indent}{elseText}{lineEnding}{indent}else{lineEnding}{indent}{thenText}";
            actions.Add(new CodeActionItem(
                "Invert 'if' statement",
                [new TextEdit(ifStmt.SpanStart, ifStmt.Span.Length, replacement)],
                CodeActionScope.Single,
                Category: CodeActionCategory.Refactoring));
        }
        else if (ifStmt.Parent is BlockSyntax &&
                 ifStmt.Statement is BlockSyntax block &&
                 block.Statements.Count >= 1 &&
                 ifStmt.Else is null)
        {
            // Early return guard clause: `if (cond) { body } -> if (!cond) return; body`.
            var bodyLines = block.Statements
                .Select(s => $"{indent}{text.Substring(s.SpanStart, s.Span.Length).Trim()}")
                .ToList();
            var replacement = $"if ({negated}){lineEnding}{indent}{{{lineEnding}{indent}    return;{lineEnding}{indent}}}{lineEnding}{lineEnding}{string.Join(lineEnding, bodyLines)}";
            actions.Add(new CodeActionItem(
                "Invert 'if' to reduce nesting",
                [new TextEdit(ifStmt.SpanStart, ifStmt.Span.Length, replacement)],
                CodeActionScope.Single,
                Category: CodeActionCategory.Refactoring));
        }
    }

    private static string NegateExpression(ExpressionSyntax expr)
    {
        if (expr is ParenthesizedExpressionSyntax paren)
        {
            return NegateExpression(paren.Expression);
        }

        if (expr is PrefixUnaryExpressionSyntax prefix && prefix.IsKind(SyntaxKind.LogicalNotExpression))
        {
            return prefix.Operand.ToString();
        }

        if (expr is BinaryExpressionSyntax bin)
        {
            var invertedOp = bin.Kind() switch
            {
                SyntaxKind.EqualsExpression => "!=",
                SyntaxKind.NotEqualsExpression => "==",
                SyntaxKind.LessThanExpression => ">=",
                SyntaxKind.LessThanOrEqualExpression => ">",
                SyntaxKind.GreaterThanExpression => "<=",
                SyntaxKind.GreaterThanOrEqualExpression => "<",
                _ => null
            };
            if (invertedOp is not null)
            {
                return $"{bin.Left} {invertedOp} {bin.Right}";
            }
        }

        return $"!({expr})";
    }

    private static void TryAddIfToTernaryAction(SyntaxNode node, string text, List<CodeActionItem> actions)
    {
        var ifStmt = node.AncestorsAndSelf().OfType<IfStatementSyntax>().FirstOrDefault();
        if (ifStmt?.Else is null)
        {
            return;
        }

        var thenStmt = UnwrapSingleStatement(ifStmt.Statement);
        var elseStmt = UnwrapSingleStatement(ifStmt.Else.Statement);

        if (thenStmt is ReturnStatementSyntax { Expression: { } retThen } &&
            elseStmt is ReturnStatementSyntax { Expression: { } retElse })
        {
            var cond = text.Substring(ifStmt.Condition.SpanStart, ifStmt.Condition.Span.Length).Trim();
            var t = text.Substring(retThen.SpanStart, retThen.Span.Length).Trim();
            var e = text.Substring(retElse.SpanStart, retElse.Span.Length).Trim();
            actions.Add(new CodeActionItem(
                "Convert 'if' to ternary expression",
                [new TextEdit(ifStmt.SpanStart, ifStmt.Span.Length, $"return {cond} ? {t} : {e};")],
                CodeActionScope.Single,
                Category: CodeActionCategory.Refactoring));
        }
    }

    private static void TryAddTernaryToIfAction(SyntaxNode node, string text, string lineEnding, List<CodeActionItem> actions)
    {
        var cond = node.AncestorsAndSelf().OfType<ConditionalExpressionSyntax>().FirstOrDefault();
        if (cond?.Parent is ReturnStatementSyntax ret)
        {
            var indent = GetLineIndentation(text, ret.SpanStart);
            var c = text.Substring(cond.Condition.SpanStart, cond.Condition.Span.Length).Trim();
            var t = text.Substring(cond.WhenTrue.SpanStart, cond.WhenTrue.Span.Length).Trim();
            var f = text.Substring(cond.WhenFalse.SpanStart, cond.WhenFalse.Span.Length).Trim();
            var replacement =
                $"if ({c}){lineEnding}{indent}{{{lineEnding}{indent}    return {t};{lineEnding}{indent}}}{lineEnding}{indent}else{lineEnding}{indent}{{{lineEnding}{indent}    return {f};{lineEnding}{indent}}}";
            actions.Add(new CodeActionItem(
                "Convert ternary to 'if' statement",
                [new TextEdit(ret.SpanStart, ret.Span.Length, replacement)],
                CodeActionScope.Single,
                Category: CodeActionCategory.Refactoring));
        }
    }

    private static void TryAddRemoveBracesAction(SyntaxNode node, string text, string lineEnding, List<CodeActionItem> actions)
    {
        var owner = node.AncestorsAndSelf().FirstOrDefault(n =>
            n is IfStatementSyntax or ElseClauseSyntax or ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax);
        if (owner is null)
        {
            return;
        }

        var body = owner switch
        {
            IfStatementSyntax i => i.Statement,
            ElseClauseSyntax e => e.Statement,
            ForStatementSyntax f => f.Statement,
            ForEachStatementSyntax fe => fe.Statement,
            WhileStatementSyntax w => w.Statement,
            _ => null
        };

        if (body is not BlockSyntax { Statements.Count: 1 } block)
        {
            return;
        }

        var headerClosePos = owner switch
        {
            IfStatementSyntax i => i.CloseParenToken.Span.End,
            ElseClauseSyntax e => e.ElseKeyword.Span.End,
            ForStatementSyntax f => f.CloseParenToken.Span.End,
            ForEachStatementSyntax fe => fe.CloseParenToken.Span.End,
            WhileStatementSyntax w => w.CloseParenToken.Span.End,
            _ => owner.SpanStart
        };

        var indent = GetLineIndentation(text, owner.SpanStart);
        var stmtText = text.Substring(block.Statements[0].SpanStart, block.Statements[0].Span.Length).Trim();
        var replacement = $"{lineEnding}{indent}    {stmtText}";
        actions.Add(new CodeActionItem(
            "Remove redundant braces",
            [new TextEdit(headerClosePos, block.Span.End - headerClosePos, replacement)],
            CodeActionScope.Single,
            Category: CodeActionCategory.Refactoring));
    }

    private static void TryAddExpressionBodyToggleAction(SyntaxNode node, string text, string lineEnding, List<CodeActionItem> actions)
    {
        var method = node.AncestorsAndSelf().OfType<MethodDeclarationSyntax>().FirstOrDefault();
        if (method is not null)
        {
            if (method.Body is { Statements.Count: 1 } body)
            {
                ExpressionSyntax? expr = body.Statements[0] switch
                {
                    ReturnStatementSyntax { Expression: { } r } => r,
                    ExpressionStatementSyntax { Expression: { } e } => e,
                    _ => null
                };
                if (expr is not null)
                {
                    var exprText = text.Substring(expr.SpanStart, expr.Span.Length).Trim();
                    var start = method.Body.SpanStart;
                    var end = method.Body.Span.End;
                    while (start > 0 && (text[start - 1] == ' ' || text[start - 1] == '\t' || text[start - 1] == '\r' || text[start - 1] == '\n'))
                    {
                        start--;
                    }

                    actions.Add(new CodeActionItem(
                        "Use expression body '=>'",
                        [new TextEdit(start, end - start, $" => {exprText};")],
                        CodeActionScope.Single,
                        Category: CodeActionCategory.Refactoring));
                }
            }
            else if (method.ExpressionBody is { } arrow)
            {
                var indent = GetLineIndentation(text, method.SpanStart);
                var exprText = text.Substring(arrow.Expression.SpanStart, arrow.Expression.Span.Length).Trim();
                var isVoid = method.ReturnType is PredefinedTypeSyntax pt && pt.Keyword.IsKind(SyntaxKind.VoidKeyword);
                var stmt = isVoid ? $"{exprText};" : $"return {exprText};";
                var replacement = $"{lineEnding}{indent}{{{lineEnding}{indent}    {stmt}{lineEnding}{indent}}}";
                var start = arrow.SpanStart;
                while (start > 0 && (text[start - 1] == ' ' || text[start - 1] == '\t'))
                {
                    start--;
                }

                var end = method.SemicolonToken.Span.End;
                actions.Add(new CodeActionItem(
                    "Convert expression body to block",
                    [new TextEdit(start, end - start, replacement)],
                    CodeActionScope.Single,
                    Category: CodeActionCategory.Refactoring));
            }
        }
    }

    private static void TryAddStringFormatToInterpolationAction(SyntaxNode node, string text, List<CodeActionItem> actions)
    {
        var inv = node.AncestorsAndSelf().OfType<InvocationExpressionSyntax>().FirstOrDefault();
        if (inv is null ||
            inv.Expression is not MemberAccessExpressionSyntax ma ||
            ma.Name.Identifier.Text != "Format" ||
            !(ma.Expression is PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.StringKeyword } ||
              ma.Expression is IdentifierNameSyntax { Identifier.Text: "string" or "String" }) ||
            inv.ArgumentList.Arguments.Count < 2 ||
            inv.ArgumentList.Arguments[0].Expression is not LiteralExpressionSyntax lit ||
            !lit.IsKind(SyntaxKind.StringLiteralExpression))
        {
            return;
        }

        var template = lit.Token.ValueText;
        var args = inv.ArgumentList.Arguments.Skip(1)
            .Select(a => text.Substring(a.SpanStart, a.Span.Length).Trim())
            .ToList();

        var sb = new StringBuilder();
        sb.Append("$\"");
        var i = 0;
        while (i < template.Length)
        {
            if (template[i] == '{')
            {
                var close = template.IndexOf('}', i + 1);
                if (close > i + 1)
                {
                    var inner = template[(i + 1)..close];
                    var colon = inner.IndexOf(':');
                    var idxPart = colon >= 0 ? inner[..colon] : inner;
                    var fmtPart = colon >= 0 ? inner[colon..] : string.Empty;
                    if (int.TryParse(idxPart, out var argIndex) && argIndex >= 0 && argIndex < args.Count)
                    {
                        sb.Append('{').Append(args[argIndex]).Append(fmtPart).Append('}');
                        i = close + 1;
                        continue;
                    }
                }
            }

            if (template[i] == '"')
            {
                sb.Append("\\\"");
            }
            else if (template[i] == '\\')
            {
                sb.Append("\\\\");
            }
            else
            {
                sb.Append(template[i]);
            }

            i++;
        }

        sb.Append('"');
        actions.Add(new CodeActionItem(
            "Convert to string interpolation",
            [new TextEdit(inv.SpanStart, inv.Span.Length, sb.ToString())],
            CodeActionScope.Single,
            Category: CodeActionCategory.Refactoring));
    }

    private static void TryAddNullCheckAction(
        SyntaxNode node,
        SemanticModel semanticModel,
        string text,
        string lineEnding,
        List<CodeActionItem> actions,
        CancellationToken cancellationToken)
    {
        var paramSyntax = node.AncestorsAndSelf().OfType<ParameterSyntax>().FirstOrDefault();
        if (paramSyntax?.Parent?.Parent is not BaseMethodDeclarationSyntax methodDecl ||
            methodDecl.Body is null)
        {
            return;
        }

        var paramSymbol = semanticModel.GetDeclaredSymbol(paramSyntax, cancellationToken);
        if (paramSymbol is null || paramSymbol.Type.IsValueType)
        {
            return;
        }

        var name = paramSyntax.Identifier.Text;
        var guard = $"ArgumentNullException.ThrowIfNull({name});";
        if (methodDecl.Body.ToString().Contains(guard, StringComparison.Ordinal))
        {
            return;
        }

        var indent = GetLineIndentation(text, methodDecl.SpanStart) + "    ";
        var insertPos = methodDecl.Body.OpenBraceToken.Span.End;
        actions.Add(new CodeActionItem(
            $"Add null check for '{name}'",
            [new TextEdit(insertPos, 0, $"{lineEnding}{indent}{guard}")],
            CodeActionScope.Single,
            Category: CodeActionCategory.QuickFix));
    }

    private static void TryAddMakeReadonlyAction(SyntaxNode node, List<CodeActionItem> actions)
    {
        var fieldDecl = node.AncestorsAndSelf().OfType<FieldDeclarationSyntax>().FirstOrDefault();
        if (fieldDecl is null ||
            fieldDecl.Modifiers.Any(SyntaxKind.ReadOnlyKeyword) ||
            fieldDecl.Modifiers.Any(SyntaxKind.ConstKeyword))
        {
            return;
        }

        var isPrivate = !fieldDecl.Modifiers.Any(m =>
            m.IsKind(SyntaxKind.PublicKeyword) ||
            m.IsKind(SyntaxKind.ProtectedKeyword) ||
            m.IsKind(SyntaxKind.InternalKeyword));
        if (!isPrivate)
        {
            return;
        }

        var insertPos = fieldDecl.Declaration.SpanStart;
        actions.Add(new CodeActionItem(
            "Make field 'readonly'",
            [new TextEdit(insertPos, 0, "readonly ")],
            CodeActionScope.Single,
            Category: CodeActionCategory.QuickFix));
    }

    private static void TryAddNamingConventionFixAction(SyntaxNode node, List<CodeActionItem> actions)
    {
        if (node is BaseTypeDeclarationSyntax typeDecl)
        {
            var name = typeDecl.Identifier.Text;
            string? suggested = null;
            if (typeDecl is InterfaceDeclarationSyntax && (name.Length < 2 || name[0] != 'I' || !char.IsUpper(name[1])))
            {
                suggested = "I" + CSharpCleanCodeAnalyzer.ToPascalCase(name);
            }
            else if (!string.IsNullOrEmpty(name) && !char.IsUpper(name[0]) && name[0] != '_')
            {
                suggested = CSharpCleanCodeAnalyzer.ToPascalCase(name);
            }

            if (suggested is not null)
            {
                actions.Add(new CodeActionItem(
                    $"Rename to '{suggested}'",
                    [new TextEdit(typeDecl.Identifier.SpanStart, typeDecl.Identifier.Span.Length, suggested)],
                    CodeActionScope.Single,
                    Category: CodeActionCategory.QuickFix));
            }
        }
        else if (node is MethodDeclarationSyntax method &&
                 method.Modifiers.Any(SyntaxKind.AsyncKeyword) &&
                 method.ReturnType is not PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword } &&
                 !method.Identifier.Text.EndsWith("Async", StringComparison.Ordinal))
        {
            var suggested = method.Identifier.Text + "Async";
            actions.Add(new CodeActionItem(
                $"Rename to '{suggested}'",
                [new TextEdit(method.Identifier.SpanStart, method.Identifier.Span.Length, suggested)],
                CodeActionScope.Single,
                Category: CodeActionCategory.QuickFix));
        }
    }

    private static void TryAddIntroduceVariableAction(
        SyntaxNode root,
        string text,
        string lineEnding,
        int selectionStart,
        int selectionEnd,
        List<CodeActionItem> actions)
    {
        var selectedText = text.Substring(selectionStart, selectionEnd - selectionStart).Trim();
        if (string.IsNullOrWhiteSpace(selectedText) || selectedText.Contains('\n'))
        {
            return;
        }

        var span = Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(selectionStart, selectionEnd);
        var expr = root.FindNode(span, getInnermostNodeForTie: true) as ExpressionSyntax;
        if (expr is null || expr.Span.Length == 0)
        {
            return;
        }

        var enclosingStmt = expr.Ancestors().OfType<StatementSyntax>().FirstOrDefault();
        if (enclosingStmt is null)
        {
            return;
        }

        var indent = GetLineIndentation(text, enclosingStmt.SpanStart);
        var exprText = text.Substring(expr.SpanStart, expr.Span.Length);
        var edits = new List<TextEdit>
        {
            new(expr.SpanStart, expr.Span.Length, "value"),
            new(enclosingStmt.SpanStart, 0, $"var value = {exprText};{lineEnding}{indent}")
        };
        actions.Add(new CodeActionItem(
            "Introduce local variable 'value'",
            edits,
            CodeActionScope.Single,
            Category: CodeActionCategory.Refactoring));
    }

    private static void TryAddInlineVariableAction(SyntaxNode node, string text, List<CodeActionItem> actions)
    {
        var declarator = node.AncestorsAndSelf().OfType<VariableDeclaratorSyntax>().FirstOrDefault();
        if (declarator?.Initializer is null ||
            declarator.Parent is not VariableDeclarationSyntax { Variables.Count: 1 } varDecl ||
            varDecl.Parent is not LocalDeclarationStatementSyntax localDecl ||
            localDecl.Parent is not BlockSyntax block)
        {
            return;
        }

        var varName = declarator.Identifier.Text;
        var usages = block.DescendantNodes()
            .OfType<IdentifierNameSyntax>()
            .Where(id => id.Identifier.Text == varName && id.SpanStart > localDecl.Span.End)
            .ToList();

        if (usages.Count == 0)
        {
            return;
        }

        // Skip if reassigned.
        if (usages.Any(u => u.Parent is AssignmentExpressionSyntax a && a.Left == u))
        {
            return;
        }

        var initText = text.Substring(declarator.Initializer.Value.SpanStart, declarator.Initializer.Value.Span.Length).Trim();
        var needsParens = declarator.Initializer.Value is BinaryExpressionSyntax or ConditionalExpressionSyntax;
        var replacement = needsParens ? $"({initText})" : initText;

        var edits = new List<TextEdit>();
        foreach (var usage in usages)
        {
            edits.Add(new TextEdit(usage.SpanStart, usage.Span.Length, replacement));
        }

        var deleteEnd = localDecl.Span.End;
        while (deleteEnd < text.Length && (text[deleteEnd] == '\r' || text[deleteEnd] == '\n'))
        {
            deleteEnd++;
        }

        var deleteStart = localDecl.SpanStart;
        while (deleteStart > 0 && (text[deleteStart - 1] == ' ' || text[deleteStart - 1] == '\t'))
        {
            deleteStart--;
        }

        edits.Add(new TextEdit(deleteStart, deleteEnd - deleteStart, string.Empty));
        actions.Add(new CodeActionItem(
            $"Inline variable '{varName}'",
            edits.OrderByDescending(e => e.Start).ToList(),
            CodeActionScope.Single,
            Category: CodeActionCategory.Refactoring));
    }

    private static StatementSyntax UnwrapSingleStatement(StatementSyntax stmt) =>
        stmt is BlockSyntax { Statements.Count: 1 } b ? b.Statements[0] : stmt;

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
