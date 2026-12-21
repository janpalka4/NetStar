using System.Text;
using NetStar.Plugin.Sql.Dialects;
using NetStar.Sdk;

namespace NetStar.Plugin.Sql.Language;

/// <summary>
/// Dialect-aware SQL document formatter: uppercases top-level SQL keywords,
/// breaks major clauses onto aligned lines, and preserves comments and string literals intact.
/// </summary>
public sealed class SqlDocumentFormatter : IDocumentFormattingProvider
{
    private static readonly HashSet<string> NewLineClauses = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "FROM", "WHERE", "GROUP", "HAVING", "ORDER", "LIMIT", "OFFSET",
        "UNION", "INTERSECT", "EXCEPT", "VALUES", "SET", "INTO", "RETURNING",
        "LEFT", "RIGHT", "INNER", "FULL", "CROSS", "JOIN", "FETCH"
    };

    public Task<string?> FormatDocumentAsync(
        IDocument document,
        FormattingOptions options,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var dialect = SqlDialectRegistry.Get(SqlDialectRegistry.InferFromExtension(document.FilePath));
        return Task.FromResult<string?>(Format(document.GetText(), dialect, options));
    }

    public static string Format(string sql, ISqlDialect dialect, FormattingOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return sql;
        }

        var indent = options is { InsertSpaces: false } ? "\t" : new string(' ', options?.TabSize ?? 4);
        var sb = new StringBuilder();
        var i = 0;
        var atLineStart = true;

        void EnsureNewLine()
        {
            if (sb.Length > 0 && sb[^1] != '\n')
            {
                while (sb.Length > 0 && sb[^1] == ' ') sb.Length--;
                sb.AppendLine();
            }

            atLineStart = true;
        }

        while (i < sql.Length)
        {
            var c = sql[i];

            if (char.IsWhiteSpace(c))
            {
                while (i < sql.Length && char.IsWhiteSpace(sql[i])) i++;
                if (!atLineStart && i < sql.Length && sql[i] is not (',' or ';' or ')'))
                {
                    sb.Append(' ');
                }

                continue;
            }

            // Preserve line comments
            if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
            {
                var start = i;
                while (i < sql.Length && sql[i] != '\n') i++;
                sb.Append(sql[start..i]);
                EnsureNewLine();
                continue;
            }

            // Preserve block comments
            if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                var start = i;
                i += 2;
                while (i + 1 < sql.Length && !(sql[i] == '*' && sql[i + 1] == '/')) i++;
                i = Math.Min(sql.Length, i + 2);
                sb.Append(sql[start..i]);
                atLineStart = false;
                continue;
            }

            // Preserve string literals
            if (c == '\'')
            {
                var start = i++;
                while (i < sql.Length)
                {
                    if (sql[i] == '\'')
                    {
                        if (i + 1 < sql.Length && sql[i + 1] == '\'')
                        {
                            i += 2;
                            continue;
                        }

                        i++;
                        break;
                    }

                    i++;
                }

                sb.Append(sql[start..i]);
                atLineStart = false;
                continue;
            }

            // Preserve quoted identifiers
            if (c is '"' or '`' or '[')
            {
                var close = c == '[' ? ']' : c;
                var start = i++;
                while (i < sql.Length && sql[i] != close) i++;
                i = Math.Min(sql.Length, i + 1);
                sb.Append(sql[start..i]);
                atLineStart = false;
                continue;
            }

            if (c == ';')
            {
                while (sb.Length > 0 && sb[^1] == ' ') sb.Length--;
                sb.AppendLine(";");
                atLineStart = true;
                i++;
                continue;
            }

            if (c == ',')
            {
                while (sb.Length > 0 && sb[^1] == ' ') sb.Length--;
                sb.Append(", ");
                atLineStart = false;
                i++;
                continue;
            }

            if (char.IsLetter(c) || c == '_')
            {
                var start = i++;
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_')) i++;
                var word = sql[start..i];
                var isKw = dialect.Keywords.Contains(word);
                if (isKw)
                {
                    var upper = word.ToUpperInvariant();
                    if (NewLineClauses.Contains(upper) && !atLineStart)
                    {
                        EnsureNewLine();
                        if (upper is "JOIN" or "LEFT" or "RIGHT" or "INNER" or "FULL" or "CROSS" or "AND" or "OR")
                        {
                            sb.Append(indent);
                        }
                    }

                    sb.Append(upper);
                }
                else
                {
                    sb.Append(word);
                }

                atLineStart = false;
                continue;
            }

            sb.Append(c);
            atLineStart = false;
            i++;
        }

        return sb.ToString().TrimEnd();
    }
}
