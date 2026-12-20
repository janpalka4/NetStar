using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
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
    private readonly DocumentHighlighter _highlighter;
    private readonly DocumentCompletionController _completionController;
    private readonly DocumentSignatureHelpController _signatureHelpController;
    private readonly DocumentCodeActionController _codeActionController;
    private LanguageProviderRegistry? _languageProviders;
    private TextDocument? _activeDocument;
    private bool _previewEnabled;

    public CodeEditorControl EditorControl => Editor;
    public MinimapControl MinimapControl => Minimap;
    public TextDocument? ActiveDocument => _activeDocument;
    public bool ShowTabBar { get; set; } = true;

    public event EventHandler<TextDocument?>? ActiveDocumentChanged;
    public event EventHandler<(int Line, int Column)>? CaretPositionChanged;
    public event EventHandler<TextDocument>? DocumentSaved;
    public event EventHandler<string>? StatusMessage;
    public event EventHandler<(TextDocument Document, DockZone Zone)>? DocumentDockRequested;

    public EditorHostControl()
    {
        InitializeComponent();
        _highlighter = new DocumentHighlighter(Editor);
        _completionController = new DocumentCompletionController(Editor);
        _signatureHelpController = new DocumentSignatureHelpController(Editor);
        _codeActionController = new DocumentCodeActionController(Editor);

        Editor.ViewportChanged += (_, _) =>
            Minimap.SetViewport(Editor.FirstVisibleLine, Editor.VisibleLineCount);
        Editor.LineMarkersChanged += (_, markers) =>
            Minimap.SetLineMarkers(markers);
        Editor.CaretPositionChanged += (_, pos) =>
            CaretPositionChanged?.Invoke(this, pos);
        Editor.SaveRequested += async (_, doc) =>
            await SaveDocumentAsync(doc);
        Editor.DocumentModified += (_, _) =>
        {
            RebuildTabs();
            if (_previewEnabled)
            {
                RefreshPreview();
            }
        };

        PreviewToggleButton.Click += (_, _) => TogglePreview();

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
        Minimap.AttachThemeService(themeService);
        PreviewPane.AttachThemeService(themeService);
        EmptyStateHost.Content = emptyState;
        _languageProviders = languageProviders;
        _highlighter.Initialize(languageProviders);
        _completionController.Initialize(languageProviders);
        _signatureHelpController.Initialize(languageProviders);
        _codeActionController.Initialize(languageProviders);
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
        Editor.SetDocument(document);
        Minimap.SetDocument(document);
        _highlighter.AttachDocument(document);
        _completionController.Reset();
        _signatureHelpController.Reset();
        _codeActionController.Reset();

        var hasDoc = document is not null;
        TabBarBorder.IsVisible = ShowTabBar && _openDocuments.Count > 0;
        EditorArea.IsVisible = hasDoc;
        EmptyStateHost.IsVisible = !hasDoc;

        UpdatePreviewAvailability();
        RebuildTabs();
        ActiveDocumentChanged?.Invoke(this, document);

        if (hasDoc)
        {
            Editor.Focus();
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
}
