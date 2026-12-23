using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using NetStar.Avalonia.Localization;
using NetStar.Avalonia.Themes;
using NetStar.Avalonia.Views;
using NetStar.Core.Caching;
using NetStar.Core.Commands;
using NetStar.Core.Debug;
using NetStar.Core.Diagnostics;
using NetStar.Core.Docking;
using NetStar.Core.Editor;
using NetStar.Core.Explorer;
using NetStar.Core.Launch;
using NetStar.Core.Localization;
using NetStar.Core.Plugins;
using NetStar.Core.Settings;
using NetStar.Core.Sql;
using NetStar.Core.Tasks;
using NetStar.Core.Themes;
using NetStar.Core.UI;
using NetStar.Core.Workspace;
using NetStar.Sdk;

namespace NetStar.Avalonia;

public partial class App : Application
{
    private AvaloniaThemeApplier? _themeApplier;
    private WorkspaceContext? _workspaceContext;
    private IReadOnlyList<LoadedPlugin> _loadedPlugins = [];

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Dispatcher.UIThread.UnhandledException += (_, e) =>
            CrashLogger.WriteCrashReport("Dispatcher.UIThread.UnhandledException", e.Exception, isTerminating: !e.Handled);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var appDataThemes = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "NetStar",
                "themes");

            var uiSettings = new UiSettingsService();
            var appDataLocales = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "NetStar",
                "locales");
            var localization = new LocalizationService([appDataLocales], uiSettings.Language);
            localization.LanguageChanged += (_, code) => uiSettings.SetLanguage(code);
            Loc.Initialize(localization);

            var themeService = new ThemeService([appDataThemes]);
            if (!string.IsNullOrWhiteSpace(uiSettings.ThemeId))
            {
                themeService.SetTheme(uiSettings.ThemeId);
            }

            themeService.ThemeChanged += (_, theme) => uiSettings.SetThemeId(theme.Id);
            _themeApplier = new AvaloniaThemeApplier(themeService);
            _themeApplier.Attach(this);

            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            var splash = new SplashWindow();
            desktop.MainWindow = splash;
            splash.Show();

            desktop.Exit += (_, _) =>
            {
                foreach (var plugin in _loadedPlugins)
                {
                    plugin.Instance.Shutdown();
                }

                _workspaceContext?.Dispose();
                _themeApplier?.Dispose();
            };

            _ = RunStartupFlowAsync(desktop, splash, themeService, uiSettings, localization);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task RunStartupFlowAsync(
        IClassicDesktopStyleApplicationLifetime desktop,
        SplashWindow splash,
        IThemeService themeService,
        UiSettingsService uiSettings,
        ILocalizationService localization)
    {
        var minSplashDelay = Task.Delay(800);
        var pluginsDir = Path.Combine(AppContext.BaseDirectory, "plugins");
        var loader = new PluginLoader();
        var commands = new CommandService();
        var cacheService = new CacheService(AppContext.BaseDirectory);
        var explorerService = new ExplorerService();
        var languageProviders = new LanguageProviderRegistry();
        var taskService = new BackgroundTaskService();
        var workspaceContext = new WorkspaceContext();
        _workspaceContext = workspaceContext;
        var launchService = new LaunchService();
        var debugService = new DebugService(launchService);
        var callHierarchyProviders = new List<ICallHierarchyProvider>();
        var projectTemplateService = new ProjectTemplateService();
        var databaseService = new DatabaseConnectionService();
        var pluginUiService = new PluginUiService();

        commands.Register(new UiScaleCommand("ui.scale.increase", "Zvětšit měřítko UI", "Ctrl+OemPlus", s => s.IncreaseScale(), uiSettings));
        commands.Register(new UiScaleCommand("ui.scale.decrease", "Zmenšit měřítko UI", "Ctrl+OemMinus", s => s.DecreaseScale(), uiSettings));
        commands.Register(new UiScaleCommand("ui.scale.reset", "Obnovit měřítko UI", "Ctrl+D0", s => s.ResetScale(), uiSettings));
        commands.Register(new ClearCacheCommand(cacheService));
        commands.Register(new BuildSolutionCommand(launchService));
        commands.Register(new RunLaunchProfileCommand(launchService));
        commands.Register(new StopLaunchProfileCommand(launchService));
        commands.Register(new StartOrContinueDebugCommand(debugService));
        commands.Register(new StartWithoutDebuggingCommand(launchService));
        commands.Register(new StopDebugCommand(debugService));
        commands.Register(new RestartDebugCommand(debugService));
        commands.Register(new PauseDebugCommand(debugService));
        commands.Register(new StepOverCommand(debugService));
        commands.Register(new StepIntoCommand(debugService));
        commands.Register(new StepOutCommand(debugService));
        commands.Register(new DeleteAllBreakpointsCommand(debugService.Breakpoints));

        var progress = new Progress<PluginLoadProgress>(p =>
            Dispatcher.UIThread.Post(() => splash.UpdateProgress(p)));

        IReadOnlyList<LoadedPlugin> loaded = [];
        try
        {
            loaded = await loader.LoadFromDirectoryAsync(pluginsDir, progress);
            foreach (var plugin in loaded)
            {
                var context = new HostPluginContext(
                    commands,
                    cacheService.GetPluginCache(plugin.Manifest.Id),
                    cacheService,
                    explorerService,
                    languageProviders,
                    localization,
                    taskService,
                    workspaceContext,
                    launchService,
                    debugService,
                    callHierarchyProviders,
                    projectTemplateService,
                    databaseService,
                    pluginUiService);
                plugin.Instance.Initialize(context);
            }
        }
        catch (Exception ex)
        {
            Dispatcher.UIThread.Post(() => splash.SetStatus(Loc.Format("splash.pluginLoadError", ex.Message), 100));
        }

        _loadedPlugins = loaded;

        await minSplashDelay;

        var recentService = new RecentSolutionsService();
        var welcome = new WelcomeWindow(themeService, uiSettings, recentService, loaded.Count, projectTemplateService);
        desktop.MainWindow = welcome;
        welcome.Show();
        splash.Close();

        var result = await welcome.ResultTask;
        if (result is null)
        {
            desktop.Shutdown();
            return;
        }

        try
        {
            var dockLayout = new DockLayoutService();
            var mainWindow = new MainWindow(
                themeService,
                explorerService,
                uiSettings,
                recentService,
                dockLayout,
                result,
                loaded,
                languageProviders,
                taskService,
                workspaceContext,
                cacheService,
                launchService,
                debugService,
                callHierarchyProviders,
                projectTemplateService,
                databaseService,
                pluginUiService);
            desktop.MainWindow = mainWindow;
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            mainWindow.Show();
        }
        catch (Exception ex)
        {
            CrashLogger.WriteCrashReport("App.OpenMainWindow", ex, isTerminating: true);
            Console.Error.WriteLine($"Failed to open MainWindow: {ex}");
            desktop.Shutdown(-1);
        }
    }

    private sealed class HostPluginContext(
        ICommandService commands,
        IPluginCache cache,
        ICacheService cacheService,
        ExplorerService explorerService,
        LanguageProviderRegistry languageProviders,
        ILocalizationService localization,
        IBackgroundTaskService tasks,
        IWorkspaceContext workspace,
        LaunchService launchService,
        DebugService debugService,
        List<ICallHierarchyProvider> callHierarchyProviders,
        ProjectTemplateService projectTemplateService,
        DatabaseConnectionService databaseService,
        PluginUiService pluginUiService) : IPluginContext
    {
        public ICommandService Commands { get; } = commands;
        public IPluginCache Cache { get; } = cache;
        public ICacheService? CacheService { get; } = cacheService;
        public ILocalizationService? Localization { get; } = localization;
        public IBackgroundTaskService? Tasks { get; } = tasks;
        public IWorkspaceContext? Workspace { get; } = workspace;
        public IDatabaseCatalogProvider? DatabaseCatalog { get; } = databaseService;
        public IUiService? Ui { get; } = pluginUiService;
        public ILaunchMonitor? Launch { get; } = launchService;

        public void RegisterLanguageProvider(ILanguageProvider provider)
        {
            languageProviders.Register(provider);
        }

        public void RegisterExplorerProvider(IExplorerProvider provider)
        {
            explorerService.Register(provider);
        }

        public void RegisterLaunchProvider(ILaunchProvider provider)
        {
            launchService.Register(provider);
        }

        public void RegisterDebugAdapterProvider(IDebugAdapterProvider provider)
        {
            debugService.Register(provider);
        }

        public void RegisterCallHierarchyProvider(ICallHierarchyProvider provider)
        {
            callHierarchyProviders.Add(provider);
        }

        public void RegisterProjectTemplateProvider(IProjectTemplateProvider provider)
        {
            projectTemplateService.Register(provider);
        }

        public void RegisterDatabaseProvider(IDatabaseProvider provider)
        {
            databaseService.Register(provider);
        }
    }
}
