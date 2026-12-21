using NetStar.Core.Editor;
using NetStar.Plugin.CSharp;
using NetStar.Plugin.Xaml;
using NetStar.Plugin.Xml;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public class XamlPluginTests
{
    private static TextDocument CreateDoc(string text, string filePath, string? languageId = null) =>
        new(text, filePath, languageId);

    [Fact]
    public void DialectDetector_DistinguishesAvaloniaAndWpf()
    {
        var avaloniaContent = "<Window xmlns=\"https://github.com/avaloniaui\"></Window>";
        var wpfContent = "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"></Window>";

        Assert.Equal(XamlDialect.Avalonia, XamlDialectDetector.Detect("MainWindow.axaml", avaloniaContent));
        Assert.Equal(XamlDialect.Avalonia, XamlDialectDetector.Detect("MainWindow.xaml", avaloniaContent));
        Assert.Equal(XamlDialect.Wpf, XamlDialectDetector.Detect("MainWindow.xaml", wpfContent));
        Assert.Equal(XamlDialect.Wpf, XamlDialectDetector.Detect("MainWindow.xaml", "<Grid />"));
        Assert.Equal(XamlDialect.Avalonia, XamlDialectDetector.Detect("MainWindow.axaml", "<Grid />"));
    }

    [Fact]
    public void Registry_ResolvesXamlOverlayAboveXml()
    {
        var registry = new LanguageProviderRegistry();
        registry.Register(new XmlLanguageProvider());
        registry.Register(new XamlLanguageProvider());

        var axamlDoc = CreateDoc("<Window xmlns=\"https://github.com/avaloniaui\" />", "MainWindow.axaml");
        var resolved = registry.GetForDocument(axamlDoc);

        Assert.NotNull(resolved);
        Assert.Equal("xaml", resolved!.LanguageId);

        var chain = registry.GetHighlightChain(resolved);
        Assert.Equal(["xml", "xaml"], chain.Select(p => p.LanguageId));
    }

    [Fact]
    public async Task Completion_SuggestsDialectSpecificElements()
    {
        var provider = new XamlCompletionProvider();

        var axaml = "<Window xmlns=\"https://github.com/avaloniaui\"><";
        var axamlItems = await provider.GetCompletionsAsync(CreateDoc(axaml, "App.axaml"), axaml.Length, CancellationToken.None);
        Assert.Contains(axamlItems, i => i.Label == "NumericUpDown");
        Assert.Contains(axamlItems, i => i.Label == "SplitView");
        Assert.DoesNotContain(axamlItems, i => i.Label == "PasswordBox");

        var wpf = "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><";
        var wpfItems = await provider.GetCompletionsAsync(CreateDoc(wpf, "App.xaml"), wpf.Length, CancellationToken.None);
        Assert.Contains(wpfItems, i => i.Label == "PasswordBox");
        Assert.Contains(wpfItems, i => i.Label == "GroupBox");
        Assert.DoesNotContain(wpfItems, i => i.Label == "NumericUpDown");
    }

    [Fact]
    public async Task Completion_SuggestsClosingTag()
    {
        var provider = new XamlCompletionProvider();
        var text = "<Window xmlns=\"https://github.com/avaloniaui\"><StackPanel></";
        var items = await provider.GetCompletionsAsync(CreateDoc(text, "Main.axaml"), text.Length, CancellationToken.None);

        Assert.Single(items);
        Assert.Equal("StackPanel", items[0].Label);
    }

    [Fact]
    public async Task Completion_SuggestsAttributesAttachedPropertiesAndDirectives()
    {
        var provider = new XamlCompletionProvider();

        // Regular & inherited properties (excluding already used)
        var btn = "<Window xmlns=\"https://github.com/avaloniaui\"><Button Content=\"Hi\" ";
        var btnItems = await provider.GetCompletionsAsync(CreateDoc(btn, "Main.axaml"), btn.Length, CancellationToken.None);
        Assert.Contains(btnItems, i => i.Label == "Command" && i.InsertText == "Command=\"\"");
        Assert.Contains(btnItems, i => i.Label == "Width" && i.InsertText == "Width=\"\"");
        Assert.Contains(btnItems, i => i.Label == "HorizontalAlignment" && i.InsertText == "HorizontalAlignment=\"\"");
        Assert.Contains(btnItems, i => i.Label == "IsVisible" && i.InsertText == "IsVisible=\"\"");
        Assert.DoesNotContain(btnItems, i => i.Label == "Content");

        // Attached property after Grid.
        var grid = "<Window xmlns=\"https://github.com/avaloniaui\"><Button Grid.";
        var gridItems = await provider.GetCompletionsAsync(CreateDoc(grid, "Main.axaml"), grid.Length, CancellationToken.None);
        Assert.Contains(gridItems, i => i.Label == "Grid.Row" && i.InsertText == "Row=\"\"");
        Assert.Contains(gridItems, i => i.Label == "Grid.Column" && i.InsertText == "Column=\"\"");

        // x: directives
        var xdir = "<Window xmlns=\"https://github.com/avaloniaui\" x:";
        var xItems = await provider.GetCompletionsAsync(CreateDoc(xdir, "Main.axaml"), xdir.Length, CancellationToken.None);
        Assert.Contains(xItems, i => i.Label == "x:DataType" && i.InsertText == "DataType=\"\"");
        Assert.Contains(xItems, i => i.Label == "x:CompileBindings" && i.InsertText == "CompileBindings=\"\"");
    }

    [Fact]
    public async Task Completion_SuggestsEnumValuesResourcesAndElementNames()
    {
        var provider = new XamlCompletionProvider();

        // Enum value
        var align = "<Window xmlns=\"https://github.com/avaloniaui\"><Button HorizontalAlignment=\"";
        var alignItems = await provider.GetCompletionsAsync(CreateDoc(align, "Main.axaml"), align.Length, CancellationToken.None);
        Assert.Contains(alignItems, i => i.Label == "Center");
        Assert.Contains(alignItems, i => i.Label == "Stretch");

        // StaticResource keys
        var res = "<Window xmlns=\"https://github.com/avaloniaui\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"><Window.Resources><SolidColorBrush x:Key=\"PrimaryBrush\" Color=\"Red\" /></Window.Resources><Border Background=\"{StaticResource ";
        var resItems = await provider.GetCompletionsAsync(CreateDoc(res, "Main.axaml"), res.Length, CancellationToken.None);
        Assert.Contains(resItems, i => i.Label == "PrimaryBrush");

        // ElementName
        var elName = "<Window xmlns=\"https://github.com/avaloniaui\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"><TextBox x:Name=\"InputBox\" /><TextBlock Text=\"{Binding Text, ElementName=";
        var elItems = await provider.GetCompletionsAsync(CreateDoc(elName, "Main.axaml"), elName.Length, CancellationToken.None);
        Assert.Contains(elItems, i => i.Label == "InputBox");

        // Binding Mode enum
        var mode = "<Window xmlns=\"https://github.com/avaloniaui\"><TextBox Text=\"{Binding Name, Mode=";
        var modeItems = await provider.GetCompletionsAsync(CreateDoc(mode, "Main.axaml"), mode.Length, CancellationToken.None);
        Assert.Contains(modeItems, i => i.Label == "TwoWay");
        Assert.Contains(modeItems, i => i.Label == "OneWay");
    }

    [Fact]
    public void SymbolScanner_ExtractsPropertiesAndCommunityToolkitMembers()
    {
        var cs = """
            public partial class MainViewModel
            {
                public string Greeting { get; set; } = "Hello";
                public ICommand SubmitCommand { get; }

                [ObservableProperty]
                private string _userName = "";

                [RelayCommand]
                private void Save() { }
            }
            """;

        var members = XamlProjectSymbolScanner.ExtractMembersFromSource(cs, "MainViewModel");
        Assert.Contains(members, m => m.Name == "Greeting");
        Assert.Contains(members, m => m.Name == "SubmitCommand" && m.IsCommand);
        Assert.Contains(members, m => m.Name == "UserName");
        Assert.Contains(members, m => m.Name == "SaveCommand" && m.IsCommand);
    }

    [Fact]
    public async Task Diagnostics_ReportsErrorsAndDialectWarnings()
    {
        var provider = new XamlDiagnosticProvider();

        // Mismatched tag + duplicate attr + unknown prefix + Visibility in Avalonia + unbalanced brace
        var axaml = "<Window xmlns=\"https://github.com/avaloniaui\"><Button Content=\"A\" Content=\"B\" Visibility=\"Collapsed\" Text=\"{Binding Foo\" foo:Bar=\"1\"></StackPanel>";
        var result = await provider.GetDiagnosticsAsync(CreateDoc(axaml, "Main.axaml"), CancellationToken.None);

        Assert.Contains(result.Diagnostics, d => d.Id == "XAML004"); // duplicate attr
        Assert.Contains(result.Diagnostics, d => d.Id == "AXAML001"); // Visibility in Avalonia
        Assert.Contains(result.Diagnostics, d => d.Id == "XAML006"); // unbalanced brace
        Assert.Contains(result.Diagnostics, d => d.Id == "XAML010"); // unknown prefix
        Assert.Contains(result.Diagnostics, d => d.Id == "XAML009"); // mismatched closing tag
    }

    [Fact]
    public async Task Hover_ReturnsDocumentationForElementsAttachedPropsAndExtensions()
    {
        var provider = new XamlHoverProvider();
        var text = "<Window xmlns=\"https://github.com/avaloniaui\"><Button Grid.Row=\"1\" Content=\"{Binding Name}\" /></Window>";
        var doc = CreateDoc(text, "Main.axaml");

        var btnHover = await provider.GetHoverAsync(doc, text.IndexOf("Button", StringComparison.Ordinal) + 1, CancellationToken.None);
        Assert.NotNull(btnHover);
        Assert.Contains("Avalonia AXAML", btnHover!.Content);

        var gridHover = await provider.GetHoverAsync(doc, text.IndexOf("Grid.Row", StringComparison.Ordinal) + 2, CancellationToken.None);
        Assert.NotNull(gridHover);
        Assert.Contains("Attached Property", gridHover!.Content);

        var bindHover = await provider.GetHoverAsync(doc, text.IndexOf("Binding", StringComparison.Ordinal) + 2, CancellationToken.None);
        Assert.NotNull(bindHover);
        Assert.Contains("Markup Extension", bindHover!.Content);
    }

    [Fact]
    public void SyntaxHighlighter_HighlightsMarkupExtensionsAndDirectives()
    {
        var text = "<Window xmlns=\"https://github.com/avaloniaui\" x:Class=\"App.Main\"><Grid.RowDefinitions /><TextBlock Text=\"{Binding Path=Title, Mode=OneWay}\" /></Window>";
        var spans = XamlSyntaxHighlighter.Highlight(text);

        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Keyword);
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Type);
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Property);
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Punctuation);
    }

    [Fact]
    public async Task Formatter_IndentsValidXaml()
    {
        var formatter = new XamlDocumentFormatter();
        var input = "<Window xmlns=\"https://github.com/avaloniaui\"><StackPanel><TextBlock Text=\"Hi\"/></StackPanel></Window>";
        var output = await formatter.FormatDocumentAsync(CreateDoc(input, "Main.axaml"), new FormattingOptions(TabSize: 2, InsertSpaces: true));

        Assert.NotNull(output);
        Assert.Contains("\n  <StackPanel>", output);
        Assert.Contains("\n    <TextBlock", output);
    }

    [Fact]
    public void AssemblyMetadataIndex_ResolvesClrNamespaceTypesAndEnums()
    {
        var dllPath = typeof(XamlPlugin).Assembly.Location;
        var index = XamlAssemblyMetadataIndex.BuildFromAssemblies([dllPath]);

        Assert.True(index.TypeCount > 0);

        // Enum values discovered via System.Reflection.Metadata
        var dialectValues = index.GetEnumValues("XamlDialect");
        Assert.Contains("Avalonia", dialectValues);
        Assert.Contains("Wpf", dialectValues);

        // clr-namespace resolution for custom types in completion
        var types = index.GetTypesForXmlNamespace("clr-namespace:NetStar.Plugin.Xaml");
        Assert.Contains(types, t => t.Name == nameof(XamlLanguageProvider));

        var xaml = "<Window xmlns=\"https://github.com/avaloniaui\" xmlns:local=\"clr-namespace:NetStar.Plugin.Xaml\"><local:";
        var info = XamlDialectDetector.Analyze("Main.axaml", xaml);
        var items = XamlCompletionProvider.ComputeCompletions(xaml, xaml.Length, info, "Main.axaml", index);
        Assert.Contains(items, i => i.Label == "local:" + nameof(XamlLanguageProvider) && i.InsertText == nameof(XamlLanguageProvider));
    }

    [Fact]
    public void AssemblyMetadataIndex_ProvidesHoverAndPropertiesForIndexedType()
    {
        var dllPath = typeof(XamlPlugin).Assembly.Location;
        var index = XamlAssemblyMetadataIndex.BuildFromAssemblies([dllPath]);

        var props = index.GetAllProperties(nameof(XamlLanguageProvider), "clr-namespace:NetStar.Plugin.Xaml");
        Assert.Contains(props, p => p.Name == "LanguageId" && p.TypeName == "string");

        var xaml = "<Window xmlns=\"https://github.com/avaloniaui\" xmlns:local=\"clr-namespace:NetStar.Plugin.Xaml\"><local:XamlLanguageProvider /></Window>";
        var info = XamlDialectDetector.Analyze("Main.axaml", xaml);
        var hover = XamlHoverProvider.ResolveHover("local:XamlLanguageProvider", info, index, 0, 26);

        Assert.NotNull(hover);
        Assert.Contains("NetStar.Plugin.Xaml", hover!.Content);
    }

    [Fact]
    public void AssemblyMetadataIndex_IndexesAvaloniaFromProjectAssetsIfPresent()
    {
        // Locate this repository's own NetStar.Avalonia project assets to test real NuGet Avalonia metadata indexing.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? avaloniaAssets = null;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "NetStar.Avalonia", "obj", "project.assets.json");
            if (File.Exists(candidate))
            {
                avaloniaAssets = candidate;
                break;
            }

            dir = dir.Parent;
        }

        if (avaloniaAssets is null)
        {
            return;
        }

        var assemblies = XamlAssemblyMetadataIndex.DiscoverAssembliesFromAssets(avaloniaAssets);
        Assert.NotEmpty(assemblies);

        var index = XamlAssemblyMetadataIndex.BuildFromAssemblies(assemblies);
        Assert.True(index.XmlNamespaceCount > 0);
        Assert.Contains(index.GetTypesForXmlNamespace(XamlDialectDetector.AvaloniaXmlns), t => t.Name == "Button");
        Assert.NotEmpty(index.GetAllProperties("Button", XamlDialectDetector.AvaloniaXmlns));
        Assert.NotEmpty(index.GetAttachedProperties("Grid", XamlDialectDetector.AvaloniaXmlns));
    }

    [Fact]
    public void XamlCodeBehindStubGenerator_GeneratesPartialClassMembers()
    {
        var axaml = """
            <Window xmlns="https://github.com/avaloniaui"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:docking="using:NetStar.Avalonia.Docking"
                    x:Class="NetStar.Avalonia.Views.MainWindow">
              <docking:DockHostControl x:Name="DockHost" />
              <TextBlock x:Name="StatusBarText" />
            </Window>
            """;

        var stub = XamlCodeBehindStubGenerator.BuildStubForXaml(axaml, compilation: null);

        Assert.Contains("namespace NetStar.Avalonia.Views", stub);
        Assert.Contains("partial class MainWindow", stub);
        Assert.Contains("internal global::NetStar.Avalonia.Docking.DockHostControl DockHost = default!;", stub);
        Assert.Contains("internal global::Avalonia.Controls.TextBlock StatusBarText = default!;", stub);
        Assert.Contains("private void InitializeComponent(", stub);
    }

    [Fact]
    public async Task CSharpDiagnostics_NoCs8632WhenNullableEnabled()
    {
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpDiagnosticProvider(workspace);
        var doc = CreateDoc("public class Demo { public string? Name { get; set; } }", "Demo.cs", "csharp");

        var result = await provider.GetDiagnosticsAsync(doc, CancellationToken.None);

        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "CS8632");
    }
}
