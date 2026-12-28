using System.Xml.Linq;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Represents a NuGet package declared via a .NET 10+ file-based app directive
/// (for example <c>#:package MimeKit@4.15.1</c> or <c>#:package MimeKit</c>).
/// </summary>
public readonly record struct FileBasedPackageDirective(string Id, string? Version);

/// <summary>
/// Resolves NuGet <see cref="Microsoft.CodeAnalysis.MetadataReference"/> assembly paths for
/// <c>#:package</c> directives in standalone file-based C# apps from the local NuGet global
/// packages folder (<c>NUGET_PACKAGES</c> or <c>~/.nuget/packages</c>).
/// Works cross-platform on Windows, macOS, and Linux.
/// </summary>
public static class FileBasedPackageReferenceResolver
{
    private const int MaxResolvedPackages = 64;

    /// <summary>
    /// Parses all <c>#:package &lt;Id&gt;[@&lt;Version&gt;]</c> directives from a C# source document.
    /// Deduplicates by package ID (case-insensitive), keeping the last declaration.
    /// </summary>
    public static IReadOnlyList<FileBasedPackageDirective> ParsePackageDirectives(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var directives = new List<FileBasedPackageDirective>();
        var indexById = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        var i = 0;
        var length = text.Length;
        while (i < length)
        {
            while (i < length && text[i] is ' ' or '\t')
            {
                i++;
            }

            var lineStart = i;
            while (i < length && text[i] is not '\n' and not '\r')
            {
                i++;
            }

            var line = text.AsSpan(lineStart, i - lineStart);
            if (TryParsePackageDirectiveLine(line, out var directive))
            {
                if (indexById.TryGetValue(directive.Id, out var existingIndex))
                {
                    directives[existingIndex] = directive;
                }
                else
                {
                    indexById[directive.Id] = directives.Count;
                    directives.Add(directive);
                }
            }

            while (i < length && text[i] is '\n' or '\r')
            {
                i++;
            }
        }

        return directives;
    }

    private static bool TryParsePackageDirectiveLine(ReadOnlySpan<char> line, out FileBasedPackageDirective directive)
    {
        directive = default;
        const string prefix = "#:package";
        if (!line.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var rest = line[prefix.Length..];
        if (rest.IsEmpty || rest[0] is not ' ' and not '\t')
        {
            return false;
        }

        rest = rest.Trim();
        if (rest.IsEmpty)
        {
            return false;
        }

        // Take the first whitespace-delimited token as "<Id>[@<Version>]".
        var wsIdx = rest.IndexOfAny(' ', '\t');
        var spec = (wsIdx >= 0 ? rest[..wsIdx] : rest).Trim('"');
        if (spec.IsEmpty)
        {
            return false;
        }

        var atIdx = spec.IndexOf('@');
        string id;
        string? version;
        if (atIdx >= 0)
        {
            id = spec[..atIdx].Trim().ToString();
            var rawVersion = spec[(atIdx + 1)..].Trim();
            version = rawVersion.IsEmpty || rawVersion.Contains('*')
                ? null
                : rawVersion.ToString();
        }
        else
        {
            id = spec.Trim().ToString();
            version = null;
        }

        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        directive = new FileBasedPackageDirective(id, version);
        return true;
    }

    /// <summary>
    /// Returns the NuGet global packages folder using <paramref name="overrideRoot"/> when provided,
    /// otherwise <c>NUGET_PACKAGES</c>, otherwise <c>~/.nuget/packages</c> (cross-platform via
    /// <see cref="Environment.SpecialFolder.UserProfile"/>).
    /// </summary>
    public static string? GetNuGetPackagesRoot(string? overrideRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideRoot))
        {
            return Directory.Exists(overrideRoot) ? overrideRoot : null;
        }

        var envRoot = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        if (!string.IsNullOrWhiteSpace(envRoot) && Directory.Exists(envRoot))
        {
            return envRoot;
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            var defaultRoot = Path.Combine(userProfile, ".nuget", "packages");
            if (Directory.Exists(defaultRoot))
            {
                return defaultRoot;
            }
        }

