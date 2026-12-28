using Avalonia.Threading;
using NetStar.Core.Editor;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Editor;

/// <summary>
/// Koordinuje dvouvrstvé zvýrazňování syntaxe pro jeden <see cref="CodeEditorControl"/>:
/// <list type="number">
/// <item><description><b>Vrstva 0 (Base)</b>: okamžitý synchronní lexer z <see cref="ILanguageProvider.SyntaxHighlightProvider"/>.</description></item>
/// <item><description><b>Vrstva 1 (Override)</b>: asynchronní, debounced analýza z <see cref="ILanguageProvider.SemanticHighlightProvider"/> (např. Roslyn).</description></item>
/// </list>
/// </summary>
public sealed class DocumentHighlighter : IDisposable
{
    private static readonly TimeSpan SemanticDebounceDelay = TimeSpan.FromMilliseconds(120);

    private readonly CodeEditorControl _editor;
    private LanguageProviderRegistry? _registry;
    private TextDocument? _document;
    private ILanguageProvider? _provider;
    private IReadOnlyList<HighlightSpan> _lastSemanticSpans = [];
    private IReadOnlyList<InlayHint> _lastInlayHints = [];
    private IReadOnlyList<DiagnosticItem> _lastDiagnostics = [];
    private CancellationTokenSource? _pendingSemanticCts;
    private bool _disposed;

    public DocumentHighlighter(CodeEditorControl editor)
    {
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
    }

    public void Initialize(LanguageProviderRegistry? registry)
    {
        if (_registry is not null)
        {
            _registry.ProviderRegistered -= OnProviderRegistered;
        }

        _registry = registry;
        if (_registry is not null)
        {
            _registry.ProviderRegistered += OnProviderRegistered;
        }

        ResolveProviderAndRefresh();
    }

    public void AttachDocument(TextDocument? document)
    {
        if (_document is not null)
        {
            _document.ContentChanged -= OnDocumentContentChanged;
            _document.FilePathChanged -= OnDocumentFilePathChanged;
        }

        CancelPendingSemanticAnalysis();
        _document = document;
        _lastSemanticSpans = [];
        _lastInlayHints = [];
        _lastDiagnostics = [];

        if (_document is not null)
        {
            _document.ContentChanged += OnDocumentContentChanged;
            _document.FilePathChanged += OnDocumentFilePathChanged;
        }

        ResolveProviderAndRefresh();
    }

    private void OnDocumentFilePathChanged(object? sender, TextDocumentMetadataChangedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || _document is null || !ReferenceEquals(sender, _document))
            {
                return;
            }

