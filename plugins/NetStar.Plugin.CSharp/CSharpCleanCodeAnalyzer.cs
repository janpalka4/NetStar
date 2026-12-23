using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetStar.Sdk;
using SdkSeverity = NetStar.Sdk.DiagnosticSeverity;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Clean-code inspection analyzer emitting ReSharper-style diagnostics and faded/dimmed hints:
/// - <c>CS8019</c>: unused <c>using</c> directives (faded)
/// - <c>NS0010</c>: unused locals / private fields / private methods (faded)
/// - <c>NS0011</c>: private field can be made <c>readonly</c>
/// - <c>NS0012</c>: naming convention violation (<c>PascalCase</c>, <c>_camelCase</c>, <c>I*</c>, <c>*Async</c>)
/// - <c>NS0013</c>: empty <c>catch</c> / <c>if</c> / <c>else</c> block
/// - <c>NS0014</c>: redundant <c>else</c> after terminating statement
/// - <c>NS0015</c>: block-scoped namespace can be file-scoped
/// - <c>NS0016</c>: redundant braces around single statement
/// - <c>NS0017</c>: <c>async void</c> method (non-event handler)
/// - <c>NS0018</c>: blocking <c>.Result</c> / <c>.Wait()</c> call
/// - <c>NS0019</c>: <c>string.Format</c> can be string interpolation
/// - <c>NS0020</c>: <c>TODO</c> / <c>FIXME</c> / <c>HACK</c> comment
/// - <c>NS0021</c>: long method (&gt; 60 lines) or too many parameters (&gt; 6)
/// - <c>NS0022</c>: object creation can use target-typed <c>new()</c>
/// </summary>
public static class CSharpCleanCodeAnalyzer
{
    public const string UnusedMemberId = "NS0010";
    public const string MakeReadonlyId = "NS0011";
    public const string NamingConventionId = "NS0012";
    public const string EmptyBlockId = "NS0013";
    public const string RedundantElseId = "NS0014";
    public const string FileScopedNamespaceId = "NS0015";
    public const string RedundantBracesId = "NS0016";
    public const string AsyncVoidId = "NS0017";
    public const string SyncOverAsyncId = "NS0018";
    public const string UseInterpolationId = "NS0019";
    public const string TodoCommentId = "NS0020";
    public const string ComplexityHintId = "NS0021";
    public const string TargetTypedNewId = "NS0022";
    public const string UnusedMethodId = "NS0023";
    public const string UnusedParameterId = "NS0024";
    public const string LinqSimplificationId = "NS0025";
    public const string StringConcatInterpolationId = "NS0026";

