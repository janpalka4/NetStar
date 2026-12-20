using NetStar.Core.Launch;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class LaunchServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"netstar-launch-tests-{Guid.NewGuid():N}");

    public LaunchServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task RefreshAsync_SelectsHighestPriorityProviderAndPersistsProfile()
    {
        var service = new LaunchService();
        service.Register(new FakeLaunchProvider("low", priority: 1, [
            new LaunchProfile { Id = "low::p1", Name = "Low" }
        ]));
        service.Register(new FakeLaunchProvider("high", priority: 10, [
            new LaunchProfile { Id = "high::http", Name = "http", ProjectName = "Api" },
            new LaunchProfile { Id = "high::https", Name = "https", ProjectName = "Api" }
        ]));

        await service.RefreshAsync(_tempDir);

        Assert.Equal(2, service.Profiles.Count);
        Assert.Equal("high::http", service.SelectedProfile?.Id);

        service.SelectProfile("high::https");
        Assert.Equal("high::https", service.SelectedProfile?.Id);

        // Nová instance LaunchService musí obnovit uložený profil z .ns/workspace.json
        var secondService = new LaunchService();
        secondService.Register(new FakeLaunchProvider("high", priority: 10, [
            new LaunchProfile { Id = "high::http", Name = "http", ProjectName = "Api" },
            new LaunchProfile { Id = "high::https", Name = "https", ProjectName = "Api" }
        ]));

        await secondService.RefreshAsync(_tempDir);
        Assert.Equal("high::https", secondService.SelectedProfile?.Id);
    }

    [Fact]
    public async Task BuildAndRunAsync_TransitionsStateAndStreamsOutput()
    {
        var provider = new FakeLaunchProvider("fake", priority: 5, [
            new LaunchProfile { Id = "fake::app", Name = "App" }
        ]);
        var service = new LaunchService();
        service.Register(provider);

        var states = new List<LaunchState>();
        var output = new List<string>();
        service.StateChanged += (_, s) => states.Add(s);
        service.OutputReceived += (_, line) => output.Add(line.Text);

        await service.RefreshAsync(_tempDir);
        var ok = await service.BuildAndRunAsync();

        Assert.True(ok);
        Assert.Equal([LaunchState.Building, LaunchState.Running, LaunchState.Idle], states);
        Assert.Contains("build ok", output);
        Assert.Contains("run ok", output);
    }

    [Fact]
    public async Task BuildAndRunAsync_DoesNotRunWhenBuildFails()
    {
        var provider = new FakeLaunchProvider("fake", priority: 5, [
            new LaunchProfile { Id = "fake::app", Name = "App" }
        ])
        {
            BuildResult = false
        };
        var service = new LaunchService();
        service.Register(provider);

        await service.RefreshAsync(_tempDir);
        var ok = await service.BuildAndRunAsync();

        Assert.False(ok);
        Assert.True(provider.BuildCalled);
        Assert.False(provider.RunCalled);
        Assert.Equal(LaunchState.Idle, service.State);
    }

    [Fact]
    public async Task RefreshAsync_NullRootClearsProfiles()
    {
        var service = new LaunchService();
        service.Register(new FakeLaunchProvider("fake", priority: 5, [
            new LaunchProfile { Id = "fake::app", Name = "App" }
        ]));

        await service.RefreshAsync(_tempDir);
        Assert.Single(service.Profiles);

        await service.RefreshAsync(null);
        Assert.Empty(service.Profiles);
        Assert.Null(service.SelectedProfile);
        Assert.False(service.CanBuild);
        Assert.False(service.CanRun);
    }

    private sealed class FakeLaunchProvider(string id, int priority, IReadOnlyList<LaunchProfile> profiles) : ILaunchProvider
    {
        public string Id { get; } = id;
        public int Priority { get; } = priority;
        public bool BuildResult { get; set; } = true;
        public bool BuildCalled { get; private set; }
        public bool RunCalled { get; private set; }

        public bool CanHandle(string workspaceRoot) => true;

        public Task<IReadOnlyList<LaunchProfile>> DiscoverProfilesAsync(string workspaceRoot, CancellationToken cancellationToken = default) =>
            Task.FromResult(profiles);

        public Task<bool> BuildAsync(string workspaceRoot, LaunchProfile? profile, Action<LaunchOutputLine> output, CancellationToken cancellationToken = default)
        {
            BuildCalled = true;
            output(new LaunchOutputLine(BuildResult ? "build ok" : "build failed", !BuildResult));
            return Task.FromResult(BuildResult);
        }

        public Task<bool> RunAsync(string workspaceRoot, LaunchProfile profile, Action<LaunchOutputLine> output, CancellationToken cancellationToken = default)
        {
            RunCalled = true;
            output(new LaunchOutputLine("run ok"));
            return Task.FromResult(true);
        }

        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
