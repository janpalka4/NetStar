using NetStar.Sdk;

namespace NetStar.Core.Caching;

public sealed class CacheService : ICacheService
{
    private readonly object _gate = new();
    private string _solutionRoot;
    private string _cacheRoot;
    private readonly Dictionary<string, FilePluginCache> _pluginCaches = new(StringComparer.Ordinal);

    public string SolutionRoot => _solutionRoot;

    public event EventHandler? CacheInvalidated;

    public CacheService(string solutionRoot)
    {
        _solutionRoot = solutionRoot;
        _cacheRoot = Path.Combine(solutionRoot, ".ns", "cache");
    }

    public void SetSolutionRoot(string solutionRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(solutionRoot);

        lock (_gate)
        {
            _solutionRoot = solutionRoot;
            _cacheRoot = Path.Combine(solutionRoot, ".ns", "cache");
            foreach (var (pluginId, cache) in _pluginCaches)
            {
                cache.SetDirectory(Path.Combine(_cacheRoot, pluginId));
            }
        }
    }

    public IPluginCache GetPluginCache(string pluginId)
    {
        lock (_gate)
        {
            if (!_pluginCaches.TryGetValue(pluginId, out var cache))
            {
                cache = new FilePluginCache(Path.Combine(_cacheRoot, pluginId));
                _pluginCaches[pluginId] = cache;
            }

            return cache;
        }
    }

    public async Task ClearAllAndNotifyAsync(CancellationToken cancellationToken = default)
    {
        List<FilePluginCache> caches;
        string root;
        lock (_gate)
        {
            caches = _pluginCaches.Values.ToList();
            root = _cacheRoot;
        }

        foreach (var cache in caches)
        {
            await cache.ClearAsync(cancellationToken).ConfigureAwait(false);
        }

        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }

        CacheInvalidated?.Invoke(this, EventArgs.Empty);
    }
}

internal sealed class FilePluginCache : IPluginCache
{
    private string _cacheDirectory;

    public string CacheDirectory => Volatile.Read(ref _cacheDirectory);

    public FilePluginCache(string cacheDirectory)
    {
        _cacheDirectory = cacheDirectory;
    }

    public void SetDirectory(string cacheDirectory)
    {
        Volatile.Write(ref _cacheDirectory, cacheDirectory);
    }

    public async Task WriteAsync(string key, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        var dir = CacheDirectory;
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, key);
        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        await File.WriteAllBytesAsync(path, data.ToArray(), cancellationToken).ConfigureAwait(false);
    }

    public async Task<byte[]?> ReadAsync(string key, CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(CacheDirectory, key);
        if (!File.Exists(path))
        {
            return null;
        }

        return await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        var dir = CacheDirectory;
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }

        return Task.CompletedTask;
    }
}
