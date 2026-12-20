namespace NetStar.Sdk;

public sealed record ThemeDefinition(
    string Id,
    string Name,
    string Base,
    IReadOnlyDictionary<string, string> Colors,
    IReadOnlyDictionary<string, string> Editor,
    IReadOnlyDictionary<string, string> Tokens,
    IReadOnlyDictionary<string, string>? Icons = null);

public interface IThemeService
{
    ThemeDefinition CurrentTheme { get; }
    IReadOnlyList<ThemeDefinition> AvailableThemes { get; }

    event EventHandler<ThemeDefinition>? ThemeChanged;

    bool SetTheme(string themeId);
    void ReloadThemes();
}
