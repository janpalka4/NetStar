using NetStar.Sdk;

namespace NetStar.Plugin.Xaml;

public sealed class XamlCompletionProvider : ICompletionProvider
{
    public Task<IReadOnlyList<CompletionItem>> GetCompletionsAsync(
        IDocument document,
        int position,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var text = document.GetText();
        var clampedPos = Math.Clamp(position, 0, text.Length);
        var info = XamlDialectDetector.Analyze(document.FilePath, text);
        var metadata = XamlAssemblyMetadataIndex.ForDocument(document.FilePath);
        var items = ComputeCompletions(text, clampedPos, info, document.FilePath, metadata);
        return Task.FromResult<IReadOnlyList<CompletionItem>>(items);
    }

    internal static List<CompletionItem> ComputeCompletions(
        string text,
        int position,
        XamlDocumentInfo info,
        string? filePath,
        XamlAssemblyMetadataIndex? metadata = null)
    {
        var context = AnalyzeCursorContext(text, position);
        var dialect = info.Dialect;

        return context.Kind switch
        {
            CursorKind.ClosingTag => GetClosingTagCompletions(context),
            CursorKind.OpeningTagName => GetOpeningTagCompletions(context, info, metadata),
            CursorKind.AttributeName => GetAttributeNameCompletions(context, info, metadata),
            CursorKind.AttributeValue => GetAttributeValueCompletions(context, info, filePath, metadata),
            CursorKind.MarkupExtensionName => GetMarkupExtensionNameCompletions(context, dialect),
            CursorKind.MarkupExtensionParam => GetMarkupExtensionParamCompletions(context, dialect),
            CursorKind.MarkupExtensionValue => GetMarkupExtensionValueCompletions(context, info, filePath, metadata),
            _ => []
        };
    }

    private static List<CompletionItem> GetClosingTagCompletions(CursorContext ctx)
    {
        if (string.IsNullOrEmpty(ctx.ParentElement))
        {
            return [];
        }

        return [new CompletionItem(ctx.ParentElement, ctx.ParentElement + ">", "Close open element")];
    }

