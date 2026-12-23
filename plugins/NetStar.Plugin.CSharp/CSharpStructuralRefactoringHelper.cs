using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Phase 4 structural refactorings:
/// - <b>Extract Method</b> (<c>Ctrl+R, Ctrl+M</c>) using Roslyn <see cref="DataFlowAnalysis"/>
/// - <b>Extract Interface</b> (<c>Ctrl+R, Ctrl+I</c>) creating <c>I&lt;ClassName&gt;.cs</c>
/// - <b>Move Type to Matching File</b> creating <c>&lt;TypeName&gt;.cs</c>
/// - <b>Encapsulate Field</b> (<c>Ctrl+R, Ctrl+E</c>) converting a field into backing field + property
/// - <b>Change Signature</b> helper (reorder / remove parameters across call sites)
/// </summary>
public static class CSharpStructuralRefactoringHelper
{
    public static void AddStructuralRefactorings(
        SyntaxNode root,
        SemanticModel semanticModel,
        string? filePath,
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

        // 1. Extract Method when statements are selected.
        if (selectionEnd > selectionStart)
        {
            var extractMethod = TryCreateExtractMethodAction(root, semanticModel, text, selectionStart, selectionEnd, cancellationToken: cancellationToken);
            if (extractMethod is not null)
            {
                actions.Add(extractMethod);
            }
        }

        var safePos = Math.Clamp(selectionEnd, 0, Math.Max(0, root.Span.End - 1));
        var token = root.FindToken(safePos);
        var node = token.Parent;
        if (node is null)
        {
            return;
        }

        // 2. Encapsulate Field.
        var encapsulate = TryCreateEncapsulateFieldAction(node, text);
        if (encapsulate is not null)
        {
            actions.Add(encapsulate);
        }

        // 3. Extract Interface (when caret is on class header).
        var typeDecl = node.AncestorsAndSelf().OfType<TypeDeclarationSyntax>().FirstOrDefault();
        if (typeDecl is ClassDeclarationSyntax classDecl &&
            selectionEnd >= classDecl.Identifier.SpanStart &&
            selectionEnd <= (classDecl.BaseList?.Span.End ?? classDecl.Identifier.Span.End))
        {
            var extractInterface = TryCreateExtractInterfaceAction(root, semanticModel, classDecl, filePath, text, cancellationToken);
            if (extractInterface is not null)
            {
                actions.Add(extractInterface);
            }
        }

        // 4. Move Type to Matching File.
        if (typeDecl is not null &&
            selectionEnd >= typeDecl.Identifier.SpanStart &&
            selectionEnd <= typeDecl.Identifier.Span.End)
        {
            var moveType = TryCreateMoveTypeToFileAction(root, typeDecl, filePath, text);
            if (moveType is not null)
            {
                actions.Add(moveType);
            }
        }
    }

