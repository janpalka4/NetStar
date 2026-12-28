using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Formats C# documents using Roslyn's built-in <see cref="SyntaxNodeExtensions.NormalizeWhitespace{TNode}"/>.
/// Skips formatting when the syntax tree contains fatal parse errors to avoid scrambling incomplete code.
/// </summary>
public sealed class CSharpDocumentFormatter : IDocumentFormattingProvider
{
    public Task<string?> FormatDocumentAsync(
        IDocument document,
        FormattingOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var isFileBased = CSharpWorkspaceService.IsStandaloneFileBasedProgram(document.FilePath, solutionRoot: null);
        var formatted = Format(document.GetText(), options, cancellationToken, isFileBased);
        return Task.FromResult(formatted);
    }

    public static string? Format(
        string source,
        FormattingOptions options,
        CancellationToken cancellationToken = default,
        bool enableFileBasedProgram = false)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return source;
        }

        var tree = CSharpSyntaxTree.ParseText(
            source,
            CSharpWorkspaceService.CreateParseOptions(enableFileBasedProgram),
            cancellationToken: cancellationToken);

        var root = tree.GetRoot(cancellationToken);
        if (root.GetDiagnostics().Any(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error))
        {
            return null;
        }

        var indent = options.InsertSpaces
            ? new string(' ', Math.Max(1, options.TabSize))
            : "\t";

        var formatted = root.NormalizeWhitespace(indentation: indent, eol: "\n");
        var result = formatted.ToFullString().TrimEnd('\r', '\n');
        result = ApplyMultilineFormatting(result, indent, cancellationToken);
        return RestoreBlankLines(source, result);
    }

    private const int MaxSingleLineLength = 100;

    private static string ApplyMultilineFormatting(string code, string indentUnit, CancellationToken cancellationToken)
    {
        var tree = CSharpSyntaxTree.ParseText(
            code,
            new CSharpParseOptions(LanguageVersion.Latest),
            cancellationToken: cancellationToken);
        var root = tree.GetRoot(cancellationToken);

        var edits = new List<(int Start, int Length, string NewText)>();
        var rewrittenRanges = new List<(int Start, int End)>();

        bool IsInsideRewritten(int start, int end)
        {
            foreach (var r in rewrittenRanges)
            {
                if (start >= r.Start && end <= r.End)
                {
                    return true;
                }
            }

            return false;
        }

        // 1. Object / collection initializers with 2+ entries -> multi-line.
        foreach (var init in root.DescendantNodes().OfType<InitializerExpressionSyntax>())
        {
            if (init.Expressions.Count < 2 || IsMultiline(code, init.SpanStart, init.Span.End))
            {
                continue;
            }

            if (IsInsideRewritten(init.SpanStart, init.Span.End))
            {
                continue;
            }

            var baseIndent = GetLineIndentation(code, init.SpanStart);
            var itemIndent = baseIndent + indentUnit;
            var items = init.Expressions.Select(e => code.Substring(e.SpanStart, e.Span.Length).Trim()).ToList();
            var replacement = $"{{\n{itemIndent}{string.Join($",\n{itemIndent}", items)}\n{baseIndent}}}";
            var replaceStart = init.OpenBraceToken.SpanStart;
            var replaceLen = init.CloseBraceToken.Span.End - replaceStart;
            edits.Add((replaceStart, replaceLen, replacement));
            rewrittenRanges.Add((replaceStart, replaceStart + replaceLen));
        }

        // 2. Long argument lists (>= 4 args or line > MaxSingleLineLength) -> multi-line.
        foreach (var argList in root.DescendantNodes().OfType<ArgumentListSyntax>())
        {
            if (argList.Arguments.Count < 2 || IsMultiline(code, argList.SpanStart, argList.Span.End))
            {
                continue;
            }

            var lineLen = GetLineLengthAt(code, argList.SpanStart);
            if (argList.Arguments.Count < 4 && lineLen <= MaxSingleLineLength)
            {
                continue;
            }

            if (IsInsideRewritten(argList.SpanStart, argList.Span.End))
            {
                continue;
            }

            var baseIndent = GetLineIndentation(code, argList.SpanStart);
            var itemIndent = baseIndent + indentUnit;
            var items = argList.Arguments.Select(a => code.Substring(a.SpanStart, a.Span.Length).Trim()).ToList();
            var replacement = $"(\n{itemIndent}{string.Join($",\n{itemIndent}", items)}\n{baseIndent})";
            var replaceStart = argList.OpenParenToken.SpanStart;
            var replaceLen = argList.CloseParenToken.Span.End - replaceStart;
            edits.Add((replaceStart, replaceLen, replacement));
            rewrittenRanges.Add((replaceStart, replaceStart + replaceLen));
        }

        // 3. Long parameter lists (>= 4 params or line > MaxSingleLineLength) -> multi-line.
        foreach (var paramList in root.DescendantNodes().OfType<ParameterListSyntax>())
        {
            if (paramList.Parameters.Count < 2 || IsMultiline(code, paramList.SpanStart, paramList.Span.End))
            {
                continue;
            }

            var lineLen = GetLineLengthAt(code, paramList.SpanStart);
            if (paramList.Parameters.Count < 4 && lineLen <= MaxSingleLineLength)
            {
                continue;
            }

            if (IsInsideRewritten(paramList.SpanStart, paramList.Span.End))
            {
                continue;
            }

            var baseIndent = GetLineIndentation(code, paramList.SpanStart);
            var itemIndent = baseIndent + indentUnit;
            var items = paramList.Parameters.Select(p => code.Substring(p.SpanStart, p.Span.Length).Trim()).ToList();
            var replacement = $"(\n{itemIndent}{string.Join($",\n{itemIndent}", items)}\n{baseIndent})";
            var replaceStart = paramList.OpenParenToken.SpanStart;
            var replaceLen = paramList.CloseParenToken.Span.End - replaceStart;
            edits.Add((replaceStart, replaceLen, replacement));
            rewrittenRanges.Add((replaceStart, replaceStart + replaceLen));
        }

        // 4. Chained method invocations (`a.DoA().DoB().DoC()`) -> each `.Method()` on its own indented line.
        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            // Only process outermost invocation in a chain.
            if (invocation.Parent is MemberAccessExpressionSyntax parentMa &&
                parentMa.Expression == invocation &&
                parentMa.Parent is InvocationExpressionSyntax)
            {
                continue;
            }

            var dotsToBreak = new List<int>();
            var current = invocation;
            while (current.Expression is MemberAccessExpressionSyntax ma)
            {
                if (ma.Expression is InvocationExpressionSyntax innerInv)
                {
                    dotsToBreak.Add(ma.OperatorToken.SpanStart);
                    current = innerInv;
                }
                else
                {
                    break;
                }
            }

            if (dotsToBreak.Count == 0)
            {
                continue;
            }

            var baseIndent = GetLineIndentation(code, invocation.SpanStart);
            var chainIndent = baseIndent + indentUnit;
            foreach (var dotPos in dotsToBreak)
            {
                if (IsInsideRewritten(dotPos, dotPos))
                {
                    continue;
                }

                // Skip if already preceded by a newline (with optional indentation).
                var back = dotPos - 1;
                while (back >= 0 && (code[back] == ' ' || code[back] == '\t'))
                {
                    back--;
                }

                if (back >= 0 && code[back] == '\n')
                {
                    continue;
                }

                edits.Add((dotPos, 0, $"\n{chainIndent}"));
            }
        }

        if (edits.Count == 0)
        {
            return code;
        }

        // Apply non-overlapping edits from end to start.
        edits.Sort((a, b) => b.Start.CompareTo(a.Start));
        var sb = new System.Text.StringBuilder(code);
        var lastStart = int.MaxValue;
        foreach (var edit in edits)
        {
            if (edit.Start + edit.Length > lastStart)
            {
                continue;
            }

            sb.Remove(edit.Start, edit.Length);
            sb.Insert(edit.Start, edit.NewText);
            lastStart = edit.Start;
        }

        return sb.ToString();
    }

    private static bool IsMultiline(string text, int start, int end) =>
        text.AsSpan(start, Math.Max(0, end - start)).Contains('\n');

    private static string GetLineIndentation(string text, int offset)
    {
        var lineStart = offset;
        while (lineStart > 0 && text[lineStart - 1] != '\n')
        {
            lineStart--;
        }

        var i = lineStart;
        while (i < text.Length && (text[i] == ' ' || text[i] == '\t'))
        {
            i++;
        }

        return text.Substring(lineStart, i - lineStart);
    }

    private static int GetLineLengthAt(string text, int offset)
    {
        var lineStart = offset;
        while (lineStart > 0 && text[lineStart - 1] != '\n')
        {
            lineStart--;
        }

        var lineEnd = text.IndexOf('\n', lineStart);
        if (lineEnd < 0)
        {
            lineEnd = text.Length;
        }

        return lineEnd - lineStart;
    }

    private static string RestoreBlankLines(string original, string formatted)
    {
        var origLines = original.Replace("\r\n", "\n").Split('\n');
        var origCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var precededByBlank = new HashSet<(string Key, int Occurrence)>();

        var sawBlank = false;
        var seenContent = false;
        foreach (var raw in origLines)
        {
            var trimmed = raw.Trim();
            if (trimmed.Length == 0)
            {
                if (seenContent)
                {
                    sawBlank = true;
                }

                continue;
            }

            var key = StripWhitespace(trimmed);
            var occurrence = origCounts.GetValueOrDefault(key);
            origCounts[key] = occurrence + 1;

            if (sawBlank)
            {
                precededByBlank.Add((key, occurrence));
                sawBlank = false;
            }

            seenContent = true;
        }

        if (precededByBlank.Count == 0)
        {
            return formatted;
        }

        var fmtLines = formatted.Split('\n');
        var fmtCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var sb = new System.Text.StringBuilder(formatted.Length + precededByBlank.Count);
        var prevWasBlankOrOpenBrace = true;

        for (var i = 0; i < fmtLines.Length; i++)
        {
            var line = fmtLines[i];
            var trimmed = line.Trim();

            if (trimmed.Length > 0)
            {
                var key = StripWhitespace(trimmed);
                var occurrence = fmtCounts.GetValueOrDefault(key);
                fmtCounts[key] = occurrence + 1;

                if (i > 0 && !prevWasBlankOrOpenBrace && precededByBlank.Contains((key, occurrence)))
                {
                    sb.Append('\n');
                }

                prevWasBlankOrOpenBrace = trimmed == "{";
            }
            else
            {
                prevWasBlankOrOpenBrace = true;
            }

            sb.Append(line);
            if (i + 1 < fmtLines.Length)
            {
                sb.Append('\n');
            }
        }

        return sb.ToString();
    }

    private static string StripWhitespace(string value)
    {
        var sb = new System.Text.StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (!char.IsWhiteSpace(ch))
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }
}