    private static readonly Regex TodoRegex = new(
        @"\b(TODO|FIXME|HACK)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static void Analyze(
        SyntaxNode root,
        SemanticModel? semanticModel,
        string? filePath,
        List<DiagnosticItem> target,
        HashSet<(string Id, int Start, int Length, SdkSeverity Severity)> seen,
        int textLength,
        CancellationToken cancellationToken)
    {
        if (CSharpNamespaceHelper.IsExcludedPath(filePath))
        {
            return;
        }

        var editorConfig = CSharpEditorConfigSettings.LoadForFile(filePath);

        void Add(string id, string message, int start, int length, SdkSeverity severity, bool isFaded = false)
        {
            if (editorConfig.IsDiagnosticDisabled(id))
            {
                return;
            }

            if (editorConfig.DiagnosticSeverities.TryGetValue(id, out var cfgSev))
            {
                severity = cfgSev.ToLowerInvariant() switch
                {
                    "error" => SdkSeverity.Error,
                    "warning" => SdkSeverity.Warning,
                    _ => SdkSeverity.Info
                };
            }

            var s = Math.Clamp(start, 0, Math.Max(0, textLength));
            var l = Math.Clamp(length, 0, Math.Max(0, textLength - s));
            if (seen.Add((id, s, l, severity)))
            {
                target.Add(new DiagnosticItem(id, message, s, l, severity, isFaded));
            }
        }

        // 1. Block-scoped namespace -> file-scoped suggestion (NS0015).
        if (root is CompilationUnitSyntax unit)
        {
            var nsDecls = unit.Members.OfType<NamespaceDeclarationSyntax>().ToList();
            if (nsDecls.Count == 1 && unit.Members.All(m => m is NamespaceDeclarationSyntax))
            {
                var ns = nsDecls[0];
                Add(FileScopedNamespaceId,
                    "Convert block-scoped namespace to file-scoped namespace.",
                    ns.NamespaceKeyword.SpanStart,
                    ns.Name.Span.End - ns.NamespaceKeyword.SpanStart,
                    SdkSeverity.Info);
            }
        }

        // 2. Empty catch / if / else blocks (NS0013), redundant else (NS0014), redundant braces (NS0016).
        foreach (var node in root.DescendantNodes())
        {
            cancellationToken.ThrowIfCancellationRequested();

            switch (node)
            {
                case CatchClauseSyntax catchClause when catchClause.Block.Statements.Count == 0:
                    Add(EmptyBlockId,
                        "Empty catch block swallows exceptions.",
                        catchClause.CatchKeyword.SpanStart,
                        catchClause.CatchKeyword.Span.Length,
                        SdkSeverity.Warning);
                    break;

                case IfStatementSyntax ifStmt:
                    if (ifStmt.Statement is BlockSyntax ifBlock && ifBlock.Statements.Count == 0)
                    {
                        Add(EmptyBlockId,
                            "Empty 'if' block.",
                            ifStmt.IfKeyword.SpanStart,
                            ifStmt.IfKeyword.Span.Length,
                            SdkSeverity.Info);
                    }

                    if (ifStmt.Else is not null &&
                        ifStmt.Else.Statement is not IfStatementSyntax &&
                        EndsWithTerminatingStatement(ifStmt.Statement))
                    {
                        Add(RedundantElseId,
                            "Redundant 'else' after terminating statement.",
                            ifStmt.Else.ElseKeyword.SpanStart,
                            ifStmt.Else.ElseKeyword.Span.Length,
                            SdkSeverity.Info);
                    }

                    break;

                case InvocationExpressionSyntax inv:
                    CheckStringFormat(inv, Add);
                    CheckSyncOverAsync(inv, Add);
                    CheckLinqSimplification(inv, Add);
                    break;

                case BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.AddExpression):
                    CheckStringConcat(bin, Add);
                    break;

                case MemberAccessExpressionSyntax ma when ma.Name.Identifier.Text == "Result":
                    if (semanticModel is not null && IsTaskType(semanticModel.GetTypeInfo(ma.Expression, cancellationToken).Type))
                    {
                        Add(SyncOverAsyncId,
                            "Avoid blocking on Task.Result; prefer 'await'.",
                            ma.Name.SpanStart,
                            ma.Name.Span.Length,
                            SdkSeverity.Warning);
                    }

                    break;

                case VariableDeclarationSyntax varDecl when !varDecl.Type.IsVar && varDecl.Variables.Count == 1:
                    CheckTargetTypedNew(varDecl, Add);
                    break;

                case MethodDeclarationSyntax method:
                    CheckMethodCleanliness(method, semanticModel, Add, cancellationToken);
                    break;

                case BaseTypeDeclarationSyntax typeDecl:
                    CheckTypeNaming(typeDecl, Add);
                    break;

                case PropertyDeclarationSyntax propDecl:
                    CheckPascalCaseNaming(propDecl.Identifier, "Property", Add);
                    break;
            }
        }

