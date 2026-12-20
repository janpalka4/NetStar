using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Language provider for Razor components (<c>.razor</c>) and Razor views (<c>.cshtml</c>).
/// </summary>
public sealed class RazorLanguageProvider : ILanguageProvider
{
    public string LanguageId => "razor";
    public IReadOnlyCollection<string> FileExtensions { get; } = [".razor", ".cshtml"];

    public ISyntaxHighlightProvider? SyntaxHighlightProvider { get; }
    public ISemanticHighlightProvider? SemanticHighlightProvider { get; }
    public ICompletionProvider? CompletionProvider { get; }
    public IDiagnosticProvider? DiagnosticProvider { get; }
    public ISignatureHelpProvider? SignatureHelpProvider => null;
    public ICodeActionProvider? CodeActionProvider { get; }
    public IDocumentFormattingProvider? FormattingProvider { get; } = new RazorDocumentFormatter();

    public RazorLanguageProvider(
        CSharpSyntaxHighlighter csharpHighlighter,
        CSharpCompletionProvider? csharpCompletionProvider = null,
        CSharpWorkspaceService? workspaceService = null,
        CSharpSemanticHighlightProvider? csharpSemanticHighlighter = null,
        CSharpDiagnosticProvider? csharpDiagnosticProvider = null,
        CSharpCodeActionProvider? csharpCodeActionProvider = null)
    {
        ArgumentNullException.ThrowIfNull(csharpHighlighter);
        SyntaxHighlightProvider = new RazorSyntaxHighlighter(csharpHighlighter);
        CompletionProvider = new RazorCompletionProvider(csharpCompletionProvider, workspaceService);
        if (csharpSemanticHighlighter is not null)
        {
            SemanticHighlightProvider = new RazorSemanticHighlightProvider(csharpSemanticHighlighter);
        }

        if (csharpDiagnosticProvider is not null)
        {
            DiagnosticProvider = new RazorDiagnosticProvider(csharpDiagnosticProvider);
        }

        if (csharpCodeActionProvider is not null)
        {
            CodeActionProvider = new RazorCodeActionProvider(csharpCodeActionProvider);
        }
    }
}
