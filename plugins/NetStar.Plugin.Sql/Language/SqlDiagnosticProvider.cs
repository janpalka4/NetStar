using NetStar.Sdk;

namespace NetStar.Plugin.Sql.Language;

/// <summary>
/// Reports unclosed string literals/comments and warns about unsafe <c>UPDATE</c>/<c>DELETE</c>
/// statements missing a <c>WHERE</c> clause.
/// </summary>
public sealed class SqlDiagnosticProvider : IDiagnosticProvider
{
    public Task<DiagnosticResult> GetDiagnosticsAsync(IDocument document, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var text = document.GetText();
        var diagnostics = new List<DiagnosticItem>();

        // 1. Check unclosed single-quoted strings and block comments
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == '-' && i + 1 < text.Length && text[i + 1] == '-')
            {
                while (i < text.Length && text[i] != '\n') i++;
                continue;
            }

            if (text[i] == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var start = i;
                var close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (close < 0)
                {
                    diagnostics.Add(new DiagnosticItem("SQL001", "Unclosed block comment.", start, text.Length - start, DiagnosticSeverity.Error));
                    break;
                }

                i = close + 2;
                continue;
            }

            if (text[i] == '\'')
            {
                var start = i++;
                var closed = false;
                while (i < text.Length)
                {
                    if (text[i] == '\'')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '\'')
                        {
                            i += 2;
                            continue;
                        }

                        i++;
                        closed = true;
                        break;
                    }

                    i++;
                }

                if (!closed)
                {
                    diagnostics.Add(new DiagnosticItem("SQL002", "Unclosed string literal.", start, text.Length - start, DiagnosticSeverity.Error));
                    break;
                }

                continue;
            }

            i++;
        }

        // 2. Warn about UPDATE/DELETE without WHERE
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
                     text,
                     @"(?im)^\s*(UPDATE|DELETE)\b[^;]*"))
        {
            var stmt = m.Value;
            if (!System.Text.RegularExpressions.Regex.IsMatch(stmt, @"\bWHERE\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
                var verb = m.Groups[1].Value.ToUpperInvariant();
                diagnostics.Add(new DiagnosticItem(
                    "SQL101",
                    $"{verb} statement has no WHERE clause.",
                    m.Index,
                    Math.Min(stmt.Length, verb.Length + 12),
                    DiagnosticSeverity.Warning));
            }
        }

        return Task.FromResult(new DiagnosticResult(document.Version, diagnostics));
    }
}
