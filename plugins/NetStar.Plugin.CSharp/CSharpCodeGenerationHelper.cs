using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Phase 3 code generation actions:
/// - Generate constructor from fields/properties
/// - Create &amp; initialize field/property from constructor parameter
/// - Implement abstract class overrides (throwing <c>NotImplementedException</c>)
/// - Generate <c>Dispose</c> pattern (<c>IDisposable</c>)
/// - Generate <c>ToString</c> / <c>Equals</c> &amp; <c>GetHashCode</c> overrides
/// - Create method stub from unresolved invocation
/// </summary>
public static class CSharpCodeGenerationHelper
{
    public static void AddCodeGenerationActions(
        SyntaxNode root,
        SemanticModel semanticModel,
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

        // 1. Create and initialize field / property from constructor parameter.
        TryAddCreateFieldFromParameterAction(node, semanticModel, text, lineEnding, actions, cancellationToken);

        // 2. Create method stub from unresolved call (`service.DoThing(1, "a")`).
        TryAddCreateMethodStubAction(node, semanticModel, text, lineEnding, actions, cancellationToken);

        // Type-level generators when caret is on a class/struct header.
        var typeDecl = node.AncestorsAndSelf().OfType<TypeDeclarationSyntax>().FirstOrDefault();
        if (typeDecl is null)
        {
            return;
        }

        if (position < typeDecl.Identifier.SpanStart || position > (typeDecl.BaseList?.Span.End ?? typeDecl.Identifier.Span.End))
        {
            return;
        }

        if (semanticModel.GetDeclaredSymbol(typeDecl, cancellationToken) is not INamedTypeSymbol classSymbol ||
            classSymbol.TypeKind is not (TypeKind.Class or TypeKind.Struct))
        {
            return;
        }

        var classIndent = GetLineIndentation(text, typeDecl.SpanStart);
        var memberIndent = classIndent + "    ";
        var bodyIndent = memberIndent + "    ";

        // 3. Generate constructor from uninitialized fields/properties.
        TryAddGenerateConstructorAction(typeDecl, classSymbol, semanticModel, text, lineEnding, classIndent, memberIndent, bodyIndent, actions);

        // 4. Implement abstract class overrides.
        TryAddImplementAbstractClassAction(typeDecl, classSymbol, semanticModel, text, lineEnding, classIndent, memberIndent, bodyIndent, actions);

        // 5. Generate Dispose pattern for IDisposable.
        TryAddGenerateDisposeAction(typeDecl, classSymbol, text, lineEnding, classIndent, memberIndent, bodyIndent, actions);

        // 6. Generate ToString() override.
        TryAddGenerateToStringAction(typeDecl, classSymbol, text, lineEnding, classIndent, memberIndent, bodyIndent, actions);

        // 7. Generate Equals & GetHashCode overrides.
        TryAddGenerateEqualsHashCodeAction(typeDecl, classSymbol, text, lineEnding, classIndent, memberIndent, bodyIndent, actions);
    }

    private static void TryAddCreateFieldFromParameterAction(
        SyntaxNode node,
        SemanticModel semanticModel,
        string text,
        string lineEnding,
        List<CodeActionItem> actions,
        CancellationToken cancellationToken)
    {
        var param = node.AncestorsAndSelf().OfType<ParameterSyntax>().FirstOrDefault();
        if (param?.Parent?.Parent is not ConstructorDeclarationSyntax ctor ||
            ctor.Body is null ||
            ctor.Parent is not TypeDeclarationSyntax typeDecl)
        {
            return;
        }

        var paramName = param.Identifier.Text;
        var fieldName = $"_{CSharpCleanCodeAnalyzer.ToCamelCase(paramName)}";
        var typeText = param.Type?.ToString() ?? "object";

        var alreadyHasField = typeDecl.Members
            .OfType<FieldDeclarationSyntax>()
            .SelectMany(f => f.Declaration.Variables)
            .Any(v => v.Identifier.Text == fieldName);

        if (alreadyHasField)
        {
            return;
        }

        var classIndent = GetLineIndentation(text, typeDecl.SpanStart);
        var memberIndent = classIndent + "    ";
        var bodyIndent = memberIndent + "    ";
        var fieldLine = $"{memberIndent}private readonly {typeText} {fieldName};{lineEnding}";
        var assignLine = $"{lineEnding}{bodyIndent}{fieldName} = {paramName};";

        var edits = new List<TextEdit>
        {
            new(ctor.Body.OpenBraceToken.Span.End, 0, assignLine),
            new(ctor.SpanStart, 0, fieldLine)
        };

        actions.Add(new CodeActionItem(
            $"Create and initialize field '{fieldName}'",
            edits.OrderByDescending(e => e.Start).ToList(),
            CodeActionScope.Single,
            Category: CodeActionCategory.Generate));
    }

