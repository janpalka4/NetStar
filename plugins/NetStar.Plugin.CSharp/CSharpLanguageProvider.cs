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
    public IFileTemplateProvider? FileTemplateProvider { get; }
    public IRenameProvider? RenameProvider { get; }
    public ICodeCleanupProvider? CodeCleanupProvider { get; }
    public IChangeSignatureProvider? ChangeSignatureProvider { get; }
    public ISafeDeleteProvider? SafeDeleteProvider { get; }
    public ISolutionAnalysisStatusProvider? SolutionAnalysisStatusProvider { get; }
    public ISnippetProvider? SnippetProvider { get; }
    public IStructuralSelectionProvider? StructuralSelectionProvider { get; }
    public INamespaceMoveAdjuster? NamespaceMoveAdjuster { get; } = new CSharpNamespaceMoveAdjuster();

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
        CSharpReferencesProvider? referencesProvider = null,
        IFileTemplateProvider? fileTemplateProvider = null,
        IRenameProvider? renameProvider = null,
        ICodeCleanupProvider? codeCleanupProvider = null,
        IChangeSignatureProvider? changeSignatureProvider = null,
        ISafeDeleteProvider? safeDeleteProvider = null,
        ISolutionAnalysisStatusProvider? solutionAnalysisStatusProvider = null,
        ISnippetProvider? snippetProvider = null,
        IStructuralSelectionProvider? structuralSelectionProvider = null)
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
        FileTemplateProvider = fileTemplateProvider ?? new CSharpFileTemplateProvider();
        RenameProvider = renameProvider;
        CodeCleanupProvider = codeCleanupProvider;
        ChangeSignatureProvider = changeSignatureProvider;
        SafeDeleteProvider = safeDeleteProvider;
        SolutionAnalysisStatusProvider = solutionAnalysisStatusProvider;
        SnippetProvider = snippetProvider ?? new CSharpSnippetProvider();
        StructuralSelectionProvider = structuralSelectionProvider;
    }
}
