using NetStar.Sdk;

namespace NetStar.Plugin.Sql.Language;

/// <summary>
/// Layer-1 semantic highlighter that resolves table, view, and column identifiers
/// against the currently cached database schema snapshot.
/// </summary>
public sealed class SqlSemanticHighlightProvider(Func<IReadOnlyList<DbDatabaseNode>> catalogAccessor) : ISemanticHighlightProvider
{
    public event EventHandler? HighlightsInvalidated;

    public void NotifySchemaChanged() => HighlightsInvalidated?.Invoke(this, EventArgs.Empty);

    public Task<SemanticHighlightResult> GetHighlightsAsync(IDocument document, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var catalog = catalogAccessor();
        if (catalog.Count == 0)
        {
            return Task.FromResult(new SemanticHighlightResult(document.Version, []));
        }

        var tablesAndViews = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var db in catalog)
        {
            foreach (var schema in db.Schemas)
            {
                foreach (var t in schema.Tables)
                {
                    tablesAndViews.Add(t.Ref.Name);
                    foreach (var col in t.Columns)
                    {
                        columns.Add(col.Name);
                    }
                }

                foreach (var v in schema.Views)
                {
                    tablesAndViews.Add(v.Name);
                }
            }
        }

        var text = document.GetText();
        var spans = new List<HighlightSpan>();
        var i = 0;
        while (i < text.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (char.IsLetter(text[i]) || text[i] == '_')
            {
                var start = i++;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                var word = text[start..i];
                if (tablesAndViews.Contains(word))
                {
                    spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Type));
                }
                else if (columns.Contains(word))
                {
                    spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Property));
                }

                continue;
            }

            i++;
        }

        return Task.FromResult(new SemanticHighlightResult(document.Version, spans));
    }
}
