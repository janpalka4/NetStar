using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using NetStar.Avalonia.Localization;
using NetStar.Core.Settings;
using NetStar.Sdk;

namespace NetStar.Avalonia.Views;

public partial class PreferencesWindow : Window
{
    private readonly UiSettingsService? _uiSettings;

    public PreferencesWindow()
    {
        InitializeComponent();
        ApplyLocalization();
    }

    public PreferencesWindow(IThemeService themeService, UiSettingsService uiSettings, KeybindingService? keybindings = null) : this()
    {
        _uiSettings = uiSettings;
        _uiSettings.UiScaleChanged += OnUiScaleChanged;
        Loc.LanguageChanged += OnLanguageChanged;
        ApplyScale(_uiSettings.UiScale);

        CustomizationPanelControl.Initialize(themeService, uiSettings);
        if (keybindings is not null)
        {
            KeybindingsPanelControl.AttachService(keybindings);
        }
    }

    private void ApplyLocalization()
    {
        Title = Loc.Get("preferences.title");
        CloseButton.Content = Loc.Get("common.close");
    }

    private void OnLanguageChanged(object? sender, string languageCode) =>
        Dispatcher.UIThread.Post(ApplyLocalization);

    private void OnCloseClicked(object? sender, RoutedEventArgs e) => Close();

    private void OnUiScaleChanged(object? sender, double scale) =>
        Dispatcher.UIThread.Post(() => ApplyScale(scale));

    private void ApplyScale(double scale) =>
        UiScaleHost.LayoutTransform = new ScaleTransform(scale, scale);

    protected override void OnClosed(EventArgs e)
    {
        Loc.LanguageChanged -= OnLanguageChanged;
        if (_uiSettings is not null)
        {
            _uiSettings.UiScaleChanged -= OnUiScaleChanged;
        }

        base.OnClosed(e);
    }
}
