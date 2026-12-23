using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Helpers for removing unused <c>using</c> directives, sorting <c>using</c> directives
/// (<c>System.*</c> first, then alphabetical), and converting between block-scoped and
/// file-scoped namespaces.
/// </summary>
public static class CSharpUsingCleanupHelper
{
    public static IReadOnlyList<TextEdit> CreateRemoveUnusedUsingsEdits(
        SyntaxNode root,
        SemanticModel semanticModel,
        string text,
        CancellationToken cancellationToken)
    {
        if (root is not CompilationUnitSyntax unit || unit.Usings.Count == 0)
        {
            return [];
        }

        var unusedStarts = new HashSet<int>();
        foreach (var diag in semanticModel.GetDiagnostics(cancellationToken: cancellationToken))
        {
            if (diag.Id == "CS8019")
            {
                unusedStarts.Add(diag.Location.SourceSpan.Start);
            }
        }

        var kept = unit.Usings.Where(u => !unusedStarts.Contains(u.SpanStart)).ToList();
        if (kept.Count == unit.Usings.Count)
        {
            return [];
        }

        return ReplaceUsingsBlock(unit, kept, text);
    }

    public static IReadOnlyList<TextEdit> CreateSortUsingsEdits(
        SyntaxNode root,
        string text)
    {
        if (root is not CompilationUnitSyntax unit || unit.Usings.Count <= 1)
        {
            return [];
        }

        var sorted = SortUsingList(unit.Usings);
        var changed = false;
        for (var i = 0; i < sorted.Count; i++)
        {
            if (!ReferenceEquals(sorted[i], unit.Usings[i]))
            {
                changed = true;
                break;
            }
        }

        if (!changed)
        {
            return [];
        }

        return ReplaceUsingsBlock(unit, sorted, text);
    }

    public static IReadOnlyList<TextEdit> CreateRemoveAndSortUsingsEdits(
        SyntaxNode root,
        SemanticModel? semanticModel,
        string text,
        CancellationToken cancellationToken)
    {
        if (root is not CompilationUnitSyntax unit || unit.Usings.Count == 0)
        {
            return [];
        }

        var unusedStarts = new HashSet<int>();
        if (semanticModel is not null)
        {
            foreach (var diag in semanticModel.GetDiagnostics(cancellationToken: cancellationToken))
            {
                if (diag.Id == "CS8019")
                {
                    unusedStarts.Add(diag.Location.SourceSpan.Start);
                }
            }
        }

        var kept = unit.Usings.Where(u => !unusedStarts.Contains(u.SpanStart)).ToList();
        var sorted = SortUsingList(kept);

        var changed = kept.Count != unit.Usings.Count;
        if (!changed)
        {
            for (var i = 0; i < sorted.Count; i++)
            {
                if (!ReferenceEquals(sorted[i], unit.Usings[i]))
                {
                    changed = true;
                    break;
                }
            }
        }

        if (!changed)
        {
            return [];
        }

        return ReplaceUsingsBlock(unit, sorted, text);
    }

    public static IReadOnlyList<TextEdit> CreateBlockToFileScopedNamespaceEdits(
        SyntaxNode root,
        string text)
    {
        if (root is not CompilationUnitSyntax unit)
        {
            return [];
        }

        var nsDecls = unit.Members.OfType<NamespaceDeclarationSyntax>().ToList();
        if (nsDecls.Count != 1 || unit.Members.Any(m => m is not NamespaceDeclarationSyntax))
        {
            return [];
        }

        var ns = nsDecls[0];
        var lineEnding = GetLineEnding(text);
        var openStart = ns.OpenBraceToken.SpanStart;
        var openEnd = ns.OpenBraceToken.Span.End;
        var closeStart = ns.CloseBraceToken.SpanStart;
        var closeEnd = ns.CloseBraceToken.Span.End;

        var inner = text.Substring(openEnd, Math.Max(0, closeStart - openEnd));
        var trimmedLines = inner.Replace("\r\n", "\n").Split('\n').ToList();

        // Drop leading/trailing blank lines inside braces.
        while (trimmedLines.Count > 0 && string.IsNullOrWhiteSpace(trimmedLines[0]))
        {
            trimmedLines.RemoveAt(0);
        }

        while (trimmedLines.Count > 0 && string.IsNullOrWhiteSpace(trimmedLines[^1]))
        {
            trimmedLines.RemoveAt(trimmedLines.Count - 1);
        }

        // Remove one level of indentation (4 spaces or 1 tab).
        for (var i = 0; i < trimmedLines.Count; i++)
        {
            var line = trimmedLines[i];
            if (line.StartsWith("    ", StringComparison.Ordinal))
            {
                trimmedLines[i] = line[4..];
            }
            else if (line.StartsWith('\t'))
            {
                trimmedLines[i] = line[1..];
            }
        }

        var body = string.Join(lineEnding, trimmedLines);
        var nsName = ns.Name.ToString();
        var replacement = string.IsNullOrWhiteSpace(body)
            ? $"namespace {nsName};"
            : $"namespace {nsName};{lineEnding}{lineEnding}{body}";

        var replaceStart = ns.NamespaceKeyword.SpanStart;
        return [new TextEdit(replaceStart, closeEnd - replaceStart, replacement)];
    }

