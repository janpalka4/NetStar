using NetStar.Plugin.Sql.Dialects;
using NetStar.Sdk;

namespace NetStar.Plugin.Sql.Language;

/// <summary>
/// Fast synchronous Layer-0 SQL syntax highlighter supporting all 6 dialects
/// (comments, single-quoted strings, PostgreSQL dollar-quoted blocks, backticks, brackets, parameters, numbers, keywords).
/// </summary>
public sealed class SqlSyntaxHighlighter : ISyntaxHighlightProvider
{
    public IReadOnlyList<HighlightSpan> GetSyntaxHighlights(IDocument document)
    {
        var dialect = SqlDialectRegistry.Get(SqlDialectRegistry.InferFromExtension(document.FilePath));
        return Tokenize(document.GetText(), dialect);
    }

    public static IReadOnlyList<HighlightSpan> Tokenize(string text, ISqlDialect dialect)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var spans = new List<HighlightSpan>();
        var i = 0;

        while (i < text.Length)
        {
            var c = text[i];

            // Line comment --
            if (c == '-' && i + 1 < text.Length && text[i + 1] == '-')
            {
                var start = i;
                i += 2;
                while (i < text.Length && text[i] != '\n') i++;
                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Comment));
                continue;
            }

            // Block comment /* ... */
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var start = i;
                i += 2;
                while (i + 1 < text.Length && !(text[i] == '*' && text[i + 1] == '/')) i++;
                i = Math.Min(text.Length, i + 2);
                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Comment));
                continue;
            }

            // Single-quoted string literal
            if (c == '\'')
            {
                var start = i++;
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

                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.String));
                continue;
            }

            // PostgreSQL dollar-quoted string $$...$$
            if (c == '$' && dialect.SupportsDollarQuotedStrings)
            {
                var tagEnd = text.IndexOf('$', i + 1);
                if (tagEnd > i && tagEnd - i <= 24)
                {
                    var tag = text[i..(tagEnd + 1)];
                    var validTag = tag.Skip(1).Take(tag.Length - 2).All(ch => char.IsLetterOrDigit(ch) || ch == '_');
                    if (validTag)
                    {
                        var start = i;
                        var close = text.IndexOf(tag, tagEnd + 1, StringComparison.Ordinal);
                        i = close >= 0 ? close + tag.Length : text.Length;
                        spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.String));
                        continue;
                    }
                }
            }

            // Backtick / double-quote / bracket quoted identifier
            if (c == '`' && dialect.SupportsBacktickIdentifiers)
            {
                var start = i++;
                while (i < text.Length && text[i] != '`') i++;
                i = Math.Min(text.Length, i + 1);
                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Property));
                continue;
            }

            if (c == '[' && dialect.SupportsBracketIdentifiers)
            {
                var start = i++;
                while (i < text.Length && text[i] != ']') i++;
                i = Math.Min(text.Length, i + 1);
                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Property));
                continue;
            }

            if (c == '"')
            {
                var start = i++;
                while (i < text.Length && text[i] != '"') i++;
                i = Math.Min(text.Length, i + 1);
                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Property));
                continue;
            }

            // Parameters (@var, :param, $1)
            if (c is '@' or ':' or '$' && i + 1 < text.Length && (char.IsLetterOrDigit(text[i + 1]) || text[i + 1] == '_'))
            {
                var start = i++;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Attribute));
                continue;
            }

            // Number
            if (char.IsDigit(c))
            {
                var start = i++;
                while (i < text.Length && (char.IsDigit(text[i]) || text[i] == '.')) i++;
                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Number));
                continue;
            }

            // Identifier / keyword
            if (char.IsLetter(c) || c == '_')
            {
                var start = i++;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                var word = text[start..i];
                if (dialect.Keywords.Contains(word))
                {
                    spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Keyword));
                }

                continue;
            }

            if (c is '=' or '<' or '>' or '!' or '+' or '-' or '*' or '/' or '%' or '|')
            {
                spans.Add(new HighlightSpan(i, 1, HighlightClassifications.Operator));
            }
            else if (c is '(' or ')' or ',' or ';' or '.')
            {
                spans.Add(new HighlightSpan(i, 1, HighlightClassifications.Punctuation));
            }

            i++;
        }

        return spans;
    }
}
