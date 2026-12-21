using NetStar.Core.Search;
using Xunit;

namespace NetStar.Tests;

public sealed class FindReplaceServiceTests
{
    [Fact]
    public async Task FindAsync_SupportsMatchCaseWholeWordAndRegex()
    {
        var service = new FindReplaceService();
        const string text = "foo Foo foobar\nfoo_123 bar";

        // Case-insensitive substring
        var (all, err1) = await service.FindAsync(new FindOptions("foo", false, false, false, FindScope.CurrentFile), null, "a.cs", text);
        Assert.Null(err1);
        Assert.Equal(4, all.Count);

        // Match case
        var (caseMatches, _) = await service.FindAsync(new FindOptions("foo", true, false, false, FindScope.CurrentFile), null, "a.cs", text);
        Assert.Equal(3, caseMatches.Count);

        // Whole word
        var (wordMatches, _) = await service.FindAsync(new FindOptions("foo", false, true, false, FindScope.CurrentFile), null, "a.cs", text);
        Assert.Equal(2, wordMatches.Count);

        // Regex
        var (regexMatches, _) = await service.FindAsync(new FindOptions(@"foo_\d+", true, false, true, FindScope.CurrentFile), null, "a.cs", text);
        var single = Assert.Single(regexMatches);
        Assert.Equal(2, single.Line);
        Assert.Equal(1, single.Column);

        // Invalid regex returns error message cleanly
        var (empty, regexError) = await service.FindAsync(new FindOptions("[unclosed", false, false, true, FindScope.CurrentFile), null, "a.cs", text);
        Assert.Empty(empty);
        Assert.NotNull(regexError);
    }

    [Fact]
    public async Task ReplaceAllAsync_SupportsRegexGroupsAndScopes()
    {
        var root = Path.Combine(Path.GetTempPath(), "netstar-findreplace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var projA = Path.Combine(root, "ProjA");
            var projB = Path.Combine(root, "ProjB");
            Directory.CreateDirectory(projA);
            Directory.CreateDirectory(projB);

            await File.WriteAllTextAsync(Path.Combine(projA, "ProjA.csproj"), "<Project />");
            var fileA = Path.Combine(projA, "A.cs");
            await File.WriteAllTextAsync(fileA, "var id_1 = 10; var id_2 = 20;");

            await File.WriteAllTextAsync(Path.Combine(projB, "ProjB.csproj"), "<Project />");
            var fileB = Path.Combine(projB, "B.cs");
            await File.WriteAllTextAsync(fileB, "var id_3 = 30;");

            Assert.Equal(projA, FindReplaceService.ResolveProjectRoot(fileA, root));

            var service = new FindReplaceService();
            var options = new FindOptions(@"id_(\d+)", true, false, true, FindScope.CurrentProject);
            var (summary, error) = await service.ReplaceAllAsync(options, "item$1", root, fileA, "var id_1 = 10; var id_2 = 20;");

            Assert.Null(error);
            Assert.Equal(1, summary.FilesModified);
            Assert.Equal(2, summary.TotalReplacements);
            var pendingA = Assert.Single(summary.PendingReplacements);
            Assert.Equal(fileA, pendingA.FilePath);
            Assert.Equal("var item1 = 10; var item2 = 20;", pendingA.UpdatedText);
            // Disk files must NOT be auto-saved
            Assert.Equal("var id_1 = 10; var id_2 = 20;", await File.ReadAllTextAsync(fileA));
            Assert.Equal("var id_3 = 30;", await File.ReadAllTextAsync(fileB));

            // Solution scope returns pending edits for both files without modifying disk
            var solOptions = options with { Scope = FindScope.Solution };
            var (solSummary, solError) = await service.ReplaceAllAsync(solOptions, "item$1", root, fileA, pendingA.UpdatedText);
            Assert.Null(solError);
            Assert.Equal(1, solSummary.TotalReplacements);
            var pendingB = Assert.Single(solSummary.PendingReplacements);
            Assert.Equal(fileB, pendingB.FilePath);
            Assert.Equal("var item3 = 30;", pendingB.UpdatedText);
            Assert.Equal("var id_3 = 30;", await File.ReadAllTextAsync(fileB));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
