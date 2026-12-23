namespace NetStar.Sdk;

public interface IPlugin
{
    string Id { get; }
    string Name { get; }
    Version Version { get; }

    void Initialize(IPluginContext context);
    void Shutdown();
}

public interface IPluginContext
{
    ICommandService Commands { get; }
    IPluginCache Cache { get; }
    ICacheService? CacheService => null;
    ILocalizationService? Localization => null;
    IBackgroundTaskService? Tasks => null;
    IWorkspaceContext? Workspace => null;
    IDatabaseCatalogProvider? DatabaseCatalog => null;
    IUiService? Ui => null;
    ILaunchMonitor? Launch => null;

    void RegisterLanguageProvider(ILanguageProvider provider);
    void RegisterExplorerProvider(IExplorerProvider provider);
    void RegisterLaunchProvider(ILaunchProvider provider) { }
    void RegisterDebugAdapterProvider(IDebugAdapterProvider provider) { }
    void RegisterCallHierarchyProvider(ICallHierarchyProvider provider) { }
    void RegisterProjectTemplateProvider(IProjectTemplateProvider provider) { }
    void RegisterDatabaseProvider(IDatabaseProvider provider) { }
}
