using NetStar.Sdk;

namespace NetStar.Core.Workspace;

/// <summary>
/// Aggregates <see cref="IProjectTemplateProvider"/> instances registered by plugins
/// and provides a unified API for template discovery and project/solution creation.
/// </summary>
public sealed class ProjectTemplateService
{
    private readonly List<IProjectTemplateProvider> _providers = [];
    private readonly object _gate = new();

    public IReadOnlyList<IProjectTemplateProvider> Providers
    {
        get
        {
            lock (_gate)
            {
                return _providers.ToList();
            }
        }
    }

    public void Register(IProjectTemplateProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);

        lock (_gate)
        {
            _providers.RemoveAll(p => string.Equals(p.Id, provider.Id, StringComparison.OrdinalIgnoreCase));
            _providers.Add(provider);
            _providers.Sort((a, b) => b.Priority.CompareTo(a.Priority));
        }
    }

    public async Task<IReadOnlyList<ProjectTemplateInfo>> ListAllTemplatesAsync(
        CancellationToken cancellationToken = default)
    {
        var providers = Providers;
        if (providers.Count == 0)
        {
            return [];
        }

        var results = new List<ProjectTemplateInfo>();
        foreach (var provider in providers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var templates = await provider.ListTemplatesAsync(cancellationToken).ConfigureAwait(false);
                results.AddRange(templates);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Isolate failing providers so other plugins' templates remain available.
            }
        }

        return results
            .OrderBy(t => t.IsSolution ? 1 : 0)
            .ThenBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<ProjectTemplateDetails?> GetTemplateDetailsAsync(
        string providerId,
        string shortName,
        string? language = null,
        CancellationToken cancellationToken = default)
    {
        var provider = FindProvider(providerId);
        if (provider is null)
        {
            return null;
        }

        return await provider
            .GetTemplateDetailsAsync(shortName, language, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<ProjectCreationResult> CreateAsync(
        ProjectCreationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var provider = FindProvider(request.ProviderId);
        if (provider is null)
        {
            return new ProjectCreationResult(
                false,
                null,
                string.Empty,
                $"No project template provider registered with id '{request.ProviderId}'.");
        }

        return await provider.CreateAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private IProjectTemplateProvider? FindProvider(string providerId)
    {
        lock (_gate)
        {
            return _providers.FirstOrDefault(p =>
                string.Equals(p.Id, providerId, StringComparison.OrdinalIgnoreCase));
        }
    }
}