            CancelPendingSemanticAnalysis();
            _lastSemanticSpans = [];
            _lastInlayHints = [];
            _lastDiagnostics = [];
            _editor.SetHighlightSpans(_document.Version, []);
            _editor.SetInlayHints(_document.Version, []);
            _editor.SetDiagnostics(_document.Version, []);
            ResolveProviderAndRefresh();
        });
    }

    private void OnProviderRegistered(object? sender, ILanguageProvider provider)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed && _document is not null)
            {
                ResolveProviderAndRefresh();
            }
        });
    }

    private void OnDocumentContentChanged(object? sender, TextDocumentChangedEventArgs e)
    {
        if (_disposed || _document is null)
        {
            return;
        }

        _lastSemanticSpans = HighlightSpanMerger.ShiftForEdit(
            _lastSemanticSpans,
            e.Offset,
            e.RemovedLength,
            e.InsertedLength);

        _lastInlayHints = ShiftInlayHintsForEdit(
            _lastInlayHints,
            e.Offset,
            e.RemovedLength,
            e.InsertedLength);

        _lastDiagnostics = ShiftDiagnosticsForEdit(
            _lastDiagnostics,
            e.Offset,
            e.RemovedLength,
            e.InsertedLength);

        RefreshHighlights(_document);
    }

    private void ResolveProviderAndRefresh()
    {
        if (_provider?.SemanticHighlightProvider is not null)
        {
            _provider.SemanticHighlightProvider.HighlightsInvalidated -= OnSemanticHighlightsInvalidated;
        }

        if (_document is null || _registry is null)
        {
            _provider = null;
            return;
        }

        _provider = _registry.GetForDocument(_document);

        if (_provider is null)
        {
            _editor.SetHighlightSpans(_document.Version, []);
            _editor.SetInlayHints(_document.Version, []);
            _editor.SetDiagnostics(_document.Version, []);
            return;
        }

        if (_provider.SemanticHighlightProvider is not null)
        {
            _provider.SemanticHighlightProvider.HighlightsInvalidated += OnSemanticHighlightsInvalidated;
        }

        RefreshHighlights(_document);
    }

    private void OnSemanticHighlightsInvalidated(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed && _document is not null && _provider is not null)
            {
                RefreshHighlights(_document);
            }
        });
    }

    private void RefreshHighlights(TextDocument document)
    {
        CancelPendingSemanticAnalysis();

        var provider = _provider;
        if (provider is null)
        {
            return;
        }

        // Vrstva 0: okamžité syntaktické zvýraznění přes celý řetězec BaseLanguageId -> primary provider.
        // Např. SCSS rozšiřuje CSS, budoucí C# provider pro .csproj rozšíří XML základ.
        // Zachováme posunuté předchozí sémantické spany, aby třídy a metody neproblikávaly bíle.
        IReadOnlyList<HighlightSpan> baseSpans = [];
        var chain = _registry is not null ? _registry.GetHighlightChain(provider) : [provider];
        for (var i = 0; i < chain.Count; i++)
        {
            var layer = chain[i];
            if (layer.SyntaxHighlightProvider is null)
            {
                continue;
            }

            try
            {
                var layerSpans = HighlightSpanMerger.Normalize(layer.SyntaxHighlightProvider.GetSyntaxHighlights(document));
                baseSpans = baseSpans.Count == 0
                    ? layerSpans
                    : HighlightSpanMerger.Merge(baseSpans, layerSpans);
            }
            catch
            {
                // Chyba v pluginu nesmí shodit editor.
            }
        }

        if (baseSpans.Count > 0 || chain.Any(c => c.SyntaxHighlightProvider is not null))
        {
            var immediate = _lastSemanticSpans.Count > 0
                ? HighlightSpanMerger.Merge(baseSpans, _lastSemanticSpans)
                : baseSpans;
            _editor.SetHighlightSpans(document.Version, immediate);
        }

        if (_lastInlayHints.Count > 0)
        {
            _editor.SetInlayHints(document.Version, _lastInlayHints);
        }

        if (_lastDiagnostics.Count > 0)
        {
            _editor.SetDiagnostics(document.Version, _lastDiagnostics);
        }

        // Vrstva 1: asynchronní sémantická / Roslyn analýza s debounce a cancellation.
        var semanticProvider = provider.SemanticHighlightProvider;
        var inlayHintProvider = provider.InlayHintProvider;
        var diagnosticProvider = provider.DiagnosticProvider;
        if (semanticProvider is null && inlayHintProvider is null && diagnosticProvider is null)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _pendingSemanticCts = cts;
        var token = cts.Token;
        var expectedVersion = document.Version;
        var snapshotBase = baseSpans;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(SemanticDebounceDelay, token).ConfigureAwait(false);
                if (token.IsCancellationRequested || _document != document || document.Version != expectedVersion)
                {
                    return;
                }

                if (semanticProvider is not null)
                {
                    var result = await semanticProvider.GetHighlightsAsync(document, token).ConfigureAwait(false);
                    if (token.IsCancellationRequested || result.DocumentVersion != expectedVersion)
                    {
                        return;
                    }

                    var merged = HighlightSpanMerger.Merge(snapshotBase, result.Spans);
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!_disposed &&
                            !token.IsCancellationRequested &&
                            _document == document &&
                            document.Version == result.DocumentVersion)
                        {
                            _lastSemanticSpans = result.Spans;
                            _editor.SetHighlightSpans(result.DocumentVersion, merged);
                        }
                    });
                }

                if (inlayHintProvider is not null)
                {
                    var hintResult = await inlayHintProvider.GetInlayHintsAsync(document, token).ConfigureAwait(false);
                    if (token.IsCancellationRequested || hintResult.DocumentVersion != expectedVersion)
                    {
                        return;
                    }

                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!_disposed &&
                            !token.IsCancellationRequested &&
                            _document == document &&
                            document.Version == hintResult.DocumentVersion)
                        {
                            _lastInlayHints = hintResult.Hints;
                            _editor.SetInlayHints(hintResult.DocumentVersion, hintResult.Hints);
                        }
                    });
                }

                if (diagnosticProvider is not null)
                {
                    var diagResult = await diagnosticProvider.GetDiagnosticsAsync(document, token).ConfigureAwait(false);
                    if (token.IsCancellationRequested || diagResult.DocumentVersion != expectedVersion)
                    {
                        return;
                    }

                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!_disposed &&
                            !token.IsCancellationRequested &&
                            _document == document &&
                            document.Version == diagResult.DocumentVersion)
                        {
                            _lastDiagnostics = diagResult.Diagnostics;
                            _editor.SetDiagnostics(diagResult.DocumentVersion, diagResult.Diagnostics);
                        }
                    });
                }
            }
            catch (OperationCanceledException)
            {
                // Zrušeno novou úpravou nebo zavřením dokumentu.
            }
            catch
            {
                // Chyba pluginu během analýzy na pozadí nesmí shodit aplikaci.
            }
        }, token);
    }

    private static IReadOnlyList<DiagnosticItem> ShiftDiagnosticsForEdit(
        IReadOnlyList<DiagnosticItem> diagnostics,
        int editOffset,
        int removedLength,
        int insertedLength)
    {
        if (diagnostics.Count == 0)
        {
            return [];
        }

        var editEnd = editOffset + removedLength;
        var delta = insertedLength - removedLength;
        var result = new List<DiagnosticItem>(diagnostics.Count);

        for (var i = 0; i < diagnostics.Count; i++)
        {
            var diag = diagnostics[i];
            var diagEnd = diag.Start + diag.Length;
            if (diagEnd <= editOffset)
            {
                result.Add(diag);
            }
            else if (diag.Start >= editEnd)
            {
                var shifted = diag.Start + delta;
                if (shifted >= 0)
                {
                    result.Add(diag with { Start = shifted });
                }
            }
        }

        return result;
    }

    private static IReadOnlyList<InlayHint> ShiftInlayHintsForEdit(
        IReadOnlyList<InlayHint> hints,
        int editOffset,
        int removedLength,
        int insertedLength)
    {
        if (hints.Count == 0)
        {
            return [];
        }

        var editEnd = editOffset + removedLength;
        var delta = insertedLength - removedLength;
        var result = new List<InlayHint>(hints.Count);

        for (var i = 0; i < hints.Count; i++)
        {
            var hint = hints[i];
            if (hint.Position <= editOffset)
            {
                result.Add(hint);
            }
            else if (hint.Position >= editEnd)
            {
                var shifted = hint.Position + delta;
                if (shifted >= 0)
                {
                    result.Add(new InlayHint(shifted, hint.Label));
                }
            }
        }

        return result;
    }

    private void CancelPendingSemanticAnalysis()
    {
        var cts = Interlocked.Exchange(ref _pendingSemanticCts, null);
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
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelPendingSemanticAnalysis();

        if (_provider?.SemanticHighlightProvider is not null)
        {
            _provider.SemanticHighlightProvider.HighlightsInvalidated -= OnSemanticHighlightsInvalidated;
        }

        if (_document is not null)
        {
            _document.ContentChanged -= OnDocumentContentChanged;
            _document.FilePathChanged -= OnDocumentFilePathChanged;
            _document = null;
        }

        if (_registry is not null)
        {
            _registry.ProviderRegistered -= OnProviderRegistered;
            _registry = null;
        }
    }
}
