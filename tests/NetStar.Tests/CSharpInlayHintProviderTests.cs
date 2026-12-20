using NetStar.Core.Editor;
using NetStar.Plugin.CSharp;
using Xunit;

namespace NetStar.Tests;

public sealed class CSharpInlayHintProviderTests
{
    [Fact]
    public async Task GetInlayHintsAsync_ResolvesVarTypesAndForEach()
    {
        const string code = """
            public class Demo
            {
                public void Run()
                {
                    var text = "hello";
                    var count = 42;
                    var list = new List<string>();
                    foreach (var item in list)
                    {
                    }
                }
            }
            """;

        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpInlayHintProvider(workspace);
        var doc = new TextDocument(code, "Demo.cs");

        var result = await provider.GetInlayHintsAsync(doc, CancellationToken.None);

        Assert.Equal(doc.Version, result.DocumentVersion);
        Assert.Equal(4, result.Hints.Count);
        Assert.Equal("string", result.Hints[0].Label);
        Assert.Equal("int", result.Hints[1].Label);
        Assert.Equal("List<string>", result.Hints[2].Label);
        Assert.Equal("string", result.Hints[3].Label);
        Assert.Equal(code.IndexOf("var text", StringComparison.Ordinal) + 3, result.Hints[0].Position);
    }

    [Fact]
    public async Task GetInlayHintsAsync_SkipsExplicitTypes()
    {
        const string code = """
            public class Demo
            {
                public void Run()
                {
                    string name = "NetStar";
                    int number = 1;
                }
            }
            """;

        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpInlayHintProvider(workspace);
        var doc = new TextDocument(code, "Demo.cs");

        var result = await provider.GetInlayHintsAsync(doc, CancellationToken.None);

        Assert.Empty(result.Hints);
    }

    [Fact]
    public async Task GetInlayHintsAsync_HonorsCancellationToken()
    {
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpInlayHintProvider(workspace);
        var doc = new TextDocument("var x = 1;", "Test.cs");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.GetInlayHintsAsync(doc, cts.Token));
    }
}
