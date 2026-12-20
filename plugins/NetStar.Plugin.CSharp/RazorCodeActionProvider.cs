using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Provides Alt+Enter code actions for Razor (<c>.razor</c>, <c>.cshtml</c>) files:
/// delegates C# quick fixes and refactorings inside <c>@code</c> / <c>@functions</c> / <c>@{ }</c>
/// blocks to <see cref="CSharpCodeActionProvider"/> (converting <c>using X;</c> actions into
/// properly placed <c>@using X</c> directives), and supports chopping/wrapping HTML/Blazor tag
/// attributes in markup.
/// </summary>
public sealed class RazorCodeActionProvider : ICodeActionProvider
{
    private readonly CSharpCodeActionProvider _csharpCodeActions;

    public RazorCodeActionProvider(CSharpCodeActionProvider csharpCodeActions)
    {
        _csharpCodeActions = csharpCodeActions ?? throw new ArgumentNullException(nameof(csharpCodeActions));
    }

    public async Task<IReadOnlyList<CodeActionItem>> GetCodeActionsAsync(
        IDocument document,
        int position,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var text = document.GetText();
        var clampedPos = Math.Clamp(position, 0, text.Length);

        // 1. Inside @code / @functions / @{ } -> delegate to C# code actions.
        if (RazorCodeBlockHelper.TryFindEnclosingCodeBlock(text, clampedPos, out var block))
        {
            var slice = text.Substring(block.InnerStart, block.InnerEnd - block.InnerStart);
            var preamble = RazorCodeBlockHelper.BuildUsingPreamble(text, document.FilePath);
            var wrapped = RazorCodeBlockHelper.BuildWrappedBlock(block, slice, preamble, out var innerOffset, text, document.FilePath);
            var virtualPos = innerOffset + (clampedPos - block.InnerStart);
            var virtualDoc = new SliceDocument(
                $"razor-ca:{document.Id}:{block.InnerStart}",
                document.FilePath,
                wrapped,
                document.Version);

            var rawActions = await _csharpCodeActions
                .GetCodeActionsAsync(virtualDoc, virtualPos, cancellationToken)
                .ConfigureAwait(false);

            if (rawActions.Count == 0)
            {
                return [];
            }

            var existingRazorUsings = RazorCodeBlockHelper.ExtractImportedNamespaces(text);
            var mapped = new List<CodeActionItem>(rawActions.Count);
            var innerLength = slice.Length;

            foreach (var action in rawActions)
            {
                // Translate `using Foo.Bar;` into Razor `@using Foo.Bar` at the proper header position.
                if (action.Title.StartsWith("using ", StringComparison.Ordinal) &&
                    action.Title.EndsWith(';'))
                {
                    var ns = action.Title["using ".Length..^1].Trim();
                    if (ns.Length == 0 || existingRazorUsings.Contains(ns))
                    {
                        continue;
                    }

                    var (insertOffset, insertText) = BuildRazorUsingEdit(text, ns);
                    mapped.Add(new CodeActionItem($"@using {ns}", [new TextEdit(insertOffset, 0, insertText)]));
                    continue;
                }

                // Map edits back into the original Razor document coordinates.
                var mappedEdits = new List<TextEdit>(action.Edits.Count);
                var valid = true;
                foreach (var edit in action.Edits)
                {
                    var relStart = edit.Start - innerOffset;
                    var relEnd = relStart + edit.Length;
                    if (relStart < 0 || relEnd > innerLength)
                    {
                        valid = false;
                        break;
                    }

                    mappedEdits.Add(new TextEdit(block.InnerStart + relStart, edit.Length, edit.NewText));
                }

                if (valid && mappedEdits.Count > 0)
                {
                    mapped.Add(new CodeActionItem(action.Title, mappedEdits));
                }
            }

            return mapped;
        }

        // 2. Outside code blocks -> offer attribute wrap / chop on multi-attribute markup tags.
        var markupActions = new List<CodeActionItem>();
        TryAddMarkupWrapOrChopAction(text, clampedPos, markupActions);
        return markupActions;
    }

    internal static (int InsertOffset, string InsertText) BuildRazorUsingEdit(string text, string ns)
    {
        var lineEnding = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var directive = $"@using {ns}";

        var lastUsingEnd = -1;
        var lastHeaderEnd = -1;
        var pos = 0;
        var len = text.Length;

        while (pos < len)
        {
            var lineEnd = text.IndexOf('\n', pos);
            var contentEnd = lineEnd >= 0 ? lineEnd : len;
            if (contentEnd > pos && text[contentEnd - 1] == '\r')
            {
                contentEnd--;
            }

            var line = text.AsSpan(pos, contentEnd - pos).TrimStart();
            if (line.StartsWith("@using ", StringComparison.Ordinal))
            {
                lastUsingEnd = contentEnd;
            }
            else if (IsRazorHeaderDirective(line))
            {
                lastHeaderEnd = contentEnd;
            }
            else if (line.Length > 0 && !line.StartsWith("@*", StringComparison.Ordinal))
            {
                break;
            }

            if (lineEnd < 0)
            {
                break;
            }

            pos = lineEnd + 1;
        }

        var anchorEnd = lastUsingEnd >= 0 ? lastUsingEnd : lastHeaderEnd;
        if (anchorEnd >= 0)
        {
            return (anchorEnd, $"{lineEnding}{directive}");
        }

        return (0, $"{directive}{lineEnding}");
    }

