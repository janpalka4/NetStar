using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Extracts top-level and nested types (classes, interfaces, structs, records, enums, delegates)
/// and their members (methods, constructors, properties, events, fields) from a C# document
/// using Roslyn syntax parsing for instant, error-tolerant navigation bar updates.
/// </summary>
public sealed class CSharpDocumentSymbolProvider : IDocumentSymbolProvider
{
    public Task<IReadOnlyList<DocumentSymbolItem>> GetSymbolsAsync(IDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var text = document.GetText();
        var symbols = ExtractSymbols(text, cancellationToken);
        return Task.FromResult<IReadOnlyList<DocumentSymbolItem>>(symbols);
    }

    internal static IReadOnlyList<DocumentSymbolItem> ExtractSymbols(string sourceText, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceText))
        {
            return [];
        }

        var tree = CSharpSyntaxTree.ParseText(sourceText, cancellationToken: cancellationToken);
        var root = tree.GetRoot(cancellationToken);
        var results = new List<DocumentSymbolItem>();

        CollectTypes(root, tree, string.Empty, results, cancellationToken);
        return results;
    }

    private static void CollectTypes(
        SyntaxNode parent,
        SyntaxTree tree,
        string containerPrefix,
        List<DocumentSymbolItem> target,
        CancellationToken cancellationToken)
    {
        foreach (var node in parent.ChildNodes())
        {
            cancellationToken.ThrowIfCancellationRequested();

            switch (node)
            {
                case BaseNamespaceDeclarationSyntax nsDecl:
                    CollectTypes(nsDecl, tree, containerPrefix, target, cancellationToken);
                    break;

                case TypeDeclarationSyntax typeDecl:
                {
                    var kind = typeDecl switch
                    {
                        ClassDeclarationSyntax => DocumentSymbolKind.Class,
                        InterfaceDeclarationSyntax => DocumentSymbolKind.Interface,
                        StructDeclarationSyntax => DocumentSymbolKind.Struct,
                        RecordDeclarationSyntax => DocumentSymbolKind.Record,
                        _ => DocumentSymbolKind.Class
                    };

                    var name = typeDecl.Identifier.ValueText;
                    if (!string.IsNullOrEmpty(name))
                    {
                        var fullDisplay = string.IsNullOrEmpty(containerPrefix) ? name : $"{containerPrefix}.{name}";
                        var members = ExtractMembers(typeDecl, tree);
                        var span = tree.GetLineSpan(typeDecl.Span);
                        target.Add(new DocumentSymbolItem(
                            fullDisplay,
                            kind,
                            span.StartLinePosition.Line + 1,
                            span.StartLinePosition.Character + 1,
                            span.EndLinePosition.Line + 1,
                            typeDecl.Identifier.SpanStart,
                            members));

                        CollectTypes(typeDecl, tree, fullDisplay, target, cancellationToken);
                    }

                    break;
                }

                case EnumDeclarationSyntax enumDecl:
                {
                    var name = enumDecl.Identifier.ValueText;
                    if (!string.IsNullOrEmpty(name))
                    {
                        var fullDisplay = string.IsNullOrEmpty(containerPrefix) ? name : $"{containerPrefix}.{name}";
                        var enumMembers = enumDecl.Members
                            .Select(m =>
                            {
                                var mSpan = tree.GetLineSpan(m.Span);
                                return new DocumentSymbolItem(
                                    m.Identifier.ValueText,
                                    DocumentSymbolKind.Field,
                                    mSpan.StartLinePosition.Line + 1,
                                    mSpan.StartLinePosition.Character + 1,
                                    mSpan.EndLinePosition.Line + 1,
                                    m.Identifier.SpanStart);
                            })
                            .ToList();

                        var span = tree.GetLineSpan(enumDecl.Span);
                        target.Add(new DocumentSymbolItem(
                            fullDisplay,
                            DocumentSymbolKind.Enum,
                            span.StartLinePosition.Line + 1,
                            span.StartLinePosition.Character + 1,
                            span.EndLinePosition.Line + 1,
                            enumDecl.Identifier.SpanStart,
                            enumMembers));
                    }

                    break;
                }

                case DelegateDeclarationSyntax delDecl:
                {
                    var name = delDecl.Identifier.ValueText;
                    if (!string.IsNullOrEmpty(name))
                    {
                        var fullDisplay = string.IsNullOrEmpty(containerPrefix) ? name : $"{containerPrefix}.{name}";
                        var span = tree.GetLineSpan(delDecl.Span);
                        target.Add(new DocumentSymbolItem(
                            fullDisplay,
                            DocumentSymbolKind.Delegate,
                            span.StartLinePosition.Line + 1,
                            span.StartLinePosition.Character + 1,
                            span.EndLinePosition.Line + 1,
                            delDecl.Identifier.SpanStart));
                    }

                    break;
                }
            }
        }
    }

    private static List<DocumentSymbolItem> ExtractMembers(TypeDeclarationSyntax typeDecl, SyntaxTree tree)
    {
        var members = new List<DocumentSymbolItem>();

        foreach (var member in typeDecl.Members)
        {
            switch (member)
            {
                case MethodDeclarationSyntax method:
                {
                    var paramList = FormatParameters(method.ParameterList);
                    var span = tree.GetLineSpan(method.Span);
                    members.Add(new DocumentSymbolItem(
                        $"{method.Identifier.ValueText}({paramList})",
                        DocumentSymbolKind.Method,
                        span.StartLinePosition.Line + 1,
                        span.StartLinePosition.Character + 1,
                        span.EndLinePosition.Line + 1,
                        method.Identifier.SpanStart));
                    break;
                }

                case ConstructorDeclarationSyntax ctor:
                {
                    var paramList = FormatParameters(ctor.ParameterList);
                    var span = tree.GetLineSpan(ctor.Span);
                    members.Add(new DocumentSymbolItem(
                        $"{ctor.Identifier.ValueText}({paramList})",
                        DocumentSymbolKind.Constructor,
                        span.StartLinePosition.Line + 1,
                        span.StartLinePosition.Character + 1,
                        span.EndLinePosition.Line + 1,
                        ctor.Identifier.SpanStart));
                    break;
                }

                case PropertyDeclarationSyntax prop:
                {
                    var span = tree.GetLineSpan(prop.Span);
                    members.Add(new DocumentSymbolItem(
                        prop.Identifier.ValueText,
                        DocumentSymbolKind.Property,
                        span.StartLinePosition.Line + 1,
                        span.StartLinePosition.Character + 1,
                        span.EndLinePosition.Line + 1,
                        prop.Identifier.SpanStart));
                    break;
                }

                case EventDeclarationSyntax ev:
                {
                    var span = tree.GetLineSpan(ev.Span);
                    members.Add(new DocumentSymbolItem(
                        ev.Identifier.ValueText,
                        DocumentSymbolKind.Event,
                        span.StartLinePosition.Line + 1,
                        span.StartLinePosition.Character + 1,
                        span.EndLinePosition.Line + 1,
                        ev.Identifier.SpanStart));
                    break;
                }

                case EventFieldDeclarationSyntax evField:
                {
                    foreach (var v in evField.Declaration.Variables)
                    {
                        var span = tree.GetLineSpan(v.Span);
                        members.Add(new DocumentSymbolItem(
                            v.Identifier.ValueText,
                            DocumentSymbolKind.Event,
                            span.StartLinePosition.Line + 1,
                            span.StartLinePosition.Character + 1,
                            span.EndLinePosition.Line + 1,
                            v.Identifier.SpanStart));
                    }

                    break;
                }

                case FieldDeclarationSyntax field:
                {
                    foreach (var v in field.Declaration.Variables)
                    {
                        var span = tree.GetLineSpan(v.Span);
                        members.Add(new DocumentSymbolItem(
                            v.Identifier.ValueText,
                            DocumentSymbolKind.Field,
                            span.StartLinePosition.Line + 1,
                            span.StartLinePosition.Character + 1,
                            span.EndLinePosition.Line + 1,
                            v.Identifier.SpanStart));
                    }

                    break;
                }
            }
        }

        return members;
    }

    private static string FormatParameters(ParameterListSyntax parameterList)
    {
        if (parameterList.Parameters.Count == 0)
        {
            return string.Empty;
        }

        return string.Join(", ", parameterList.Parameters.Select(p =>
            p.Type is null ? p.Identifier.ValueText : p.Type.ToString()));
    }
}
