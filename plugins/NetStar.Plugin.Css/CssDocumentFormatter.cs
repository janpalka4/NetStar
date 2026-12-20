using System.Text;
using NetStar.Sdk;

namespace NetStar.Plugin.Css;

/// <summary>
/// Formats CSS stylesheets with consistent indentation, preserved comments/strings,
/// and normalized spacing around <c>{</c>, <c>}</c>, <c>:</c>, and <c>;</c>.
/// </summary>
public sealed class CssDocumentFormatter : IDocumentFormattingProvider
{
    public Task<string?> FormatDocumentAsync(
        IDocument document,
        FormattingOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult<string?>(Format(document.GetText(), options));
    }

    public static string Format(string source, FormattingOptions options)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return source;
        }

        var indentUnit = options.InsertSpaces
            ? new string(' ', Math.Max(1, options.TabSize))
            : "\t";

        var sb = new StringBuilder(source.Length + 64);
        var current = new StringBuilder();
        var depth = 0;

        void Flush(string? suffix = null)
        {
            var text = current.ToString().Trim();
            current.Clear();
            if (text.Length == 0 && suffix is null)
            {
                return;
            }

            AppendIndent(sb, depth, indentUnit);
            sb.Append(text);
            if (suffix is not null)
            {
                sb.Append(suffix);
            }

            sb.Append('\n');
        }

        for (var i = 0; i < source.Length; i++)
        {
            var c = source[i];

            // Preserve /* ... */ comments
            if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                Flush();
                var end = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                var commentEnd = end >= 0 ? end + 2 : source.Length;
                var comment = source.Substring(i, commentEnd - i).Trim();
                AppendIndent(sb, depth, indentUnit);
                sb.Append(comment);
                sb.Append('\n');
                i = commentEnd - 1;
                continue;
            }

            // Preserve strings
            if (c is '"' or '\'')
            {
                var q = c;
                current.Append(c);
                i++;
                while (i < source.Length)
                {
                    current.Append(source[i]);
                    if (source[i] == '\\' && i + 1 < source.Length)
                    {
                        i++;
                        current.Append(source[i]);
                    }
                    else if (source[i] == q)
                    {
                        break;
                    }

                    i++;
                }

                continue;
            }

            if (c == '{')
            {
                Flush(" {");
                depth++;
                continue;
            }

            if (c == '}')
            {
                Flush();
                depth = Math.Max(0, depth - 1);
                AppendIndent(sb, depth, indentUnit);
                sb.Append("}\n");
                if (depth == 0)
                {
                    sb.Append('\n');
                }

                continue;
            }

            if (c == ';')
            {
                Flush(";");
                continue;
            }

            if (c == ':' && depth > 0 && current.ToString().Trim().Length > 0 && !current.ToString().Contains(':'))
            {
                var prop = current.ToString().Trim();
                current.Clear();
                current.Append(prop);
                current.Append(": ");
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (current.Length > 0 && current[^1] != ' ')
                {
                    current.Append(' ');
                }

                continue;
            }

            current.Append(c);
        }

        Flush();
        return sb.ToString().TrimEnd('\r', '\n');
    }

    private static void AppendIndent(StringBuilder sb, int depth, string indentUnit)
    {
        for (var i = 0; i < depth; i++)
        {
            sb.Append(indentUnit);
        }
    }
}
