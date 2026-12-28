using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Rychlý synchronní lexer pro C# (Vrstva 0).
/// Zvýrazňuje běžné tokeny okamžitě při psaní (klíčová slova, řetězce, čísla, komentáře),
/// aniž by blokoval UI vlákno Roslyn analýzou.
/// </summary>
public sealed class CSharpSyntaxHighlighter : ISyntaxHighlightProvider
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        // Standardní C# klíčová slova
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked",
        "class", "const", "continue", "decimal", "default", "delegate", "do", "double", "else",
        "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for",
        "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
        "long", "namespace", "new", "null", "object", "operator", "out", "override", "params",
        "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
        "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true",
        "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual",
        "void", "volatile", "while",

        // Častá kontextová klíčová slova
        "add", "and", "async", "await", "dynamic", "file", "from", "get", "global", "init",
        "let", "nameof", "not", "or", "partial", "record", "remove", "required", "scoped",
        "select", "set", "value", "var", "when", "where", "with", "yield"
    };

    public IReadOnlyList<HighlightSpan> GetSyntaxHighlights(IDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Tokenize(document.GetText());
    }

    public static IReadOnlyList<HighlightSpan> Tokenize(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var spans = new List<HighlightSpan>();
        var i = 0;
        var length = text.Length;

        while (i < length)
        {
            var c = text[i];

            // .NET 10+ file-based app directive (#:package, #:sdk, #:property, #:project)
            if (c == '#' && i + 1 < length && text[i + 1] == ':' && IsStartOfLine(text, i))
            {
                i = ReadFileBasedDirective(text, i, spans);
                continue;
            }

            // Jednořádkový komentář (// ... nebo /// ...)
            if (c == '/' && i + 1 < length && text[i + 1] == '/')
            {
                var start = i;
                i += 2;
                while (i < length && text[i] is not '\n' and not '\r')
                {
                    i++;
                }

                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Comment));
                continue;
            }

            // Víceřádkový komentář (/* ... */)
            if (c == '/' && i + 1 < length && text[i + 1] == '*')
            {
                var start = i;
                i += 2;
                while (i + 1 < length && !(text[i] == '*' && text[i + 1] == '/'))
                {
                    i++;
                }

                i = i + 1 < length ? i + 2 : length;
                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Comment));
                continue;
            }

            // Raw string literal (""" ... """) včetně případného interpolačního prefixu ($""" ...)
            if (TryReadRawString(text, i, out var rawEnd))
            {
                spans.Add(new HighlightSpan(i, rawEnd - i, HighlightClassifications.String));
                i = rawEnd;
                continue;
            }

            // Verbatim string (@"...", $@"...", @$"...")
            if (TryReadVerbatimStringPrefix(text, i, out var verbatimPrefixLen))
            {
                var start = i;
                i += verbatimPrefixLen;
                while (i < length)
                {
                    if (text[i] == '"')
                    {
                        if (i + 1 < length && text[i + 1] == '"')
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

            // Běžný nebo interpolovaný řetězec ("..." nebo $"...")
            if (c == '"' || (c == '$' && i + 1 < length && text[i + 1] == '"'))
            {
                var start = i;
                i += c == '$' ? 2 : 1;
                while (i < length)
                {
                    var sc = text[i];
                    if (sc == '\\' && i + 1 < length)
                    {
                        i += 2;
                        continue;
                    }

                    if (sc == '"')
                    {
                        i++;
                        break;
                    }

                    if (sc is '\n' or '\r')
                    {
                        break;
                    }

                    i++;
                }

                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.String));
                continue;
            }

            // Znakový literál ('a', '\n')
            if (c == '\'')
            {
                var start = i;
                i++;
                while (i < length)
                {
                    var cc = text[i];
                    if (cc == '\\' && i + 1 < length)
                    {
                        i += 2;
                        continue;
                    }

                    if (cc == '\'')
                    {
                        i++;
                        break;
                    }

                    if (cc is '\n' or '\r')
                    {
                        break;
                    }

                    i++;
                }

                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.String));
                continue;
            }

            // Číselný literál
            if (char.IsAsciiDigit(c))
            {
                var start = i;
                i = ReadNumber(text, i);
                spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Number));
                continue;
            }

            // Verbatim identifikátor (@class apod.) — není klíčové slovo
            if (c == '@' && i + 1 < length && IsIdentifierStart(text[i + 1]))
            {
                i += 2;
                while (i < length && IsIdentifierPart(text[i]))
                {
                    i++;
                }

                continue;
            }

            // Identifikátor / klíčové slovo
            if (IsIdentifierStart(c))
            {
                var start = i;
                i++;
                while (i < length && IsIdentifierPart(text[i]))
                {
                    i++;
                }

                var word = text[start..i];
                if (Keywords.Contains(word))
                {
                    spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Keyword));
                }

                continue;
            }

            i++;
        }

        return spans;
    }

    private static bool IsStartOfLine(string text, int index)
    {
        for (var j = index - 1; j >= 0; j--)
        {
            var ch = text[j];
            if (ch is '\n' or '\r')
            {
                return true;
            }

            if (ch is not ' ' and not '\t')
            {
                return false;
            }
        }

        return true;
    }

    internal static void AddFileBasedDirectiveSpans(string directiveText, int baseOffset, List<HighlightSpan> spans)
    {
        if (string.IsNullOrEmpty(directiveText) || !directiveText.StartsWith("#:", StringComparison.Ordinal))
        {
            return;
        }

        var temp = new List<HighlightSpan>(2);
        ReadFileBasedDirective(directiveText, 0, temp);
        foreach (var span in temp)
        {
            spans.Add(new HighlightSpan(baseOffset + span.Start, span.Length, span.Classification));
        }
    }

    private static int ReadFileBasedDirective(string text, int start, List<HighlightSpan> spans)
    {
        var i = start + 2; // skip "#:"
        var length = text.Length;

        while (i < length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '-'))
        {
            i++;
        }

        spans.Add(new HighlightSpan(start, i - start, HighlightClassifications.Keyword));

        while (i < length && text[i] is ' ' or '\t')
        {
            i++;
        }

        var argStart = i;
        while (i < length && text[i] is not '\n' and not '\r')
        {
            i++;
        }

        var argEnd = i;
        while (argEnd > argStart && text[argEnd - 1] is ' ' or '\t')
        {
            argEnd--;
        }

        if (argEnd > argStart)
        {
            spans.Add(new HighlightSpan(argStart, argEnd - argStart, HighlightClassifications.String));
        }

        return i;
    }

    private static bool TryReadVerbatimStringPrefix(string text, int index, out int prefixLength)
    {
        var length = text.Length;
        if (text[index] == '@' && index + 1 < length && text[index + 1] == '"')
        {
            prefixLength = 2;
            return true;
        }

        if (index + 2 < length &&
            ((text[index] == '$' && text[index + 1] == '@' && text[index + 2] == '"') ||
             (text[index] == '@' && text[index + 1] == '$' && text[index + 2] == '"')))
        {
            prefixLength = 3;
            return true;
        }

        prefixLength = 0;
        return false;
    }

    private static bool TryReadRawString(string text, int index, out int endIndex)
    {
        var length = text.Length;
        var pos = index;
        while (pos < length && text[pos] == '$')
        {
            pos++;
        }

        var quoteStart = pos;
        while (pos < length && text[pos] == '"')
        {
            pos++;
        }

        var quoteCount = pos - quoteStart;
        if (quoteCount < 3)
        {
            endIndex = index;
            return false;
        }

        while (pos < length)
        {
            if (text[pos] == '"')
            {
                var closeStart = pos;
                while (pos < length && text[pos] == '"')
                {
                    pos++;
                }

                if (pos - closeStart >= quoteCount)
                {
                    endIndex = pos;
                    return true;
                }

                continue;
            }

            pos++;
        }

        endIndex = length;
        return true;
    }

    private static int ReadNumber(string text, int start)
    {
        var i = start;
        var length = text.Length;

        if (text[i] == '0' && i + 1 < length)
        {
            var next = text[i + 1];
            if (next is 'x' or 'X')
            {
                i += 2;
                while (i < length && (IsHexDigit(text[i]) || text[i] == '_'))
                {
                    i++;
                }

                return ConsumeNumericSuffix(text, i);
            }

            if (next is 'b' or 'B')
            {
                i += 2;
                while (i < length && text[i] is '0' or '1' or '_')
                {
                    i++;
                }

                return ConsumeNumericSuffix(text, i);
            }
        }

        while (i < length && (char.IsAsciiDigit(text[i]) || text[i] == '_'))
        {
            i++;
        }

        if (i + 1 < length && text[i] == '.' && char.IsAsciiDigit(text[i + 1]))
        {
            i++;
            while (i < length && (char.IsAsciiDigit(text[i]) || text[i] == '_'))
            {
                i++;
            }
        }

        if (i < length && text[i] is 'e' or 'E')
        {
            var exp = i + 1;
            if (exp < length && text[exp] is '+' or '-')
            {
                exp++;
            }

            if (exp < length && char.IsAsciiDigit(text[exp]))
            {
                i = exp;
                while (i < length && (char.IsAsciiDigit(text[i]) || text[i] == '_'))
                {
                    i++;
                }
            }
        }

        return ConsumeNumericSuffix(text, i);
    }

    private static int ConsumeNumericSuffix(string text, int i)
    {
        var length = text.Length;
        while (i < length && text[i] is 'u' or 'U' or 'l' or 'L' or 'f' or 'F' or 'd' or 'D' or 'm' or 'M')
        {
            i++;
        }

        return i;
    }

    private static bool IsHexDigit(char c) =>
        char.IsAsciiDigit(c) || c is (>= 'a' and <= 'f') or (>= 'A' and <= 'F');

    private static bool IsIdentifierStart(char c) =>
        char.IsLetter(c) || c == '_';

    private static bool IsIdentifierPart(char c) =>
        char.IsLetterOrDigit(c) || c == '_';
}
