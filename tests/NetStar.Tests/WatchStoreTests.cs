using NetStar.Core.Debug;
using Xunit;

namespace NetStar.Tests;

public sealed class WatchStoreTests : IDisposable
{
    private readonly string _tempDir;

    public WatchStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"netstar-watch-{Guid.NewGuid():N}");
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
    public void AddUpdateRemove_PersistsAlongsideBreakpoints()
    {
        var breakpoints = new BreakpointStore();
        breakpoints.LoadForWorkspace(_tempDir);
        breakpoints.ToggleBreakpoint(Path.Combine(_tempDir, "Program.cs"), 4);

        var watches = new WatchStore();
        watches.LoadForWorkspace(_tempDir);
        Assert.True(watches.Add("items.Count"));
        Assert.False(watches.Add("items.Count")); // duplicate ignored
        Assert.True(watches.Add("user?.Name"));
        Assert.True(watches.Update(1, "user.Email"));

        var reloadedWatches = new WatchStore();
        reloadedWatches.LoadForWorkspace(_tempDir);
        Assert.Equal(["items.Count", "user.Email"], reloadedWatches.Expressions.ToArray());

        var reloadedBreakpoints = new BreakpointStore();
        reloadedBreakpoints.LoadForWorkspace(_tempDir);
        Assert.Single(reloadedBreakpoints.AllBreakpoints);

        Assert.True(reloadedWatches.Remove("items.Count"));
        Assert.Equal(["user.Email"], reloadedWatches.Expressions.ToArray());
    }
}
