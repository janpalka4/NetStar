using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Spouští asynchronní Roslyn analýzu celého řešení s inkrementálním diskovým cachováním
/// (<see cref="CSharpAnalysisCache"/>) a hlášením průběhu do stavového řádku přes <see cref="IBackgroundTaskService"/>.
/// </summary>
public sealed class CSharpSolutionAnalyzer : IDisposable
{
    public const string TaskId = "netstar.plugin.csharp.analysis";

    private readonly CSharpWorkspaceService _workspaceService;
    private readonly CSharpAnalysisCache? _cache;
    private readonly IBackgroundTaskService? _tasks;
    private readonly CSharpSemanticHighlightProvider _semanticHighlighter;
    private readonly CSharpDiagnosticProvider? _diagnosticProvider;
    private CancellationTokenSource? _activeCts;
    private bool _disposed;

    public bool IsAnalysisCompleted { get; private set; }
    public int LastAnalyzedFileCount { get; private set; }
    public int LastCacheHitCount { get; private set; }

    public CSharpSolutionAnalyzer(
        CSharpWorkspaceService workspaceService,
        CSharpAnalysisCache? cache,
        IBackgroundTaskService? tasks,
        CSharpSemanticHighlightProvider semanticHighlighter,
        CSharpDiagnosticProvider? diagnosticProvider = null)
    {
        _workspaceService = workspaceService ?? throw new ArgumentNullException(nameof(workspaceService));
        _cache = cache;
        _tasks = tasks;
        _semanticHighlighter = semanticHighlighter ?? throw new ArgumentNullException(nameof(semanticHighlighter));
        _diagnosticProvider = diagnosticProvider;
    }

    public void StartAnalysis(string solutionRoot)
    {
        if (_disposed || string.IsNullOrWhiteSpace(solutionRoot))
        {
            return;
        }

        CancelActiveAnalysis();
        var cts = new CancellationTokenSource();
        _activeCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await AnalyzeAsync(solutionRoot, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                _tasks?.Cancel(TaskId);
            }
            catch (Exception ex)
            {
                _tasks?.Fail(TaskId, ex.Message);
            }
        }, token);
    }

    public async Task AnalyzeAsync(string solutionRoot, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(solutionRoot);
        cancellationToken.ThrowIfCancellationRequested();

        IsAnalysisCompleted = false;
        _tasks?.Report(new BackgroundTaskInfo(
            TaskId,
            "Roslyn",
            "Scanning solution...",
            Completed: 0,
            Total: null));

        _tasks?.Report(new BackgroundTaskInfo(
            TaskId,
            "Roslyn",
            "Loading references...",
            Completed: 0,
            Total: null));

        var packageRefs = ProjectAssetsReferenceLoader.DiscoverReferenceAssemblies(solutionRoot);
        if (packageRefs.Count > 0)
        {
            _workspaceService.SetAdditionalReferences(packageRefs);
        }

        _workspaceService.SyncProjectContext(solutionRoot);

        var csFiles = CSharpAnalysisCache.DiscoverCSharpFiles(solutionRoot);
        var total = csFiles.Count;

        AnalysisCacheManifest? manifest = null;
        if (_cache is not null)
        {
            var fingerprint = CSharpAnalysisCache.ComputeSolutionFingerprint(solutionRoot);
            manifest = await _cache.LoadOrCreateAsync(solutionRoot, fingerprint, cancellationToken).ConfigureAwait(false);
        }

        var nextFiles = new Dictionary<string, CachedFileEntry>(StringComparer.OrdinalIgnoreCase);
        var analyzedCount = 0;
        var cacheHitCount = 0;

        for (var i = 0; i < total; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var filePath = csFiles[i];
            var relative = Path.GetRelativePath(solutionRoot, filePath).Replace('\\', '/');

            string text;
            try
            {
                text = await File.ReadAllTextAsync(filePath, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            var contentHash = CSharpAnalysisCache.ComputeContentHash(text);
            var roslynDoc = _workspaceService.SyncFileFromDisk(filePath, text);

            if (manifest is not null &&
                manifest.Files.TryGetValue(relative, out var cached) &&
                string.Equals(cached.ContentHash, contentHash, StringComparison.Ordinal))
            {
                nextFiles[relative] = cached;
                cacheHitCount++;
            }
            else
            {
                var entry = new CachedFileEntry { ContentHash = contentHash };
                var root = await roslynDoc.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
                if (root is not null)
                {
                    foreach (var node in root.DescendantNodes())
                    {
                        switch (node)
                        {
                            case TypeDeclarationSyntax typeDecl:
                                entry.DeclaredTypes.Add(typeDecl.Identifier.Text);
                                break;
                            case EnumDeclarationSyntax enumDecl:
                                entry.DeclaredTypes.Add(enumDecl.Identifier.Text);
                                break;
                            case DelegateDeclarationSyntax delegateDecl:
                                entry.DeclaredTypes.Add(delegateDecl.Identifier.Text);
                                break;
                            case MethodDeclarationSyntax methodDecl:
                                entry.DeclaredMethods.Add(methodDecl.Identifier.Text);
                                break;
                        }
                    }
                }

                nextFiles[relative] = entry;
                analyzedCount++;
            }

            _tasks?.Report(new BackgroundTaskInfo(
                TaskId,
                "Roslyn",
                $"{i + 1}/{total} ({Path.GetFileName(filePath)})",
                Completed: i + 1,
                Total: total));
        }

        if (_cache is not null && manifest is not null)
        {
            manifest.Files = nextFiles;
            await _cache.SaveAsync(manifest, cancellationToken).ConfigureAwait(false);
        }

        LastAnalyzedFileCount = analyzedCount;
        LastCacheHitCount = cacheHitCount;
        IsAnalysisCompleted = true;

        // Po dokončení analýzy zapneme rozšířené sémantické zvýrazňování (třídy, typy, metody)
        // i sémantickou diagnostiku a vyzveme otevřené editory k přebarvení.
        _semanticHighlighter.EnableSemanticClassification = true;
        if (_diagnosticProvider is not null)
        {
            _diagnosticProvider.EnableSemanticDiagnostics = true;
        }
        _semanticHighlighter.NotifyHighlightsInvalidated();

        _tasks?.Complete(TaskId, $"Analyzed {analyzedCount}, cached {cacheHitCount}");
    }

    public void CancelActiveAnalysis()
    {
        var cts = Interlocked.Exchange(ref _activeCts, null);
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            finally
            {
                cts.Dispose();
            }
        }

        _tasks?.Cancel(TaskId);
    }

    public void Reset()
    {
        CancelActiveAnalysis();
        IsAnalysisCompleted = false;
        _semanticHighlighter.EnableSemanticClassification = false;
        if (_diagnosticProvider is not null)
        {
            _diagnosticProvider.EnableSemanticDiagnostics = false;
        }
        _workspaceService.ClearDocuments();
        _workspaceService.SetAdditionalReferences([]);
        _workspaceService.SyncProjectContext(null);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelActiveAnalysis();
    }
}
