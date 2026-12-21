using NetStar.Core.Editor;
using NetStar.Core.Themes;
using NetStar.Plugin.Css;
using NetStar.Plugin.Csv;
using NetStar.Plugin.GitUtils;
using NetStar.Plugin.Html;
using NetStar.Plugin.Json;
using NetStar.Plugin.Markdown;
using NetStar.Plugin.Scss;
using NetStar.Plugin.Xml;
using NetStar.Plugin.Yaml;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public class FormatPluginsTests
{
    private static TextDocument CreateDoc(string text, string filePath, string? languageId = null) =>
        new(text, filePath, languageId);

    [Fact]
    public void FileFormatDetector_DetectsByActualFormatAndContent()
    {
        // .csproj is XML so base XML highlighting applies and C# can extend it later
        Assert.Equal("xml", FileFormatDetector.DetectFormat("App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>"));

        // Extensionless or oddly-named file with XML declaration
        Assert.Equal("xml", FileFormatDetector.DetectFormat("data.txt", "<?xml version=\"1.0\"?><root />"));

        // Extensionless JSON file
        Assert.Equal("json", FileFormatDetector.DetectFormat("config", "{\n  \"name\": \"netstar\"\n}"));

        // HTML signature overrides ambiguous extension
        Assert.Equal("html", FileFormatDetector.DetectFormat("page.txt", "<!DOCTYPE html><html><body>Hi</body></html>"));

        // Exact git filenames
        Assert.Equal("gitutils", FileFormatDetector.DetectFormat("/repo/.gitignore"));
        Assert.Equal("gitutils", FileFormatDetector.DetectFormat("/repo/.gitattributes"));
        Assert.Equal("gitutils", FileFormatDetector.DetectFormat("/repo/.gitmodules"));
        Assert.Equal("gitutils", FileFormatDetector.DetectFormat("/repo/.gitconfig"));
        Assert.Equal("gitutils", FileFormatDetector.DetectFormat("/repo/.git/COMMIT_EDITMSG"));

        // Shebang
        Assert.Equal("python", FileFormatDetector.DetectFormat("script", "#!/usr/bin/env python3\nprint('hi')"));
        Assert.Equal("shell", FileFormatDetector.DetectFormat("build", "#!/bin/bash\necho hi"));
    }

    [Fact]
    public void LanguageProviderRegistry_SupportsBaseLanguageChainAndPriority()
    {
        var registry = new LanguageProviderRegistry();
        var xml = new XmlLanguageProvider();
        var css = new CssLanguageProvider();
        var scss = new ScssLanguageProvider();

        registry.Register(xml);
        registry.Register(css);
        registry.Register(scss);

        var scssChain = registry.GetHighlightChain(scss);
        Assert.Equal(["css", "scss"], scssChain.Select(p => p.LanguageId));

        // Simulate future C# plugin extending XML for .csproj files
        var msbuild = new TestOverlayLanguageProvider("msbuild", "xml", priority: 10, ".csproj");
        registry.Register(msbuild);

        var csprojDoc = CreateDoc("<Project Sdk=\"Microsoft.NET.Sdk\"></Project>", "MyApp.csproj");
        var resolved = registry.GetForDocument(csprojDoc);
        Assert.Same(msbuild, resolved);

        var chain = registry.GetHighlightChain(resolved!);
        Assert.Equal(["xml", "msbuild"], chain.Select(p => p.LanguageId));
    }

    [Fact]
    public void XmlPlugin_HighlightsCsprojTagsAttributesStringsAndComments()
    {
        var doc = CreateDoc(
            "<!-- comment -->\n<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>\n  </PropertyGroup>\n</Project>",
            "App.csproj");

        var spans = new XmlSyntaxHighlighter().GetSyntaxHighlights(doc);

        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Comment);
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Tag);
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Attribute);
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.String);
    }

    [Fact]
    public void JsonPlugin_HighlightsPropertiesStringsNumbersKeywordsAndComments()
    {
        var doc = CreateDoc("{\n  // note\n  \"name\": \"NetStar\",\n  \"count\": 42,\n  \"ok\": true\n}", "a.jsonc");
        var spans = new JsonSyntaxHighlighter().GetSyntaxHighlights(doc);

        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Comment);
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Property);
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.String);
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Number);
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Keyword);
    }

    [Fact]
    public void YamlPlugin_HighlightsKeysStringsBooleansNumbersAndComments()
    {
        var doc = CreateDoc("# header\nname: \"NetStar\"\nport: 8080\nenabled: true\n", "config.yml");
        var spans = new YamlSyntaxHighlighter().GetSyntaxHighlights(doc);

        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Comment);
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Property);
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.String);
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Number);
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Keyword);
    }

    [Fact]
    public void HtmlCssScssPlugins_ProduceExpectedHighlights()
    {
        var htmlDoc = CreateDoc("<!DOCTYPE html><div class=\"box\">hi</div>", "index.html");
        var htmlSpans = new HtmlSyntaxHighlighter().GetSyntaxHighlights(htmlDoc);
        Assert.Contains(htmlSpans, s => s.Classification == HighlightClassifications.Keyword);
        Assert.Contains(htmlSpans, s => s.Classification == HighlightClassifications.Tag);
        Assert.Contains(htmlSpans, s => s.Classification == HighlightClassifications.Attribute);
        Assert.Contains(htmlSpans, s => s.Classification == HighlightClassifications.String);

        var cssDoc = CreateDoc(".btn { color: #fafafa; font-size: 14px; }", "site.css");
        var cssSpans = new CssSyntaxHighlighter().GetSyntaxHighlights(cssDoc);
        Assert.Contains(cssSpans, s => s.Classification == HighlightClassifications.Type);
        Assert.Contains(cssSpans, s => s.Classification == HighlightClassifications.Property);
        Assert.Contains(cssSpans, s => s.Classification == HighlightClassifications.Method);
        Assert.Contains(cssSpans, s => s.Classification == HighlightClassifications.Number);

        var scssDoc = CreateDoc("// comment\n$primary: #fff;\n@mixin box { &:hover { color: $primary; } }", "site.scss");
        var scssSpans = new ScssSyntaxHighlighter().GetSyntaxHighlights(scssDoc);
        Assert.Contains(scssSpans, s => s.Classification == HighlightClassifications.Comment);
        Assert.Contains(scssSpans, s => s.Classification == HighlightClassifications.Attribute);
        Assert.Contains(scssSpans, s => s.Classification == HighlightClassifications.Keyword);
        Assert.Contains(scssSpans, s => s.Classification == HighlightClassifications.Operator);
    }

    [Fact]
    public void CsvPlugin_AssignsRainbowColorsPerColumn()
    {
        var doc = CreateDoc("a,b,c,d,e,f,g,h\n1,2,3,4,5,6,7,8", "data.csv");
        var spans = new CsvRainbowSyntaxHighlighter().GetSyntaxHighlights(doc);

        var colSpans = spans.Where(s => s.Start < doc.GetLine(0).Length && doc.GetText(s.Start, s.Length) != ",").ToList();
        Assert.Equal(8, colSpans.Count);
        Assert.Equal(HighlightClassifications.Rainbow0, colSpans[0].Classification);
        Assert.Equal(HighlightClassifications.Rainbow1, colSpans[1].Classification);
        Assert.Equal(HighlightClassifications.Rainbow6, colSpans[6].Classification);
        Assert.Equal(HighlightClassifications.Rainbow0, colSpans[7].Classification); // Wraps around
    }

    [Fact]
    public void GitUtilsPlugin_HighlightsGitignoreAndGitconfig()
    {
        var gitignoreDoc = CreateDoc("# build\nbin/\n!important.txt\n**/*.tmp", ".gitignore");
        var gitignoreSpans = new GitUtilsSyntaxHighlighter().GetSyntaxHighlights(gitignoreDoc);
        Assert.Contains(gitignoreSpans, s => s.Classification == HighlightClassifications.Comment);
        Assert.Contains(gitignoreSpans, s => s.Classification == HighlightClassifications.Type);
        Assert.Contains(gitignoreSpans, s => s.Classification == HighlightClassifications.Keyword);
        Assert.Contains(gitignoreSpans, s => s.Classification == HighlightClassifications.Method);

        var gitconfigDoc = CreateDoc("[core]\n\tautocrlf = input", ".gitconfig");
        var gitconfigSpans = new GitUtilsSyntaxHighlighter().GetSyntaxHighlights(gitconfigDoc);
        Assert.Contains(gitconfigSpans, s => s.Classification == HighlightClassifications.Tag);
        Assert.Contains(gitconfigSpans, s => s.Classification == HighlightClassifications.Property);
        Assert.Contains(gitconfigSpans, s => s.Classification == HighlightClassifications.String);
    }

    [Fact]
    public void MarkdownPlugin_HighlightsAndParsesPreviewBlocks()
    {
        var md = """
            # Title

            Hello **world** and `code` with [link](https://example.com).

            > Quote

            - First
            - Second

            1. One
            2. Two

            ---

            ```csharp
            var x = 1;
            ```

            | A | B |
            |---|---|
            | 1 | 2 |
            """;

        var doc = CreateDoc(md, "README.md");
        var spans = new MarkdownSyntaxHighlighter().GetSyntaxHighlights(doc);
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Tag);
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.String);
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Comment);
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Attribute);

        var preview = new MarkdownPreviewProvider().BuildPreview(doc);
        Assert.Contains(preview.Blocks, b => b is PreviewHeading { Level: 1 });
        Assert.Contains(preview.Blocks, b => b is PreviewParagraph p && p.Inlines.Any(i => i.Kind == PreviewInlineKind.Bold) && p.Inlines.Any(i => i.Kind == PreviewInlineKind.Code) && p.Inlines.Any(i => i.Kind == PreviewInlineKind.Link));
        Assert.Contains(preview.Blocks, b => b is PreviewBlockQuote);
        Assert.Contains(preview.Blocks, b => b is PreviewListItem { Ordered: false });
        Assert.Contains(preview.Blocks, b => b is PreviewListItem { Ordered: true });
        Assert.Contains(preview.Blocks, b => b is PreviewHorizontalRule);
        Assert.Contains(preview.Blocks, b => b is PreviewCodeBlock { Language: "csharp" });
        Assert.Contains(preview.Blocks, b => b is PreviewTable);
    }

    [Fact]
    public void BuiltInThemes_DefineAllNewSyntaxAndRainbowTokens()
    {
        string[] requiredTokens =
        [
            HighlightClassifications.Tag,
            HighlightClassifications.Attribute,
            HighlightClassifications.Property,
            HighlightClassifications.Operator,
            HighlightClassifications.Punctuation,
            HighlightClassifications.Rainbow0,
            HighlightClassifications.Rainbow1,
            HighlightClassifications.Rainbow2,
            HighlightClassifications.Rainbow3,
            HighlightClassifications.Rainbow4,
            HighlightClassifications.Rainbow5,
            HighlightClassifications.Rainbow6
        ];

        foreach (var token in requiredTokens)
        {
            Assert.True(BuiltInThemes.Dark.Tokens.ContainsKey(token), $"Dark theme missing token '{token}'");
            Assert.True(BuiltInThemes.Light.Tokens.ContainsKey(token), $"Light theme missing token '{token}'");
        }
    }

    private sealed class TestOverlayLanguageProvider(
        string languageId,
        string baseLanguageId,
        int priority,
        params string[] extensions) : ILanguageProvider
    {
        public string LanguageId => languageId;
        public string? BaseLanguageId => baseLanguageId;
        public int Priority => priority;
        public IReadOnlyCollection<string> FileExtensions => extensions;
        public ISemanticHighlightProvider? SemanticHighlightProvider => null;
        public ICompletionProvider? CompletionProvider => null;
        public IDiagnosticProvider? DiagnosticProvider => null;
        public ISignatureHelpProvider? SignatureHelpProvider => null;
    }
}