    private static List<CompletionItem> GetOpeningTagCompletions(
        CursorContext ctx,
        XamlDocumentInfo info,
        XamlAssemblyMetadataIndex? metadata)
    {
        var dialect = info.Dialect;
        var results = new List<CompletionItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var prefix = ctx.Prefix;

        // Property element syntax after "<Grid." or similar
        var dotIdx = prefix.IndexOf('.');
        if (dotIdx > 0)
        {
            var owner = prefix[..dotIdx];
            var propPrefix = prefix[(dotIdx + 1)..];
            foreach (var prop in XamlSchemaCatalog.GetPropertiesForElement(owner, dialect))
            {
                if (MatchesPrefix(prop.Name, propPrefix) && seen.Add(prop.Name))
                {
                    results.Add(new CompletionItem(
                        $"{owner}.{prop.Name}",
                        prop.Name,
                        $"{prop.TypeName} — {prop.Description}"));
                }
            }

            if (metadata is not null)
            {
                var (ownerNs, ownerLocal) = SplitXmlPrefix(owner, info.Namespaces);
                foreach (var prop in metadata.GetAllProperties(ownerLocal, ownerNs))
                {
                    if (MatchesPrefix(prop.Name, propPrefix) && seen.Add(prop.Name))
                    {
                        var detail = string.IsNullOrEmpty(prop.Summary) ? prop.TypeName : $"{prop.TypeName} — {prop.Summary}";
                        results.Add(new CompletionItem($"{owner}.{prop.Name}", prop.Name, detail));
                    }
                }
            }

            return results.OrderBy(i => i.Label, StringComparer.Ordinal).ToList();
        }

        // Prefixed tag name like "<local:My..."
        var colonIdx = prefix.IndexOf(':');
        if (colonIdx > 0 && metadata is not null)
        {
            var nsPrefix = prefix[..colonIdx];
            var localPrefix = prefix[(colonIdx + 1)..];
            if (info.Namespaces.TryGetValue(nsPrefix, out var mappedUri))
            {
                foreach (var type in metadata.GetTypesForXmlNamespace(mappedUri, localPrefix))
                {
                    if (seen.Add(type.Name))
                    {
                        var detail = string.IsNullOrEmpty(type.Summary)
                            ? $"{type.Namespace} ({type.AssemblyName})"
                            : $"{type.Summary} ({type.AssemblyName})";
                        results.Add(new CompletionItem($"{nsPrefix}:{type.Name}", type.Name, detail));
                    }
                }
            }

            return results.OrderBy(i => i.Label, StringComparer.Ordinal).ToList();
        }

        // If inside a parent element, suggest its property elements too when user hasn't typed a different prefix
        if (!string.IsNullOrEmpty(ctx.ParentElement) && string.IsNullOrEmpty(prefix))
        {
            results.Add(new CompletionItem(
                $"{ctx.ParentElement}.Resources",
                $"{ctx.ParentElement}.Resources",
                "ResourceDictionary for this element"));
            if (dialect == XamlDialect.Avalonia)
            {
                results.Add(new CompletionItem(
                    $"{ctx.ParentElement}.Styles",
                    $"{ctx.ParentElement}.Styles",
                    "Local styles collection (Avalonia)"));
            }
            if (ctx.ParentElement == "Grid")
            {
                results.Add(new CompletionItem("Grid.RowDefinitions", "Grid.RowDefinitions", "Grid row definitions"));
                results.Add(new CompletionItem("Grid.ColumnDefinitions", "Grid.ColumnDefinitions", "Grid column definitions"));
            }
        }

        foreach (var element in XamlSchemaCatalog.GetElementsForDialect(dialect))
        {
            if (MatchesPrefix(element.Name, prefix) && seen.Add(element.Name))
            {
                results.Add(new CompletionItem(
                    element.Name,
                    element.Name,
                    element.Description));
            }
        }

        // Merge types from referenced NuGet/project assemblies matching default xmlns
        if (metadata is not null && info.Namespaces.TryGetValue(string.Empty, out var defaultXmlns))
        {
            foreach (var type in metadata.GetTypesForXmlNamespace(defaultXmlns, prefix))
            {
                if (seen.Add(type.Name))
                {
                    var detail = string.IsNullOrEmpty(type.Summary)
                        ? $"{type.Namespace} ({type.AssemblyName})"
                        : $"{type.Summary} ({type.AssemblyName})";
                    results.Add(new CompletionItem(type.Name, type.Name, detail));
                }
            }
        }

        return results.OrderBy(i => i.Label, StringComparer.Ordinal).ToList();
    }

