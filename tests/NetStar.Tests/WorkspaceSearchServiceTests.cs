using NetStar.Core.Search;
using Xunit;

namespace NetStar.Tests;

public sealed class WorkspaceSearchServiceTests
{
    [Fact]
    public void ScoreMatch_PrefersExactAndCamelHumps()
    {
        var exact = WorkspaceSearchService.ScoreMatch("Program.cs", "Program.cs");
        var prefix = WorkspaceSearchService.ScoreMatch("Program.cs", "Prog");
        var camelHumps = WorkspaceSearchService.ScoreMatch("SqlExecutionPlanControl.cs", "sepc");
        var miss = WorkspaceSearchService.ScoreMatch("Program.cs", "xyz");

        Assert.True(exact > prefix);
        Assert.True(prefix > camelHumps);
        Assert.True(camelHumps > 0);
        Assert.Equal(0, miss);
    }

    [Fact]
    public async Task SearchAsync_FindsFilesSymbolsAndText_WhileSkippingBuildArtifacts()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "netstar-search-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, "src"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "bin", "Debug"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "obj"));

            await File.WriteAllTextAsync(
                Path.Combine(tempRoot, "src", "OrderService.cs"),
                """
                namespace Demo;

                public sealed class OrderService
                {
                    public void ProcessOrder()
                    {
                        var marker = "UNIQUE_SEARCH_TOKEN";
                    }
                }
                """);

            await File.WriteAllTextAsync(
                Path.Combine(tempRoot, "bin", "Debug", "IgnoredOrder.cs"),
                "public class IgnoredOrder { var x = \"UNIQUE_SEARCH_TOKEN\"; }");

            await File.WriteAllTextAsync(
                Path.Combine(tempRoot, "obj", "IgnoredObj.cs"),
                "public class IgnoredObj { }");

            var service = new WorkspaceSearchService();

            // File search with CamelHumps
            var files = await service.SearchAsync(tempRoot, "os", WorkspaceSearchScope.Files);
            Assert.Contains(files, r => r.Title == "OrderService.cs");
            Assert.DoesNotContain(files, r => r.RelativePath.Contains("bin") || r.RelativePath.Contains("obj"));

            // Symbol search
            var symbols = await service.SearchAsync(tempRoot, "ProcessOrder", WorkspaceSearchScope.Symbols);
            var member = Assert.Single(symbols, r => r.Kind == WorkspaceSearchResultKind.Member);
            Assert.Equal("ProcessOrder", member.Title);
            Assert.Equal(5, member.Line);

            // Text search
            var text = await service.SearchAsync(tempRoot, "UNIQUE_SEARCH_TOKEN", WorkspaceSearchScope.Text);
            var hit = Assert.Single(text);
            Assert.Equal(WorkspaceSearchResultKind.Text, hit.Kind);
            Assert.Equal(7, hit.Line);
            Assert.Contains("UNIQUE_SEARCH_TOKEN", hit.Preview);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }
}
