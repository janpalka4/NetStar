using System.Text.RegularExpressions;

namespace NetStar.Plugin.Xaml;

public enum XamlDialect
{
    Generic,
    Avalonia,
    Wpf
}

public sealed record XamlDocumentInfo(
    XamlDialect Dialect,
    IReadOnlyDictionary<string, string> Namespaces,
    IReadOnlyList<string> NamedElements,
    IReadOnlyList<string> ResourceKeys,
    string? DataContextType,
    string? XClass,
    string? RootElementName);

public static partial class XamlDialectDetector
{
    public const string AvaloniaXmlns = "https://github.com/avaloniaui";
    public const string WpfPresentationXmlns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    public const string Xaml2006Xmlns = "http://schemas.microsoft.com/winfx/2006/xaml";

    [GeneratedRegex(@"xmlns(?::([A-Za-z_][\w.-]*))?\s*=\s*""([^""]*)""")]
    private static partial Regex XmlnsRegex();

    [GeneratedRegex(@"(?:x:)?Name\s*=\s*""([A-Za-z_][\w]*)""")]
    private static partial Regex NameAttrRegex();

    [GeneratedRegex(@"x:Key\s*=\s*""([^""]+)""")]
    private static partial Regex KeyAttrRegex();

    [GeneratedRegex(@"x:Class\s*=\s*""([^""]+)""")]
    private static partial Regex ClassAttrRegex();

    [GeneratedRegex(@"x:DataType\s*=\s*""([^""]+)""")]
    private static partial Regex DataTypeAttrRegex();

    [GeneratedRegex(@"d:DataContext\s*=\s*""\{d:DesignInstance\s+(?:Type=)?([A-Za-z_][\w.:]*)")]
    private static partial Regex DesignDataContextRegex();

    [GeneratedRegex(@"^\s*(?:<!--.*?-->\s*)*(?:<\?xml.*?\?>\s*)?<([A-Za-z_][\w.:-]*)", RegexOptions.Singleline)]
    private static partial Regex RootTagRegex();

    public static XamlDialect Detect(string? filePath, string? content)
    {
        if (!string.IsNullOrEmpty(content))
        {
            if (content.Contains(AvaloniaXmlns, StringComparison.OrdinalIgnoreCase) ||
                content.Contains("clr-namespace:Avalonia", StringComparison.OrdinalIgnoreCase) ||
                content.Contains("using:Avalonia", StringComparison.OrdinalIgnoreCase))
            {
                return XamlDialect.Avalonia;
            }

            if (content.Contains(WpfPresentationXmlns, StringComparison.OrdinalIgnoreCase) ||
                content.Contains("System.Windows", StringComparison.OrdinalIgnoreCase))
            {
                return XamlDialect.Wpf;
            }

            if (content.Contains("x:CompileBindings=", StringComparison.Ordinal) ||
                content.Contains("x:DataType=", StringComparison.Ordinal) ||
                content.Contains("avares://", StringComparison.OrdinalIgnoreCase))
            {
                return XamlDialect.Avalonia;
            }

            if (content.Contains("pack://application:", StringComparison.OrdinalIgnoreCase))
            {
                return XamlDialect.Wpf;
            }
        }

        if (!string.IsNullOrEmpty(filePath))
        {
            if (filePath.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase))
            {
                return XamlDialect.Avalonia;
            }

            if (filePath.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
            {
                return XamlDialect.Wpf;
            }
        }

        return XamlDialect.Generic;
    }

    public static XamlDocumentInfo Analyze(string? filePath, string text)
    {
        var dialect = Detect(filePath, text);
        var namespaces = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in XmlnsRegex().Matches(text))
        {
            var prefix = match.Groups[1].Value; // empty for default xmlns
            var uri = match.Groups[2].Value;
            namespaces[prefix] = uri;
        }

        var named = new List<string>();
        var namedSeen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in NameAttrRegex().Matches(text))
        {
            var name = match.Groups[1].Value;
            if (namedSeen.Add(name))
            {
                named.Add(name);
            }
        }

        var keys = new List<string>();
        var keysSeen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in KeyAttrRegex().Matches(text))
        {
            var key = match.Groups[1].Value;
            if (keysSeen.Add(key))
            {
                keys.Add(key);
            }
        }

        var xClassMatch = ClassAttrRegex().Match(text);
        var xClass = xClassMatch.Success ? xClassMatch.Groups[1].Value : null;

        string? dataContextType = null;
        var dtMatch = DataTypeAttrRegex().Match(text);
        if (dtMatch.Success)
        {
            dataContextType = dtMatch.Groups[1].Value;
        }
        else
        {
            var ddcMatch = DesignDataContextRegex().Match(text);
            if (ddcMatch.Success)
            {
                dataContextType = ddcMatch.Groups[1].Value;
            }
        }

        var rootMatch = RootTagRegex().Match(text);
        var rootName = rootMatch.Success ? rootMatch.Groups[1].Value : null;

        return new XamlDocumentInfo(dialect, namespaces, named, keys, dataContextType, xClass, rootName);
    }

    public static bool IsXamlFile(string? filePath) =>
        !string.IsNullOrEmpty(filePath) &&
        (filePath.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) ||
         filePath.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase));
}
