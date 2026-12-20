using NetStar.Core.Editor;
using NetStar.Plugin.CSharp;
using Xunit;

namespace NetStar.Tests;

public sealed class CSharpSignatureHelpProviderTests
{
    [Fact]
    public async Task GetSignatureHelpAsync_ReturnsMethodSignatureAndActiveParameter()
    {
        const string code = """
            public class Demo
            {
                public void Run()
                {
                    var p = Path.Combine("a", "b");
                }
            }
            """;

        var firstArgPos = code.IndexOf("\"a\"", StringComparison.Ordinal);
        var secondArgPos = code.IndexOf("\"b\"", StringComparison.Ordinal);

        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpSignatureHelpProvider(workspace);
        var doc = new TextDocument(code, "Demo.cs");

        var first = await provider.GetSignatureHelpAsync(doc, firstArgPos, CancellationToken.None);
        Assert.NotNull(first);
        Assert.Contains("Combine", first!.Signature);
        Assert.Contains("path1", first.Signature);
        Assert.Equal(0, first.ActiveParameter);

        var second = await provider.GetSignatureHelpAsync(doc, secondArgPos, CancellationToken.None);
        Assert.NotNull(second);
        Assert.Equal(1, second!.ActiveParameter);
        Assert.NotNull(second.Overloads);
        Assert.True(second.Overloads!.Count > 1);
        Assert.InRange(second.ActiveOverloadIndex, 0, second.Overloads.Count - 1);
    }

    [Fact]
    public async Task GetSignatureHelpAsync_OutsideCall_ReturnsNull()
    {
        const string code = "public class Demo { public void Run() { var x = 1; } }";
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpSignatureHelpProvider(workspace);
        var doc = new TextDocument(code, "Demo.cs");

        var result = await provider.GetSignatureHelpAsync(doc, 10, CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task GetSignatureHelpAsync_HonorsCancellationToken()
    {
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpSignatureHelpProvider(workspace);
        var doc = new TextDocument("Console.WriteLine(\"hi\");", "Demo.cs");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.GetSignatureHelpAsync(doc, 18, cts.Token));
    }
}
