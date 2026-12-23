using NetStar.Sdk;

namespace NetStar.Core.Editor;

/// <summary>
/// Central registry of language providers registered by plugins.
/// Resolves providers by actual detected file format (content sniffing + exact file names + extension fallback),
/// supports priority ordering, and resolves <see cref="ILanguageProvider.BaseLanguageId"/> chains so specialized
/// plugins (e.g. C# for <c>.csproj</c>) can extend base format highlighters (e.g. XML).
/// </summary>
public sealed class LanguageProviderRegistry
{
    private readonly List<ILanguageProvider> _providers = [];
    private readonly Dictionary<string, List<ILanguageProvider>> _byLanguageId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<ILanguageProvider>> _byExtension = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<ILanguageProvider>> _byFileName = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<ILanguageProvider> Providers => _providers.ToList();

    public event EventHandler<ILanguageProvider>? ProviderRegistered;

    public void Register(ILanguageProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);

        _providers.Remove(provider);
        _providers.Add(provider);
        _providers.Sort(CompareByPriorityDesc);

        AddToBucket(_byLanguageId, provider.LanguageId, provider);

        foreach (var fileName in provider.FileNames)
        {
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                AddToBucket(_byFileName, fileName.Trim(), provider);
            }
        }

        foreach (var ext in provider.FileExtensions)
        {
            if (string.IsNullOrWhiteSpace(ext))
            {
                continue;
            }

            var normalized = ext.StartsWith('.') ? ext : "." + ext;
            AddToBucket(_byExtension, normalized, provider);
        }

        ProviderRegistered?.Invoke(this, provider);
    }

    public ILanguageProvider? GetByLanguageId(string? languageId)
    {
        if (string.IsNullOrWhiteSpace(languageId))
        {
            return null;
        }

        return _byLanguageId.TryGetValue(languageId, out var list) && list.Count > 0
            ? list[0]
            : null;
    }

    public ILanguageProvider? GetForFile(string? filePath) => GetForFile(filePath, null);

    public ILanguageProvider? GetForFile(string? filePath, string? contentSample)
    {
        if (string.IsNullOrWhiteSpace(filePath) && string.IsNullOrWhiteSpace(contentSample))
        {
            return null;
        }

        var path = filePath ?? string.Empty;

        // 1. Content-aware overrides from registered providers (highest priority first).
        for (var i = 0; i < _providers.Count; i++)
        {
            var candidate = _providers[i];
            try
            {
                var decision = candidate.CanHandleDocument(path, contentSample);
                if (decision == true)
                {
                    return candidate;
                }
            }
            catch
            {
                // Faulty plugin check must not crash resolution.
            }
        }

        // 2. Compare candidates from real format detection, exact file name, and extension;
        //    highest Priority wins (tie-break: detected format > exact file name > extension).
        ILanguageProvider? best = null;
        var bestPriority = int.MinValue;

        void Consider(ILanguageProvider? candidate)
        {
            if (candidate is null || IsExplicitlyRejected(candidate, path, contentSample))
            {
                return;
            }

            if (best is null || candidate.Priority > bestPriority)
            {
                best = candidate;
                bestPriority = candidate.Priority;
            }
        }

        var detectedFormat = FileFormatDetector.DetectFormat(path, contentSample);
        if (!string.Equals(detectedFormat, FileFormatDetector.PlainText, StringComparison.OrdinalIgnoreCase))
        {
            Consider(GetByLanguageId(detectedFormat));
        }

        if (!string.IsNullOrEmpty(path))
        {
            var fileName = Path.GetFileName(path);
            if (!string.IsNullOrEmpty(fileName) && _byFileName.TryGetValue(fileName, out var byName))
            {
                Consider(byName.FirstOrDefault(p => !IsExplicitlyRejected(p, path, contentSample)));
            }

            var ext = Path.GetExtension(path);
            if (!string.IsNullOrEmpty(ext) && _byExtension.TryGetValue(ext, out var byExt))
            {
                Consider(byExt.FirstOrDefault(p => !IsExplicitlyRejected(p, path, contentSample)));
            }
        }

        return best;
    }

    public ILanguageProvider? GetForDocument(IDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var contentSample = document is TextDocument td
            ? td.GetText(0, Math.Min(td.Length, 2048))
            : document.GetText();

        var resolved = GetForFile(document.FilePath, contentSample);
        if (resolved is not null)
        {
            return resolved;
        }

        return GetByLanguageId(document.LanguageId);
    }

    /// <summary>
    /// Returns the ordered syntax highlight chain for <paramref name="primary"/>, from base format
    /// (e.g. XML) up to the specialized provider (e.g. C# MSBuild override), avoiding cycles.
    /// </summary>
    public IReadOnlyList<ILanguageProvider> GetHighlightChain(ILanguageProvider primary)
    {
        ArgumentNullException.ThrowIfNull(primary);

        var chain = new List<ILanguageProvider>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        ILanguageProvider? current = primary;
        while (current is not null && visited.Add(current.LanguageId))
        {
            chain.Add(current);
            current = string.IsNullOrWhiteSpace(current.BaseLanguageId)
                ? null
                : GetByLanguageId(current.BaseLanguageId);
        }

        chain.Reverse();
        return chain;
    }

    /// <summary>
    /// Returns all distinct <see cref="ICodeActionProvider"/> instances applicable to <paramref name="document"/>,
    /// ordered from the highest-priority primary provider through its base language chain and any
    /// additional matching plugin providers for the same language.
    /// </summary>
    public IReadOnlyList<ICodeActionProvider> GetCodeActionProviders(IDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var result = new List<ICodeActionProvider>();
        var seen = new HashSet<ICodeActionProvider>();

        void Add(ICodeActionProvider? provider)
        {
            if (provider is not null && seen.Add(provider))
            {
                result.Add(provider);
            }
        }

        var primary = GetForDocument(document);
        if (primary is not null)
        {
            var chain = GetHighlightChain(primary);
            for (var i = chain.Count - 1; i >= 0; i--)
            {
                Add(chain[i].CodeActionProvider);
            }

            // Include any additional plugins registered for the same language ID.
            if (_byLanguageId.TryGetValue(primary.LanguageId, out var sameLang))
            {
                for (var i = 0; i < sameLang.Count; i++)
                {
                    Add(sameLang[i].CodeActionProvider);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Returns the first <see cref="IFileTemplateProvider"/> registered for the given file path.
    /// </summary>
    public IFileTemplateProvider? GetFileTemplateProvider(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        var primary = GetForFile(filePath);
        if (primary?.FileTemplateProvider is not null)
        {
            return primary.FileTemplateProvider;
        }

        var ext = Path.GetExtension(filePath);
        if (!string.IsNullOrEmpty(ext) && _byExtension.TryGetValue(ext, out var byExt))
        {
            foreach (var candidate in byExt)
            {
                if (candidate.FileTemplateProvider is not null)
                {
                    return candidate.FileTemplateProvider;
                }
            }
        }

        return null;
    }

    private static bool IsExplicitlyRejected(ILanguageProvider provider, string path, string? contentSample)
    {
        try
        {
            return provider.CanHandleDocument(path, contentSample) == false;
        }
        catch
        {
            return false;
        }
    }

    private static void AddToBucket(Dictionary<string, List<ILanguageProvider>> dict, string key, ILanguageProvider provider)
    {
        if (!dict.TryGetValue(key, out var list))
        {
            list = [];
            dict[key] = list;
        }

        list.Remove(provider);
        list.Add(provider);
        list.Sort(CompareByPriorityDesc);
    }

    private static int CompareByPriorityDesc(ILanguageProvider a, ILanguageProvider b) =>
        b.Priority.CompareTo(a.Priority);
}
