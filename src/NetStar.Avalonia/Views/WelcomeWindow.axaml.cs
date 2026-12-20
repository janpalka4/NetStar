using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using NetStar.Avalonia.Localization;
using NetStar.Core.Settings;
using NetStar.Core.Workspace;
using NetStar.Sdk;

namespace NetStar.Avalonia.Views;

public partial class WelcomeWindow : Window
{
    private readonly UiSettingsService? _uiSettings;
    private readonly RecentSolutionsService _recentService;
    private readonly ProjectTemplateService? _templateService;
    private readonly TaskCompletionSource<StartupResult?> _resultSource = new();
    private int _loadedPluginsCount;

    public Task<StartupResult?> ResultTask => _resultSource.Task;

    public WelcomeWindow()
    {
        _recentService = new RecentSolutionsService();
        InitializeComponent();
        ProjectLocationBox.Text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    public WelcomeWindow(
        IThemeService themeService,
        UiSettingsService uiSettings,
        RecentSolutionsService recentService,
        int loadedPluginsCount,
        ProjectTemplateService? templateService = null)
        : this()
    {
        _uiSettings = uiSettings;
        _loadedPluginsCount = loadedPluginsCount;
        _templateService = templateService;
        _uiSettings.UiScaleChanged += OnUiScaleChanged;
        Loc.LanguageChanged += OnLanguageChanged;
        ApplyScale(_uiSettings.UiScale);

        CustomizationPanelControl.Initialize(themeService, uiSettings);
        _recentService = recentService;
        ApplyLocalization();
        Loaded += async (_, _) => await LoadRecentAsync();
    }

    private void ApplyLocalization()
    {
        Title = Loc.Get("welcome.title");
        RecentHeaderText.Text = Loc.Get("welcome.recentHeader");
        EmptyRecentText.Text = Loc.Get("welcome.emptyRecent");
        PluginCountText.Text = Loc.Format("welcome.pluginsCount", _loadedPluginsCount);
        CustomizeButton.Content = Loc.Get("welcome.customize");
        WelcomeHeadingText.Text = Loc.Get("welcome.heading");
        WelcomeSubtitleText.Text = Loc.Get("welcome.subtitle");
        OpenTitleText.Text = Loc.Get("welcome.openTitle");
        OpenDescText.Text = Loc.Get("welcome.openDesc");
        CreateTitleText.Text = Loc.Get("welcome.createTitle");
        CreateDescText.Text = Loc.Get("welcome.createDesc");
        NoCodeTitleText.Text = Loc.Get("welcome.noCodeTitle");
        NoCodeDescText.Text = Loc.Get("welcome.noCodeDesc");
        CreateHeaderText.Text = Loc.Get("welcome.createHeader");
        NameLabelText.Text = Loc.Get("welcome.nameLabel");
        ProjectNameBox.Watermark = Loc.Get("welcome.nameWatermark");
        LocationLabelText.Text = Loc.Get("welcome.locationLabel");
        BrowseButton.Content = Loc.Get("welcome.browse");
        TemplateLabelText.Text = Loc.Get("welcome.templateLabel");
        TemplateConsoleItem.Content = Loc.Get("welcome.template.console");
        TemplateLibraryItem.Content = Loc.Get("welcome.template.library");
        TemplateEmptyItem.Content = Loc.Get("welcome.template.empty");
        BackButton.Content = Loc.Get("welcome.back");
        CreateConfirmButton.Content = Loc.Get("welcome.createButton");
        FooterTipText.Text = Loc.Get("welcome.footerTip");
    }

    private void OnLanguageChanged(object? sender, string languageCode) =>
        Dispatcher.UIThread.Post(ApplyLocalization);

    protected override void OnClosed(EventArgs e)
    {
        Loc.LanguageChanged -= OnLanguageChanged;
        if (_uiSettings is not null)
        {
            _uiSettings.UiScaleChanged -= OnUiScaleChanged;
        }

        base.OnClosed(e);
        _resultSource.TrySetResult(null);
    }

    private void OnUiScaleChanged(object? sender, double scale) =>
        Dispatcher.UIThread.Post(() => ApplyScale(scale));

    private void ApplyScale(double scale) =>
        UiScaleHost.LayoutTransform = new ScaleTransform(scale, scale);

    private async Task LoadRecentAsync()
    {
        var recents = await _recentService.GetRecentAsync();
        RecentListPanel.Children.Clear();

        if (recents.Count == 0)
        {
            RecentListPanel.Children.Add(EmptyRecentText);
            return;
        }

        foreach (var entry in recents)
        {
            var button = new Button
            {
                Classes = { "ghost" },
                HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = global::Avalonia.Layout.HorizontalAlignment.Left,
                Content = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = entry.Name,
                            FontSize = 13,
                            FontWeight = global::Avalonia.Media.FontWeight.Medium
                        },
                        new TextBlock
                        {
                            Text = entry.Path,
                            FontSize = 11,
                            Classes = { "muted" },
                            TextTrimming = global::Avalonia.Media.TextTrimming.CharacterEllipsis
                        }
                    }
                }
            };

