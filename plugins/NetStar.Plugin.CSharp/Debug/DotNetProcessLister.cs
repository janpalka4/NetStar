using System.Diagnostics;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp.Debug;

/// <summary>
/// Lists running .NET processes that can be attached to by <c>netcoredbg</c>.
/// </summary>
public static class DotNetProcessLister
{
    public static Task<IReadOnlyList<DebugProcessInfo>> ListAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<DebugProcessInfo>>(() =>
        {
            var currentPid = Environment.ProcessId;
            var results = new List<DebugProcessInfo>();

            foreach (var process in Process.GetProcesses())
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (process.Id == currentPid)
                    {
                        continue;
                    }

                    var cmdLine = TryReadCommandLine(process.Id);
                    var isDotNet =
                        string.Equals(process.ProcessName, "dotnet", StringComparison.OrdinalIgnoreCase) ||
                        (cmdLine is not null && cmdLine.Contains(".dll", StringComparison.OrdinalIgnoreCase));

                    if (isDotNet || HasDotNetRuntimeModule(process.Id))
                    {
                        results.Add(new DebugProcessInfo(process.Id, process.ProcessName, cmdLine));
                    }
                }
                catch
                {
                    // Skip processes without read permissions or that exited during enumeration.
                }
                finally
                {
                    process.Dispose();
                }
            }

            return results
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(p => p.ProcessId)
                .ToList();
        }, cancellationToken);
    }

    private static string? TryReadCommandLine(int pid)
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        try
        {
            var path = $"/proc/{pid}/cmdline";
            if (!File.Exists(path))
            {
                return null;
            }

            var text = File.ReadAllText(path);
            return string.IsNullOrWhiteSpace(text) ? null : text.Replace('\0', ' ').Trim();
        }
        catch
        {
            return null;
        }
    }

    private static bool HasDotNetRuntimeModule(int pid)
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        try
        {
            var mapsPath = $"/proc/{pid}/maps";
            if (!File.Exists(mapsPath))
            {
                return false;
            }

            foreach (var line in File.ReadLines(mapsPath))
            {
                if (line.Contains("libcoreclr.so", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch
        {
            // Permission denied or exited.
        }

        return false;
    }
}
