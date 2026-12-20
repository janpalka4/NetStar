using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using NetStar.Avalonia.Localization;
using NetStar.Core.Settings;
using NetStar.Core.Workspace;
using NetStar.Sdk;

namespace NetStar.Avalonia.Views;

public partial class NewProjectWizardWindow : Window
{
    private readonly ProjectTemplateService _templateService;
    private readonly UiSettingsService? _uiSettings;
    private readonly RecentSolutionsService _recentService;

    private IReadOnlyList<ProjectTemplateInfo> _allTemplates = [];
    private ProjectTemplateInfo? _selectedTemplate;
    private ProjectTemplateDetails? _selectedDetails;
    private string? _selectedLanguage;
    private int _currentStep = 1;
    private bool _isCreating;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _optionsCts;

    private readonly List<OptionEditorEntry> _optionEditors = [];

    public StartupResult? CreatedResult { get; private set; }

    public NewProjectWizardWindow()
    {
        _templateService = new ProjectTemplateService();
        _recentService = new RecentSolutionsService();
        InitializeComponent();
        ProjectLocationBox.Text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    public NewProjectWizardWindow(
        ProjectTemplateService templateService,
        RecentSolutionsService recentService,
        UiSettingsService? uiSettings = null)
        : this()
    {
        _templateService = templateService;
        _recentService = recentService;
        _uiSettings = uiSettings;

        if (_uiSettings is not null)
        {
            _uiSettings.UiScaleChanged += OnUiScaleChanged;
            ApplyScale(_uiSettings.UiScale);
        }

        Loc.LanguageChanged += OnLanguageChanged;
        ApplyLocalization();

        Loaded += async (_, _) => await LoadTemplatesAsync();
    }

    private void ApplyLocalization()
    {
        Title = Loc.Get("wizard.title");
        WizardTitleText.Text = Loc.Get("wizard.heading");
        WizardSubtitleText.Text = Loc.Get("wizard.subtitle");
        Step1BadgeText.Text = Loc.Get("wizard.step1");
        Step2BadgeText.Text = Loc.Get("wizard.step2");
        SearchBox.Watermark = Loc.Get("wizard.searchWatermark");
        LoadingTemplatesText.Text = Loc.Get("wizard.loadingTemplates");
        NoTemplatesText.Text = Loc.Get("wizard.noTemplates");
        PreviewEmptyText.Text = Loc.Get("wizard.selectTemplateHint");
        PreviewAuthorLabel.Text = Loc.Get("wizard.author");
        PreviewTagsLabel.Text = Loc.Get("wizard.tags");
        PreviewDescLabel.Text = Loc.Get("wizard.description");
        NameLabelText.Text = Loc.Get("welcome.nameLabel");
        ProjectNameBox.Watermark = Loc.Get("welcome.nameWatermark");
        LocationLabelText.Text = Loc.Get("welcome.locationLabel");
        BrowseButton.Content = Loc.Get("welcome.browse");
        LanguageLabelText.Text = Loc.Get("wizard.language");
        CreateSolutionCheckBox.Content = Loc.Get("wizard.createSolutionCheck");
        SolutionNameLabelText.Text = Loc.Get("wizard.solutionName");
        SolutionNameBox.Watermark = Loc.Get("wizard.solutionNameWatermark");
        OptionsHeaderText.Text = Loc.Get("wizard.optionsHeader");
        OptionSearchBox.Watermark = Loc.Get("wizard.filterOptionsWatermark");
        LoadingOptionsText.Text = Loc.Get("wizard.loadingOptions");
        NoOptionsText.Text = Loc.Get("wizard.noOptions");
        CancelButton.Content = Loc.Get("wizard.cancel");
        BackButton.Content = Loc.Get("welcome.back");
        NextButton.Content = Loc.Get("wizard.next");
        CreateButton.Content = Loc.Get("welcome.createButton");

        if (TypeFilterCombo.Items.Count >= 3)
        {
            (TypeFilterCombo.Items[0] as ComboBoxItem)!.Content = Loc.Get("wizard.filter.allTypes");
            (TypeFilterCombo.Items[1] as ComboBoxItem)!.Content = Loc.Get("wizard.filter.projects");
            (TypeFilterCombo.Items[2] as ComboBoxItem)!.Content = Loc.Get("wizard.filter.solutions");
        }
    }

    private void OnLanguageChanged(object? sender, string languageCode) =>
        Dispatcher.UIThread.Post(ApplyLocalization);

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

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _optionsCts?.Cancel();
        _optionsCts?.Dispose();
        base.OnClosed(e);
    }

