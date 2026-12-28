using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Roslyn highlighter (Vrstva 1) napojený na <see cref="CSharpWorkspaceService"/> (<see cref="AdhocWorkspace"/>).
/// Zatímco analýza řešení neběží / není dokončena, zvýrazňuje běžné prvky (klíčová slova, řetězce, čísla, komentáře).
/// Po dokončení analýzy (<see cref="EnableSemanticClassification"/>) rozšíří zvýraznění o třídy/typy
/// (<c>syntax.type</c>) a metody/konstruktory/volání (<c>syntax.method</c>).
/// </summary>
public sealed class CSharpSemanticHighlightProvider : ISemanticHighlightProvider
{
    private readonly CSharpWorkspaceService _workspaceService;

    /// <summary>
    /// Zapíná druhou fázi klasifikace přes <see cref="SemanticModel"/>
    /// pro metody (<c>syntax.method</c>) a typy/třídy (<c>syntax.type</c>).
    /// </summary>
    public bool EnableSemanticClassification { get; set; }

    public event EventHandler? HighlightsInvalidated;

    public CSharpSemanticHighlightProvider(CSharpWorkspaceService workspaceService)
    {
        _workspaceService = workspaceService ?? throw new ArgumentNullException(nameof(workspaceService));
    }

    public void NotifyHighlightsInvalidated()
    {
        HighlightsInvalidated?.Invoke(this, EventArgs.Empty);
    }

    public async Task<SemanticHighlightResult> GetHighlightsAsync(IDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var version = document.Version;
        var roslynDocument = _workspaceService.SyncDocument(document);
        var root = await roslynDocument.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return new SemanticHighlightResult(version, []);
        }

        var spans = new List<HighlightSpan>();
        CollectCommonSyntaxSpans(root, spans, cancellationToken);

        if (EnableSemanticClassification)
        {
            var semanticModel = await roslynDocument.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
            if (semanticModel is not null)
            {
                CollectSemanticSpans(root, semanticModel, spans, cancellationToken);
            }
        }

