using Avalonia.Threading;
using NetStar.Core.Editor;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Editor;

/// <summary>
/// Koordinuje asynchronní signature help požadavky (zobrazení parametrů metody/konstruktoru)
/// pro jeden <see cref="CodeEditorControl"/>.
/// </summary>
public sealed class DocumentSignatureHelpController : IDisposable
{
    private readonly CodeEditorControl _editor;
    private LanguageProviderRegistry? _registry;
    private CancellationTokenSource? _pendingCts;
    private bool _disposed;

    public DocumentSignatureHelpController(CodeEditorControl editor)
    {
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        _editor.SignatureHelpRequested += OnSignatureHelpRequested;
    }

    public void Initialize(LanguageProviderRegistry? registry)
    {
        _registry = registry;
        CancelPending();
    }

    public void Reset()
    {
        CancelPending();
        _editor.HideSignatureHelp();
    }

    private void OnSignatureHelpRequested(object? sender, (TextDocument Document, int Position) req)
    {
        if (_disposed || _registry is null)
        {
            return;
        }

        var provider = _registry.GetByLanguageId(req.Document.LanguageId)
                       ?? _registry.GetForFile(req.Document.FilePath);
        var signatureHelpProvider = provider?.SignatureHelpProvider;
        if (signatureHelpProvider is null)
        {
            return;
        }

        CancelPending();
        var cts = new CancellationTokenSource();
        _pendingCts = cts;
        var token = cts.Token;
        var expectedVersion = req.Document.Version;
        var expectedPosition = req.Position;

        _ = Task.Run(async () =>
        {
            try
            {
                var result = await signatureHelpProvider
                    .GetSignatureHelpAsync(req.Document, expectedPosition, token)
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
                        _editor.SetSignatureHelp(result);
                    }
                });
            }
            catch (OperationCanceledException)
            {
                // Zrušeno novým vstupem.
            }
            catch
            {
                // Chyba pluginu nesmí shodit editor.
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
        _editor.SignatureHelpRequested -= OnSignatureHelpRequested;
    }
}
