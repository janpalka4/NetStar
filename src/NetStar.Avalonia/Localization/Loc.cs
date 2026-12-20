using NetStar.Core.Localization;
using NetStar.Sdk;

namespace NetStar.Avalonia.Localization;

public static class Loc
{
    private static ILocalizationService _service = new LocalizationService();

    public static ILocalizationService Service => _service;
    public static string CurrentLanguage => _service.CurrentLanguage;
    public static IReadOnlyList<LanguageOption> AvailableLanguages => _service.AvailableLanguages;

    public static event EventHandler<string>? LanguageChanged;

    public static void Initialize(ILocalizationService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service.LanguageChanged -= OnServiceLanguageChanged;
        _service = service;
        _service.LanguageChanged += OnServiceLanguageChanged;
    }

    public static string Get(string key) => _service.Get(key);

    public static string Format(string key, params object[] args) => _service.Format(key, args);

    public static bool SetLanguage(string languageCode) => _service.SetLanguage(languageCode);

    private static void OnServiceLanguageChanged(object? sender, string languageCode) =>
        LanguageChanged?.Invoke(sender, languageCode);
}
