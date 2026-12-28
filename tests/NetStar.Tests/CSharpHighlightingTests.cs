using NetStar.Core.Editor;
using NetStar.Plugin.CSharp;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class CSharpHighlightingTests
{
    private static string TextOf(string source, HighlightSpan span) => source.Substring(span.Start, span.Length);

    [Fact]
    public void SyntaxHighlighter_HighlightsCommonTokens()
    {
        const string code = """
            // hello comment
            public class Demo
            {
                /* block */
                public int Value = 42;
                public string Name = "NetStar";
                public char Ch = 'x';
                public int Hex = 0xFF_00;
            }
            """;

        var doc = new TextDocument(code, "Demo.cs");
        var highlighter = new CSharpSyntaxHighlighter();
        var spans = highlighter.GetSyntaxHighlights(doc);

        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Comment && TextOf(code, s).StartsWith("// hello"));
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Comment && TextOf(code, s) == "/* block */");
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Keyword && TextOf(code, s) == "public");
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Keyword && TextOf(code, s) == "class");
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Keyword && TextOf(code, s) == "int");
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Number && TextOf(code, s) == "42");
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Number && TextOf(code, s) == "0xFF_00");
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.String && TextOf(code, s) == "\"NetStar\"");
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.String && TextOf(code, s) == "'x'");
    }

    [Fact]
    public void SyntaxHighlighter_IgnoresVerbatimIdentifierKeyword()
    {
        const string code = "var @class = 1;";
        var spans = CSharpSyntaxHighlighter.Tokenize(code);

        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Keyword && TextOf(code, s) == "var");
        Assert.DoesNotContain(spans, s => s.Classification == HighlightClassifications.Keyword && TextOf(code, s) == "@class");
        Assert.DoesNotContain(spans, s => s.Classification == HighlightClassifications.Keyword && TextOf(code, s) == "class");
    }

    [Fact]
    public void SyntaxHighlighter_HandlesVerbatimAndRawStrings()
    {
        const string code = """"
            var a = @"line ""quoted""";
            var b = """raw string""";
            """";

        var spans = CSharpSyntaxHighlighter.Tokenize(code);
        var stringSpans = spans.Where(s => s.Classification == HighlightClassifications.String).ToList();

        Assert.Equal(2, stringSpans.Count);
        Assert.StartsWith("@\"", TextOf(code, stringSpans[0]));
        Assert.StartsWith("\"\"\"", TextOf(code, stringSpans[1]));
    }

    [Theory]
    [InlineData("#:package MimeKit@4.15.1", "#:package", "MimeKit@4.15.1")]
    [InlineData("#:sdk Microsoft.NET.Sdk.Web", "#:sdk", "Microsoft.NET.Sdk.Web")]
    [InlineData("#:property PublishAot=false", "#:property", "PublishAot=false")]
    [InlineData("#:project ../Shared/Shared.csproj", "#:project", "../Shared/Shared.csproj")]
    public void SyntaxHighlighter_HighlightsFileBasedAppDirectives(
        string code,
        string expectedDirective,
        string expectedArgument)
    {
        var spans = CSharpSyntaxHighlighter.Tokenize(code);

        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Keyword && TextOf(code, s) == expectedDirective);
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.String && TextOf(code, s) == expectedArgument);
        Assert.DoesNotContain(spans, s => s.Classification == HighlightClassifications.Number);
    }

    [Fact]
    public async Task RoslynHighlighter_HighlightsFileBasedAppDirectives()
    {
        const string code = """
            #:package MimeKit@4.15.1
            #:sdk Microsoft.NET.Sdk.Web
            #:property PublishAot=false
            #:project ../Shared/Shared.csproj

            Console.WriteLine("ok");
            """;

        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpSemanticHighlightProvider(workspace);
        var doc = new TextDocument(code, "app.cs", "csharp");

        var result = await provider.GetHighlightsAsync(doc, CancellationToken.None);

        Assert.Contains(result.Spans, s => s.Classification == HighlightClassifications.Keyword && TextOf(code, s) == "#:package");
        Assert.Contains(result.Spans, s => s.Classification == HighlightClassifications.String && TextOf(code, s) == "MimeKit@4.15.1");
        Assert.Contains(result.Spans, s => s.Classification == HighlightClassifications.Keyword && TextOf(code, s) == "#:sdk");
        Assert.Contains(result.Spans, s => s.Classification == HighlightClassifications.String && TextOf(code, s) == "Microsoft.NET.Sdk.Web");
        Assert.Contains(result.Spans, s => s.Classification == HighlightClassifications.Keyword && TextOf(code, s) == "#:property");
        Assert.Contains(result.Spans, s => s.Classification == HighlightClassifications.String && TextOf(code, s) == "PublishAot=false");
        Assert.Contains(result.Spans, s => s.Classification == HighlightClassifications.Keyword && TextOf(code, s) == "#:project");
        Assert.Contains(result.Spans, s => s.Classification == HighlightClassifications.String && TextOf(code, s) == "../Shared/Shared.csproj");
        Assert.DoesNotContain(result.Spans, s => s.Classification == HighlightClassifications.Number);
    }

    [Fact]
    public void SyntaxHighlighter_DoesNotTreatMidLineHashColonAsDirective()
    {
        const string code = "var s = \"#:package Foo@1.0.0\";";
        var spans = CSharpSyntaxHighlighter.Tokenize(code);

        Assert.Contains(spans, s => s.Classification == HighlightClassifications.String && TextOf(code, s) == "\"#:package Foo@1.0.0\"");
        Assert.DoesNotContain(spans, s => s.Classification == HighlightClassifications.Keyword && TextOf(code, s) == "#:package");
    }

    [Fact]
    public async Task RoslynHighlighter_DefaultMode_HighlightsOnlyCommonTokens()
    {
        const string code = """
            /// <summary>Doc comment</summary>
            public class Calculator
            {
                public int Add(int a, int b) => a + b + 10;
                public string Label => "sum";
            }
            """;

        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpSemanticHighlightProvider(workspace);
        var doc = new TextDocument(code, "Calculator.cs");

        var result = await provider.GetHighlightsAsync(doc, CancellationToken.None);

        Assert.Equal(doc.Version, result.DocumentVersion);
        Assert.Contains(result.Spans, s => s.Classification == HighlightClassifications.Comment);
        Assert.Contains(result.Spans, s => s.Classification == HighlightClassifications.Keyword && TextOf(code, s) == "class");
        Assert.Contains(result.Spans, s => s.Classification == HighlightClassifications.String && TextOf(code, s) == "\"sum\"");
        Assert.Contains(result.Spans, s => s.Classification == HighlightClassifications.Number && TextOf(code, s) == "10");

        // Ve výchozím režimu se typy ani metody zatím nezvýrazňují.
        Assert.DoesNotContain(result.Spans, s => s.Classification == HighlightClassifications.Type);
        Assert.DoesNotContain(result.Spans, s => s.Classification == HighlightClassifications.Method);
    }

    [Fact]
    public async Task RoslynHighlighter_SemanticModeEnabled_HighlightsTypesAndMethods()
    {
        const string code = """
            public class Greeter
            {
                public string SayHello() => "hi";
            }
            """;

        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpSemanticHighlightProvider(workspace)
        {
            EnableSemanticClassification = true
        };
        var doc = new TextDocument(code, "Greeter.cs");

        var result = await provider.GetHighlightsAsync(doc, CancellationToken.None);

        Assert.Contains(result.Spans, s => s.Classification == HighlightClassifications.Type && TextOf(code, s) == "Greeter");
        Assert.Contains(result.Spans, s => s.Classification == HighlightClassifications.Method && TextOf(code, s) == "SayHello");
    }

    [Fact]
    public async Task RoslynHighlighter_TracksDocumentUpdatesByVersion()
    {
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpSemanticHighlightProvider(workspace);
        var doc = new TextDocument("int x = 1;", "Sample.cs");

        var first = await provider.GetHighlightsAsync(doc, CancellationToken.None);
        Assert.Equal(1, first.DocumentVersion);
        Assert.Contains(first.Spans, s => s.Classification == HighlightClassifications.Number && s.Length == 1);

        doc.Replace(8, 1, "999");
        var second = await provider.GetHighlightsAsync(doc, CancellationToken.None);
        Assert.Equal(doc.Version, second.DocumentVersion);
        Assert.Contains(second.Spans, s => s.Classification == HighlightClassifications.Number && s.Length == 3);
    }

    [Fact]
    public async Task RoslynHighlighter_HonorsCancellationToken()
    {
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpSemanticHighlightProvider(workspace);
        var doc = new TextDocument("public class C {}", "C.cs");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.GetHighlightsAsync(doc, cts.Token));
    }

    [Fact]
    public void CSharpPlugin_RegistersLanguageProvider()
    {
        var context = new FakePluginContext();
        var plugin = new CSharpPlugin();

        plugin.Initialize(context);
        try
        {
            var registered = Assert.Single(context.LanguageProviders, p => p.LanguageId == "csharp");
            Assert.Contains(".cs", registered.FileExtensions);
            Assert.NotNull(registered.SyntaxHighlightProvider);
            Assert.NotNull(registered.SemanticHighlightProvider);
            Assert.NotNull(registered.CompletionProvider);
            Assert.NotNull(registered.InlayHintProvider);
            Assert.NotNull(registered.SignatureHelpProvider);
            Assert.NotNull(registered.CodeActionProvider);

            var razor = Assert.Single(context.LanguageProviders, p => p.LanguageId == "razor");
            Assert.Contains(".razor", razor.FileExtensions);
            Assert.Contains(".cshtml", razor.FileExtensions);
            Assert.NotNull(razor.SyntaxHighlightProvider);
        }
        finally
        {
            plugin.Shutdown();
        }
    }

    private sealed class FakePluginContext : IPluginContext
    {
        public List<ILanguageProvider> LanguageProviders { get; } = [];
        public ICommandService Commands => throw new NotSupportedException();
        public IPluginCache Cache { get; } = new FakePluginCache();

        public void RegisterLanguageProvider(ILanguageProvider provider) => LanguageProviders.Add(provider);
        public void RegisterExplorerProvider(IExplorerProvider provider) { }
    }

    private sealed class FakePluginCache : IPluginCache
    {
        public string CacheDirectory => Path.GetTempPath();
        public Task WriteAsync(string key, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<byte[]?> ReadAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult<byte[]?>(null);
        public Task ClearAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
