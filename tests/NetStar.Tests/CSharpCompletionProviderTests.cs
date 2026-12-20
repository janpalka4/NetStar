using NetStar.Core.Editor;
using NetStar.Plugin.CSharp;
using Xunit;

namespace NetStar.Tests;

public sealed class CSharpCompletionProviderTests
{
    [Fact]
    public async Task GetCompletionsAsync_AfterConsoleDot_SuggestsWriteLine()
    {
        const string code = """
            public class Program
            {
                public static void Main()
                {
                    Console.
                }
            }
            """;

        var position = code.IndexOf("Console.", StringComparison.Ordinal) + "Console.".Length;
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCompletionProvider(workspace);
        var doc = new TextDocument(code, "Program.cs");

        var items = await provider.GetCompletionsAsync(doc, position, CancellationToken.None);

        Assert.NotEmpty(items);
        Assert.Contains(items, i => i.Label == "WriteLine");
    }

    [Fact]
    public async Task GetCompletionsAsync_WithPrefix_FiltersAndPrioritizesPrefixMatch()
    {
        const string code = """
            public class Program
            {
                public static void Main()
                {
                    Console.Wr
                }
            }
            """;

        var position = code.IndexOf("Console.Wr", StringComparison.Ordinal) + "Console.Wr".Length;
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCompletionProvider(workspace);
        var doc = new TextDocument(code, "Program.cs");

        var items = await provider.GetCompletionsAsync(doc, position, CancellationToken.None);

        Assert.NotEmpty(items);
        Assert.StartsWith("Wr", items[0].Label, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(items, i => i.Label == "WriteLine");
    }

    [Fact]
    public async Task GetCompletionsAsync_SuggestsLocalMethodsAndTypes()
    {
        const string code = """
            public class Greeter
            {
                public void SayHello() {}
                public void Run()
                {
                    Say
                }
            }
            """;

        var position = code.IndexOf("Say\n", StringComparison.Ordinal) + "Say".Length;
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCompletionProvider(workspace);
        var doc = new TextDocument(code, "Greeter.cs");

        var items = await provider.GetCompletionsAsync(doc, position, CancellationToken.None);

        Assert.Contains(items, i => i.Label == "SayHello");
    }

    [Fact]
    public async Task GetCompletionsAsync_HonorsCancellationToken()
    {
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCompletionProvider(workspace);
        var doc = new TextDocument("Console.", "Test.cs");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.GetCompletionsAsync(doc, 8, cts.Token));
    }

    [Fact]
    public async Task GetCompletionsAsync_InUsingDirective_OffersOnlyNamespaces()
    {
        const string code = "using Sys";
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCompletionProvider(workspace);
        var doc = new TextDocument(code, "UsingTest.cs");

        var items = await provider.GetCompletionsAsync(doc, code.Length, CancellationToken.None);

        Assert.NotEmpty(items);
        Assert.Contains(items, i => i.Label == "System" && i.Detail == "Namespace");
        Assert.All(items, i => Assert.Equal("Namespace", i.Detail));
    }

    [Fact]
    public async Task GetCompletionsAsync_InUsingDirectiveAfterDot_OffersOnlyChildNamespaces()
    {
        const string code = "using System.";
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCompletionProvider(workspace);
        var doc = new TextDocument(code, "UsingDotTest.cs");

        var items = await provider.GetCompletionsAsync(doc, code.Length, CancellationToken.None);

        Assert.NotEmpty(items);
        Assert.Contains(items, i => i.Label == "IO" && i.Detail == "Namespace");
        Assert.Contains(items, i => i.Label == "Collections" && i.Detail == "Namespace");
        Assert.DoesNotContain(items, i => i.Label == "Console");
        Assert.All(items, i => Assert.Equal("Namespace", i.Detail));
    }

    [Fact]
    public async Task GetCompletionsAsync_InUsingDirectiveWithTypePrefix_OffersMatchingType()
    {
        const string code = "using System.IO.Stream";
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCompletionProvider(workspace);
        var doc = new TextDocument(code, "UsingTypeTest.cs");

        var items = await provider.GetCompletionsAsync(doc, code.Length, CancellationToken.None);

        Assert.Contains(items, i => i.Label == "Stream" && i.Detail == "Class");
    }

    [Fact]
    public void ExtractIdentifierPrefix_ReturnsExpectedSlice()
    {
        Assert.Equal("Wr", CSharpCompletionProvider.ExtractIdentifierPrefix("Console.Wr", 10));
        Assert.Equal(string.Empty, CSharpCompletionProvider.ExtractIdentifierPrefix("Console.", 8));
        Assert.Equal("_foo", CSharpCompletionProvider.ExtractIdentifierPrefix("var x = _foo", 12));
    }
}
