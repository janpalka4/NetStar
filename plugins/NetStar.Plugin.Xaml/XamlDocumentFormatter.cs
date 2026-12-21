using System.Text;
using System.Xml;
using System.Xml.Linq;
using NetStar.Sdk;

namespace NetStar.Plugin.Xaml;

public sealed class XamlDocumentFormatter : IDocumentFormattingProvider
{
    public Task<string?> FormatDocumentAsync(
        IDocument document,
        FormattingOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var formatted = Format(document.GetText(), options);
        return Task.FromResult(formatted);
    }

    public static string? Format(string text, FormattingOptions options)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        try
        {
            var xdoc = XDocument.Parse(text, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
            var settings = new XmlWriterSettings
            {
                Indent = true,
                IndentChars = options.InsertSpaces ? new string(' ', Math.Max(1, options.TabSize)) : "\t",
                NewLineChars = "\n",
                NewLineHandling = NewLineHandling.Replace,
                OmitXmlDeclaration = xdoc.Declaration is null,
                NewLineOnAttributes = false
            };

            var sb = new StringBuilder();
            using (var writer = XmlWriter.Create(sb, settings))
            {
                // Strip insignificant whitespace so indentation is normalized cleanly
                var cleanDoc = XDocument.Parse(text, LoadOptions.None);
                cleanDoc.Save(writer);
            }

            var result = sb.ToString();
            // XmlWriter emits utf-16 header when writing to StringBuilder; restore original declaration if present
            if (xdoc.Declaration is not null)
            {
                var nl = result.IndexOf('\n');
                if (nl >= 0 && result.StartsWith("<?xml", StringComparison.Ordinal))
                {
                    result = xdoc.Declaration.ToString() + result[nl..];
                }
            }

            return result;
        }
        catch
        {
            // Do not corrupt invalid/in-progress XAML while the user is editing.
            return null;
        }
    }
}