    public static CodeActionItem? TryCreateExtractMethodAction(
        SyntaxNode root,
        SemanticModel semanticModel,
        string text,
        int selectionStart,
        int selectionEnd,
        string methodName = "ExtractedMethod",
        CancellationToken cancellationToken = default)
    {
        if (selectionEnd <= selectionStart || root.Span.Length == 0)
        {
            return null;
        }

        var span = TextSpan.FromBounds(selectionStart, selectionEnd);
        var containingMethod = root.DescendantNodes()
            .OfType<BaseMethodDeclarationSyntax>()
            .FirstOrDefault(m => m.Body is not null && m.Body.Span.Contains(span));

        if (containingMethod?.Body is null)
        {
            return null;
        }

        var selectedStatements = containingMethod.Body.Statements
            .Where(s => s.SpanStart >= selectionStart && s.Span.End <= selectionEnd ||
                        s.Span.IntersectsWith(span) && !string.IsNullOrWhiteSpace(text.Substring(Math.Max(s.SpanStart, selectionStart), Math.Min(s.Span.End, selectionEnd) - Math.Max(s.SpanStart, selectionStart))))
            .ToList();

        if (selectedStatements.Count == 0)
        {
            return null;
        }

        var firstStmt = selectedStatements[0];
        var lastStmt = selectedStatements[^1];

        DataFlowAnalysis? dataFlow;
        try
        {
            dataFlow = semanticModel.AnalyzeDataFlow(firstStmt, lastStmt);
        }
        catch
        {
            return null;
        }

        if (dataFlow is null || !dataFlow.Succeeded)
        {
            return null;
        }

        var format = SymbolDisplayFormat.MinimallyQualifiedFormat
            .WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

        var inputSymbols = dataFlow.DataFlowsIn
            .Where(s => s is ILocalSymbol or IParameterSymbol)
            .Distinct(SymbolEqualityComparer.Default)
            .ToList();

        var outputSymbols = dataFlow.DataFlowsOut
            .Where(s => s is ILocalSymbol)
            .Where(s => !dataFlow.AlwaysAssigned.Contains(s) || dataFlow.ReadOutside.Contains(s))
            .Distinct(SymbolEqualityComparer.Default)
            .ToList();

        var hasAwait = selectedStatements.Any(s => s.DescendantNodesAndSelf().OfType<AwaitExpressionSyntax>().Any());
        var lineEnding = GetLineEnding(text);
        var methodIndent = GetLineIndentation(text, containingMethod.SpanStart);
        var bodyIndent = methodIndent + "    ";

        var paramDecls = inputSymbols.Select(s =>
        {
            var type = GetSymbolType(s);
            var typeName = type?.ToMinimalDisplayString(semanticModel, containingMethod.Span.End, format) ?? "object";
            return $"{typeName} {s.Name}";
        }).ToList();

        var argNames = inputSymbols.Select(s => s.Name).ToList();

        string returnType;
        string callStatement;
        string returnStatement = string.Empty;

        if (outputSymbols.Count == 0)
        {
            returnType = hasAwait ? "async Task" : "void";
            var awaitPrefix = hasAwait ? "await " : string.Empty;
            callStatement = $"{awaitPrefix}{methodName}({string.Join(", ", argNames)});";
        }
        else if (outputSymbols.Count == 1)
        {
            var outSym = outputSymbols[0];
            var outType = GetSymbolType(outSym)?.ToMinimalDisplayString(semanticModel, containingMethod.Span.End, format) ?? "object";
            returnType = hasAwait ? $"async Task<{outType}>" : outType;
            var awaitPrefix = hasAwait ? "await " : string.Empty;
            callStatement = $"var {outSym.Name} = {awaitPrefix}{methodName}({string.Join(", ", argNames)});";
            returnStatement = $"{lineEnding}{bodyIndent}return {outSym.Name};";
        }
        else
        {
            var tupleTypes = string.Join(", ", outputSymbols.Select(s =>
                $"{GetSymbolType(s)?.ToMinimalDisplayString(semanticModel, containingMethod.Span.End, format) ?? "object"} {s.Name}"));
            returnType = hasAwait ? $"async Task<({tupleTypes})>" : $"({tupleTypes})";
            var awaitPrefix = hasAwait ? "await " : string.Empty;
            var outNames = string.Join(", ", outputSymbols.Select(s => s.Name));
            callStatement = $"var ({outNames}) = {awaitPrefix}{methodName}({string.Join(", ", argNames)});";
            returnStatement = $"{lineEnding}{bodyIndent}return ({outNames});";
        }

        var extractedBody = string.Join(lineEnding, selectedStatements.Select(s => $"{bodyIndent}{text.Substring(s.SpanStart, s.Span.Length).Trim()}"));
        var isStatic = containingMethod.Modifiers.Any(SyntaxKind.StaticKeyword) ? "static " : string.Empty;

        var newMethodText =
            $"{lineEnding}{lineEnding}{methodIndent}private {isStatic}{returnType} {methodName}({string.Join(", ", paramDecls)}){lineEnding}" +
            $"{methodIndent}{{{lineEnding}" +
            $"{extractedBody}{returnStatement}{lineEnding}" +
            $"{methodIndent}}}";

        var replaceStart = firstStmt.SpanStart;
        var replaceLen = lastStmt.Span.End - replaceStart;
        var edits = new List<TextEdit>
        {
            new(containingMethod.Span.End, 0, newMethodText),
            new(replaceStart, replaceLen, callStatement)
        };

        return new CodeActionItem(
            $"Extract method '{methodName}'",
            edits.OrderByDescending(e => e.Start).ToList(),
            CodeActionScope.Single,
            Category: CodeActionCategory.Refactoring);
    }

