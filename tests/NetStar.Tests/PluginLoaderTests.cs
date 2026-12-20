using NetStar.Core.Plugins;
using Xunit;

namespace NetStar.Tests;

public sealed class PluginLoaderTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"netstar-plugin-tests-{Guid.NewGuid():N}");

    public PluginLoaderTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task LoadFromDirectoryAsync_ReportsProgress_WhenDirectoryMissing()
    {
        var loader = new PluginLoader();
        var missingDir = Path.Combine(_tempDir, "missing");
        var messages = new List<PluginLoadProgress>();
        var progress = new SyncProgress<PluginLoadProgress>(messages.Add);

        var loaded = await loader.LoadFromDirectoryAsync(missingDir, progress);

        Assert.Empty(loaded);
        Assert.NotEmpty(messages);
    }

    [Fact]
    public async Task LoadFromDirectoryAsync_ReportsProgress_WhenDirectoryEmpty()
    {
        var loader = new PluginLoader();
        var messages = new List<PluginLoadProgress>();
        var progress = new SyncProgress<PluginLoadProgress>(messages.Add);

        var loaded = await loader.LoadFromDirectoryAsync(_tempDir, progress);

        Assert.Empty(loaded);
        Assert.NotEmpty(messages);
    }

    [Fact]
    public async Task LoadFromDirectoryAsync_RespectsCancellation()
    {
        var pluginDir = Path.Combine(_tempDir, "dummy");
        Directory.CreateDirectory(pluginDir);
        await File.WriteAllTextAsync(
            Path.Combine(pluginDir, "manifest.json"),
            """{"id":"dummy","name":"Dummy","version":"1.0.0","entryAssembly":"Dummy.dll"}""");

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var loader = new PluginLoader();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => loader.LoadFromDirectoryAsync(_tempDir, cancellationToken: cts.Token));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
