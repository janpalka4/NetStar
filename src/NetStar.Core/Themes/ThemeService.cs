using System.Text.Json;
using System.Text.RegularExpressions;
using NetStar.Sdk;

namespace NetStar.Core.Themes;

public sealed partial class ThemeService : IThemeService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly List<string> _themeDirectories = [];
    private readonly Dictionary<string, ThemeDefinition> _themes = new(StringComparer.OrdinalIgnoreCase);

    public ThemeDefinition CurrentTheme { get; private set; }
    public IReadOnlyList<ThemeDefinition> AvailableThemes => _themes.Values.ToList();

    public event EventHandler<ThemeDefinition>? ThemeChanged;

    public ThemeService(IEnumerable<string>? themeDirectories = null)
    {
        if (themeDirectories is not null)
        {
            _themeDirectories.AddRange(themeDirectories);
        }

        CurrentTheme = BuiltInThemes.Dark;
        ReloadThemes();
    }

    public bool SetTheme(string themeId)
    {
        if (!_themes.TryGetValue(themeId, out var theme))
        {
            return false;
        }

        CurrentTheme = theme;
        ThemeChanged?.Invoke(this, theme);
        return true;
    }

    public void ReloadThemes()
    {
        var previousId = CurrentTheme.Id;
        _themes.Clear();
        _themes[BuiltInThemes.Dark.Id] = BuiltInThemes.Dark;
        _themes[BuiltInThemes.Light.Id] = BuiltInThemes.Light;
        _themes[BuiltInThemes.CatppuccinMocha.Id] = BuiltInThemes.CatppuccinMocha;
        _themes[BuiltInThemes.CatppuccinLatte.Id] = BuiltInThemes.CatppuccinLatte;
        _themes[BuiltInThemes.Dracula.Id] = BuiltInThemes.Dracula;
        _themes[BuiltInThemes.TokyoNight.Id] = BuiltInThemes.TokyoNight;
        _themes[BuiltInThemes.Nord.Id] = BuiltInThemes.Nord;
        _themes[BuiltInThemes.GruvboxDark.Id] = BuiltInThemes.GruvboxDark;
        _themes[BuiltInThemes.Hackerman.Id] = BuiltInThemes.Hackerman;
        _themes[BuiltInThemes.Matrix.Id] = BuiltInThemes.Matrix;

        foreach (var dir in _themeDirectories)
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
            {
                var loaded = TryLoadThemeFile(file);
                if (loaded is not null)
                {
                    _themes[loaded.Id] = loaded;
                }
            }
        }

        CurrentTheme = _themes.TryGetValue(previousId, out var restored)
            ? restored
            : BuiltInThemes.Dark;

        ThemeChanged?.Invoke(this, CurrentTheme);
    }

    public static ThemeDefinition? TryLoadThemeFile(string path)
    {
        try
        {
            var json = File.ReadAllText(path);
            var dto = JsonSerializer.Deserialize<ThemeFileDto>(json, JsonOptions);
            if (dto is null || string.IsNullOrWhiteSpace(dto.Id))
            {
                return null;
            }

            var baseTheme = BuiltInThemes.GetBase(dto.Base);
            var name = string.IsNullOrWhiteSpace(dto.Name) ? dto.Id : dto.Name;
            var baseName = string.Equals(dto.Base, "light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";

            return new ThemeDefinition(
                Id: dto.Id,
                Name: name,
                Base: baseName,
                Colors: MergeColors(baseTheme.Colors, dto.Colors),
                Editor: MergeColors(baseTheme.Editor, dto.Editor),
                Tokens: MergeColors(baseTheme.Tokens, dto.Tokens),
                Icons: MergeStrings(baseTheme.Icons ?? BuiltInThemes.DefaultIcons, dto.Icons));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static Dictionary<string, string> MergeColors(
        IReadOnlyDictionary<string, string> fallback,
        Dictionary<string, string>? overrides)
    {
        var merged = new Dictionary<string, string>(fallback, StringComparer.OrdinalIgnoreCase);
        if (overrides is null)
        {
            return merged;
        }

        foreach (var (key, value) in overrides)
        {
            if (IsValidHexColor(value))
            {
                merged[key] = value;
            }
        }

        return merged;
    }

    private static Dictionary<string, string> MergeStrings(
        IReadOnlyDictionary<string, string> fallback,
        Dictionary<string, string>? overrides)
    {
        var merged = new Dictionary<string, string>(fallback, StringComparer.OrdinalIgnoreCase);
        if (overrides is null)
        {
            return merged;
        }

        foreach (var (key, value) in overrides)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                merged[key] = value.Trim();
            }
        }

        return merged;
    }

    public static bool IsValidHexColor(string? value) =>
        !string.IsNullOrWhiteSpace(value) && HexColorRegex().IsMatch(value.Trim());

    [GeneratedRegex("^#(?:[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$")]
    private static partial Regex HexColorRegex();

    private sealed class ThemeFileDto
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Base { get; set; }
        public Dictionary<string, string>? Colors { get; set; }
        public Dictionary<string, string>? Editor { get; set; }
        public Dictionary<string, string>? Tokens { get; set; }
        public Dictionary<string, string>? Icons { get; set; }
    }
}
