using NetStar.Plugin.CSharp.Debug;
using Xunit;

namespace NetStar.Tests;

public sealed class NetCoreDbgLocatorTests : IDisposable
{
    private readonly string _tempDir;

    public NetCoreDbgLocatorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"netstar-ncd-{Guid.NewGuid():N}");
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
    public void Locate_PrefersBundledRidDirectoryOverPath()
    {
        var pluginDir = Path.Combine(_tempDir, "plugin");
        var ridDir = Path.Combine(pluginDir, "netcoredbg", NetCoreDbgLocator.GetCurrentRid());
        var pathDir = Path.Combine(_tempDir, "path");
        Directory.CreateDirectory(ridDir);
        Directory.CreateDirectory(pathDir);

        var bundledExe = Path.Combine(ridDir, NetCoreDbgLocator.ExecutableFileName);
        var pathExe = Path.Combine(pathDir, NetCoreDbgLocator.ExecutableFileName);
        File.WriteAllText(bundledExe, "stub");
        File.WriteAllText(pathExe, "stub");

        var found = NetCoreDbgLocator.Locate(pluginDir, pathDir);
        Assert.Equal(bundledExe, found);
    }

    [Fact]
    public void Locate_FallsBackToPathWhenNotBundled()
    {
        var pluginDir = Path.Combine(_tempDir, "empty-plugin");
        var pathDir = Path.Combine(_tempDir, "path");
        Directory.CreateDirectory(pluginDir);
        Directory.CreateDirectory(pathDir);

        var pathExe = Path.Combine(pathDir, NetCoreDbgLocator.ExecutableFileName);
        File.WriteAllText(pathExe, "stub");

        var found = NetCoreDbgLocator.Locate(pluginDir, pathDir);
        Assert.Equal(pathExe, found);
    }

    [Fact]
    public void Locate_ReturnsNullWhenMissing()
    {
        var found = NetCoreDbgLocator.Locate(Path.Combine(_tempDir, "none"), string.Empty);
        Assert.Null(found);
    }
}
