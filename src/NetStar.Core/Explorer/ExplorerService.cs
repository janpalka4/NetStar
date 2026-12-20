using NetStar.Sdk;

namespace NetStar.Core.Explorer;

public sealed class ExplorerService
{
    private readonly Dictionary<string, IExplorerProvider> _providers = new(StringComparer.OrdinalIgnoreCase);

    public IExplorerProvider DefaultProvider { get; }
    public IReadOnlyCollection<IExplorerProvider> Providers => _providers.Values;

    public event EventHandler? ProvidersChanged;

    public ExplorerService(IExplorerProvider? defaultProvider = null)
    {
        DefaultProvider = defaultProvider ?? new FileSystemExplorerProvider();
        _providers[DefaultProvider.Id] = DefaultProvider;
    }

    public void Register(IExplorerProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _providers[provider.Id] = provider;
        ProvidersChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool Unregister(string providerId)
    {
        if (string.Equals(providerId, DefaultProvider.Id, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (_providers.Remove(providerId))
        {
            ProvidersChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }

        return false;
    }

    public IExplorerProvider ResolveProvider(string rootPath)
    {
        return _providers.Values
            .Where(p => p.CanHandle(rootPath))
            .OrderByDescending(p => p.Priority)
            .ThenBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault() ?? DefaultProvider;
    }
}
