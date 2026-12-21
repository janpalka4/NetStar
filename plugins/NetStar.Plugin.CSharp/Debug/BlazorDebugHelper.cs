using System.Text.RegularExpressions;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp.Debug;

/// <summary>
/// Helpers supporting Blazor / ASP.NET Core debugging over <c>netcoredbg</c>:
/// server assembly selection (excluding <c>wwwroot/_framework</c> copies), web environment defaults,
/// Kestrel listening URL detection, and browser launch URL resolution.
/// </summary>
public static partial class BlazorDebugHelper
{
    private const string NowListeningMarker = "Now listening on:";

    public static bool IsWebOrBlazorProject(string? projectPath, string workspaceRoot)
    {
        if (!string.IsNullOrWhiteSpace(projectPath) && File.Exists(projectPath))
        {
            try
            {
                var content = File.ReadAllText(projectPath);
                if (content.Contains("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase) ||
                    content.Contains("Microsoft.NET.Sdk.Razor", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch
            {
                // Ignore unreadable project file.
            }
        }

        return ProjectAssetsReferenceLoader.SolutionUsesWebSdk(workspaceRoot);
    }

    public static Dictionary<string, string> BuildLaunchEnvironment(LaunchProfile profile, string workspaceRoot)
    {
        var env = new Dictionary<string, string>(profile.EnvironmentVariables, StringComparer.Ordinal);

        if (profile.ApplicationUrls.Count > 0 && !env.ContainsKey("ASPNETCORE_URLS"))
        {
            env["ASPNETCORE_URLS"] = string.Join(';', profile.ApplicationUrls);
        }

        if (IsWebOrBlazorProject(profile.ProjectPath, workspaceRoot))
        {
            if (!env.ContainsKey("ASPNETCORE_ENVIRONMENT"))
            {
                env["ASPNETCORE_ENVIRONMENT"] = "Development";
            }

            if (!env.ContainsKey("DOTNET_ENVIRONMENT"))
            {
                env["DOTNET_ENVIRONMENT"] = env["ASPNETCORE_ENVIRONMENT"];
            }
        }

        return env;
    }

    public static string? SelectServerAssembly(IEnumerable<string> candidatePaths, string assemblyName)
    {
        var expectedFile = $"{assemblyName}.dll";
        var filtered = candidatePaths
            .Where(path =>
            {
                if (!string.Equals(Path.GetFileName(path), expectedFile, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                var normalized = path.Replace('\\', '/');
                return !normalized.Contains("/wwwroot/", StringComparison.OrdinalIgnoreCase) &&
                       !normalized.Contains("/_framework/", StringComparison.OrdinalIgnoreCase) &&
                       !normalized.Contains("/ref/", StringComparison.OrdinalIgnoreCase) &&
                       !normalized.Contains("/refint/", StringComparison.OrdinalIgnoreCase);
            })
            .ToList();

        if (filtered.Count == 0)
        {
            return null;
        }

        // Prefer direct `bin/Debug/<tfm>/<assembly>.dll` over nested subdirectories.
        return filtered
            .OrderBy(path => GetDepthScore(path))
            .ThenByDescending(path => File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue)
            .FirstOrDefault();
    }

    public static string? ExtractListeningUrl(string? outputLine)
    {
        if (string.IsNullOrWhiteSpace(outputLine))
        {
            return null;
        }

        var idx = outputLine.IndexOf(NowListeningMarker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return null;
        }

        var rest = outputLine[(idx + NowListeningMarker.Length)..].Trim();
        var match = UrlRegex().Match(rest);
        return match.Success ? match.Value : null;
    }

    public static string? ResolveBrowserUrl(LaunchProfile profile, string? listeningUrl = null)
    {
        string? baseUrl = null;
        if (!string.IsNullOrWhiteSpace(listeningUrl))
        {
            baseUrl = listeningUrl.Trim();
        }
        else if (profile.ApplicationUrls.Count > 0)
        {
            baseUrl = profile.ApplicationUrls.FirstOrDefault(u => u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                      ?? profile.ApplicationUrls[0];
        }

        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(profile.LaunchUrl))
        {
            return baseUrl;
        }

        var launchUrl = profile.LaunchUrl.Trim();
        if (launchUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            launchUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return launchUrl;
        }

        return $"{baseUrl.TrimEnd('/')}/{launchUrl.TrimStart('/')}";
    }

    private static int GetDepthScore(string path)
    {
        var normalized = path.Replace('\\', '/');
        var binIdx = normalized.LastIndexOf("/bin/", StringComparison.OrdinalIgnoreCase);
        if (binIdx < 0)
        {
            return int.MaxValue;
        }

        var relative = normalized[(binIdx + 5)..];
        return relative.Count(c => c == '/');
    }

    [GeneratedRegex(@"https?://\S+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlRegex();
}
