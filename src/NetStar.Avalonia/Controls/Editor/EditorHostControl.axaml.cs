using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NetStar.Avalonia.Controls.Debug;
using NetStar.Avalonia.Localization;
using NetStar.Core.Debug;
using NetStar.Core.Docking;
using NetStar.Core.Editor;
using NetStar.Core.Settings;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Editor;

public partial class EditorHostControl : UserControl
{
    private readonly List<TextDocument> _openDocuments = [];
    private readonly Dictionary<TextDocument, FileViewerKind> _viewerKinds = [];
    private readonly DocumentHighlighter _highlighter;
    private readonly DocumentCompletionController _completionController;
    private readonly DocumentSignatureHelpController _signatureHelpController;
    private readonly DocumentCodeActionController _codeActionController;
    private readonly DebugExceptionHelperPopup _exceptionHelperPopup = new();
    private DebugService? _debugService;
    private LanguageProviderRegistry? _languageProviders;
    private Func<string?>? _workspaceRootProvider;
    private TextDocument? _activeDocument;
    private bool _previewEnabled;
    private IReadOnlyList<DocumentSymbolItem> _navTypes = [];
    private bool _isUpdatingNavSelection;
    private CancellationTokenSource? _navRefreshCts;
    private CancellationTokenSource? _definitionCts;
    private CancellationTokenSource? _implementationCts;
    private CancellationTokenSource? _referencesCts;
    private readonly Stack<(string? FilePath, int Line, int Column)> _navigationBackStack = new();
    private bool _isNavigatingBack;
    private readonly Stack<RefactoringUndoTransaction> _refactoringUndoStack = new();
    private readonly Stack<SelectionRange> _structuralSelectionHistory = new();
    private CodeCleanupProfile _cleanupProfile = new();

    private sealed record RefactoringUndoTransaction(
        string Title,
        IReadOnlyList<(string FilePath, string PreviousText)> ModifiedFiles,
        string? RenamedFromPath = null,
        string? RenamedToPath = null,
        string? CreatedFilePath = null);

    public void AttachWorkspaceRootProvider(Func<string?> provider) => _workspaceRootProvider = provider;

    public void OpenFindReplace(bool expandReplace)
    {
        var selected = Editor.GetSelectedText();
        FindReplacePanel.Open(expandReplace, selected);
    }

    public CodeEditorControl EditorControl => Editor;
    public MinimapControl MinimapControl => Minimap;
    public TextDocument? ActiveDocument => _activeDocument;
    public IReadOnlyList<TextDocument> OpenDocuments => _openDocuments;
    public bool ShowTabBar { get; set; } = true;

    public void RefreshOpenDocumentTabs() => RebuildTabs();

    public event EventHandler<TextDocument?>? ActiveDocumentChanged;
    public event EventHandler<(int Line, int Column)>? CaretPositionChanged;
    public event EventHandler<TextDocument>? DocumentSaved;
    public event EventHandler<string>? StatusMessage;
    public event EventHandler<(TextDocument Document, DockZone Zone)>? DocumentDockRequested;
    public event EventHandler<string>? SendExceptionToStackTraceRequested;
    public event EventHandler? SqlRunRequested;
    public event EventHandler? SqlDescribeRequested;
    public event EventHandler? SqlCancelRequested;
    public event EventHandler? SqlFormatRequested;
    public event EventHandler<string>? ScratchRunRequested;
    private DispatcherTimer? _sqlSpinnerTimer;

    public EditorHostControl()
    {
        InitializeComponent();
        _highlighter = new DocumentHighlighter(Editor);
        _completionController = new DocumentCompletionController(Editor);
        _signatureHelpController = new DocumentSignatureHelpController(Editor);
        _codeActionController = new DocumentCodeActionController(Editor);

        Editor.ViewportChanged += (_, _) =>
        {
            Minimap.SetViewport(Editor.FirstVisibleLine, Editor.VisibleLineCount);
            RepositionExceptionHelper();
        };
        EditorOverlayCanvas.Children.Add(_exceptionHelperPopup);
        EditorOverlayCanvas.SizeChanged += (_, _) => RepositionExceptionHelper();
        _exceptionHelperPopup.LayoutUpdatedRequested += (_, _) => Dispatcher.UIThread.Post(RepositionExceptionHelper);
        _exceptionHelperPopup.SendToStackTraceExplorerRequested += (_, text) => SendExceptionToStackTraceRequested?.Invoke(this, text);
        ActiveDocumentChanged += (_, _) => UpdateExceptionHelperVisibility();
        FindReplacePanel.Attach(
            getWorkspaceRoot: () => _workspaceRootProvider?.Invoke(),
            getActiveDocument: () => _activeDocument,
            getOpenDocuments: () =>
            {
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var open in _openDocuments)
                {
                    if (!string.IsNullOrEmpty(open.FilePath))
                    {
                        map[open.FilePath] = open.GetText();
                    }
                }
                return map;
            },
            applyPendingReplacements: async pending =>
            {
                var previousActive = _activeDocument;
                foreach (var item in pending)
                {
                    var targetDoc = string.IsNullOrEmpty(item.FilePath)
                        ? _activeDocument
                        : _openDocuments.FirstOrDefault(d =>
                            string.Equals(d.FilePath, item.FilePath, StringComparison.OrdinalIgnoreCase));

                    if (targetDoc is null && !string.IsNullOrEmpty(item.FilePath))
                    {
                        await OpenFileAsync(item.FilePath);
                        targetDoc = _openDocuments.FirstOrDefault(d =>
                            string.Equals(d.FilePath, item.FilePath, StringComparison.OrdinalIgnoreCase));
                    }

                    targetDoc?.Replace(0, targetDoc.Length, item.UpdatedText);
                }

                if (previousActive is not null && _openDocuments.Contains(previousActive))
                {
                    ActivateDocument(previousActive);
                }
                RebuildTabs();
            },
            selectInActiveEditor: (offset, length) => Editor.SelectRange(offset, length),
            navigateToMatch: async (filePath, offset, length) =>
            {
                await OpenFileAsync(filePath);
                Editor.SelectRange(offset, length);
            });
        Editor.LineMarkersChanged += (_, markers) =>
            Minimap.SetLineMarkers(markers);
        Editor.CaretPositionChanged += (_, pos) =>
        {
            CaretPositionChanged?.Invoke(this, pos);
            SyncNavigationSelectionForLine(pos.Line);
            _ = RefreshInlineBlameAsync(_activeDocument, pos.Line);
        };
        Editor.DefinitionRequested += OnDefinitionRequested;
        Editor.ImplementationsRequested += OnImplementationsRequested;
        Editor.ReferencesRequested += OnReferencesRequested;
        Editor.NavigateBackRequested += OnNavigateBackRequested;
        Editor.MultiFileCodeActionRequested += OnMultiFileCodeActionRequested;
        Editor.ExpandSelectionRequested += async (_, _) => await ExpandStructuralSelectionAsync();
        Editor.ShrinkSelectionRequested += (_, _) => ShrinkStructuralSelection();
        Editor.SnippetExpander = (doc, offset) =>
            _languageProviders?.GetForDocument(doc)?.SnippetProvider?.TryExpand(doc, offset);
        Editor.ContextFlyout = BuildEditorContextMenu();
        Editor.SaveRequested += async (_, _) =>
        {
            var savedCount = await SaveAllDirtyDocumentsAsync();
            if (savedCount == 1)
            {
                StatusMessage?.Invoke(this, Loc.Format("status.fileSaved", _activeDocument?.DisplayName ?? "document"));
            }
            else if (savedCount > 1)
            {
                StatusMessage?.Invoke(this, $"Saved {savedCount} documents.");
            }
        };
        Editor.DocumentModified += (_, _) =>
        {
            RebuildTabs();
            if (_previewEnabled)
            {
                RefreshPreview();
            }

            ScheduleNavigationRefresh();
        };

        TypeNavComboBox.ItemTemplate = CreateNavItemTemplate();
        MemberNavComboBox.ItemTemplate = CreateNavItemTemplate();
        TypeNavComboBox.SelectionChanged += OnTypeNavSelectionChanged;
        MemberNavComboBox.SelectionChanged += OnMemberNavSelectionChanged;

