using Microsoft.CodeAnalysis;
using NetStar.Sdk;
using RoslynSeverity = Microsoft.CodeAnalysis.DiagnosticSeverity;
using SdkSeverity = NetStar.Sdk.DiagnosticSeverity;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Roslyn diagnostický provider (<see cref="IDiagnosticProvider"/>) pro průběžné zvýrazňování chyb a varování během psaní.
/// Syntaktické chyby hlásí okamžitě; sémantickou diagnostiku (<see cref="EnableSemanticDiagnostics"/>) zapíná
/// <see cref="CSharpSolutionAnalyzer"/> po dokončení načtení řešení, aby nevznikaly falešné chyby u neúplného workspace.
/// </summary>
public sealed class CSharpDiagnosticProvider : IDiagnosticProvider
{
    private readonly CSharpWorkspaceService _workspaceService;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (int Version, bool Semantic, long WorkspaceGen, DiagnosticResult Result)> _resultCache = new(StringComparer.Ordinal);

    public bool EnableSemanticDiagnostics { get; set; }

    public CSharpDiagnosticProvider(CSharpWorkspaceService workspaceService)
    {
        _workspaceService = workspaceService ?? throw new ArgumentNullException(nameof(workspaceService));
    }

    public async Task<DiagnosticResult> GetDiagnosticsAsync(IDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var version = document.Version;
        var textLength = document.GetText().Length;
        var roslynDocument = _workspaceService.SyncDocument(document);
        var workspaceGen = _workspaceService.ChangeGeneration;

        if (!string.IsNullOrEmpty(document.Id) &&
            _resultCache.TryGetValue(document.Id, out var cached) &&
            cached.Version == version &&
            cached.Semantic == EnableSemanticDiagnostics &&
            cached.WorkspaceGen == workspaceGen)
        {
            return cached.Result;
        }

        var items = new List<DiagnosticItem>();
        var seen = new HashSet<(string Id, int Start, int Length, SdkSeverity Severity)>();
        var isScratch = IsScratchFile(document.FilePath);

        if (EnableSemanticDiagnostics && !isScratch)
        {
            var semanticModel = await roslynDocument.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
            if (semanticModel is not null)
            {
                AddDiagnostics(semanticModel.GetDiagnostics(cancellationToken: cancellationToken), textLength, items, seen);
                var semRoot = semanticModel.SyntaxTree.GetRoot(cancellationToken);
                AddNamespaceDiagnostic(semRoot, document.FilePath, textLength, items, seen);
                CSharpCleanCodeAnalyzer.Analyze(semRoot, semanticModel, document.FilePath, items, seen, textLength, cancellationToken);
                items.Sort(CompareDiagnostics);
                var semResult = new DiagnosticResult(version, items);
                if (!string.IsNullOrEmpty(document.Id))
                {
                    _resultCache[document.Id] = (version, EnableSemanticDiagnostics, workspaceGen, semResult);
                }

                return semResult;
            }
        }

        var syntaxTree = await roslynDocument.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false);
        if (syntaxTree is not null)
        {
            AddDiagnostics(syntaxTree.GetDiagnostics(cancellationToken), textLength, items, seen);
            if (!isScratch)
            {
                var synRoot = syntaxTree.GetRoot(cancellationToken);
                AddNamespaceDiagnostic(synRoot, document.FilePath, textLength, items, seen);
                CSharpCleanCodeAnalyzer.Analyze(synRoot, null, document.FilePath, items, seen, textLength, cancellationToken);
            }
        }

        items.Sort(CompareDiagnostics);
        var synResult = new DiagnosticResult(version, items);
        if (!string.IsNullOrEmpty(document.Id))
        {
            _resultCache[document.Id] = (version, EnableSemanticDiagnostics, workspaceGen, synResult);
        }

        return synResult;
    }

    private static void AddNamespaceDiagnostic(
        SyntaxNode root,
        string? filePath,
        int textLength,
        List<DiagnosticItem> target,
        HashSet<(string Id, int Start, int Length, SdkSeverity Severity)> seen)
    {
        var nsDiag = CSharpNamespaceHelper.GetNamespaceDiagnostic(root, filePath);
        if (nsDiag is null)
        {
            return;
        }

        var start = Math.Clamp(nsDiag.Start, 0, Math.Max(0, textLength));
        var length = Math.Clamp(nsDiag.Length, 0, Math.Max(0, textLength - start));
        var key = (nsDiag.Id, start, length, nsDiag.Severity);
        if (seen.Add(key))
        {
            target.Add(nsDiag with { Start = start, Length = length });
        }
    }

    private static bool IsScratchFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        var normalized = filePath.Replace('\\', '/');
        return normalized.Contains("/scratches/", StringComparison.OrdinalIgnoreCase);
    }

    private static void AddDiagnostics(
        IEnumerable<Diagnostic> roslynDiagnostics,
        int textLength,
        List<DiagnosticItem> target,
        HashSet<(string Id, int Start, int Length, SdkSeverity Severity)> seen)
    {
        foreach (var diag in roslynDiagnostics)
        {
            if (diag.Severity == RoslynSeverity.Hidden)
            {
                continue;
            }

            var severity = MapSeverity(diag.Severity);
            var span = diag.Location.SourceSpan;
            var start = Math.Clamp(span.Start, 0, Math.Max(0, textLength));
            var maxLength = Math.Max(0, textLength - start);
            var length = Math.Clamp(span.Length, 0, maxLength);

            var key = (diag.Id, start, length, severity);
            if (!seen.Add(key))
            {
                continue;
            }

            target.Add(new DiagnosticItem(diag.Id, diag.GetMessage(), start, length, severity));
        }
    }

    private static SdkSeverity MapSeverity(RoslynSeverity severity) => severity switch
    {
        RoslynSeverity.Error => SdkSeverity.Error,
        RoslynSeverity.Warning => SdkSeverity.Warning,
        _ => SdkSeverity.Info
    };

    private static int CompareDiagnostics(DiagnosticItem a, DiagnosticItem b)
    {
        var startCmp = a.Start.CompareTo(b.Start);
        if (startCmp != 0)
        {
            return startCmp;
        }

        return b.Severity.CompareTo(a.Severity);
    }
}