    private async Task LoadTemplatesAsync()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        TemplateLoadingPanel.IsVisible = true;
        NoTemplatesText.IsVisible = false;
        TemplateListPanel.Children.Clear();
        ClearError();

        try
        {
            _allTemplates = await _templateService.ListAllTemplatesAsync(ct);
            PopulateLanguageFilter();
            RenderTemplateList();
        }
        catch (OperationCanceledException)
        {
            // Window closed or reload requested.
        }
        catch (Exception ex)
        {
            ShowError(Loc.Format("wizard.error.loadTemplates", ex.Message));
            NoTemplatesText.IsVisible = true;
        }
        finally
        {
            TemplateLoadingPanel.IsVisible = false;
        }
    }

    private void PopulateLanguageFilter()
    {
        var languages = _allTemplates
            .SelectMany(t => t.AvailableLanguages.Count > 0
                ? t.AvailableLanguages
                : string.IsNullOrWhiteSpace(t.Language) ? [] : [t.Language!])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(l => l, StringComparer.OrdinalIgnoreCase)
            .ToList();

        LanguageFilterCombo.Items.Clear();
        LanguageFilterCombo.Items.Add(new ComboBoxItem { Content = Loc.Get("wizard.filter.allLanguages"), Tag = "all" });
        foreach (var lang in languages)
        {
            LanguageFilterCombo.Items.Add(new ComboBoxItem { Content = lang, Tag = lang });
        }

        LanguageFilterCombo.SelectedIndex = 0;
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (IsLoaded)
        {
            RenderTemplateList();
        }
    }

    private void OnFilterSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
        {
            RenderTemplateList();
        }
    }

    private void RenderTemplateList()
    {
        var query = SearchBox.Text?.Trim() ?? string.Empty;
        var typeTag = (TypeFilterCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";
        var langTag = (LanguageFilterCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";

        var filtered = _allTemplates.Where(t =>
        {
            if (typeTag == "project" && t.IsSolution)
            {
                return false;
            }

            if (typeTag == "solution" && !t.IsSolution)
            {
                return false;
            }

            if (langTag != "all")
            {
                var matchesLang =
                    string.Equals(t.Language, langTag, StringComparison.OrdinalIgnoreCase) ||
                    t.AvailableLanguages.Any(l => string.Equals(l, langTag, StringComparison.OrdinalIgnoreCase));
                if (!matchesLang)
                {
                    return false;
                }
            }

            if (query.Length > 0)
            {
                var match =
                    t.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    t.ShortName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    (t.Description?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    t.Tags.Any(tag => tag.Contains(query, StringComparison.OrdinalIgnoreCase));
                if (!match)
                {
                    return false;
                }
            }

            return true;
        }).ToList();

        TemplateListPanel.Children.Clear();

        if (filtered.Count == 0)
        {
            NoTemplatesText.IsVisible = true;
            return;
        }

        NoTemplatesText.IsVisible = false;

        foreach (var template in filtered)
        {
            var isSelected = _selectedTemplate is not null &&
                             string.Equals(_selectedTemplate.ProviderId, template.ProviderId, StringComparison.OrdinalIgnoreCase) &&
                             string.Equals(_selectedTemplate.ShortName, template.ShortName, StringComparison.OrdinalIgnoreCase);

            var tooltip = string.IsNullOrWhiteSpace(template.Description)
                ? $"{template.DisplayName} ({template.ShortName})"
                : $"{template.DisplayName} ({template.ShortName})\n{template.Description}";

            var card = new Button
            {
                Classes = { "action-card" },
                Padding = new Thickness(12, 10),
                BorderBrush = Application.Current?.FindResource(isSelected ? "Theme.Primary" : "Theme.Border") as IBrush,
                Background = Application.Current?.FindResource(isSelected ? "Theme.Accent" : "Theme.Card") as IBrush,
                Content = BuildTemplateCardContent(template)
            };
            ToolTip.SetTip(card, tooltip);

            card.Click += (_, _) =>
            {
                _selectedTemplate = template;
                _selectedLanguage = template.Language;
                UpdatePreview(template);
                NextButton.IsEnabled = true;
                RenderTemplateList();
                _ = HydrateTemplatePreviewAsync(template);
            };

            card.DoubleTapped += async (_, _) =>
            {
                _selectedTemplate = template;
                _selectedLanguage = template.Language;
                UpdatePreview(template);
                NextButton.IsEnabled = true;
                await GoToStep2Async();
            };

            TemplateListPanel.Children.Add(card);
        }
    }

    private static Control BuildTemplateCardContent(ProjectTemplateInfo template)
    {
        var tagsText = template.Tags.Count > 0 ? string.Join(" / ", template.Tags) : template.Type;
        var langText = template.AvailableLanguages.Count > 0
            ? string.Join(", ", template.AvailableLanguages)
            : template.Language ?? string.Empty;

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        header.Children.Add(new TextBlock
        {
            Text = template.DisplayName,
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var shortBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2),
            Background = Application.Current?.FindResource("Theme.Secondary") as IBrush,
            BorderBrush = Application.Current?.FindResource("Theme.Border") as IBrush,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(8, 0, 0, 0),
            Child = new TextBlock
            {
                Text = template.ShortName,
                FontSize = 10.5,
                Foreground = Application.Current?.FindResource("Theme.SecondaryForeground") as IBrush
            }
        };
        Grid.SetColumn(shortBadge, 1);
        header.Children.Add(shortBadge);

        var meta = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(langText) ? tagsText : $"{langText}  ·  {tagsText}",
            FontSize = 11,
            Classes = { "muted" },
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var textPanel = new StackPanel
        {
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { header, meta }
        };

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*")
        };

        var iconBadge = ProjectTemplateIconHelper.CreateIconBadge(template, badgeSize: 32, iconSize: 16);
        iconBadge.Margin = new Thickness(0, 0, 10, 0);
        Grid.SetColumn(iconBadge, 0);
        Grid.SetColumn(textPanel, 1);
        row.Children.Add(iconBadge);
        row.Children.Add(textPanel);
        return row;
    }

    private async Task HydrateTemplatePreviewAsync(ProjectTemplateInfo template)
    {
        if (!template.DisplayName.EndsWith("...", StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(template.Description))
        {
            return;
        }

        try
        {
            var details = await _templateService.GetTemplateDetailsAsync(
                template.ProviderId,
                template.ShortName,
                template.Language);

            if (details is null)
            {
                return;
            }

            var updated = details.Template;
            var list = _allTemplates.ToList();
            var idx = list.FindIndex(t =>
                string.Equals(t.ProviderId, updated.ProviderId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(t.ShortName, updated.ShortName, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                list[idx] = updated;
                _allTemplates = list;
            }

            if (_selectedTemplate is not null &&
                string.Equals(_selectedTemplate.ProviderId, updated.ProviderId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(_selectedTemplate.ShortName, updated.ShortName, StringComparison.OrdinalIgnoreCase))
            {
                _selectedTemplate = updated;
                UpdatePreview(updated);
                RenderTemplateList();
            }
        }
        catch
        {
            // Keep truncated summary if detail fetch fails.
        }
    }

    private void UpdatePreview(ProjectTemplateInfo template)
    {
        PreviewEmptyText.IsVisible = false;
        PreviewContentPanel.IsVisible = true;
        PreviewIconHost.Content = ProjectTemplateIconHelper.CreateIconBadge(template, badgeSize: 36, iconSize: 18);
        PreviewNameText.Text = template.DisplayName;
        PreviewShortNameText.Text = template.ShortName;
        PreviewTypeText.Text = template.Type;
        PreviewLangBadge.IsVisible = !string.IsNullOrWhiteSpace(template.Language) || template.AvailableLanguages.Count > 0;
        PreviewLangText.Text = template.AvailableLanguages.Count > 0
            ? string.Join(", ", template.AvailableLanguages)
            : template.Language ?? string.Empty;
        PreviewAuthorText.Text = template.Author ?? "—";
        PreviewTagsText.Text = template.Tags.Count > 0 ? string.Join(" / ", template.Tags) : "—";
        PreviewDescText.Text = template.Description ?? Loc.Get("wizard.descriptionOnNextStep");
    }

    private async void OnNextClicked(object? sender, RoutedEventArgs e) => await GoToStep2Async();

    private async Task GoToStep2Async()
    {
        if (_selectedTemplate is null)
        {
            return;
        }

        _currentStep = 2;
        UpdateStepUi();
        ClearError();

        SelectedTemplateHeader.Text = _selectedTemplate.DisplayName;
        SelectedTemplateSubtext.Text = $"{_selectedTemplate.ShortName} · {_selectedTemplate.Type}";

        if (string.IsNullOrWhiteSpace(ProjectNameBox.Text))
        {
            ProjectNameBox.Text = SuggestProjectName(_selectedTemplate.ShortName);
        }

        SolutionWrapPanel.IsVisible = !_selectedTemplate.IsSolution;
        UpdateTargetPathPreview();

        // Populate language selector for multi-language templates
        if (_selectedTemplate.AvailableLanguages.Count > 1)
        {
            LanguagePanel.IsVisible = true;
            TemplateLanguageCombo.Items.Clear();
            var selectedIdx = 0;
            for (var i = 0; i < _selectedTemplate.AvailableLanguages.Count; i++)
            {
                var lang = _selectedTemplate.AvailableLanguages[i];
                TemplateLanguageCombo.Items.Add(new ComboBoxItem { Content = lang, Tag = lang });
                if (string.Equals(lang, _selectedLanguage, StringComparison.OrdinalIgnoreCase))
                {
                    selectedIdx = i;
                }
            }

            TemplateLanguageCombo.SelectedIndex = selectedIdx;
        }
        else
        {
            LanguagePanel.IsVisible = false;
        }

        await LoadTemplateOptionsAsync(_selectedTemplate, _selectedLanguage);
        ProjectNameBox.Focus();
    }

    private async void OnTemplateLanguageChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_currentStep != 2 || _selectedTemplate is null)
        {
            return;
        }

        var lang = (TemplateLanguageCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        if (string.IsNullOrWhiteSpace(lang) || string.Equals(lang, _selectedLanguage, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _selectedLanguage = lang;
        await LoadTemplateOptionsAsync(_selectedTemplate, _selectedLanguage);
    }

    private async Task LoadTemplateOptionsAsync(ProjectTemplateInfo template, string? language)
    {
        _optionsCts?.Cancel();
        _optionsCts?.Dispose();
        _optionsCts = new CancellationTokenSource();
        var ct = _optionsCts.Token;

        OptionsLoadingPanel.IsVisible = true;
        NoOptionsText.IsVisible = false;
        OptionsPanel.Children.Clear();
        _optionEditors.Clear();
        OptionsCountText.Text = string.Empty;

        try
        {
            var details = await _templateService.GetTemplateDetailsAsync(
                template.ProviderId,
                template.ShortName,
                language,
                ct);

            _selectedDetails = details;
            if (details?.Template.Description is { Length: > 0 } desc)
            {
                SelectedTemplateSubtext.Text = desc;
            }

            BuildOptionControls(details?.Options ?? []);
        }
        catch (OperationCanceledException)
        {
            // Cancelled due to template/language change or close.
        }
        catch (Exception ex)
        {
            ShowError(Loc.Format("wizard.error.loadOptions", ex.Message));
            NoOptionsText.IsVisible = true;
        }
        finally
        {
            OptionsLoadingPanel.IsVisible = false;
        }
    }

    private void BuildOptionControls(IReadOnlyList<ProjectTemplateOption> options)
    {
        _optionEditors.Clear();
        OptionsPanel.Children.Clear();

        if (options.Count == 0)
        {
            NoOptionsText.IsVisible = true;
            OptionsCountText.Text = "0";
            return;
        }

        NoOptionsText.IsVisible = false;
        OptionsCountText.Text = Loc.Format("wizard.optionsCount", options.Count);

        foreach (var opt in options)
        {
            var flagLabel = opt.ShortName is not null ? $"{opt.ShortName}, {opt.Name}" : opt.Name;
            Control container;
            Func<string?> valueGetter;

            switch (opt.Type)
            {
                case ProjectTemplateOptionType.Bool:
                {
                    var isDefaultTrue = bool.TryParse(opt.DefaultValue, out var d) && d;
                    var cb = new CheckBox
                    {
                        IsChecked = isDefaultTrue,
                        Content = new StackPanel
                        {
                            Spacing = 2,
                            Children =
                            {
                                new StackPanel
                                {
                                    Orientation = Orientation.Horizontal,
                                    Spacing = 6,
                                    Children =
                                    {
                                        new TextBlock { Text = opt.DisplayName, FontSize = 12.5, FontWeight = FontWeight.Medium },
                                        new TextBlock { Text = flagLabel, FontSize = 10.5, Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center }
                                    }
                                },
                                new TextBlock
                                {
                                    Text = opt.Description,
                                    FontSize = 11,
                                    Classes = { "muted" },
                                    TextWrapping = TextWrapping.Wrap,
                                    IsVisible = !string.IsNullOrWhiteSpace(opt.Description)
                                }
                            }
                        }
                    };
                    container = cb;
                    valueGetter = () => (cb.IsChecked == true).ToString().ToLowerInvariant();
                    break;
                }

                case ProjectTemplateOptionType.Choice:
                {
                    var combo = new ComboBox
                    {
                        Classes = { "shadcn" },
                        HorizontalAlignment = HorizontalAlignment.Stretch
                    };

                    var defaultIdx = 0;
                    for (var i = 0; i < opt.Choices.Count; i++)
                    {
                        var choice = opt.Choices[i];
                        var label = string.IsNullOrWhiteSpace(choice.Description)
                            ? choice.Value
                            : $"{choice.Value} — {choice.Description}";
                        combo.Items.Add(new ComboBoxItem { Content = label, Tag = choice.Value });
                        if (string.Equals(choice.Value, opt.DefaultValue, StringComparison.OrdinalIgnoreCase))
                        {
                            defaultIdx = i;
                        }
                    }

                    if (combo.Items.Count > 0)
                    {
                        combo.SelectedIndex = defaultIdx;
                    }

                    container = WrapLabeledOption(opt, flagLabel, combo);
                    valueGetter = () => (combo.SelectedItem as ComboBoxItem)?.Tag as string;
                    break;
                }

                default:
                {
                    var box = new TextBox
                    {
                        Classes = { "shadcn" },
                        Text = opt.DefaultValue ?? string.Empty,
                        Watermark = opt.DefaultValue ?? (opt.Type == ProjectTemplateOptionType.Integer ? "0" : string.Empty)
                    };
                    container = WrapLabeledOption(opt, flagLabel, box);
                    valueGetter = () => box.Text?.Trim();
                    break;
                }
            }

            var border = new Border
            {
                Padding = new Thickness(12, 10),
                CornerRadius = new CornerRadius(6),
                Background = Application.Current?.FindResource("Theme.Background") as IBrush,
                BorderBrush = Application.Current?.FindResource("Theme.Border") as IBrush,
                BorderThickness = new Thickness(1),
                Child = container
            };

            _optionEditors.Add(new OptionEditorEntry(opt, border, valueGetter));
            OptionsPanel.Children.Add(border);
        }

        ApplyOptionFilter();
    }

    private static Control WrapLabeledOption(ProjectTemplateOption opt, string flagLabel, Control input)
    {
        var panel = new StackPanel { Spacing = 5 };
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = opt.DisplayName, FontSize = 12.5, FontWeight = FontWeight.Medium },
                new TextBlock { Text = flagLabel, FontSize = 10.5, Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center }
            }
        });

        if (!string.IsNullOrWhiteSpace(opt.Description))
        {
            panel.Children.Add(new TextBlock
            {
                Text = opt.Description,
                FontSize = 11,
                Classes = { "muted" },
                TextWrapping = TextWrapping.Wrap
            });
        }

        panel.Children.Add(input);
        return panel;
    }

    private void OnOptionFilterChanged(object? sender, TextChangedEventArgs e) => ApplyOptionFilter();

    private void ApplyOptionFilter()
    {
        var query = OptionSearchBox.Text?.Trim() ?? string.Empty;
        var visibleCount = 0;
        foreach (var entry in _optionEditors)
        {
            var visible = query.Length == 0 ||
                          entry.Option.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                          entry.Option.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                          (entry.Option.ShortName?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                          entry.Option.Description.Contains(query, StringComparison.OrdinalIgnoreCase);
            entry.Container.IsVisible = visible;
            if (visible)
            {
                visibleCount++;
            }
        }

        if (_optionEditors.Count > 0)
        {
            OptionsCountText.Text = query.Length == 0
                ? Loc.Format("wizard.optionsCount", _optionEditors.Count)
                : $"{visibleCount} / {_optionEditors.Count}";
        }
    }

    private void OnBackClicked(object? sender, RoutedEventArgs e)
    {
        if (_isCreating)
        {
            return;
        }

        _currentStep = 1;
        ClearError();
        UpdateStepUi();
    }

    private void OnCancelClicked(object? sender, RoutedEventArgs e)
    {
        _loadCts?.Cancel();
        _optionsCts?.Cancel();
        Close();
    }

    private void UpdateStepUi()
    {
        var onStep1 = _currentStep == 1;
        Step1Panel.IsVisible = onStep1;
        Step2Panel.IsVisible = !onStep1;
        BackButton.IsVisible = !onStep1;
        NextButton.IsVisible = onStep1;
        CreateButton.IsVisible = !onStep1;

        var activeBg = Application.Current?.FindResource("Theme.Primary") as IBrush;
        var activeFg = Application.Current?.FindResource("Theme.PrimaryForeground") as IBrush;
        var inactiveBg = Application.Current?.FindResource("Theme.Secondary") as IBrush;
        var inactiveFg = Application.Current?.FindResource("Theme.SecondaryForeground") as IBrush;

        Step1Badge.Background = onStep1 ? activeBg : inactiveBg;
        Step1BadgeText.Foreground = onStep1 ? activeFg : inactiveFg;
        Step2Badge.Background = onStep1 ? inactiveBg : activeBg;
        Step2BadgeText.Foreground = onStep1 ? inactiveFg : activeFg;
    }

    private void OnConfigChanged(object? sender, TextChangedEventArgs e) => UpdateTargetPathPreview();

    private void OnCreateSolutionToggled(object? sender, RoutedEventArgs e)
    {
        SolutionNamePanel.IsVisible = CreateSolutionCheckBox.IsChecked == true;
        UpdateTargetPathPreview();
    }

    private void UpdateTargetPathPreview()
    {
        var name = ProjectNameBox.Text?.Trim();
        var location = ProjectLocationBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(location))
        {
            TargetPathPreviewText.Text = string.Empty;
            return;
        }

        TargetPathPreviewText.Text = Path.Combine(location, name);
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

    private async void OnCreateClicked(object? sender, RoutedEventArgs e)
    {
        if (_isCreating || _selectedTemplate is null)
        {
            return;
        }

        var name = ProjectNameBox.Text?.Trim();
        var location = ProjectLocationBox.Text?.Trim();

        if (string.IsNullOrWhiteSpace(name))
        {
            ShowError(Loc.Get("welcome.error.nameRequired"));
            return;
        }

        if (string.IsNullOrWhiteSpace(location))
        {
            ShowError(Loc.Get("welcome.error.locationRequired"));
            return;
        }

        var targetDir = Path.Combine(location, name);
        var optionValues = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _optionEditors)
        {
            optionValues[entry.Option.Name] = entry.GetValue();
        }

        var request = new ProjectCreationRequest
        {
            ProviderId = _selectedTemplate.ProviderId,
            TemplateShortName = _selectedTemplate.ShortName,
            Name = name,
            OutputDirectory = targetDir,
            Language = _selectedLanguage ?? _selectedTemplate.Language,
            CreateSolution = !_selectedTemplate.IsSolution && CreateSolutionCheckBox.IsChecked == true,
            SolutionName = SolutionNameBox.Text?.Trim(),
            OptionValues = optionValues
        };

        _isCreating = true;
        SetCreatingState(true);
        ClearError();
        StatusText.Text = Loc.Get("wizard.creating");
        StatusText.IsVisible = true;

        try
        {
            var result = await _templateService.CreateAsync(request);
            if (!result.Success)
            {
                ShowError(Loc.Format("welcome.error.createFailed", result.ErrorMessage ?? "Unknown error"));
                return;
            }

            var openedPath = result.OutputPath ?? targetDir;
            await _recentService.AddOrUpdateAsync(openedPath, name);
            CreatedResult = new StartupResult(
                StartupAction.CreateSolution,
                openedPath,
                _selectedDetails?.Template.DisplayName ?? _selectedTemplate.DisplayName);
            Close();
        }
        catch (Exception ex)
        {
            ShowError(Loc.Format("welcome.error.createFailed", ex.Message));
        }
        finally
        {
            _isCreating = false;
            SetCreatingState(false);
            StatusText.IsVisible = false;
        }
    }

    private void SetCreatingState(bool creating)
    {
        CreateButton.IsEnabled = !creating;
        BackButton.IsEnabled = !creating;
        CancelButton.IsEnabled = !creating;
        Step2Panel.IsEnabled = !creating;
    }

    private static string SuggestProjectName(string shortName) => shortName.ToLowerInvariant() switch
    {
        "console" => "ConsoleApp1",
        "classlib" => "ClassLibrary1",
        "webapi" => "WebApi1",
        "webapp" => "WebApp1",
        "mvc" => "MvcApp1",
        "blazor" => "BlazorApp1",
        "sln" => "Solution1",
        _ => "NewProject1"
    };

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }

    private void ClearError()
    {
        ErrorText.Text = string.Empty;
        ErrorText.IsVisible = false;
    }

    private sealed record OptionEditorEntry(
        ProjectTemplateOption Option,
        Control Container,
        Func<string?> GetValue);
}
