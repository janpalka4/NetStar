using System.Text.Json;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Discovers NuGet compile/runtime reference assemblies from <c>obj/project.assets.json</c> files
/// in the opened solution so the Roslyn <see cref="Microsoft.CodeAnalysis.AdhocWorkspace"/> can
/// resolve package types (e.g. <c>Xunit</c>, <c>Avalonia</c>, <c>Microsoft.CodeAnalysis</c>).
/// </summary>
public static class ProjectAssetsReferenceLoader
{
    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", ".git", ".ns", ".vs", ".idea", "node_modules"
    };

    public static IReadOnlyList<string> DiscoverReferenceAssemblies(string solutionRoot)
    {
        if (string.IsNullOrWhiteSpace(solutionRoot) || !Directory.Exists(solutionRoot))
        {
            return [];
        }

        var result = new List<string>();
        var seenFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var assetsFiles = EnumerateProjectAssetsFiles(solutionRoot).ToList();
        var hasAspNetCore = SolutionUsesWebSdk(solutionRoot) || assetsFiles.Any(AssetsUsesAspNetCore);

        if (hasAspNetCore)
        {
            // In .NET 11+, Microsoft.Extensions.*.Abstractions.dll live in Microsoft.NETCore.App.Ref
            // rather than Microsoft.AspNetCore.App.Ref. Add ref packs FIRST so older transitive
            // NuGet copies (e.g. from a Blazor WASM Client project) cannot shadow them.
            foreach (var dllPath in DiscoverSharedFrameworkRefAssemblies("Microsoft.NETCore.App.Ref", "Microsoft.NETCore.App")
                         .Concat(DiscoverAspNetCoreRefAssemblies()))
            {
                var fileName = Path.GetFileName(dllPath);
                if (seenFileNames.Add(fileName))
                {
                    result.Add(dllPath);
                }
            }
        }

        foreach (var assetsPath in assetsFiles)
        {
            foreach (var dllPath in ReadReferenceAssembliesFromAssets(assetsPath))
            {
                var fileName = Path.GetFileName(dllPath);
                if (seenFileNames.Add(fileName))
                {
                    result.Add(dllPath);
                }
            }
        }

        return result;
    }

    public static bool SolutionUsesImplicitUsings(string solutionRoot)
    {
        if (string.IsNullOrWhiteSpace(solutionRoot) || !Directory.Exists(solutionRoot))
        {
            return true;
        }

        var foundProject = false;
        foreach (var csproj in EnumerateProjectFiles(solutionRoot))
        {
            foundProject = true;
            try
            {
                var text = File.ReadAllText(csproj);
                if (text.Contains("<ImplicitUsings>enable</ImplicitUsings>", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("<ImplicitUsings>true</ImplicitUsings>", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch
            {
                // Ignore unreadable project files.
            }
        }

        return !foundProject;
    }

    public static bool SolutionUsesNullable(string solutionRoot)
    {
        if (string.IsNullOrWhiteSpace(solutionRoot) || !Directory.Exists(solutionRoot))
        {
            return true;
        }

        var foundProject = false;
        foreach (var csproj in EnumerateProjectFiles(solutionRoot))
        {
            foundProject = true;
            try
            {
                var text = File.ReadAllText(csproj);
                if (text.Contains("<Nullable>enable</Nullable>", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("<Nullable>warnings</Nullable>", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("<Nullable>annotations</Nullable>", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch
            {
                // Ignore unreadable project files.
            }
        }

        return !foundProject;
    }

    public static bool SolutionUsesWebSdk(string solutionRoot)
    {
        if (string.IsNullOrWhiteSpace(solutionRoot) || !Directory.Exists(solutionRoot))
        {
            return false;
        }

        foreach (var csproj in EnumerateProjectFiles(solutionRoot))
        {
            try
            {
                var header = File.ReadAllText(csproj);
                if (header.Contains("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch
            {
                // Ignore unreadable project files.
            }
        }

        return false;
    }

    public static IReadOnlyList<string> DiscoverAspNetCoreRefAssemblies() =>
        DiscoverSharedFrameworkRefAssemblies("Microsoft.AspNetCore.App.Ref", "Microsoft.AspNetCore.App");

    public static IReadOnlyList<string> DiscoverSharedFrameworkRefAssemblies(string packName, string sharedName)
    {
        var dotnetRoot = FindDotNetRoot();
        if (string.IsNullOrWhiteSpace(dotnetRoot))
        {
            return [];
        }

        var packsDir = Path.Combine(dotnetRoot, "packs", packName);
        if (Directory.Exists(packsDir))
        {
            var latestPack = SelectLatestVersionDirectory(packsDir);
            if (latestPack is not null)
            {
                var refRoot = Path.Combine(latestPack, "ref");
                if (Directory.Exists(refRoot))
                {
                    var tfmDir = SelectLatestTfmDirectory(refRoot);
                    if (tfmDir is not null)
                    {
                        return Directory.EnumerateFiles(tfmDir, "*.dll", SearchOption.TopDirectoryOnly).ToList();
                    }
                }
            }
        }

        var sharedDir = Path.Combine(dotnetRoot, "shared", sharedName);
        if (Directory.Exists(sharedDir))
        {
            var latestShared = SelectLatestVersionDirectory(sharedDir);
            if (latestShared is not null)
            {
                return Directory.EnumerateFiles(latestShared, "*.dll", SearchOption.TopDirectoryOnly).ToList();
            }
        }

        return [];
    }

    private static string? SelectLatestVersionDirectory(string parentDir) =>
        Directory.EnumerateDirectories(parentDir)
            .OrderByDescending(d =>
            {
                var name = Path.GetFileName(d);
                var dashIdx = name.IndexOf('-');
                var verPart = dashIdx >= 0 ? name[..dashIdx] : name;
                return Version.TryParse(verPart, out var v) ? v : new Version(0, 0);
            })
            .ThenByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();

    private static string? SelectLatestTfmDirectory(string refRoot) =>
        Directory.EnumerateDirectories(refRoot)
            .OrderByDescending(d =>
            {
                var name = Path.GetFileName(d);
                if (name.StartsWith("net", StringComparison.OrdinalIgnoreCase))
                {
                    var verPart = name[3..];
                    var dashIdx = verPart.IndexOf('-');
                    if (dashIdx >= 0) verPart = verPart[..dashIdx];
                    if (Version.TryParse(verPart, out var v))
                    {
                        return v;
                    }
                }

                return new Version(0, 0);
            })
            .ThenByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();

    private static bool AssetsUsesAspNetCore(string assetsFilePath)
    {
        try
        {
            var content = File.ReadAllText(assetsFilePath);
            return content.Contains("Microsoft.AspNetCore.App", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string? FindDotNetRoot()
    {
        var envRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrWhiteSpace(envRoot) && Directory.Exists(envRoot))
        {
            return envRoot;
        }

        // typeof(object).Assembly.Location is typically <dotnetRoot>/shared/Microsoft.NETCore.App/<ver>/System.Private.CoreLib.dll
        var coreLib = typeof(object).Assembly.Location;
        if (!string.IsNullOrWhiteSpace(coreLib))
        {
            var coreDir = Path.GetDirectoryName(coreLib);
            if (!string.IsNullOrWhiteSpace(coreDir))
            {
                var candidate = Path.GetFullPath(Path.Combine(coreDir, "..", "..", ".."));
                if (Directory.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        foreach (var fallback in new[] { "/usr/share/dotnet", "/usr/local/share/dotnet" })
        {
            if (Directory.Exists(fallback))
            {
                return fallback;
            }
        }

        return null;
    }

    public static IEnumerable<string> EnumerateProjectFiles(string root)
    {
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(dir, "*.csproj", SearchOption.TopDirectoryOnly);
            }
            catch
            {
                files = [];
            }

            foreach (var file in files)
            {
                yield return file;
            }

            IEnumerable<string> subdirs;
            try
            {
                subdirs = Directory.EnumerateDirectories(dir);
            }
            catch
            {
                continue;
            }

            foreach (var sub in subdirs)
            {
                var name = Path.GetFileName(sub);
                if (string.IsNullOrEmpty(name) ||
                    SkippedDirectories.Contains(name) ||
                    string.Equals(name, "obj", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                stack.Push(sub);
            }
        }
    }

    public static IReadOnlyList<string> ReadReferenceAssembliesFromAssets(string assetsFilePath)
    {
        if (string.IsNullOrWhiteSpace(assetsFilePath) || !File.Exists(assetsFilePath))
        {
            return [];
        }

        try
        {
            using var stream = File.OpenRead(assetsFilePath);
            using var doc = JsonDocument.Parse(stream);
            return ExtractReferences(doc.RootElement);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    internal static IReadOnlyList<string> ExtractReferences(JsonElement root)
    {
        var packageFolders = new List<string>();
        if (root.TryGetProperty("packageFolders", out var foldersElem) && foldersElem.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in foldersElem.EnumerateObject())
            {
                if (!string.IsNullOrWhiteSpace(prop.Name) && Directory.Exists(prop.Name))
                {
                    packageFolders.Add(prop.Name);
                }
            }
        }

        if (packageFolders.Count == 0)
        {
            var defaultNuget = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".nuget",
                "packages");
            if (Directory.Exists(defaultNuget))
            {
                packageFolders.Add(defaultNuget);
            }
        }

        if (packageFolders.Count == 0)
        {
            return [];
        }

        // Map library id ("xunit.core/2.9.2") -> relative package path ("xunit.core/2.9.2")
        var libraryPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("libraries", out var libsElem) && libsElem.ValueKind == JsonValueKind.Object)
        {
            foreach (var lib in libsElem.EnumerateObject())
            {
                if (lib.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (lib.Value.TryGetProperty("type", out var typeElem) &&
                    !string.Equals(typeElem.GetString(), "package", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (lib.Value.TryGetProperty("path", out var pathElem))
                {
                    var relPath = pathElem.GetString();
                    if (!string.IsNullOrWhiteSpace(relPath))
                    {
                        libraryPaths[lib.Name] = relPath;
                    }
                }
            }
        }

        if (libraryPaths.Count == 0 ||
            !root.TryGetProperty("targets", out var targetsElem) ||
            targetsElem.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        var resolved = new List<string>();
        var seenFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var target in targetsElem.EnumerateObject())
        {
            if (target.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            foreach (var pkg in target.Value.EnumerateObject())
            {
                if (!libraryPaths.TryGetValue(pkg.Name, out var pkgRelPath) ||
                    pkg.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                // Prefer `compile` reference assemblies; fall back to `runtime` if absent.
                JsonElement assetsObj;
                if (pkg.Value.TryGetProperty("compile", out var compileObj) && compileObj.ValueKind == JsonValueKind.Object)
                {
                    assetsObj = compileObj;
                }
                else if (pkg.Value.TryGetProperty("runtime", out var runtimeObj) && runtimeObj.ValueKind == JsonValueKind.Object)
                {
                    assetsObj = runtimeObj;
                }
                else
                {
                    continue;
                }

                foreach (var asset in assetsObj.EnumerateObject())
                {
                    var assetRel = asset.Name;
                    if (string.IsNullOrWhiteSpace(assetRel) ||
                        assetRel.EndsWith("_._", StringComparison.Ordinal) ||
                        !assetRel.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var fileName = Path.GetFileName(assetRel);
                    if (seenFileNames.Contains(fileName))
                    {
                        continue;
                    }

                    var normalizedAsset = assetRel.Replace('/', Path.DirectorySeparatorChar);
                    var normalizedPkg = pkgRelPath.Replace('/', Path.DirectorySeparatorChar);

                    foreach (var folder in packageFolders)
                    {
                        var fullPath = Path.Combine(folder, normalizedPkg, normalizedAsset);
                        if (File.Exists(fullPath))
                        {
                            seenFileNames.Add(fileName);
                            resolved.Add(fullPath);
                            break;
                        }
                    }
                }
            }
        }

        return resolved;
    }

    private static IEnumerable<string> EnumerateProjectAssetsFiles(string root)
    {
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            var assetsPath = Path.Combine(dir, "obj", "project.assets.json");
            if (File.Exists(assetsPath))
            {
                yield return assetsPath;
            }

            IEnumerable<string> subdirs;
            try
            {
                subdirs = Directory.EnumerateDirectories(dir);
            }
            catch
            {
                continue;
            }

            foreach (var sub in subdirs)
            {
                var name = Path.GetFileName(sub);
                if (string.IsNullOrEmpty(name) ||
                    SkippedDirectories.Contains(name) ||
                    string.Equals(name, "obj", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                stack.Push(sub);
            }
        }
    }
}
