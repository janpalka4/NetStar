using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis.CSharp;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Disková cache projekcí Roslyn analýzy v <c>.ns/cache/netstar.plugin.csharp/manifest.json</c>.
/// Neukládá celé Compilation ani SemanticModel objekty — pouze lehká metadata a XxHash64 hashe.
/// </summary>
public sealed class CSharpAnalysisCache
{
    public const string ManifestKey = "manifest.json";
    public const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HashSet<string> FingerprintFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Directory.Build.props",
        "Directory.Build.targets",
        "Directory.Packages.props",
        "project.assets.json"
    };

    private static readonly HashSet<string> FingerprintExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".sln",
        ".slnx",
        ".csproj",
        ".props",
        ".targets"
    };

    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin",
        "obj",
        ".git",
        ".ns",
        ".vs",
        "node_modules"
    };

    private readonly IPluginCache _cache;

    public CSharpAnalysisCache(IPluginCache cache)
    {
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
    }

    public static string RoslynVersion { get; } =
        typeof(CSharpSyntaxTree).Assembly.GetName().Version?.ToString() ?? "unknown";

    public async Task<AnalysisCacheManifest> LoadOrCreateAsync(
        string solutionRoot,
        string solutionFingerprint,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var raw = await _cache.ReadAsync(ManifestKey, cancellationToken).ConfigureAwait(false);
            if (raw is { Length: > 0 })
            {
                var manifest = JsonSerializer.Deserialize<AnalysisCacheManifest>(raw, JsonOptions);
                if (manifest is not null &&
                    manifest.SchemaVersion == CurrentSchemaVersion &&
                    string.Equals(manifest.RoslynVersion, RoslynVersion, StringComparison.Ordinal) &&
                    string.Equals(manifest.SolutionFingerprint, solutionFingerprint, StringComparison.Ordinal))
                {
                    manifest.Files ??= new Dictionary<string, CachedFileEntry>(StringComparer.OrdinalIgnoreCase);
                    return manifest;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // Poškozená cache -> bezpečný full reset.
        }

        await _cache.ClearAsync(cancellationToken).ConfigureAwait(false);
        return new AnalysisCacheManifest
        {
            SchemaVersion = CurrentSchemaVersion,
            RoslynVersion = RoslynVersion,
            SolutionFingerprint = solutionFingerprint,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            Files = new Dictionary<string, CachedFileEntry>(StringComparer.OrdinalIgnoreCase)
        };
    }

    public async Task SaveAsync(AnalysisCacheManifest manifest, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        manifest.UpdatedAtUtc = DateTimeOffset.UtcNow;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions);
        await _cache.WriteAsync(ManifestKey, bytes, cancellationToken).ConfigureAwait(false);
    }

    public static string ComputeSolutionFingerprint(string solutionRoot)
    {
        if (string.IsNullOrWhiteSpace(solutionRoot) || !Directory.Exists(solutionRoot))
        {
            return "empty";
        }

        var parts = new List<string>();
        foreach (var file in EnumerateFilesFiltered(solutionRoot))
        {
            var fileName = Path.GetFileName(file);
            var ext = Path.GetExtension(file);
            if (!FingerprintFileNames.Contains(fileName) && !FingerprintExtensions.Contains(ext))
            {
                continue;
            }

            try
            {
                var relative = Path.GetRelativePath(solutionRoot, file).Replace('\\', '/');
                var bytes = File.ReadAllBytes(file);
                var hash = ComputeXxHash64Hex(bytes);
                parts.Add($"{relative}:{hash}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Ignoruj dočasně zamčené soubory.
            }
        }

        parts.Sort(StringComparer.OrdinalIgnoreCase);
        var combined = $"{CurrentSchemaVersion}|{RoslynVersion}|{string.Join('|', parts)}";
        return ComputeXxHash64Hex(Encoding.UTF8.GetBytes(combined));
    }

    public static IReadOnlyList<string> DiscoverCSharpFiles(string solutionRoot)
    {
        if (string.IsNullOrWhiteSpace(solutionRoot) || !Directory.Exists(solutionRoot))
        {
            return [];
        }

        var files = new List<string>();
        foreach (var file in EnumerateFilesFiltered(solutionRoot))
        {
            if (file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                files.Add(file);
            }
        }

        files.Sort(StringComparer.OrdinalIgnoreCase);
        return files;
    }

    public static string ComputeContentHash(string text) =>
        ComputeXxHash64Hex(Encoding.UTF8.GetBytes(text));

    /// <summary>
    /// Kompaktní čistě spravovaná implementace XxHash64 (bez nutnosti další NuGet závislosti).
    /// </summary>
    public static string ComputeXxHash64Hex(ReadOnlySpan<byte> data, ulong seed = 0)
    {
        const ulong prime1 = 11400714785074694791UL;
        const ulong prime2 = 14029467366897019727UL;
        const ulong prime3 = 1609587929392839161UL;
        const ulong prime4 = 9650029242287828579UL;
        const ulong prime5 = 2870177450012600261UL;

        var len = data.Length;
        var index = 0;
        ulong hash;

        if (len >= 32)
        {
            var v1 = seed + prime1 + prime2;
            var v2 = seed + prime2;
            var v3 = seed;
            var v4 = seed - prime1;

            var limit = len - 32;
            do
            {
                v1 = Round(v1, ReadUInt64Le(data, index)); index += 8;
                v2 = Round(v2, ReadUInt64Le(data, index)); index += 8;
                v3 = Round(v3, ReadUInt64Le(data, index)); index += 8;
                v4 = Round(v4, ReadUInt64Le(data, index)); index += 8;
            }
            while (index <= limit);

            hash = RotateLeft(v1, 1) + RotateLeft(v2, 7) + RotateLeft(v3, 12) + RotateLeft(v4, 18);
            hash = MergeRound(hash, v1);
            hash = MergeRound(hash, v2);
            hash = MergeRound(hash, v3);
            hash = MergeRound(hash, v4);
        }
        else
        {
            hash = seed + prime5;
        }

        hash += (ulong)len;

        while (index + 8 <= len)
        {
            var k1 = Round(0, ReadUInt64Le(data, index));
            hash ^= k1;
            hash = RotateLeft(hash, 27) * prime1 + prime4;
            index += 8;
        }

        while (index + 4 <= len)
        {
            hash ^= ReadUInt32Le(data, index) * prime1;
            hash = RotateLeft(hash, 23) * prime2 + prime3;
            index += 4;
        }

        while (index < len)
        {
            hash ^= data[index] * prime5;
            hash = RotateLeft(hash, 11) * prime1;
            index++;
        }

        hash ^= hash >> 33;
        hash *= prime2;
        hash ^= hash >> 29;
        hash *= prime3;
        hash ^= hash >> 32;

        return hash.ToString("x16");

        static ulong Round(ulong acc, ulong input)
        {
            acc += input * prime2;
            acc = RotateLeft(acc, 31);
            return acc * prime1;
        }

        static ulong MergeRound(ulong acc, ulong val)
        {
            val = Round(0, val);
            acc ^= val;
            return acc * prime1 + prime4;
        }

        static ulong RotateLeft(ulong value, int bits) => (value << bits) | (value >> (64 - bits));

        static ulong ReadUInt64Le(ReadOnlySpan<byte> buf, int offset) =>
            buf[offset]
            | ((ulong)buf[offset + 1] << 8)
            | ((ulong)buf[offset + 2] << 16)
            | ((ulong)buf[offset + 3] << 24)
            | ((ulong)buf[offset + 4] << 32)
            | ((ulong)buf[offset + 5] << 40)
            | ((ulong)buf[offset + 6] << 48)
            | ((ulong)buf[offset + 7] << 56);

        static ulong ReadUInt32Le(ReadOnlySpan<byte> buf, int offset) =>
            buf[offset]
            | ((ulong)buf[offset + 1] << 8)
            | ((ulong)buf[offset + 2] << 16)
            | ((ulong)buf[offset + 3] << 24);
    }

    private static IEnumerable<string> EnumerateFilesFiltered(string root)
    {
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            IEnumerable<string> subDirs;
            try
            {
                subDirs = Directory.EnumerateDirectories(dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var subDir in subDirs)
            {
                var name = Path.GetFileName(subDir);
                if (!IgnoredDirectories.Contains(name))
                {
                    stack.Push(subDir);
                }
            }

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                yield return file;
            }
        }
    }
}

public sealed class AnalysisCacheManifest
{
    public int SchemaVersion { get; set; }
    public string RoslynVersion { get; set; } = string.Empty;
    public string SolutionFingerprint { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public Dictionary<string, CachedFileEntry> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class CachedFileEntry
{
    public string ContentHash { get; set; } = string.Empty;
    public List<string> DeclaredTypes { get; set; } = [];
    public List<string> DeclaredMethods { get; set; } = [];
}
