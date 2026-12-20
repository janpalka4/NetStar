using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using NetStar.Avalonia.Localization;
using NetStar.Core.Docking;
using NetStar.Core.Settings;

namespace NetStar.Avalonia.Docking;

public partial class FloatingDockWindow : Window
{
    private readonly UiSettingsService? _uiSettings;
    private readonly Action<DockZone>? _onDockBack;
    private bool _suppressDockBack;

    public string PanelId { get; } = string.Empty;

    public FloatingDockWindow()
    {
        InitializeComponent();
    }

    public FloatingDockWindow(
        string panelId,
        string title,
        Control content,
        UiSettingsService uiSettings,
        Action<DockZone> onDockBack) : this()
    {
        PanelId = panelId;
        Title = title;
        TitleText.Text = title.ToUpperInvariant();
        PanelContentHost.Content = content;

        _uiSettings = uiSettings;
        _onDockBack = onDockBack;
        _uiSettings.UiScaleChanged += OnUiScaleChanged;
        Loc.LanguageChanged += OnLanguageChanged;
        ApplyScale(_uiSettings.UiScale);
        ApplyLocalization();
    }

    private void ApplyLocalization()
    {
        DockButton.Content = Loc.Get("dock.button");
        DockLeftItem.Header = Loc.Get("editor.dockLeft");
        DockRightItem.Header = Loc.Get("editor.dockRight");
        DockBottomItem.Header = Loc.Get("editor.dockBottom");
        DockCenterItem.Header = Loc.Get("editor.dockCenter");
    }

    private void OnLanguageChanged(object? sender, string languageCode) =>
        Dispatcher.UIThread.Post(ApplyLocalization);

    public void CloseWithoutDockBack()
    {
        _suppressDockBack = true;
        PanelContentHost.Content = null;
        Close();
    }

    private void DockTo(DockZone zone)
    {
        _suppressDockBack = true;
        PanelContentHost.Content = null;
        _onDockBack?.Invoke(zone);
        Close();
    }

    private void OnDockLeftClicked(object? sender, RoutedEventArgs e) => DockTo(DockZone.Left);
    private void OnDockRightClicked(object? sender, RoutedEventArgs e) => DockTo(DockZone.Right);
    private void OnDockBottomClicked(object? sender, RoutedEventArgs e) => DockTo(DockZone.Bottom);
    private void OnDockCenterClicked(object? sender, RoutedEventArgs e) => DockTo(DockZone.Center);

    private void OnUiScaleChanged(object? sender, double scale) =>
        Dispatcher.UIThread.Post(() => ApplyScale(scale));

    private void ApplyScale(double scale) =>
        UiScaleHost.LayoutTransform = new ScaleTransform(scale, scale);

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_suppressDockBack)
        {
            PanelContentHost.Content = null;
            _onDockBack?.Invoke(DockZone.Left);
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        Loc.LanguageChanged -= OnLanguageChanged;
        if (_uiSettings is not null)
        {
            _uiSettings.UiScaleChanged -= OnUiScaleChanged;
        }

        PanelContentHost.Content = null;
        base.OnClosed(e);
    }
}
