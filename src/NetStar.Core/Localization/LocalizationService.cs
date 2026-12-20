using System.Text.Json;
using NetStar.Sdk;

namespace NetStar.Core.Localization;

public sealed class LocalizationService : ILocalizationService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly List<string> _extraDirectories;
    private readonly Dictionary<string, LanguageOption> _languages = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, string>> _tables = new(StringComparer.OrdinalIgnoreCase);
    private string _currentLanguage;

    public string CurrentLanguage => _currentLanguage;

    public IReadOnlyList<LanguageOption> AvailableLanguages =>
        _languages.Values.OrderBy(l => l.Code, StringComparer.OrdinalIgnoreCase).ToList();

    public event EventHandler<string>? LanguageChanged;

    public LocalizationService(IEnumerable<string>? extraDirectories = null, string? initialLanguage = null)
    {
        _extraDirectories = extraDirectories?.Where(d => !string.IsNullOrWhiteSpace(d)).ToList() ?? [];
        _currentLanguage = BuiltInLocalizations.NormalizeCode(initialLanguage ?? BuiltInLocalizations.EnglishCode);
        ReloadLanguages();

        if (!_tables.ContainsKey(_currentLanguage))
        {
            _currentLanguage = BuiltInLocalizations.EnglishCode;
        }
    }

    public string Get(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return string.Empty;
        }

        if (_tables.TryGetValue(_currentLanguage, out var active) &&
            active.TryGetValue(key, out var value))
        {
            return value;
        }

        if (_tables.TryGetValue(BuiltInLocalizations.EnglishCode, out var fallback) &&
            fallback.TryGetValue(key, out var fallbackValue))
        {
            return fallbackValue;
        }

        return key;
    }

    public string Format(string key, params object[] args)
    {
        var template = Get(key);
        try
        {
            return string.Format(template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    public bool SetLanguage(string languageCode)
    {
        var normalized = BuiltInLocalizations.NormalizeCode(languageCode);
        if (!_tables.ContainsKey(normalized))
        {
            return false;
        }

        if (string.Equals(_currentLanguage, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        _currentLanguage = normalized;
        LanguageChanged?.Invoke(this, _currentLanguage);
        return true;
    }

    public void ReloadLanguages()
    {
        _languages.Clear();
        _tables.Clear();

        RegisterBuiltIn(BuiltInLocalizations.EnglishOption, BuiltInLocalizations.English);
        RegisterBuiltIn(BuiltInLocalizations.CzechOption, BuiltInLocalizations.Czech);

        foreach (var dir in _extraDirectories)
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
            {
                LoadLocaleFile(file);
            }
        }
    }

    private void RegisterBuiltIn(LanguageOption option, IReadOnlyDictionary<string, string> strings)
    {
        _languages[option.Code] = option;
        _tables[option.Code] = new Dictionary<string, string>(strings, StringComparer.OrdinalIgnoreCase);
    }

    private void LoadLocaleFile(string filePath)
    {
        try
        {
            var json = File.ReadAllText(filePath);
            var dto = JsonSerializer.Deserialize<LocaleFileDto>(json, JsonOptions);
            if (dto is null || string.IsNullOrWhiteSpace(dto.Code) || dto.Strings is null)
            {
                return;
            }

            var code = BuiltInLocalizations.NormalizeCode(dto.Code);
            var name = string.IsNullOrWhiteSpace(dto.Name) ? code : dto.Name.Trim();

            if (!_tables.TryGetValue(code, out var table))
            {
                table = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                _tables[code] = table;
            }

            _languages[code] = new LanguageOption(code, name);
            foreach (var (k, v) in dto.Strings)
            {
                if (!string.IsNullOrWhiteSpace(k) && v is not null)
                {
                    table[k] = v;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Ignoruje neplatný soubor lokalizace a zachová bezpečný fallback.
        }
    }

    private sealed class LocaleFileDto
    {
        public string? Code { get; set; }
        public string? Name { get; set; }
        public Dictionary<string, string?>? Strings { get; set; }
    }
}
