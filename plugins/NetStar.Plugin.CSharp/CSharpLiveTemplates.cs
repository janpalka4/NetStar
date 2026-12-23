using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Live Templates (<c>prop</c>, <c>ctor</c>, <c>cw</c>, <c>ifn</c>, <c>tryf</c>, <c>foreach</c>, <c>for</c>, etc.)
/// and Postfix Templates (<c>items.foreach</c>, <c>expr.var</c>, <c>expr.null</c>, <c>expr.not</c>, <c>expr.return</c>, <c>expr.await</c>)
/// expanded with <c>Tab</c>.
/// </summary>
public sealed class CSharpSnippetProvider : ISnippetProvider
{
    public SnippetExpansion? TryExpand(IDocument document, int caretOffset)
    {
        ArgumentNullException.ThrowIfNull(document);
        var text = document.GetText();
        var lineEnding = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        return CSharpLiveTemplates.TryExpand(text, caretOffset, lineEnding);
    }
}

/// <summary>
/// Helper for expanding C# live and postfix templates.
/// </summary>
public static class CSharpLiveTemplates
{
    public static SnippetExpansion? TryExpand(string text, int caretOffset, string lineEnding = "\n")
    {
        if (string.IsNullOrEmpty(text) || caretOffset <= 0 || caretOffset > text.Length)
        {
            return null;
        }

        var lineStart = caretOffset;
        while (lineStart > 0 && text[lineStart - 1] != '\n')
        {
            lineStart--;
        }

        var beforeCaret = text[lineStart..caretOffset];
        var indentLen = 0;
        while (indentLen < beforeCaret.Length && (beforeCaret[indentLen] == ' ' || beforeCaret[indentLen] == '\t'))
        {
            indentLen++;
        }

        var indent = beforeCaret[..indentLen];
        var innerIndent = indent + "    ";
        var tokenStart = caretOffset;
        while (tokenStart > lineStart && (char.IsLetterOrDigit(text[tokenStart - 1]) || text[tokenStart - 1] == '_' || text[tokenStart - 1] == '.'))
        {
            tokenStart--;
        }

        var word = text[tokenStart..caretOffset];
        if (string.IsNullOrEmpty(word))
        {
            return null;
        }

        // 1. Postfix templates: `<expr>.<template>`.
        var dot = word.LastIndexOf('.');
        if (dot > 0 && dot < word.Length - 1)
        {
            var expr = word[..dot];
            var postfix = word[(dot + 1)..];
            string? expanded = postfix switch
            {
                "var" => $"var value = {expr};",
                "return" => $"return {expr};",
                "await" => $"await {expr}",
                "not" => $"!({expr})",
                "null" => $"if ({expr} is null){lineEnding}{indent}{{{lineEnding}{innerIndent}{lineEnding}{indent}}}",
                "notnull" => $"if ({expr} is not null){lineEnding}{indent}{{{lineEnding}{innerIndent}{lineEnding}{indent}}}",
                "foreach" => $"foreach (var item in {expr}){lineEnding}{indent}{{{lineEnding}{innerIndent}{lineEnding}{indent}}}",
                "throw" => $"throw {expr};",
                _ => null
            };

            if (expanded is not null)
            {
                var caretPos = postfix is "null" or "notnull" or "foreach"
                    ? expanded.IndexOf($"{innerIndent}{lineEnding}", StringComparison.Ordinal) + innerIndent.Length
                    : expanded.Length;
                return new SnippetExpansion(tokenStart, word.Length, expanded, Math.Clamp(caretPos, 0, expanded.Length));
            }
        }

        // 2. Live templates (standalone keyword before caret).
        string? body = word switch
        {
            "prop" => "public int MyProperty { get; set; }",
            "propg" => "public int MyProperty { get; private set; }",
            "cw" => "Console.WriteLine();",
            "ctor" => $"public ClassName(){lineEnding}{indent}{{{lineEnding}{innerIndent}{lineEnding}{indent}}}",
            "ifn" => $"if (value is null){lineEnding}{indent}{{{lineEnding}{innerIndent}{lineEnding}{indent}}}",
            "ifnn" => $"if (value is not null){lineEnding}{indent}{{{lineEnding}{innerIndent}{lineEnding}{indent}}}",
            "for" => $"for (var i = 0; i < count; i++){lineEnding}{indent}{{{lineEnding}{innerIndent}{lineEnding}{indent}}}",
            "foreach" => $"foreach (var item in items){lineEnding}{indent}{{{lineEnding}{innerIndent}{lineEnding}{indent}}}",
            "tryf" => $"try{lineEnding}{indent}{{{lineEnding}{innerIndent}{lineEnding}{indent}}}{lineEnding}{indent}finally{lineEnding}{indent}{{{lineEnding}{innerIndent}{lineEnding}{indent}}}",
            "asyncm" => $"public async Task DoWorkAsync(CancellationToken cancellationToken){lineEnding}{indent}{{{lineEnding}{innerIndent}{lineEnding}{indent}}}",
            _ => null
        };

        if (body is null)
        {
            return null;
        }

        IReadOnlyList<SnippetTabStop>? tabStops = word switch
        {
            "prop" => [new(7, 3), new(11, 10)],
            "propg" => [new(7, 3), new(11, 10)],
            "ctor" => [new(7, 9)],
            "ifn" => [new(4, 5)],
            "ifnn" => [new(4, 5)],
            "for" => [new(9, 1), new(22, 5)],
            "foreach" => [new(13, 4), new(21, 5)],
            "asyncm" => [new(18, 11)],
            _ => null
        };

        var caretInside = tabStops is { Count: > 0 }
            ? tabStops[0].OffsetInReplacement
            : word == "cw"
                ? body.IndexOf("()", StringComparison.Ordinal) + 1
                : body.Length;

        return new SnippetExpansion(tokenStart, word.Length, body, Math.Clamp(caretInside, 0, body.Length), tabStops);
    }
}