    public static IReadOnlyList<TextEdit> CreateFileToBlockScopedNamespaceEdits(
        SyntaxNode root,
        string text)
    {
        if (root is not CompilationUnitSyntax unit)
        {
            return [];
        }

        var ns = unit.Members.OfType<FileScopedNamespaceDeclarationSyntax>().FirstOrDefault();
        if (ns is null)
        {
            return [];
        }

        var lineEnding = GetLineEnding(text);
        var semiEnd = ns.SemicolonToken.Span.End;
        var bodyRaw = text[semiEnd..];
        var lines = bodyRaw.Replace("\r\n", "\n").Split('\n').ToList();

        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[0]))
        {
            lines.RemoveAt(0);
        }

        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1]))
        {
            lines.RemoveAt(lines.Count - 1);
        }

        var indented = lines.Select(l => string.IsNullOrWhiteSpace(l) ? string.Empty : $"    {l}");
        var body = string.Join(lineEnding, indented);
        var nsName = ns.Name.ToString();
        var replacement = string.IsNullOrWhiteSpace(body)
            ? $"namespace {nsName}{lineEnding}{{{lineEnding}}}"
            : $"namespace {nsName}{lineEnding}{{{lineEnding}{body}{lineEnding}}}";

        var replaceStart = ns.NamespaceKeyword.SpanStart;
        return [new TextEdit(replaceStart, text.Length - replaceStart, replacement)];
    }

    private static List<UsingDirectiveSyntax> SortUsingList(IEnumerable<UsingDirectiveSyntax> usings)
    {
        return usings
            .OrderBy(u => u.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword) ? 0 : 1)
            .ThenBy(u => u.StaticKeyword.IsKind(SyntaxKind.StaticKeyword) ? 1 : 0)
            .ThenBy(u => u.Alias is not null ? 2 : 0)
            .ThenBy(u =>
            {
                var name = u.Name?.ToString() ?? string.Empty;
                return name.Equals("System", StringComparison.Ordinal) ||
                       name.StartsWith("System.", StringComparison.Ordinal)
                    ? 0
                    : 1;
            })
            .ThenBy(u => u.Name?.ToString() ?? string.Empty, StringComparer.Ordinal)
            .ToList();
    }

    private static IReadOnlyList<TextEdit> ReplaceUsingsBlock(
        CompilationUnitSyntax unit,
        List<UsingDirectiveSyntax> newUsings,
        string text)
    {
        var lineEnding = GetLineEnding(text);
        var blockStart = unit.Usings[0].SpanStart;
        var blockEnd = unit.Usings[^1].Span.End;

        // If removing all usings, also consume trailing newlines.
        if (newUsings.Count == 0)
        {
            while (blockEnd < text.Length && (text[blockEnd] == '\r' || text[blockEnd] == '\n'))
            {
                blockEnd++;
            }

            return [new TextEdit(blockStart, blockEnd - blockStart, string.Empty)];
        }

        var sb = new StringBuilder();
        for (var i = 0; i < newUsings.Count; i++)
        {
            sb.Append(newUsings[i].ToString());
            if (i + 1 < newUsings.Count)
            {
                sb.Append(lineEnding);
            }
        }

        return [new TextEdit(blockStart, blockEnd - blockStart, sb.ToString())];
    }

    private static string GetLineEnding(string text) =>
        text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
}