        // 3. TODO / FIXME / HACK comments (NS0020).
        foreach (var trivia in root.DescendantTrivia())
        {
            if (trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) ||
                trivia.IsKind(SyntaxKind.MultiLineCommentTrivia))
            {
                var commentText = trivia.ToString();
                var match = TodoRegex.Match(commentText);
                if (match.Success)
                {
                    Add(TodoCommentId,
                        $"Comment contains '{match.Groups[1].Value.ToUpperInvariant()}'.",
                        trivia.SpanStart + match.Index,
                        commentText.Length - match.Index,
                        SdkSeverity.Info);
                }
            }
        }

        // 4. Semantic-only checks: unused usings (faded), readonly fields, unused private fields/methods/parameters.
        if (semanticModel is not null)
        {
            CheckUnusedUsings(root, semanticModel, Add, cancellationToken);
            CheckPrivateFields(root, semanticModel, Add, cancellationToken);
            CheckUnusedPrivateMethodsAndParameters(root, semanticModel, Add, cancellationToken);
        }
    }

    private static void CheckUnusedUsings(
        SyntaxNode root,
        SemanticModel semanticModel,
        Action<string, string, int, int, SdkSeverity, bool> add,
        CancellationToken cancellationToken)
    {
        if (root is not CompilationUnitSyntax unit || unit.Usings.Count == 0)
        {
            return;
        }

        // Use Roslyn's CS8019 diagnostics when reported.
        var unusedStarts = new HashSet<int>();
        foreach (var diag in semanticModel.GetDiagnostics(cancellationToken: cancellationToken))
        {
            if (diag.Id == "CS8019")
            {
                unusedStarts.Add(diag.Location.SourceSpan.Start);
            }
        }

        foreach (var u in unit.Usings)
        {
            if (unusedStarts.Contains(u.SpanStart))
            {
                add("CS8019", $"Unnecessary using directive '{u.Name}'.", u.SpanStart, u.Span.Length, SdkSeverity.Info, true);
            }
        }
    }

    private static void CheckPrivateFields(
        SyntaxNode root,
        SemanticModel semanticModel,
        Action<string, string, int, int, SdkSeverity, bool> add,
        CancellationToken cancellationToken)
    {
        foreach (var typeDecl in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            // Collect identifier occurrences inside the type for fast usage/write checks.
            var readIdentifiers = new HashSet<string>(StringComparer.Ordinal);
            var writtenOutsideCtor = new HashSet<string>(StringComparer.Ordinal);

            foreach (var id in typeDecl.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                var name = id.Identifier.Text;
                readIdentifiers.Add(name);

                var isInCtor = id.Ancestors().Any(a => a is ConstructorDeclarationSyntax);
                if (!isInCtor)
                {
                    if (id.Parent is AssignmentExpressionSyntax assign && assign.Left == id)
                    {
                        writtenOutsideCtor.Add(name);
                    }
                    else if (id.Parent is PrefixUnaryExpressionSyntax pre &&
                             pre.Kind() is SyntaxKind.PreIncrementExpression or SyntaxKind.PreDecrementExpression)
                    {
                        writtenOutsideCtor.Add(name);
                    }
                    else if (id.Parent is PostfixUnaryExpressionSyntax post &&
                             post.Kind() is SyntaxKind.PostIncrementExpression or SyntaxKind.PostDecrementExpression)
                    {
                        writtenOutsideCtor.Add(name);
                    }
                    else if (id.Parent is ArgumentSyntax arg &&
                             (arg.RefKindKeyword.IsKind(SyntaxKind.RefKeyword) || arg.RefKindKeyword.IsKind(SyntaxKind.OutKeyword)))
                    {
                        writtenOutsideCtor.Add(name);
                    }
                }
            }

            foreach (var fieldDecl in typeDecl.Members.OfType<FieldDeclarationSyntax>())
            {
                var isPrivate = !fieldDecl.Modifiers.Any(m =>
                    m.IsKind(SyntaxKind.PublicKeyword) ||
                    m.IsKind(SyntaxKind.ProtectedKeyword) ||
                    m.IsKind(SyntaxKind.InternalKeyword));
                var isConst = fieldDecl.Modifiers.Any(SyntaxKind.ConstKeyword);
                var isReadonly = fieldDecl.Modifiers.Any(SyntaxKind.ReadOnlyKeyword);
                var isStatic = fieldDecl.Modifiers.Any(SyntaxKind.StaticKeyword);

                if (!isPrivate)
                {
                    continue;
                }

                foreach (var variable in fieldDecl.Declaration.Variables)
                {
                    var name = variable.Identifier.Text;
                    if (!isConst && !isStatic && !name.StartsWith('_'))
                    {
                        add(NamingConventionId,
                            $"Private field '{name}' should start with '_' (e.g. '_{ToCamelCase(name)}').",
                            variable.Identifier.SpanStart,
                            variable.Identifier.Span.Length,
                            SdkSeverity.Info,
                            false);
                    }

                    if (!isConst && !isReadonly && !writtenOutsideCtor.Contains(name))
                    {
                        if (variable.Initializer is not null || readIdentifiers.Contains(name))
                        {
                            add(MakeReadonlyId,
                                $"Field '{name}' can be made 'readonly'.",
                                variable.Identifier.SpanStart,
                                variable.Identifier.Span.Length,
                                SdkSeverity.Info,
                                false);
                        }
                    }

                    if (!readIdentifiers.Contains(name) && !isConst)
                    {
                        add(UnusedMemberId,
                            $"Private field '{name}' is never used.",
                            variable.Identifier.SpanStart,
                            variable.Identifier.Span.Length,
                            SdkSeverity.Info,
                            true);
                    }
                }
            }
        }
    }

    private static void CheckMethodCleanliness(
        MethodDeclarationSyntax method,
        SemanticModel? semanticModel,
        Action<string, string, int, int, SdkSeverity, bool> add,
        CancellationToken cancellationToken)
    {
        CheckPascalCaseNaming(method.Identifier, "Method", add);

        // async void check (NS0017) — skip standard event handlers `(object? sender, ...EventArgs e)`.
        var isAsync = method.Modifiers.Any(SyntaxKind.AsyncKeyword);
        var returnsVoid = method.ReturnType is PredefinedTypeSyntax pt && pt.Keyword.IsKind(SyntaxKind.VoidKeyword);
        if (isAsync && returnsVoid && !LooksLikeEventHandler(method))
        {
            add(AsyncVoidId,
                "Avoid 'async void' methods except for event handlers; prefer 'async Task'.",
                method.ReturnType.SpanStart,
                method.ReturnType.Span.Length,
                SdkSeverity.Warning,
                false);
        }

        // Async suffix check (NS0012).
        if (isAsync && !returnsVoid && !method.Identifier.Text.EndsWith("Async", StringComparison.Ordinal))
        {
            add(NamingConventionId,
                $"Async method '{method.Identifier.Text}' should end with 'Async'.",
                method.Identifier.SpanStart,
                method.Identifier.Span.Length,
                SdkSeverity.Info,
                false);
        }

        // Long method check (> 60 lines) and parameter count (> 6) (NS0021).
        var lineSpan = method.GetLocation().GetLineSpan();
        var lineCount = lineSpan.EndLinePosition.Line - lineSpan.StartLinePosition.Line + 1;
        if (lineCount > 60)
        {
            add(ComplexityHintId,
                $"Method '{method.Identifier.Text}' is {lineCount} lines long; consider extracting methods.",
                method.Identifier.SpanStart,
                method.Identifier.Span.Length,
                SdkSeverity.Info,
                false);
        }

        if (method.ParameterList.Parameters.Count > 6)
        {
            add(ComplexityHintId,
                $"Method '{method.Identifier.Text}' has {method.ParameterList.Parameters.Count} parameters; consider introducing a parameter object.",
                method.Identifier.SpanStart,
                method.Identifier.Span.Length,
                SdkSeverity.Info,
                false);
        }
    }

    private static bool LooksLikeEventHandler(MethodDeclarationSyntax method)
    {
        if (method.ParameterList.Parameters.Count != 2)
        {
            return false;
        }

        var secondType = method.ParameterList.Parameters[1].Type?.ToString() ?? string.Empty;
        return secondType.EndsWith("EventArgs", StringComparison.Ordinal);
    }

    private static void CheckTypeNaming(
        BaseTypeDeclarationSyntax typeDecl,
        Action<string, string, int, int, SdkSeverity, bool> add)
    {
        var name = typeDecl.Identifier.Text;
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        if (typeDecl is InterfaceDeclarationSyntax &&
            (name.Length < 2 || name[0] != 'I' || !char.IsUpper(name[1])))
        {
            add(NamingConventionId,
                $"Interface '{name}' should start with 'I' (e.g. 'I{ToPascalCase(name)}').",
                typeDecl.Identifier.SpanStart,
                typeDecl.Identifier.Span.Length,
                SdkSeverity.Warning,
                false);
            return;
        }

        CheckPascalCaseNaming(typeDecl.Identifier, "Type", add);
    }

    private static void CheckPascalCaseNaming(
        SyntaxToken identifier,
        string kind,
        Action<string, string, int, int, SdkSeverity, bool> add)
    {
        var name = identifier.Text;
        if (string.IsNullOrEmpty(name) || char.IsUpper(name[0]) || name[0] == '_')
        {
            return;
        }

        add(NamingConventionId,
            $"{kind} '{name}' should use PascalCase (e.g. '{ToPascalCase(name)}').",
            identifier.SpanStart,
            identifier.Span.Length,
            SdkSeverity.Info,
            false);
    }

    private static void CheckStringFormat(
        InvocationExpressionSyntax inv,
        Action<string, string, int, int, SdkSeverity, bool> add)
    {
        if (inv.Expression is MemberAccessExpressionSyntax ma &&
            ma.Name.Identifier.Text == "Format" &&
            IsStringTypeExpression(ma.Expression) &&
            inv.ArgumentList.Arguments.Count >= 2 &&
            inv.ArgumentList.Arguments[0].Expression is LiteralExpressionSyntax lit &&
            lit.IsKind(SyntaxKind.StringLiteralExpression))
        {
            add(UseInterpolationId,
                "Convert 'string.Format' to string interpolation.",
                inv.SpanStart,
                Math.Min(inv.Span.Length, ma.Span.End - inv.SpanStart),
                SdkSeverity.Info,
                false);
        }
    }

    private static bool IsStringTypeExpression(ExpressionSyntax expr) =>
        expr is PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.StringKeyword } ||
        expr is IdentifierNameSyntax { Identifier.Text: "string" or "String" };

    private static void CheckSyncOverAsync(
        InvocationExpressionSyntax inv,
        Action<string, string, int, int, SdkSeverity, bool> add)
    {
        if (inv.Expression is MemberAccessExpressionSyntax ma &&
            ma.Name.Identifier.Text == "Wait" &&
            inv.ArgumentList.Arguments.Count == 0)
        {
            add(SyncOverAsyncId,
                "Avoid blocking with '.Wait()'; prefer 'await'.",
                ma.Name.SpanStart,
                ma.Name.Span.Length,
                SdkSeverity.Warning,
                false);
        }
    }

    private static void CheckUnusedPrivateMethodsAndParameters(
        SyntaxNode root,
        SemanticModel semanticModel,
        Action<string, string, int, int, SdkSeverity, bool> add,
        CancellationToken cancellationToken)
    {
        foreach (var typeDecl in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            var identifiers = typeDecl.DescendantNodes()
                .OfType<IdentifierNameSyntax>()
                .Select(i => i.Identifier.Text)
                .ToHashSet(StringComparer.Ordinal);

            foreach (var method in typeDecl.Members.OfType<MethodDeclarationSyntax>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var isPrivate = !method.Modifiers.Any(m =>
                    m.IsKind(SyntaxKind.PublicKeyword) ||
                    m.IsKind(SyntaxKind.ProtectedKeyword) ||
                    m.IsKind(SyntaxKind.InternalKeyword));
                var name = method.Identifier.Text;

                if (isPrivate && !identifiers.Contains(name) &&
                    !method.Modifiers.Any(SyntaxKind.OverrideKeyword) &&
                    !LooksLikeEventHandler(method))
                {
                    add(UnusedMethodId,
                        $"Private method '{name}' is never called in this type.",
                        method.Identifier.SpanStart,
                        method.Identifier.Span.Length,
                        SdkSeverity.Info,
                        true);
                }

                // Skip unused parameter check on overrides, virtual/abstract, interface implementations, or event handlers.
                if (method.Body is null && method.ExpressionBody is null)
                {
                    continue;
                }

                if (method.Modifiers.Any(m => m.IsKind(SyntaxKind.OverrideKeyword) || m.IsKind(SyntaxKind.VirtualKeyword) || m.IsKind(SyntaxKind.AbstractKeyword)) ||
                    LooksLikeEventHandler(method))
                {
                    continue;
                }

                var bodyNode = (SyntaxNode?)method.Body ?? method.ExpressionBody!;
                var bodyIds = bodyNode.DescendantNodes()
                    .OfType<IdentifierNameSyntax>()
                    .Select(i => i.Identifier.Text)
                    .ToHashSet(StringComparer.Ordinal);

                foreach (var param in method.ParameterList.Parameters)
                {
                    var pName = param.Identifier.Text;
                    if (pName != "_" && !bodyIds.Contains(pName))
                    {
                        add(UnusedParameterId,
                            $"Parameter '{pName}' is never used.",
                            param.Identifier.SpanStart,
                            param.Identifier.Span.Length,
                            SdkSeverity.Info,
                            true);
                    }
                }
            }
        }
    }

    private static void CheckLinqSimplification(
        InvocationExpressionSyntax inv,
        Action<string, string, int, int, SdkSeverity, bool> add)
    {
        if (inv.Expression is not MemberAccessExpressionSyntax ma)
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
            add(LinqSimplificationId,
                $"Simplify '.Where(...).{ma.Name.Identifier.Text}()' to '.{ma.Name.Identifier.Text}(...)'.",
                innerMa.Name.SpanStart,
                inv.Span.End - innerMa.Name.SpanStart,
                SdkSeverity.Info,
                false);
        }

        // `.Count() > 0` / `.Count() == 0` -> `.Any()` / `!.Any()`
        if (ma.Name.Identifier.Text == "Count" &&
            inv.ArgumentList.Arguments.Count == 0 &&
            inv.Parent is BinaryExpressionSyntax bin &&
            (bin.IsKind(SyntaxKind.GreaterThanExpression) || bin.IsKind(SyntaxKind.EqualsExpression) || bin.IsKind(SyntaxKind.NotEqualsExpression)) &&
            bin.Right is LiteralExpressionSyntax { Token.ValueText: "0" })
        {
            add(LinqSimplificationId,
                "Prefer '.Any()' over comparing '.Count()' with 0.",
                bin.SpanStart,
                bin.Span.Length,
                SdkSeverity.Info,
                false);
        }
    }

    private static void CheckStringConcat(
        BinaryExpressionSyntax bin,
        Action<string, string, int, int, SdkSeverity, bool> add)
    {
        // Only report on the outermost `+` in a chain.
        if (bin.Parent is BinaryExpressionSyntax parentBin && parentBin.IsKind(SyntaxKind.AddExpression))
        {
            return;
        }

        var parts = FlattenConcat(bin);
        var hasStringLiteral = parts.Any(p => p is LiteralExpressionSyntax l && l.IsKind(SyntaxKind.StringLiteralExpression));
        var hasNonLiteral = parts.Any(p => p is not LiteralExpressionSyntax);
        if (hasStringLiteral && hasNonLiteral && parts.Count >= 2)
        {
            add(StringConcatInterpolationId,
                "Convert string concatenation to string interpolation.",
                bin.SpanStart,
                bin.Span.Length,
                SdkSeverity.Info,
                false);
        }
    }

    private static List<ExpressionSyntax> FlattenConcat(ExpressionSyntax expr)
    {
        var result = new List<ExpressionSyntax>();
        if (expr is BinaryExpressionSyntax bin && bin.IsKind(SyntaxKind.AddExpression))
        {
            result.AddRange(FlattenConcat(bin.Left));
            result.AddRange(FlattenConcat(bin.Right));
        }
        else
        {
            result.Add(expr);
        }

        return result;
    }

    private static void CheckTargetTypedNew(
        VariableDeclarationSyntax varDecl,
        Action<string, string, int, int, SdkSeverity, bool> add)
    {
        var initializer = varDecl.Variables[0].Initializer?.Value;
        if (initializer is ObjectCreationExpressionSyntax objCreate &&
            objCreate.Initializer is null &&
            string.Equals(varDecl.Type.ToString().Trim(), objCreate.Type.ToString().Trim(), StringComparison.Ordinal))
        {
            add(TargetTypedNewId,
                "Use target-typed 'new()'.",
                objCreate.SpanStart,
                objCreate.Span.Length,
                SdkSeverity.Info,
                false);
        }
    }

    private static bool EndsWithTerminatingStatement(StatementSyntax stmt)
    {
        if (stmt is ReturnStatementSyntax or ThrowStatementSyntax or BreakStatementSyntax or ContinueStatementSyntax)
        {
            return true;
        }

        return stmt is BlockSyntax block &&
               block.Statements.Count > 0 &&
               block.Statements[^1] is ReturnStatementSyntax or ThrowStatementSyntax or BreakStatementSyntax or ContinueStatementSyntax;
    }

    private static bool IsTaskType(ITypeSymbol? type)
    {
        if (type is null)
        {
            return false;
        }

        var ns = type.ContainingNamespace?.ToDisplayString();
        return ns == "System.Threading.Tasks" && type.Name is "Task" or "ValueTask";
    }

    public static string ToPascalCase(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return name;
        }

        var trimmed = name.TrimStart('_');
        return trimmed.Length == 0 ? name : char.ToUpperInvariant(trimmed[0]) + trimmed[1..];
    }

    public static string ToCamelCase(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return name;
        }

        var trimmed = name.TrimStart('_');
        return trimmed.Length == 0 ? name : char.ToLowerInvariant(trimmed[0]) + trimmed[1..];
    }
}
