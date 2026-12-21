using System.Runtime.InteropServices;
using System.Text;

namespace NetStar.Core.Diagnostics;

/// <summary>
/// Writes unhandled exception crash reports to the user's application data directory
/// (<c>~/.config/NetStar/logs/</c> on Linux, <c>%APPDATA%\NetStar\logs\</c> on Windows,
/// <c>~/Library/Application Support/NetStar/logs/</c> on macOS).
/// </summary>
public static class CrashLogger
{
    private static readonly object WriteLock = new();
    private static int _installed;

    public static string LogDirectory { get; } = ResolveLogDirectory();

    public static void InstallGlobalHandlers()
    {
        if (Interlocked.Exchange(ref _installed, 1) != 0)
        {
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                WriteCrashReport("AppDomain.UnhandledException", ex, isTerminating: e.IsTerminating);
            }
            else
            {
                WriteRawReport("AppDomain.UnhandledException", e.ExceptionObject?.ToString() ?? "Unknown error", e.IsTerminating);
            }
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            WriteCrashReport("TaskScheduler.UnobservedTaskException", e.Exception, isTerminating: false);
            e.SetObserved();
        };
    }

    public static string? WriteCrashReport(string source, Exception exception, bool isTerminating = false)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return WriteRawReport(source, exception.ToString(), isTerminating);
    }

    private static string? WriteRawReport(string source, string details, bool isTerminating)
    {
        try
        {
            lock (WriteLock)
            {
                Directory.CreateDirectory(LogDirectory);
                var now = DateTimeOffset.UtcNow;
                var fileName = $"crash-{now:yyyyMMdd-HHmmss-fff}.log";
                var fullPath = Path.Combine(LogDirectory, fileName);
                var latestPath = Path.Combine(LogDirectory, "latest-crash.log");

                var sb = new StringBuilder();
                sb.AppendLine("=== NetStar IDE Crash Report ===");
                sb.AppendLine($"Timestamp (UTC): {now:O}");
                sb.AppendLine($"Version:         {AppVersion.Current}");
                sb.AppendLine($"Source:          {source}");
                sb.AppendLine($"Terminating:     {isTerminating}");
                sb.AppendLine($"OS:              {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
                sb.AppendLine($"Runtime:         {RuntimeInformation.FrameworkDescription}");
                sb.AppendLine();
                sb.AppendLine(details);

                var content = sb.ToString();
                File.WriteAllText(fullPath, content, Encoding.UTF8);
                File.WriteAllText(latestPath, content, Encoding.UTF8);
                return fullPath;
            }
        }
        catch
        {
            // Crash logging must never throw and mask the original exception.
            return null;
        }
    }

    private static string ResolveLogDirectory()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            baseDir = Path.GetTempPath();
        }

        return Path.Combine(baseDir, "NetStar", "logs");
    }
}
