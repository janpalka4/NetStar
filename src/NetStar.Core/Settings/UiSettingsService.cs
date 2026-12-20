using System.Text.Json;

namespace NetStar.Core.Settings;

public sealed record EditorFontSettings(string FontFamily, double FontSize);

public sealed class UiSettingsService
{
    public const double MinScale = 0.75;
    public const double MaxScale = 2.0;
    public const double DefaultScale = 1.0;
    public const double ScaleStep = 0.1;

    public const double MinEditorFontSize = 8.0;
    public const double MaxEditorFontSize = 32.0;
    public const double DefaultEditorFontSize = 13.0;
    public const string DefaultEditorFontFamily = "JetBrains Mono";
    public const string DefaultLanguage = "en";
    public const string DefaultThemeId = Themes.BuiltInThemes.DarkId;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _storageFilePath;
    private double _uiScale = DefaultScale;
    private string _editorFontFamily = DefaultEditorFontFamily;
    private double _editorFontSize = DefaultEditorFontSize;
    private string _language = DefaultLanguage;
    private string _themeId = DefaultThemeId;

    public double UiScale => _uiScale;
    public string EditorFontFamily => _editorFontFamily;
    public double EditorFontSize => _editorFontSize;
    public EditorFontSettings EditorFont => new(_editorFontFamily, _editorFontSize);
    public string Language => _language;
    public string ThemeId => _themeId;

    public event EventHandler<double>? UiScaleChanged;
    public event EventHandler<EditorFontSettings>? EditorFontChanged;
    public event EventHandler<string>? LanguageChanged;

    public UiSettingsService(string? storageFilePath = null)
    {
        if (string.IsNullOrWhiteSpace(storageFilePath))
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            _storageFilePath = Path.Combine(appData, "NetStar", "ui-settings.json");
        }
        else
        {
            _storageFilePath = storageFilePath;
        }

        Load();
    }

    public double SetUiScale(double scale, bool persist = true)
    {
        var clamped = ClampAndRound(scale);
        if (Math.Abs(_uiScale - clamped) < 0.001)
        {
            return _uiScale;
        }

        _uiScale = clamped;
        if (persist)
        {
            Save();
        }

        UiScaleChanged?.Invoke(this, _uiScale);
        return _uiScale;
    }

    public string SetEditorFontFamily(string fontFamily, bool persist = true)
    {
        var normalized = NormalizeFontFamily(fontFamily);
        if (string.Equals(_editorFontFamily, normalized, StringComparison.Ordinal))
        {
            return _editorFontFamily;
        }

        _editorFontFamily = normalized;
        if (persist)
        {
            Save();
        }

        EditorFontChanged?.Invoke(this, EditorFont);
        return _editorFontFamily;
    }

    public double SetEditorFontSize(double fontSize, bool persist = true)
    {
        var clamped = ClampFontSize(fontSize);
        if (Math.Abs(_editorFontSize - clamped) < 0.001)
        {
            return _editorFontSize;
        }

        _editorFontSize = clamped;
        if (persist)
        {
            Save();
        }

        EditorFontChanged?.Invoke(this, EditorFont);
        return _editorFontSize;
    }

    public void ResetEditorFont()
    {
        var changed =
            !string.Equals(_editorFontFamily, DefaultEditorFontFamily, StringComparison.Ordinal) ||
            Math.Abs(_editorFontSize - DefaultEditorFontSize) >= 0.001;

        _editorFontFamily = DefaultEditorFontFamily;
        _editorFontSize = DefaultEditorFontSize;
        Save();

        if (changed)
        {
            EditorFontChanged?.Invoke(this, EditorFont);
        }
    }

    public string SetLanguage(string languageCode, bool persist = true)
    {
        var normalized = Localization.BuiltInLocalizations.NormalizeCode(languageCode);
        if (string.Equals(_language, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return _language;
        }

        _language = normalized;
        if (persist)
        {
            Save();
        }

        LanguageChanged?.Invoke(this, _language);
        return _language;
    }

    public string SetThemeId(string themeId, bool persist = true)
    {
        var normalized = string.IsNullOrWhiteSpace(themeId) ? DefaultThemeId : themeId.Trim();
        if (string.Equals(_themeId, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return _themeId;
        }

        _themeId = normalized;
        if (persist)
        {
            Save();
        }

        return _themeId;
    }

    public double IncreaseScale() => SetUiScale(_uiScale + ScaleStep);

    public double DecreaseScale() => SetUiScale(_uiScale - ScaleStep);

    public double ResetScale() => SetUiScale(DefaultScale);

    public void Load()
    {
        if (!File.Exists(_storageFilePath))
        {
            _uiScale = DefaultScale;
            _editorFontFamily = DefaultEditorFontFamily;
            _editorFontSize = DefaultEditorFontSize;
            _language = DefaultLanguage;
            _themeId = DefaultThemeId;
            return;
        }

        try
        {
            var json = File.ReadAllText(_storageFilePath);
            var dto = JsonSerializer.Deserialize<UiSettingsDto>(json, JsonOptions);
            _uiScale = dto is null ? DefaultScale : ClampAndRound(dto.UiScale);
            _editorFontFamily = dto is null ? DefaultEditorFontFamily : NormalizeFontFamily(dto.EditorFontFamily);
            _editorFontSize = dto is null ? DefaultEditorFontSize : ClampFontSize(dto.EditorFontSize);
            _language = dto is null ? DefaultLanguage : Localization.BuiltInLocalizations.NormalizeCode(dto.Language);
            _themeId = dto is null || string.IsNullOrWhiteSpace(dto.ThemeId) ? DefaultThemeId : dto.ThemeId.Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _uiScale = DefaultScale;
            _editorFontFamily = DefaultEditorFontFamily;
            _editorFontSize = DefaultEditorFontSize;
            _language = DefaultLanguage;
            _themeId = DefaultThemeId;
        }
    }

    public void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(_storageFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(new UiSettingsDto
            {
                UiScale = _uiScale,
                EditorFontFamily = _editorFontFamily,
                EditorFontSize = _editorFontSize,
                Language = _language,
                ThemeId = _themeId
            }, JsonOptions);
            File.WriteAllText(_storageFilePath, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ignoruje chybu zápisu do uživatelského nastavení.
        }
    }

    public static double ClampAndRound(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return DefaultScale;
        }

        var clamped = Math.Clamp(value, MinScale, MaxScale);
        return Math.Round(clamped, 2, MidpointRounding.AwayFromZero);
    }

    public static double ClampFontSize(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0)
        {
            return DefaultEditorFontSize;
        }

        var clamped = Math.Clamp(value, MinEditorFontSize, MaxEditorFontSize);
        return Math.Round(clamped, 1, MidpointRounding.AwayFromZero);
    }

    public static string NormalizeFontFamily(string? fontFamily) =>
        string.IsNullOrWhiteSpace(fontFamily) ? DefaultEditorFontFamily : fontFamily.Trim();

    private sealed class UiSettingsDto
    {
        public double UiScale { get; set; } = DefaultScale;
        public string EditorFontFamily { get; set; } = DefaultEditorFontFamily;
        public double EditorFontSize { get; set; } = DefaultEditorFontSize;
        public string Language { get; set; } = DefaultLanguage;
        public string ThemeId { get; set; } = DefaultThemeId;
    }
}