    private static List<CompletionItem> GetAttributeNameCompletions(
        CursorContext ctx,
        XamlDocumentInfo info,
        XamlAssemblyMetadataIndex? metadata)
    {
        var dialect = info.Dialect;
        var results = new List<CompletionItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var prefix = ctx.Prefix;

        // Attached property after "Grid." or "DockPanel."
        var dotIdx = prefix.IndexOf('.');
        if (dotIdx > 0)
        {
            var owner = prefix[..dotIdx];
            var propPrefix = prefix[(dotIdx + 1)..];
            if (XamlSchemaCatalog.AttachedProperties.TryGetValue(owner, out var attachedList))
            {
                foreach (var prop in attachedList)
                {
                    if (XamlSchemaCatalog.MatchesDialect(prop.Dialects, dialect) &&
                        MatchesPrefix(prop.Name, propPrefix) &&
                        !ctx.ExistingAttributes.Contains($"{owner}.{prop.Name}") &&
                        seen.Add(prop.Name))
                    {
                        results.Add(new CompletionItem(
                            $"{owner}.{prop.Name}",
                            $"{prop.Name}=\"\"",
                            $"{prop.TypeName} — {prop.Description}"));
                    }
                }
            }

            if (metadata is not null)
            {
                var (ownerNs, ownerLocal) = SplitXmlPrefix(owner, info.Namespaces);
                foreach (var prop in metadata.GetAttachedProperties(ownerLocal, ownerNs))
                {
                    if (MatchesPrefix(prop.Name, propPrefix) &&
                        !ctx.ExistingAttributes.Contains($"{owner}.{prop.Name}") &&
                        seen.Add(prop.Name))
                    {
                        var detail = string.IsNullOrEmpty(prop.Summary) ? $"{prop.TypeName} (attached)" : $"{prop.TypeName} — {prop.Summary}";
                        results.Add(new CompletionItem($"{owner}.{prop.Name}", $"{prop.Name}=\"\"", detail));
                    }
                }
            }

            return results.OrderBy(i => i.Label, StringComparer.Ordinal).ToList();
        }

        // Prefixed attribute after "x:", "d:", "mc:", "xmlns:"
        var colonIdx = prefix.IndexOf(':');
        if (colonIdx > 0)
        {
            var nsPrefix = prefix[..(colonIdx + 1)];
            var localPrefix = prefix[(colonIdx + 1)..];
            foreach (var dir in XamlSchemaCatalog.XDirectives)
            {
                if (dir.Name.StartsWith(nsPrefix, StringComparison.Ordinal) &&
                    XamlSchemaCatalog.MatchesDialect(dir.Dialects, dialect) &&
                    !ctx.ExistingAttributes.Contains(dir.Name))
                {
                    var localName = dir.Name[(colonIdx + 1)..];
                    if (MatchesPrefix(localName, localPrefix))
                    {
                        results.Add(new CompletionItem(dir.Name, $"{localName}=\"\"", $"{dir.TypeName} — {dir.Description}"));
                    }
                }
            }

            return results.OrderBy(i => i.Label, StringComparer.Ordinal).ToList();
        }

        // Element properties (including inherited)
        if (!string.IsNullOrEmpty(ctx.CurrentElement))
        {
            foreach (var prop in XamlSchemaCatalog.GetPropertiesForElement(ctx.CurrentElement, dialect))
            {
                if (MatchesPrefix(prop.Name, prefix) &&
                    !ctx.ExistingAttributes.Contains(prop.Name) &&
                    seen.Add(prop.Name))
                {
                    results.Add(new CompletionItem(prop.Name, $"{prop.Name}=\"\"", $"{prop.TypeName} — {prop.Description}"));
                }
            }

            if (metadata is not null)
            {
                var (elemNs, elemLocal) = SplitXmlPrefix(ctx.CurrentElement, info.Namespaces);
                foreach (var prop in metadata.GetAllProperties(elemLocal, elemNs))
                {
                    if (MatchesPrefix(prop.Name, prefix) &&
                        !ctx.ExistingAttributes.Contains(prop.Name) &&
                        seen.Add(prop.Name))
                    {
                        var detail = string.IsNullOrEmpty(prop.Summary) ? prop.TypeName : $"{prop.TypeName} — {prop.Summary}";
                        results.Add(new CompletionItem(prop.Name, $"{prop.Name}=\"\"", detail));
                    }
                }
            }
        }

        // Common attached property owners
        foreach (var owner in XamlSchemaCatalog.AttachedProperties.Keys)
        {
            if (MatchesPrefix(owner, prefix))
            {
                results.Add(new CompletionItem(owner + ".", owner + ".", $"Attached properties from {owner}"));
            }
        }

        // x:, d:, mc:, xmlns directives
        foreach (var dir in XamlSchemaCatalog.XDirectives)
        {
            if (XamlSchemaCatalog.MatchesDialect(dir.Dialects, dialect) &&
                MatchesPrefix(dir.Name, prefix) &&
                !ctx.ExistingAttributes.Contains(dir.Name) &&
                seen.Add(dir.Name))
            {
                results.Add(new CompletionItem(dir.Name, $"{dir.Name}=\"\"", $"{dir.TypeName} — {dir.Description}"));
            }
        }

        return results.OrderBy(i => i.Label, StringComparer.Ordinal).ToList();
    }

