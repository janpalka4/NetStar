using NetStar.Sdk;

namespace NetStar.Plugin.GitUtils;

/// <summary>
/// Language provider for unified diff and patch files (<c>.diff</c>, <c>.patch</c>).
/// </summary>
public sealed class GitDiffLanguageProvider : ILanguageProvider
{
    public string LanguageId => "diff";

    public IReadOnlyCollection<string> FileExtensions { get; } = [".diff", ".patch"];

    public ISyntaxHighlightProvider? SyntaxHighlightProvider { get; } = new GitDiffSyntaxHighlighter();
    public ISemanticHighlightProvider? SemanticHighlightProvider => null;
    public ICompletionProvider? CompletionProvider => null;
    public IDiagnosticProvider? DiagnosticProvider => null;
    public ISignatureHelpProvider? SignatureHelpProvider => null;
}

/// <summary>
/// Highlights unified diff output using semantic theme classifications so added, removed,
/// hunk header, file header, and metadata lines stay legible across all dark and light themes.
/// </summary>
public sealed class GitDiffSyntaxHighlighter : ISyntaxHighlightProvider
{
    private const string RemovedClassification = "diagnostic.error";

    public IReadOnlyList<HighlightSpan> GetSyntaxHighlights(IDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var text = document.GetText();
        var spans = new List<HighlightSpan>();
        var len = text.Length;
        var lineStart = 0;

        while (lineStart < len)
        {
            var lineEnd = lineStart;
            while (lineEnd < len && text[lineEnd] != '\n' && text[lineEnd] != '\r')
            {
                lineEnd++;
            }

            if (lineEnd > lineStart)
            {
                HighlightLine(text, lineStart, lineEnd, spans);
            }

            if (lineEnd < len && text[lineEnd] == '\r' && lineEnd + 1 < len && text[lineEnd + 1] == '\n')
            {
                lineStart = lineEnd + 2;
            }
            else
            {
                lineStart = lineEnd + 1;
            }
        }

        return spans;
    }

    private static void HighlightLine(string text, int start, int end, List<HighlightSpan> spans)
    {
        var lineLen = end - start;
        var span = text.AsSpan(start, lineLen);

        if (span.StartsWith("diff --git ", StringComparison.Ordinal))
        {
            spans.Add(new HighlightSpan(start, lineLen, HighlightClassifications.Keyword));
            return;
        }

        if (span.StartsWith("+++ ", StringComparison.Ordinal) ||
            span.StartsWith("--- ", StringComparison.Ordinal))
        {
            spans.Add(new HighlightSpan(start, lineLen, HighlightClassifications.Tag));
            return;
        }

        if (span.StartsWith("@@", StringComparison.Ordinal))
        {
            var closeIdx = span[2..].IndexOf("@@", StringComparison.Ordinal);
            if (closeIdx >= 0)
            {
                var headerLen = closeIdx + 4;
                spans.Add(new HighlightSpan(start, headerLen, HighlightClassifications.Method));
                if (headerLen < lineLen)
                {
                    spans.Add(new HighlightSpan(start + headerLen, lineLen - headerLen, HighlightClassifications.Comment));
                }
            }
            else
            {
                spans.Add(new HighlightSpan(start, lineLen, HighlightClassifications.Method));
            }

            return;
        }

        if (span.StartsWith("index ", StringComparison.Ordinal) ||
            span.StartsWith("new file mode ", StringComparison.Ordinal) ||
            span.StartsWith("deleted file mode ", StringComparison.Ordinal) ||
            span.StartsWith("similarity index ", StringComparison.Ordinal) ||
            span.StartsWith("rename from ", StringComparison.Ordinal) ||
            span.StartsWith("rename to ", StringComparison.Ordinal) ||
            span.StartsWith("old mode ", StringComparison.Ordinal) ||
            span.StartsWith("new mode ", StringComparison.Ordinal) ||
            span.StartsWith("Binary files ", StringComparison.Ordinal) ||
            span.StartsWith("\\ No newline at end of file", StringComparison.Ordinal))
        {
            spans.Add(new HighlightSpan(start, lineLen, HighlightClassifications.Comment));
            return;
        }

        if (span[0] == '+')
        {
            spans.Add(new HighlightSpan(start, lineLen, HighlightClassifications.String));
            return;
        }

        if (span[0] == '-')
        {
            spans.Add(new HighlightSpan(start, lineLen, RemovedClassification));
        }
    }
}
