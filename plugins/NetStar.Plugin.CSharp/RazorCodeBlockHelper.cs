using System.Text;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Shared helper for parsing Razor code blocks (<c>@code</c>, <c>@functions</c>, <c>@{ }</c>)
/// and extracting Razor <c>@using</c> directives (including inherited <c>_Imports.razor</c> /
/// <c>_ViewImports.cshtml</c> files) so completion, semantic highlighting, and diagnostics
/// share one consistent virtual C# representation.
/// </summary>
internal static class RazorCodeBlockHelper
{
    internal readonly record struct CodeBlockRange(int InnerStart, int InnerEnd, bool IsMemberBlock);

    private static readonly string[] RazorImportsFileNames = ["_Imports.razor", "_ViewImports.cshtml"];

    internal static List<CodeBlockRange> FindCodeBlocks(string text)
    {
        var blocks = new List<CodeBlockRange>();
        var i = 0;
        var len = text.Length;

        while (i < len)
        {
            if (text[i] == '@' && i + 1 < len && text[i + 1] == '*')
            {
                var close = text.IndexOf("*@", i + 2, StringComparison.Ordinal);
                i = close >= 0 ? close + 2 : len;
                continue;
            }

            if (text[i] != '@')
            {
                i++;
                continue;
            }

            var next = i + 1;
            if (next >= len)
            {
                break;
            }

            var bracePos = -1;
            var isMemberBlock = false;
            if (text[next] == '{')
            {
                bracePos = next;
                isMemberBlock = false;
            }
            else if (MatchesWord(text, next, "code", out var afterCode))
            {
                var p = SkipWhitespace(text, afterCode, len);
                if (p < len && text[p] == '{')
                {
                    bracePos = p;
                    isMemberBlock = true;
                }
            }
            else if (MatchesWord(text, next, "functions", out var afterFn))
            {
                var p = SkipWhitespace(text, afterFn, len);
                if (p < len && text[p] == '{')
                {
                    bracePos = p;
                    isMemberBlock = true;
                }
            }

            if (bracePos >= 0)
            {
                var closeBrace = FindMatchingBrace(text, bracePos, len);
                var innerEnd = closeBrace >= 0 ? closeBrace : len;
                blocks.Add(new CodeBlockRange(bracePos + 1, innerEnd, isMemberBlock));
                i = closeBrace >= 0 ? closeBrace + 1 : len;
                continue;
            }

            i++;
        }

        return blocks;
    }

    internal static bool TryFindEnclosingCodeBlock(string text, int pos, out CodeBlockRange block)
    {
        var blocks = FindCodeBlocks(text);
        foreach (var candidate in blocks)
        {
            // Include the closing brace boundary so cursor right before '}' is still inside the block.
            if (pos >= candidate.InnerStart && pos <= candidate.InnerEnd)
            {
                block = candidate;
                return true;
            }
        }

        block = default;
        return false;
    }

    /// <summary>
    /// Extracts C# <c>using ...;</c> statements from all <c>@using</c> directives in the given
    /// Razor text and (when <paramref name="filePath"/> is provided) any ancestor
    /// <c>_Imports.razor</c> / <c>_ViewImports.cshtml</c> files up to the project root.
    /// </summary>
    internal static string BuildUsingPreamble(string text, string? filePath = null)
    {
        var usings = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var isCshtml = !string.IsNullOrWhiteSpace(filePath) &&
                       filePath.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase);

        void AddUsing(string directiveBody)
        {
            var normalized = directiveBody.Trim().TrimEnd(';').Trim();
            if (normalized.Length == 0 || !IsPlausibleUsingBody(normalized))
            {
                return;
            }

            var line = $"using {normalized};";
            if (seen.Add(line))
            {
                usings.Add(line);
            }
        }

        // Blazor Razor components (.razor) implicitly import Microsoft.AspNetCore.Components
        // (for ComponentBase, [Parameter], [CascadingParameter], [PersistentState], etc.)
        // even when it is not explicitly listed in _Imports.razor.
        if (!isCshtml)
        {
            AddUsing("Microsoft.AspNetCore.Components");
        }
        else
        {
            AddUsing("Microsoft.AspNetCore.Mvc.Razor");
            AddUsing("Microsoft.AspNetCore.Mvc.Rendering");
        }

        if (!string.IsNullOrWhiteSpace(filePath))
        {
            var dir = Path.GetDirectoryName(filePath);
            var targetFileName = isCshtml ? RazorImportsFileNames[1] : RazorImportsFileNames[0];

            var ancestorDirs = new List<string>();
            while (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                ancestorDirs.Add(dir);
                if (HasProjectBoundary(dir))
                {
                    break;
                }

                var parent = Path.GetDirectoryName(dir);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, dir, StringComparison.Ordinal))
                {
                    break;
                }