    private static List<CompletionItem> GetAttributeValueCompletions(
        CursorContext ctx,
        XamlDocumentInfo info,
        string? filePath,
        XamlAssemblyMetadataIndex? metadata)
    {
        var results = new List<CompletionItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var prop = XamlSchemaCatalog.FindProperty(ctx.CurrentElement ?? string.Empty, ctx.AttributeName ?? string.Empty, info.Dialect);
        if (prop is not null)
        {
            if (prop.Values is not null)
            {
                foreach (var val in prop.Values)
                {
                    if (MatchesPrefix(val, ctx.Prefix) && seen.Add(val))
                    {
                        results.Add(new CompletionItem(val, val, $"{prop.TypeName} value"));
                    }
                }
            }
            else if (prop.TypeName is "Brush" or "Color")
            {
                foreach (var color in XamlSchemaCatalog.GetCommonColors())
                {
                    if (MatchesPrefix(color, ctx.Prefix) && seen.Add(color))
                    {
                        results.Add(new CompletionItem(color, color, "Named color"));
                    }
                }
            }
            else if (prop.Name == "xmlns" && string.IsNullOrEmpty(ctx.Prefix))
            {
                if (info.Dialect == XamlDialect.Avalonia)
                {
                    results.Add(new CompletionItem(XamlDialectDetector.AvaloniaXmlns, XamlDialectDetector.AvaloniaXmlns, "Avalonia UI namespace"));
                }
                else
                {
                    results.Add(new CompletionItem(XamlDialectDetector.WpfPresentationXmlns, XamlDialectDetector.WpfPresentationXmlns, "WPF presentation namespace"));
                }
            }
            else if (prop.Name == "Source" && string.IsNullOrEmpty(ctx.Prefix))
            {
                if (info.Dialect == XamlDialect.Avalonia)
                {
                    results.Add(new CompletionItem("avares://", "avares://", "Avalonia embedded resource URI"));
                }
                else if (info.Dialect == XamlDialect.Wpf)
                {
                    results.Add(new CompletionItem("pack://application:,,,/", "pack://application:,,,/", "WPF pack URI"));
                }
            }
        }

        // Resolve enum/bool values from indexed assembly metadata (covers NuGet & custom controls)
        if (metadata is not null && !string.IsNullOrEmpty(ctx.CurrentElement) && !string.IsNullOrEmpty(ctx.AttributeName))
        {
            var (elemNs, elemLocal) = SplitXmlPrefix(ctx.CurrentElement, info.Namespaces);
            var indexedProp = metadata.GetAllProperties(elemLocal, elemNs)
                .FirstOrDefault(p => p.Name.Equals(ctx.AttributeName, StringComparison.Ordinal));
            if (indexedProp is not null)
            {
                if (indexedProp.TypeName is "bool" or "bool?")
                {
                    foreach (var b in new[] { "True", "False" })
                    {
                        if (MatchesPrefix(b, ctx.Prefix) && seen.Add(b))
                        {
                            results.Add(new CompletionItem(b, b, "Boolean value"));
                        }
                    }
                }
                else
                {
                    foreach (var enumVal in metadata.GetEnumValues(indexedProp.TypeName))
                    {
                        if (MatchesPrefix(enumVal, ctx.Prefix) && seen.Add(enumVal))
                        {
                            results.Add(new CompletionItem(enumVal, enumVal, $"{indexedProp.TypeName} value"));
                        }
                    }
                }
            }
        }

        // Also offer markup extension snippets when starting an attribute value
        if (string.IsNullOrEmpty(ctx.Prefix) || "{".StartsWith(ctx.Prefix, StringComparison.Ordinal))
        {
            results.Add(new CompletionItem("{Binding }", "{Binding }", "Data binding markup extension"));
            results.Add(new CompletionItem("{StaticResource }", "{StaticResource }", "Static resource lookup"));
            results.Add(new CompletionItem("{DynamicResource }", "{DynamicResource }", "Dynamic resource lookup"));
        }

        return results;
    }

