namespace NetStar.Sdk;

public sealed record LanguageOption(string Code, string Name);

public interface ILocalizationService
{
    string CurrentLanguage { get; }
    IReadOnlyList<LanguageOption> AvailableLanguages { get; }

    event EventHandler<string>? LanguageChanged;

    string Get(string key);
    string Format(string key, params object[] args);
    bool SetLanguage(string languageCode);
    void ReloadLanguages();
}
