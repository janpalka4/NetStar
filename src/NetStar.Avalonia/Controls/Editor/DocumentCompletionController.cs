using Avalonia.Threading;
using NetStar.Core.Editor;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Editor;

/// <summary>
/// Koordinuje asynchronní auto-completion požadavky pro jeden <see cref="CodeEditorControl"/>.
/// Ruší předchozí běžící požadavky přes <see cref="CancellationTokenSource"/> a před zobrazením
/// ověřuje shodu verze dokumentu i pozice kurzoru.
/// </summary>
public sealed class DocumentCompletionController : IDisposable
{
    private static readonly TimeSpan AutoTriggerDebounce = TimeSpan.FromMilliseconds(60);

    private readonly CodeEditorControl _editor;
    private LanguageProviderRegistry? _registry;
    private CancellationTokenSource? _pendingCts;
    private bool _disposed;

    public DocumentCompletionController(CodeEditorControl editor)
    {
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        _editor.CompletionRequested += OnCompletionRequested;
    }

    public void Initialize(LanguageProviderRegistry? registry)
    {
        _registry = registry;
        CancelPending();
    }

    public void Reset()
    {
        CancelPending();
        _editor.HideCompletion();
    }

    private void OnCompletionRequested(object? sender, (TextDocument Document, int Position, bool IsExplicit) req)
    {
        if (_disposed || _registry is null)
        {
            return;
        }

        var provider = _registry.GetByLanguageId(req.Document.LanguageId)
                       ?? _registry.GetForFile(req.Document.FilePath);
        var completionProvider = provider?.CompletionProvider;
        if (completionProvider is null)
        {
            return;
        }

        CancelPending();
        var cts = new CancellationTokenSource();
        _pendingCts = cts;
        var token = cts.Token;
        var expectedVersion = req.Document.Version;
        var expectedPosition = req.Position;
        var delay = req.IsExplicit ? TimeSpan.Zero : AutoTriggerDebounce;

        _ = Task.Run(async () =>
        {
            try
            {
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, token).ConfigureAwait(false);
                }

                if (token.IsCancellationRequested || req.Document.Version != expectedVersion)
                {
                    return;
                }

                var items = await completionProvider
                    .GetCompletionsAsync(req.Document, expectedPosition, token)
                    .ConfigureAwait(false);

                if (token.IsCancellationRequested || req.Document.Version != expectedVersion)
                {
                    return;
                }

                Dispatcher.UIThread.Post(() =>
                {
                    if (!_disposed &&
                        !token.IsCancellationRequested &&
                        _editor.Document == req.Document &&
                        req.Document.Version == expectedVersion &&
                        _editor.CaretOffset == expectedPosition)
                    {
                        if (items.Count > 0)
                        {
                            _editor.SetCompletionItems(items);
                        }
                        else
                        {
                            _editor.HideCompletion();
                        }
                    }
                });
            }
            catch (OperationCanceledException)
            {
                // Zrušeno novým stiskem klávesy nebo zavřením popupu.
            }
            catch
            {
                // Chyba completion provideru nesmí shodit editor.
            }
        }, token);
    }

    private void CancelPending()
    {
        var cts = Interlocked.Exchange(ref _pendingCts, null);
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
        CancelPending();
        _editor.CompletionRequested -= OnCompletionRequested;
    }
}