    private static List<CompletionItem> GetMarkupExtensionNameCompletions(CursorContext ctx, XamlDialect dialect)
    {
        var results = new List<CompletionItem>();
        foreach (var ext in XamlSchemaCatalog.MarkupExtensions)
        {
            if (XamlSchemaCatalog.MatchesDialect(ext.Dialects, dialect) && MatchesPrefix(ext.Name, ctx.Prefix))
            {
                var insert = ext.Name.Contains(':') && ctx.Prefix.Contains(':')
                    ? ext.Name[(ext.Name.IndexOf(':') + 1)..]
                    : ext.Name;
                results.Add(new CompletionItem(ext.Name, insert, ext.Description));
            }
        }

        return results.OrderBy(i => i.Label, StringComparer.Ordinal).ToList();
    }

    private static List<CompletionItem> GetMarkupExtensionParamCompletions(CursorContext ctx, XamlDialect dialect)
    {
        var results = new List<CompletionItem>();
        var ext = XamlSchemaCatalog.FindMarkupExtension(ctx.MarkupExtensionName ?? string.Empty, dialect);
        if (ext?.Parameters is not null)
        {
            foreach (var p in ext.Parameters)
            {
                if (MatchesPrefix(p.Name, ctx.Prefix))
                {
                    results.Add(new CompletionItem(p.Name, p.Name + "=", $"{p.TypeName} — {p.Description}"));
                }
            }
        }

        return results.OrderBy(i => i.Label, StringComparer.Ordinal).ToList();
    }