                dir = parent;
            }

            // Apply outermost _Imports first, closest last.
            for (var i = ancestorDirs.Count - 1; i >= 0; i--)
            {
                var importsPath = Path.Combine(ancestorDirs[i], targetFileName);
                if (!File.Exists(importsPath))
                {
                    continue;
                }

                try
                {
                    var importsText = File.ReadAllText(importsPath);
                    CollectUsingsFromText(importsText, AddUsing);
                }
                catch
                {
                    // Ignore unreadable imports files.
                }
            }
        }

        CollectUsingsFromText(text, AddUsing);

        if (usings.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        foreach (var u in usings)
        {
            sb.Append(u).Append('\n');
        }

        return sb.ToString();
    }

    internal static string BuildWrappedBlock(
        CodeBlockRange block,
        string inner,
        string usingPreamble,
        out int innerOffset,
        string? razorSource = null,
        string? filePath = null)
    {
        var isCshtml = !string.IsNullOrWhiteSpace(filePath) &&
                       filePath.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase);

        string? baseType = null;
        string? modelType = null;
        var injectedProperties = new StringBuilder();
        if (!string.IsNullOrEmpty(razorSource))
        {
            CollectComponentHeaderDeclarations(razorSource, ref baseType, ref modelType, injectedProperties);
        }

        if (baseType is null)
        {
            baseType = isCshtml
                ? $"global::Microsoft.AspNetCore.Mvc.Razor.RazorPage<{modelType ?? "dynamic"}>"
                : "global::Microsoft.AspNetCore.Components.ComponentBase";
        }

        var classModifier = isCshtml ? "abstract " : string.Empty;
        var inheritance = string.IsNullOrEmpty(baseType) ? string.Empty : $" : {baseType}";
        var injectText = injectedProperties.Length > 0 ? injectedProperties.ToString() : string.Empty;

        var prefix = block.IsMemberBlock
            ? $"#nullable enable\n{usingPreamble}{classModifier}class __NetStarRazorBlock{inheritance} {{\n{injectText}"
            : $"#nullable enable\n{usingPreamble}{classModifier}class __NetStarRazorBlock{inheritance} {{\n{injectText}void __Run() {{\n";
        var suffix = block.IsMemberBlock
            ? "\n}"
            : "\n} }";

        innerOffset = prefix.Length;
        return prefix + inner + suffix;
    }

    private static void CollectComponentHeaderDeclarations(
        string text,
        ref string? baseType,
        ref string? modelType,
        StringBuilder injectedProperties)
    {
        var inComment = false;
        var pos = 0;
        var len = text.Length;

        while (pos < len)
        {
            var lineEnd = text.IndexOf('\n', pos);
            var nextPos = lineEnd >= 0 ? lineEnd + 1 : len;
            var line = text.AsSpan(pos, (lineEnd >= 0 ? lineEnd : len) - pos).TrimEnd('\r').TrimStart();

            if (inComment)
            {
                var closeIdx = line.IndexOf("*@", StringComparison.Ordinal);
                if (closeIdx >= 0)
                {
                    inComment = false;
                    line = line[(closeIdx + 2)..].TrimStart();
                }
                else
                {
                    pos = nextPos;
                    continue;
                }
            }

            if (line.StartsWith("@*", StringComparison.Ordinal))
            {
                if (line[2..].IndexOf("*@", StringComparison.Ordinal) < 0)
                {
                    inComment = true;
                }

                pos = nextPos;
                continue;
            }

            if (line.StartsWith("@inherits ", StringComparison.Ordinal))
            {
                var rest = StripTrailingComment(line["@inherits ".Length..]).Trim().TrimEnd(';').Trim();
                if (rest.Length > 0 && IsPlausibleTypeExpression(rest))
                {
                    baseType = rest;
                }
            }
            else if (line.StartsWith("@model ", StringComparison.Ordinal))
            {
                var rest = StripTrailingComment(line["@model ".Length..]).Trim().TrimEnd(';').Trim();
                if (rest.Length > 0 && IsPlausibleTypeExpression(rest))
                {
                    modelType = rest;
                }
            }
            else if (line.StartsWith("@inject ", StringComparison.Ordinal))
            {
                var rest = StripTrailingComment(line["@inject ".Length..]).Trim().TrimEnd(';').Trim();
                var splitIdx = rest.LastIndexOfAny([' ', '\t']);
                if (splitIdx > 0 && splitIdx + 1 < rest.Length)
                {
                    var typeName = rest[..splitIdx].Trim();
                    var propName = rest[(splitIdx + 1)..].Trim();
                    if (IsPlausibleTypeExpression(typeName) && IsPlausibleIdentifier(propName))
                    {
                        injectedProperties
                            .Append("private ")
                            .Append(typeName)
                            .Append(' ')
                            .Append(propName)
                            .Append(" { get; set; } = default!;\n");
                    }
                }
            }

            pos = nextPos;
        }
    }

    private static string StripTrailingComment(ReadOnlySpan<char> rest)
    {
        var inlineComment = rest.IndexOf("@*", StringComparison.Ordinal);
        if (inlineComment >= 0)
        {
            rest = rest[..inlineComment];
        }

        var slashComment = rest.IndexOf("//", StringComparison.Ordinal);
        if (slashComment >= 0)
        {
            rest = rest[..slashComment];
        }

        return rest.ToString();
    }

    private static bool IsPlausibleTypeExpression(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (!(char.IsLetterOrDigit(ch) || ch is '.' or '_' or '<' or '>' or ',' or '?' or '[' or ']' or ' ' or ':'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsPlausibleIdentifier(string value)
    {
        if (value.Length == 0 || !(char.IsLetter(value[0]) || value[0] == '_'))
        {
            return false;
        }

        for (var i = 1; i < value.Length; i++)
        {
            if (!(char.IsLetterOrDigit(value[i]) || value[i] == '_'))
            {
                return false;
            }
        }

        return true;
    }

    internal static HashSet<string> ExtractImportedNamespaces(string text)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        CollectUsingsFromText(text, body =>
        {
            var trimmed = body.Trim().TrimEnd(';').Trim();
            if (trimmed.Length == 0 ||
                trimmed.Contains('=') ||
                trimmed.StartsWith("static ", StringComparison.Ordinal))
            {
                return;
            }

            result.Add(trimmed);
        });
        return result;
    }

    private static void CollectUsingsFromText(string text, Action<string> onUsing)
    {
        var inComment = false;
        var pos = 0;
        var len = text.Length;

        while (pos < len)
        {
            var lineEnd = text.IndexOf('\n', pos);
            var nextPos = lineEnd >= 0 ? lineEnd + 1 : len;
            var rawLine = text.AsSpan(pos, (lineEnd >= 0 ? lineEnd : len) - pos);
            var line = rawLine.TrimEnd('\r').TrimStart();

            if (inComment)
            {
                var closeIdx = line.IndexOf("*@", StringComparison.Ordinal);
                if (closeIdx >= 0)
                {
                    inComment = false;
                    line = line[(closeIdx + 2)..].TrimStart();
                }
                else
                {
                    pos = nextPos;
                    continue;
                }
            }

            if (line.StartsWith("@*", StringComparison.Ordinal))
            {
                var closeIdx = line[2..].IndexOf("*@", StringComparison.Ordinal);
                if (closeIdx < 0)
                {
                    inComment = true;
                }

                pos = nextPos;
                continue;
            }

            if (line.StartsWith("@using ", StringComparison.Ordinal))
            {
                var rest = line["@using ".Length..];
                var inlineComment = rest.IndexOf("@*", StringComparison.Ordinal);
                if (inlineComment >= 0)
                {
                    rest = rest[..inlineComment];
                }

                var slashComment = rest.IndexOf("//", StringComparison.Ordinal);
                if (slashComment >= 0)
                {
                    rest = rest[..slashComment];
                }

                onUsing(rest.ToString());
            }

            pos = nextPos;
        }
    }

    private static bool IsPlausibleUsingBody(string body)
    {
        foreach (var ch in body)
        {
            if (!(char.IsLetterOrDigit(ch) || ch is '.' or '_' or '=' or ' ' or '<' or '>' or ','))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasProjectBoundary(string dir)
    {
        try
        {
            return Directory.EnumerateFiles(dir, "*.csproj", SearchOption.TopDirectoryOnly).Any() ||
                   Directory.EnumerateFiles(dir, "*.sln", SearchOption.TopDirectoryOnly).Any();
        }
        catch
        {
            return false;
        }
    }

    private static bool MatchesWord(string text, int start, string word, out int end)
    {
        end = start;
        if (start + word.Length > text.Length ||
            string.CompareOrdinal(text, start, word, 0, word.Length) != 0)
        {
            return false;
        }

        var after = start + word.Length;
        if (after < text.Length && (char.IsLetterOrDigit(text[after]) || text[after] == '_'))
        {
            return false;
        }

        end = after;
        return true;
    }

    private static int SkipWhitespace(string text, int i, int len)
    {
        while (i < len && char.IsWhiteSpace(text[i])) i++;
        return i;
    }

    private static int FindMatchingBrace(string text, int openIndex, int len)
    {
        var depth = 0;
        for (var i = openIndex; i < len; i++)
        {
            var c = text[i];
            if (c is '"' or '\'')
            {
                var q = c;
                i++;
                while (i < len)
                {
                    if (text[i] == '\\' && i + 1 < len) { i += 2; continue; }
                    if (text[i] == q) break;
                    i++;
                }

                continue;
            }

            if (c == '/' && i + 1 < len && text[i + 1] == '/')
            {
                var nl = text.IndexOf('\n', i + 2);
                i = nl >= 0 ? nl : len;
                continue;
            }

            if (c == '/' && i + 1 < len && text[i + 1] == '*')
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end >= 0 ? end + 1 : len;
                continue;
            }

            if (c == '{') depth++;
            else if (c == '}')
            {
                depth--;
                if (depth == 0) return i;
            }
        }

        return -1;
    }
}
