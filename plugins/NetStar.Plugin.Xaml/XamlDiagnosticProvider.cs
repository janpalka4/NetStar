using NetStar.Sdk;

namespace NetStar.Plugin.Xaml;

public sealed class XamlDiagnosticProvider : IDiagnosticProvider
{
    public Task<DiagnosticResult> GetDiagnosticsAsync(IDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var text = document.GetText();
        var info = XamlDialectDetector.Analyze(document.FilePath, text);
        var diagnostics = Analyze(text, info);
        return Task.FromResult(new DiagnosticResult(document.Version, diagnostics));
    }

    internal static List<DiagnosticItem> Analyze(string text, XamlDocumentInfo info)
    {
        var diagnostics = new List<DiagnosticItem>();
        var stack = new Stack<(string Name, int Start, int Length)>();
        var i = 0;
        var len = text.Length;

        while (i < len)
        {
            if (text[i] != '<')
            {
                i++;
                continue;
            }

            // Comment
            if (Matches(text, i, "<!--"))
            {
                var end = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                if (end < 0)
                {
                    diagnostics.Add(new DiagnosticItem(
                        "XAML001",
                        "Unterminated XML comment.",
                        i,
                        Math.Min(4, len - i),
                        DiagnosticSeverity.Error));
                    break;
                }

                i = end + 3;
                continue;
            }

            // CDATA
            if (Matches(text, i, "<![CDATA["))
            {
                var end = text.IndexOf("]]>", i + 9, StringComparison.Ordinal);
                if (end < 0)
                {
                    diagnostics.Add(new DiagnosticItem(
                        "XAML002",
                        "Unterminated CDATA section.",
                        i,
                        Math.Min(9, len - i),
                        DiagnosticSeverity.Error));
                    break;
                }

                i = end + 3;
                continue;
            }

            // PI / Declaration
            if (i + 1 < len && (text[i + 1] == '?' || text[i + 1] == '!'))
            {
                var end = text.IndexOf('>', i + 2);
                i = end >= 0 ? end + 1 : len;
                continue;
            }

            var tagStart = i;
            var pos = i + 1;
            var isClosing = pos < len && text[pos] == '/';
            if (isClosing)
            {
                pos++;
            }

            var nameStart = pos;
            while (pos < len && IsNameChar(text[pos]))
            {
                pos++;
            }

            if (pos == nameStart)
            {
                i++;
                continue;
            }

            var tagName = text[nameStart..pos];

            // Unknown namespace prefix on element
            var tagColon = tagName.IndexOf(':');
            if (tagColon > 0)
            {
                var prefix = tagName[..tagColon];
                if (prefix != "xml" && prefix != "xmlns" && !info.Namespaces.ContainsKey(prefix))
                {
                    diagnostics.Add(new DiagnosticItem(
                        "XAML010",
                        $"Unknown XML namespace prefix '{prefix}'.",
                        nameStart,
                        prefix.Length,
                        DiagnosticSeverity.Error));
                }
            }

            i = pos;
            var seenAttrs = new HashSet<string>(StringComparer.Ordinal);
            var selfClosing = false;
            var closedBracket = false;

            while (i < len)
            {
                while (i < len && char.IsWhiteSpace(text[i]))
                {
                    i++;
                }

                if (i >= len)
                {
                    break;
                }

                if (text[i] == '>')
                {
                    closedBracket = true;
                    i++;
                    break;
                }

                if (text[i] == '/' && i + 1 < len && text[i + 1] == '>')
                {
                    selfClosing = true;
                    closedBracket = true;
                    i += 2;
                    break;
                }

                var attrStart = i;
                while (i < len && IsNameChar(text[i]))
                {
                    i++;
                }

                if (i == attrStart)
                {
                    i++;
                    continue;
                }

                var attrName = text[attrStart..i];

                // Duplicate attribute check
                if (!seenAttrs.Add(attrName))
                {
                    diagnostics.Add(new DiagnosticItem(
                        "XAML004",
                        $"Duplicate attribute '{attrName}' on element '<{tagName}>'.",
                        attrStart,
                        attrName.Length,
                        DiagnosticSeverity.Error));
                }

                // Unknown namespace prefix on attribute
                var attrColon = attrName.IndexOf(':');
                if (attrColon > 0)
                {
                    var prefix = attrName[..attrColon];
                    if (prefix != "xml" && prefix != "xmlns" && !info.Namespaces.ContainsKey(prefix))
                    {
                        diagnostics.Add(new DiagnosticItem(
                            "XAML010",
                            $"Unknown XML namespace prefix '{prefix}'.",
                            attrStart,
                            prefix.Length,
                            DiagnosticSeverity.Error));
                    }
                }

                // Dialect-specific checks
                if (info.Dialect == XamlDialect.Avalonia && attrName == "Visibility")
                {
                    diagnostics.Add(new DiagnosticItem(
                        "AXAML001",
                        "WPF property 'Visibility' is not used in Avalonia. Use 'IsVisible=\"True/False\"' instead.",
                        attrStart,
                        attrName.Length,
                        DiagnosticSeverity.Warning));
                }
                else if (info.Dialect == XamlDialect.Wpf && attrName is "Classes" or "x:CompileBindings" or "x:DataType")
                {
                    diagnostics.Add(new DiagnosticItem(
                        "WPF001",
                        $"'{attrName}' is an Avalonia-specific attribute and may not be valid in WPF XAML.",
                        attrStart,
                        attrName.Length,
                        DiagnosticSeverity.Warning));
                }

                while (i < len && char.IsWhiteSpace(text[i]))
                {
                    i++;
                }

                if (i < len && text[i] == '=')
                {
                    i++;
                    while (i < len && char.IsWhiteSpace(text[i]))
                    {
                        i++;
                    }

                    if (i < len && (text[i] == '"' || text[i] == '\''))
                    {
                        var quote = text[i];
                        var valStart = i + 1;
                        var valEnd = text.IndexOf(quote, valStart);
                        if (valEnd < 0)
                        {
                            diagnostics.Add(new DiagnosticItem(
                                "XAML005",
                                $"Unterminated attribute value for '{attrName}'.",
                                i,
                                len - i,
                                DiagnosticSeverity.Error));
                            i = len;
                            break;
                        }

                        // Check unbalanced braces in markup extension
                        var val = text.AsSpan(valStart, valEnd - valStart);
                        var trimmedVal = val.TrimStart();
                        if (trimmedVal.StartsWith('{') && !trimmedVal.StartsWith("{}"))
                        {
                            var depth = 0;
                            for (var k = 0; k < val.Length; k++)
                            {
                                if (val[k] == '{')
                                {
                                    depth++;
                                }
                                else if (val[k] == '}')
                                {
                                    depth--;
                                }
                            }

                            if (depth != 0)
                            {
                                diagnostics.Add(new DiagnosticItem(
                                    "XAML006",
                                    $"Unbalanced braces in markup extension on '{attrName}'.",
                                    valStart,
                                    Math.Max(1, valEnd - valStart),
                                    DiagnosticSeverity.Error));
                            }
                        }

                        i = valEnd + 1;
                    }
                }
            }

            if (!closedBracket)
            {
                diagnostics.Add(new DiagnosticItem(
                    "XAML007",
                    $"Unclosed tag '<{tagName}'.",
                    tagStart,
                    Math.Max(1, Math.Min(tagName.Length + 1, len - tagStart)),
                    DiagnosticSeverity.Error));
                break;
            }

            if (isClosing)
            {
                if (stack.Count == 0)
                {
                    diagnostics.Add(new DiagnosticItem(
                        "XAML008",
                        $"Unexpected closing tag '</{tagName}>'.",
                        nameStart,
                        tagName.Length,
                        DiagnosticSeverity.Error));
                }
                else
                {
                    var expected = stack.Peek();
                    if (expected.Name.Equals(tagName, StringComparison.Ordinal))
                    {
                        stack.Pop();
                    }
                    else
                    {
                        diagnostics.Add(new DiagnosticItem(
                            "XAML009",
                            $"Mismatched closing tag '</{tagName}>'; expected '</{expected.Name}>'.",
                            nameStart,
                            tagName.Length,
                            DiagnosticSeverity.Error));
                    }
                }
            }
            else if (!selfClosing)
            {
                stack.Push((tagName, nameStart, tagName.Length));
            }
        }

        while (stack.Count > 0)
        {
            var unclosed = stack.Pop();
            diagnostics.Add(new DiagnosticItem(
                "XAML003",
                $"Unclosed element '<{unclosed.Name}>'.",
                unclosed.Start,
                unclosed.Length,
                DiagnosticSeverity.Error));
        }

        return diagnostics;
    }

    private static bool Matches(string text, int index, string value) =>
        index + value.Length <= text.Length &&
        string.CompareOrdinal(text, index, value, 0, value.Length) == 0;

    private static bool IsNameChar(char c) =>
        char.IsLetterOrDigit(c) || c is '_' or '-' or ':' or '.';
}
