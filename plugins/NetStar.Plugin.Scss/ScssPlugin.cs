using NetStar.Sdk;

namespace NetStar.Plugin.Scss;

public sealed class ScssPlugin : IPlugin
{
    public string Id => "netstar.plugin.scss";
    public string Name => "SCSS Format Support";
    public Version Version => new(0, 1, 0);

    public void Initialize(IPluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.RegisterLanguageProvider(new ScssLanguageProvider());
    }

    public void Shutdown() { }
}

public sealed class ScssLanguageProvider : ILanguageProvider
{
    public string LanguageId => "scss";

    /// <summary>
    /// Extends base CSS syntax highlighting with SCSS-specific constructs (variables, // comments, directives, &amp;).
    /// </summary>
    public string? BaseLanguageId => "css";

    public IReadOnlyCollection<string> FileExtensions { get; } = [".scss", ".sass"];

    public ISyntaxHighlightProvider? SyntaxHighlightProvider { get; } = new ScssSyntaxHighlighter();
    public ISemanticHighlightProvider? SemanticHighlightProvider => null;
    public ICompletionProvider? CompletionProvider => null;
    public IDiagnosticProvider? DiagnosticProvider => null;
    public ISignatureHelpProvider? SignatureHelpProvider => null;
}

public sealed class ScssSyntaxHighlighter : ISyntaxHighlightProvider
{
    private static readonly HashSet<string> ScssDirectives = new(StringComparer.OrdinalIgnoreCase)
    {
        "@use", "@forward", "@mixin", "@include", "@function", "@return",
        "@extend", "@at-root", "@error", "@warn", "@debug",
        "@if", "@else", "@each", "@for", "@while", "@media", "@import", "@keyframes"
    };

    public IReadOnlyList<HighlightSpan> GetSyntaxHighlights(IDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var text = document.GetText();
        var spans = new List<HighlightSpan>();
        var i = 0;
        var len = text.Length;

        while (i < len)
        {
            var c = text[i];

            // Skip strings
            if (c is '"' or '\'')
            {
                var quote = c;
                i++;
                while (i < len)
                {
                    if (text[i] == '\\' && i + 1 < len)
                    {
                        i += 2;
                        continue;
                    }

                    if (text[i] == quote)
                    {
                        i++;
                        break;
                    }

                    i++;
                }

                continue;
            }

            // Skip block comments
            if (c == '/' && i + 1 < len && text[i + 1] == '*')
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end >= 0 ? end + 2 : len;
                continue;
            }

            // Single-line comment // ...
            if (c == '/' && i + 1 < len && text[i + 1] == '/')
            {
                var start = i;
                i += 2;
                while (i < len && text[i] != '\n' && text[i] != '\r')
                {
                    i++;
                }

                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Comment));
                continue;
            }

            // SCSS variable $name
            if (c == '$' && i + 1 < len && IsIdentStart(text[i + 1]))
            {
                var start = i;
                i++;
                while (i < len && IsIdentChar(text[i]))
                {
                    i++;
                }

                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Attribute));
                continue;
            }

            // Interpolation #{...}
            if (c == '#' && i + 1 < len && text[i + 1] == '{')
            {
                var start = i;
                var end = text.IndexOf('}', i + 2);
                i = end >= 0 ? end + 1 : len;
                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Method));
                continue;
            }

            // SCSS directives
            if (c == '@')
            {
                var start = i;
                i++;
                while (i < len && IsIdentChar(text[i]))
                {
                    i++;
                }

                var word = text.Substring(start, i - start);
                if (ScssDirectives.Contains(word))
                {
                    spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Keyword));
                }

                continue;
            }

            // Parent selector &
            if (c == '&')
            {
                spans.Add(new HighlightSpan(i, 1, HighlightClassifications.Operator));
                i++;
                continue;
            }

            // !default, !global, !important
            if (c == '!' && i + 1 < len && char.IsLetter(text[i + 1]))
            {
                var start = i;
                i++;
                while (i < len && IsIdentChar(text[i]))
                {
                    i++;
                }

                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Keyword));
                continue;
            }

            i++;
        }

        return spans;
    }

    private static bool IsIdentStart(char c) => char.IsLetter(c) || c is '_' or '-';
    private static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '-';
}