    private static void TryAddCreateMethodStubAction(
        SyntaxNode node,
        SemanticModel semanticModel,
        string text,
        string lineEnding,
        List<CodeActionItem> actions,
        CancellationToken cancellationToken)
    {
        var inv = node.AncestorsAndSelf().OfType<InvocationExpressionSyntax>().FirstOrDefault();
        if (inv is null)
        {
            return;
        }

        var symbolInfo = semanticModel.GetSymbolInfo(inv, cancellationToken);
        if (symbolInfo.Symbol is not null)
        {
            return;
        }

        string? methodName = inv.Expression switch
        {
            IdentifierNameSyntax id => id.Identifier.Text,
            _ => null
        };

        if (string.IsNullOrWhiteSpace(methodName))
        {
            return;
        }

        var containingType = inv.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
        if (containingType is null)
        {
            return;
        }

        var classIndent = GetLineIndentation(text, containingType.SpanStart);
        var memberIndent = classIndent + "    ";
        var bodyIndent = memberIndent + "    ";
        var exceptionName = ResolveExceptionName(semanticModel, containingType.CloseBraceToken.SpanStart, "NotImplementedException");

        var paramList = new List<string>();
        var args = inv.ArgumentList.Arguments;
        for (var i = 0; i < args.Count; i++)
        {
            var argType = semanticModel.GetTypeInfo(args[i].Expression, cancellationToken).Type;
            var typeDisplay = argType is null || argType.TypeKind == TypeKind.Error
                ? "object"
                : argType.ToMinimalDisplayString(semanticModel, containingType.CloseBraceToken.SpanStart);
            paramList.Add($"{typeDisplay} arg{i + 1}");
        }

        var stub =
            $"{lineEnding}{memberIndent}private void {methodName}({string.Join(", ", paramList)}){lineEnding}" +
            $"{memberIndent}{{{lineEnding}" +
            $"{bodyIndent}throw new {exceptionName}();{lineEnding}" +
            $"{memberIndent}}}{lineEnding}{classIndent}";

        var edit = BuildInsertBeforeCloseBraceEdit(containingType, text, stub);
        actions.Add(new CodeActionItem(
            $"Generate method '{methodName}'",
            [edit],
            CodeActionScope.Single,
            Category: CodeActionCategory.Generate));
    }

