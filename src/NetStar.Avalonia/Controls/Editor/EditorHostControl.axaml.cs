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
        };
        Editor.DefinitionRequested += OnDefinitionRequested;
        Editor.ImplementationsRequested += OnImplementationsRequested;
        Editor.ReferencesRequested += OnReferencesRequested;
        Editor.NavigateBackRequested += OnNavigateBackRequested;
        Editor.ContextFlyout = BuildEditorContextMenu();
        Editor.SaveRequested += async (_, doc) =>
            await SaveDocumentAsync(doc);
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
            _openDocuments.Add(placeholder);
            ActivateDocument(placeholder);
            StatusMessage?.Invoke(this, $"Opened {placeholder.DisplayName} ({kind})");
            return;
        }

        var document = await TextDocument.LoadFromFileAsync(filePath, cancellationToken);
        _openDocuments.Add(document);
        ActivateDocument(document);
        StatusMessage?.Invoke(this, Loc.Format("status.fileOpened", document.DisplayName, document.LineCount));
    }

    public void OpenDocument(TextDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!_openDocuments.Contains(document))
        {
            _openDocuments.Add(document);
        }

        ActivateDocument(document);
    }

    public void CloseDocument(TextDocument document)
    {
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
        RebuildTabs();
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
            closeButton.Click += (_, _) => CloseDocument(doc);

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
        closeItem.Click += (_, _) => CloseDocument(doc);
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

        return menu;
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