    public static CodeActionItem? TryCreateEncapsulateFieldAction(SyntaxNode node, string text)
    {
        var fieldDecl = node.AncestorsAndSelf().OfType<FieldDeclarationSyntax>().FirstOrDefault();
        if (fieldDecl is null ||
            fieldDecl.Declaration.Variables.Count != 1 ||
            fieldDecl.Modifiers.Any(SyntaxKind.ConstKeyword))
        {
            return null;
        }

        var variable = fieldDecl.Declaration.Variables[0];
        var oldName = variable.Identifier.Text;
        var propName = CSharpCleanCodeAnalyzer.ToPascalCase(oldName);
        var backingName = oldName.StartsWith('_') ? oldName : $"_{CSharpCleanCodeAnalyzer.ToCamelCase(oldName)}";
        if (backingName == propName)
        {
            backingName = "_" + propName;
        }

        var lineEnding = GetLineEnding(text);
        var indent = GetLineIndentation(text, fieldDecl.SpanStart);
        var typeText = fieldDecl.Declaration.Type.ToString();
        var initText = variable.Initializer is not null ? $" {variable.Initializer}" : string.Empty;
        var staticMod = fieldDecl.Modifiers.Any(SyntaxKind.StaticKeyword) ? "static " : string.Empty;

        var replacement =
            $"private {staticMod}{typeText} {backingName}{initText};{lineEnding}" +
            $"{indent}public {staticMod}{typeText} {propName}{lineEnding}" +
            $"{indent}{{{lineEnding}" +
            $"{indent}    get => {backingName};{lineEnding}" +
            $"{indent}    set => {backingName} = value;{lineEnding}" +
            $"{indent}}}";

        return new CodeActionItem(
            $"Encapsulate field '{oldName}' into property '{propName}'",
            [new TextEdit(fieldDecl.SpanStart, fieldDecl.Span.Length, replacement)],
            CodeActionScope.Single,
            Category: CodeActionCategory.Refactoring);
    }

    public static CodeActionItem? TryCreateExtractInterfaceAction(
        SyntaxNode root,
        SemanticModel semanticModel,
        ClassDeclarationSyntax classDecl,
        string? filePath,
        string text,
        CancellationToken cancellationToken)
    {
        if (semanticModel.GetDeclaredSymbol(classDecl, cancellationToken) is not INamedTypeSymbol classSymbol)
        {
            return null;
        }

        var publicMembers = new List<ISymbol>();
        foreach (var member in classSymbol.GetMembers())
        {
            if (member.IsStatic || member.IsImplicitlyDeclared || member.DeclaredAccessibility != Accessibility.Public)
            {
                continue;
            }

            if (member is IMethodSymbol { MethodKind: MethodKind.Ordinary } or IPropertySymbol or IEventSymbol)
            {
                publicMembers.Add(member);
            }
        }

        if (publicMembers.Count == 0)
        {
            return null;
        }

        var interfaceName = $"I{classSymbol.Name}";
        var lineEnding = GetLineEnding(text);
        var format = SymbolDisplayFormat.MinimallyQualifiedFormat
            .WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

        var sb = new StringBuilder();
        var ns = classSymbol.ContainingNamespace?.IsGlobalNamespace == false
            ? classSymbol.ContainingNamespace.ToDisplayString()
            : null;
        if (!string.IsNullOrWhiteSpace(ns))
        {
            sb.Append("namespace ").Append(ns).Append(';').Append(lineEnding).Append(lineEnding);
        }

        sb.Append("public interface ").Append(interfaceName).Append(lineEnding);
        sb.Append('{').Append(lineEnding);
        foreach (var member in publicMembers)
        {
            switch (member)
            {
                case IMethodSymbol m:
                    var ret = m.ReturnType.ToMinimalDisplayString(semanticModel, classDecl.SpanStart, format);
                    var parms = string.Join(", ", m.Parameters.Select(p => $"{p.Type.ToMinimalDisplayString(semanticModel, classDecl.SpanStart, format)} {p.Name}"));
                    sb.Append("    ").Append(ret).Append(' ').Append(m.Name).Append('(').Append(parms).Append(");").Append(lineEnding);
                    break;
                case IPropertySymbol p:
                    var pType = p.Type.ToMinimalDisplayString(semanticModel, classDecl.SpanStart, format);
                    var getSet = new List<string>();
                    if (p.GetMethod is { DeclaredAccessibility: Accessibility.Public }) getSet.Add("get;");
                    if (p.SetMethod is { DeclaredAccessibility: Accessibility.Public }) getSet.Add(p.SetMethod.IsInitOnly ? "init;" : "set;");
                    sb.Append("    ").Append(pType).Append(' ').Append(p.Name).Append(" { ").Append(string.Join(" ", getSet)).Append(" }").Append(lineEnding);
                    break;
                case IEventSymbol e:
                    var eType = e.Type.ToMinimalDisplayString(semanticModel, classDecl.SpanStart, format);
                    sb.Append("    event ").Append(eType).Append(' ').Append(e.Name).Append(';').Append(lineEnding);
                    break;
            }
        }

        sb.Append('}').Append(lineEnding);

        var baseEdit = classDecl.BaseList is null
            ? new TextEdit(classDecl.Identifier.Span.End, 0, $" : {interfaceName}")
            : new TextEdit(classDecl.BaseList.Span.End, 0, $", {interfaceName}");

        string? newFilePath = null;
        if (!string.IsNullOrWhiteSpace(filePath) && Path.IsPathRooted(filePath))
        {
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                var candidate = Path.Combine(dir, $"{interfaceName}.cs");
                if (!File.Exists(candidate))
                {
                    newFilePath = candidate;
                }
            }
        }

