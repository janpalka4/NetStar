using NetStar.Plugin.CSharp.Debug;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

public sealed class CSharpPlugin : IPlugin
{
    private CSharpWorkspaceService? _workspaceService;
    private CSharpSolutionAnalyzer? _solutionAnalyzer;
    private IWorkspaceContext? _workspaceContext;
    private ICacheService? _cacheService;

    public string Id => "netstar.plugin.csharp";
    public string Name => "C# Language Support";
    public Version Version => new(0, 1, 0);

    public void Initialize(IPluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _workspaceService = new CSharpWorkspaceService();
        var syntaxHighlighter = new CSharpSyntaxHighlighter();
        var semanticHighlighter = new CSharpSemanticHighlightProvider(_workspaceService)
        {
            // Výchozí režim: jen běžné tokeny. Jakmile se dokončí Roslyn analýza řešení,
            // CSharpSolutionAnalyzer automaticky zapne sémantickou klasifikaci (třídy, typy, metody).
            EnableSemanticClassification = false
        };

        var diagnosticProvider = new CSharpDiagnosticProvider(_workspaceService)
        {
            // Syntaktické chyby běží okamžitě; sémantickou diagnostiku zapne CSharpSolutionAnalyzer
            // po dokončení analýzy řešení.
            EnableSemanticDiagnostics = false
        };

        var analysisCache = new CSharpAnalysisCache(context.Cache);
        _solutionAnalyzer = new CSharpSolutionAnalyzer(
            _workspaceService,
            analysisCache,
            context.Tasks,
            semanticHighlighter,
            diagnosticProvider);

        _workspaceContext = context.Workspace;
        if (_workspaceContext is not null)
        {
            _workspaceContext.WorkspaceOpened += OnWorkspaceOpened;
            _workspaceContext.WorkspaceClosed += OnWorkspaceClosed;
            _workspaceContext.FilesChanged += OnWorkspaceFilesChanged;

            if (!string.IsNullOrWhiteSpace(_workspaceContext.RootPath))
            {
                _solutionAnalyzer.StartAnalysis(_workspaceContext.RootPath);
            }
        }

        _cacheService = context.CacheService;
        if (_cacheService is not null)
        {
            _cacheService.CacheInvalidated += OnCacheInvalidated;
        }

        var completionProvider = new CSharpCompletionProvider(_workspaceService);
        var inlayHintProvider = new CSharpInlayHintProvider(_workspaceService);
        var signatureHelpProvider = new CSharpSignatureHelpProvider(_workspaceService);
        var codeActionProvider = new CSharpCodeActionProvider(_workspaceService);
        var callHierarchyProvider = new CSharpCallHierarchyProvider(_workspaceService);
        var symbolProvider = new CSharpDocumentSymbolProvider();
        var definitionProvider = new CSharpDefinitionProvider(_workspaceService);
        var implementationProvider = new CSharpImplementationProvider(_workspaceService);
        var referencesProvider = new CSharpReferencesProvider(_workspaceService);
        var renameProvider = new CSharpRenameProvider(_workspaceService);
        var cleanupProvider = new CSharpCodeCleanupProvider(_workspaceService);
        var changeSignatureProvider = new CSharpChangeSignatureProvider(_workspaceService);
        var safeDeleteProvider = new CSharpSafeDeleteProvider(_workspaceService);
        var structuralSelectionProvider = new CSharpStructuralSelectionProvider(_workspaceService);
        var provider = new CSharpLanguageProvider(
            syntaxHighlighter,
            semanticHighlighter,
            completionProvider,
            inlayHintProvider,
            signatureHelpProvider,
            codeActionProvider,
            diagnosticProvider,
            callHierarchyProvider,
            symbolProvider,
            definitionProvider,
            implementationProvider,
            referencesProvider,
            renameProvider: renameProvider,
            codeCleanupProvider: cleanupProvider,
            changeSignatureProvider: changeSignatureProvider,
            safeDeleteProvider: safeDeleteProvider,
            solutionAnalysisStatusProvider: _solutionAnalyzer,
            structuralSelectionProvider: structuralSelectionProvider);
        context.RegisterLanguageProvider(provider);
        context.RegisterLanguageProvider(new RazorLanguageProvider(syntaxHighlighter, completionProvider, _workspaceService, semanticHighlighter, diagnosticProvider, codeActionProvider));
        context.RegisterLaunchProvider(new DotNetLaunchProvider());
        context.RegisterDebugAdapterProvider(new NetCoreDbgAdapterProvider());
        context.RegisterCallHierarchyProvider(callHierarchyProvider);
        context.RegisterProjectTemplateProvider(new DotNetProjectTemplateProvider());
    }

    private void OnWorkspaceOpened(object? sender, string rootPath)
    {
        _solutionAnalyzer?.Reset();
        _solutionAnalyzer?.StartAnalysis(rootPath);
    }

    private void OnWorkspaceClosed(object? sender, EventArgs e)
    {
        _solutionAnalyzer?.Reset();
    }

    private void OnWorkspaceFilesChanged(object? sender, WorkspaceFilesChangedEventArgs e)
    {
        var root = _workspaceContext?.RootPath;
        if (!string.IsNullOrWhiteSpace(root))
        {
            _solutionAnalyzer?.HandleFileChanges(root, e);
        }
    }

    private void OnCacheInvalidated(object? sender, EventArgs e)
    {
        _solutionAnalyzer?.Reset();
        var root = _workspaceContext?.RootPath;
        if (!string.IsNullOrWhiteSpace(root))
        {
            _solutionAnalyzer?.StartAnalysis(root);
        }
    }

    public void Shutdown()
    {
        if (_workspaceContext is not null)
        {
            _workspaceContext.WorkspaceOpened -= OnWorkspaceOpened;
            _workspaceContext.WorkspaceClosed -= OnWorkspaceClosed;
            _workspaceContext.FilesChanged -= OnWorkspaceFilesChanged;
            _workspaceContext = null;
        }

        if (_cacheService is not null)
        {
            _cacheService.CacheInvalidated -= OnCacheInvalidated;
            _cacheService = null;
        }

        _solutionAnalyzer?.Dispose();
        _solutionAnalyzer = null;

        _workspaceService?.Dispose();
        _workspaceService = null;
    }
}
