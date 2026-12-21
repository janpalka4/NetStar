using NetStar.Sdk;

namespace NetStar.Plugin.Xaml;

public sealed class XamlPlugin : IPlugin
{
    public string Id => "netstar.plugin.xaml";
    public string Name => "WPF XAML & Avalonia AXAML Support";
    public Version Version => new(0, 1, 0);

    public void Initialize(IPluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.RegisterLanguageProvider(new XamlLanguageProvider());
    }

    public void Shutdown() { }
}

/// <summary>
/// Layered language provider for WPF (<c>.xaml</c>) and Avalonia (<c>.axaml</c>).
/// Inherits base XML syntax highlighting via <see cref="BaseLanguageId"/> = <c>"xml"</c>
/// and overrides with higher <see cref="Priority"/> to provide XAML/AXAML highlighting,
/// autocompletion, diagnostics, hover docs, and formatting.
/// </summary>
public sealed class XamlLanguageProvider : ILanguageProvider
{
    public string LanguageId => "xaml";
    public string? BaseLanguageId => "xml";
    public int Priority => 10;

    public IReadOnlyCollection<string> FileExtensions { get; } = [".xaml", ".axaml"];

    public bool? CanHandleDocument(string filePath, string? contentSample)
    {
        if (XamlDialectDetector.IsXamlFile(filePath))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(contentSample) &&
            (contentSample.Contains(XamlDialectDetector.AvaloniaXmlns, StringComparison.OrdinalIgnoreCase) ||
             contentSample.Contains(XamlDialectDetector.WpfPresentationXmlns, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return null;
    }

    public ISyntaxHighlightProvider? SyntaxHighlightProvider { get; } = new XamlSyntaxHighlighter();
    public ISemanticHighlightProvider? SemanticHighlightProvider => null;
    public ICompletionProvider? CompletionProvider { get; } = new XamlCompletionProvider();
    public IDiagnosticProvider? DiagnosticProvider { get; } = new XamlDiagnosticProvider();
    public ISignatureHelpProvider? SignatureHelpProvider => null;
    public IHoverProvider? HoverProvider { get; } = new XamlHoverProvider();
    public IDocumentFormattingProvider? FormattingProvider { get; } = new XamlDocumentFormatter();
}
