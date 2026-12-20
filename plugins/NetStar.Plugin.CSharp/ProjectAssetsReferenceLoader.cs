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

        foreach (var assetsPath in EnumerateProjectAssetsFiles(solutionRoot))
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
