using NetStar.Core.Editor;
using NetStar.Plugin.CSharp;
using Xunit;

namespace NetStar.Tests;

public sealed class RazorCompletionProviderTests
{
    [Fact]
    public async Task GetCompletionsAsync_SuggestsDirectivesAfterAtSign()
    {
        var provider = new RazorCompletionProvider();
        var doc = new TextDocument("@pa", "Index.razor", "razor");

        var items = await provider.GetCompletionsAsync(doc, 3, CancellationToken.None);

        Assert.Contains(items, i => i.Label == "@page");
        Assert.DoesNotContain(items, i => i.Label == "@inject");
    }

    [Fact]
    public async Task GetCompletionsAsync_SuggestsHtmlTagsAndBlazorComponents()
    {
        var provider = new RazorCompletionProvider();
        var doc = new TextDocument("<Pa", "Index.razor", "razor");

        var items = await provider.GetCompletionsAsync(doc, 3, CancellationToken.None);

        Assert.Contains(items, i => i.Label == "PageTitle");
        Assert.DoesNotContain(items, i => i.Label == "div");
    }

    [Fact]
    public async Task GetCompletionsAsync_SuggestsRazorAttributesInsideTag()
    {
        var provider = new RazorCompletionProvider();
        var doc = new TextDocument("<button @on", "Index.razor", "razor");

        var items = await provider.GetCompletionsAsync(doc, 11, CancellationToken.None);

        Assert.Contains(items, i => i.Label == "@onclick");
        Assert.Contains(items, i => i.Label == "@onchange");
        Assert.DoesNotContain(items, i => i.Label == "class");
    }

    [Fact]
    public async Task GetCompletionsAsync_DiscoversProjectAndFrameworkRazorComponents()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"netstar-razor-comp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(tempDir, "Components"));
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "DemoWeb.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """);
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "Components", "MyCustomCard.razor"),
                "<div>Custom</div>");

            var refs = ProjectAssetsReferenceLoader.DiscoverReferenceAssemblies(tempDir);
            using var workspace = new CSharpWorkspaceService();
            workspace.SetAdditionalReferences(refs);
            workspace.SyncProjectContext(tempDir);

            var provider = new RazorCompletionProvider(workspaceService: workspace);
            var doc = new TextDocument("<My", "Home.razor", "razor");
            var projectItems = await provider.GetCompletionsAsync(doc, 3, CancellationToken.None);
            Assert.Contains(projectItems, i => i.Label == "MyCustomCard" && i.Detail!.Contains("DemoWeb.Components"));

            var fwDoc = new TextDocument("<Virtualize", "Home.razor", "razor");
            var fwItems = await provider.GetCompletionsAsync(fwDoc, 11, CancellationToken.None);
            Assert.Contains(fwItems, i => i.Label == "Virtualize" && i.Detail!.Contains("Microsoft.AspNetCore.Components"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task GetCompletionsAsync_DoesNotRequireAlreadyImportedRazorUsing()
    {
        using var workspace = new CSharpWorkspaceService();
        var csharpCompletion = new CSharpCompletionProvider(workspace);
        var provider = new RazorCompletionProvider(csharpCompletion, workspace);

        const string content = """
            @page "/Error"
            @using System.Text

            @code {
                void Build()
                {
                    var sb = new StringBuil
                }
            }
            """;

        var cursorPos = content.IndexOf("StringBuil", StringComparison.Ordinal) + "StringBuil".Length;
        var doc = new TextDocument(content, "Error.razor", "razor");
        var items = await provider.GetCompletionsAsync(doc, cursorPos, CancellationToken.None);

        var sbItem = Assert.Single(items, i => i.Label == "StringBuilder");
        Assert.Null(sbItem.RequiredNamespace);
    }

    [Fact]
    public async Task GetCompletionsAsync_RequiresSystemIoForFileWhenImplicitUsingsDisabled()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"netstar-razor-noimplicit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "NoImplicit.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <ImplicitUsings>disable</ImplicitUsings>
                  </PropertyGroup>
                </Project>
                """);

            const string content = """
                @page "/Test"

                @code {
                    void Load()
                    {
                        var x = Fi
                    }
                }
                """;

            var pagePath = Path.Combine(tempDir, "Test.razor");
            await File.WriteAllTextAsync(pagePath, content);

            using var workspace = new CSharpWorkspaceService();
            workspace.SyncProjectContext(tempDir);
            var csharpCompletion = new CSharpCompletionProvider(workspace);
            var provider = new RazorCompletionProvider(csharpCompletion, workspace);

            var cursorPos = content.IndexOf("= Fi", StringComparison.Ordinal) + "= Fi".Length;
            var doc = new TextDocument(content, pagePath, "razor");
            var items = await provider.GetCompletionsAsync(doc, cursorPos, CancellationToken.None);

            var fileItem = Assert.Single(items, i => i.Label == "File" && i.RequiredNamespace == "System.IO");
            Assert.Equal("System.IO", fileItem.RequiredNamespace);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
