using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

public sealed class CSharpLanguageProvider : ILanguageProvider
{
    public string LanguageId => "csharp";
    public IReadOnlyCollection<string> FileExtensions { get; } = [".cs"];

    public ISyntaxHighlightProvider? SyntaxHighlightProvider { get; }
    public ISemanticHighlightProvider? SemanticHighlightProvider { get; }
    public ICompletionProvider? CompletionProvider { get; }
    public IDiagnosticProvider? DiagnosticProvider { get; }
    public ISignatureHelpProvider? SignatureHelpProvider { get; }
    public IHoverProvider? HoverProvider => null;
    public IDocumentFormattingProvider? FormattingProvider { get; } = new CSharpDocumentFormatter();
    public IInlayHintProvider? InlayHintProvider { get; }
    public ICodeActionProvider? CodeActionProvider { get; }
    public ICallHierarchyProvider? CallHierarchyProvider { get; }
    public IDocumentSymbolProvider? DocumentSymbolProvider { get; }
    public IDefinitionProvider? DefinitionProvider { get; }
    public IImplementationProvider? ImplementationProvider { get; }
    public IReferencesProvider? ReferencesProvider { get; }

    public CSharpLanguageProvider(
        CSharpSyntaxHighlighter syntaxHighlighter,
        CSharpSemanticHighlightProvider semanticHighlighter,
        CSharpCompletionProvider? completionProvider = null,
        CSharpInlayHintProvider? inlayHintProvider = null,
        CSharpSignatureHelpProvider? signatureHelpProvider = null,
        CSharpCodeActionProvider? codeActionProvider = null,
        CSharpDiagnosticProvider? diagnosticProvider = null,
        CSharpCallHierarchyProvider? callHierarchyProvider = null,
        CSharpDocumentSymbolProvider? documentSymbolProvider = null,
        CSharpDefinitionProvider? definitionProvider = null,
        CSharpImplementationProvider? implementationProvider = null,
        CSharpReferencesProvider? referencesProvider = null)
    {
        SyntaxHighlightProvider = syntaxHighlighter ?? throw new ArgumentNullException(nameof(syntaxHighlighter));
        SemanticHighlightProvider = semanticHighlighter ?? throw new ArgumentNullException(nameof(semanticHighlighter));
        CompletionProvider = completionProvider;
        InlayHintProvider = inlayHintProvider;
        SignatureHelpProvider = signatureHelpProvider;
        CodeActionProvider = codeActionProvider;
        DiagnosticProvider = diagnosticProvider;
        CallHierarchyProvider = callHierarchyProvider;
        DocumentSymbolProvider = documentSymbolProvider;
        DefinitionProvider = definitionProvider;
        ImplementationProvider = implementationProvider;
        ReferencesProvider = referencesProvider;
    }
}