    private static void TryAddGenerateConstructorAction(
        TypeDeclarationSyntax typeDecl,
        INamedTypeSymbol classSymbol,
        SemanticModel semanticModel,
        string text,
        string lineEnding,
        string classIndent,
        string memberIndent,
        string bodyIndent,
        List<CodeActionItem> actions)
    {
        var members = new List<(string Name, string Type, string ParamName)>();
        foreach (var field in typeDecl.Members.OfType<FieldDeclarationSyntax>())
        {
            if (field.Modifiers.Any(SyntaxKind.ConstKeyword) || field.Modifiers.Any(SyntaxKind.StaticKeyword))
            {
                continue;
            }

            var typeText = field.Declaration.Type.ToString();
            foreach (var v in field.Declaration.Variables)
            {
                if (v.Initializer is null)
                {
                    var name = v.Identifier.Text;
                    members.Add((name, typeText, CSharpCleanCodeAnalyzer.ToCamelCase(name)));
                }
            }
        }

        foreach (var prop in typeDecl.Members.OfType<PropertyDeclarationSyntax>())
        {
            if (prop.Modifiers.Any(SyntaxKind.StaticKeyword) ||
                prop.Initializer is not null ||
                prop.ExpressionBody is not null)
            {
                continue;
            }

            var hasSetter = prop.AccessorList?.Accessors.Any(a =>
                a.IsKind(SyntaxKind.SetAccessorDeclaration) || a.IsKind(SyntaxKind.InitAccessorDeclaration)) == true;
            var isAutoGetOnly = prop.AccessorList?.Accessors.Count == 1 &&
                                prop.AccessorList.Accessors[0].IsKind(SyntaxKind.GetAccessorDeclaration) &&
                                prop.AccessorList.Accessors[0].Body is null;

            if (hasSetter || isAutoGetOnly)
            {
                var name = prop.Identifier.Text;
                members.Add((name, prop.Type.ToString(), CSharpCleanCodeAnalyzer.ToCamelCase(name)));
            }
        }

        if (members.Count == 0)
        {
            return;
        }

        var paramsText = string.Join(", ", members.Select(m => $"{m.Type} {m.ParamName}"));
        var assigns = members.Select(m =>
            m.Name == m.ParamName
                ? $"{bodyIndent}this.{m.Name} = {m.ParamName};"
                : $"{bodyIndent}{m.Name} = {m.ParamName};");

        var ctorText =
            $"{lineEnding}{memberIndent}public {classSymbol.Name}({paramsText}){lineEnding}" +
            $"{memberIndent}{{{lineEnding}" +
            $"{string.Join(lineEnding, assigns)}{lineEnding}" +
            $"{memberIndent}}}{lineEnding}{classIndent}";

        var edit = BuildInsertBeforeCloseBraceEdit(typeDecl, text, ctorText);
        actions.Add(new CodeActionItem(
            $"Generate constructor ({members.Count} member(s))",
            [edit],
            CodeActionScope.Single,
            Category: CodeActionCategory.Generate));
    }

    private static void TryAddImplementAbstractClassAction(
        TypeDeclarationSyntax typeDecl,
        INamedTypeSymbol classSymbol,
        SemanticModel semanticModel,
        string text,
        string lineEnding,
        string classIndent,
        string memberIndent,
        string bodyIndent,
        List<CodeActionItem> actions)
    {
        var baseType = classSymbol.BaseType;
        if (baseType is null || !baseType.IsAbstract || baseType.SpecialType == SpecialType.System_Object)
        {
            return;
        }

        var missing = new List<ISymbol>();
        for (var cur = baseType; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType)
        {
            foreach (var member in cur.GetMembers())
            {
                if (!member.IsAbstract)
                {
                    continue;
                }

                if (member is IMethodSymbol m && m.MethodKind != MethodKind.Ordinary)
                {
                    continue;
                }

                var overridden = classSymbol.GetMembers(member.Name).Any(cm =>
                    cm.IsOverride &&
                    (SymbolEqualityComparer.Default.Equals(GetOverriddenSymbol(cm), member)));
                if (!overridden && member is IMethodSymbol or IPropertySymbol)
                {
                    missing.Add(member);
                }
            }
        }

        if (missing.Count == 0)
        {
            return;
        }

        var insertPos = typeDecl.CloseBraceToken.SpanStart;
        var exName = ResolveExceptionName(semanticModel, insertPos, "NotImplementedException");
        var format = SymbolDisplayFormat.MinimallyQualifiedFormat
            .WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

        var stubs = new List<string>();
        foreach (var member in missing)
        {
            var access = member.DeclaredAccessibility switch
            {
                Accessibility.Public => "public",
                Accessibility.ProtectedOrInternal => "protected internal",
                Accessibility.Internal => "internal",
                _ => "protected"
            };

            if (member is IMethodSymbol m)
            {
                var ret = m.ReturnType.ToMinimalDisplayString(semanticModel, insertPos, format);
                var parms = string.Join(", ", m.Parameters.Select(p => $"{p.Type.ToMinimalDisplayString(semanticModel, insertPos, format)} {p.Name}"));
                stubs.Add(
                    $"{memberIndent}{access} override {ret} {m.Name}({parms}){lineEnding}" +
                    $"{memberIndent}{{{lineEnding}" +
                    $"{bodyIndent}throw new {exName}();{lineEnding}" +
                    $"{memberIndent}}}");
            }
            else if (member is IPropertySymbol p)
            {
                var propType = p.Type.ToMinimalDisplayString(semanticModel, insertPos, format);
                var accessors = new List<string>();
                if (p.GetMethod is not null)
                {
                    accessors.Add($"{bodyIndent}get => throw new {exName}();");
                }

                if (p.SetMethod is not null)
                {
                    accessors.Add($"{bodyIndent}set => throw new {exName}();");
                }

                stubs.Add(
                    $"{memberIndent}{access} override {propType} {p.Name}{lineEnding}" +
                    $"{memberIndent}{{{lineEnding}" +
                    $"{string.Join(lineEnding, accessors)}{lineEnding}" +
                    $"{memberIndent}}}");
            }
        }

        var content = $"{lineEnding}{string.Join($"{lineEnding}{lineEnding}", stubs)}{lineEnding}{classIndent}";
        var edit = BuildInsertBeforeCloseBraceEdit(typeDecl, text, content);
        actions.Add(new CodeActionItem(
            $"Implement abstract class '{baseType.Name}'",
            [edit],
            CodeActionScope.Single,
            Category: CodeActionCategory.Generate));
    }

