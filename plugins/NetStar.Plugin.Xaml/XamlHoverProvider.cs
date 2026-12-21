using NetStar.Sdk;

namespace NetStar.Plugin.Xaml;

public sealed class XamlHoverProvider : IHoverProvider
{
    public Task<HoverResult?> GetHoverAsync(IDocument document, int position, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var text = document.GetText();
        if (text.Length == 0 || position < 0 || position >= text.Length)
        {
            return Task.FromResult<HoverResult?>(null);
        }

        var (word, start, length) = ExtractTokenAt(text, position);
        if (string.IsNullOrEmpty(word))
        {
            return Task.FromResult<HoverResult?>(null);
        }

        var info = XamlDialectDetector.Analyze(document.FilePath, text);
        var metadata = XamlAssemblyMetadataIndex.ForDocument(document.FilePath);
        var result = ResolveHover(word, info, metadata, start, length);
        return Task.FromResult(result);
    }

    internal static HoverResult? ResolveHover(
        string token,
        XamlDocumentInfo info,
        XamlAssemblyMetadataIndex? metadata,
        int start,
        int length)
    {
        var dialect = info.Dialect;
        var dialectLabel = dialect switch
        {
            XamlDialect.Avalonia => "Avalonia AXAML",
            XamlDialect.Wpf => "WPF XAML",
            _ => "XAML"
        };

        // 1. Markup extension
        var ext = XamlSchemaCatalog.FindMarkupExtension(token, dialect);
        if (ext is not null)
        {
            return new HoverResult($"{{{ext.Name}}} ({dialectLabel} Markup Extension)\n{ext.Description}", start, length);
        }

        // 2. x: / d: / mc: / xmlns directive
        var directive = XamlSchemaCatalog.XDirectives.FirstOrDefault(d => d.Name.Equals(token, StringComparison.Ordinal));
        if (directive is not null)
        {
            return new HoverResult($"{directive.Name} : {directive.TypeName}\n{directive.Description}", start, length);
        }

        // 3. Attached property (Owner.Property)
        var dot = token.IndexOf('.');
        if (dot > 0 && dot + 1 < token.Length)
        {
            var owner = token[..dot];
            var propName = token[(dot + 1)..];
            if (XamlSchemaCatalog.AttachedProperties.TryGetValue(owner, out var attachedList))
            {
                var attached = attachedList.FirstOrDefault(p => p.Name.Equals(propName, StringComparison.Ordinal));
                if (attached is not null)
                {
                    var valuesHint = attached.Values is { Count: > 0 }
                        ? $"\nValues: {string.Join(", ", attached.Values)}"
                        : string.Empty;
                    return new HoverResult($"{owner}.{attached.Name} : {attached.TypeName} (Attached Property)\n{attached.Description}{valuesHint}", start, length);
                }
            }

            if (metadata is not null)
            {
                var (ownerNs, ownerLocal) = SplitPrefix(owner, info.Namespaces);
                var attached = metadata.GetAttachedProperties(ownerLocal, ownerNs)
                    .FirstOrDefault(p => p.Name.Equals(propName, StringComparison.Ordinal));
                if (attached is not null)
                {
                    var summary = string.IsNullOrEmpty(attached.Summary) ? string.Empty : $"\n{attached.Summary}";
                    return new HoverResult($"{owner}.{attached.Name} : {attached.TypeName} (Attached Property){summary}", start, length);
                }
            }
        }

        // 4. Element (built-in catalog or indexed assembly metadata with XML docs)
        var (xmlNs, shortName) = SplitPrefix(token, info.Namespaces);
        if (XamlSchemaCatalog.Elements.TryGetValue(shortName, out var elem))
        {
            var baseInfo = string.IsNullOrEmpty(elem.BaseType) ? string.Empty : $" : {elem.BaseType}";
            var summary = elem.Description;
            if (metadata is not null)
            {
                var metaType = metadata.FindType(shortName, xmlNs);
                if (!string.IsNullOrEmpty(metaType?.Summary))
                {
                    summary = metaType.Summary;
                }
            }

            return new HoverResult($"<{elem.Name}>{baseInfo} ({dialectLabel})\n{summary}", start, length);
        }

        if (metadata is not null)
        {
            var metaType = metadata.FindType(shortName, xmlNs);
            if (metaType is not null)
            {
                var baseInfo = string.IsNullOrEmpty(metaType.BaseTypeShortName) ? string.Empty : $" : {metaType.BaseTypeShortName}";
                var summary = string.IsNullOrEmpty(metaType.Summary) ? $"{metaType.FullName} ({metaType.AssemblyName})" : metaType.Summary;
                return new HoverResult($"<{metaType.Name}>{baseInfo} ({metaType.AssemblyName})\n{summary}", start, length);
            }
        }

        // 5. Common property lookup
        foreach (var element in XamlSchemaCatalog.Elements.Values)
        {
            var prop = element.Properties?.FirstOrDefault(p =>
                p.Name.Equals(token, StringComparison.Ordinal) &&
                XamlSchemaCatalog.MatchesDialect(p.Dialects, dialect));
            if (prop is not null)
            {
                var valuesHint = prop.Values is { Count: > 0 }
                    ? $"\nValues: {string.Join(", ", prop.Values)}"
                    : string.Empty;
                return new HoverResult($"{prop.Name} : {prop.TypeName} ({element.Name})\n{prop.Description}{valuesHint}", start, length);
            }
        }

        return null;
    }

    private static (string? XmlNamespace, string LocalName) SplitPrefix(
        string name,
        IReadOnlyDictionary<string, string> namespaces)
    {
        var colon = name.IndexOf(':');
        if (colon > 0)
        {
            var prefix = name[..colon];
            var local = name[(colon + 1)..];
            return namespaces.TryGetValue(prefix, out var uri) ? (uri, local) : (null, local);
        }

        return namespaces.TryGetValue(string.Empty, out var defaultUri)
            ? (defaultUri, name)
            : (null, name);
    }

    private static (string Token, int Start, int Length) ExtractTokenAt(string text, int position)
    {
        var start = position;
        while (start > 0 && IsNameChar(text[start - 1]))
        {
            start--;
        }

        var end = position;
        while (end < text.Length && IsNameChar(text[end]))
        {
            end++;
        }

        return (text[start..end], start, end - start);
    }

    private static bool IsNameChar(char c) =>
        char.IsLetterOrDigit(c) || c is '_' or '-' or ':' or '.';
}
