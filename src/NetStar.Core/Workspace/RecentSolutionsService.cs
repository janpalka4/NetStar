using System.Text.Json;

namespace NetStar.Core.Workspace;

public sealed record RecentSolutionEntry(string Name, string Path, DateTimeOffset LastOpenedUtc);

public sealed class RecentSolutionsService
{
    private const int MaxEntries = 20;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _storageFilePath;

    public RecentSolutionsService(string? storageFilePath = null)
    {
        if (string.IsNullOrWhiteSpace(storageFilePath))
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            _storageFilePath = Path.Combine(appData, "NetStar", "recent-solutions.json");
        }
        else
        {
            _storageFilePath = storageFilePath;
        }
    }

    public async Task<IReadOnlyList<RecentSolutionEntry>> GetRecentAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_storageFilePath))
        {
            return [];
        }

        try
        {
            await using var stream = File.OpenRead(_storageFilePath);
            var entries = await JsonSerializer.DeserializeAsync<List<RecentSolutionEntry>>(
                stream, JsonOptions, cancellationToken).ConfigureAwait(false);

            return entries?
                .OrderByDescending(e => e.LastOpenedUtc)
                .ToList() ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return [];
        }
    }

    public async Task AddOrUpdateAsync(string path, string? displayName = null, CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(path);
        var name = string.IsNullOrWhiteSpace(displayName)
            ? Path.GetFileName(fullPath)
            : displayName;

        var existing = (await GetRecentAsync(cancellationToken).ConfigureAwait(false)).ToList();
        existing.RemoveAll(e => string.Equals(e.Path, fullPath, StringComparison.OrdinalIgnoreCase));
        existing.Insert(0, new RecentSolutionEntry(name, fullPath, DateTimeOffset.UtcNow));

        if (existing.Count > MaxEntries)
        {
            existing.RemoveRange(MaxEntries, existing.Count - MaxEntries);
        }

        await SaveAsync(existing, cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveAsync(string path, CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(path);
        var existing = (await GetRecentAsync(cancellationToken).ConfigureAwait(false)).ToList();
        existing.RemoveAll(e => string.Equals(e.Path, fullPath, StringComparison.OrdinalIgnoreCase));
        await SaveAsync(existing, cancellationToken).ConfigureAwait(false);
    }

    private async Task SaveAsync(IReadOnlyList<RecentSolutionEntry> entries, CancellationToken cancellationToken)
    {
        var dir = Path.GetDirectoryName(_storageFilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        await using var stream = File.Create(_storageFilePath);
        await JsonSerializer.SerializeAsync(stream, entries, JsonOptions, cancellationToken).ConfigureAwait(false);
    }
}