    private static void TryAddGenerateDisposeAction(
        TypeDeclarationSyntax typeDecl,
        INamedTypeSymbol classSymbol,
        string text,
        string lineEnding,
        string classIndent,
        string memberIndent,
        string bodyIndent,
        List<CodeActionItem> actions)
    {
        var implementsIDisposable = classSymbol.AllInterfaces.Any(i => i.ToDisplayString() == "System.IDisposable");
        var hasDispose = classSymbol.GetMembers("Dispose").Any(m => m is IMethodSymbol { Parameters.Length: 0 });
        if (!implementsIDisposable || hasDispose)
        {
            return;
        }

        var sb = new StringBuilder();
        sb.Append(lineEnding);
        sb.Append(memberIndent).Append("private bool _disposed;").Append(lineEnding).Append(lineEnding);
        sb.Append(memberIndent).Append("public void Dispose()").Append(lineEnding);
        sb.Append(memberIndent).Append('{').Append(lineEnding);
        sb.Append(bodyIndent).Append("Dispose(disposing: true);").Append(lineEnding);
        sb.Append(bodyIndent).Append("GC.SuppressFinalize(this);").Append(lineEnding);
        sb.Append(memberIndent).Append('}').Append(lineEnding).Append(lineEnding);
        sb.Append(memberIndent).Append("protected virtual void Dispose(bool disposing)").Append(lineEnding);
        sb.Append(memberIndent).Append('{').Append(lineEnding);
        sb.Append(bodyIndent).Append("if (_disposed)").Append(lineEnding);
        sb.Append(bodyIndent).Append('{').Append(lineEnding);
        sb.Append(bodyIndent).Append("    return;").Append(lineEnding);
        sb.Append(bodyIndent).Append('}').Append(lineEnding).Append(lineEnding);
        sb.Append(bodyIndent).Append("if (disposing)").Append(lineEnding);
        sb.Append(bodyIndent).Append('{').Append(lineEnding);
        sb.Append(bodyIndent).Append("    // Dispose managed resources here.").Append(lineEnding);
        sb.Append(bodyIndent).Append('}').Append(lineEnding).Append(lineEnding);
        sb.Append(bodyIndent).Append("_disposed = true;").Append(lineEnding);
        sb.Append(memberIndent).Append('}').Append(lineEnding).Append(classIndent);

        var edit = BuildInsertBeforeCloseBraceEdit(typeDecl, text, sb.ToString());
        actions.Add(new CodeActionItem(
            "Generate Dispose pattern",
            [edit],
            CodeActionScope.Single,
            Category: CodeActionCategory.Generate));
    }

    private static void TryAddGenerateToStringAction(
        TypeDeclarationSyntax typeDecl,
        INamedTypeSymbol classSymbol,
        string text,
        string lineEnding,
        string classIndent,
        string memberIndent,
        string bodyIndent,
        List<CodeActionItem> actions)
    {
        if (classSymbol.GetMembers("ToString").Any(m => m is IMethodSymbol { IsOverride: true, Parameters.Length: 0 }))
        {
            return;
        }

        var propNames = classSymbol.GetMembers()
            .OfType<IPropertySymbol>()
            .Where(p => !p.IsStatic && p.GetMethod is not null && p.DeclaredAccessibility == Accessibility.Public)
            .Select(p => $"{p.Name} = {{{p.Name}}}")
            .ToList();

        var body = propNames.Count > 0
            ? $"return $\"{classSymbol.Name} {{{{ {string.Join(", ", propNames)} }}}}\";"
            : $"return nameof({classSymbol.Name});";

        var code =
            $"{lineEnding}{memberIndent}public override string ToString(){lineEnding}" +
            $"{memberIndent}{{{lineEnding}" +
            $"{bodyIndent}{body}{lineEnding}" +
            $"{memberIndent}}}{lineEnding}{classIndent}";

        var edit = BuildInsertBeforeCloseBraceEdit(typeDecl, text, code);
        actions.Add(new CodeActionItem(
            "Generate 'ToString()' override",
            [edit],
            CodeActionScope.Single,
            Category: CodeActionCategory.Generate));
    }