    private static List<CompletionItem> GetMarkupExtensionValueCompletions(
        CursorContext ctx,
        XamlDocumentInfo info,
        string? filePath,
        XamlAssemblyMetadataIndex? metadata)
    {
        var results = new List<CompletionItem>();
        var extName = ctx.MarkupExtensionName;
        var paramName = ctx.MarkupParamName;

        // StaticResource / DynamicResource -> resource keys declared in document
        if (extName is "StaticResource" or "DynamicResource")
        {
            foreach (var key in info.ResourceKeys)
            {
                if (MatchesPrefix(key, ctx.Prefix))
                {
                    results.Add(new CompletionItem(key, key, "Resource key in document"));
                }
            }

            return results.OrderBy(i => i.Label, StringComparer.Ordinal).ToList();
        }

        // x:Reference or ElementName= -> named elements in document
        if (extName == "x:Reference" || paramName == "ElementName")
        {
            foreach (var name in info.NamedElements)
            {
                if (MatchesPrefix(name, ctx.Prefix))
                {
                    results.Add(new CompletionItem(name, name, "Named element in document"));
                }
            }

            return results.OrderBy(i => i.Label, StringComparer.Ordinal).ToList();
        }

        // Parameter enum values (e.g. Mode=TwoWay, UpdateSourceTrigger=PropertyChanged)
        var ext = XamlSchemaCatalog.FindMarkupExtension(extName ?? string.Empty, info.Dialect);
        if (!string.IsNullOrEmpty(paramName) && ext?.Parameters is not null)
        {
            var paramInfo = ext.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.Ordinal));
            if (paramInfo?.Values is not null)
            {
                foreach (var v in paramInfo.Values)
                {
                    if (MatchesPrefix(v, ctx.Prefix))
                    {
                        results.Add(new CompletionItem(v, v, $"{paramInfo.TypeName} value"));
                    }
                }

                return results;
            }
        }

        // Binding / CompiledBinding / ReflectionBinding path -> ViewModel members if x:DataType / d:DataContext is set
        if (extName is "Binding" or "CompiledBinding" or "ReflectionBinding" &&
            (string.IsNullOrEmpty(paramName) || paramName == "Path"))
        {
            var seenMembers = new HashSet<string>(StringComparer.Ordinal);
            if (!string.IsNullOrWhiteSpace(info.DataContextType))
            {
                if (!string.IsNullOrWhiteSpace(filePath))
                {
                    foreach (var member in XamlProjectSymbolScanner.FindMembersForType(filePath, info.DataContextType))
                    {
                        if (MatchesPrefix(member.Name, ctx.Prefix) && seenMembers.Add(member.Name))
                        {
                            var kind = member.IsCommand ? "Command" : "Property";
                            results.Add(new CompletionItem(member.Name, member.Name, $"{kind}: {member.TypeName}"));
                        }
                    }
                }

                if (metadata is not null)
                {
                    var (dtNs, dtLocal) = SplitXmlPrefix(info.DataContextType, info.Namespaces);
                    foreach (var prop in metadata.GetAllProperties(dtLocal, dtNs))
                    {
                        if (MatchesPrefix(prop.Name, ctx.Prefix) && seenMembers.Add(prop.Name))
                        {
                            var detail = string.IsNullOrEmpty(prop.Summary) ? prop.TypeName : $"{prop.TypeName} — {prop.Summary}";
                            results.Add(new CompletionItem(prop.Name, prop.Name, detail));
                        }
                    }
                }
            }

            // Also suggest binding parameters when no '=' yet
            if (string.IsNullOrEmpty(paramName) && ext?.Parameters is not null)
            {
                foreach (var p in ext.Parameters)
                {
                    if (MatchesPrefix(p.Name, ctx.Prefix))
                    {
                        results.Add(new CompletionItem(p.Name, p.Name + "=", $"{p.TypeName} — {p.Description}"));
                    }
                }
            }
        }

        return results;
    }

    private static (string? XmlNamespace, string LocalName) SplitXmlPrefix(
        string qualifiedName,
        IReadOnlyDictionary<string, string> namespaces)
    {
        var colon = qualifiedName.IndexOf(':');
        if (colon > 0)
        {
            var prefix = qualifiedName[..colon];
            var local = qualifiedName[(colon + 1)..];
            return namespaces.TryGetValue(prefix, out var uri) ? (uri, local) : (null, local);
        }

        return namespaces.TryGetValue(string.Empty, out var defaultUri)
            ? (defaultUri, qualifiedName)
            : (null, qualifiedName);
    }

    private static bool MatchesPrefix(string candidate, string prefix) =>
        string.IsNullOrEmpty(prefix) || candidate.Contains(prefix, StringComparison.OrdinalIgnoreCase);

    private enum CursorKind
    {
        None,
        OpeningTagName,
        ClosingTag,
        AttributeName,
        AttributeValue,
        MarkupExtensionName,
        MarkupExtensionParam,
        MarkupExtensionValue
    }

    private sealed class CursorContext
    {
        public CursorKind Kind { get; init; }
        public string Prefix { get; init; } = string.Empty;
        public string? CurrentElement { get; init; }
        public string? ParentElement { get; init; }
        public string? AttributeName { get; init; }
        public string? MarkupExtensionName { get; init; }
        public string? MarkupParamName { get; init; }
        public HashSet<string> ExistingAttributes { get; init; } = new(StringComparer.Ordinal);
    }

    private static CursorContext AnalyzeCursorContext(string text, int position)
    {
        // Track parent element stack up to the last '<' before position
        var lastLt = text.LastIndexOf('<', Math.Max(0, position - 1));
        if (lastLt < 0)
        {
            return new CursorContext { Kind = CursorKind.None };
        }

        var parentElement = FindCurrentOpenParent(text, lastLt);

        // If there's a '>' between lastLt and position, cursor is in text content
        var betweenGt = text.LastIndexOf('>', Math.Max(0, position - 1));
        if (betweenGt > lastLt)
        {
            return new CursorContext { Kind = CursorKind.None, ParentElement = parentElement };
        }

        var tagContent = text.Substring(lastLt + 1, position - (lastLt + 1));

        // Closing tag: </...
        if (tagContent.StartsWith('/'))
        {
            return new CursorContext
            {
                Kind = CursorKind.ClosingTag,
                Prefix = tagContent[1..].TrimStart(),
                ParentElement = parentElement
            };
        }

        // Ignore comments, PI, declarations
        if (tagContent.StartsWith('!') || tagContent.StartsWith('?'))
        {
            return new CursorContext { Kind = CursorKind.None };
        }

        // Find element name
        var i = 0;
        while (i < tagContent.Length && IsNameChar(tagContent[i]))
        {
            i++;
        }

        if (i == tagContent.Length)
        {
            // Still typing the opening tag name
            return new CursorContext
            {
                Kind = CursorKind.OpeningTagName,
                Prefix = tagContent,
                ParentElement = parentElement
            };
        }

        var currentElement = tagContent[..i];
        var rest = tagContent[i..];

        // Scan attributes in 'rest' to determine if cursor is inside a quote or typing an attribute name
        var existingAttrs = new HashSet<string>(StringComparer.Ordinal);
        string? currentAttr = null;
        var inQuote = false;
        char quoteChar = '\0';
        var quoteStart = -1;

        var r = 0;
        while (r < rest.Length)
        {
            if (inQuote)
            {
                if (rest[r] == quoteChar)
                {
                    inQuote = false;
                    currentAttr = null;
                }

                r++;
                continue;
            }

            if (char.IsWhiteSpace(rest[r]))
            {
                r++;
                continue;
            }

            var aStart = r;
            while (r < rest.Length && IsNameChar(rest[r]))
            {
                r++;
            }

            if (r == aStart)
            {
                r++;
                continue;
            }

            var attrName = rest[aStart..r];
            var wsEnd = r;
            while (wsEnd < rest.Length && char.IsWhiteSpace(rest[wsEnd]))
            {
                wsEnd++;
            }

            if (wsEnd < rest.Length && rest[wsEnd] == '=')
            {
                existingAttrs.Add(attrName);
                r = wsEnd + 1;
                while (r < rest.Length && char.IsWhiteSpace(rest[r]))
                {
                    r++;
                }

                if (r < rest.Length && (rest[r] == '"' || rest[r] == '\''))
                {
                    inQuote = true;
                    quoteChar = rest[r];
                    currentAttr = attrName;
                    quoteStart = r + 1;
                    r++;
                }
            }
            else if (r == rest.Length)
            {
                // Typing this attribute name right now
                return new CursorContext
                {
                    Kind = CursorKind.AttributeName,
                    Prefix = attrName,
                    CurrentElement = currentElement,
                    ParentElement = parentElement,
                    ExistingAttributes = existingAttrs
                };
            }
            else
            {
                existingAttrs.Add(attrName);
            }
        }

        if (inQuote && currentAttr is not null && quoteStart >= 0)
        {
            var valBeforeCursor = rest[quoteStart..];
            var trimmed = valBeforeCursor.TrimStart();
            if (trimmed.StartsWith('{') && !trimmed.Contains('}'))
            {
                return AnalyzeMarkupExtensionContext(trimmed[1..], currentElement, currentAttr, parentElement);
            }

            return new CursorContext
            {
                Kind = CursorKind.AttributeValue,
                Prefix = valBeforeCursor,
                CurrentElement = currentElement,
                ParentElement = parentElement,
                AttributeName = currentAttr,
                ExistingAttributes = existingAttrs
            };
        }

        // Cursor is in whitespace inside the opening tag
        return new CursorContext
        {
            Kind = CursorKind.AttributeName,
            Prefix = string.Empty,
            CurrentElement = currentElement,
            ParentElement = parentElement,
            ExistingAttributes = existingAttrs
        };
    }

    private static CursorContext AnalyzeMarkupExtensionContext(
        string insideBrace,
        string currentElement,
        string currentAttr,
        string? parentElement)
    {
        var trimmed = insideBrace.TrimStart();
        var firstSpace = trimmed.IndexOfAny([' ', '\t', ',']);
        if (firstSpace < 0)
        {
            return new CursorContext
            {
                Kind = CursorKind.MarkupExtensionName,
                Prefix = trimmed,
                CurrentElement = currentElement,
                AttributeName = currentAttr,
                ParentElement = parentElement
            };
        }

        var extName = trimmed[..firstSpace];
        var args = trimmed[firstSpace..];

        // Split by last ',' to find current argument
        var lastComma = args.LastIndexOf(',');
        var currentArg = (lastComma >= 0 ? args[(lastComma + 1)..] : args).TrimStart();

        var eqIdx = currentArg.IndexOf('=');
        if (eqIdx >= 0)
        {
            var paramName = currentArg[..eqIdx].Trim();
            var valuePrefix = currentArg[(eqIdx + 1)..].TrimStart();
            return new CursorContext
            {
                Kind = CursorKind.MarkupExtensionValue,
                Prefix = valuePrefix,
                CurrentElement = currentElement,
                AttributeName = currentAttr,
                ParentElement = parentElement,
                MarkupExtensionName = extName,
                MarkupParamName = paramName
            };
        }

        // First positional argument in Binding/StaticResource/DynamicResource/x:Reference
        if (lastComma < 0 && extName is "Binding" or "CompiledBinding" or "ReflectionBinding" or "StaticResource" or "DynamicResource" or "x:Reference")
        {
            return new CursorContext
            {
                Kind = CursorKind.MarkupExtensionValue,
                Prefix = currentArg,
                CurrentElement = currentElement,
                AttributeName = currentAttr,
                ParentElement = parentElement,
                MarkupExtensionName = extName,
                MarkupParamName = null
            };
        }

        return new CursorContext
        {
            Kind = CursorKind.MarkupExtensionParam,
            Prefix = currentArg,
            CurrentElement = currentElement,
            AttributeName = currentAttr,
            ParentElement = parentElement,
            MarkupExtensionName = extName
        };
    }

    private static string? FindCurrentOpenParent(string text, int stopBefore)
    {
        var stack = new Stack<string>();
        var i = 0;

        while (i < stopBefore)
        {
            if (text[i] != '<')
            {
                i++;
                continue;
            }

            if (i + 3 < stopBefore && text.AsSpan(i, 4).SequenceEqual("<!--".AsSpan()))
            {
                var end = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                i = end >= 0 && end + 3 <= stopBefore ? end + 3 : stopBefore;
                continue;
            }

            if (i + 1 < stopBefore && (text[i + 1] == '?' || text[i + 1] == '!'))
            {
                var end = text.IndexOf('>', i + 2);
                i = end >= 0 && end + 1 <= stopBefore ? end + 1 : stopBefore;
                continue;
            }

            var pos = i + 1;
            var isClosing = pos < stopBefore && text[pos] == '/';
            if (isClosing)
            {
                pos++;
            }

            var nameStart = pos;
            while (pos < stopBefore && IsNameChar(text[pos]))
            {
                pos++;
            }

            if (pos == nameStart)
            {
                i++;
                continue;
            }

            var name = text[nameStart..pos];
            var gt = text.IndexOf('>', pos);
            if (gt < 0 || gt >= stopBefore)
            {
                break;
            }

            var isSelfClosing = gt > pos && text[gt - 1] == '/';
            if (isClosing)
            {
                if (stack.Count > 0 && stack.Peek().Equals(name, StringComparison.Ordinal))
                {
                    stack.Pop();
                }
            }
            else if (!isSelfClosing)
            {
                stack.Push(name);
            }

            i = gt + 1;
        }

        return stack.Count > 0 ? stack.Peek() : null;
    }

    private static bool IsNameChar(char c) =>
        char.IsLetterOrDigit(c) || c is '_' or '-' or ':' or '.';
}
