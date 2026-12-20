using System.Text;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Formats <c>.razor</c> and <c>.cshtml</c> documents by indenting HTML/Blazor markup,
/// keeping directives at root level, and formatting embedded <c>@code { }</c> / <c>@functions { }</c> blocks.
/// </summary>
public sealed class RazorDocumentFormatter : IDocumentFormattingProvider
{
    private static readonly HashSet<string> VoidElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input",
        "link", "meta", "param", "source", "track", "wbr"
    };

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

        var lines = source.Replace("\r\n", "\n").Split('\n');
        var sb = new StringBuilder(source.Length + 64);
        var depth = 0;
        var inCodeBlock = false;
        var codeBlockBraceDepth = 0;
        var pendingCodeBlockBrace = false;

        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.Trim();
            if (trimmed.Length == 0)
            {
                sb.Append('\n');
                continue;
            }

            // Detect start of @code / @functions / @{ } blocks.
            var entersCodeBlock = !inCodeBlock &&
                (trimmed.StartsWith("@code", StringComparison.Ordinal) ||
                 trimmed.StartsWith("@functions", StringComparison.Ordinal) ||
                 trimmed.StartsWith("@{", StringComparison.Ordinal));

            // Dedent before closing tags or closing braces
            var startsWithCloseBrace = trimmed.StartsWith('}');
            var startsWithCloseTag = !inCodeBlock && trimmed.StartsWith("</", StringComparison.Ordinal);

            if (startsWithCloseBrace || startsWithCloseTag)
            {
                depth = Math.Max(0, depth - 1);
            }

            AppendIndent(sb, depth, indentUnit);
            sb.Append(trimmed);
            sb.Append('\n');

            // Update depth based on net open/close braces on this line (C# / Razor blocks)
            var braceDelta = CountBraceDelta(trimmed);
            if (startsWithCloseBrace)
            {
                // Already decremented the leading '}'.
                braceDelta++;
            }

            depth = Math.Max(0, depth + braceDelta);

            // Track whether we are inside a C# code block so generic types like List<int>
            // are never mistaken for HTML opening tags.
            if (entersCodeBlock)
            {
                var rawDelta = CountBraceDelta(trimmed);
                if (trimmed.Contains('{'))
                {
                    inCodeBlock = rawDelta > 0;
                    codeBlockBraceDepth = rawDelta;
                    pendingCodeBlockBrace = false;
                }
                else
                {
                    pendingCodeBlockBrace = true;
                }
            }
            else if (pendingCodeBlockBrace && trimmed.Contains('{'))
            {
                var rawDelta = CountBraceDelta(trimmed);
                inCodeBlock = rawDelta > 0;
                codeBlockBraceDepth = rawDelta;
                pendingCodeBlockBrace = false;
            }
            else if (inCodeBlock)
            {
                codeBlockBraceDepth += CountBraceDelta(trimmed);
                if (codeBlockBraceDepth <= 0)
                {
                    inCodeBlock = false;
                    codeBlockBraceDepth = 0;
                }
            }

            // Only count HTML/Blazor tags when outside C# code blocks.
            if (!inCodeBlock && !entersCodeBlock)
            {
                var tagDelta = CountTagDelta(trimmed);
                if (startsWithCloseTag)
                {
                    tagDelta++;
                }

                depth = Math.Max(0, depth + tagDelta);
            }
        }

        return sb.ToString().TrimEnd('\r', '\n');
    }

    private static int CountBraceDelta(string line)
    {
        var delta = 0;
        char? quote = null;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quote is not null)
            {
                if (c == '\\' && i + 1 < line.Length) { i++; continue; }
                if (c == quote.Value) quote = null;
                continue;
            }

            if (c is '"' or '\'') { quote = c; continue; }
            if (c == '/' && i + 1 < line.Length && line[i + 1] == '/') break;
            if (c == '{') delta++;
            else if (c == '}') delta--;
        }

        return delta;
    }

    private static int CountTagDelta(string line)
    {
        if (line.StartsWith("<!--", StringComparison.Ordinal) ||
            line.StartsWith("@*", StringComparison.Ordinal) ||
            line.StartsWith("<!", StringComparison.Ordinal))
        {
            return 0;
        }

        var delta = 0;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] != '<' || i + 1 >= line.Length)
            {
                continue;
            }

            var isClose = line[i + 1] == '/';
            var pos = isClose ? i + 2 : i + 1;
            if (pos >= line.Length || (!char.IsLetter(line[pos]) && line[pos] != '_'))
            {
                continue;
            }

            var nameStart = pos;
            while (pos < line.Length && (char.IsLetterOrDigit(line[pos]) || line[pos] is '-' or '_' or ':' or '.'))
            {
                pos++;
            }

            var tagName = line.Substring(nameStart, pos - nameStart);
            var gt = line.IndexOf('>', pos);
            if (gt < 0)
            {
                if (!isClose && !VoidElements.Contains(tagName))
                {
                    delta++;
                }

                break;
            }

            var isSelfClose = gt > pos && line[gt - 1] == '/';
            if (isClose)
            {
                delta--;
            }
            else if (!isSelfClose && !VoidElements.Contains(tagName))
            {
                delta++;
            }

            i = gt;
        }

        return delta;
    }

    private static void AppendIndent(StringBuilder sb, int depth, string indentUnit)
    {
        for (var i = 0; i < depth; i++)
        {
            sb.Append(indentUnit);
        }
    }
}