    private static void TryAddGenerateEqualsHashCodeAction(
        TypeDeclarationSyntax typeDecl,
        INamedTypeSymbol classSymbol,
        string text,
        string lineEnding,
        string classIndent,
        string memberIndent,
        string bodyIndent,
        List<CodeActionItem> actions)
    {
        var hasEquals = classSymbol.GetMembers("Equals").Any(m => m is IMethodSymbol { IsOverride: true, Parameters.Length: 1 });
        var hasHash = classSymbol.GetMembers("GetHashCode").Any(m => m is IMethodSymbol { IsOverride: true, Parameters.Length: 0 });
        if (hasEquals && hasHash)
        {
            return;
        }

        var propNames = classSymbol.GetMembers()
            .OfType<IPropertySymbol>()
            .Where(p => !p.IsStatic && p.GetMethod is not null && p.DeclaredAccessibility == Accessibility.Public)
            .Select(p => p.Name)
            .Take(8)
            .ToList();

        if (propNames.Count == 0)
        {
            return;
        }

        var sb = new StringBuilder();
        if (!hasEquals)
        {
            var comparisons = string.Join(" && ", propNames.Select(p => $"Equals({p}, other.{p})"));
            sb.Append(lineEnding);
            sb.Append(memberIndent).Append("public override bool Equals(object? obj)").Append(lineEnding);
            sb.Append(memberIndent).Append('{').Append(lineEnding);
            sb.Append(bodyIndent).Append($"return obj is {classSymbol.Name} other && {comparisons};").Append(lineEnding);
            sb.Append(memberIndent).Append('}').Append(lineEnding);
        }

        if (!hasHash)
        {
            sb.Append(lineEnding);
            sb.Append(memberIndent).Append("public override int GetHashCode()").Append(lineEnding);
            sb.Append(memberIndent).Append('{').Append(lineEnding);
            sb.Append(bodyIndent).Append($"return HashCode.Combine({string.Join(", ", propNames)});").Append(lineEnding);
            sb.Append(memberIndent).Append('}').Append(lineEnding);
        }

        sb.Append(classIndent);
        var edit = BuildInsertBeforeCloseBraceEdit(typeDecl, text, sb.ToString());
        actions.Add(new CodeActionItem(
            "Generate 'Equals' and 'GetHashCode'",
            [edit],
            CodeActionScope.Single,
            Category: CodeActionCategory.Generate));
    }

    private static ISymbol? GetOverriddenSymbol(ISymbol member) => member switch
    {
        IMethodSymbol m => m.OverriddenMethod,
        IPropertySymbol p => p.OverriddenProperty,
        IEventSymbol e => e.OverriddenEvent,
        _ => null
    };

    private static TextEdit BuildInsertBeforeCloseBraceEdit(TypeDeclarationSyntax typeDecl, string text, string content)
    {
        var openBraceEnd = typeDecl.OpenBraceToken.Span.End;
        var closeBraceStart = typeDecl.CloseBraceToken.SpanStart;
        var editStart = closeBraceStart;
        while (editStart > openBraceEnd && (text[editStart - 1] == ' ' || text[editStart - 1] == '\t'))
        {
            editStart--;
        }

        return new TextEdit(editStart, closeBraceStart - editStart, content);
    }

    private static string ResolveExceptionName(SemanticModel semanticModel, int position, string name)
    {
        var symbols = semanticModel.LookupNamespacesAndTypes(position, name: name);
        foreach (var sym in symbols)
        {
            if (sym is INamedTypeSymbol type &&
                string.Equals(type.ContainingNamespace?.ToDisplayString(), "System", StringComparison.Ordinal))
            {
                return name;
            }
        }

        return $"System.{name}";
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
