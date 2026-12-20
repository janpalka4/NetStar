using NetStar.Core.Explorer;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class ExplorerServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"netstar-explorer-tests-{Guid.NewGuid():N}");

    public ExplorerServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void ResolveProvider_ReturnsDefaultFileSystemProvider_WhenNoOverrideRegistered()
    {
        var service = new ExplorerService();

        var resolved = service.ResolveProvider(_tempDir);

        Assert.Equal(FileSystemExplorerProvider.ProviderId, resolved.Id);
    }

    [Fact]
    public void ResolveProvider_PrefersHigherPriorityPluginProvider_WhenCanHandleIsTrue()
    {
        var service = new ExplorerService();
        var dotnetProvider = new StubExplorerProvider("plugin.dotnet", "DotNet Solution", priority: 100, canHandle: true);

        service.Register(dotnetProvider);
        var resolved = service.ResolveProvider(_tempDir);

        Assert.Same(dotnetProvider, resolved);
    }

    [Fact]
    public void ResolveProvider_FallsBackToDefault_WhenPluginProviderCannotHandle()
    {
        var service = new ExplorerService();
        var dotnetProvider = new StubExplorerProvider("plugin.dotnet", "DotNet Solution", priority: 100, canHandle: false);

        service.Register(dotnetProvider);
        var resolved = service.ResolveProvider(_tempDir);

        Assert.Equal(FileSystemExplorerProvider.ProviderId, resolved.Id);
    }

    [Fact]
    public void Unregister_RemovesPluginProvider_ButCannotRemoveDefault()
    {
        var service = new ExplorerService();
        var dotnetProvider = new StubExplorerProvider("plugin.dotnet", "DotNet Solution", priority: 100, canHandle: true);
        service.Register(dotnetProvider);

        Assert.False(service.Unregister(FileSystemExplorerProvider.ProviderId));
        Assert.True(service.Unregister("plugin.dotnet"));
        Assert.Equal(FileSystemExplorerProvider.ProviderId, service.ResolveProvider(_tempDir).Id);
    }

    [Fact]
    public async Task FileSystemExplorerProvider_ListsDirectoriesFirst_SkipsGit_AndAssignsIcons()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, ".git"));
        Directory.CreateDirectory(Path.Combine(_tempDir, "src"));
        Directory.CreateDirectory(Path.Combine(_tempDir, "docs"));
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "Program.cs"), string.Empty);
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "NetStar.sln"), string.Empty);
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "app.json"), "{}");
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "README.md"), "# Hi");
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "NetStar.csproj"), "<Project />");

        var provider = new FileSystemExplorerProvider();
        var roots = await provider.GetRootsAsync(_tempDir);
        Assert.Single(roots);

        var children = await provider.GetChildrenAsync(roots[0]);

        Assert.DoesNotContain(children, c => c.Name == ".git");
        Assert.Equal(["docs", "src", "app.json", "NetStar.csproj", "NetStar.sln", "Program.cs", "README.md"],
            children.Select(c => c.Name).ToArray());

        Assert.Equal("folder", children.Single(c => c.Name == "src").IconKey);
        Assert.Equal("file.csharp", children.Single(c => c.Name == "Program.cs").IconKey);
        Assert.Equal("file.solution", children.Single(c => c.Name == "NetStar.sln").IconKey);
        Assert.Equal("file.project", children.Single(c => c.Name == "NetStar.csproj").IconKey);
        Assert.Equal("file.json", children.Single(c => c.Name == "app.json").IconKey);
        Assert.Equal("file.markdown", children.Single(c => c.Name == "README.md").IconKey);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class StubExplorerProvider(string id, string displayName, int priority, bool canHandle)
        : IExplorerProvider
    {
        public string Id { get; } = id;
        public string DisplayName { get; } = displayName;
        public int Priority { get; } = priority;

        public bool CanHandle(string rootPath) => canHandle;

        public Task<IReadOnlyList<ExplorerNode>> GetRootsAsync(
            string rootPath,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ExplorerNode>>([]);

        public Task<IReadOnlyList<ExplorerNode>> GetChildrenAsync(
            ExplorerNode node,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ExplorerNode>>([]);
    }
}
