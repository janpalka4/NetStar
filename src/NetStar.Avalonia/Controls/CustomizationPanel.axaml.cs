using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using NetStar.Avalonia.Localization;
using NetStar.Core.Settings;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls;

public partial class CustomizationPanel : UserControl
{
    private static readonly string[] PreferredMonospaceFonts =
    [
        "JetBrains Mono",
        "Cascadia Code",
        "Fira Code",
        "Source Code Pro",
        "DejaVu Sans Mono",
        "Liberation Mono",
        "Consolas",
        "monospace"
    ];

    private IThemeService? _themeService;
    private UiSettingsService? _uiSettings;
    private bool _suppressEvents;

    public CustomizationPanel()
    {
        InitializeComponent();
    }

    public void Initialize(IThemeService themeService, UiSettingsService uiSettings)
    {
        if (_themeService is not null)
        {
            _themeService.ThemeChanged -= OnThemeChanged;
        }

        if (_uiSettings is not null)
        {
            _uiSettings.UiScaleChanged -= OnUiScaleChanged;
            _uiSettings.EditorFontChanged -= OnEditorFontChanged;
            _uiSettings.ShowWhitespaceChanged -= OnShowWhitespaceSettingChanged;
            _uiSettings.InsertSpacesChanged -= OnInsertSpacesSettingChanged;
            _uiSettings.WordWrapChanged -= OnWordWrapSettingChanged;
        }

        _themeService = themeService;
        _uiSettings = uiSettings;
        _themeService.ThemeChanged += OnThemeChanged;
        _uiSettings.UiScaleChanged += OnUiScaleChanged;
        _uiSettings.EditorFontChanged += OnEditorFontChanged;
        _uiSettings.ShowWhitespaceChanged += OnShowWhitespaceSettingChanged;
        _uiSettings.InsertSpacesChanged += OnInsertSpacesSettingChanged;
        _uiSettings.WordWrapChanged += OnWordWrapSettingChanged;
        Loc.LanguageChanged += OnLanguageChanged;

        SyncLanguages();
        SyncThemes();
        SyncScale(uiSettings.UiScale);
        SyncEditorFont(uiSettings.EditorFont);
        SyncIndentation(uiSettings.InsertSpaces);
        SyncShowWhitespace(uiSettings.ShowWhitespace);
        SyncWordWrap(uiSettings.WordWrap);
        ApplyLocalization();
    }

