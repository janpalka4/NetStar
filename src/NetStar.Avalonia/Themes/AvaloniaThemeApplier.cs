using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using NetStar.Sdk;

namespace NetStar.Avalonia.Themes;

public sealed class AvaloniaThemeApplier : IDisposable
{
    private readonly IThemeService _themeService;
    private readonly ResourceDictionary _dictionary = new();
    private Application? _application;

    public AvaloniaThemeApplier(IThemeService themeService)
    {
        _themeService = themeService ?? throw new ArgumentNullException(nameof(themeService));
        _themeService.ThemeChanged += OnThemeChanged;
    }

    public void Attach(Application application)
    {
        _application = application ?? throw new ArgumentNullException(nameof(application));
        if (!_application.Resources.MergedDictionaries.Contains(_dictionary))
        {
            _application.Resources.MergedDictionaries.Add(_dictionary);
        }

        ApplyTheme(_themeService.CurrentTheme);
    }

    private void OnThemeChanged(object? sender, ThemeDefinition theme)
    {
        ApplyTheme(theme);
    }

    public void ApplyTheme(ThemeDefinition theme)
    {
        if (_application is not null)
        {
            _application.RequestedThemeVariant =
                string.Equals(theme.Base, "light", StringComparison.OrdinalIgnoreCase)
                    ? ThemeVariant.Light
                    : ThemeVariant.Dark;
        }

        ApplyGroup(theme.Colors, "Theme");
        ApplyGroup(theme.Editor, "Editor");
        ApplyGroup(theme.Tokens, "Token");
        ApplyIcons(theme.Icons);
    }

    private void ApplyIcons(IReadOnlyDictionary<string, string>? icons)
    {
        if (icons is null)
        {
            return;
        }

        foreach (var (key, pathData) in icons)
        {
            if (string.IsNullOrWhiteSpace(pathData))
            {
                continue;
            }

            try
            {
                var geometry = Geometry.Parse(pathData);
                _dictionary[$"Icon.{NormalizeKey(key)}"] = geometry;
            }
            catch (FormatException)
            {
                // Ignoruje neplatnou SVG path definici.
            }
        }
    }

    private void ApplyGroup(IReadOnlyDictionary<string, string> entries, string prefix)
    {
        foreach (var (key, hex) in entries)
        {
            if (!Color.TryParse(hex, out var color))
            {
                continue;
            }

            var resourceKey = $"{prefix}.{NormalizeKey(key)}";
            _dictionary[resourceKey] = new SolidColorBrush(color);
            _dictionary[$"{resourceKey}Color"] = color;
        }
    }

    private static string NormalizeKey(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return key;
        }

        var parts = key.Split('.');
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length > 0)
            {
                parts[i] = char.ToUpperInvariant(parts[i][0]) + parts[i][1..];
            }
        }

        return string.Join('.', parts);
    }

    public void Dispose()
    {
        _themeService.ThemeChanged -= OnThemeChanged;
    }
}