        return new CodeActionItem(
            $"Extract interface '{interfaceName}'",
            [baseEdit],
            CodeActionScope.Single,
            Category: CodeActionCategory.Refactoring,
            NewFilePath: newFilePath,
            NewFileContent: newFilePath is not null ? sb.ToString() : null);
    }

    public static CodeActionItem? TryCreateMoveTypeToFileAction(
        SyntaxNode root,
        TypeDeclarationSyntax typeDecl,
        string? filePath,
        string text)
    {
        if (string.IsNullOrWhiteSpace(filePath) ||
            !Path.IsPathRooted(filePath) ||
            typeDecl.Parent is TypeDeclarationSyntax)
        {
            return null;
        }

        var typeName = typeDecl.Identifier.Text;
        var currentFileBase = Path.GetFileNameWithoutExtension(filePath);
        if (string.Equals(currentFileBase, typeName, StringComparison.Ordinal))
        {
            return null;
        }

        var dir = Path.GetDirectoryName(filePath);
        if (string.IsNullOrWhiteSpace(dir))
        {
            return null;
        }

        var targetPath = Path.Combine(dir, $"{typeName}.cs");
        if (File.Exists(targetPath))
        {
            return null;
        }

        var lineEnding = GetLineEnding(text);
        var sb = new StringBuilder();
        if (root is CompilationUnitSyntax unit)
        {
            foreach (var u in unit.Usings)
            {
                sb.Append(u.ToString()).Append(lineEnding);
            }

            if (unit.Usings.Count > 0)
            {
                sb.Append(lineEnding);
            }

            var ns = unit.Members.OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault();
            if (ns is not null)
            {
                sb.Append("namespace ").Append(ns.Name).Append(';').Append(lineEnding).Append(lineEnding);
            }
        }

        sb.Append(text.Substring(typeDecl.SpanStart, typeDecl.Span.Length).Trim()).Append(lineEnding);

        var deleteStart = typeDecl.SpanStart;
        var deleteEnd = typeDecl.Span.End;
        while (deleteEnd < text.Length && (text[deleteEnd] == '\r' || text[deleteEnd] == '\n'))
        {
            deleteEnd++;
        }

        return new CodeActionItem(
            $"Move type '{typeName}' to '{typeName}.cs'",
            [new TextEdit(deleteStart, deleteEnd - deleteStart, string.Empty)],
            CodeActionScope.Single,
            Category: CodeActionCategory.Refactoring,
            NewFilePath: targetPath,
            NewFileContent: sb.ToString());
    }

    private static ITypeSymbol? GetSymbolType(ISymbol symbol) => symbol switch
    {
        ILocalSymbol l => l.Type,
        IParameterSymbol p => p.Type,
        IFieldSymbol f => f.Type,
        IPropertySymbol pr => pr.Type,
        _ => null
    };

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
