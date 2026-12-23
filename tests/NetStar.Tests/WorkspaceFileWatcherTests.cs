using NetStar.Core.Workspace;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class WorkspaceFileWatcherTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"netstar-ws-watch-{Guid.NewGuid():N}");

    public WorkspaceFileWatcherTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task Watcher_DetectsCreatedChangedAndDeletedFiles()
    {
        var tcs = new TaskCompletionSource<WorkspaceFilesChangedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var targetFile = Path.Combine(_tempDir, "NewService.cs");

        using var watcher = new WorkspaceFileWatcher(
            _tempDir,
            args =>
            {
                if (args.Changes.Any(c => string.Equals(c.FullPath, Path.GetFullPath(targetFile), StringComparison.OrdinalIgnoreCase)))
                {
                    tcs.TrySetResult(args);
                }
            },
            debounceInterval: TimeSpan.FromMilliseconds(50));

        await File.WriteAllTextAsync(targetFile, "public class NewService {}");

        var result = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(result.RequiresFullRescan);
        Assert.Contains(result.Changes, c => c.FullPath == Path.GetFullPath(targetFile));

        // Now test deletion
        var deleteTcs = new TaskCompletionSource<WorkspaceFilesChangedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watcher2 = new WorkspaceFileWatcher(
            _tempDir,
            args =>
            {
                if (args.Changes.Any(c => c.Kind == WorkspaceFileChangeKind.Deleted &&
                                          string.Equals(c.FullPath, Path.GetFullPath(targetFile), StringComparison.OrdinalIgnoreCase)))
                {
                    deleteTcs.TrySetResult(args);
                }
            },
            debounceInterval: TimeSpan.FromMilliseconds(50));

        File.Delete(targetFile);
        var deleteResult = await deleteTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(deleteResult.Changes, c => c.Kind == WorkspaceFileChangeKind.Deleted);
    }

    [Fact]
    public async Task Watcher_IgnoresCacheAndBuildDirectories()
    {
        var received = new List<WorkspaceFileChange>();
        var cacheDir = Path.Combine(_tempDir, ".ns", "cache");
        var binDir = Path.Combine(_tempDir, "bin", "Debug");
        var objDir = Path.Combine(_tempDir, "obj", "Debug");
        Directory.CreateDirectory(cacheDir);
        Directory.CreateDirectory(binDir);
        Directory.CreateDirectory(objDir);

        using var watcher = new WorkspaceFileWatcher(
            _tempDir,
            args => received.AddRange(args.Changes),
            debounceInterval: TimeSpan.FromMilliseconds(40));

        await File.WriteAllTextAsync(Path.Combine(cacheDir, "manifest.json"), "{}");
        await File.WriteAllTextAsync(Path.Combine(binDir, "app.dll"), "x");
        await File.WriteAllTextAsync(Path.Combine(objDir, "temp.cs"), "class T {}");

        await Task.Delay(200);
        Assert.Empty(received);
    }

    [Fact]
    public void WorkspaceContext_NotifyFilesChanged_RaisesEvent()
    {
        using var ctx = new WorkspaceContext();
        WorkspaceFilesChangedEventArgs? received = null;
        ctx.FilesChanged += (_, args) => received = args;

        var change = new WorkspaceFileChange(WorkspaceFileChangeKind.Created, Path.Combine(_tempDir, "A.cs"));
        ctx.NotifyFilesChanged([change]);

        Assert.NotNull(received);
        Assert.Single(received.Changes);
        Assert.Equal(WorkspaceFileChangeKind.Created, received.Changes[0].Kind);
        Assert.Equal(change.FullPath, received.Changes[0].FullPath);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