        spans.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        return new SemanticHighlightResult(version, spans);
    }

    private static void CollectCommonSyntaxSpans(
        SyntaxNode root,
        List<HighlightSpan> spans,
        CancellationToken cancellationToken)
    {
        foreach (var token in root.DescendantTokens(descendIntoTrivia: false))
        {
            cancellationToken.ThrowIfCancellationRequested();

            AddCommentTrivia(token.LeadingTrivia, spans);

            var classification = ClassifyToken(token);
            if (classification is not null && token.Span.Length > 0)
            {
                spans.Add(new HighlightSpan(token.Span.Start, token.Span.Length, classification));
            }

            AddCommentTrivia(token.TrailingTrivia, spans);
        }
    }

    private static void AddCommentTrivia(SyntaxTriviaList triviaList, List<HighlightSpan> spans)
    {
        foreach (var trivia in triviaList)
        {
            if (trivia.Span.Length == 0)
            {
                continue;
            }

            if (trivia.Kind() is SyntaxKind.SingleLineCommentTrivia
                or SyntaxKind.MultiLineCommentTrivia
                or SyntaxKind.SingleLineDocumentationCommentTrivia
                or SyntaxKind.MultiLineDocumentationCommentTrivia)
            {
                spans.Add(new HighlightSpan(trivia.Span.Start, trivia.Span.Length, HighlightClassifications.Comment));
            }
            else if (trivia.IsKind(SyntaxKind.IgnoredDirectiveTrivia))
            {
                CSharpSyntaxHighlighter.AddFileBasedDirectiveSpans(trivia.ToString(), trivia.Span.Start, spans);
            }
        }
    }

    private static string? ClassifyToken(SyntaxToken token)
    {
        if (token.IsKeyword() || token.IsContextualKeyword())
        {
            return HighlightClassifications.Keyword;
        }

        return token.Kind() switch
        {
            SyntaxKind.StringLiteralToken
                or SyntaxKind.CharacterLiteralToken
                or SyntaxKind.InterpolatedStringStartToken
                or SyntaxKind.InterpolatedVerbatimStringStartToken
                or SyntaxKind.InterpolatedSingleLineRawStringStartToken
                or SyntaxKind.InterpolatedMultiLineRawStringStartToken
                or SyntaxKind.InterpolatedStringTextToken
                or SyntaxKind.InterpolatedStringEndToken
                or SyntaxKind.InterpolatedRawStringEndToken
                or SyntaxKind.SingleLineRawStringLiteralToken
                or SyntaxKind.MultiLineRawStringLiteralToken
                or SyntaxKind.Utf8StringLiteralToken
                or SyntaxKind.Utf8SingleLineRawStringLiteralToken
                or SyntaxKind.Utf8MultiLineRawStringLiteralToken
                => HighlightClassifications.String,

            SyntaxKind.NumericLiteralToken
                => HighlightClassifications.Number,

            _ => null
        };
    }

    private static void CollectSemanticSpans(
        SyntaxNode root,
        SemanticModel semanticModel,
        List<HighlightSpan> spans,
        CancellationToken cancellationToken)
    {
        foreach (var node in root.DescendantNodes())
        {
            cancellationToken.ThrowIfCancellationRequested();

            switch (node)
            {
                case TypeDeclarationSyntax typeDecl:
                    AddTokenSpan(typeDecl.Identifier, HighlightClassifications.Type, spans);
                    break;

                case EnumDeclarationSyntax enumDecl:
                    AddTokenSpan(enumDecl.Identifier, HighlightClassifications.Type, spans);
                    break;

                case DelegateDeclarationSyntax delegateDecl:
                    AddTokenSpan(delegateDecl.Identifier, HighlightClassifications.Type, spans);
                    break;

                case TypeParameterSyntax typeParam:
                    AddTokenSpan(typeParam.Identifier, HighlightClassifications.Type, spans);
                    break;

                case MethodDeclarationSyntax methodDecl:
                    AddTokenSpan(methodDecl.Identifier, HighlightClassifications.Method, spans);
                    break;

                case ConstructorDeclarationSyntax ctorDecl:
                    AddTokenSpan(ctorDecl.Identifier, HighlightClassifications.Method, spans);
                    break;

                case LocalFunctionStatementSyntax localFunc:
                    AddTokenSpan(localFunc.Identifier, HighlightClassifications.Method, spans);
                    break;

                case GenericNameSyntax genericName:
                    ClassifySymbolNode(genericName, genericName.Identifier, semanticModel, spans, cancellationToken);
                    break;

                case IdentifierNameSyntax identifierName:
                    ClassifySymbolNode(identifierName, identifierName.Identifier, semanticModel, spans, cancellationToken);
                    break;
            }
        }
    }

    private static void ClassifySymbolNode(
        SyntaxNode node,
        SyntaxToken token,
        SemanticModel semanticModel,
        List<HighlightSpan> spans,
        CancellationToken cancellationToken)
    {
        if (token.IsKeyword() || token.Span.Length == 0)
        {
            return;
        }

        var symbolInfo = semanticModel.GetSymbolInfo(node, cancellationToken);
        var symbol = symbolInfo.Symbol ?? symbolInfo.CandidateSymbols.FirstOrDefault();
        if (symbol is ITypeSymbol)
        {
            spans.Add(new HighlightSpan(token.Span.Start, token.Span.Length, HighlightClassifications.Type));
        }
        else if (symbol is IMethodSymbol)
        {
            spans.Add(new HighlightSpan(token.Span.Start, token.Span.Length, HighlightClassifications.Method));
        }
    }

    private static void AddTokenSpan(SyntaxToken token, string classification, List<HighlightSpan> spans)
    {
        if (token.Span.Length > 0)
        {
            spans.Add(new HighlightSpan(token.Span.Start, token.Span.Length, classification));
        }
    }
}
