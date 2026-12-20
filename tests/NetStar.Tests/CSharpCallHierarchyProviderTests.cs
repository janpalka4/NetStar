using NetStar.Core.Editor;
using NetStar.Plugin.CSharp;
using Xunit;

namespace NetStar.Tests;

public sealed class CSharpCallHierarchyProviderTests
{
    [Fact]
    public async Task PrepareIncomingAndOutgoing_ResolvesCSharpMethodCalls()
    {
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCallHierarchyProvider(workspace);

        const string source = """
            namespace Demo;

            public class Calculator
            {
                public int Compute()
                {
                    return Helper();
                }

                public int Helper()
                {
                    return Leaf();
                }

                public int Leaf() => 42;
            }
            """;

        var doc = new TextDocument(source, "/tmp/Calculator.cs", "csharp", "doc-ch");
        var helperPos = source.IndexOf("public int Helper()", StringComparison.Ordinal) + "public int ".Length;

        var item = await provider.PrepareAsync(doc, helperPos);
        Assert.NotNull(item);
        Assert.Equal("Helper", item.Name);

        var incoming = await provider.GetIncomingCallsAsync(item);
        Assert.Contains(incoming, c => c.Item.Name == "Compute");

        var outgoing = await provider.GetOutgoingCallsAsync(item);
        Assert.Contains(outgoing, c => c.Item.Name == "Leaf");
    }
}
