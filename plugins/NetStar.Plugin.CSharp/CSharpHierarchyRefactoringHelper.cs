using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Hierarchy refactorings:
/// - <b>Extract Base Class</b> (creates <c>&lt;ClassName&gt;Base.cs</c> and updates class base list)
/// - <b>Pull Member Up</b> (moves a member into the direct base class when declared in the same file)
/// </summary>
public static class CSharpHierarchyRefactoringHelper
{
    public static void AddHierarchyRefactorings(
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

        var lineEnding = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        // 1. Extract Base Class (caret on class header).
        var classDecl = node.AncestorsAndSelf().OfType<ClassDeclarationSyntax>().FirstOrDefault();
        if (classDecl is not null &&
            position >= classDecl.Identifier.SpanStart &&
            position <= (classDecl.BaseList?.Span.End ?? classDecl.Identifier.Span.End))
        {
            TryAddExtractBaseClassAction(classDecl, semanticModel, filePath, lineEnding, actions, cancellationToken);
        }

        // 2. Pull Member Up (caret on method/property inside a derived class whose base class is in the same file).
        var member = node.AncestorsAndSelf().FirstOrDefault(n => n is MethodDeclarationSyntax or PropertyDeclarationSyntax);
        if (member is MemberDeclarationSyntax memberDecl &&
            memberDecl.Parent is ClassDeclarationSyntax derivedClass &&
            derivedClass.BaseList is not null &&
            derivedClass.BaseList.Types.Count > 0)
        {
            TryAddPullMemberUpAction(root, derivedClass, memberDecl, filePath, text, lineEnding, actions);
        }
    }

    private static void TryAddExtractBaseClassAction(
        ClassDeclarationSyntax classDecl,
        SemanticModel semanticModel,
        string? filePath,
        string lineEnding,
        List<CodeActionItem> actions,
        CancellationToken cancellationToken)
    {
        if (classDecl.BaseList is { Types.Count: > 0 })
        {
            return;
        }

        if (semanticModel.GetDeclaredSymbol(classDecl, cancellationToken) is not INamedTypeSymbol classSymbol)
        {
            return;
        }

        var baseName = $"{classSymbol.Name}Base";
        var ns = classSymbol.ContainingNamespace?.IsGlobalNamespace == false
            ? classSymbol.ContainingNamespace.ToDisplayString()
            : null;

        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(ns))
        {
            sb.Append("namespace ").Append(ns).Append(';').Append(lineEnding).Append(lineEnding);
        }

        sb.Append("public abstract class ").Append(baseName).Append(lineEnding);
        sb.Append('{').Append(lineEnding).Append('}').Append(lineEnding);

        string? newFilePath = null;
        if (!string.IsNullOrWhiteSpace(filePath) && Path.IsPathRooted(filePath))
        {
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                var candidate = Path.Combine(dir, $"{baseName}.cs");
                if (!File.Exists(candidate))
                {
                    newFilePath = candidate;
                }
            }
        }

        actions.Add(new CodeActionItem(
            $"Extract base class '{baseName}'",
            [new TextEdit(classDecl.Identifier.Span.End, 0, $" : {baseName}")],
            CodeActionScope.Single,
            Category: CodeActionCategory.Refactoring,
            NewFilePath: newFilePath,
            NewFileContent: newFilePath is not null ? sb.ToString() : null));
    }

    private static void TryAddPullMemberUpAction(
        SyntaxNode root,
        ClassDeclarationSyntax derivedClass,
        MemberDeclarationSyntax member,
        string? filePath,
        string text,
        string lineEnding,
        List<CodeActionItem> actions)
    {
        var baseTypeName = derivedClass.BaseList!.Types[0].Type.ToString();
        var memberName = member switch
        {
            MethodDeclarationSyntax m => m.Identifier.Text,
            PropertyDeclarationSyntax p => p.Identifier.Text,
            _ => null
        };
        if (string.IsNullOrWhiteSpace(memberName))
        {
            return;
        }

        var memberText = text.Substring(member.SpanStart, member.Span.Length);
        var deleteStart = member.SpanStart;
        var deleteEnd = member.Span.End;
        while (deleteEnd < text.Length && (text[deleteEnd] == '\r' || text[deleteEnd] == '\n'))
        {
            deleteEnd++;
        }

        while (deleteStart > 0 && (text[deleteStart - 1] == ' ' || text[deleteStart - 1] == '\t'))
        {
            deleteStart--;
        }

        var baseClass = root.DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .FirstOrDefault(c => c.Identifier.Text == baseTypeName);

        if (baseClass is not null)
        {
            var baseIndent = GetLineIndentation(text, baseClass.SpanStart);
            var insertText = $"{lineEnding}{baseIndent}    {memberText.Trim()}{lineEnding}{baseIndent}";
            var edits = new List<TextEdit>
            {
                new(baseClass.CloseBraceToken.SpanStart, 0, insertText),
                new(deleteStart, deleteEnd - deleteStart, string.Empty)
            }.OrderByDescending(e => e.Start).ToList();

            actions.Add(new CodeActionItem(
                $"Pull member '{memberName}' up to '{baseTypeName}'",
                edits,
                CodeActionScope.Single,
                Category: CodeActionCategory.Refactoring));
            return;
        }

        // Cross-file Pull Member Up when base class exists in another .cs file in the project.
        var csproj = CSharpNamespaceHelper.FindProjectFile(filePath);
        if (csproj is null)
        {
            return;
        }

        foreach (var candidatePath in CSharpNamespaceHelper.EnumerateProjectCSharpFiles(csproj))
        {
            if (filePath is not null && string.Equals(Path.GetFullPath(candidatePath), Path.GetFullPath(filePath), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string candidateText;
            try
            {
                candidateText = File.ReadAllText(candidatePath);
            }
            catch
            {
                continue;
            }

            if (!candidateText.Contains(baseTypeName, StringComparison.Ordinal))
            {
                continue;
            }

            var candidateRoot = CSharpSyntaxTree.ParseText(candidateText).GetRoot();
            var externalBase = candidateRoot.DescendantNodes()
                .OfType<ClassDeclarationSyntax>()
                .FirstOrDefault(c => c.Identifier.Text == baseTypeName);
            if (externalBase is null)
            {
                continue;
            }

            var extIndent = GetLineIndentation(candidateText, externalBase.SpanStart);
            var extLe = candidateText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var insertText = $"{extLe}{extIndent}    {memberText.Trim()}{extLe}{extIndent}";
            var extraEdits = new List<FileTextEdits>
            {
                new(candidatePath, [new TextEdit(externalBase.CloseBraceToken.SpanStart, 0, insertText)])
            };

            actions.Add(new CodeActionItem(
                $"Pull member '{memberName}' up to '{baseTypeName}'",
                [new TextEdit(deleteStart, deleteEnd - deleteStart, string.Empty)],
                CodeActionScope.Project,
                extraEdits,
                CodeActionCategory.Refactoring));
            return;
        }
    }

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