        PreviewToggleButton.Click += (_, _) => TogglePreview();
        SqlRunButton.Click += (_, _) => SqlRunRequested?.Invoke(this, EventArgs.Empty);
        SqlDescribeButton.Click += (_, _) => SqlDescribeRequested?.Invoke(this, EventArgs.Empty);
        SqlCancelButton.Click += (_, _) => SqlCancelRequested?.Invoke(this, EventArgs.Empty);
        ScratchRunButton.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_activeDocument?.FilePath))
            {
                ScratchRunRequested?.Invoke(this, _activeDocument.FilePath);
            }
        };
        KeyDown += (_, e) =>
        {
            if (SqlToolbarBorder.IsVisible &&
                e.Key == global::Avalonia.Input.Key.F &&
                e.KeyModifiers == (global::Avalonia.Input.KeyModifiers.Alt | global::Avalonia.Input.KeyModifiers.Shift))
            {
                SqlFormatRequested?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
            }
        };

        Minimap.ScrollFractionRequested += (_, fraction) =>
            Editor.ScrollToFraction(fraction);
    }

    public void Initialize(
        IThemeService themeService,
        UiSettingsService uiSettings,
        Control? emptyState = null,
        LanguageProviderRegistry? languageProviders = null,
        DebugService? debugService = null)
    {
        Editor.Initialize(themeService, uiSettings);
        Editor.AttachDebugService(debugService);
        AttachDebugServiceForExceptionOverlay(debugService);
        Minimap.AttachThemeService(themeService);
        PreviewPane.AttachThemeService(themeService);
        EmptyStateHost.Content = emptyState;
        _languageProviders = languageProviders;
        _highlighter.Initialize(languageProviders);
        _completionController.Initialize(languageProviders);
        _signatureHelpController.Initialize(languageProviders);
        _codeActionController.Initialize(languageProviders);
    }

    private void AttachDebugServiceForExceptionOverlay(DebugService? debugService)
    {
        if (_debugService is not null)
        {
            _debugService.CurrentExceptionChanged -= OnDebugExceptionOverlayChanged;
            _debugService.ActiveFrameChanged -= OnDebugExceptionOverlayFrameChanged;
            _debugService.StateChanged -= OnDebugExceptionOverlayStateChanged;
        }

        _debugService = debugService;
        if (_debugService is not null)
        {
            _debugService.CurrentExceptionChanged += OnDebugExceptionOverlayChanged;
            _debugService.ActiveFrameChanged += OnDebugExceptionOverlayFrameChanged;
            _debugService.StateChanged += OnDebugExceptionOverlayStateChanged;
        }

        UpdateExceptionHelperVisibility();
    }

    private void OnDebugExceptionOverlayChanged(object? sender, DebugExceptionInfo? info) =>
        Dispatcher.UIThread.Post(UpdateExceptionHelperVisibility);

    private void OnDebugExceptionOverlayFrameChanged(object? sender, DebugStackFrame? frame) =>
        Dispatcher.UIThread.Post(UpdateExceptionHelperVisibility);

    private void OnDebugExceptionOverlayStateChanged(object? sender, DebugSessionState state)
    {
        if (state != DebugSessionState.Paused)
        {
            Dispatcher.UIThread.Post(() => _exceptionHelperPopup.Hide());
        }
    }

    private void UpdateExceptionHelperVisibility()
    {
        if (_debugService is null || _debugService.State != DebugSessionState.Paused || _activeDocument is null)
        {
            _exceptionHelperPopup.Hide();
            return;
        }

        var exception = _debugService.CurrentException;
        var frame = _debugService.ActiveFrame;
        if (exception is null ||
            frame is null ||
            string.IsNullOrWhiteSpace(frame.FilePath) ||
            frame.Line is not > 0 ||
            string.IsNullOrWhiteSpace(_activeDocument.FilePath) ||
            !string.Equals(Path.GetFullPath(frame.FilePath), Path.GetFullPath(_activeDocument.FilePath), StringComparison.OrdinalIgnoreCase))
        {
            _exceptionHelperPopup.Hide();
            return;
        }

        _exceptionHelperPopup.Show(_debugService, exception, frame.Line.Value);
        RepositionExceptionHelper();
    }

    private void RepositionExceptionHelper()
    {
        if (!_exceptionHelperPopup.IsOpen || _exceptionHelperPopup.ExceptionLine is not int line)
        {
            return;
        }

        var (leftX, topY, lineHeight) = Editor.GetLineAnchor(line);
        _exceptionHelperPopup.PositionRelativeToLine(
            leftX,
            topY,
            lineHeight,
            EditorOverlayCanvas.Bounds.Width,
            EditorOverlayCanvas.Bounds.Height);
    }

    public void SetSqlConnectionStatus(string text)
    {
        SqlConnectionStatusText.Text = text;
    }

    public void SetSqlBusy(bool isBusy)
    {
        SqlRunButton.IsEnabled = !isBusy;
        SqlDescribeButton.IsEnabled = !isBusy;
        SqlSpinnerHost.IsVisible = isBusy;
        SqlCancelButton.IsVisible = isBusy;

        if (isBusy)
        {
            if (_sqlSpinnerTimer is null)
            {
                _sqlSpinnerTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
                _sqlSpinnerTimer.Tick += (_, _) =>
                {
                    if (SqlSpinnerPath.RenderTransform is RotateTransform rt)
                    {
                        rt.Angle = (rt.Angle + 15) % 360;
                    }
                };
            }

            _sqlSpinnerTimer.Start();
        }
        else
        {
            _sqlSpinnerTimer?.Stop();
            if (SqlSpinnerPath.RenderTransform is RotateTransform rt)
            {
                rt.Angle = 0;
            }
        }
    }

    private void UpdateSqlToolbarVisibility(TextDocument? document)
    {
        var ext = Path.GetExtension(document?.FilePath)?.ToLowerInvariant();
        var isSql = ext is ".sql" or ".pgsql" or ".psql" or ".tsql" or ".plsql" or ".pks" or ".pkb" or ".mysql" or ".sqlite" or ".db2";
        var normalizedPath = document?.FilePath?.Replace('\\', '/') ?? string.Empty;
        var isCSharpScratch = ext == ".cs" && normalizedPath.Contains("/scratches/", StringComparison.OrdinalIgnoreCase);

        SqlToolbarBorder.IsVisible = isSql;
        ScratchToolbarBorder.IsVisible = isCSharpScratch;
        if (isSql || isCSharpScratch)
        {
            NavigationBarBorder.IsVisible = false;
        }
    }

    public async Task OpenFileAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return;
        }

        var existing = _openDocuments.FirstOrDefault(d =>
            string.Equals(d.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            ActivateDocument(existing);
            return;
        }

        var kind = FileViewerClassifier.Classify(filePath);
        if (kind is FileViewerKind.Image or FileViewerKind.Binary)
        {
            var placeholder = new TextDocument(string.Empty, filePath);
            _viewerKinds[placeholder] = kind;
            TrackDocument(placeholder);
            ActivateDocument(placeholder);
            StatusMessage?.Invoke(this, $"Opened {placeholder.DisplayName} ({kind})");
            return;
        }

        var document = await TextDocument.LoadFromFileAsync(filePath, cancellationToken);
        TrackDocument(document);
        ActivateDocument(document);
        StatusMessage?.Invoke(this, Loc.Format("status.fileOpened", document.DisplayName, document.LineCount));
    }

    public void OpenDocument(TextDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        TrackDocument(document);

        ActivateDocument(document);
    }

    private void TrackDocument(TextDocument document)
    {
        if (!_openDocuments.Contains(document))
        {
            _openDocuments.Add(document);
            document.FilePathChanged += OnDocumentFilePathChanged;
        }
    }

    private void OnDocumentFilePathChanged(object? sender, TextDocumentMetadataChangedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (sender is not TextDocument doc || !_openDocuments.Contains(doc))
            {
                return;
            }

            RebuildTabs();
            if (doc == _activeDocument)
            {
                var kind = _viewerKinds.TryGetValue(doc, out var k) ? k : FileViewerKind.Text;
                if (kind == FileViewerKind.Text)
                {
                    UpdatePreviewAvailability();
                    ScheduleNavigationRefresh(immediate: true);
                    UpdateSqlToolbarVisibility(doc);
                    _ = RefreshGitGutterAsync(doc);
                }
            }
        });
    }

    public void CloseDocument(TextDocument document)
    {
        DetachDocument(document);
    }

    public async Task RequestCloseDocumentAsync(TextDocument document)
    {
        if (!_openDocuments.Contains(document))
        {
            return;
        }

        if (document.IsDirty)
        {
            var owner = TopLevel.GetTopLevel(this) as Window;
            var choice = await ExplorerDialogs.ShowUnsavedChangesAsync(owner, [document.DisplayName]);
            if (choice == UnsavedChangesChoice.Cancel)
            {
                return;
            }

            if (choice == UnsavedChangesChoice.SaveAll)
            {
                await SaveDocumentAsync(document);
            }
        }

        DetachDocument(document);
    }

    public void DetachDocument(TextDocument document)
    {
        var index = _openDocuments.IndexOf(document);
        if (index < 0)
        {
            return;
        }

        _openDocuments.RemoveAt(index);
        document.FilePathChanged -= OnDocumentFilePathChanged;
        _viewerKinds.Remove(document);
        if (_activeDocument == document)
        {
            var next = _openDocuments.Count == 0
                ? null
                : _openDocuments[Math.Clamp(index - 1, 0, _openDocuments.Count - 1)];
            ActivateDocument(next);
        }
        else
        {
            RebuildTabs();
        }
    }

    public async Task SaveDocumentAsync(TextDocument document)
    {
        if (string.IsNullOrWhiteSpace(document.FilePath))
        {
            StatusMessage?.Invoke(this, Loc.Get("status.fileNoPath"));
            return;
        }

        await document.SaveAsync();
        var rootPath = _workspaceRootProvider?.Invoke();
        if (!string.IsNullOrWhiteSpace(rootPath) && !string.IsNullOrWhiteSpace(document.FilePath))
        {
            var history = new NetStar.Core.Workspace.LocalHistoryService(rootPath);
            _ = history.SaveSnapshotAsync(document.FilePath, document.GetText());
        }

        RebuildTabs();
        _ = RefreshGitGutterAsync(document);
        DocumentSaved?.Invoke(this, document);
        StatusMessage?.Invoke(this, Loc.Format("status.fileSaved", document.DisplayName));
    }

    public async Task<int> SaveAllDirtyDocumentsAsync()
    {
        var dirtyDocs = _openDocuments
            .Where(doc => doc.IsDirty && !string.IsNullOrWhiteSpace(doc.FilePath))
            .ToList();

        if (dirtyDocs.Count == 0)
        {
            return 0;
        }

        foreach (var doc in dirtyDocs)
        {
            await doc.SaveAsync();
            DocumentSaved?.Invoke(this, doc);
        }

        RebuildTabs();
        return dirtyDocs.Count;
    }

    public void ActivateDocument(TextDocument? document)
    {
        _activeDocument = document;
        var kind = document is not null && _viewerKinds.TryGetValue(document, out var k)
            ? k
            : FileViewerKind.Text;

        var isText = kind == FileViewerKind.Text;
        var isImage = kind == FileViewerKind.Image;
        var isBinary = kind == FileViewerKind.Binary;

        Editor.IsVisible = isText;
        Minimap.IsVisible = isText;
        ImageViewer.IsVisible = isImage;
        HexEditor.IsVisible = isBinary;

        if (isText)
        {
            Editor.SetDocument(document);
            Minimap.SetDocument(document);
            _highlighter.AttachDocument(document);
        }
        else
        {
            Editor.SetDocument(null);
            Minimap.SetDocument(null);
            _highlighter.AttachDocument(null);
            _exceptionHelperPopup.Hide();
            PreviewToggleButton.IsVisible = false;
            PreviewSplitter.IsVisible = false;
            PreviewPane.IsVisible = false;

            if (isImage && !string.IsNullOrWhiteSpace(document?.FilePath))
            {
                ImageViewer.LoadFile(document.FilePath);
            }
            else if (isBinary && !string.IsNullOrWhiteSpace(document?.FilePath))
            {
                HexEditor.LoadFile(document.FilePath);
            }
        }

        _completionController.Reset();
        _signatureHelpController.Reset();
        _codeActionController.Reset();

        var hasDoc = document is not null;
        TabBarBorder.IsVisible = ShowTabBar && _openDocuments.Count > 0;
        EditorArea.IsVisible = hasDoc;
        EmptyStateHost.IsVisible = !hasDoc;

        if (isText)
        {
            UpdatePreviewAvailability();
            ScheduleNavigationRefresh(immediate: true);
            UpdateSqlToolbarVisibility(document);
            _ = RefreshGitGutterAsync(document);
        }
        else
        {
            NavigationBarBorder.IsVisible = false;
            SqlToolbarBorder.IsVisible = false;
            ScratchToolbarBorder.IsVisible = false;
        }

        RebuildTabs();
        ActiveDocumentChanged?.Invoke(this, document);

        if (hasDoc)
        {
            if (isText) Editor.Focus();
            else if (isBinary) HexEditor.Focus();
        }
    }

    public void TogglePreview()
    {
        if (ResolvePreviewProvider() is null)
        {
            return;
        }

        _previewEnabled = !_previewEnabled;
        ApplyPreviewLayout();
        if (_previewEnabled)
        {
            RefreshPreview();
        }
    }

    private IDocumentPreviewProvider? ResolvePreviewProvider()
    {
        if (_activeDocument is null || _languageProviders is null)
        {
            return null;
        }

        return _languageProviders.GetForDocument(_activeDocument)?.PreviewProvider;
    }

    private void UpdatePreviewAvailability()
    {
        var hasPreview = ResolvePreviewProvider() is not null;
        PreviewToggleButton.IsVisible = hasPreview;
        if (!hasPreview)
        {
            _previewEnabled = false;
        }

        ApplyPreviewLayout();
        if (_previewEnabled)
        {
            RefreshPreview();
        }
        else
        {
            PreviewPane.Clear();
        }
    }

    private void ApplyPreviewLayout()
    {
        var showPreview = _previewEnabled && ResolvePreviewProvider() is not null;
        PreviewSplitter.IsVisible = showPreview;
        PreviewPane.IsVisible = showPreview;
        EditorArea.ColumnDefinitions[3].Width = showPreview
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0, GridUnitType.Pixel);
        PreviewToggleButton.Content = showPreview ? "Hide Preview" : "Preview";
    }

    private void RefreshPreview()
    {
        if (_activeDocument is null)
        {
            PreviewPane.Clear();
            return;
        }

        var provider = ResolvePreviewProvider();
        if (provider is null)
        {
            PreviewPane.Clear();
            return;
        }

        try
        {
            var preview = provider.BuildPreview(_activeDocument);
            PreviewPane.Render(preview);
        }
        catch
        {
            PreviewPane.Clear();
        }
    }

    private void RebuildTabs()
    {
        TabStrip.Children.Clear();
        TabBarBorder.IsVisible = ShowTabBar && _openDocuments.Count > 0;
        if (!ShowTabBar)
        {
            return;
        }

        foreach (var doc in _openDocuments)
        {
            var isActive = doc == _activeDocument;
            var labelText = doc.IsDirty ? $"{doc.DisplayName} •" : doc.DisplayName;

            var tabMenu = BuildDocumentMenu(doc);

            var titleButton = new Button
            {
                Content = new TextBlock
                {
                    Text = labelText,
                    FontSize = 12,
                    FontWeight = isActive ? FontWeight.Medium : FontWeight.Normal,
                    VerticalAlignment = VerticalAlignment.Center
                },
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(12, 6, 4, 6),
                VerticalAlignment = VerticalAlignment.Center,
                ContextFlyout = tabMenu
            };
            titleButton.Click += (_, _) => ActivateDocument(doc);

            var moreButton = new Button
            {
                Content = "⋮",
                Classes = { "ghost" },
                FontSize = 12,
                Padding = new Thickness(4, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Flyout = BuildDocumentMenu(doc)
            };
            ToolTip.SetTip(moreButton, Loc.Get("editor.dockTip"));

            var closeButton = new Button
            {
                Content = "×",
                Classes = { "ghost" },
                FontSize = 12,
                Padding = new Thickness(5, 2),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            closeButton.Click += (_, _) => _ = RequestCloseDocumentAsync(doc);

            var tabContent = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 2,
                Children = { titleButton, moreButton, closeButton }
            };

            var tabBorder = new Border
            {
                Child = tabContent,
                BorderThickness = new Thickness(0, 0, 1, isActive ? 2 : 0)
            };
            tabBorder.Bind(Border.BackgroundProperty, tabBorder.GetResourceObservable(isActive ? "Editor.Background" : "Theme.Card"));
            tabBorder.Bind(Border.BorderBrushProperty, tabBorder.GetResourceObservable("Theme.Border"));

            TabStrip.Children.Add(tabBorder);
        }
    }

    private MenuFlyout BuildDocumentMenu(TextDocument doc)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };

        void AddDockItem(string header, DockZone zone)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => DocumentDockRequested?.Invoke(this, (doc, zone));
            menu.Items.Add(item);
        }

        AddDockItem(Loc.Get("editor.dockLeft"), DockZone.Left);
        AddDockItem(Loc.Get("editor.dockRight"), DockZone.Right);
        AddDockItem(Loc.Get("editor.dockBottom"), DockZone.Bottom);
        menu.Items.Add(new Separator());
        AddDockItem(Loc.Get("editor.floatWindow"), DockZone.Floating);
        menu.Items.Add(new Separator());

        var closeItem = new MenuItem { Header = Loc.Get("editor.closeDocument") };
        closeItem.Click += (_, _) => _ = RequestCloseDocumentAsync(doc);
        menu.Items.Add(closeItem);

        return menu;
    }

    private sealed record NavSymbolOption(DocumentSymbolItem Symbol)
    {
        public string BadgeText => Symbol.Kind switch
        {
            DocumentSymbolKind.Class => "C",
            DocumentSymbolKind.Interface => "I",
            DocumentSymbolKind.Struct => "S",
            DocumentSymbolKind.Record => "R",
            DocumentSymbolKind.Enum => "E",
            DocumentSymbolKind.Delegate => "D",
            DocumentSymbolKind.Method => "M",
            DocumentSymbolKind.Constructor => "c",
            DocumentSymbolKind.Property => "P",
            DocumentSymbolKind.Event => "Ev",
            DocumentSymbolKind.Field => "F",
            _ => "•"
        };

        public string AccentToken => Symbol.Kind switch
        {
            DocumentSymbolKind.Class or DocumentSymbolKind.Struct or DocumentSymbolKind.Record => "Token.Syntax.Type",
            DocumentSymbolKind.Interface => "Token.Syntax.Keyword",
            DocumentSymbolKind.Enum => "Token.Syntax.Number",
            DocumentSymbolKind.Method or DocumentSymbolKind.Constructor or DocumentSymbolKind.Delegate => "Token.Syntax.Method",
            DocumentSymbolKind.Property => "Token.Syntax.Property",
            DocumentSymbolKind.Event => "Token.Diagnostic.Warning",
            DocumentSymbolKind.Field => "Token.Syntax.String",
            _ => "Theme.MutedForeground"
        };

        public string LineLabel => $":{Symbol.Line}";

        public override string ToString() => Symbol.Name;
    }

    private static IDataTemplate CreateNavItemTemplate() =>
        new FuncDataTemplate<NavSymbolOption>((option, _) =>
        {
            if (option is null)
            {
                return new Panel();
            }

            var badgeLabel = new TextBlock
            {
                Text = option.BadgeText,
                FontSize = 10,
                FontWeight = FontWeight.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            badgeLabel.Bind(TextBlock.ForegroundProperty, badgeLabel.GetResourceObservable(option.AccentToken));

            var badge = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = badgeLabel
            };
            badge.Bind(Border.BackgroundProperty, badge.GetResourceObservable("Theme.Secondary"));
            badge.Bind(Border.BorderBrushProperty, badge.GetResourceObservable(option.AccentToken));

            var nameText = new TextBlock
            {
                Text = option.Symbol.Name,
                FontSize = 12,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            nameText.Bind(TextBlock.ForegroundProperty, nameText.GetResourceObservable("Theme.Foreground"));

            var lineText = new TextBlock
            {
                Text = option.LineLabel,
                FontSize = 11,
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            lineText.Bind(TextBlock.ForegroundProperty, lineText.GetResourceObservable("Theme.MutedForeground"));

            var grid = new Grid
            {
                ColumnDefinitions = ColumnDefinitions.Parse("Auto,*,Auto"),
                Margin = new Thickness(0, 1)
            };
            Grid.SetColumn(badge, 0);
            Grid.SetColumn(nameText, 1);
            Grid.SetColumn(lineText, 2);
            grid.Children.Add(badge);
            grid.Children.Add(nameText);
            grid.Children.Add(lineText);

            return grid;
        });

    private static IReadOnlyList<DocumentSymbolItem> SortSymbolsAlphabetically(IReadOnlyList<DocumentSymbolItem> symbols) =>
        symbols
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Line)
            .Select(s => s.Children is { Count: > 0 }
                ? s with
                {
                    Children = s.Children
                        .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(c => c.Line)
                        .ToList()
                }
                : s)
            .ToList();

    private void ScheduleNavigationRefresh(bool immediate = false)
    {
        var previous = Interlocked.Exchange(ref _navRefreshCts, null);
        previous?.Cancel();
        previous?.Dispose();

        var doc = _activeDocument;
        var provider = doc is not null && _languageProviders is not null
            ? _languageProviders.GetForDocument(doc)?.DocumentSymbolProvider
            : null;

        if (doc is null || provider is null)
        {
            _navTypes = [];
            NavigationBarBorder.IsVisible = false;
            Editor.SetCodeLensItems(null);
            return;
        }

        var cts = new CancellationTokenSource();
        _navRefreshCts = cts;
        var token = cts.Token;
        var expectedVersion = doc.Version;

        _ = Task.Run(async () =>
        {
            try
            {
                if (!immediate)
                {
                    await Task.Delay(180, token).ConfigureAwait(false);
                }

                if (token.IsCancellationRequested || doc.Version != expectedVersion)
                {
                    return;
                }

                var symbols = await provider.GetSymbolsAsync(doc, token).ConfigureAwait(false);
                if (token.IsCancellationRequested || doc.Version != expectedVersion)
                {
                    return;
                }

                Dispatcher.UIThread.Post(() =>
                {
                    if (!token.IsCancellationRequested && _activeDocument == doc)
                    {
                        ApplyNavigationSymbols(symbols);
                    }
                });
            }
            catch (OperationCanceledException)
            {
                // Cancelled by newer edit or document switch.
            }
            catch
            {
                // Do not crash editor if symbol provider fails.
            }
        }, token);
    }

    private void ApplyNavigationSymbols(IReadOnlyList<DocumentSymbolItem> symbols)
    {
        var sorted = SortSymbolsAlphabetically(symbols);
        _navTypes = sorted;
        if (sorted.Count == 0)
        {
            NavigationBarBorder.IsVisible = false;
            Editor.SetCodeLensItems(null);
            return;
        }

        // Build CodeLens links above types and their members.
        var codeLens = new List<CodeLensItem>();
        foreach (var type in symbols)
        {
            if (type.Kind == DocumentSymbolKind.Interface)
            {
                codeLens.Add(new CodeLensItem(type.Line, type.Column, "Show implementations", type.Offset, CodeLensAction.Implementations));
                codeLens.Add(new CodeLensItem(type.Line, type.Column, "Show usages", type.Offset, CodeLensAction.References));
            }
            else if (type.Kind is DocumentSymbolKind.Class or DocumentSymbolKind.Struct or DocumentSymbolKind.Record)
            {
                codeLens.Add(new CodeLensItem(type.Line, type.Column, "Show usages", type.Offset, CodeLensAction.References));
            }

            if (type.Children is null)
            {
                continue;
            }

            foreach (var member in type.Children)
            {
                if (member.Kind is not (DocumentSymbolKind.Method or DocumentSymbolKind.Property or DocumentSymbolKind.Event))
                {
                    continue;
                }

                if (type.Kind == DocumentSymbolKind.Interface)
                {
                    codeLens.Add(new CodeLensItem(member.Line, member.Column, "Show implementations", member.Offset, CodeLensAction.Implementations));
                }

                codeLens.Add(new CodeLensItem(member.Line, member.Column, "Show usages", member.Offset, CodeLensAction.References));
            }
        }

        Editor.SetCodeLensItems(codeLens);

        _isUpdatingNavSelection = true;
        try
        {
            TypeNavComboBox.ItemsSource = sorted.Select(s => new NavSymbolOption(s)).ToList();
            NavigationBarBorder.IsVisible = true;
        }
        finally
        {
            _isUpdatingNavSelection = false;
        }

        var currentLine = _activeDocument is not null
            ? _activeDocument.GetLineFromOffset(Editor.CaretOffset) + 1
            : 1;
        SyncNavigationSelectionForLine(currentLine);
    }

    private void SyncNavigationSelectionForLine(int line)
    {
        if (_navTypes.Count == 0 || _isUpdatingNavSelection)
        {
            return;
        }

        var typeIndex = -1;
        for (var i = 0; i < _navTypes.Count; i++)
        {
            var t = _navTypes[i];
            if (line >= t.Line && line <= t.EndLine)
            {
                typeIndex = i;
                // Keep searching in case a nested type matches more tightly
            }
        }

        if (typeIndex < 0)
        {
            typeIndex = 0;
        }

        _isUpdatingNavSelection = true;
        try
        {
            if (TypeNavComboBox.SelectedIndex != typeIndex)
            {
                TypeNavComboBox.SelectedIndex = typeIndex;
                var children = _navTypes[typeIndex].Children ?? [];
                MemberNavComboBox.ItemsSource = children.Select(c => new NavSymbolOption(c)).ToList();
            }

            var members = _navTypes[typeIndex].Children ?? [];
            var memberIndex = -1;
            for (var i = 0; i < members.Count; i++)
            {
                if (line >= members[i].Line && line <= members[i].EndLine)
                {
                    memberIndex = i;
                    break;
                }
            }

            MemberNavComboBox.SelectedIndex = memberIndex;
        }
        finally
        {
            _isUpdatingNavSelection = false;
        }
    }

    private void OnTypeNavSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingNavSelection || TypeNavComboBox.SelectedItem is not NavSymbolOption option)
        {
            return;
        }

        _isUpdatingNavSelection = true;
        try
        {
            var children = option.Symbol.Children ?? [];
            MemberNavComboBox.ItemsSource = children.Select(c => new NavSymbolOption(c)).ToList();
            MemberNavComboBox.SelectedIndex = -1;
        }
        finally
        {
            _isUpdatingNavSelection = false;
        }

        PushNavigationHistory();
        Editor.GoToLine(option.Symbol.Line, option.Symbol.Column);
        Editor.Focus();
    }

    private void OnMemberNavSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingNavSelection || MemberNavComboBox.SelectedItem is not NavSymbolOption option)
        {
            return;
        }

        PushNavigationHistory();
        Editor.GoToLine(option.Symbol.Line, option.Symbol.Column);
        Editor.Focus();
    }

    private MenuFlyout BuildEditorContextMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.Pointer };

        var goToDef = new MenuItem { Header = "Go to Definition (Ctrl+Click)" };
        goToDef.Click += (_, _) =>
        {
            if (_activeDocument is not null)
            {
                OnDefinitionRequested(this, (_activeDocument, Editor.CaretOffset));
            }
        };
        menu.Items.Add(goToDef);

        var showImpl = new MenuItem { Header = "Show Implementations (Ctrl+F12)" };
        showImpl.Click += (_, _) =>
        {
            if (_activeDocument is not null)
            {
                OnImplementationsRequested(this, (_activeDocument, Editor.CaretOffset));
            }
        };
        menu.Items.Add(showImpl);

        var showUsages = new MenuItem { Header = "Show Usages (Ctrl+Shift+F12)" };
        showUsages.Click += (_, _) =>
        {
            if (_activeDocument is not null)
            {
                OnReferencesRequested(this, (_activeDocument, Editor.CaretOffset));
            }
        };
        menu.Items.Add(showUsages);

        menu.Items.Add(new Separator());

        var cutItem = new MenuItem { Header = "Cut (Ctrl+X)" };
        cutItem.Click += async (_, _) => await Editor.CutSelectionAsync();
        menu.Items.Add(cutItem);

        var copyItem = new MenuItem { Header = "Copy (Ctrl+C)" };
        copyItem.Click += async (_, _) => await Editor.CopySelectionAsync();
        menu.Items.Add(copyItem);

        var pasteItem = new MenuItem { Header = "Paste (Ctrl+V)" };
        pasteItem.Click += async (_, _) => await Editor.PasteAsync();
        menu.Items.Add(pasteItem);

        menu.Items.Add(new Separator());

        var renameItem = new MenuItem { Header = "Rename... (Ctrl+R, Ctrl+R / F2)" };
        renameItem.Click += async (_, _) => await RequestRenameAsync();
        menu.Items.Add(renameItem);

        var cleanupItem = new MenuItem { Header = "Code Cleanup... (Ctrl+K, Ctrl+E)" };
        cleanupItem.Click += async (_, _) => await RequestCodeCleanupAsync();
        menu.Items.Add(cleanupItem);

        var changeSigItem = new MenuItem { Header = "Change Signature... (Ctrl+R, Ctrl+O)" };
        changeSigItem.Click += async (_, _) => await RequestChangeSignatureAsync();
        menu.Items.Add(changeSigItem);

        var safeDeleteItem = new MenuItem { Header = "Safe Delete... (Alt+Delete)" };
        safeDeleteItem.Click += async (_, _) => await RequestSafeDeleteAsync();
        menu.Items.Add(safeDeleteItem);

        var undoRefactorItem = new MenuItem { Header = "Undo Last Refactoring (Ctrl+Shift+U)" };
        undoRefactorItem.Click += async (_, _) => await UndoLastRefactoringAsync();
        menu.Items.Add(undoRefactorItem);

        var localHistoryItem = new MenuItem { Header = "Local History..." };
        localHistoryItem.Click += async (_, _) => await ShowLocalHistoryAsync();
        menu.Items.Add(localHistoryItem);

        menu.Items.Add(new Separator());

        var conflictCurrent = new MenuItem { Header = "Merge Conflict: Accept Current" };
        conflictCurrent.Click += (_, _) => ResolveConflictAtCaret(0);
        menu.Items.Add(conflictCurrent);

        var conflictIncoming = new MenuItem { Header = "Merge Conflict: Accept Incoming" };
        conflictIncoming.Click += (_, _) => ResolveConflictAtCaret(1);
        menu.Items.Add(conflictIncoming);

        var conflictBoth = new MenuItem { Header = "Merge Conflict: Accept Both" };
        conflictBoth.Click += (_, _) => ResolveConflictAtCaret(2);
        menu.Items.Add(conflictBoth);

        var quickActionItem = new MenuItem { Header = "Quick Actions & Refactorings (Ctrl+. / Alt+Enter)" };
        quickActionItem.Click += (_, _) => Editor.TriggerCodeActions();
        menu.Items.Add(quickActionItem);

        return menu;
    }

    public async Task RequestRenameAsync()
    {
        if (_activeDocument is null || _languageProviders is null)
        {
            return;
        }

        var provider = _languageProviders.GetForDocument(_activeDocument)?.RenameProvider;
        if (provider is null)
        {
            StatusMessage?.Invoke(this, "Rename is not supported for this document.");
            return;
        }

        var pos = Editor.CaretOffset;
        var target = await provider.PrepareRenameAsync(_activeDocument, pos, CancellationToken.None);
        if (target is null)
        {
            StatusMessage?.Invoke(this, "No renameable symbol at cursor.");
            return;
        }

        var owner = TopLevel.GetTopLevel(this) as Window;
        var dialogResult = await RefactoringDialogs.ShowRenameDialogAsync(
            owner,
            target,
            name => !string.IsNullOrWhiteSpace(name) &&
                    (char.IsLetter(name[0]) || name[0] == '_') &&
                    name.All(c => char.IsLetterOrDigit(c) || c == '_'));
        if (dialogResult is null || string.Equals(dialogResult.NewName, target.SymbolName, StringComparison.Ordinal))
        {
            return;
        }

        var result = await provider.RenameAsync(_activeDocument, pos, dialogResult.NewName, dialogResult.RenameFile, CancellationToken.None);
        if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
        {
            StatusMessage?.Invoke(this, result.ErrorMessage);
            return;
        }

        var updatedCount = await ApplyFileEditsListAsync(result.FileEdits, $"Rename '{target.SymbolName}' to '{dialogResult.NewName}'",
            result.RenameFromFilePath, result.RenameToFilePath);

        if (!string.IsNullOrWhiteSpace(result.RenameFromFilePath) &&
            !string.IsNullOrWhiteSpace(result.RenameToFilePath) &&
            File.Exists(result.RenameFromFilePath) &&
            !File.Exists(result.RenameToFilePath))
        {
            try
            {
                File.Move(result.RenameFromFilePath, result.RenameToFilePath);
                var openDoc = _openDocuments.FirstOrDefault(d =>
                    string.Equals(d.FilePath, result.RenameFromFilePath, StringComparison.OrdinalIgnoreCase));
                if (openDoc is not null)
                {
                    openDoc.SetFilePath(result.RenameToFilePath);
                }

                RebuildTabs();
            }
            catch (Exception ex)
            {
                StatusMessage?.Invoke(this, $"Symbol renamed, but failed to rename file: {ex.Message}");
                return;
            }
        }

        StatusMessage?.Invoke(this, $"Renamed '{target.SymbolName}' to '{dialogResult.NewName}' ({updatedCount} file(s)).");
    }

    public async Task RequestCodeCleanupAsync()
    {
        if (_activeDocument is null || _languageProviders is null)
        {
            return;
        }

        var provider = _languageProviders.GetForDocument(_activeDocument)?.CodeCleanupProvider;
        if (provider is null)
        {
            StatusMessage?.Invoke(this, "Code cleanup is not supported for this document.");
            return;
        }

        var owner = TopLevel.GetTopLevel(this) as Window;
        LoadCleanupProfileFromWorkspace();
        var dialogResult = await RefactoringDialogs.ShowCleanupScopeDialogAsync(owner, _cleanupProfile);
        if (dialogResult is null)
        {
            return;
        }

        _cleanupProfile = dialogResult.Profile;
        SaveCleanupProfileToWorkspace();

        StatusMessage?.Invoke(this, $"Running code cleanup ({dialogResult.Scope})...");
        var edits = await provider.CleanupAsync(_activeDocument, dialogResult.Scope, new FormattingOptions(), dialogResult.Profile, CancellationToken.None);
        if (edits.Count == 0)
        {
            StatusMessage?.Invoke(this, "Code cleanup: no changes needed.");
            return;
        }

        var updated = await ApplyFileEditsListAsync(edits, $"Code Cleanup ({dialogResult.Scope})");
        StatusMessage?.Invoke(this, $"Code cleanup complete ({updated} file(s) updated).");
    }

    public async Task RequestChangeSignatureAsync()
    {
        if (_activeDocument is null || _languageProviders is null)
        {
            return;
        }

        var provider = _languageProviders.GetForDocument(_activeDocument)?.ChangeSignatureProvider;
        if (provider is null)
        {
            StatusMessage?.Invoke(this, "Change signature is not supported for this document.");
            return;
        }

        var pos = Editor.CaretOffset;
        var info = await provider.PrepareChangeSignatureAsync(_activeDocument, pos, CancellationToken.None);
        if (info is null)
        {
            StatusMessage?.Invoke(this, "Place cursor on a method or constructor to change its signature.");
            return;
        }

        var owner = TopLevel.GetTopLevel(this) as Window;
        var request = await RefactoringDialogs.ShowChangeSignatureDialogAsync(owner, info);
        if (request is null)
        {
            return;
        }

        var result = await provider.ApplyChangeSignatureAsync(_activeDocument, pos, request, CancellationToken.None);
        if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
        {
            StatusMessage?.Invoke(this, result.ErrorMessage);
            return;
        }

        var updated = await ApplyFileEditsListAsync(result.FileEdits, $"Change signature of '{info.MethodName}'");
        StatusMessage?.Invoke(this, $"Updated signature of '{info.MethodName}' ({updated} file(s)).");
    }

    public async Task RequestSafeDeleteAsync()
    {
        if (_activeDocument is null || _languageProviders is null)
        {
            return;
        }

        var provider = _languageProviders.GetForDocument(_activeDocument)?.SafeDeleteProvider;
        if (provider is null)
        {
            StatusMessage?.Invoke(this, "Safe delete is not supported for this document.");
            return;
        }

        var check = await provider.CheckSafeDeleteAsync(_activeDocument, Editor.CaretOffset, CancellationToken.None);
        if (check is null)
        {
            StatusMessage?.Invoke(this, "No symbol at cursor for safe delete.");
            return;
        }

        var owner = TopLevel.GetTopLevel(this) as Window;
        var proceed = await RefactoringDialogs.ShowSafeDeleteDialogAsync(owner, check);
        if (proceed)
        {
            if (check.DeleteEdits is { Count: > 0 } && _activeDocument is not null && !string.IsNullOrWhiteSpace(_activeDocument.FilePath))
            {
                await ApplyFileEditsListAsync([new FileTextEdits(_activeDocument.FilePath, check.DeleteEdits)], $"Safe delete '{check.SymbolName}'");
                StatusMessage?.Invoke(this, $"Deleted '{check.SymbolName}'.");
            }
            else
            {
                StatusMessage?.Invoke(this, $"Safe delete check confirmed for '{check.SymbolName}' ({check.References.Count} usage(s)).");
            }
        }
    }

    private async Task ExpandStructuralSelectionAsync()
    {
        if (_activeDocument is null || _languageProviders is null)
        {
            return;
        }

        var provider = _languageProviders.GetForDocument(_activeDocument)?.StructuralSelectionProvider;
        if (provider is null)
        {
            return;
        }

        var (selStart, selEnd) = Editor.GetSelectionBoundsOrCaret();
        var chain = await provider.GetSelectionChainAsync(_activeDocument, selStart, selEnd, CancellationToken.None);
        var currentLen = selEnd - selStart;
        var next = chain.FirstOrDefault(r => r.Start <= selStart && r.Start + r.Length >= selEnd && r.Length > currentLen);
        if (next.Length > 0)
        {
            _structuralSelectionHistory.Push(new SelectionRange(selStart, currentLen));
            Editor.SelectRange(next.Start, next.Length);
        }
    }

    private void ShrinkStructuralSelection()
    {
        if (_structuralSelectionHistory.Count == 0)
        {
            return;
        }

        var prev = _structuralSelectionHistory.Pop();
        Editor.SelectRange(prev.Start, prev.Length);
    }

    private async Task RefreshGitGutterAsync(TextDocument? document)
    {
        if (document is null || string.IsNullOrWhiteSpace(document.FilePath) || _languageProviders is null)
        {
            Editor.SetGitLineChanges(null);
            return;
        }

        var gitProvider = _languageProviders.Providers
            .Select(p => p.GitDiffProvider)
            .FirstOrDefault(p => p is not null);
        if (gitProvider is null)
        {
            return;
        }

        var markers = await gitProvider.GetLineChangesAsync(document.FilePath, CancellationToken.None);
        Dispatcher.UIThread.Post(() =>
        {
            if (_activeDocument == document)
            {
                Editor.SetGitLineChanges(markers);
            }
        });
    }

    public async Task UndoLastRefactoringAsync()
    {
        if (_refactoringUndoStack.Count == 0)
        {
            StatusMessage?.Invoke(this, "No refactoring transaction to undo.");
            return;
        }

        var tx = _refactoringUndoStack.Pop();
        if (!string.IsNullOrWhiteSpace(tx.CreatedFilePath) && File.Exists(tx.CreatedFilePath))
        {
            try
            {
                var doc = _openDocuments.FirstOrDefault(d => string.Equals(d.FilePath, tx.CreatedFilePath, StringComparison.OrdinalIgnoreCase));
                if (doc is not null) DetachDocument(doc);
                File.Delete(tx.CreatedFilePath);
            }
            catch
            {
                // Ignore delete failure.
            }
        }

        if (!string.IsNullOrWhiteSpace(tx.RenamedFromPath) && !string.IsNullOrWhiteSpace(tx.RenamedToPath) && File.Exists(tx.RenamedToPath))
        {
            try
            {
                File.Move(tx.RenamedToPath, tx.RenamedFromPath);
                var doc = _openDocuments.FirstOrDefault(d => string.Equals(d.FilePath, tx.RenamedToPath, StringComparison.OrdinalIgnoreCase));
                doc?.SetFilePath(tx.RenamedFromPath);
            }
            catch
            {
                // Ignore rename failure.
            }
        }

        foreach (var (filePath, previousText) in tx.ModifiedFiles)
        {
            var openDoc = _openDocuments.FirstOrDefault(d => string.Equals(d.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
            if (openDoc is not null)
            {
                openDoc.Replace(0, openDoc.Length, previousText);
            }
            else if (File.Exists(filePath))
            {
                await File.WriteAllTextAsync(filePath, previousText);
            }
        }

        RebuildTabs();
        StatusMessage?.Invoke(this, $"Undid refactoring '{tx.Title}'.");
    }

    private void LoadCleanupProfileFromWorkspace()
    {
        var root = _workspaceRootProvider?.Invoke();
        if (string.IsNullOrWhiteSpace(root))
        {
            return;
        }

        try
        {
            var path = Path.Combine(root, ".ns", "workspace.json");
            if (!File.Exists(path))
            {
                return;
            }

            var json = File.ReadAllText(path);
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("codeCleanup", out var cc))
            {
                var parsed = System.Text.Json.JsonSerializer.Deserialize<CodeCleanupProfile>(cc.GetRawText());
                if (parsed is not null)
                {
                    _cleanupProfile = parsed;
                }
            }
        }
        catch
        {
            // Keep default profile on malformed workspace.json.
        }
    }

    private void SaveCleanupProfileToWorkspace()
    {
        var root = _workspaceRootProvider?.Invoke();
        if (string.IsNullOrWhiteSpace(root))
        {
            return;
        }

        try
        {
            var nsDir = Path.Combine(root, ".ns");
            Directory.CreateDirectory(nsDir);
            var path = Path.Combine(nsDir, "workspace.json");
            var dict = new Dictionary<string, object>();
            if (File.Exists(path))
            {
                var existing = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, System.Text.Json.JsonElement>>(File.ReadAllText(path));
                if (existing is not null)
                {
                    foreach (var (k, v) in existing)
                    {
                        dict[k] = v;
                    }
                }
            }

            dict["codeCleanup"] = _cleanupProfile;
            var json = System.Text.Json.JsonSerializer.Serialize(dict, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(path, json);
        }
        catch
        {
            // Ignore persistence failures.
        }
    }

    public async Task RequestNamedRefactoringAsync(string titlePrefix)
    {
        if (_activeDocument is null || _languageProviders is null)
        {
            return;
        }

        var providers = _languageProviders.GetCodeActionProviders(_activeDocument);
        if (providers.Count == 0)
        {
            return;
        }

        var (selStart, selEnd) = Editor.GetSelectionBoundsOrCaret();
        foreach (var provider in providers)
        {
            var actions = selEnd > selStart
                ? await provider.GetCodeActionsAsync(_activeDocument, selStart, selEnd, CancellationToken.None)
                : await provider.GetCodeActionsAsync(_activeDocument, Editor.CaretOffset, CancellationToken.None);

            var match = actions.FirstOrDefault(a =>
                a.Title.StartsWith(titlePrefix, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                if (match.AdditionalFileEdits is { Count: > 0 } || !string.IsNullOrWhiteSpace(match.NewFilePath))
                {
                    OnMultiFileCodeActionRequested(this, match);
                }
                else
                {
                    Editor.ApplyEditsToCurrentDocument(match.Edits);
                }

                StatusMessage?.Invoke(this, $"Applied '{match.Title}'.");
                return;
            }
        }

        StatusMessage?.Invoke(this, $"'{titlePrefix}' is not available at the current position.");
    }

    private async Task ShowLocalHistoryAsync()
    {
        var root = _workspaceRootProvider?.Invoke();
        if (_activeDocument is null || string.IsNullOrWhiteSpace(_activeDocument.FilePath) || string.IsNullOrWhiteSpace(root))
        {
            StatusMessage?.Invoke(this, "Local History requires a saved file inside a workspace.");
            return;
        }

        var history = new NetStar.Core.Workspace.LocalHistoryService(root);
        var owner = TopLevel.GetTopLevel(this) as Window;
        var restored = await LocalHistoryDialog.ShowAsync(owner, history, _activeDocument.FilePath, _activeDocument.GetText());
        if (restored is not null)
        {
            _activeDocument.Replace(0, _activeDocument.Length, restored);
            RebuildTabs();
            StatusMessage?.Invoke(this, $"Restored snapshot for '{_activeDocument.DisplayName}'.");
        }
    }

    private void ResolveConflictAtCaret(int mode)
    {
        if (_activeDocument is null)
        {
            return;
        }

        var text = _activeDocument.GetText();
        var caret = Editor.CaretOffset;
        var start = text.LastIndexOf("<<<<<<<", Math.Min(caret, Math.Max(0, text.Length - 1)), StringComparison.Ordinal);
        if (start < 0)
        {
            StatusMessage?.Invoke(this, "No merge conflict found above cursor.");
            return;
        }

        var startEnd = text.IndexOf('\n', start);
        var sep = startEnd >= 0 ? text.IndexOf("\n=======", startEnd, StringComparison.Ordinal) : -1;
        var sepEnd = sep >= 0 ? text.IndexOf('\n', sep + 1) : -1;
        var end = sepEnd >= 0 ? text.IndexOf("\n>>>>>>>", sepEnd, StringComparison.Ordinal) : -1;
        if (startEnd < 0 || sep < 0 || sepEnd < 0 || end < 0)
        {
            return;
        }

        var endLine = text.IndexOf('\n', end + 1);
        var blockEnd = endLine >= 0 ? endLine + 1 : text.Length;
        var currentText = text[(startEnd + 1)..(sep + 1)];
        var incomingText = text[(sepEnd + 1)..(end + 1)];
        var replacement = mode switch
        {
            1 => incomingText,
            2 => currentText + incomingText,
            _ => currentText
        };

        _activeDocument.Replace(start, blockEnd - start, replacement);
        RebuildTabs();
        StatusMessage?.Invoke(this, "Resolved merge conflict.");
    }

    private int _lastBlameLineRequested = -1;
    private async Task RefreshInlineBlameAsync(TextDocument? doc, int lineNumber)
    {
        if (doc is null || string.IsNullOrWhiteSpace(doc.FilePath) || _languageProviders is null || lineNumber == _lastBlameLineRequested)
        {
            return;
        }

        _lastBlameLineRequested = lineNumber;
        var blameProvider = _languageProviders.Providers
            .Select(p => p.GitBlameProvider)
            .FirstOrDefault(p => p is not null);
        if (blameProvider is null)
        {
            return;
        }

        var info = await blameProvider.GetBlameForLineAsync(doc.FilePath, lineNumber, CancellationToken.None);
        Dispatcher.UIThread.Post(() =>
        {
            if (_activeDocument == doc)
            {
                var ghost = info is null ? null : $"{info.Author} • {info.CommitHash} • {info.Summary}";
                Editor.SetCurrentLineBlame(lineNumber, ghost);
            }
        });
    }

    public async Task<int> ApplyFileEditsListPublicAsync(IReadOnlyList<FileTextEdits> edits, string title) =>
        await ApplyFileEditsListAsync(edits, title);

    private async Task<int> ApplyFileEditsListAsync(
        IReadOnlyList<FileTextEdits> fileEdits,
        string previewTitle,
        string? renamedFromPath = null,
        string? renamedToPath = null,
        string? createdFilePath = null)
    {
        if (fileEdits.Count == 0)
        {
            return 0;
        }

        var effectiveEdits = fileEdits;
        if (fileEdits.Count >= 2)
        {
            var diffs = new List<FileDiffPreviewItem>(fileEdits.Count);
            foreach (var fe in fileEdits)
            {
                var open = _openDocuments.FirstOrDefault(d => string.Equals(d.FilePath, fe.FilePath, StringComparison.OrdinalIgnoreCase));
                string? before = open?.GetText();
                if (before is null && File.Exists(fe.FilePath))
                {
                    before = await File.ReadAllTextAsync(fe.FilePath);
                }

                if (before is null)
                {
                    continue;
                }

                var after = before;
                foreach (var edit in fe.Edits.OrderByDescending(e => e.Start))
                {
                    var cs = Math.Clamp(edit.Start, 0, after.Length);
                    var cl = Math.Clamp(edit.Length, 0, after.Length - cs);
                    after = after.Remove(cs, cl).Insert(cs, edit.NewText);
                }

                if (!string.Equals(before, after, StringComparison.Ordinal))
                {
                    diffs.Add(new FileDiffPreviewItem(fe.FilePath, before, after));
                }
            }

            if (diffs.Count >= 2)
            {
                var owner = TopLevel.GetTopLevel(this) as Window;
                var acceptedContents = await RefactoringDialogs.ShowRefactoringDiffPreviewDialogAsync(owner, previewTitle, diffs);
                if (acceptedContents is null || acceptedContents.Count == 0)
                {
                    return 0;
                }

                effectiveEdits = acceptedContents.Select(kvp =>
                {
                    var orig = diffs.First(d => string.Equals(d.FilePath, kvp.Key, StringComparison.OrdinalIgnoreCase)).BeforeText;
                    return new FileTextEdits(kvp.Key, [new TextEdit(0, orig.Length, kvp.Value)]);
                }).ToList();
            }
        }

        var undoSnapshots = new List<(string FilePath, string PreviousText)>();
        var modifiedFiles = 0;
        foreach (var fileEdit in effectiveEdits)
        {
            if (fileEdit.Edits.Count == 0 || string.IsNullOrWhiteSpace(fileEdit.FilePath))
            {
                continue;
            }

            var openDoc = _openDocuments.FirstOrDefault(d =>
                string.Equals(d.FilePath, fileEdit.FilePath, StringComparison.OrdinalIgnoreCase));
            if (openDoc is not null)
            {
                undoSnapshots.Add((fileEdit.FilePath, openDoc.GetText()));
                if (openDoc == _activeDocument)
                {
                    Editor.ApplyEditsToCurrentDocument(fileEdit.Edits);
                }
                else
                {
                    foreach (var edit in fileEdit.Edits.OrderByDescending(e => e.Start))
                    {
                        var clampedStart = Math.Clamp(edit.Start, 0, openDoc.Length);
                        var clampedLen = Math.Clamp(edit.Length, 0, openDoc.Length - clampedStart);
                        openDoc.Replace(clampedStart, clampedLen, edit.NewText);
                    }
                }

                modifiedFiles++;
                continue;
            }

            if (!File.Exists(fileEdit.FilePath))
            {
                continue;
            }

            var text = await File.ReadAllTextAsync(fileEdit.FilePath);
            var updated = text;
            foreach (var edit in fileEdit.Edits.OrderByDescending(e => e.Start))
            {
                var clampedStart = Math.Clamp(edit.Start, 0, updated.Length);
                var clampedLen = Math.Clamp(edit.Length, 0, updated.Length - clampedStart);
                updated = updated.Remove(clampedStart, clampedLen).Insert(clampedStart, edit.NewText);
            }

            if (!string.Equals(text, updated, StringComparison.Ordinal))
            {
                undoSnapshots.Add((fileEdit.FilePath, text));
                await File.WriteAllTextAsync(fileEdit.FilePath, updated);
                modifiedFiles++;
            }
        }

        if (undoSnapshots.Count > 0 || !string.IsNullOrWhiteSpace(createdFilePath))
        {
            _refactoringUndoStack.Push(new RefactoringUndoTransaction(previewTitle, undoSnapshots, renamedFromPath, renamedToPath, createdFilePath));
        }

        RebuildTabs();
        return modifiedFiles;
    }

    private async void OnMultiFileCodeActionRequested(object? sender, CodeActionItem action)
    {
        try
        {
            var allEdits = new List<FileTextEdits>();
            if (action.Edits.Count > 0 && _activeDocument is not null && !string.IsNullOrWhiteSpace(_activeDocument.FilePath))
            {
                allEdits.Add(new FileTextEdits(_activeDocument.FilePath, action.Edits));
            }
            else if (action.Edits.Count > 0 && _activeDocument is not null)
            {
                Editor.ApplyEditsToCurrentDocument(action.Edits);
            }

            if (action.AdditionalFileEdits is { Count: > 0 })
            {
                allEdits.AddRange(action.AdditionalFileEdits);
            }

            var modifiedFiles = await ApplyFileEditsListAsync(allEdits, action.Title);

            if (!string.IsNullOrWhiteSpace(action.NewFilePath) && action.NewFileContent is not null)
            {
                var dir = Path.GetDirectoryName(action.NewFilePath);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                await File.WriteAllTextAsync(action.NewFilePath, action.NewFileContent);
                await OpenFileAsync(action.NewFilePath);
                modifiedFiles++;
            }

            RebuildTabs();
            StatusMessage?.Invoke(this, $"Applied '{action.Title}' ({modifiedFiles} file(s) updated).");
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke(this, $"Code action failed: {ex.Message}");
        }
    }

    private void PushNavigationHistory()
    {
        if (_isNavigatingBack || _activeDocument is null)
        {
            return;
        }

        var line = _activeDocument.GetLineFromOffset(Editor.CaretOffset) + 1;
        var col = Editor.CaretOffset - _activeDocument.GetLineStartOffset(line - 1) + 1;
        if (_navigationBackStack.Count > 0)
        {
            var top = _navigationBackStack.Peek();
            if (string.Equals(top.FilePath, _activeDocument.FilePath, StringComparison.OrdinalIgnoreCase) &&
                top.Line == line &&
                top.Column == col)
            {
                return;
            }
        }

        _navigationBackStack.Push((_activeDocument.FilePath, line, col));
    }

    private async void OnNavigateBackRequested(object? sender, EventArgs e)
    {
        if (_navigationBackStack.Count == 0)
        {
            StatusMessage?.Invoke(this, "No previous cursor position.");
            return;
        }

        var target = _navigationBackStack.Pop();
        _isNavigatingBack = true;
        try
        {
            if (!string.IsNullOrEmpty(target.FilePath) &&
                !string.Equals(target.FilePath, _activeDocument?.FilePath, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(target.FilePath))
            {
                await OpenFileAsync(target.FilePath);
            }

            Editor.GoToLine(target.Line, target.Column);
            Editor.Focus();
        }
        finally
        {
            _isNavigatingBack = false;
        }
    }

    private void OnReferencesRequested(object? sender, (TextDocument Document, int Position) req)
    {
        if (_languageProviders is null)
        {
            return;
        }

        var provider = _languageProviders.GetForDocument(req.Document)?.ReferencesProvider;
        if (provider is null)
        {
            return;
        }

        var previous = Interlocked.Exchange(ref _referencesCts, null);
        previous?.Cancel();
        previous?.Dispose();

        var cts = new CancellationTokenSource();
        _referencesCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                var locations = await provider.FindReferencesAsync(req.Document, req.Position, token).ConfigureAwait(false);
                if (token.IsCancellationRequested)
                {
                    return;
                }

                Dispatcher.UIThread.Post(async () =>
                {
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    if (locations.Count == 0)
                    {
                        StatusMessage?.Invoke(this, "No usages found.");
                        return;
                    }

                    if (locations.Count == 1)
                    {
                        await NavigateToLocationAsync(locations[0]);
                        return;
                    }

                    var flyout = new MenuFlyout { Placement = PlacementMode.Center };
                    foreach (var loc in locations)
                    {
                        var fileName = Path.GetFileName(loc.FilePath);
                        var label = string.IsNullOrEmpty(loc.SymbolName)
                            ? $"{fileName}:{loc.Line}"
                            : $"{fileName}:{loc.Line}  —  {loc.SymbolName}";
                        var item = new MenuItem { Header = label };
                        item.Click += async (_, _) => await NavigateToLocationAsync(loc);
                        flyout.Items.Add(item);
                    }

                    flyout.ShowAt(Editor, showAtPointer: true);
                });
            }
            catch (OperationCanceledException)
            {
                // Cancelled by a newer request.
            }
            catch
            {
                // Reference lookup failure must not crash the editor.
            }
        }, token);
    }

    private void OnImplementationsRequested(object? sender, (TextDocument Document, int Position) req)
    {
        if (_languageProviders is null)
        {
            return;
        }

        var provider = _languageProviders.GetForDocument(req.Document)?.ImplementationProvider;
        if (provider is null)
        {
            return;
        }

        var previous = Interlocked.Exchange(ref _implementationCts, null);
        previous?.Cancel();
        previous?.Dispose();

        var cts = new CancellationTokenSource();
        _implementationCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                var locations = await provider.GetImplementationsAsync(req.Document, req.Position, token).ConfigureAwait(false);
                if (token.IsCancellationRequested)
                {
                    return;
                }

                Dispatcher.UIThread.Post(async () =>
                {
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    if (locations.Count == 0)
                    {
                        StatusMessage?.Invoke(this, "No implementations found.");
                        return;
                    }

                    if (locations.Count == 1)
                    {
                        await NavigateToLocationAsync(locations[0]);
                        return;
                    }

                    var flyout = new MenuFlyout { Placement = PlacementMode.Center };
                    foreach (var loc in locations)
                    {
                        var fileName = Path.GetFileName(loc.FilePath);
                        var label = string.IsNullOrEmpty(loc.SymbolName)
                            ? $"{fileName}:{loc.Line}"
                            : $"{loc.SymbolName}  —  {fileName}:{loc.Line}";
                        var item = new MenuItem { Header = label };
                        item.Click += async (_, _) => await NavigateToLocationAsync(loc);
                        flyout.Items.Add(item);
                    }

                    flyout.ShowAt(Editor, showAtPointer: true);
                });
            }
            catch (OperationCanceledException)
            {
                // Cancelled by a newer request.
            }
            catch
            {
                // Implementation lookup failure must not crash the editor.
            }
        }, token);
    }

    private async Task NavigateToLocationAsync(DefinitionLocation location)
    {
        PushNavigationHistory();

        if (!string.Equals(location.FilePath, _activeDocument?.FilePath, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(location.FilePath))
        {
            await OpenFileAsync(location.FilePath);
        }

        Editor.GoToLine(location.Line, location.Column);
        Editor.Focus();
    }

    private void OnDefinitionRequested(object? sender, (TextDocument Document, int Position) req)
    {
        if (_languageProviders is null)
        {
            return;
        }

        var provider = _languageProviders.GetForDocument(req.Document)?.DefinitionProvider;
        if (provider is null)
        {
            return;
        }

        var previous = Interlocked.Exchange(ref _definitionCts, null);
        previous?.Cancel();
        previous?.Dispose();

        var cts = new CancellationTokenSource();
        _definitionCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                var location = await provider.GetDefinitionAsync(req.Document, req.Position, token).ConfigureAwait(false);
                if (location is null || token.IsCancellationRequested)
                {
                    return;
                }

                Dispatcher.UIThread.Post(async () =>
                {
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    await NavigateToLocationAsync(location);
                });
            }
            catch (OperationCanceledException)
            {
                // Cancelled by another Ctrl+Click.
            }
            catch
            {
                // Definition lookup failure must not crash the editor.
            }
        }, token);
    }
}
