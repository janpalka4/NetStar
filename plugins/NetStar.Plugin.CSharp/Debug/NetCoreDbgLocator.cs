using System.Runtime.InteropServices;

namespace NetStar.Plugin.CSharp.Debug;

/// <summary>
/// Locates the <c>netcoredbg</c> binary, preferring the bundled copy inside the plugin directory
/// (<c>netcoredbg/&lt;rid&gt;/</c> or <c>netcoredbg/</c>) with a fallback to <c>PATH</c>.
/// </summary>
public static class NetCoreDbgLocator
{
    public static string ExecutableFileName => OperatingSystem.IsWindows() ? "netcoredbg.exe" : "netcoredbg";

    public static string GetCurrentRid()
    {
        var os = OperatingSystem.IsWindows() ? "win"
            : OperatingSystem.IsMacOS() ? "osx"
            : "linux";

        var arch = RuntimeInformation.OSArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "x86",
            _ => "x64"
        };

        return $"{os}-{arch}";
    }

    public static string? Locate(string? pluginBaseDirectory = null, string? pathEnvironment = null)
    {
        var exeName = ExecutableFileName;
        var baseDir = pluginBaseDirectory ?? Path.GetDirectoryName(typeof(NetCoreDbgLocator).Assembly.Location);

        if (!string.IsNullOrWhiteSpace(baseDir))
        {
            var rid = GetCurrentRid();
            var candidates = new[]
            {
                Path.Combine(baseDir, "netcoredbg", rid, exeName),
                Path.Combine(baseDir, "netcoredbg", exeName),
                Path.Combine(baseDir, exeName)
            };

            foreach (var candidate in candidates)
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        var pathValue = pathEnvironment ?? Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathValue))
        {
            foreach (var dir in pathValue.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    var candidate = Path.Combine(dir, exeName);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch
                {
                    // Ignore invalid PATH segments.
                }
            }
        }

        return null;
    }
}
