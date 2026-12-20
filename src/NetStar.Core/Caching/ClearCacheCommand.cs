using NetStar.Sdk;

namespace NetStar.Core.Caching;

public sealed class ClearCacheCommand(ICacheService cacheService) : IIdeCommand
{
    public const string CommandId = "netstar.cache.clearAndReload";

    public string Id => CommandId;
    public string Title => "Clear Cache and Reload Analysis";
    public string? DefaultKeyGesture => null;
    public string? Context => null;

    public bool CanExecute(object? parameter = null) => true;

    public Task ExecuteAsync(object? parameter = null, CancellationToken cancellationToken = default) =>
        cacheService.ClearAllAndNotifyAsync(cancellationToken);
}
