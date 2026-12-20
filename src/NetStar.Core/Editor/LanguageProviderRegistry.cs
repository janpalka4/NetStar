using NetStar.Sdk;

namespace NetStar.Core.Editor;

/// <summary>
/// Centrální registr jazykových providerů zaregistrovaných pluginy.
/// Jádro editoru je na jazycích nezávislé a přes tento registr jen zjišťuje,
/// zda pro daný soubor existuje plugin poskytující highlighting, completion, tipy nebo diagnostiku.
/// </summary>
public sealed class LanguageProviderRegistry
{
    private readonly Dictionary<string, ILanguageProvider> _byLanguageId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ILanguageProvider> _byExtension = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<ILanguageProvider> Providers => _byLanguageId.Values.ToList();

    public event EventHandler<ILanguageProvider>? ProviderRegistered;

    public void Register(ILanguageProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);

        _byLanguageId[provider.LanguageId] = provider;
        foreach (var ext in provider.FileExtensions)
        {
            if (string.IsNullOrWhiteSpace(ext))
            {
                continue;
            }

            var normalized = ext.StartsWith('.') ? ext : "." + ext;
            _byExtension[normalized] = provider;
        }

        ProviderRegistered?.Invoke(this, provider);
    }

    public ILanguageProvider? GetByLanguageId(string? languageId)
    {
        if (string.IsNullOrWhiteSpace(languageId))
        {
            return null;
        }

        return _byLanguageId.GetValueOrDefault(languageId);
    }

    public ILanguageProvider? GetForFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        var ext = Path.GetExtension(filePath);
        return string.IsNullOrEmpty(ext) ? null : _byExtension.GetValueOrDefault(ext);
    }
}
