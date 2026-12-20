namespace NetStar.Sdk;

/// <summary>
/// Provides a structured, theme-friendly preview for a document (e.g. Markdown preview).
/// </summary>
public interface IDocumentPreviewProvider
{
    DocumentPreview BuildPreview(IDocument document);
}

public sealed record DocumentPreview(IReadOnlyList<PreviewBlock> Blocks);

public abstract record PreviewBlock;

public sealed record PreviewHeading(int Level, IReadOnlyList<PreviewInline> Inlines) : PreviewBlock;

public sealed record PreviewParagraph(IReadOnlyList<PreviewInline> Inlines) : PreviewBlock;

public sealed record PreviewCodeBlock(string? Language, string Code) : PreviewBlock;

public sealed record PreviewListItem(bool Ordered, int Index, int IndentLevel, IReadOnlyList<PreviewInline> Inlines) : PreviewBlock;

public sealed record PreviewBlockQuote(IReadOnlyList<PreviewInline> Inlines) : PreviewBlock;

public sealed record PreviewHorizontalRule : PreviewBlock;

public sealed record PreviewTable(
    IReadOnlyList<IReadOnlyList<PreviewInline>> Headers,
    IReadOnlyList<IReadOnlyList<IReadOnlyList<PreviewInline>>> Rows) : PreviewBlock;

public enum PreviewInlineKind
{
    Text,
    Bold,
    Italic,
    Code,
    Link
}

public sealed record PreviewInline(string Text, PreviewInlineKind Kind = PreviewInlineKind.Text, string? Target = null);
