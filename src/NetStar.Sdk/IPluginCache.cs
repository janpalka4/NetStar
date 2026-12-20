namespace NetStar.Sdk;

public interface IPluginCache
{
    string CacheDirectory { get; }

    Task WriteAsync(string key, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default);
    Task<byte[]?> ReadAsync(string key, CancellationToken cancellationToken = default);
    Task ClearAsync(CancellationToken cancellationToken = default);
}

public interface ICacheService
{
    event EventHandler? CacheInvalidated;

    IPluginCache GetPluginCache(string pluginId);
    Task ClearAllAndNotifyAsync(CancellationToken cancellationToken = default);
}
