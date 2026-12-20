using NetStar.Core.Workspace;
using Xunit;

namespace NetStar.Tests;

public sealed class RecentSolutionsServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"netstar-recent-tests-{Guid.NewGuid():N}");
    private readonly string _storagePath;

    public RecentSolutionsServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
        _storagePath = Path.Combine(_tempDir, "recent.json");
    }

    [Fact]
    public async Task GetRecentAsync_ReturnsEmpty_WhenFileDoesNotExist()
    {
        var service = new RecentSolutionsService(_storagePath);

        var items = await service.GetRecentAsync();

        Assert.Empty(items);
    }

    [Fact]
    public async Task AddOrUpdateAsync_DeduplicatesAndOrdersMostRecentFirst()
    {
        var service = new RecentSolutionsService(_storagePath);
        var pathA = Path.Combine(_tempDir, "ProjectA");
        var pathB = Path.Combine(_tempDir, "ProjectB");

        await service.AddOrUpdateAsync(pathA, "Project A");
        await Task.Delay(15);
        await service.AddOrUpdateAsync(pathB, "Project B");
        await Task.Delay(15);
        await service.AddOrUpdateAsync(pathA, "Project A");

        var items = await service.GetRecentAsync();

        Assert.Equal(2, items.Count);
        Assert.Equal("Project A", items[0].Name);
        Assert.Equal("Project B", items[1].Name);
    }

    [Fact]
    public async Task RemoveAsync_RemovesMatchingEntry()
    {
        var service = new RecentSolutionsService(_storagePath);
        var pathA = Path.Combine(_tempDir, "ProjectA");

        await service.AddOrUpdateAsync(pathA, "Project A");
        await service.RemoveAsync(pathA);

        var items = await service.GetRecentAsync();
        Assert.Empty(items);
    }

    [Fact]
    public async Task GetRecentAsync_ReturnsEmpty_WhenJsonIsCorrupt()
    {
        await File.WriteAllTextAsync(_storagePath, "corrupted json!!!");
        var service = new RecentSolutionsService(_storagePath);

        var items = await service.GetRecentAsync();

        Assert.Empty(items);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
