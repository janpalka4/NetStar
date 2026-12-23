using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Spouští asynchronní Roslyn analýzu celého řešení s inkrementálním diskovým cachováním
/// (<see cref="CSharpAnalysisCache"/>) a hlášením průběhu do stavového řádku přes <see cref="IBackgroundTaskService"/>.
/// </summary>
public sealed class CSharpSolutionAnalyzer : IDisposable, ISolutionAnalysisStatusProvider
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

    public SolutionHealthInfo CurrentHealth { get; private set; } = new(0, 0, false);
    public event EventHandler<SolutionHealthInfo>? HealthChanged;

    private void ReportHealth(int errors, int warnings, bool isAnalyzing, IReadOnlyList<SolutionDiagnosticItem>? diagnostics = null)
    {
        CurrentHealth = new SolutionHealthInfo(errors, warnings, isAnalyzing, diagnostics);
        HealthChanged?.Invoke(this, CurrentHealth);
    }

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
        ReportHealth(0, 0, isAnalyzing: true);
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

        // Compute solution-wide error/warning count and diagnostics for the status bar SWEA dot & Error List.
        var errorCount = 0;
        var warningCount = 0;
        var solutionDiags = new List<SolutionDiagnosticItem>();
        try
        {
            var project = _workspaceService.CurrentSolution.Projects.FirstOrDefault();
            if (project is not null)
            {
                var compilation = await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
                if (compilation is not null)
                {
                    foreach (var diag in compilation.GetDiagnostics(cancellationToken))
                    {
                        if (diag.Severity is not (Microsoft.CodeAnalysis.DiagnosticSeverity.Error or Microsoft.CodeAnalysis.DiagnosticSeverity.Warning))
                        {
                            continue;
                        }

                        var sdkSev = diag.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error
                            ? NetStar.Sdk.DiagnosticSeverity.Error
                            : NetStar.Sdk.DiagnosticSeverity.Warning;
                        if (sdkSev == NetStar.Sdk.DiagnosticSeverity.Error) errorCount++;
                        else warningCount++;

                        if (solutionDiags.Count < 300 && diag.Location.IsInSource && diag.Location.SourceTree?.FilePath is { } path)
                        {
                            var lineSpan = diag.Location.GetLineSpan();
                            solutionDiags.Add(new SolutionDiagnosticItem(
                                path,
                                lineSpan.StartLinePosition.Line + 1,
                                lineSpan.StartLinePosition.Character + 1,
                                sdkSev,
                                diag.Id,
                                diag.GetMessage()));
                        }
                    }
                }
            }
        }
        catch
        {
            // Keep 0 counts if compilation diagnostics fail.
        }

        ReportHealth(errorCount, warningCount, isAnalyzing: false, solutionDiags);
        _tasks?.Complete(TaskId, $"Analyzed {analyzedCount}, cached {cacheHitCount}");
    }

    public void HandleFileChanges(string solutionRoot, WorkspaceFilesChangedEventArgs args)
    {
        if (_disposed || string.IsNullOrWhiteSpace(solutionRoot) || args is null)
        {
            return;
        }

        if (args.RequiresFullRescan)
        {
            StartAnalysis(solutionRoot);
            return;
        }

        if (args.Changes.Count == 0)
        {
            return;
        }

        var token = _activeCts?.Token ?? CancellationToken.None;
        _ = Task.Run(async () =>
        {
            try
            {
                await ApplyFileChangesAsync(solutionRoot, args.Changes, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Ignore cancelled incremental sync.
            }
            catch (Exception ex)
            {
                _tasks?.Fail(TaskId, ex.Message);
            }
        });
    }

    public async Task ApplyFileChangesAsync(
        string solutionRoot,
        IReadOnlyList<WorkspaceFileChange> changes,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(solutionRoot);
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.Count == 0)
        {
            return;
        }

        var requiresFullAnalysis = false;
        var requiresProjectContextSync = false;
        var updatedAny = false;

        foreach (var change in changes)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (IsProjectConfigFile(change.FullPath) ||
                (change.OldFullPath is not null && IsProjectConfigFile(change.OldFullPath)))
            {
                requiresFullAnalysis = true;
                break;
            }

            if (IsStubSourceFile(change.FullPath) ||
                (change.OldFullPath is not null && IsStubSourceFile(change.OldFullPath)))
            {
                requiresProjectContextSync = true;
            }

            switch (change.Kind)
            {
                case WorkspaceFileChangeKind.Deleted:
                    if (IsCSharpFile(change.FullPath))
                    {
                        if (_workspaceService.RemoveFileByPath(change.FullPath))
                        {
                            updatedAny = true;
                        }
                    }
                    else if (!Path.HasExtension(change.FullPath))
                    {
                        if (_workspaceService.RemoveFilesUnderDirectory(change.FullPath) > 0)
                        {
                            updatedAny = true;
                        }
                    }
                    break;

                case WorkspaceFileChangeKind.Renamed:
                    if (!string.IsNullOrWhiteSpace(change.OldFullPath) && IsCSharpFile(change.OldFullPath))
                    {
                        if (_workspaceService.RemoveFileByPath(change.OldFullPath))
                        {
                            updatedAny = true;
                        }
                    }

                    if (await TrySyncPathOrDirectoryAsync(change.FullPath, cancellationToken).ConfigureAwait(false))
                    {
                        updatedAny = true;
                    }
                    break;

                case WorkspaceFileChangeKind.Created:
                case WorkspaceFileChangeKind.Changed:
                    if (await TrySyncPathOrDirectoryAsync(change.FullPath, cancellationToken).ConfigureAwait(false))
                    {
                        updatedAny = true;
                    }
                    break;
            }
        }

        if (requiresFullAnalysis)
        {
            StartAnalysis(solutionRoot);
            return;
        }

        if (requiresProjectContextSync)
        {
            _workspaceService.SyncProjectContext(solutionRoot);
            updatedAny = true;
        }

        if (updatedAny)
        {
            _semanticHighlighter.NotifyHighlightsInvalidated();
        }
    }

    private async Task<bool> TrySyncPathOrDirectoryAsync(string fullPath, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return false;
        }

        if (Directory.Exists(fullPath))
        {
            var any = false;
            var csFiles = CSharpAnalysisCache.DiscoverCSharpFiles(fullPath);
            foreach (var csFile in csFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await TrySyncSingleCSharpFileAsync(csFile, cancellationToken).ConfigureAwait(false))
                {
                    any = true;
                }
            }

            return any;
        }

        if (!IsCSharpFile(fullPath) || !File.Exists(fullPath))
        {
            return false;
        }

        return await TrySyncSingleCSharpFileAsync(fullPath, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> TrySyncSingleCSharpFileAsync(string filePath, CancellationToken cancellationToken)
    {
        try
        {
            var text = await File.ReadAllTextAsync(filePath, cancellationToken).ConfigureAwait(false);
            _workspaceService.SyncFileFromDisk(filePath, text);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsCSharpFile(string path) =>
        path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    private static bool IsStubSourceFile(string path) =>
        path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase);

    private static bool IsProjectConfigFile(string path)
    {
        var name = Path.GetFileName(path);
        return name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)
               || name.Equals("Directory.Build.props", StringComparison.OrdinalIgnoreCase)
               || name.Equals("Directory.Packages.props", StringComparison.OrdinalIgnoreCase)
               || name.Equals("project.assets.json", StringComparison.OrdinalIgnoreCase);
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
