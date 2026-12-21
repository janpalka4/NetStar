using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using NetStar.Avalonia.Controls;
using NetStar.Avalonia.Controls.Debug;
using NetStar.Avalonia.Controls.Editor;
using NetStar.Avalonia.Localization;
using NetStar.Core.Caching;
using NetStar.Core.Debug;
using NetStar.Core.Docking;
using NetStar.Core.Editor;
using NetStar.Core.Explorer;
using NetStar.Core.Launch;
using NetStar.Core.Plugins;
using NetStar.Core.Settings;
using NetStar.Core.Workspace;
using NetStar.Sdk;

namespace NetStar.Avalonia.Views;

public partial class MainWindow : Window
{
    private readonly IThemeService? _themeService;
    private readonly UiSettingsService? _uiSettings;
    private readonly RecentSolutionsService? _recentService;
    private readonly DockLayoutService? _dockLayout;
    private readonly LanguageProviderRegistry? _languageProviders;
    private readonly IBackgroundTaskService? _taskService;
    private readonly WorkspaceContext? _workspaceContext;
    private readonly CacheService? _cacheService;
    private readonly LaunchService? _launchService;
    private readonly DebugService? _debugService;
    private readonly ProjectTemplateService? _templateService;
    private readonly IReadOnlyList<ICallHierarchyProvider> _callHierarchyProviders = [];
    private bool _suppressProfileSelection;
    private readonly SolutionExplorerControl _explorerControl = new();
    private readonly EditorHostControl _editorHost = new();
    private readonly TerminalControl _terminalControl = new();
    private readonly DebugCallStackPanel _callStackPanel = new();
    private readonly DebugVariablesPanel _variablesPanel = new();
    private readonly DebugWatchPanel _watchPanel = new();
    private readonly DebugImmediatePanel _immediatePanel = new();
    private readonly DebugBreakpointsPanel _breakpointsPanel = new();
    private readonly DebugModulesPanel _modulesPanel = new();
    private readonly StackTraceExplorerPanel _stackTracePanel = new();
    private readonly CallHierarchyPanel _callHierarchyPanel = new();
    private readonly ErrorListPanel _errorListPanel = new();
    private readonly Dictionary<string, TextDocument> _dockedDocuments = new(StringComparer.OrdinalIgnoreCase);
    private readonly StackPanel _outputLogPanel = new() { Spacing = 4, Margin = new Thickness(0, 0, 0, 12) };
    private ScrollViewer? _outputScrollViewer;
    private readonly TextBlock _emptyEditorText = new()
    {
        FontSize = 13,
        HorizontalAlignment = HorizontalAlignment.Center
    };
    private readonly TextBlock _activePluginsHeaderText = new() { FontSize = 12, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _noActivePluginsText = new() { FontSize = 12 };
    private string? _workspaceStateKey;
    private string? _currentTargetPath;
    private string? _currentTemplateName;

    public MainWindow()
    {
        InitializeComponent();
    }

    public MainWindow(
        IThemeService themeService,
        ExplorerService explorerService,
        UiSettingsService uiSettings,
        RecentSolutionsService recentService,
        DockLayoutService dockLayout,
        StartupResult startupResult,
        IReadOnlyList<LoadedPlugin> loadedPlugins,
        LanguageProviderRegistry? languageProviders = null,
        IBackgroundTaskService? taskService = null,
        WorkspaceContext? workspaceContext = null,
        CacheService? cacheService = null,
        LaunchService? launchService = null,
        DebugService? debugService = null,
        IReadOnlyList<ICallHierarchyProvider>? callHierarchyProviders = null,
        ProjectTemplateService? templateService = null) : this()
    {
        _themeService = themeService;
        _uiSettings = uiSettings;
        _recentService = recentService;
        _dockLayout = dockLayout;
        _languageProviders = languageProviders;
        _taskService = taskService;
        _workspaceContext = workspaceContext;
        _cacheService = cacheService;
        _launchService = launchService;
        _debugService = debugService;
        _templateService = templateService;
        _callHierarchyProviders = callHierarchyProviders ?? [];

        if (_debugService is not null)
        {
            _debugService.StateChanged += OnDebugStateChanged;
            _debugService.OutputReceived += OnLaunchOutputReceived;
            _debugService.ActiveFrameChanged += OnDebugActiveFrameChanged;
            _debugService.Breakpoints.ExceptionFiltersChanged += OnDebugExceptionFiltersChanged;
            _callStackPanel.Initialize(_debugService);
            _variablesPanel.Initialize(_debugService);
            _watchPanel.Initialize(_debugService);
            _immediatePanel.Initialize(_debugService);
            _breakpointsPanel.Initialize(_debugService);
            _modulesPanel.Initialize(_debugService);
            SyncExceptionFilterMenuItems();
        }

        _callStackPanel.NavigateRequested += OnNavigateRequested;
        _callStackPanel.SendToStackTraceExplorerRequested += OnSendToStackTraceExplorerRequested;
        _editorHost.SendExceptionToStackTraceRequested += OnSendToStackTraceExplorerRequested;
        _breakpointsPanel.NavigateRequested += OnNavigateRequested;
        _stackTracePanel.NavigateRequested += OnNavigateRequested;
        _callHierarchyPanel.NavigateRequested += OnNavigateRequested;
        _errorListPanel.NavigateRequested += OnNavigateRequested;
        _terminalControl.FileLinkClicked += OnNavigateRequested;

        if (_launchService is not null)
        {
            _launchService.ProfilesChanged += OnLaunchProfilesChanged;
            _launchService.StateChanged += OnLaunchStateChanged;
            _launchService.OutputReceived += OnLaunchOutputReceived;
        }

        AddHandler(KeyDownEvent, OnMainWindowKeyDown, RoutingStrategies.Tunnel);

        if (_taskService is not null)
        {
            _taskService.TasksChanged += OnBackgroundTasksChanged;
            UpdateBackgroundTaskIndicator(_taskService.ActiveTasks);
        }
        _uiSettings.UiScaleChanged += OnUiScaleChanged;
        Loc.LanguageChanged += OnLanguageChanged;
        ApplyScale(_uiSettings.UiScale);
        ApplyLocalization();

        _explorerControl.Initialize(explorerService, themeService);
        _terminalControl.Initialize(uiSettings, themeService);
        _explorerControl.FileOpened += async (_, node) =>
        {
            var existingDocked = _dockedDocuments.FirstOrDefault(kvp =>
                string.Equals(kvp.Value.FilePath, node.FullPath, StringComparison.OrdinalIgnoreCase));
            if (existingDocked.Key is not null)
            {
                var panelState = _dockLayout?.GetPanel(existingDocked.Key);
                if (panelState is not null)
                {
                    DockHost.ActivateTab(panelState.Zone, existingDocked.Key);
                }

                return;
            }

            try
            {
                await _editorHost.OpenFileAsync(node.FullPath);
            }
            catch (Exception ex)
            {
                StatusBarText.Text = Loc.Format("status.openFileError", ex.Message);
                AppendOutput(Loc.Format("status.openFileError", $"{node.FullPath}: {ex.Message}"));
            }
        };

        var workspaceEmptyState = BuildWorkspacePanel();
        _editorHost.Initialize(themeService, uiSettings, workspaceEmptyState, _languageProviders, _debugService);
        _editorHost.Editor.DiagnosticsChanged += (_, args) => _errorListPanel.UpdateDocumentDiagnostics(args.Document, args.Diagnostics);
        _editorHost.ActivateDocument(null);
        _editorHost.CaretPositionChanged += (_, pos) =>
        {
            var doc = _editorHost.ActiveDocument;
            if (doc is not null)
            {
                StatusBarText.Text = $"{Loc.Format("status.caretPosition", doc.DisplayName, pos.Line, pos.Column, doc.LineCount)}";
            }
        };
        _editorHost.StatusMessage += (_, msg) =>
        {
            StatusBarText.Text = msg;
            AppendOutput(msg);
            if (_launchService is not null &&
                !string.IsNullOrWhiteSpace(_currentTargetPath) &&
                msg.Contains("launchSettings.json", StringComparison.OrdinalIgnoreCase))
            {
                _ = _launchService.RefreshAsync(_currentTargetPath);
            }
        };
        _editorHost.DocumentDockRequested += (_, req) => DockDocument(req.Document, req.Zone);

        DockHost.DynamicPanelClosed += (_, panelId) => CloseDockedDocument(panelId);
        DockHost.ReturnDocumentToEditorRequested += (_, panelId) => ReturnDocumentToEditor(panelId);

        var outputPanel = BuildOutputPanel();
        var propertiesPanel = BuildPropertiesPanel(loadedPlugins);

        DockHost.RegisterPanel(DockLayoutService.ExplorerPanelId, _explorerControl);
        DockHost.RegisterPanel(DockLayoutService.WorkspacePanelId, _editorHost);
        DockHost.RegisterPanel(DockLayoutService.OutputPanelId, outputPanel);
        DockHost.RegisterPanel(DockLayoutService.ErrorListPanelId, _errorListPanel);
        DockHost.RegisterPanel(DockLayoutService.TerminalPanelId, _terminalControl);
        DockHost.RegisterPanel(DockLayoutService.PropertiesPanelId, propertiesPanel);
        DockHost.RegisterPanel(DockLayoutService.DebugCallStackPanelId, _callStackPanel);
        DockHost.RegisterPanel(DockLayoutService.DebugVariablesPanelId, _variablesPanel);
        DockHost.RegisterPanel(DockLayoutService.DebugWatchPanelId, _watchPanel);
        DockHost.RegisterPanel(DockLayoutService.DebugImmediatePanelId, _immediatePanel);
        DockHost.RegisterPanel(DockLayoutService.DebugBreakpointsPanelId, _breakpointsPanel);
        DockHost.RegisterPanel(DockLayoutService.DebugModulesPanelId, _modulesPanel);
        DockHost.RegisterPanel(DockLayoutService.StackTraceExplorerPanelId, _stackTracePanel);
        DockHost.RegisterPanel(DockLayoutService.CallHierarchyPanelId, _callHierarchyPanel);
        EnsureDebugPanels();
        DockHost.Initialize(dockLayout, uiSettings, this);

        AppendOutput(Loc.Format("status.ideReady", loadedPlugins.Count));

        switch (startupResult.Action)
        {
            case StartupAction.OpenSolution:
                _workspaceStateKey = "open";
                _currentTargetPath = startupResult.TargetPath;
                _currentTemplateName = null;
                ApplyWorkspaceStateText();
                StatusBarText.Text = Loc.Format("status.opened", startupResult.TargetPath ?? string.Empty);
                AppendOutput(Loc.Format("status.opened", startupResult.TargetPath ?? string.Empty));
                _ = _explorerControl.LoadRootAsync(startupResult.TargetPath);
                ActivateWorkspaceRoot(startupResult.TargetPath);
                break;

            case StartupAction.CreateSolution:
                _workspaceStateKey = "create";
                _currentTargetPath = startupResult.TargetPath;
                _currentTemplateName = startupResult.TemplateName;
                ApplyWorkspaceStateText();
                StatusBarText.Text = Loc.Format("status.created", startupResult.TargetPath ?? string.Empty);
                AppendOutput(Loc.Format("status.created", $"{startupResult.TemplateName}: {startupResult.TargetPath}"));
                _ = _explorerControl.LoadRootAsync(startupResult.TargetPath);
                ActivateWorkspaceRoot(startupResult.TargetPath);
                break;

            case StartupAction.ContinueWithoutCode:
            default:
                _workspaceStateKey = "none";
                _currentTargetPath = null;
                _currentTemplateName = null;
                ApplyWorkspaceStateText();
                StatusBarText.Text = Loc.Get("status.noCodeMode");
                _ = _explorerControl.LoadRootAsync(null);
                _workspaceContext?.Close();
                break;
        }
    }

    private void ApplyWorkspaceStateText()
    {
        switch (_workspaceStateKey)
        {
            case "open":
                WorkspaceTitleText.Text = _currentTargetPath ?? Loc.Get("workspace.opened");
                break;
            case "create":
                WorkspaceTitleText.Text = _currentTargetPath ?? Loc.Get("workspace.created");
                break;
            default:
                WorkspaceTitleText.Text = Loc.Get("workspace.noSolution");
                break;
        }
    }

    private Control BuildWorkspacePanel()
    {
        var mark = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Opacity = 0.45,
            Child = new TextBlock
            {
                Text = "N",
                FontSize = 16,
                FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        mark.Bind(Border.BorderBrushProperty, mark.GetResourceObservable("Theme.Border"));
        if (mark.Child is TextBlock markText)
        {
            markText.Classes.Add("muted");
        }

        _emptyEditorText.Classes.Add("muted");
        _emptyEditorText.Opacity = 0.65;
        _emptyEditorText.Text = Loc.Get("editor.emptyPlaceholder");

        return new StackPanel
        {
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Children =
            {
                mark,
                _emptyEditorText
            }
        };
    }

    private Control BuildOutputPanel()
    {
        var openExtTermBtn = new Button
        {
            Content = "Open External Terminal",
            Classes = { "ghost" },
            FontSize = 11.5,
            Height = 24,
            Padding = new Thickness(8, 2),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        openExtTermBtn.Click += (_, _) => OpenExternalTerminal();

        var clearBtn = new Button
        {
            Content = "Clear",
            Classes = { "ghost" },
            FontSize = 11.5,
            Height = 24,
            Padding = new Thickness(8, 2),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        clearBtn.Click += (_, _) => _outputLogPanel.Children.Clear();

        var toolbar = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(8, 4),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 6,
                Children = { openExtTermBtn, clearBtn }
            }
        };
        toolbar.Bind(Border.BorderBrushProperty, toolbar.GetResourceObservable("Theme.Border"));

        _outputScrollViewer = new ScrollViewer
        {
            Padding = new Thickness(12, 8, 12, 12),
            Content = _outputLogPanel
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(toolbar, 0);
        Grid.SetRow(_outputScrollViewer, 1);
        root.Children.Add(toolbar);
        root.Children.Add(_outputScrollViewer);
        return root;
    }

    private void OpenExternalTerminal()
    {
        var workDir = !string.IsNullOrWhiteSpace(_currentTargetPath)
            ? (Directory.Exists(_currentTargetPath) ? _currentTargetPath : Path.GetDirectoryName(_currentTargetPath))
            : null;
        if (string.IsNullOrWhiteSpace(workDir) || !Directory.Exists(workDir))
        {
            workDir = Environment.CurrentDirectory;
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe")
                {
                    WorkingDirectory = workDir,
                    UseShellExecute = true
                });
                return;
            }

            if (OperatingSystem.IsMacOS())
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("open")
                {
                    ArgumentList = { "-a", "Terminal", workDir }
                });
                return;
            }

            string[] linuxTerminals = ["x-terminal-emulator", "kitty", "alacritty", "foot", "ghostty", "gnome-terminal", "konsole", "xterm"];
            foreach (var term in linuxTerminals)
            {
                try
                {
                    var psi = new System.Diagnostics.ProcessStartInfo(term)
                    {
                        WorkingDirectory = workDir,
                        UseShellExecute = false
                    };
                    if (term is "gnome-terminal" or "konsole")
                    {
                        psi.ArgumentList.Add($"--working-directory={workDir}");
                    }

                    System.Diagnostics.Process.Start(psi);
                    AppendOutput($"Opened external terminal ({term}) in {workDir}.");
                    return;
                }
                catch
                {
                }
            }

            AppendOutput("No supported external terminal emulator found on PATH.", isError: true);
        }
        catch (Exception ex)
        {
            AppendOutput($"Failed to open external terminal: {ex.Message}", isError: true);
        }
    }

    private Control BuildPropertiesPanel(IReadOnlyList<LoadedPlugin> loadedPlugins)
    {
        var stack = new StackPanel { Spacing = 10, Margin = new Thickness(12) };
        _activePluginsHeaderText.Text = Loc.Get("workspace.activePlugins");
        stack.Children.Add(_activePluginsHeaderText);

        foreach (var plugin in loadedPlugins)
        {
            stack.Children.Add(new Border
            {
                Classes = { "card" },
                Padding = new Thickness(10, 8),
                Child = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = plugin.Manifest.Name, FontSize = 12, FontWeight = FontWeight.Medium },
                        new TextBlock { Text = $"{plugin.Manifest.Id} · v{plugin.Manifest.Version}", FontSize = 11, Classes = { "muted" } }
                    }
                }
            });
        }

        if (loadedPlugins.Count == 0)
        {
            _noActivePluginsText.Classes.Add("muted");
            _noActivePluginsText.Text = Loc.Get("workspace.noActivePlugins");
            stack.Children.Add(_noActivePluginsText);
        }

        return new ScrollViewer { Content = stack };
    }

    private void AppendOutput(string message, bool isError = false)
    {
        var timestamp = DateTime.Now.ToString("HH:mm:ss");
        var block = new SelectableTextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("JetBrains Mono, Cascadia Code, Fira Code, monospace")
        };

        var inlines = block.Inlines ??= new global::Avalonia.Controls.Documents.InlineCollection();

        var tsRun = new global::Avalonia.Controls.Documents.Run($"[{timestamp}] ");
        if (this.TryFindResource("Theme.MutedForeground", ActualThemeVariant, out var mutedRes) && mutedRes is IBrush mutedBrush)
        {
            tsRun.Foreground = mutedBrush;
        }
        inlines.Add(tsRun);

        var defaultFg = isError && this.TryFindResource("Token.Diagnostic.Error", ActualThemeVariant, out var errRes) && errRes is IBrush errBrush
            ? errBrush
            : (this.TryFindResource("Theme.Foreground", ActualThemeVariant, out var fgRes) && fgRes is IBrush fgBrush ? fgBrush : null);

        var segments = NetStar.Core.Terminal.AnsiTextParser.Parse(message);
        foreach (var seg in segments)
        {
            IBrush? segBrush = defaultFg;
            if (!string.IsNullOrEmpty(seg.ForegroundHex) && Color.TryParse(seg.ForegroundHex, out var color))
            {
                segBrush = new SolidColorBrush(color);
            }

            var links = NetStar.Core.Terminal.TerminalLinkDetector.Detect(seg.Text, _currentTargetPath);
            if (links.Count == 0)
            {
                var run = new global::Avalonia.Controls.Documents.Run(seg.Text)
                {
                    Foreground = segBrush,
                    FontWeight = seg.Bold ? FontWeight.SemiBold : FontWeight.Normal,
                    TextDecorations = seg.Underline ? TextDecorations.Underline : null
                };
                inlines.Add(run);
                continue;
            }

            var pos = 0;
            foreach (var link in links)
            {
                if (link.Start > pos)
                {
                    var plain = seg.Text[pos..link.Start];
                    inlines.Add(new global::Avalonia.Controls.Documents.Run(plain)
                    {
                        Foreground = segBrush,
                        FontWeight = seg.Bold ? FontWeight.SemiBold : FontWeight.Normal
                    });
                }

                var linkText = seg.Text.Substring(link.Start, link.Length);
                var linkBtn = new Button
                {
                    Content = new TextBlock
                    {
                        Text = linkText,
                        FontSize = 12,
                        TextDecorations = TextDecorations.Underline
                    },
                    Padding = new Thickness(0),
                    Margin = new Thickness(0),
                    BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent,
                    Cursor = new Cursor(StandardCursorType.Hand),
                    VerticalAlignment = VerticalAlignment.Bottom
                };
                linkBtn.Bind(Button.ForegroundProperty, linkBtn.GetResourceObservable("Token.Syntax.Type"));
                if (link.Kind == NetStar.Core.Terminal.TerminalLinkKind.Url)
                {
                    var url = link.Target;
                    linkBtn.Click += (_, _) =>
                    {
                        try
                        {
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url)
                            {
                                UseShellExecute = true
                            });
                        }
                        catch (Exception ex)
                        {
                            AppendOutput($"Failed to open URL '{url}': {ex.Message}", isError: true);
                        }
                    };
                }
                else
                {
                    var file = link.Target;
                    var line = link.Line;
                    var col = link.Column;
                    linkBtn.Click += (_, _) => OnNavigateRequested(this, (file, line, col));
                }

                inlines.Add(new global::Avalonia.Controls.Documents.InlineUIContainer(linkBtn));
                pos = link.Start + link.Length;
            }

            if (pos < seg.Text.Length)
            {
                inlines.Add(new global::Avalonia.Controls.Documents.Run(seg.Text[pos..])
                {
                    Foreground = segBrush,
                    FontWeight = seg.Bold ? FontWeight.SemiBold : FontWeight.Normal
                });
            }
        }

        _outputLogPanel.Children.Add(block);
        Dispatcher.UIThread.Post(() => _outputScrollViewer?.ScrollToEnd(), DispatcherPriority.Loaded);
    }

    private async void OnNewProjectClicked(object? sender, RoutedEventArgs e)
    {
        if (_templateService is null || _recentService is null)
        {
            return;
        }

        var wizard = new NewProjectWizardWindow(_templateService, _recentService, _uiSettings);
        await wizard.ShowDialog(this);
        if (wizard.CreatedResult is null || string.IsNullOrWhiteSpace(wizard.CreatedResult.TargetPath))
        {
            return;
        }

        var targetPath = wizard.CreatedResult.TargetPath;
        _workspaceStateKey = "create";
        _currentTargetPath = targetPath;
        _currentTemplateName = wizard.CreatedResult.TemplateName;
        ApplyWorkspaceStateText();
        StatusBarText.Text = Loc.Format("status.created", targetPath);
        AppendOutput(Loc.Format("status.created", $"{wizard.CreatedResult.TemplateName}: {targetPath}"));
        await _explorerControl.LoadRootAsync(targetPath);
        ActivateWorkspaceRoot(targetPath);
    }

    private async void OnOpenFolderClicked(object? sender, RoutedEventArgs e)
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

        if (_recentService is not null)
        {
            await _recentService.AddOrUpdateAsync(selected);
        }

        _workspaceStateKey = "open";
        _currentTargetPath = selected;
        _currentTemplateName = null;
        ApplyWorkspaceStateText();
        StatusBarText.Text = Loc.Format("status.opened", selected);
        AppendOutput(Loc.Format("status.opened", selected));
        await _explorerControl.LoadRootAsync(selected);
        ActivateWorkspaceRoot(selected);
    }

    private async void OnCloseFolderClicked(object? sender, RoutedEventArgs e)
    {
        _workspaceStateKey = "none";
        _currentTargetPath = null;
        _currentTemplateName = null;
        ApplyWorkspaceStateText();
        StatusBarText.Text = Loc.Get("status.noCodeMode");
        AppendOutput(Loc.Get("status.folderClosed"));
        await _explorerControl.LoadRootAsync(null);
        _workspaceContext?.Close();
    }

    private void ActivateWorkspaceRoot(string? rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            _workspaceContext?.Close();
            _debugService?.SetWorkspaceRoot(null);
            if (_launchService is not null)
            {
                _ = _launchService.RefreshAsync(null);
            }

            UpdateLaunchToolbar();
            return;
        }
        _debugService?.SetWorkspaceRoot(rootPath);

        _cacheService?.SetSolutionRoot(rootPath);
        _workspaceContext?.Open(rootPath);
        _terminalControl.SetWorkingDirectory(rootPath);
        if (_launchService is not null)
        {
            _ = _launchService.RefreshAsync(rootPath);
        }
    }

    private void OnLaunchProfilesChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(UpdateLaunchToolbar);
    }

    private void OnLaunchStateChanged(object? sender, LaunchState state)
    {
        Dispatcher.UIThread.Post(() =>
        {
            UpdateLaunchToolbar();
            StatusBarText.Text = state switch
            {
                LaunchState.Building => Loc.Get("status.building"),
                LaunchState.Running => Loc.Format("status.running", _launchService?.SelectedProfile?.DisplayName ?? string.Empty),
                _ => Loc.Get("common.ready")
            };
        });
    }

    private void OnLaunchOutputReceived(object? sender, LaunchOutputLine line)
    {
        Dispatcher.UIThread.Post(() => AppendOutput(line.Text, line.IsError));
    }

    private void UpdateLaunchToolbar()
    {
        if (_launchService is null)
        {
            LaunchToolbar.IsVisible = false;
            return;
        }

        var profiles = _launchService.Profiles;
        var selected = _launchService.SelectedProfile;
        var state = _launchService.State;

        _suppressProfileSelection = true;
        try
        {
            LaunchProfileComboBox.Items.Clear();
            ComboBoxItem? selectedItem = null;
            foreach (var profile in profiles)
            {
                var item = new ComboBoxItem
                {
                    Content = profile.DisplayName,
                    Tag = profile.Id
                };
                if (!string.IsNullOrWhiteSpace(profile.SourceFilePath))
                {
                    ToolTip.SetTip(item, profile.ApplicationUrls.Count > 0
                        ? $"{profile.CommandName} · {string.Join(", ", profile.ApplicationUrls)}\n{profile.SourceFilePath}"
                        : $"{profile.CommandName}\n{profile.SourceFilePath}");
                }
                else
                {
                    ToolTip.SetTip(item, $"{profile.CommandName} · {profile.ProjectPath}");
                }

                LaunchProfileComboBox.Items.Add(item);
                if (selected is not null && string.Equals(profile.Id, selected.Id, StringComparison.OrdinalIgnoreCase))
                {
                    selectedItem = item;
                }
            }

            LaunchProfileComboBox.SelectedItem = selectedItem;
            LaunchProfileComboBox.IsEnabled = profiles.Count > 0 && state == LaunchState.Idle;
            if (profiles.Count == 0)
            {
                LaunchProfileComboBox.PlaceholderText = Loc.Get("launch.noProfiles");
            }
        }
        finally
        {
            _suppressProfileSelection = false;
        }

        BuildButton.IsEnabled = _launchService.CanBuild;
        RunButton.IsEnabled = _launchService.CanRun;
        UpdateActionButtonsVisibility();
        StopButton.IsVisible = _launchService.CanStop;
        StopButton.IsEnabled = _launchService.CanStop;
        RefreshProfilesButton.IsEnabled = !string.IsNullOrWhiteSpace(_currentTargetPath) && state == LaunchState.Idle;

        MenuBuildSolution.IsEnabled = _launchService.CanBuild;
        MenuBuildRun.IsEnabled = _launchService.CanRun;
        MenuBuildStop.IsEnabled = _launchService.CanStop;
        MenuBuildRefreshProfiles.IsEnabled = !string.IsNullOrWhiteSpace(_currentTargetPath) && state == LaunchState.Idle;
    }

    private void OnLaunchProfileSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressProfileSelection || _launchService is null)
        {
            return;
        }

        if (LaunchProfileComboBox.SelectedItem is ComboBoxItem { Tag: string profileId })
        {
            _launchService.SelectProfile(profileId);
        }
    }

    private async void OnBuildClicked(object? sender, RoutedEventArgs e)
    {
        if (_launchService is null || !_launchService.CanBuild)
        {
            return;
        }

        await _editorHost.SaveAllDirtyDocumentsAsync();
        ShowOutputPanel();
        AppendOutput(Loc.Get("status.building"));
        var ok = await _launchService.BuildAsync();
        var msg = ok ? Loc.Get("status.buildSucceeded") : Loc.Get("status.buildFailed");
        AppendOutput(msg, isError: !ok);
        StatusBarText.Text = msg;
    }

    private async void OnRunClicked(object? sender, RoutedEventArgs e)
    {
        if (_launchService is null || !_launchService.CanRun)
        {
            return;
        }

        await _editorHost.SaveAllDirtyDocumentsAsync();
        var profileName = _launchService.SelectedProfile?.DisplayName ?? string.Empty;
        ShowOutputPanel();
        AppendOutput(Loc.Format("status.buildAndRun", profileName));
        var ok = await _launchService.BuildAndRunAsync();
        var msg = ok
            ? Loc.Format("status.runCompleted", profileName)
            : Loc.Format("status.runStoppedOrFailed", profileName);
        AppendOutput(msg, isError: !ok);
        StatusBarText.Text = msg;
    }

    private async void OnStopClicked(object? sender, RoutedEventArgs e)
    {
        if (_launchService is null || !_launchService.CanStop)
        {
            return;
        }

        await _launchService.StopAsync();
        AppendOutput(Loc.Get("status.processStopped"));
    }

    private async void OnRefreshLaunchProfilesClicked(object? sender, RoutedEventArgs e)
    {
        if (_launchService is null || string.IsNullOrWhiteSpace(_currentTargetPath))
        {
            return;
        }

        await _launchService.RefreshAsync(_currentTargetPath);
        AppendOutput(Loc.Format("status.profilesRefreshed", _launchService.Profiles.Count));
    }

    private void ShowOutputPanel()
    {
        var outputState = _dockLayout?.GetPanel(DockLayoutService.OutputPanelId);
        if (outputState is not null)
        {
            if (!outputState.IsVisible)
            {
                _dockLayout?.SetPanelVisible(DockLayoutService.OutputPanelId, true);
            }

            DockHost.ActivateTab(outputState.Zone, DockLayoutService.OutputPanelId);
        }
    }

    private void OnMainWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && e.KeyModifiers == (KeyModifiers.Alt | KeyModifiers.Shift))
        {
            e.Handled = true;
            OnFormatDocumentClicked(sender, e);
            return;
        }

        if (_launchService is null)
        {
            return;
        }

        if (e.Key == Key.B && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            e.Handled = true;
            OnBuildClicked(sender, e);
        }
        else if (e.Key == Key.F5 && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            OnDebugStartClicked(sender, e);
        }
        else if (e.Key == Key.F5 && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            OnRunClicked(sender, e);
        }
        else if (e.Key == Key.F5 && e.KeyModifiers == KeyModifiers.Shift)
        {
            e.Handled = true;
            if (_debugService?.CanStop == true)
            {
                OnDebugStopClicked(sender, e);
            }
            else
            {
                OnStopClicked(sender, e);
            }
        }
        else if (e.Key == Key.F5 && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            e.Handled = true;
            OnDebugRestartClicked(sender, e);
        }
        else if (e.Key == Key.F9 && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            OnDebugToggleBreakpointClicked(sender, e);
        }
        else if (e.Key == Key.F9 && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            e.Handled = true;
            OnDebugClearBreakpointsClicked(sender, e);
        }
        else if (e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            OnDebugStepOverClicked(sender, e);
        }
        else if (e.Key == Key.F11 && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            OnDebugStepIntoClicked(sender, e);
        }
        else if (e.Key == Key.F11 && e.KeyModifiers == KeyModifiers.Shift)
        {
            e.Handled = true;
            OnDebugStepOutClicked(sender, e);
        }
        else if (e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            OnDebugRunToCursorClicked(sender, e);
        }
        else if (e.Key == Key.P && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Alt))
        {
            e.Handled = true;
            OnDebugAttachClicked(sender, e);
        }
        else if (e.Key == Key.OemTilde && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            OnToggleTerminalClicked(sender, e);
        }
    }

    private void EnsureDebugPanels()
    {
        if (_dockLayout is null)
        {
            return;
        }

        _dockLayout.EnsurePanel(DockLayoutService.DebugCallStackPanelId, Loc.Get("debug.callStack"), DockZone.Bottom, defaultVisible: false);
        _dockLayout.EnsurePanel(DockLayoutService.DebugVariablesPanelId, Loc.Get("debug.variables"), DockZone.Bottom, defaultVisible: false);
        _dockLayout.EnsurePanel(DockLayoutService.DebugWatchPanelId, Loc.Get("debug.watch"), DockZone.Bottom, defaultVisible: false);
        _dockLayout.EnsurePanel(DockLayoutService.DebugImmediatePanelId, Loc.Get("debug.immediate"), DockZone.Bottom, defaultVisible: false);
        _dockLayout.EnsurePanel(DockLayoutService.DebugBreakpointsPanelId, Loc.Get("debug.breakpoints"), DockZone.Bottom, defaultVisible: false);
        _dockLayout.EnsurePanel(DockLayoutService.DebugModulesPanelId, Loc.Get("debug.modules"), DockZone.Bottom, defaultVisible: false);
        _dockLayout.EnsurePanel(DockLayoutService.StackTraceExplorerPanelId, Loc.Get("debug.stackTraceExplorer"), DockZone.Bottom, defaultVisible: false);
        _dockLayout.EnsurePanel(DockLayoutService.CallHierarchyPanelId, Loc.Get("callHierarchy.title"), DockZone.Right, defaultVisible: false);
    }

    private void UpdateActionButtonsVisibility()
    {
        var launchRunning = _launchService?.State == LaunchState.Running;
        var debugActive = _debugService is not null && _debugService.State != DebugSessionState.Idle;
        var showStartButtons = !launchRunning && !debugActive;

        BuildButton.IsVisible = showStartButtons;
        RunButton.IsVisible = showStartButtons;
        DebugButton.IsVisible = showStartButtons;
    }

    private void OnDebugStateChanged(object? sender, DebugSessionState state) =>
        Dispatcher.UIThread.Post(() =>
        {
            var active = state != DebugSessionState.Idle;
            DebugActiveToolbar.IsVisible = active;
            UpdateActionButtonsVisibility();
            var paused = state == DebugSessionState.Paused;
            DebugContinueIcon.IsVisible = paused;
            DebugPauseIcon.IsVisible = !paused;
            ToolTip.SetTip(DebugPauseContinueButton, paused
                ? $"{Loc.Get("debug.continue")} (F5)"
                : Loc.Get("debug.pause"));

            if (state == DebugSessionState.Paused)
            {
                ShowPanel(DockLayoutService.DebugCallStackPanelId);
            }

            StatusBarText.Text = state switch
            {
                DebugSessionState.Starting => Loc.Get("debug.state.starting"),
                DebugSessionState.Running => Loc.Get("debug.state.running"),
                DebugSessionState.Paused => Loc.Get("debug.state.paused"),
                DebugSessionState.Stopping => Loc.Get("debug.state.stopping"),
                _ => Loc.Get("common.ready")
            };
        });

    private void OnDebugActiveFrameChanged(object? sender, DebugStackFrame? frame)
    {
        if (frame is not null && !string.IsNullOrWhiteSpace(frame.FilePath) && frame.Line is > 0)
        {
            Dispatcher.UIThread.Post(() => OnNavigateRequested(this, (frame.FilePath, frame.Line.Value, frame.Column ?? 1)));
        }
    }

    private async void OnNavigateRequested(object? sender, (string FilePath, int Line, int Column) target)
    {
        try
        {
            if (File.Exists(target.FilePath))
            {
                await _editorHost.OpenFileAsync(target.FilePath);
                _editorHost.Editor.GoToLine(target.Line, target.Column);
            }
            else
            {
                StatusBarText.Text = $"File not found: {target.FilePath}";
            }
        }
        catch (Exception ex)
        {
            StatusBarText.Text = Loc.Format("status.openFileError", ex.Message);
        }
    }

    private void ShowPanel(string panelId)
    {
        var state = _dockLayout?.GetPanel(panelId);
        if (state is null)
        {
            return;
        }

        if (!state.IsVisible)
        {
            _dockLayout?.SetPanelVisible(panelId, true);
        }

        DockHost.ActivateTab(state.Zone, panelId);
    }

    private async void OnDebugStartClicked(object? sender, RoutedEventArgs e)
    {
        if (_debugService is null)
        {
            return;
        }

        if (_debugService.State == DebugSessionState.Paused)
        {
            await _debugService.ContinueAsync();
            return;
        }

        await _editorHost.SaveAllDirtyDocumentsAsync();
        ShowOutputPanel();
        var ok = await _debugService.StartDebuggingAsync();
        if (!ok)
        {
            AppendOutput(Loc.Get("debug.noAdapter"), isError: true);
        }
    }

    private async void OnDebugPauseOrContinueClicked(object? sender, RoutedEventArgs e)
    {
        if (_debugService is null)
        {
            return;
        }

        if (_debugService.State == DebugSessionState.Paused)
        {
            await _debugService.ContinueAsync();
        }
        else if (_debugService.State == DebugSessionState.Running)
        {
            await _debugService.PauseAsync();
        }
    }

    private async void OnDebugPauseClicked(object? sender, RoutedEventArgs e)
    {
        if (_debugService is not null)
        {
            await _debugService.PauseAsync();
        }
    }

    private async void OnDebugStopClicked(object? sender, RoutedEventArgs e)
    {
        if (_debugService is not null)
        {
            await _debugService.StopAsync();
        }
    }

    private async void OnDebugRestartClicked(object? sender, RoutedEventArgs e)
    {
        if (_debugService is not null)
        {
            await _debugService.RestartAsync();
        }
    }

    private async void OnDebugStepOverClicked(object? sender, RoutedEventArgs e)
    {
        if (_debugService is not null)
        {
            await _debugService.StepOverAsync();
        }
    }

    private async void OnDebugStepIntoClicked(object? sender, RoutedEventArgs e)
    {
        if (_debugService is not null)
        {
            await _debugService.StepIntoAsync();
        }
    }

    private async void OnDebugStepOutClicked(object? sender, RoutedEventArgs e)
    {
        if (_debugService is not null)
        {
            await _debugService.StepOutAsync();
        }
    }

    private bool _suppressExceptionFilterMenuSync;

    private void OnDebugExceptionFiltersChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(SyncExceptionFilterMenuItems);

    private void SyncExceptionFilterMenuItems()
    {
        if (_debugService is null)
        {
            return;
        }

        _suppressExceptionFilterMenuSync = true;
        try
        {
            var filters = _debugService.Breakpoints.EnabledExceptionFilters;
            MenuDebugBreakAllExceptions.IsChecked = filters.Contains("all", StringComparer.OrdinalIgnoreCase);
            MenuDebugBreakUserUnhandled.IsChecked = filters.Contains("user-unhandled", StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            _suppressExceptionFilterMenuSync = false;
        }
    }

    private void OnDebugBreakAllExceptionsClicked(object? sender, RoutedEventArgs e)
    {
        if (_suppressExceptionFilterMenuSync || _debugService is null)
        {
            return;
        }

        _debugService.Breakpoints.SetExceptionFilterEnabled("all", MenuDebugBreakAllExceptions.IsChecked);
    }

    private void OnDebugBreakUserUnhandledClicked(object? sender, RoutedEventArgs e)
    {
        if (_suppressExceptionFilterMenuSync || _debugService is null)
        {
            return;
        }

        _debugService.Breakpoints.SetExceptionFilterEnabled("user-unhandled", MenuDebugBreakUserUnhandled.IsChecked);
    }

    private void OnDebugToggleBreakpointClicked(object? sender, RoutedEventArgs e)
    {
        var doc = _editorHost.ActiveDocument;
        if (_debugService is null || doc is null || string.IsNullOrWhiteSpace(doc.FilePath))
        {
            return;
        }

        var (lineIndex, _) = doc.GetPosition(_editorHost.Editor.CaretOffset);
        _debugService.Breakpoints.ToggleBreakpoint(doc.FilePath, lineIndex + 1);
    }

    private void OnDebugClearBreakpointsClicked(object? sender, RoutedEventArgs e) =>
        _debugService?.Breakpoints.ClearAllBreakpoints();

    private void OnToggleCallStackClicked(object? sender, RoutedEventArgs e) =>
        ShowPanel(DockLayoutService.DebugCallStackPanelId);

    private void OnToggleVariablesClicked(object? sender, RoutedEventArgs e) =>
        ShowPanel(DockLayoutService.DebugVariablesPanelId);

    private void OnToggleWatchClicked(object? sender, RoutedEventArgs e) =>
        ShowPanel(DockLayoutService.DebugWatchPanelId);

    private void OnToggleImmediateClicked(object? sender, RoutedEventArgs e) =>
        ShowPanel(DockLayoutService.DebugImmediatePanelId);

    private void OnToggleBreakpointsClicked(object? sender, RoutedEventArgs e) =>
        ShowPanel(DockLayoutService.DebugBreakpointsPanelId);

    private void OnToggleModulesClicked(object? sender, RoutedEventArgs e) =>
        ShowPanel(DockLayoutService.DebugModulesPanelId);

    private async void OnDebugRunToCursorClicked(object? sender, RoutedEventArgs e)
    {
        var doc = _editorHost.ActiveDocument;
        if (_debugService is null || doc is null || string.IsNullOrWhiteSpace(doc.FilePath))
        {
            return;
        }

        var (lineIndex, _) = doc.GetPosition(_editorHost.Editor.CaretOffset);
        await _debugService.RunToCursorAsync(doc.FilePath, lineIndex + 1);
    }

    private async void OnDebugAttachClicked(object? sender, RoutedEventArgs e)
    {
        if (_debugService is null)
        {
            return;
        }

        var dialog = new AttachProcessWindow(_debugService);
        var pid = await dialog.ShowDialog<int?>(this);
        if (pid.HasValue)
        {
            ShowOutputPanel();
            var ok = await _debugService.AttachAsync(pid.Value);
            if (!ok)
            {
                AppendOutput($"Failed to attach to PID {pid.Value}.", isError: true);
            }
        }
    }

    private async void OnToggleStackTraceClicked(object? sender, RoutedEventArgs e)
    {
        ShowPanel(DockLayoutService.StackTraceExplorerPanelId);
        if (!_stackTracePanel.HasStackTrace)
        {
            await _stackTracePanel.TryLoadFromClipboardAsync();
        }
    }

    private void OnSendToStackTraceExplorerRequested(object? sender, string stackTraceText)
    {
        _stackTracePanel.LoadStackTrace(stackTraceText);
        ShowPanel(DockLayoutService.StackTraceExplorerPanelId);
    }

    private async void OnShowCallHierarchyClicked(object? sender, RoutedEventArgs e)
    {
        var doc = _editorHost.ActiveDocument;
        if (doc is null || _callHierarchyProviders.Count == 0)
        {
            ShowPanel(DockLayoutService.CallHierarchyPanelId);
            return;
        }

        var provider = _callHierarchyProviders[0];
        var item = await provider.PrepareAsync(doc, _editorHost.Editor.CaretOffset);
        ShowPanel(DockLayoutService.CallHierarchyPanelId);
        if (item is not null)
        {
            await _callHierarchyPanel.ShowAsync(provider, item);
        }
        else
        {
            StatusBarText.Text = Loc.Get("callHierarchy.empty");
        }
    }

    private void OnBackgroundTasksChanged(object? sender, IReadOnlyList<BackgroundTaskInfo> tasks)
    {
        Dispatcher.UIThread.Post(() => UpdateBackgroundTaskIndicator(tasks));
    }

    private void UpdateBackgroundTaskIndicator(IReadOnlyList<BackgroundTaskInfo> tasks)
    {
        if (tasks.Count == 0)
        {
            BackgroundTaskPanel.IsVisible = false;
            return;
        }

        var primary = tasks[0];
        var label = string.IsNullOrWhiteSpace(primary.Detail)
            ? primary.Title
            : $"{primary.Title} · {primary.Detail}";
        if (tasks.Count > 1)
        {
            label = $"{label} (+{tasks.Count - 1})";
        }

        BackgroundTaskText.Text = label;

        if (primary.Total is > 0 && primary.Completed is >= 0)
        {
            BackgroundTaskProgress.IsIndeterminate = false;
            BackgroundTaskProgress.Value = Math.Clamp(100.0 * primary.Completed.Value / primary.Total.Value, 0, 100);
        }
        else
        {
            BackgroundTaskProgress.IsIndeterminate = true;
        }

        BackgroundTaskPanel.IsVisible = true;
    }

    private void DockDocument(TextDocument document, DockZone zone)
    {
        if (_themeService is null || _uiSettings is null || _dockLayout is null)
        {
            return;
        }

        _editorHost.DetachDocument(document);

        var panelId = $"{DockLayoutService.DocumentPanelPrefix}{document.Id}";
        if (!_dockedDocuments.ContainsKey(panelId))
        {
            var dockedEditor = new EditorHostControl { ShowTabBar = false };
            dockedEditor.Initialize(_themeService, _uiSettings, languageProviders: _languageProviders);
            dockedEditor.OpenDocument(document);
            dockedEditor.CaretPositionChanged += (_, pos) =>
            {
                StatusBarText.Text = Loc.Format("status.caretPosition", document.DisplayName, pos.Line, pos.Column, document.LineCount);
            };
            dockedEditor.StatusMessage += (_, msg) =>
            {
                StatusBarText.Text = msg;
                AppendOutput(msg);
            };

            _dockedDocuments[panelId] = document;
            DockHost.RegisterPanel(panelId, dockedEditor);
        }

        _dockLayout.AddOrMovePanel(panelId, document.DisplayName, zone, persist: false);
        DockHost.ActivateTab(zone, panelId);
        AppendOutput(Loc.Format("status.docDocked", document.DisplayName, zone));
    }

    private void ReturnDocumentToEditor(string panelId)
    {
        if (!_dockedDocuments.TryGetValue(panelId, out var document))
        {
            return;
        }

        _dockedDocuments.Remove(panelId);
        DockHost.UnregisterPanel(panelId);
        _dockLayout?.RemovePanel(panelId, persist: false);
        _editorHost.OpenDocument(document);
        AppendOutput(Loc.Format("status.docReturned", document.DisplayName));
    }

    private void CloseDockedDocument(string panelId)
    {
        if (!_dockedDocuments.Remove(panelId, out var document))
        {
            return;
        }

        DockHost.UnregisterPanel(panelId);
        _dockLayout?.RemovePanel(panelId, persist: false);
        AppendOutput(Loc.Format("status.docClosed", document.DisplayName));
    }

    private void OnExitClicked(object? sender, RoutedEventArgs e) => Close();

    private void OnToggleExplorerClicked(object? sender, RoutedEventArgs e) =>
        TogglePanel(DockLayoutService.ExplorerPanelId);

    private void OnToggleOutputClicked(object? sender, RoutedEventArgs e) =>
        TogglePanel(DockLayoutService.OutputPanelId);

    private void OnToggleErrorsClicked(object? sender, RoutedEventArgs e) =>
        TogglePanel(DockLayoutService.ErrorListPanelId);

    private void OnToggleTerminalClicked(object? sender, RoutedEventArgs e)
    {
        var panel = _dockLayout?.GetPanel(DockLayoutService.TerminalPanelId);
        if (panel is null)
        {
            return;
        }

        if (!panel.IsVisible)
        {
            _dockLayout?.SetPanelVisible(DockLayoutService.TerminalPanelId, true);
            DockHost.ActivateTab(panel.Zone, DockLayoutService.TerminalPanelId);
            _terminalControl.EnsureStarted(_currentTargetPath);
            _terminalControl.FocusInput();
        }
        else
        {
            _dockLayout?.SetPanelVisible(DockLayoutService.TerminalPanelId, false);
        }
    }

    private void OnTogglePropertiesClicked(object? sender, RoutedEventArgs e) =>
        TogglePanel(DockLayoutService.PropertiesPanelId);

    private void TogglePanel(string panelId)
    {
        var panel = _dockLayout?.GetPanel(panelId);
        if (panel is not null)
        {
            _dockLayout?.SetPanelVisible(panelId, !panel.IsVisible);
        }
    }

    private async void OnFormatDocumentClicked(object? sender, RoutedEventArgs e)
    {
        var doc = _editorHost.ActiveDocument;
        if (doc is null || _languageProviders is null)
        {
            return;
        }

        var provider = _languageProviders.GetForDocument(doc)
                       ?? _languageProviders.GetByLanguageId(doc.LanguageId);
        var formatter = provider?.FormattingProvider;
        if (formatter is null)
        {
            StatusBarText.Text = Loc.Format("status.noFormatter", doc.LanguageId);
            return;
        }

        var insertSpaces = _uiSettings?.InsertSpaces ?? UiSettingsService.DefaultInsertSpaces;
        var formatted = await formatter.FormatDocumentAsync(doc, new FormattingOptions(TabSize: 4, InsertSpaces: insertSpaces));
        if (formatted is null || string.Equals(formatted, doc.GetText(), StringComparison.Ordinal))
        {
            return;
        }

        doc.Replace(0, doc.Length, formatted);
        StatusBarText.Text = Loc.Format("status.formatted", doc.DisplayName);
    }

    private void OnResetLayoutClicked(object? sender, RoutedEventArgs e)
    {
        _dockLayout?.ResetToDefault();
        AppendOutput(Loc.Get("status.layoutReset"));
    }

    private async void OnPreferencesClicked(object? sender, RoutedEventArgs e)
    {
        if (_themeService is null || _uiSettings is null)
        {
            return;
        }

        var preferences = new PreferencesWindow(_themeService, _uiSettings);
        await preferences.ShowDialog(this);
    }

    private void ApplyLocalization()
    {
        MenuFile.Header = Loc.Get("menu.file");
        MenuFileNewProject.Header = Loc.Get("menu.file.newProject");
        MenuFileOpenFolder.Header = Loc.Get("menu.file.openFolder");
        MenuFileCloseFolder.Header = Loc.Get("menu.file.closeFolder");
        MenuFileExit.Header = Loc.Get("menu.file.exit");

        MenuEdit.Header = Loc.Get("menu.edit");
        MenuEditUndo.Header = Loc.Get("menu.edit.undo");
        MenuEditRedo.Header = Loc.Get("menu.edit.redo");
        MenuEditCut.Header = Loc.Get("menu.edit.cut");
        MenuEditCopy.Header = Loc.Get("menu.edit.copy");
        MenuEditPaste.Header = Loc.Get("menu.edit.paste");
        MenuEditFormatDocument.Header = Loc.Get("menu.edit.formatDocument");

        MenuView.Header = Loc.Get("menu.view");
        MenuViewExplorer.Header = Loc.Get("menu.view.explorer");
        MenuViewOutput.Header = Loc.Get("menu.view.output");
        MenuViewErrors.Header = Loc.Get("menu.view.errors");
        MenuViewTerminal.Header = Loc.Get("menu.view.terminal");
        MenuViewProperties.Header = Loc.Get("menu.view.properties");
        MenuViewResetLayout.Header = Loc.Get("menu.view.resetLayout");

        MenuEditor.Header = Loc.Get("menu.editor");
        MenuEditorPreferences.Header = Loc.Get("menu.editor.preferences");

        MenuBuild.Header = Loc.Get("menu.build");
        MenuBuildSolution.Header = Loc.Get("menu.build.solution");
        MenuBuildRun.Header = Loc.Get("menu.build.run");
        MenuBuildStop.Header = Loc.Get("menu.build.stop");
        MenuBuildRefreshProfiles.Header = Loc.Get("menu.build.refreshProfiles");

        BuildButtonText.Text = Loc.Get("launch.build");
        RunButtonText.Text = Loc.Get("launch.run");
        StopButtonText.Text = Loc.Get("launch.stop");
        ToolTip.SetTip(BuildButton, Loc.Get("launch.buildTip"));
        ToolTip.SetTip(RunButton, Loc.Get("launch.runTip"));
        ToolTip.SetTip(StopButton, Loc.Get("launch.stopTip"));
        ToolTip.SetTip(RefreshProfilesButton, Loc.Get("launch.refreshTip"));
        UpdateLaunchToolbar();

        _emptyEditorText.Text = Loc.Get("editor.emptyPlaceholder");
        _activePluginsHeaderText.Text = Loc.Get("workspace.activePlugins");
        _noActivePluginsText.Text = Loc.Get("workspace.noActivePlugins");
        if (_workspaceStateKey is not null)
        {
            ApplyWorkspaceStateText();
        }
        else
        {
            WorkspaceTitleText.Text = Loc.Get("workspace.noSolution");
            StatusBarText.Text = Loc.Get("common.ready");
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
        if (_launchService is not null)
        {
            _launchService.ProfilesChanged -= OnLaunchProfilesChanged;
            _launchService.StateChanged -= OnLaunchStateChanged;
            _launchService.OutputReceived -= OnLaunchOutputReceived;
            _ = _launchService.StopAsync();
        }

        DockHost.CloseFloatingWindows();
        _terminalControl.Dispose();
        if (_uiSettings is not null)
        {
            _uiSettings.UiScaleChanged -= OnUiScaleChanged;
        }

        base.OnClosed(e);
    }
}
