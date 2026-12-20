using NetStar.Core.Editor;
using NetStar.Plugin.CSharp;
using Xunit;

namespace NetStar.Tests;

public sealed class CSharpCodeActionProviderTests
{
    [Fact]
    public async Task GetCodeActionsAsync_UnresolvedStringBuilder_SuggestsUsingSystemText()
    {
        const string code = """
            public class Demo
            {
                public void Run()
                {
                    StringBuilder sb = new();
                }
            }
            """;

        var position = code.IndexOf("StringBuilder", StringComparison.Ordinal) + 3;
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCodeActionProvider(workspace);
        var doc = new TextDocument(code, "Demo.cs");

        var actions = await provider.GetCodeActionsAsync(doc, position, CancellationToken.None);

        var usingAction = Assert.Single(actions, a => a.Title == "using System.Text;");
        var edit = Assert.Single(usingAction.Edits);
        Assert.Equal(0, edit.Start);
        Assert.Contains("using System.Text;", edit.NewText);
    }

    [Fact]
    public async Task GetCodeActionsAsync_AlreadyImportedType_ReturnsEmpty()
    {
        const string code = """
            using System.Text;

            public class Demo
            {
                public void Run()
                {
                    StringBuilder sb = new();
                }
            }
            """;

        var position = code.IndexOf("StringBuilder", StringComparison.Ordinal) + 3;
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCodeActionProvider(workspace);
        var doc = new TextDocument(code, "Demo.cs");

        var actions = await provider.GetCodeActionsAsync(doc, position, CancellationToken.None);

        Assert.Empty(actions);
    }

    [Fact]
    public async Task GetCodeActionsAsync_InsertsAfterExistingUsings()
    {
        const string code = """
            using System;

            public class Demo
            {
                public void Run()
                {
                    StringBuilder sb = new();
                }
            }
            """;

        var position = code.IndexOf("StringBuilder", StringComparison.Ordinal) + 2;
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCodeActionProvider(workspace);
        var doc = new TextDocument(code, "Demo.cs");

        var actions = await provider.GetCodeActionsAsync(doc, position, CancellationToken.None);

        var usingAction = Assert.Single(actions, a => a.Title == "using System.Text;");
        var edit = Assert.Single(usingAction.Edits);
        Assert.Equal("using System;".Length, edit.Start);
    }

    [Fact]
    public async Task CompletionProvider_UnimportedType_SetsRequiredNamespace()
    {
        const string code = """
            public class Demo
            {
                public void Run()
                {
                    StringB
                }
            }
            """;

        var position = code.IndexOf("StringB", StringComparison.Ordinal) + "StringB".Length;
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCompletionProvider(workspace);
        var doc = new TextDocument(code, "Demo.cs");

        var items = await provider.GetCompletionsAsync(doc, position, CancellationToken.None);

        Assert.Contains(items, i => i.Label == "StringBuilder" && i.RequiredNamespace == "System.Text");
    }

    [Fact]
    public async Task GetCodeActionsAsync_HonorsCancellationToken()
    {
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCodeActionProvider(workspace);
        var doc = new TextDocument("StringBuilder sb;", "Demo.cs");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.GetCodeActionsAsync(doc, 3, cts.Token));
    }
}
