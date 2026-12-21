namespace NetStar.Core.Sql;

public enum SqlHazardKind
{
    None,
    UpdateWithoutWhere,
    DeleteWithoutWhere,
    TruncateTable,
    DropTable
}

public sealed record SqlSafetyReport(bool IsSafe, IReadOnlyList<SqlHazardIssue> Issues)
{
    public static SqlSafetyReport Safe { get; } = new(true, []);
}

public sealed record SqlHazardIssue(SqlHazardKind Kind, string StatementPreview, string Message);

/// <summary>
/// Lexer-aware analyzer that checks SQL statements before execution in Safe Mode.
/// Ignores comments and string literals so e.g. <c>'DELETE FROM foo'</c> inside a string never triggers a false alarm.
/// </summary>
public static class SqlQuerySafetyAnalyzer
{
    public static SqlSafetyReport Analyze(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return SqlSafetyReport.Safe;
        }

        var issues = new List<SqlHazardIssue>();
        var statements = SplitStatements(sql);

        foreach (var statement in statements)
        {
            var tokens = TokenizeKeywords(statement);
            if (tokens.Count == 0)
            {
                continue;
            }

            // Skip leading CTEs: WITH name AS (...) UPDATE/DELETE ...
            var idx = 0;
            if (tokens[idx] == "WITH")
            {
                idx = FindMainStatementAfterWith(tokens, idx);
                if (idx >= tokens.Count)
                {
                    continue;
                }
            }

            var verb = tokens[idx];
            var preview = BuildPreview(statement);

            if (verb == "UPDATE" && !ContainsTopLevelKeyword(tokens, idx + 1, "WHERE"))
            {
                issues.Add(new SqlHazardIssue(
                    SqlHazardKind.UpdateWithoutWhere,
                    preview,
                    "UPDATE statement has no WHERE clause and will modify every row in the target table."));
            }
            else if (verb == "DELETE" && !ContainsTopLevelKeyword(tokens, idx + 1, "WHERE"))
            {
                issues.Add(new SqlHazardIssue(
                    SqlHazardKind.DeleteWithoutWhere,
                    preview,
                    "DELETE statement has no WHERE clause and will remove every row from the target table."));
            }
            else if (verb == "TRUNCATE")
            {
                issues.Add(new SqlHazardIssue(
                    SqlHazardKind.TruncateTable,
                    preview,
                    "TRUNCATE statement will permanently remove all rows from the target table."));
            }
            else if (verb == "DROP" && idx + 1 < tokens.Count && tokens[idx + 1] == "TABLE")
            {
                issues.Add(new SqlHazardIssue(
                    SqlHazardKind.DropTable,
                    preview,
                    "DROP TABLE statement will permanently delete the table definition and all of its data."));
            }
        }

        return issues.Count == 0 ? SqlSafetyReport.Safe : new SqlSafetyReport(false, issues);
    }

    private static int FindMainStatementAfterWith(List<string> tokens, int start)
    {
        var depth = 0;
        for (var i = start + 1; i < tokens.Count; i++)
        {
            var tok = tokens[i];
            if (tok == "(") depth++;
            else if (tok == ")" && depth > 0) depth--;
            else if (depth == 0 && tok is "SELECT" or "INSERT" or "UPDATE" or "DELETE" or "MERGE")
            {
                return i;
            }
        }

        return tokens.Count;
    }

    private static bool ContainsTopLevelKeyword(List<string> tokens, int start, string keyword)
    {
        var depth = 0;
        for (var i = start; i < tokens.Count; i++)
        {
            var tok = tokens[i];
            if (tok == "(") depth++;
            else if (tok == ")" && depth > 0) depth--;
            else if (depth == 0 && tok == keyword) return true;
        }

        return false;
    }

    private static List<string> SplitStatements(string sql)
    {
        var result = new List<string>();
        var start = 0;
        var i = 0;

        while (i < sql.Length)
        {
            if (SkipNonCode(sql, ref i))
            {
                continue;
            }

            if (sql[i] == ';')
            {
                var segment = sql[start..i].Trim();
                if (segment.Length > 0)
                {
                    result.Add(segment);
                }

                start = i + 1;
            }

            i++;
        }

        var tail = sql[start..].Trim();
        if (tail.Length > 0)
        {
            result.Add(tail);
        }

        return result;
    }

    private static List<string> TokenizeKeywords(string statement)
    {
        var tokens = new List<string>();
        var i = 0;
        while (i < statement.Length)
        {
            if (SkipNonCode(statement, ref i))
            {
                continue;
            }

            var c = statement[i];
            if (c is '(' or ')')
            {
                tokens.Add(c == '(' ? "(" : ")");
                i++;
                continue;
            }

            if (char.IsLetter(c) || c == '_')
            {
                var start = i;
                while (i < statement.Length && (char.IsLetterOrDigit(statement[i]) || statement[i] == '_'))
                {
                    i++;
                }

                tokens.Add(statement[start..i].ToUpperInvariant());
                continue;
            }

            i++;
        }

        return tokens;
    }

    private static bool SkipNonCode(string text, ref int i)
    {
        var c = text[i];

        // Single-line comment --
        if (c == '-' && i + 1 < text.Length && text[i + 1] == '-')
        {
            i += 2;
            while (i < text.Length && text[i] != '\n') i++;
            return true;
        }

        // Block comment /* ... */
        if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
        {
            i += 2;
            while (i + 1 < text.Length && !(text[i] == '*' && text[i + 1] == '/')) i++;
            i = Math.Min(text.Length, i + 2);
            return true;
        }

        // Single-quoted string '...' (with '' escape)
        if (c == '\'')
        {
            i++;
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
                    break;
                }

                i++;
            }

            return true;
        }

        // Double-quoted or backtick-quoted identifiers
        if (c is '"' or '`')
        {
            var q = c;
            i++;
            while (i < text.Length && text[i] != q) i++;
            i = Math.Min(text.Length, i + 1);
            return true;
        }

        // T-SQL bracket identifier [...]
        if (c == '[')
        {
            i++;
            while (i < text.Length && text[i] != ']') i++;
            i = Math.Min(text.Length, i + 1);
            return true;
        }

        // PostgreSQL dollar-quoted string $$...$$ or $tag$...$tag$
        if (c == '$')
        {
            var tagEnd = text.IndexOf('$', i + 1);
            if (tagEnd > i && tagEnd - i <= 32)
            {
                var tag = text[i..(tagEnd + 1)];
                var isValidTag = true;
                for (var k = 1; k < tag.Length - 1; k++)
                {
                    if (!char.IsLetterOrDigit(tag[k]) && tag[k] != '_')
                    {
                        isValidTag = false;
                        break;
                    }
                }

                if (isValidTag)
                {
                    var close = text.IndexOf(tag, tagEnd + 1, StringComparison.Ordinal);
                    i = close >= 0 ? close + tag.Length : text.Length;
                    return true;
                }
            }
        }

        return false;
    }

    private static string BuildPreview(string statement)
    {
        var collapsed = string.Join(' ', statement.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Length > 120 ? collapsed[..120] + "…" : collapsed;
    }
}
