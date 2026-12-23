namespace NetStar.Core.Editor;

/// <summary>
/// Detects a document's actual format (<c>LanguageId</c>) using content signatures first,
/// then exact file names (such as <c>.gitignore</c>), and finally file extensions as a fallback.
/// This allows files like <c>.csproj</c>, <c>.axaml</c>, or extensionless XML/JSON files to be
/// recognized as their true format and layered with specialized language providers later.
/// </summary>
public static class FileFormatDetector
{
    public const string PlainText = "plaintext";

    private static readonly Dictionary<string, string> ExactFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        [".gitignore"] = "gitutils",
        [".gitattributes"] = "gitutils",
        [".gitmodules"] = "gitutils",
        [".gitconfig"] = "gitutils",
        [".mailmap"] = "gitutils",
        ["COMMIT_EDITMSG"] = "gitutils",
        ["MERGE_MSG"] = "gitutils",
        ["TAG_EDITMSG"] = "gitutils"
    };

    private static readonly Dictionary<string, string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = "csharp",
        [".csx"] = "csharp",

        // XML-based formats (can be extended by specialized providers with BaseLanguageId = "xml")
        [".xml"] = "xml",
        [".csproj"] = "xml",
        [".vbproj"] = "xml",
        [".fsproj"] = "xml",
        [".props"] = "xml",
        [".targets"] = "xml",
        [".nuspec"] = "xml",
        [".config"] = "xml",
        [".resx"] = "xml",
        [".xaml"] = "xml",
        [".axaml"] = "xml",
        [".svg"] = "xml",
        [".xsd"] = "xml",
        [".xslt"] = "xml",
        [".manifest"] = "xml",
        [".plist"] = "xml",
        [".slnx"] = "xml",

        // JSON
        [".json"] = "json",
        [".jsonc"] = "json",
        [".json5"] = "json",
        [".webmanifest"] = "json",

        // YAML
        [".yml"] = "yaml",
        [".yaml"] = "yaml",

        // Web markup & styles
        [".html"] = "html",
        [".htm"] = "html",
        [".xhtml"] = "html",
        [".css"] = "css",
        [".scss"] = "scss",
        [".sass"] = "scss",

        // Markdown
        [".md"] = "markdown",
        [".markdown"] = "markdown",
        [".mdx"] = "markdown",

        // CSV / TSV
        [".csv"] = "csv",
        [".tsv"] = "csv",

        // Diff / Patch
        [".diff"] = "diff",
        [".patch"] = "diff",

        // Other common formats
        [".js"] = "javascript",
        [".mjs"] = "javascript",
        [".cjs"] = "javascript",
        [".ts"] = "typescript",
        [".tsx"] = "typescript",
        [".py"] = "python",
        [".sh"] = "shell",
        [".bash"] = "shell",
        [".zsh"] = "shell"
    };

    private static readonly string[] HtmlSignatures =
    [
        "<!doctype html",
        "<html",
        "<head",
        "<body"
    ];

    public static string DetectFormat(string? filePath, string? contentSample = null)
    {
        // 1. Check exact file name for well-known dotfiles (e.g. .gitignore).
        var fileName = string.IsNullOrWhiteSpace(filePath) ? string.Empty : Path.GetFileName(filePath);
        if (!string.IsNullOrEmpty(fileName) && ExactFileNames.TryGetValue(fileName, out var exactFormat))
        {
            return exactFormat;
        }

        // 2. Content-based detection (actual file format wins over extension when unambiguous).
        var ext = string.IsNullOrWhiteSpace(filePath) ? string.Empty : Path.GetExtension(filePath);
        var fromContent = DetectFromContent(contentSample, ext);
        if (fromContent is not null)
        {
            return fromContent;
        }

        // 3. Extension fallback when content is empty or ambiguous.
        if (!string.IsNullOrEmpty(ext) && Extensions.TryGetValue(ext, out var extFormat))
        {
            return extFormat;
        }

        return PlainText;
    }

    private static string? DetectFromContent(string? contentSample, string extension)
    {
        if (string.IsNullOrWhiteSpace(contentSample))
        {
            return null;
        }

        var trimmed = TrimBomAndWhitespace(contentSample.AsSpan());
        if (trimmed.IsEmpty)
        {
            return null;
        }

        var sampleLen = Math.Min(trimmed.Length, 1024);
        var head = trimmed[..sampleLen];

        // Shebang
        if (head.StartsWith("#!".AsSpan(), StringComparison.Ordinal))
        {
            var firstLineEnd = head.IndexOfAny('\r', '\n');
            var firstLine = firstLineEnd >= 0 ? head[..firstLineEnd] : head;
            if (firstLine.Contains("python".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return "python";
            }

            if (firstLine.Contains("node".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return "javascript";
            }

            if (firstLine.Contains("sh".AsSpan(), StringComparison.OrdinalIgnoreCase) ||
                firstLine.Contains("bash".AsSpan(), StringComparison.OrdinalIgnoreCase) ||
                firstLine.Contains("zsh".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return "shell";
            }
        }

        // HTML vs XML
        if (head[0] == '<')
        {
            // Explicit HTML signatures take precedence (except .xhtml which is valid XML/HTML).
            foreach (var sig in HtmlSignatures)
            {
                if (head.StartsWith(sig.AsSpan(), StringComparison.OrdinalIgnoreCase))
                {
                    return "html";
                }
            }

            // Explicit XML declaration.
            if (head.StartsWith("<?xml".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return "xml";
            }

            // XML comment or DOCTYPE (non-HTML) or common XML root element.
            if (head.StartsWith("<!DOCTYPE".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return "xml";
            }

            if (LooksLikeXmlRoot(head))
            {
                // Avoid misclassifying .html/.htm fragments as XML or .md files containing inline HTML.
                if (string.Equals(extension, ".html", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(extension, ".htm", StringComparison.OrdinalIgnoreCase))
                {
                    return "html";
                }

                if (string.Equals(extension, ".md", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(extension, ".markdown", StringComparison.OrdinalIgnoreCase))
                {
                    return "markdown";
                }

                return "xml";
            }
        }

        // JSON object or array (guard against CSS/C#/etc. or markdown starting with '[' link).
        if (head[0] == '{' || head[0] == '[')
        {
            if (LooksLikeJson(head) &&
                !string.Equals(extension, ".md", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(extension, ".markdown", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(extension, ".gitmodules", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(extension, ".gitconfig", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(extension, ".cs", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(extension, ".css", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(extension, ".scss", StringComparison.OrdinalIgnoreCase))
            {
                return "json";
            }
        }

        return null;
    }

    private static ReadOnlySpan<char> TrimBomAndWhitespace(ReadOnlySpan<char> span)
    {
        if (!span.IsEmpty && span[0] == '\uFEFF')
        {
            span = span[1..];
        }

        return span.TrimStart();
    }

    private static bool LooksLikeXmlRoot(ReadOnlySpan<char> head)
    {
        // Skip leading XML comments <!-- ... -->
        var span = head;
        while (span.StartsWith("<!--".AsSpan(), StringComparison.Ordinal))
        {
            var endComment = span.IndexOf("-->".AsSpan(), StringComparison.Ordinal);
            if (endComment < 0)
            {
                return false;
            }

            span = span[(endComment + 3)..].TrimStart();
        }

        if (span.Length < 3 || span[0] != '<')
        {
            return false;
        }

        // Expect `<Name` where Name starts with a letter or underscore and contains a closing `>`.
        var next = span[1];
        if (!char.IsLetter(next) && next != '_')
        {
            return false;
        }

        var gtIndex = span.IndexOf('>');
        if (gtIndex < 2)
        {
            return false;
        }

        // Make sure the root tag name isn't an obvious HTML fragment tag when extension is empty?
        // Actually any well-formed `<Tag ...>` with matching closing `</Tag>` or self-closing `/>` is XML.
        return span[gtIndex - 1] == '/' ||
               span.IndexOf("</".AsSpan(), StringComparison.Ordinal) >= 0 ||
               span.StartsWith("<Project".AsSpan(), StringComparison.Ordinal) ||
               span.StartsWith("<Window".AsSpan(), StringComparison.Ordinal) ||
               span.StartsWith("<UserControl".AsSpan(), StringComparison.Ordinal) ||
               span.StartsWith("<Application".AsSpan(), StringComparison.Ordinal) ||
               span.StartsWith("<svg".AsSpan(), StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeJson(ReadOnlySpan<char> head)
    {
        if (head.Length < 2)
        {
            return false;
        }

        var afterOpen = head[1..].TrimStart();
        if (afterOpen.IsEmpty)
        {
            return false;
        }

        if (head[0] == '{')
        {
            return afterOpen[0] == '}' || afterOpen[0] == '"';
        }

        // '[' array: allow empty, string, number, nested object/array, boolean/null.
        var c = afterOpen[0];
        return c == ']' || c == '"' || c == '{' || c == '[' || c == '-' || char.IsDigit(c) ||
               afterOpen.StartsWith("true".AsSpan(), StringComparison.Ordinal) ||
               afterOpen.StartsWith("false".AsSpan(), StringComparison.Ordinal) ||
               afterOpen.StartsWith("null".AsSpan(), StringComparison.Ordinal);
    }
}