    private static bool IsRazorHeaderDirective(ReadOnlySpan<char> line) =>
        line.StartsWith("@page", StringComparison.Ordinal) ||
        line.StartsWith("@namespace ", StringComparison.Ordinal) ||
        line.StartsWith("@layout ", StringComparison.Ordinal) ||
        line.StartsWith("@inherits ", StringComparison.Ordinal) ||
        line.StartsWith("@implements ", StringComparison.Ordinal) ||
        line.StartsWith("@attribute ", StringComparison.Ordinal) ||
        line.StartsWith("@typeparam ", StringComparison.Ordinal) ||
        line.StartsWith("@rendermode ", StringComparison.Ordinal) ||
        line.StartsWith("@model ", StringComparison.Ordinal);

    private static void TryAddMarkupWrapOrChopAction(string text, int position, List<CodeActionItem> actions)
    {
        var tagStart = -1;
        for (var i = Math.Min(position, text.Length) - 1; i >= 0; i--)
        {
            if (text[i] == '>') return;
            if (text[i] == '<') { tagStart = i; break; }
        }

        if (tagStart < 0 || tagStart + 1 >= text.Length || text[tagStart + 1] is '/' or '!' or '?')
        {
            return;
        }

        var tagEnd = -1;
        var inQuote = '\0';
        for (var i = tagStart + 1; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuote != '\0')
            {
                if (c == inQuote) inQuote = '\0';
                continue;
            }

            if (c is '"' or '\'') { inQuote = c; continue; }
            if (c == '>') { tagEnd = i; break; }
        }

        if (tagEnd < 0 || position > tagEnd)
        {
            return;
        }

        var isSelfClosing = tagEnd > tagStart + 1 && text[tagEnd - 1] == '/';
        var contentEnd = isSelfClosing ? tagEnd - 1 : tagEnd;
        var inside = text.Substring(tagStart + 1, contentEnd - (tagStart + 1)).Trim();
        var parts = SplitTagTokens(inside);
        if (parts.Count < 3) // tagName + at least 2 attributes
        {
            return;
        }

        var tagName = parts[0];
        var attrs = parts.Skip(1).ToList();
        var rawSlice = text.Substring(tagStart + 1, contentEnd - (tagStart + 1));
        var isMultiline = rawSlice.Contains('\n');
        var lineEnding = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        var lineStart = tagStart;
        while (lineStart > 0 && text[lineStart - 1] != '\n') lineStart--;
        var indentEnd = lineStart;
        while (indentEnd < text.Length && (text[indentEnd] == ' ' || text[indentEnd] == '\t')) indentEnd++;
        var baseIndent = text.Substring(lineStart, indentEnd - lineStart);
        var attrIndent = baseIndent + "    ";

        if (!isMultiline)
        {
            var chopped = $"{tagName}{lineEnding}{attrIndent}{string.Join($"{lineEnding}{attrIndent}", attrs)}{(isSelfClosing ? " " : string.Empty)}";
            actions.Add(new CodeActionItem(
                "Chop attributes (multi-line)",
                [new TextEdit(tagStart + 1, contentEnd - (tagStart + 1), chopped)]));
        }
        else
        {
            var joined = $"{tagName} {string.Join(" ", attrs)}{(isSelfClosing ? " " : string.Empty)}";
            actions.Add(new CodeActionItem(
                "Wrap attributes (single-line)",
                [new TextEdit(tagStart + 1, contentEnd - (tagStart + 1), joined)]));
        }
    }

    private static List<string> SplitTagTokens(string inside)
    {
        var tokens = new List<string>();
        var i = 0;
        var len = inside.Length;
        while (i < len)
        {
            while (i < len && char.IsWhiteSpace(inside[i])) i++;
            if (i >= len) break;
            var start = i;
            var inQuote = '\0';
            while (i < len)
            {
                var c = inside[i];
                if (inQuote != '\0')
                {
                    if (c == inQuote) inQuote = '\0';
                    i++;
                    continue;
                }

                if (c is '"' or '\'') { inQuote = c; i++; continue; }
                if (char.IsWhiteSpace(c)) break;
                i++;
            }

            tokens.Add(inside.Substring(start, i - start));
        }

        return tokens;
    }

    private sealed class SliceDocument(string id, string filePath, string text, int version) : IDocument
    {
        public string Id => id;
        public string FilePath => filePath;
        public string LanguageId => "csharp";
        public int Version => version;
        public string GetText() => text;
    }
}
