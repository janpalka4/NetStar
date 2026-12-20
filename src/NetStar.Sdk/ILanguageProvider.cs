namespace NetStar.Sdk;

public interface ILanguageProvider
{
    string LanguageId { get; }
    IReadOnlyCollection<string> FileExtensions { get; }

    ISyntaxHighlightProvider? SyntaxHighlightProvider => null;
    ISemanticHighlightProvider? SemanticHighlightProvider { get; }
    ICompletionProvider? CompletionProvider { get; }
    IDiagnosticProvider? DiagnosticProvider { get; }
    ISignatureHelpProvider? SignatureHelpProvider { get; }
    IHoverProvider? HoverProvider => null;
    IInlayHintProvider? InlayHintProvider => null;
    ICodeActionProvider? CodeActionProvider => null;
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
