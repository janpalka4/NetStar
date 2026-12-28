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
using NetStar.Avalonia.Controls.Sql;
using NetStar.Avalonia.Localization;
using NetStar.Avalonia.UI;
using NetStar.Core;
using NetStar.Core.Caching;
using NetStar.Core.Debug;
using NetStar.Core.Docking;
using NetStar.Core.Editor;
using NetStar.Core.Explorer;
using NetStar.Core.Launch;
using NetStar.Core.Plugins;
using NetStar.Core.Search;
using NetStar.Core.Settings;
using NetStar.Core.Sql;
using NetStar.Core.UI;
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
    private readonly DatabaseConnectionService? _databaseService;
    private readonly ProjectTemplateService? _templateService;
    private readonly PluginUiService? _pluginUiService;
    private readonly Dictionary<string, PluginUiHostPanel> _pluginPanels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (MenuItem Parent, MenuItem Item)> _pluginMenuItems = new(StringComparer.OrdinalIgnoreCase);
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
    private readonly TestExplorerPanel _testExplorerPanel = new();
    private readonly NuGetManagerPanel _nuGetPanel = new();
    private readonly KeybindingService _keybindings = new();
    private readonly SqlExplorerPanel _sqlExplorerPanel = new();
    private readonly SqlResultsGridControl _sqlResultsPanel = new();
    private readonly SqlExecutionPlanControl _sqlPlanPanel = new();
    private CancellationTokenSource? _sqlQueryCts;
    private readonly SqlDiffControl _sqlDiffPanel = new();
    private readonly ScratchesPanel _scratchesPanel = new();
    private readonly WorkspaceSearchService _searchService = new();
    private bool _isSearchDialogOpen;
    private readonly Dictionary<string, TextDocument> _dockedDocuments = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _activeConflictPrompts = new(StringComparer.OrdinalIgnoreCase);
    private bool _allowCloseWithoutPrompt;
    private bool _isPromptingUnsavedOnClose;
    private Key? _pendingChordPrefix;
    private DateTime _pendingChordExpiresUtc;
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
        Title = $"NetStar IDE v{AppVersion.Current}";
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
        ProjectTemplateService? templateService = null,
        DatabaseConnectionService? databaseService = null,
        PluginUiService? pluginUiService = null) : this()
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
        _databaseService = databaseService;
        _templateService = templateService;
        _pluginUiService = pluginUiService;
        _callHierarchyProviders = callHierarchyProviders ?? [];

        if (_databaseService is not null)
        {
            _sqlExplorerPanel.Initialize(_databaseService);
            _sqlExplorerPanel.NewQueryRequested += OnSqlNewQueryForProfile;
            _sqlExplorerPanel.OpenTableDataRequested += OnSqlOpenTableData;
            _sqlExplorerPanel.DesignTableRequested += OnSqlDesignTable;
            _sqlExplorerPanel.ShowErDiagramRequested += OnSqlShowErDiagram;
            _sqlExplorerPanel.OpenDiffRequested += OnSqlOpenDiff;
            _sqlDiffPanel.OpenScriptRequested += (_, script) => OpenSqlScriptDocument("diff-migration.sql", script);
            _editorHost.DocumentSaved += (_, _) => _scratchesPanel.Refresh();
            _editorHost.SqlRunRequested += (_, _) => OnSqlExecuteQueryClicked(this, new RoutedEventArgs());
            _editorHost.SqlDescribeRequested += (_, _) => OnSqlExplainQueryClicked(this, new RoutedEventArgs());
            _editorHost.SqlCancelRequested += (_, _) => _sqlQueryCts?.Cancel();
            _editorHost.SqlFormatRequested += (_, _) => OnFormatDocumentClicked(this, new RoutedEventArgs());
            _databaseService.ActiveConnectionChanged += (_, activeConn) => Dispatcher.UIThread.Post(() =>
                _editorHost.SetSqlConnectionStatus(activeConn is null
                    ? "No active connection"
                    : $"● {activeConn.Profile.Name} ({activeConn.Profile.Dialect})"));
        }

        _scratchesPanel.SetDirectory(GetScratchesDirectory());
        _testExplorerPanel.SetSolutionRoot(_workspaceContext?.RootPath);
        _testExplorerPanel.DebugTestRequested += async (_, testName) =>
        {
            ShowOutputPanel();
            AppendOutput($"Debugging test '{testName}'...");
            if (_debugService is not null)
            {
                Environment.SetEnvironmentVariable("VSTEST_HOST_DEBUG", "1");
                try
                {
                    await _testExplorerPanel.RunTestsAsync(testName);
                }
                finally
                {
                    Environment.SetEnvironmentVariable("VSTEST_HOST_DEBUG", null);
                }
            }
            else
            {
                await _testExplorerPanel.RunTestsAsync(testName);
            }
        };
        _nuGetPanel.SetSolutionRoot(_workspaceContext?.RootPath);
        _keybindings.LoadOverridesFromFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ns", "keybindings.json"));
        _editorHost.AttachWorkspaceRootProvider(() => _workspaceContext?.RootPath);
        _scratchesPanel.OpenFileRequested += async (_, path) => await _editorHost.OpenFileAsync(path);
        _scratchesPanel.NewScratchNamedRequested += (_, fileName) => CreateScratchFile(fileName);
        _scratchesPanel.RunCSharpScratchRequested += async (_, path) => await RunCSharpScratchAsync(path);
        _editorHost.ScratchRunRequested += async (_, path) => await RunCSharpScratchAsync(path);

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

        if (_workspaceContext is not null)
        {
            _workspaceContext.FilesChanged += OnWorkspaceFilesChanged;
        }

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

        if (_languageProviders is not null)
        {
            foreach (var lp in _languageProviders.Providers)
            {
                if (lp.SolutionAnalysisStatusProvider is { } swea)
                {
                    swea.HealthChanged += (_, health) => Dispatcher.UIThread.Post(() => UpdateSweaIndicator(health));
                    UpdateSweaIndicator(swea.CurrentHealth);
                }
            }
        }

        SweaIndicatorDot.PointerPressed += (_, _) =>
        {
            var errState = _dockLayout?.GetPanel(DockLayoutService.ErrorListPanelId);
            if (errState is not null)
            {
                if (!errState.IsVisible)
                {
                    _dockLayout?.SetPanelVisible(DockLayoutService.ErrorListPanelId, true);
                }

                DockHost.ActivateTab(errState.Zone, DockLayoutService.ErrorListPanelId);
            }
        };
        _uiSettings.UiScaleChanged += OnUiScaleChanged;
        Loc.LanguageChanged += OnLanguageChanged;
        ApplyScale(_uiSettings.UiScale);
        ApplyLocalization();

        _explorerControl.Initialize(explorerService, themeService, languageProviders);
        _explorerControl.PathDeleted += (_, deletedPath) => CloseDocumentsUnderPath(deletedPath);
        _explorerControl.PathRenamed += (_, rename) => RenameOpenDocumentsUnderPath(rename.OldPath, rename.NewPath);
        _explorerControl.FileMoved += async (_, move) =>
        {
            RenameOpenDocumentsUnderPath(move.OldPath, move.NewPath);
            await HandleFileMovedNamespaceSyncAsync(move.OldPath, move.NewPath);
        };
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
        _editorHost.Editor.TestRunRequested += async (_, testName) =>
        {
            var state = _dockLayout?.GetPanel(DockLayoutService.TestExplorerPanelId);
            if (state is not null)
            {
                if (!state.IsVisible)
                {
                    _dockLayout?.SetPanelVisible(DockLayoutService.TestExplorerPanelId, true);
                }

                DockHost.ActivateTab(state.Zone, DockLayoutService.TestExplorerPanelId);
            }

            await _testExplorerPanel.RunTestsAsync(testName);
        };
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

        DockHost.DynamicPanelClosed += (_, panelId) => _ = RequestCloseDockedDocumentAsync(panelId);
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
        DockHost.RegisterPanel(DockLayoutService.SqlExplorerPanelId, _sqlExplorerPanel);
        DockHost.RegisterPanel(DockLayoutService.SqlResultsPanelId, _sqlResultsPanel);
        DockHost.RegisterPanel(DockLayoutService.SqlPlanPanelId, _sqlPlanPanel);
        DockHost.RegisterPanel(DockLayoutService.SqlDiffPanelId, _sqlDiffPanel);
        DockHost.RegisterPanel(DockLayoutService.ScratchesPanelId, _scratchesPanel);
        DockHost.RegisterPanel(DockLayoutService.TestExplorerPanelId, _testExplorerPanel);
        DockHost.RegisterPanel(DockLayoutService.NuGetManagerPanelId, _nuGetPanel);
        EnsureDebugPanels();
        AttachPluginUiService();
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
            _databaseService?.SetWorkspaceRoot(null);
            _nuGetPanel.SetSolutionRoot(null);
            _testExplorerPanel.SetSolutionRoot(null);
            if (_launchService is not null)
            {
                _ = _launchService.RefreshAsync(null);
            }

            UpdateLaunchToolbar();
            return;
        }
        _debugService?.SetWorkspaceRoot(rootPath);
        _databaseService?.SetWorkspaceRoot(rootPath);
        _scratchesPanel.SetDirectory(GetScratchesDirectory());
        _nuGetPanel.SetSolutionRoot(rootPath);
        _testExplorerPanel.SetSolutionRoot(rootPath);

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
        if (FocusManager?.GetFocusedElement() is CodeEditorControl)
        {
            var singleGesture = FormatKeyGesture(e.Key, e.KeyModifiers);
            if (_pendingChordPrefix is { } prefix)
            {
                if (DateTime.UtcNow <= _pendingChordExpiresUtc)
                {
                    var chord = $"{FormatKeyGesture(prefix, KeyModifiers.Control)}, {singleGesture}";
                    _pendingChordPrefix = null;
                    if (TryDispatchKeybindingCommand(_keybindings.MatchCommand(chord), sender, e))
                    {
                        return;
                    }
                }
                else
                {
                    _pendingChordPrefix = null;
                }
            }

            if (singleGesture is not null)
            {
                if (_keybindings.IsChordPrefix(singleGesture))
                {
                    _pendingChordPrefix = e.Key;
                    _pendingChordExpiresUtc = DateTime.UtcNow.AddSeconds(2);
                    StatusBarText.Text = $"({singleGesture}) was pressed. Waiting for second key of chord...";
                    e.Handled = true;
                    return;
                }

                if (TryDispatchKeybindingCommand(_keybindings.MatchCommand(singleGesture), sender, e))
                {
                    return;
                }
            }
        }

        if (e.Key == Key.F2 && e.KeyModifiers == KeyModifiers.None &&
            FocusManager?.GetFocusedElement() is CodeEditorControl)
        {
            e.Handled = true;
            _ = _editorHost.RequestRenameAsync();
            return;
        }

        if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.Alt &&
            FocusManager?.GetFocusedElement() is CodeEditorControl)
        {
            e.Handled = true;
            _ = _editorHost.RequestSafeDeleteAsync();
            return;
        }

        if (e.Key == Key.U && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) &&
            FocusManager?.GetFocusedElement() is CodeEditorControl)
        {
            e.Handled = true;
            _ = _editorHost.UndoLastRefactoringAsync();
            return;
        }

        if (e.Key == Key.S && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            _ = SaveAllOpenDocumentsAsync();
            return;
        }

        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            _editorHost.OpenFindReplace(expandReplace: false);
            return;
        }

        if (e.Key == Key.H && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            _editorHost.OpenFindReplace(expandReplace: true);
            return;
        }

        if (e.Key == Key.T && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            OnSearchEverywhereClicked(sender, e);
            return;
        }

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
        _dockLayout.EnsurePanel(DockLayoutService.SqlExplorerPanelId, "SQL Explorer", DockZone.Left, defaultVisible: false);
        _dockLayout.EnsurePanel(DockLayoutService.SqlResultsPanelId, "SQL Results", DockZone.Bottom, defaultVisible: false);
        _dockLayout.EnsurePanel(DockLayoutService.SqlPlanPanelId, "Execution Plan", DockZone.Bottom, defaultVisible: false);
        _dockLayout.EnsurePanel(DockLayoutService.SqlDiffPanelId, "SQL Diff", DockZone.Bottom, defaultVisible: false);
        _dockLayout.EnsurePanel(DockLayoutService.ScratchesPanelId, "Scratches", DockZone.Left, defaultVisible: true);
        _dockLayout.EnsurePanel(DockLayoutService.TestExplorerPanelId, "Test Explorer", DockZone.Bottom, defaultVisible: false);
        _dockLayout.EnsurePanel(DockLayoutService.NuGetManagerPanelId, "NuGet Packages", DockZone.Bottom, defaultVisible: false);
    }

    private void OnToggleScratchesClicked(object? sender, RoutedEventArgs e) =>
        ShowPanel(DockLayoutService.ScratchesPanelId);

    private void CreateScratchFile(string fileName)
    {
        var dir = GetScratchesDirectory();
        Directory.CreateDirectory(dir);

        var safeName = Path.GetFileName(fileName.Trim());
        if (string.IsNullOrWhiteSpace(safeName))
        {
            return;
        }

        // Ensure uniqueness if the user picked an existing name.
        var path = Path.Combine(dir, safeName);
        if (File.Exists(path))
        {
            var baseName = Path.GetFileNameWithoutExtension(safeName);
            var ext = Path.GetExtension(safeName);
            var n = 2;
            while (File.Exists(path))
            {
                path = Path.Combine(dir, $"{baseName}-{n}{ext}");
                n++;
            }
        }

        var content = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".cs" => "Console.WriteLine(\"Hello from NetStar scratch!\");\n",
            ".sql" => "-- Write your SQL query here\nSELECT 1;\n",
            _ => string.Empty
        };

        File.WriteAllText(path, content);
        _scratchesPanel.Refresh();
        _ = _editorHost.OpenFileAsync(path);
    }

    private async Task RunCSharpScratchAsync(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return;
        }

        if (_editorHost.ActiveDocument is { } active &&
            string.Equals(active.FilePath, filePath, StringComparison.OrdinalIgnoreCase) &&
            active.IsDirty)
        {
            await active.SaveAsync();
        }

        ShowOutputPanel();
        AppendOutput($"Running C# scratch: {Path.GetFileName(filePath)}…");

        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("dotnet")
            {
                WorkingDirectory = Path.GetDirectoryName(filePath) ?? Environment.CurrentDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("run");
            psi.ArgumentList.Add(filePath);

            using var process = System.Diagnostics.Process.Start(psi);
            if (process is null)
            {
                AppendOutput("Failed to start dotnet process.", isError: true);
                return;
            }

            var stdoutTask = Task.Run(async () =>
            {
                while (await process.StandardOutput.ReadLineAsync() is { } line)
                {
                    Dispatcher.UIThread.Post(() => AppendOutput(line));
                }
            });
            var stderrTask = Task.Run(async () =>
            {
                while (await process.StandardError.ReadLineAsync() is { } line)
                {
                    Dispatcher.UIThread.Post(() => AppendOutput(line, isError: true));
                }
            });

            await Task.WhenAll(stdoutTask, stderrTask, process.WaitForExitAsync());
            AppendOutput($"Scratch exited with code {process.ExitCode}.", isError: process.ExitCode != 0);
        }
        catch (Exception ex)
        {
            AppendOutput($"Failed to run scratch: {ex.Message}", isError: true);
        }
    }

    private async void OnSqlNewConnectionClicked(object? sender, RoutedEventArgs e)
    {
        ShowPanel(DockLayoutService.SqlExplorerPanelId);
        await _sqlExplorerPanel.OpenNewConnectionDialogAsync();
    }

    private void OnToggleSqlExplorerClicked(object? sender, RoutedEventArgs e) =>
        ShowPanel(DockLayoutService.SqlExplorerPanelId);

    private void OnToggleSqlResultsClicked(object? sender, RoutedEventArgs e) =>
        ShowPanel(DockLayoutService.SqlResultsPanelId);

    private void OnToggleSqlPlanClicked(object? sender, RoutedEventArgs e) =>
        ShowPanel(DockLayoutService.SqlPlanPanelId);

    private void OnSqlNewQueryClicked(object? sender, RoutedEventArgs e)
    {
        var ext = _databaseService?.ActiveConnection?.Profile.Dialect switch
        {
            SqlDialectId.PostgreSql => ".pgsql",
            SqlDialectId.TSql => ".tsql",
            SqlDialectId.PlSql => ".plsql",
            SqlDialectId.MySql => ".mysql",
            SqlDialectId.Sqlite => ".sqlite",
            SqlDialectId.Db2 => ".db2",
            _ => ".sql"
        };
        OpenSqlScriptDocument($"query-{DateTime.Now:HHmmss}{ext}", "-- Write your SQL query here\nSELECT 1;\n");
    }

    private void OnSqlNewQueryForProfile(object? sender, DatabaseConnectionProfile profile)
    {
        _databaseService?.SetActiveProfile(profile.Id);
        OnSqlNewQueryClicked(sender, new RoutedEventArgs());
    }

    private string GetScratchesDirectory()
    {
        if (!string.IsNullOrWhiteSpace(_currentTargetPath))
        {
            var root = Directory.Exists(_currentTargetPath)
                ? _currentTargetPath
                : Path.GetDirectoryName(_currentTargetPath);
            if (!string.IsNullOrWhiteSpace(root))
            {
                return Path.Combine(root, ".ns", "scratches");
            }
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetStar", "scratches");
    }

    private void OpenSqlScriptDocument(string fileName, string content)
    {
        var dir = GetScratchesDirectory();
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, fileName);
        var doc = new TextDocument(content, path);
        _editorHost.OpenDocument(doc);
    }

    private async void OnOpenFileClicked(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open File",
            AllowMultiple = true
        });

        foreach (var file in files)
        {
            var path = file.Path.LocalPath;
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                await _editorHost.OpenFileAsync(path);
            }
        }
    }

    private async void OnForceClearCacheClicked(object? sender, RoutedEventArgs e)
    {
        if (_cacheService is null)
        {
            return;
        }

        StatusBarText.Text = Loc.Get("status.cacheClearedAndReloading");
        AppendOutput(Loc.Get("status.cacheClearedAndReloading"));

        try
        {
            await _cacheService.ClearAllAndNotifyAsync();
        }
        catch (Exception ex)
        {
            var message = $"Failed to clear cache: {ex.Message}";
            StatusBarText.Text = message;
            AppendOutput(message, isError: true);
        }
    }

    private void OnWorkspaceFilesChanged(object? sender, WorkspaceFilesChangedEventArgs e) =>
        Dispatcher.UIThread.Post(() => _ = HandleExternalFileChangesAsync(e));

    private async Task HandleExternalFileChangesAsync(WorkspaceFilesChangedEventArgs e)
    {
        if (e.Changes.Count == 0 && !e.RequiresFullRescan)
        {
            return;
        }

        var changedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var deletedPaths = new List<string>();
        var renamedPaths = new List<(string OldPath, string NewPath)>();
        foreach (var change in e.Changes)
        {
            if (change.Kind == WorkspaceFileChangeKind.Deleted)
            {
                deletedPaths.Add(change.FullPath);
            }
            else if (change.Kind == WorkspaceFileChangeKind.Renamed)
            {
                if (!string.IsNullOrWhiteSpace(change.OldFullPath))
                {
                    renamedPaths.Add((change.OldFullPath, change.FullPath));
                }

                changedPaths.Add(Path.GetFullPath(change.FullPath));
            }
            else if (change.Kind is WorkspaceFileChangeKind.Changed
                     or WorkspaceFileChangeKind.Created)
            {
                changedPaths.Add(Path.GetFullPath(change.FullPath));
            }
        }

        foreach (var (oldPath, newPath) in renamedPaths)
        {
            RenameOpenDocumentsUnderPath(oldPath, newPath);
        }

        foreach (var deletedPath in deletedPaths)
        {
            CloseDocumentsUnderPath(deletedPath);
        }

        var openDocs = _editorHost.OpenDocuments
            .Concat(_dockedDocuments.Values)
            .Distinct()
            .ToList();

        foreach (var doc in openDocs)
        {
            if (string.IsNullOrWhiteSpace(doc.FilePath))
            {
                continue;
            }

            string normalizedPath;
            try
            {
                normalizedPath = Path.GetFullPath(doc.FilePath);
            }
            catch
            {
                continue;
            }

            if (!e.RequiresFullRescan && !changedPaths.Contains(normalizedPath))
            {
                continue;
            }

            if (!File.Exists(normalizedPath))
            {
                continue;
            }

            string diskText;
            try
            {
                diskText = await File.ReadAllTextAsync(normalizedPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            // Skip when content already matches (e.g. saved by this IDE or touched without edits).
            if (string.Equals(diskText, doc.GetText(), StringComparison.Ordinal))
            {
                continue;
            }

            if (!doc.IsDirty)
            {
                doc.ReloadContent(diskText);
                _editorHost.RefreshOpenDocumentTabs();
                StatusBarText.Text = Loc.Format("status.fileReloadedFromDisk", doc.DisplayName);
                continue;
            }

            if (!_activeConflictPrompts.Add(normalizedPath))
            {
                continue;
            }

            try
            {
                var choice = await ExplorerDialogs.ShowFileConflictAsync(this, doc.DisplayName);
                if (choice == FileConflictChoice.ReloadFromDisk)
                {
                    doc.ReloadContent(diskText);
                    _editorHost.RefreshOpenDocumentTabs();
                    StatusBarText.Text = Loc.Format("status.fileReloadedFromDisk", doc.DisplayName);
                }
                else if (choice == FileConflictChoice.SaveCurrentVersion)
                {
                    await doc.SaveAsync();
                    _editorHost.RefreshOpenDocumentTabs();
                    _scratchesPanel.Refresh();
                    StatusBarText.Text = Loc.Format("status.fileSaved", doc.DisplayName);
                }
            }
            finally
            {
                _activeConflictPrompts.Remove(normalizedPath);
            }
        }
    }

    private async void OnSaveFileClicked(object? sender, RoutedEventArgs e)
    {
        var doc = _editorHost.ActiveDocument;
        if (doc is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(doc.FilePath))
        {
            OnSaveFileAsClicked(sender, e);
            return;
        }

        await doc.SaveAsync();
        _scratchesPanel.Refresh();
        StatusBarText.Text = Loc.Format("status.fileSaved", doc.DisplayName);
    }

    private async void OnSaveFileAsClicked(object? sender, RoutedEventArgs e)
    {
        var doc = _editorHost.ActiveDocument;
        if (doc is null)
        {
            return;
        }

        var suggestedName = !string.IsNullOrWhiteSpace(doc.FilePath)
            ? Path.GetFileName(doc.FilePath)
            : "query.sql";
        var ext = Path.GetExtension(suggestedName).TrimStart('.');

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save As",
            SuggestedFileName = suggestedName,
            DefaultExtension = string.IsNullOrWhiteSpace(ext) ? "sql" : ext
        });
        if (file is null)
        {
            return;
        }

        var path = file.Path.LocalPath;
        await doc.SaveAsync(path);
        _scratchesPanel.Refresh();
        StatusBarText.Text = Loc.Format("status.fileSaved", doc.DisplayName);
    }

    private async void OnSqlExecuteQueryClicked(object? sender, RoutedEventArgs e)
    {
        var conn = _databaseService?.ActiveConnection;
        var doc = _editorHost.ActiveDocument;
        if (conn is null || doc is null)
        {
            ShowPanel(DockLayoutService.SqlExplorerPanelId);
            AppendOutput("Connect to a SQL database and open a query document first.", isError: true);
            return;
        }

        var selected = _editorHost.Editor.GetSelectedText();
        var sql = string.IsNullOrWhiteSpace(selected) ? doc.GetText() : selected;
        if (conn.Profile.SafeModeEnabled)
        {
            var report = SqlQuerySafetyAnalyzer.Analyze(sql);
            if (!report.IsSafe)
            {
                var confirmDialog = new SqlSafeModeDialog(report);
                var proceed = await confirmDialog.ShowDialog<bool>(this);
                if (!proceed)
                {
                    AppendOutput("SQL execution cancelled by Safe Mode.", isError: false);
                    return;
                }
            }
        }

        _sqlQueryCts?.Cancel();
        _sqlQueryCts?.Dispose();
        var cts = new CancellationTokenSource();
        _sqlQueryCts = cts;
        _editorHost.SetSqlBusy(true);

        try
        {
            var result = await Task.Run(() => conn.ExecuteQueryAsync(sql, cancellationToken: cts.Token), cts.Token);
            _sqlResultsPanel.DisplayResult(result, conn);
            ShowPanel(DockLayoutService.SqlResultsPanelId);
            AppendOutput($"SQL query completed in {result.Duration.TotalMilliseconds:F1} ms ({result.Rows.Count} rows, {result.AffectedRows} affected).");
        }
        catch (OperationCanceledException)
        {
            AppendOutput("SQL query cancelled.");
        }
        catch (Exception ex)
        {
            AppendOutput($"SQL error: {ex.Message}", isError: true);
        }
        finally
        {
            if (_sqlQueryCts == cts)
            {
                _sqlQueryCts = null;
                _editorHost.SetSqlBusy(false);
            }

            cts.Dispose();
        }
    }

    private async void OnSqlExplainQueryClicked(object? sender, RoutedEventArgs e)
    {
        var conn = _databaseService?.ActiveConnection;
        var doc = _editorHost.ActiveDocument;
        if (conn is null || doc is null)
        {
            ShowPanel(DockLayoutService.SqlExplorerPanelId);
            AppendOutput("Connect to a SQL database and open a query document first.", isError: true);
            return;
        }

        ShowPanel(DockLayoutService.SqlPlanPanelId);
        _sqlPlanPanel.ShowStatus("Computing execution plan…");

        _sqlQueryCts?.Cancel();
        _sqlQueryCts?.Dispose();
        var cts = new CancellationTokenSource();
        _sqlQueryCts = cts;
        _editorHost.SetSqlBusy(true);

        try
        {
            var selected = _editorHost.Editor.GetSelectedText();
            var sql = string.IsNullOrWhiteSpace(selected) ? doc.GetText() : selected;
            var plan = await Task.Run(() => conn.GetExecutionPlanAsync(sql, analyze: false, cts.Token), cts.Token);
            if (plan is null)
            {
                _sqlPlanPanel.ShowStatus("No execution plan returned by the database.");
            }
            else
            {
                _sqlPlanPanel.DisplayPlan(plan);
            }
        }
        catch (OperationCanceledException)
        {
            _sqlPlanPanel.ShowStatus("Execution plan cancelled.");
        }
        catch (Exception ex)
        {
            _sqlPlanPanel.ShowStatus($"Execution plan error: {ex.Message}", isError: true);
            AppendOutput($"Execution plan error: {ex.Message}", isError: true);
        }
        finally
        {
            if (_sqlQueryCts == cts)
            {
                _sqlQueryCts = null;
                _editorHost.SetSqlBusy(false);
            }

            cts.Dispose();
        }
    }

    private async void OnSqlOpenTableData(object? sender, (DatabaseConnectionProfile Profile, DbTableDefinition Table) args)
    {
        var conn = _databaseService?.GetOpenConnection(args.Profile.Id);
        if (conn is null) return;

        try
        {
            var tableId = SqlDiffEngine.QuoteIdentifier(args.Table.Ref.Name, args.Profile.Dialect);
            var sql = args.Profile.Dialect switch
            {
                SqlDialectId.TSql => $"SELECT TOP (200) * FROM {tableId};",
                SqlDialectId.PlSql => $"SELECT * FROM {tableId} WHERE ROWNUM <= 200;",
                SqlDialectId.Db2 => $"SELECT * FROM {tableId} FETCH FIRST 200 ROWS ONLY;",
                _ => $"SELECT * FROM {tableId} LIMIT 200;"
            };
            var result = await conn.ExecuteQueryAsync(sql);
            _sqlResultsPanel.DisplayResult(result, conn, args.Table);
            ShowPanel(DockLayoutService.SqlResultsPanelId);
        }
        catch (Exception ex)
        {
            AppendOutput($"Failed to open table '{args.Table.Ref.Name}': {ex.Message}", isError: true);
        }
    }

    private void OnSqlDesignTable(object? sender, (DatabaseConnectionProfile Profile, DbTableDefinition Table) args)
    {
        var designer = new SqlEntityDesignerControl();
        designer.LoadTable(args.Table, args.Profile.Dialect);
        designer.OpenDdlInEditorRequested += (_, ddl) => OpenSqlScriptDocument($"{args.Table.Ref.Name}.sql", ddl);
        var win = new Window
        {
            Title = $"Entity Designer — {args.Table.Ref.Name}",
            Width = 720,
            Height = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = designer
        };
        win.Bind(BackgroundProperty, win.GetResourceObservable("Theme.Background"));
        win.Show(this);
    }

    private void OnSqlShowErDiagramClicked(object? sender, RoutedEventArgs e)
    {
        var conn = _databaseService?.ActiveConnection;
        if (conn is null)
        {
            ShowPanel(DockLayoutService.SqlExplorerPanelId);
            return;
        }

        var schema = _databaseService!.GetCachedCatalog(conn.Profile.Id).SelectMany(d => d.Schemas).FirstOrDefault();
        if (schema is not null)
        {
            OnSqlShowErDiagram(this, (conn.Profile, schema));
        }
    }

    private void OnSqlShowErDiagram(object? sender, (DatabaseConnectionProfile Profile, DbSchemaNode Schema) args)
    {
        var erControl = new SqlErDiagramControl();
        erControl.AttachThemeService(_themeService);
        erControl.LoadSchema(args.Schema);
        var win = new Window
        {
            Title = $"ER Diagram — {args.Profile.Name} ({args.Schema.Name})",
            Width = 900,
            Height = 620,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = erControl
        };
        win.Bind(BackgroundProperty, win.GetResourceObservable("Theme.Background"));
        win.Show(this);
    }

    private void OnSqlShowDiffClicked(object? sender, RoutedEventArgs e) => OnSqlOpenDiff(sender, EventArgs.Empty);

    private void OnSqlOpenDiff(object? sender, EventArgs e)
    {
        ShowPanel(DockLayoutService.SqlDiffPanelId);
        if (_databaseService is null || _databaseService.ActiveConnection is not { } conn)
        {
            return;
        }

        var tables = _databaseService.GetCachedCatalog(conn.Profile.Id).SelectMany(d => d.Schemas).SelectMany(s => s.Tables).ToList();
        var diff = SqlDiffEngine.CompareSchemas(tables, tables, conn.Profile.Dialect);
        _sqlDiffPanel.DisplaySchemaDiff(diff);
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

    private List<TextDocument> GetAllDirtyDocuments() =>
        _editorHost.OpenDocuments
            .Concat(_dockedDocuments.Values)
            .Distinct()
            .Where(doc => doc.IsDirty)
            .ToList();

    private async Task<int> SaveAllOpenDocumentsAsync()
    {
        var dirtyNames = GetAllDirtyDocuments()
            .Where(d => !string.IsNullOrWhiteSpace(d.FilePath))
            .Select(d => d.DisplayName)
            .ToList();

        var savedCount = await _editorHost.SaveAllDirtyDocumentsAsync();

        foreach (var doc in _dockedDocuments.Values.Distinct().ToList())
        {
            if (doc.IsDirty && !string.IsNullOrWhiteSpace(doc.FilePath))
            {
                await doc.SaveAsync();
                savedCount++;
            }
        }

        if (savedCount == 1)
        {
            StatusBarText.Text = Loc.Format("status.fileSaved", dirtyNames.FirstOrDefault() ?? _editorHost.ActiveDocument?.DisplayName ?? "document");
        }
        else if (savedCount > 1)
        {
            StatusBarText.Text = $"Saved {savedCount} documents.";
        }

        return savedCount;
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        if (!_allowCloseWithoutPrompt)
        {
            var dirtyDocs = GetAllDirtyDocuments();
            if (dirtyDocs.Count > 0)
            {
                e.Cancel = true;
                if (_isPromptingUnsavedOnClose)
                {
                    return;
                }

                _isPromptingUnsavedOnClose = true;
                try
                {
                    var names = dirtyDocs.Select(d => d.DisplayName).ToList();
                    var choice = await ExplorerDialogs.ShowUnsavedChangesAsync(this, names);
                    if (choice == UnsavedChangesChoice.SaveAll)
                    {
                        await SaveAllOpenDocumentsAsync();
                        _allowCloseWithoutPrompt = true;
                        Close();
                    }
                    else if (choice == UnsavedChangesChoice.Discard)
                    {
                        _allowCloseWithoutPrompt = true;
                        Close();
                    }
                }
                finally
                {
                    _isPromptingUnsavedOnClose = false;
                }

                return;
            }
        }

        base.OnClosing(e);
    }

    private void RenameOpenDocumentsUnderPath(string oldPath, string newPath)
    {
        if (string.IsNullOrWhiteSpace(oldPath) || string.IsNullOrWhiteSpace(newPath))
        {
            return;
        }

        var updatedOpenTab = false;
        foreach (var doc in _editorHost.OpenDocuments.ToList())
        {
            if (FileSystemOperations.TryRemapPath(doc.FilePath, oldPath, newPath, out var remappedPath) &&
                !string.Equals(doc.FilePath, remappedPath, StringComparison.Ordinal))
            {
                doc.SetFilePath(remappedPath);
                updatedOpenTab = true;
            }
        }

        foreach (var (panelId, doc) in _dockedDocuments.ToList())
        {
            if (FileSystemOperations.TryRemapPath(doc.FilePath, oldPath, newPath, out var remappedPath) &&
                !string.Equals(doc.FilePath, remappedPath, StringComparison.Ordinal))
            {
                doc.SetFilePath(remappedPath);
                _dockLayout?.UpdatePanelTitle(panelId, doc.DisplayName);
            }
        }

        if (updatedOpenTab)
        {
            _editorHost.RefreshOpenDocumentTabs();
        }
    }

    private void CloseDocumentsUnderPath(string deletedPath)
    {
        if (string.IsNullOrWhiteSpace(deletedPath))
        {
            return;
        }

        string normalizedTarget;
        try
        {
            normalizedTarget = Path.GetFullPath(deletedPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return;
        }

        var folderPrefix = normalizedTarget + Path.DirectorySeparatorChar;
        bool Matches(string? filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return false;
            }

            try
            {
                var normalizedFile = Path.GetFullPath(filePath);
                return string.Equals(normalizedFile, normalizedTarget, StringComparison.OrdinalIgnoreCase) ||
                       normalizedFile.StartsWith(folderPrefix, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        foreach (var doc in _editorHost.OpenDocuments.ToList())
        {
            if (Matches(doc.FilePath))
            {
                _editorHost.CloseDocument(doc);
            }
        }

        foreach (var (panelId, doc) in _dockedDocuments.ToList())
        {
            if (Matches(doc.FilePath))
            {
                CloseDockedDocument(panelId);
            }
        }
    }

    private async Task RequestCloseDockedDocumentAsync(string panelId)
    {
        if (!_dockedDocuments.TryGetValue(panelId, out var document))
        {
            return;
        }

        if (document.IsDirty)
        {
            var choice = await ExplorerDialogs.ShowUnsavedChangesAsync(this, [document.DisplayName]);
            if (choice == UnsavedChangesChoice.Cancel)
            {
                return;
            }

            if (choice == UnsavedChangesChoice.SaveAll && !string.IsNullOrWhiteSpace(document.FilePath))
            {
                await document.SaveAsync();
            }
        }

        CloseDockedDocument(panelId);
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

    private void OnToggleTestExplorerClicked(object? sender, RoutedEventArgs e) =>
        TogglePanel(DockLayoutService.TestExplorerPanelId);

    private void OnToggleNuGetClicked(object? sender, RoutedEventArgs e) =>
        TogglePanel(DockLayoutService.NuGetManagerPanelId);

    private void AttachPluginUiService()
    {
        if (_pluginUiService is null)
        {
            return;
        }

        foreach (var panel in _pluginUiService.Panels)
        {
            RegisterPluginPanelInHost(panel);
        }

        foreach (var item in _pluginUiService.MenuItems)
        {
            RegisterPluginMenuItemInHost(item);
        }

        _pluginUiService.PanelRegistered += OnPluginPanelRegistered;
        _pluginUiService.PanelUnregistered += OnPluginPanelUnregistered;
        _pluginUiService.PanelVisibilityRequested += OnPluginPanelVisibilityRequested;
        _pluginUiService.PanelContentUpdated += OnPluginPanelContentUpdated;
        _pluginUiService.PanelElementTextUpdated += OnPluginPanelElementTextUpdated;
        _pluginUiService.PanelElementEnabledUpdated += OnPluginPanelElementEnabledUpdated;
        _pluginUiService.PanelContainerChildrenReplaced += OnPluginPanelContainerChildrenReplaced;
        _pluginUiService.PanelSparklineUpdated += OnPluginPanelSparklineUpdated;
        _pluginUiService.MenuItemRegistered += OnPluginMenuItemRegistered;
        _pluginUiService.MenuItemUnregistered += OnPluginMenuItemUnregistered;
        _pluginUiService.StatusMessagePosted += OnPluginStatusMessagePosted;
        _pluginUiService.UiActionPosted += OnPluginUiActionPosted;
        _pluginUiService.OpenFileRequested += OnPluginOpenFileRequested;
        _pluginUiService.OpenTextDocumentRequested += OnPluginOpenTextDocumentRequested;
        _pluginUiService.MessageRequested += OnPluginMessageRequested;
        _pluginUiService.ConfirmRequested += OnPluginConfirmRequested;
        _pluginUiService.PromptRequested += OnPluginPromptRequested;
        _pluginUiService.ClipboardTextRequested += OnPluginClipboardTextRequested;
        _explorerControl.AttachPluginContextMenuProvider(() => _pluginUiService.ContextMenuItems);
    }

    private void DetachPluginUiService()
    {
        if (_pluginUiService is null)
        {
            return;
        }

        _pluginUiService.PanelRegistered -= OnPluginPanelRegistered;
        _pluginUiService.PanelUnregistered -= OnPluginPanelUnregistered;
        _pluginUiService.PanelVisibilityRequested -= OnPluginPanelVisibilityRequested;
        _pluginUiService.PanelContentUpdated -= OnPluginPanelContentUpdated;
        _pluginUiService.PanelElementTextUpdated -= OnPluginPanelElementTextUpdated;
        _pluginUiService.PanelElementEnabledUpdated -= OnPluginPanelElementEnabledUpdated;
        _pluginUiService.PanelContainerChildrenReplaced -= OnPluginPanelContainerChildrenReplaced;
        _pluginUiService.PanelSparklineUpdated -= OnPluginPanelSparklineUpdated;
        _pluginUiService.MenuItemRegistered -= OnPluginMenuItemRegistered;
        _pluginUiService.MenuItemUnregistered -= OnPluginMenuItemUnregistered;
        _pluginUiService.StatusMessagePosted -= OnPluginStatusMessagePosted;
        _pluginUiService.UiActionPosted -= OnPluginUiActionPosted;
        _pluginUiService.OpenFileRequested -= OnPluginOpenFileRequested;
        _pluginUiService.OpenTextDocumentRequested -= OnPluginOpenTextDocumentRequested;
        _pluginUiService.MessageRequested -= OnPluginMessageRequested;
        _pluginUiService.ConfirmRequested -= OnPluginConfirmRequested;
        _pluginUiService.PromptRequested -= OnPluginPromptRequested;
        _pluginUiService.ClipboardTextRequested -= OnPluginClipboardTextRequested;
    }

    private void RegisterPluginPanelInHost(UiPanelDescriptor descriptor)
    {
        if (_pluginUiService is null)
        {
            return;
        }

        var host = new PluginUiHostPanel();
        var handle = _pluginUiService.GetPanelHandle(descriptor.Id);
        if (handle is not null)
        {
            host.Render(descriptor.ContentFactory(handle));
        }

        _pluginPanels[descriptor.Id] = host;
        DockHost.RegisterPanel(descriptor.Id, host);

        var zone = descriptor.DefaultZone switch
        {
            UiDockZone.Left => DockZone.Left,
            UiDockZone.Right => DockZone.Right,
            UiDockZone.Bottom => DockZone.Bottom,
            UiDockZone.Center => DockZone.Center,
            _ => DockZone.Left
        };
        _dockLayout?.EnsurePanel(descriptor.Id, descriptor.Title, zone, descriptor.DefaultVisible);
    }

    private void RegisterPluginMenuItemInHost(UiMenuItemRegistration item)
    {
        var parentMenu = item.MenuPath.ToLowerInvariant() switch
        {
            "file" => MenuFile,
            "edit" => MenuEdit,
            "view" => MenuView,
            "build" => MenuBuild,
            "debug" => MenuDebug,
            "sql" => MenuSql,
            _ => MenuView
        };

        var menuItem = new MenuItem
        {
            Header = item.Header
        };
        if (!string.IsNullOrWhiteSpace(item.InputGesture))
        {
            try
            {
                menuItem.InputGesture = KeyGesture.Parse(item.InputGesture);
            }
            catch
            {
                // Ignore invalid gesture strings from plugins.
            }
        }

        menuItem.Click += async (_, _) => await item.OnClick();
        parentMenu.Items.Add(menuItem);
        _pluginMenuItems[item.Id] = (parentMenu, menuItem);
    }

    private void OnPluginPanelRegistered(object? sender, UiPanelDescriptor descriptor) =>
        Dispatcher.UIThread.Post(() => RegisterPluginPanelInHost(descriptor));

    private void OnPluginPanelUnregistered(object? sender, string panelId) =>
        Dispatcher.UIThread.Post(() =>
        {
            _pluginPanels.Remove(panelId);
            DockHost.UnregisterPanel(panelId);
            _dockLayout?.RemovePanel(panelId, persist: false);
        });

    private void OnPluginPanelVisibilityRequested(object? sender, PluginPanelVisibilityRequest req) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (req.IsVisible is null)
            {
                TogglePanel(req.PanelId);
            }
            else if (req.IsVisible.Value)
            {
                ShowPanel(req.PanelId);
            }
            else
            {
                _dockLayout?.SetPanelVisible(req.PanelId, false);
            }
        });

    private void OnPluginPanelContentUpdated(object? sender, PluginPanelContentUpdate update) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_pluginPanels.TryGetValue(update.PanelId, out var host))
            {
                host.Render(update.Content);
            }
        });

    private void OnPluginPanelElementTextUpdated(object? sender, PluginPanelTextUpdate update) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_pluginPanels.TryGetValue(update.PanelId, out var host))
            {
                host.SetText(update.Key, update.Value, update.Color);
            }
        });

    private void OnPluginPanelElementEnabledUpdated(object? sender, PluginPanelEnabledUpdate update) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_pluginPanels.TryGetValue(update.PanelId, out var host))
            {
                host.SetEnabled(update.Key, update.IsEnabled);
            }
        });

    private void OnPluginPanelContainerChildrenReplaced(object? sender, PluginPanelChildrenUpdate update) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_pluginPanels.TryGetValue(update.PanelId, out var host))
            {
                host.ReplaceChildren(update.Key, update.Children);
            }
        });

    private void OnPluginPanelSparklineUpdated(object? sender, PluginPanelSparklineUpdate update) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_pluginPanels.TryGetValue(update.PanelId, out var host))
            {
                host.UpdateSparkline(update.Key, update.Values, update.MaxValue);
            }
        });

    private void OnPluginMenuItemRegistered(object? sender, UiMenuItemRegistration item) =>
        Dispatcher.UIThread.Post(() => RegisterPluginMenuItemInHost(item));

    private void OnPluginMenuItemUnregistered(object? sender, string itemId) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_pluginMenuItems.Remove(itemId, out var entry))
            {
                entry.Parent.Items.Remove(entry.Item);
            }
        });

    private void OnPluginStatusMessagePosted(object? sender, string message) =>
        Dispatcher.UIThread.Post(() => StatusBarText.Text = message);

    private void OnPluginUiActionPosted(object? sender, Action action) =>
        Dispatcher.UIThread.Post(action);

    private void OnPluginOpenFileRequested(object? sender, PluginOpenFileRequest req) =>
        Dispatcher.UIThread.Post(async () =>
        {
            await _editorHost.OpenFileAsync(req.FilePath);
            if (req.Line is int line && line > 0)
            {
                _editorHost.Editor.GoToLine(line, 1);
            }
        });

    private void OnPluginMessageRequested(object? sender, PluginMessageRequest req) =>
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var okBtn = new Button
                {
                    Classes = { "primary" },
                    Content = "OK",
                    MinWidth = 72,
                    Padding = new Thickness(14, 6),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    HorizontalContentAlignment = HorizontalAlignment.Center
                };
                var dialog = new Window
                {
                    Title = req.Title,
                    Width = 420,
                    SizeToContent = SizeToContent.Height,
                    CanResize = false,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Content = new StackPanel
                    {
                        Margin = new Thickness(20),
                        Spacing = 16,
                        Children =
                        {
                            new TextBlock { Text = req.Message, TextWrapping = TextWrapping.Wrap, FontSize = 13 },
                            okBtn
                        }
                    }
                };
                dialog.Bind(Window.BackgroundProperty, dialog.GetResourceObservable("Theme.Background"));
                okBtn.Click += (_, _) => dialog.Close();
                await dialog.ShowDialog(this);
                req.Completion.TrySetResult();
            }
            catch (Exception ex)
            {
                req.Completion.TrySetException(ex);
            }
        });

    private void OnPluginConfirmRequested(object? sender, PluginConfirmRequest req) =>
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var confirmed = false;
                var cancelBtn = new Button
                {
                    Classes = { "secondary" },
                    Content = req.CancelLabel,
                    MinWidth = 76,
                    Padding = new Thickness(14, 6),
                    VerticalContentAlignment = VerticalAlignment.Center,
                    HorizontalContentAlignment = HorizontalAlignment.Center
                };
                var confirmBtn = new Button
                {
                    Classes = { "primary" },
                    Content = req.ConfirmLabel,
                    MinWidth = 76,
                    Padding = new Thickness(14, 6),
                    VerticalContentAlignment = VerticalAlignment.Center,
                    HorizontalContentAlignment = HorizontalAlignment.Center
                };
                var dialog = new Window
                {
                    Title = req.Title,
                    Width = 440,
                    SizeToContent = SizeToContent.Height,
                    CanResize = false,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Content = new StackPanel
                    {
                        Margin = new Thickness(20),
                        Spacing = 16,
                        Children =
                        {
                            new TextBlock { Text = req.Message, TextWrapping = TextWrapping.Wrap, FontSize = 13 },
                            new StackPanel
                            {
                                Orientation = Orientation.Horizontal,
                                HorizontalAlignment = HorizontalAlignment.Right,
                                Spacing = 8,
                                Children = { cancelBtn, confirmBtn }
                            }
                        }
                    }
                };
                dialog.Bind(Window.BackgroundProperty, dialog.GetResourceObservable("Theme.Background"));
                cancelBtn.Click += (_, _) => dialog.Close();
                confirmBtn.Click += (_, _) =>
                {
                    confirmed = true;
                    dialog.Close();
                };
                await dialog.ShowDialog(this);
                req.Completion.TrySetResult(confirmed);
            }
            catch (Exception ex)
            {
                req.Completion.TrySetException(ex);
            }
        });

    private void OnPluginPromptRequested(object? sender, PluginPromptRequest req) =>
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                string? result = null;
                var inputBox = new TextBox
                {
                    Classes = { "shadcn" },
                    Text = req.DefaultValue,
                    Watermark = req.Placeholder
                };
                var cancelBtn = new Button
                {
                    Classes = { "secondary" },
                    Content = req.CancelLabel,
                    MinWidth = 76,
                    Padding = new Thickness(14, 6),
                    VerticalContentAlignment = VerticalAlignment.Center,
                    HorizontalContentAlignment = HorizontalAlignment.Center
                };
                var confirmBtn = new Button
                {
                    Classes = { "primary" },
                    Content = req.ConfirmLabel,
                    MinWidth = 76,
                    Padding = new Thickness(14, 6),
                    VerticalContentAlignment = VerticalAlignment.Center,
                    HorizontalContentAlignment = HorizontalAlignment.Center
                };
                var dialog = new Window
                {
                    Title = req.Title,
                    Width = 440,
                    SizeToContent = SizeToContent.Height,
                    CanResize = false,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Content = new StackPanel
                    {
                        Margin = new Thickness(20),
                        Spacing = 12,
                        Children =
                        {
                            new TextBlock { Text = req.Message, TextWrapping = TextWrapping.Wrap, FontSize = 13 },
                            inputBox,
                            new StackPanel
                            {
                                Orientation = Orientation.Horizontal,
                                HorizontalAlignment = HorizontalAlignment.Right,
                                Spacing = 8,
                                Margin = new Thickness(0, 4, 0, 0),
                                Children = { cancelBtn, confirmBtn }
                            }
                        }
                    }
                };
                dialog.Bind(Window.BackgroundProperty, dialog.GetResourceObservable("Theme.Background"));
                cancelBtn.Click += (_, _) => dialog.Close();
                confirmBtn.Click += (_, _) =>
                {
                    result = inputBox.Text;
                    dialog.Close();
                };
                inputBox.KeyDown += (_, e) =>
                {
                    if (e.Key == Key.Enter)
                    {
                        e.Handled = true;
                        result = inputBox.Text;
                        dialog.Close();
                    }
                    else if (e.Key == Key.Escape)
                    {
                        e.Handled = true;
                        dialog.Close();
                    }
                };
                dialog.Opened += (_, _) => inputBox.Focus();
                await dialog.ShowDialog(this);
                req.Completion.TrySetResult(result);
            }
            catch (Exception ex)
            {
                req.Completion.TrySetException(ex);
            }
        });

    private void OnPluginOpenTextDocumentRequested(object? sender, PluginOpenTextDocumentRequest req) =>
        Dispatcher.UIThread.Post(() =>
        {
            var doc = new TextDocument(req.Content, req.Title, req.LanguageId);
            _editorHost.OpenDocument(doc);
        });

    private void OnPluginClipboardTextRequested(object? sender, PluginClipboardRequest req) =>
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
                if (clipboard is not null)
                {
                    await clipboard.SetTextAsync(req.Text);
                }

                req.Completion.TrySetResult();
            }
            catch (Exception ex)
            {
                req.Completion.TrySetException(ex);
            }
        });

    private bool TryDispatchKeybindingCommand(string? commandId, object? sender, KeyEventArgs e)
    {
        if (string.IsNullOrEmpty(commandId))
        {
            return false;
        }

        switch (commandId)
        {
            case "editor.quickActions":
                _editorHost.Editor.TriggerCodeActions();
                break;
            case "refactor.rename":
                _ = _editorHost.RequestRenameAsync();
                break;
            case "refactor.extractMethod":
                _ = _editorHost.RequestNamedRefactoringAsync("Extract method");
                break;
            case "refactor.extractInterface":
                _ = _editorHost.RequestNamedRefactoringAsync("Extract interface");
                break;
            case "refactor.encapsulateField":
                _ = _editorHost.RequestNamedRefactoringAsync("Encapsulate field");
                break;
            case "refactor.removeAndSortUsings":
                _ = _editorHost.RequestNamedRefactoringAsync("Remove and sort usings");
                break;
            case "refactor.changeSignature":
                _ = _editorHost.RequestChangeSignatureAsync();
                break;
            case "refactor.safeDelete":
                _ = _editorHost.RequestSafeDeleteAsync();
                break;
            case "editor.formatDocument":
                OnFormatDocumentClicked(sender, e);
                break;
            case "editor.codeCleanup":
                _ = _editorHost.RequestCodeCleanupAsync();
                break;
            default:
                return false;
        }

        e.Handled = true;
        return true;
    }

    private static string? FormatKeyGesture(Key key, KeyModifiers mods)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt)
        {
            return null;
        }

        var parts = new List<string>(4);
        if (mods.HasFlag(KeyModifiers.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(KeyModifiers.Shift)) parts.Add("Shift");
        if (mods.HasFlag(KeyModifiers.Alt)) parts.Add("Alt");
        parts.Add(key == Key.OemPeriod ? "." : key.ToString());
        return string.Join('+', parts);
    }

    private async Task HandleFileMovedNamespaceSyncAsync(string oldPath, string newPath)
    {
        if (_languageProviders is null)
        {
            return;
        }

        var adjuster = _languageProviders.GetForFile(newPath)?.NamespaceMoveAdjuster;
        if (adjuster is null)
        {
            return;
        }

        var plan = await adjuster.PlanNamespaceAdjustAsync(oldPath, newPath, _workspaceContext?.RootPath, CancellationToken.None);
        if (plan.Count > 0)
        {
            await _editorHost.ApplyFileEditsListPublicAsync(plan, $"Adjust namespaces for moved '{Path.GetFileName(newPath)}'");
        }
    }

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

    private void OnFindClicked(object? sender, RoutedEventArgs e) =>
        _editorHost.OpenFindReplace(expandReplace: false);

    private void OnReplaceClicked(object? sender, RoutedEventArgs e) =>
        _editorHost.OpenFindReplace(expandReplace: true);

    private async void OnSearchEverywhereClicked(object? sender, RoutedEventArgs e)
    {
        if (_isSearchDialogOpen)
        {
            return;
        }

        var root = _workspaceContext?.RootPath;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            StatusBarText.Text = "Open a folder or solution to search across the codebase.";
            return;
        }

        _isSearchDialogOpen = true;
        try
        {
            var dialog = new SearchEverywhereDialog(_searchService, root, _languageProviders);
            var selected = await dialog.ShowDialog<WorkspaceSearchResult?>(this);
            if (selected is null)
            {
                return;
            }

            await _editorHost.OpenFileAsync(selected.FilePath);
            if (selected.Line > 0)
            {
                _editorHost.Editor.GoToLine(selected.Line, Math.Max(1, selected.Column));
            }
        }
        finally
        {
            _isSearchDialogOpen = false;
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

        var preferences = new PreferencesWindow(_themeService, _uiSettings, _keybindings);
        await preferences.ShowDialog(this);
    }

    private void ApplyLocalization()
    {
        MenuFile.Header = Loc.Get("menu.file");
        MenuFileNewProject.Header = Loc.Get("menu.file.newProject");
        MenuFileOpenFolder.Header = Loc.Get("menu.file.openFolder");
        MenuFileCloseFolder.Header = Loc.Get("menu.file.closeFolder");
        MenuFileForceClearCache.Header = Loc.Get("menu.file.forceClearCache");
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

    private void UpdateSweaIndicator(SolutionHealthInfo health)
    {
        SweaIndicatorDot.IsVisible = true;
        var resourceKey = health.IsAnalyzing
            ? "Token.Diagnostic.Warning"
            : health.ErrorCount > 0
                ? "Token.Diagnostic.Error"
                : "Token.Syntax.String";
        SweaIndicatorDot.Bind(Border.BackgroundProperty, SweaIndicatorDot.GetResourceObservable(resourceKey));
        var tip = health.IsAnalyzing
            ? "Solution-wide analysis in progress..."
            : $"Solution analysis: {health.ErrorCount} error(s), {health.WarningCount} warning(s)";
        ToolTip.SetTip(SweaIndicatorDot, tip);
        if (!health.IsAnalyzing)
        {
            _errorListPanel.SetSolutionDiagnostics(health.Diagnostics);
        }
    }

    private void OnUiScaleChanged(object? sender, double scale) =>
        Dispatcher.UIThread.Post(() => ApplyScale(scale));

    private void ApplyScale(double scale) =>
        UiScaleHost.LayoutTransform = new ScaleTransform(scale, scale);

    protected override void OnClosed(EventArgs e)
    {
        Loc.LanguageChanged -= OnLanguageChanged;
        DetachPluginUiService();
        if (_workspaceContext is not null)
        {
            _workspaceContext.FilesChanged -= OnWorkspaceFilesChanged;
        }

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
