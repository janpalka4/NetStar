namespace NetStar.Sdk;

public interface ILanguageProvider
{
    string LanguageId { get; }
    IReadOnlyCollection<string> FileExtensions { get; }

    /// <summary>
    /// Exact file names (case-insensitive) handled by this provider (e.g. <c>.gitignore</c>).
    /// </summary>
    IReadOnlyCollection<string> FileNames => [];

    /// <summary>
    /// Priority when multiple providers match the same file/format. Higher value wins as primary provider.
    /// </summary>
    int Priority => 0;

    /// <summary>
    /// Optional base language/format ID (e.g. <c>"xml"</c>) whose syntax highlighter runs as Layer 0
    /// before this provider's highlights are merged on top.
    /// </summary>
    string? BaseLanguageId => null;

    /// <summary>
    /// Optional content-based format check. Return <c>true</c> if this provider handles the document,
    /// <c>false</c> to reject it, or <c>null</c> to fall back to standard format/extension matching.
    /// </summary>
    bool? CanHandleDocument(string filePath, string? contentSample) => null;

    ISyntaxHighlightProvider? SyntaxHighlightProvider => null;
    ISemanticHighlightProvider? SemanticHighlightProvider { get; }
    ICompletionProvider? CompletionProvider { get; }
    IDiagnosticProvider? DiagnosticProvider { get; }
    ISignatureHelpProvider? SignatureHelpProvider { get; }
    IHoverProvider? HoverProvider => null;
    IDocumentFormattingProvider? FormattingProvider => null;
    IInlayHintProvider? InlayHintProvider => null;
    ICodeActionProvider? CodeActionProvider => null;
    IDocumentPreviewProvider? PreviewProvider => null;
    ICallHierarchyProvider? CallHierarchyProvider => null;
    IDocumentSymbolProvider? DocumentSymbolProvider => null;
    IDefinitionProvider? DefinitionProvider => null;
    IImplementationProvider? ImplementationProvider => null;
    IReferencesProvider? ReferencesProvider => null;
}

/// <summary>
/// Rychlý synchronní syntaktický highlighter (Vrstva 0) pro okamžitou odezvu při psaní.
/// Jeho výstup může být následně částečně nebo úplně přepsán asynchronním <see cref="ISemanticHighlightProvider"/>.
/// </summary>
public interface ISyntaxHighlightProvider
{
    IReadOnlyList<HighlightSpan> GetSyntaxHighlights(IDocument document);
}

public interface ISemanticHighlightProvider
{
    /// <summary>
    /// Vyvolá se, jakmile plugin dokončí analýzu řešení / invalidaci cache a otevřené editory
    /// by měly znovu vyžádat sémantické zvýraznění.
    /// </summary>
    event EventHandler? HighlightsInvalidated
    {
        add { }
        remove { }
    }

    Task<SemanticHighlightResult> GetHighlightsAsync(IDocument document, CancellationToken cancellationToken);
}

public sealed record SemanticHighlightResult(int DocumentVersion, IReadOnlyList<HighlightSpan> Spans);

/// <summary>
/// Standardní názvy klasifikací mapované na tokeny motivu (např. <c>syntax.keyword</c> -> <c>Token.Syntax.Keyword</c>).
/// </summary>
public static class HighlightClassifications
{
    public const string Keyword = "syntax.keyword";
    public const string Type = "syntax.type";
    public const string Method = "syntax.method";
    public const string String = "syntax.string";
    public const string Number = "syntax.number";
    public const string Comment = "syntax.comment";
    public const string Tag = "syntax.tag";
    public const string Attribute = "syntax.attribute";
    public const string Property = "syntax.property";
    public const string Operator = "syntax.operator";
    public const string Punctuation = "syntax.punctuation";

    public const string Rainbow0 = "syntax.rainbow0";
    public const string Rainbow1 = "syntax.rainbow1";
    public const string Rainbow2 = "syntax.rainbow2";
    public const string Rainbow3 = "syntax.rainbow3";
    public const string Rainbow4 = "syntax.rainbow4";
    public const string Rainbow5 = "syntax.rainbow5";
    public const string Rainbow6 = "syntax.rainbow6";

