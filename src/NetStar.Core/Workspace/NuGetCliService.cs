using System.Diagnostics;
using System.Text.RegularExpressions;

namespace NetStar.Core.Workspace;

public sealed record NuGetPackageReference(string Id, string RequestedVersion, string ResolvedVersion);

/// <summary>
/// Wraps <c>dotnet list package</c>, <c>dotnet add package</c>, and <c>dotnet remove package</c>
/// for lightweight NuGet package management.
/// </summary>
public sealed class NuGetCliService
{
    private static readonly Regex PackageLineRegex = new(
        @"^\s*>\s+(?<id>\S+)\s+(?<req>\S+)\s+(?<res>\S+)",
        RegexOptions.Compiled);

    public async Task<IReadOnlyList<NuGetPackageReference>> ListPackagesAsync(
        string projectPath,
        CancellationToken cancellationToken = default)
    {
        var (exitCode, output) = await RunDotNetAsync(["list", projectPath, "package"], cancellationToken).ConfigureAwait(false);
        return exitCode == 0 ? ParsePackageList(output) : [];
    }

    public async Task<bool> AddPackageAsync(
        string projectPath,
        string packageId,
        string? version = null,
        CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "add", projectPath, "package", packageId };
        if (!string.IsNullOrWhiteSpace(version))
        {
            args.Add("--version");
            args.Add(version);
        }

        var (exitCode, _) = await RunDotNetAsync(args, cancellationToken).ConfigureAwait(false);
        return exitCode == 0;
    }

    public async Task<bool> RemovePackageAsync(
        string projectPath,
        string packageId,
        CancellationToken cancellationToken = default)
    {
        var (exitCode, _) = await RunDotNetAsync(["remove", projectPath, "package", packageId], cancellationToken).ConfigureAwait(false);
        return exitCode == 0;
    }

    public async Task<IReadOnlyList<(string Id, string Version, string Description)>> SearchPackagesAsync(
        string query,
        int take = 15,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var url = $"https://api-v2v3search-0.nuget.org/query?q={Uri.EscapeDataString(query)}&take={take}&prerelease=false";
            var json = await http.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var results = new List<(string, string, string)>();
            if (doc.RootElement.TryGetProperty("data", out var data))
            {
                foreach (var item in data.EnumerateArray())
                {
                    var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? string.Empty : string.Empty;
                    var ver = item.TryGetProperty("version", out var vEl) ? vEl.GetString() ?? string.Empty : string.Empty;
                    var desc = item.TryGetProperty("description", out var dEl) ? dEl.GetString() ?? string.Empty : string.Empty;
                    if (!string.IsNullOrEmpty(id))
                    {
                        results.Add((id, ver, desc));
                    }
                }
            }

            return results;
        }
        catch
        {
            return [];
        }
    }

    public static IReadOnlyList<NuGetPackageReference> ParsePackageList(string output)
    {
        var results = new List<NuGetPackageReference>();
        foreach (var raw in output.Split('\n'))
        {
            var match = PackageLineRegex.Match(raw.TrimEnd('\r'));
            if (match.Success)
            {
                results.Add(new NuGetPackageReference(
                    match.Groups["id"].Value,
                    match.Groups["req"].Value,
                    match.Groups["res"].Value));
            }
        }

        return results;
    }

    private static async Task<(int ExitCode, string Output)> RunDotNetAsync(
        IEnumerable<string> args,
        CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };

        foreach (var arg in args)
        {
            process.StartInfo.ArgumentList.Add(arg);
        }

        process.Start();
        var stdout = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return (process.ExitCode, stdout);
    }
}
