using Avalonia.Threading;
using NetStar.Core.Editor;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Editor;

/// <summary>
/// Koordinuje asynchronní quick-fix požadavky (Alt+Enter), např. automatické doplnění chybějících <c>using</c>.
/// </summary>
public sealed class DocumentCodeActionController : IDisposable
{
    private readonly CodeEditorControl _editor;
    private LanguageProviderRegistry? _registry;
    private CancellationTokenSource? _pendingCts;
    private bool _disposed;

    public DocumentCodeActionController(CodeEditorControl editor)
    {
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        _editor.CodeActionsRequested += OnCodeActionsRequested;
    }

    public void Initialize(LanguageProviderRegistry? registry)
    {
        _registry = registry;
        CancelPending();
    }

    public void Reset()
    {
        CancelPending();
        _editor.HideCodeActions();
    }

    private void OnCodeActionsRequested(object? sender, (TextDocument Document, int Position) req)
    {
        if (_disposed || _registry is null)
        {
            return;
        }

        var codeActionProviders = _registry.GetCodeActionProviders(req.Document);
        if (codeActionProviders.Count == 0)
        {
            return;
        }

        CancelPending();
        var cts = new CancellationTokenSource();
        _pendingCts = cts;
        var token = cts.Token;
        var expectedVersion = req.Document.Version;
        var expectedPosition = req.Position;
        var (selStart, selEnd) = _editor.GetSelectionBoundsOrCaret();

        _ = Task.Run(async () =>
        {
            try
            {
                var merged = new List<CodeActionItem>();
                var seenTitles = new HashSet<(string Title, CodeActionScope Scope)>();

                foreach (var codeActionProvider in codeActionProviders)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var actions = selEnd > selStart
                            ? await codeActionProvider
                                .GetCodeActionsAsync(req.Document, selStart, selEnd, token)
                                .ConfigureAwait(false)
                            : await codeActionProvider
                                .GetCodeActionsAsync(req.Document, expectedPosition, token)
                                .ConfigureAwait(false);

                        foreach (var action in actions)
                        {
                            if (seenTitles.Add((action.Title, action.Scope)))
                            {
                                merged.Add(action);
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch
                    {
                        // Chyba jednoho pluginu nesmí zablokovat akce z ostatních pluginů.
                    }
                }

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
                        if (merged.Count > 0)
                        {
                            _editor.SetCodeActions(merged);
                        }
                        else
                        {
                            _editor.HideCodeActions();
                        }
                    }
                });
            }
            catch (OperationCanceledException)
            {
                // Zrušeno novým požadavkem.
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
        _editor.CodeActionsRequested -= OnCodeActionsRequested;
    }
}