    public static IReadOnlyList<string> Rainbow { get; } =
    [
        Rainbow0,
        Rainbow1,
        Rainbow2,
        Rainbow3,
        Rainbow4,
        Rainbow5,
        Rainbow6
    ];
}

public interface ICompletionProvider
{
    Task<IReadOnlyList<CompletionItem>> GetCompletionsAsync(IDocument document, int position, CancellationToken cancellationToken);
}

public sealed record CompletionItem(
    string Label,
    string? InsertText = null,
    string? Detail = null,
    string? RequiredNamespace = null);

public interface IDiagnosticProvider
{
    Task<DiagnosticResult> GetDiagnosticsAsync(IDocument document, CancellationToken cancellationToken);
}

public sealed record DiagnosticItem(string Id, string Message, int Start, int Length, DiagnosticSeverity Severity);

public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error
}

public sealed record DiagnosticResult(int DocumentVersion, IReadOnlyList<DiagnosticItem> Diagnostics);

public interface ISignatureHelpProvider
{
    Task<SignatureHelpResult?> GetSignatureHelpAsync(IDocument document, int position, CancellationToken cancellationToken);
}

public sealed record SignatureHelpResult(
    string Signature,
    int ActiveParameter = 0,
    IReadOnlyList<string>? Overloads = null,
    int ActiveOverloadIndex = 0);

public sealed record FormattingOptions(int TabSize = 4, bool InsertSpaces = true);

public interface IDocumentFormattingProvider
{
    Task<string?> FormatDocumentAsync(
        IDocument document,
        FormattingOptions options,
        CancellationToken cancellationToken = default);
}

public interface IHoverProvider
{
    Task<HoverResult?> GetHoverAsync(IDocument document, int position, CancellationToken cancellationToken);
}

public sealed record HoverResult(string Content, int Start = 0, int Length = 0);

public readonly record struct InlayHint(int Position, string Label);

public sealed record InlayHintResult(int DocumentVersion, IReadOnlyList<InlayHint> Hints);

public interface IInlayHintProvider
{
    Task<InlayHintResult> GetInlayHintsAsync(IDocument document, CancellationToken cancellationToken);
}

public readonly record struct TextEdit(int Start, int Length, string NewText);

public sealed record CodeActionItem(string Title, IReadOnlyList<TextEdit> Edits);

/// <summary>
/// Provider pro kontextové rychlé opravy (Alt+Enter), např. automatické doplnění chybějících <c>using</c> direktiv.
/// </summary>
public interface ICodeActionProvider
{
    Task<IReadOnlyList<CodeActionItem>> GetCodeActionsAsync(IDocument document, int position, CancellationToken cancellationToken);
}

public enum DocumentSymbolKind
{
    Class,
    Interface,
    Struct,
    Record,
    Enum,
    Delegate,
    Method,
    Constructor,
    Property,
    Event,
    Field
}

public sealed record DocumentSymbolItem(
    string Name,
    DocumentSymbolKind Kind,
    int Line,
    int Column,
    int EndLine,
    int Offset,
    IReadOnlyList<DocumentSymbolItem>? Children = null);

/// <summary>
/// Provides a hierarchical outline of types and members in a document (used by the editor navigation bar).
/// </summary>
public interface IDocumentSymbolProvider
{
    Task<IReadOnlyList<DocumentSymbolItem>> GetSymbolsAsync(IDocument document, CancellationToken cancellationToken);
}

public sealed record DefinitionLocation(string FilePath, int Line, int Column, string? SymbolName = null);

/// <summary>
/// Resolves the source definition location for the symbol at a document offset (Ctrl+Click / Go to Definition).
/// </summary>
public interface IDefinitionProvider
{
    Task<DefinitionLocation?> GetDefinitionAsync(IDocument document, int position, CancellationToken cancellationToken);
}

/// <summary>
/// Finds concrete implementations of an interface type or interface/abstract/virtual member.
/// </summary>
public interface IImplementationProvider
{
    Task<IReadOnlyList<DefinitionLocation>> GetImplementationsAsync(IDocument document, int position, CancellationToken cancellationToken);
}

/// <summary>
/// Finds all references (usages) of the symbol at a document offset across the workspace.
/// </summary>
public interface IReferencesProvider
{
    Task<IReadOnlyList<DefinitionLocation>> FindReferencesAsync(IDocument document, int position, CancellationToken cancellationToken);
}