        return null;
    }

    /// <summary>
    /// Resolves compile/runtime DLL paths for all <c>#:package</c> directives in <paramref name="sourceText"/>,
    /// including direct/transitive NuGet dependencies declared in each package's <c>.nuspec</c>.
    /// </summary>
    public static IReadOnlyList<string> ResolveReferenceAssemblies(
        string sourceText,
        string? nuGetPackagesRoot = null)
    {
        var directives = ParsePackageDirectives(sourceText);
        if (directives.Count == 0)
        {
            return [];
        }

        return ResolveReferenceAssemblies(directives, nuGetPackagesRoot);
    }

    /// <summary>
    /// Resolves compile/runtime DLL paths for the supplied <paramref name="directives"/>
    /// from the local NuGet global packages folder.
    /// </summary>
    public static IReadOnlyList<string> ResolveReferenceAssemblies(
        IEnumerable<FileBasedPackageDirective> directives,
        string? nuGetPackagesRoot = null)
    {
        ArgumentNullException.ThrowIfNull(directives);

        var packagesRoot = GetNuGetPackagesRoot(nuGetPackagesRoot);
        if (string.IsNullOrWhiteSpace(packagesRoot))
        {
            return [];
        }

        var maxMajor = Environment.Version.Major;
        var resolvedDlls = new List<string>();
        var seenFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visitedPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<(FileBasedPackageDirective Directive, bool AllowVersionFallback)>();

        foreach (var d in directives)
        {
            if (visitedPackages.Add(d.Id))
            {
                queue.Enqueue((d, false));
            }
        }

        while (queue.Count > 0 && visitedPackages.Count <= MaxResolvedPackages)
        {
            var (current, allowVersionFallback) = queue.Dequeue();
            var versionDir = FindPackageVersionDirectory(packagesRoot, current.Id, current.Version, allowVersionFallback);
            if (versionDir is null)
            {
                continue;
            }

            foreach (var dllPath in EnumeratePackageAssemblies(versionDir, maxMajor))
            {
                var fileName = Path.GetFileName(dllPath);
                if (seenFileNames.Add(fileName))
                {
                    resolvedDlls.Add(dllPath);
                }
            }

            foreach (var dep in ReadNuspecDependencies(versionDir, current.Id, maxMajor))
            {
                if (visitedPackages.Count >= MaxResolvedPackages)
                {
                    break;
                }

                if (visitedPackages.Add(dep.Id))
                {
                    queue.Enqueue((dep, true));
                }
            }
        }

        return resolvedDlls;
    }

    private static string? FindPackageVersionDirectory(
        string packagesRoot,
        string packageId,
        string? version,
        bool allowVersionFallback)
    {
        var packageDir = FindChildDirectoryCaseInsensitive(packagesRoot, packageId);
        if (packageDir is null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(version))
        {
            var exact = FindChildDirectoryCaseInsensitive(packageDir, version);
            if (exact is not null || !allowVersionFallback)
            {
                return exact;
            }
        }

        try
        {
            return Directory.EnumerateDirectories(packageDir)
                .OrderByDescending(d => ParseNuGetVersion(Path.GetFileName(d)))
                .ThenByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static string? FindChildDirectoryCaseInsensitive(string parentDir, string childName)
    {
        // Fast path: NuGet stores package IDs and versions lowercased on disk.
        var lowerCandidate = Path.Combine(parentDir, childName.ToLowerInvariant());
        if (Directory.Exists(lowerCandidate))
        {
            return lowerCandidate;
        }

        var exactCandidate = Path.Combine(parentDir, childName);
        if (Directory.Exists(exactCandidate))
        {
            return exactCandidate;
        }

        // Case-sensitive filesystem fallback (Linux/macOS with custom cache casing).
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(parentDir))
            {
                if (string.Equals(Path.GetFileName(dir), childName, StringComparison.OrdinalIgnoreCase))
                {
                    return dir;
                }
            }
        }
        catch
        {
            // Ignore unreadable directories.
        }

        return null;
    }

    private static IReadOnlyList<string> EnumeratePackageAssemblies(string versionDir, int maxMajor)
    {
        // Prefer ref/ assemblies when available, otherwise fall back to lib/.
        foreach (var subFolder in new[] { "ref", "lib" })
        {
            var containerDir = Path.Combine(versionDir, subFolder);
            if (!Directory.Exists(containerDir))
            {
                continue;
            }

            var bestTfmDir = SelectBestTfmDirectory(containerDir, maxMajor);
            if (bestTfmDir is null)
            {
                continue;
            }

            try
            {
                var dlls = Directory.EnumerateFiles(bestTfmDir, "*.dll", SearchOption.TopDirectoryOnly).ToList();
                if (dlls.Count > 0)
                {
                    return dlls;
                }
            }
            catch
            {
                // Ignore unreadable directories.
            }
        }

        return [];
    }

    private static string? SelectBestTfmDirectory(string containerDir, int maxMajor)
    {
        try
        {
            string? bestDir = null;
            var bestScore = int.MinValue;

            foreach (var dir in Directory.EnumerateDirectories(containerDir))
            {
                var name = Path.GetFileName(dir);
                var score = ScoreTargetFramework(name, maxMajor);
                if (score <= 0)
                {
                    continue;
                }

                // Ensure the folder actually contains at least one .dll file.
                if (!Directory.EnumerateFiles(dir, "*.dll", SearchOption.TopDirectoryOnly).Any())
                {
                    continue;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    bestDir = dir;
                }
            }

            return bestDir;
        }
        catch
        {
            return null;
        }
    }

    private static IReadOnlyList<FileBasedPackageDirective> ReadNuspecDependencies(
        string versionDir,
        string packageId,
        int maxMajor)
    {
        var nuspecPath = Path.Combine(versionDir, $"{packageId.ToLowerInvariant()}.nuspec");
        if (!File.Exists(nuspecPath))
        {
            try
            {
                nuspecPath = Directory.EnumerateFiles(versionDir, "*.nuspec", SearchOption.TopDirectoryOnly)
                    .FirstOrDefault() ?? string.Empty;
            }
            catch
            {
                return [];
            }
        }

        if (string.IsNullOrEmpty(nuspecPath) || !File.Exists(nuspecPath))
        {
            return [];
        }

        try
        {
            var doc = XDocument.Load(nuspecPath);
            var depsElement = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "dependencies");
            if (depsElement is null)
            {
                return [];
            }

            var groups = depsElement.Elements().Where(e => e.Name.LocalName == "group").ToList();
            IEnumerable<XElement> selectedDeps;
            if (groups.Count > 0)
            {
                XElement? bestGroup = null;
                var bestScore = int.MinValue;
                foreach (var group in groups)
                {
                    var tfm = group.Attribute("targetFramework")?.Value;
                    var score = string.IsNullOrWhiteSpace(tfm) ? 1 : ScoreTargetFramework(tfm, maxMajor);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestGroup = group;
                    }
                }

                selectedDeps = bestGroup is not null && bestScore > 0
                    ? bestGroup.Elements().Where(e => e.Name.LocalName == "dependency")
                    : [];
            }
            else
            {
                selectedDeps = depsElement.Elements().Where(e => e.Name.LocalName == "dependency");
            }

            var results = new List<FileBasedPackageDirective>();
            foreach (var dep in selectedDeps)
            {
                var id = dep.Attribute("id")?.Value;
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                var rawRange = dep.Attribute("version")?.Value;
                var minVersion = ExtractMinVersionFromRange(rawRange);
                results.Add(new FileBasedPackageDirective(id.Trim(), minVersion));
            }

            return results;
        }
        catch
        {
            return [];
        }
    }

    private static string? ExtractMinVersionFromRange(string? versionRange)
    {
        if (string.IsNullOrWhiteSpace(versionRange))
        {
            return null;
        }

        var trimmed = versionRange.Trim();
        // Handle NuGet version ranges like "[4.15.1, )" or "(1.0.0, 2.0.0)".
        if (trimmed[0] is '[' or '(')
        {
            var commaIdx = trimmed.IndexOf(',');
            var inner = (commaIdx >= 0 ? trimmed[1..commaIdx] : trimmed[1..].TrimEnd(']', ')')).Trim();
            return string.IsNullOrEmpty(inner) || inner.Contains('*') ? null : inner;
        }

        return trimmed.Contains('*') ? null : trimmed;
    }

    internal static int ScoreTargetFramework(string tfm, int maxMajor)
    {
        if (string.IsNullOrWhiteSpace(tfm))
        {
            return 0;
        }

        var normalized = tfm.Trim().TrimStart('.').ToLowerInvariant();
        var dashIdx = normalized.IndexOf('-');
        var baseTfm = dashIdx >= 0 ? normalized[..dashIdx] : normalized;
        var platform = dashIdx >= 0 ? normalized[(dashIdx + 1)..] : string.Empty;

        // Penalize platform-specific TFMs that don't match the current OS.
        var platformBonus = 0;
        if (!string.IsNullOrEmpty(platform))
        {
            var matchesOs =
                (platform.StartsWith("windows", StringComparison.Ordinal) && OperatingSystem.IsWindows()) ||
                (platform.StartsWith("macos", StringComparison.Ordinal) && OperatingSystem.IsMacOS()) ||
                (platform.StartsWith("maccatalyst", StringComparison.Ordinal) && OperatingSystem.IsMacCatalyst()) ||
                (platform.StartsWith("linux", StringComparison.Ordinal) && OperatingSystem.IsLinux());

            if (!matchesOs)
            {
                return 0;
            }

            // Prefer platform-neutral over platform-specific when both exist with same version.
            platformBonus = -1;
        }

        // Handle .NET Core 3.x style (e.g. netcoreapp3.1, .NETCoreApp3.1)
        if (baseTfm.StartsWith("netcoreapp", StringComparison.Ordinal))
        {
            var verStr = baseTfm["netcoreapp".Length..];
            if (TryParseMajorMinor(verStr, out var maj, out var min))
            {
                return 3000 + maj * 100 + min * 10 + platformBonus;
            }

            return 0;
        }

        // Handle .NET Standard (e.g. netstandard2.1, .NETStandard2.0)
        if (baseTfm.StartsWith("netstandard", StringComparison.Ordinal))
        {
            var verStr = baseTfm["netstandard".Length..];
            if (TryParseMajorMinor(verStr, out var maj, out var min))
            {
                return 2000 + maj * 100 + min * 10 + platformBonus;
            }

            return 0;
        }

        // Handle modern .NET (net5.0..net11.0, .NET5.0..etc.) and skip .NET Framework (net462, net48)
        if (baseTfm.StartsWith("net", StringComparison.Ordinal))
        {
            var verStr = baseTfm[3..];
            if (verStr.Contains('.') && TryParseMajorMinor(verStr, out var maj, out var min) && maj >= 5)
            {
                if (maj > maxMajor)
                {
                    return 0;
                }

                return 4000 + maj * 100 + min * 10 + platformBonus;
            }

            return 0;
        }

        return 0;
    }

    private static bool TryParseMajorMinor(string versionText, out int major, out int minor)
    {
        major = 0;
        minor = 0;
        if (!Version.TryParse(versionText, out var v))
        {
            return false;
        }

        major = v.Major;
        minor = Math.Max(0, v.Minor);
        return true;
    }

    private static (Version Version, bool IsStable) ParseNuGetVersion(string versionText)
    {
        var dashIdx = versionText.IndexOf('-');
        var isStable = dashIdx < 0;
        var corePart = dashIdx >= 0 ? versionText[..dashIdx] : versionText;
        var ver = Version.TryParse(corePart, out var parsed) ? parsed : new Version(0, 0);
        return (ver, isStable);
    }
}