    private void SyncLanguages()
    {
        _suppressEvents = true;
        try
        {
            var items = Loc.AvailableLanguages
                .Select(l => new LanguageItem(l.Code, l.Name))
                .ToList();

            LanguageComboBox.ItemsSource = items;
            LanguageComboBox.SelectedItem = items.FirstOrDefault(i =>
                string.Equals(i.Code, Loc.CurrentLanguage, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void ApplyLocalization()
    {
        TitleText.Text = Loc.Get("customization.title");
        LanguageLabel.Text = Loc.Get("customization.language");
        ThemeLabel.Text = Loc.Get("customization.theme");
        UiScaleLabel.Text = Loc.Get("customization.uiScale");
        ToolTip.SetTip(ScaleDecreaseButton, Loc.Get("customization.scaleDecreaseTip"));
        ToolTip.SetTip(ScaleIncreaseButton, Loc.Get("customization.scaleIncreaseTip"));
        ScaleResetButton.Content = Loc.Get("customization.scaleReset");
        EditorFontLabel.Text = Loc.Get("customization.editorFont");
        EditorFontSizeLabel.Text = Loc.Get("customization.editorFontSize");
        EditorFontResetButton.Content = Loc.Get("customization.editorFontReset");
        IndentationLabel.Text = Loc.Get("customization.indentation");
        ShowWhitespaceCheckBox.Content = Loc.Get("customization.showWhitespace");
        WordWrapCheckBox.Content = Loc.Get("customization.wordWrap");
        SyncIndentation(_uiSettings?.InsertSpaces ?? UiSettingsService.DefaultInsertSpaces);
    }

    private void SyncThemes()
    {
        if (_themeService is null)
        {
            return;
        }

        _suppressEvents = true;
        try
        {
            var items = _themeService.AvailableThemes
                .Select(t => new ThemeOption(t.Id, t.Name))
                .ToList();

            ThemeComboBox.ItemsSource = items;
            ThemeComboBox.SelectedItem = items.FirstOrDefault(i =>
                string.Equals(i.Id, _themeService.CurrentTheme.Id, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void SyncScale(double scale)
    {
        _suppressEvents = true;
        try
        {
            var percent = Math.Round(scale * 100.0);
            ScaleSlider.Value = percent;
            ScaleValueText.Text = $"{percent:0} %";
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void SyncEditorFont(EditorFontSettings font)
    {
        _suppressEvents = true;
        try
        {
            var fontNames = BuildFontList(font.FontFamily);
            EditorFontComboBox.ItemsSource = fontNames;
            EditorFontComboBox.SelectedItem = fontNames.FirstOrDefault(n =>
                string.Equals(n, font.FontFamily, StringComparison.OrdinalIgnoreCase)) ?? fontNames.FirstOrDefault();

            EditorFontSizeSlider.Value = font.FontSize;
            EditorFontSizeValueText.Text = $"{font.FontSize:0} pt";
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private static List<string> BuildFontList(string currentFont)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddIfNew(string name)
        {
            if (!string.IsNullOrWhiteSpace(name) && seen.Add(name.Trim()))
            {
                result.Add(name.Trim());
            }
        }

        AddIfNew(currentFont);
        foreach (var preferred in PreferredMonospaceFonts)
        {
            AddIfNew(preferred);
        }

        try
        {
            foreach (var installed in FontManager.Current.SystemFonts.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            {
                AddIfNew(installed.Name);
            }
        }
        catch
        {
            // Fallback: zůstaneme u preferovaných písem.
        }

        return result;
    }

    private void OnLanguageSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents)
        {
            return;
        }

        if (LanguageComboBox.SelectedItem is LanguageItem item)
        {
            Loc.SetLanguage(item.Code);
        }
    }

    private void OnLanguageChanged(object? sender, string languageCode) =>
        Dispatcher.UIThread.Post(() =>
        {
            SyncLanguages();
            ApplyLocalization();
        });

    private void OnThemeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || _themeService is null)
        {
            return;
        }

        if (ThemeComboBox.SelectedItem is ThemeOption option)
        {
            _themeService.SetTheme(option.Id);
        }
    }

    private void OnScaleSliderValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressEvents || _uiSettings is null)
        {
            return;
        }

        var scale = e.NewValue / 100.0;
        ScaleValueText.Text = $"{Math.Round(e.NewValue):0} %";
        _uiSettings.SetUiScale(scale);
    }

    private void OnEditorFontSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || _uiSettings is null)
        {
            return;
        }

        if (EditorFontComboBox.SelectedItem is string fontName)
        {
            _uiSettings.SetEditorFontFamily(fontName);
        }
    }

    private void OnEditorFontSizeChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressEvents || _uiSettings is null)
        {
            return;
        }

        var size = Math.Round(e.NewValue);
        EditorFontSizeValueText.Text = $"{size:0} pt";
        _uiSettings.SetEditorFontSize(size);
    }

    private void OnResetEditorFontClicked(object? sender, RoutedEventArgs e) =>
        _uiSettings?.ResetEditorFont();

    private void SyncShowWhitespace(bool showWhitespace)
    {
        _suppressEvents = true;
        try
        {
            ShowWhitespaceCheckBox.IsChecked = showWhitespace;
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void SyncIndentation(bool insertSpaces)
    {
        _suppressEvents = true;
        try
        {
            var items = new List<IndentOption>
            {
                new(true, Loc.Get("customization.indentSpaces")),
                new(false, Loc.Get("customization.indentTabs"))
            };
            IndentationComboBox.ItemsSource = items;
            IndentationComboBox.SelectedItem = items.First(i => i.InsertSpaces == insertSpaces);
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void OnIndentationSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || _uiSettings is null)
        {
            return;
        }

        if (IndentationComboBox.SelectedItem is IndentOption option)
        {
            _uiSettings.SetInsertSpaces(option.InsertSpaces);
        }
    }

    private void OnInsertSpacesSettingChanged(object? sender, bool insertSpaces) =>
        Dispatcher.UIThread.Post(() => SyncIndentation(insertSpaces));

    private void OnShowWhitespaceChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppressEvents || _uiSettings is null)
        {
            return;
        }

        _uiSettings.SetShowWhitespace(ShowWhitespaceCheckBox.IsChecked == true);
    }

    private void OnShowWhitespaceSettingChanged(object? sender, bool showWhitespace) =>
        Dispatcher.UIThread.Post(() => SyncShowWhitespace(showWhitespace));

    private void SyncWordWrap(bool wordWrap)
    {
        _suppressEvents = true;
        try
        {
            WordWrapCheckBox.IsChecked = wordWrap;
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void OnWordWrapChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppressEvents || _uiSettings is null)
        {
            return;
        }

        _uiSettings.SetWordWrap(WordWrapCheckBox.IsChecked == true);
    }

    private void OnWordWrapSettingChanged(object? sender, bool wordWrap) =>
        Dispatcher.UIThread.Post(() => SyncWordWrap(wordWrap));

    private void OnDecreaseClicked(object? sender, RoutedEventArgs e) =>
        _uiSettings?.DecreaseScale();

    private void OnIncreaseClicked(object? sender, RoutedEventArgs e) =>
        _uiSettings?.IncreaseScale();

    private void OnResetClicked(object? sender, RoutedEventArgs e) =>
        _uiSettings?.ResetScale();

    private void OnThemeChanged(object? sender, ThemeDefinition theme) =>
        Dispatcher.UIThread.Post(SyncThemes);

    private void OnUiScaleChanged(object? sender, double scale) =>
        Dispatcher.UIThread.Post(() => SyncScale(scale));

    private void OnEditorFontChanged(object? sender, EditorFontSettings font) =>
        Dispatcher.UIThread.Post(() => SyncEditorFont(font));

    protected override void OnDetachedFromVisualTree(global::Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_themeService is not null)
        {
            _themeService.ThemeChanged -= OnThemeChanged;
        }

        if (_uiSettings is not null)
        {
            _uiSettings.UiScaleChanged -= OnUiScaleChanged;
            _uiSettings.EditorFontChanged -= OnEditorFontChanged;
            _uiSettings.ShowWhitespaceChanged -= OnShowWhitespaceSettingChanged;
            _uiSettings.InsertSpacesChanged -= OnInsertSpacesSettingChanged;
            _uiSettings.WordWrapChanged -= OnWordWrapSettingChanged;
        }

        Loc.LanguageChanged -= OnLanguageChanged;
    }

    private sealed record IndentOption(bool InsertSpaces, string Name)
    {
        public override string ToString() => Name;
    }

    private sealed record ThemeOption(string Id, string Name)
    {
        public override string ToString() => Name;
    }

    private sealed record LanguageItem(string Code, string Name)
    {
        public override string ToString() => Name;
    }
}
