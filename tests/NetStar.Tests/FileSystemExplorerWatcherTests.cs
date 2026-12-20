using NetStar.Core.Explorer;
using Xunit;

namespace NetStar.Tests;

public sealed class FileSystemExplorerWatcherTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"netstar-watch-tests-{Guid.NewGuid():N}");

    public FileSystemExplorerWatcherTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task Watch_NotifiesParentDirectory_WhenFileCreated()
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watcher = new FileSystemExplorerWatcher(
            _tempDir,
            dir => tcs.TrySetResult(dir),
            debounceInterval: TimeSpan.FromMilliseconds(50));

        await File.WriteAllTextAsync(Path.Combine(_tempDir, "hello.cs"), "// hi");

        var notifiedDir = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(Path.GetFullPath(_tempDir), notifiedDir);
    }

    [Fact]
    public async Task Watch_Notifies_WhenFileDeleted()
    {
        var filePath = Path.Combine(_tempDir, "temp.txt");
        await File.WriteAllTextAsync(filePath, "data");

        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watcher = new FileSystemExplorerWatcher(
            _tempDir,
            dir => tcs.TrySetResult(dir),
            debounceInterval: TimeSpan.FromMilliseconds(50));

        File.Delete(filePath);

        var notifiedDir = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(Path.GetFullPath(_tempDir), notifiedDir);
    }

    [Fact]
    public async Task Watch_IgnoresChangesInsideGitDirectory()
    {
        var gitDir = Path.Combine(_tempDir, ".git");
        Directory.CreateDirectory(gitDir);

        var triggered = false;
        using var watcher = new FileSystemExplorerWatcher(
            _tempDir,
            _ => triggered = true,
            debounceInterval: TimeSpan.FromMilliseconds(50));

        await File.WriteAllTextAsync(Path.Combine(gitDir, "index"), "binary");
        await Task.Delay(250);

        Assert.False(triggered);
    }

    [Fact]
    public void FileSystemExplorerProvider_Watch_ReturnsNull_WhenDirectoryMissing()
    {
        var provider = new FileSystemExplorerProvider();
        var missing = Path.Combine(_tempDir, "does-not-exist");

        Assert.Null(provider.Watch(missing, _ => { }));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
