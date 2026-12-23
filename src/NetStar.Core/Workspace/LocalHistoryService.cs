using System.Security.Cryptography;
using System.Text;

namespace NetStar.Core.Workspace;

public sealed record LocalHistoryEntry(string SnapshotPath, DateTime TimestampUtc, long SizeBytes);

/// <summary>
/// Saves automatic timestamped file snapshots under <c>&lt;workspaceRoot&gt;/.ns/history/</c>
/// independent of Git so users can inspect and restore previous versions.
/// </summary>
public sealed class LocalHistoryService
{
    private readonly string _historyRoot;
    private readonly int _maxSnapshotsPerFile;

    public LocalHistoryService(string workspaceRoot, int maxSnapshotsPerFile = 25)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        _historyRoot = Path.Combine(workspaceRoot, ".ns", "history");
        _maxSnapshotsPerFile = Math.Max(1, maxSnapshotsPerFile);
    }

    public async Task SaveSnapshotAsync(
        string filePath,
        string content,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var dir = GetFileHistoryDirectory(filePath);
        Directory.CreateDirectory(dir);

        var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff");
        var snapshotPath = Path.Combine(dir, $"{stamp}.snap");
        await File.WriteAllTextAsync(snapshotPath, content, Encoding.UTF8, cancellationToken).ConfigureAwait(false);

        // Prune oldest snapshots beyond retention limit.
        var files = Directory.EnumerateFiles(dir, "*.snap")
            .OrderByDescending(p => p, StringComparer.Ordinal)
            .Skip(_maxSnapshotsPerFile)
            .ToList();
        foreach (var stale in files)
        {
            try
            {
                File.Delete(stale);
            }
            catch
            {
                // Ignore prune failures.
            }
        }
    }

    public IReadOnlyList<LocalHistoryEntry> GetSnapshots(string filePath)
    {
        var dir = GetFileHistoryDirectory(filePath);
        if (!Directory.Exists(dir))
        {
            return [];
        }

        return Directory.EnumerateFiles(dir, "*.snap")
            .OrderByDescending(p => p, StringComparer.Ordinal)
            .Select(p =>
            {
                var info = new FileInfo(p);
                return new LocalHistoryEntry(p, info.CreationTimeUtc, info.Length);
            })
            .ToList();
    }

    public Task<string> ReadSnapshotAsync(LocalHistoryEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return File.ReadAllTextAsync(entry.SnapshotPath, Encoding.UTF8, cancellationToken);
    }

    private string GetFileHistoryDirectory(string filePath)
    {
        var normalized = Path.GetFullPath(filePath).ToLowerInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16];
        return Path.Combine(_historyRoot, hash);
    }
}