            button.Click += async (_, _) =>
            {
                await _recentService.AddOrUpdateAsync(entry.Path, entry.Name);
                CompleteWith(new StartupResult(StartupAction.OpenSolution, entry.Path));
            };

            RecentListPanel.Children.Add(button);
        }
    }

    private async void OnOpenSolutionClicked(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Loc.Get("dialog.openFolderTitle"),
            AllowMultiple = false
        });

        var selected = folders.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(selected))
        {
            return;
        }

        await _recentService.AddOrUpdateAsync(selected);
        CompleteWith(new StartupResult(StartupAction.OpenSolution, selected));
    }

    private async void OnShowCreatePanelClicked(object? sender, RoutedEventArgs e)
    {
        if (_templateService is not null)
        {
            var wizard = new NewProjectWizardWindow(_templateService, _recentService, _uiSettings);
            await wizard.ShowDialog(this);
            if (wizard.CreatedResult is not null)
            {
                CompleteWith(wizard.CreatedResult);
            }

            return;
        }

        ActionsPanel.IsVisible = false;
        CreatePanel.IsVisible = true;
        CreateErrorText.IsVisible = false;
        ProjectNameBox.Focus();
    }

    private void OnCancelCreateClicked(object? sender, RoutedEventArgs e)
    {
        CreatePanel.IsVisible = false;
        ActionsPanel.IsVisible = true;
    }

    private async void OnBrowseLocationClicked(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Loc.Get("dialog.selectLocationTitle"),
            AllowMultiple = false
        });

        var selected = folders.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(selected))
        {
            ProjectLocationBox.Text = selected;
        }
    }

    private async void OnConfirmCreateClicked(object? sender, RoutedEventArgs e)
    {
        var name = ProjectNameBox.Text?.Trim();
        var location = ProjectLocationBox.Text?.Trim();

        if (string.IsNullOrWhiteSpace(name))
        {
            ShowCreateError(Loc.Get("welcome.error.nameRequired"));
            return;
        }

        if (string.IsNullOrWhiteSpace(location))
        {
            ShowCreateError(Loc.Get("welcome.error.locationRequired"));
            return;
        }

        var targetDir = Path.Combine(location, name);
        try
        {
            Directory.CreateDirectory(targetDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowCreateError(Loc.Format("welcome.error.createFailed", ex.Message));
            return;
        }

        var template = (TemplateComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? Loc.Get("welcome.template.empty");
        await _recentService.AddOrUpdateAsync(targetDir, name);
        CompleteWith(new StartupResult(StartupAction.CreateSolution, targetDir, template));
    }

    private void OnContinueWithoutCodeClicked(object? sender, RoutedEventArgs e)
    {
        CompleteWith(new StartupResult(StartupAction.ContinueWithoutCode));
    }

    private void ShowCreateError(string message)
    {
        CreateErrorText.Text = message;
        CreateErrorText.IsVisible = true;
    }

    private void CompleteWith(StartupResult result)
    {
        _resultSource.TrySetResult(result);
        Close();
    }
}
