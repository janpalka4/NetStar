using NetStar.Core.Editor;
using NetStar.Plugin.CSharp;
using Xunit;

namespace NetStar.Tests;

public class ProjectAssetsReferenceLoaderTests
{
    [Fact]
    public async Task CSharpWorkspace_ResolvesXunitFromProjectAssetsJson()
    {
        var testProjectDir = FindRepoRoot();
        var refs = ProjectAssetsReferenceLoader.DiscoverReferenceAssemblies(
            Path.Combine(testProjectDir, "tests", "NetStar.Tests"));

        Assert.Contains(refs, p => Path.GetFileName(p).Equals("xunit.core.dll", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(refs, p => Path.GetFileName(p).Equals("xunit.assert.dll", StringComparison.OrdinalIgnoreCase));

        using var workspace = new CSharpWorkspaceService();
        workspace.SetAdditionalReferences(refs);

        var diagnostics = new CSharpDiagnosticProvider(workspace)
        {
            EnableSemanticDiagnostics = true
        };

        var doc = new TextDocument(
            """
            using Xunit;

            namespace Sample;

            public sealed class SampleTests
            {
                [Fact]
                public void Works()
                {
                    Assert.Equal(2, 1 + 1);
                }
            }
            """,
            Path.Combine(testProjectDir, "tests", "NetStar.Tests", "SampleTests.cs"));

        var result = await diagnostics.GetDiagnosticsAsync(doc, CancellationToken.None);
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "CS0246" || d.Id == "CS0103");
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NetStar.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate NetStar.sln above " + AppContext.BaseDirectory);
    }
}
