using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NetStar.Avalonia.Localization;
using NetStar.Core.Docking;
using NetStar.Core.Settings;

namespace NetStar.Avalonia.Docking;

public partial class DockHostControl : UserControl
{
    public const string DragDataFormat = "netstar.dock.panelId";

    private readonly Dictionary<string, Control> _panelContents = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FloatingDockWindow> _floatingWindows = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Grid> _activeLeafOverlays = [];

    private DockLayoutService? _layoutService;
    private UiSettingsService? _uiSettings;
    private Window? _ownerWindow;

    public event EventHandler<string>? DynamicPanelClosed;
    public event EventHandler<string>? ReturnDocumentToEditorRequested;

    public DockHostControl()
    {
        InitializeComponent();
    }

    public void Initialize(DockLayoutService layoutService, UiSettingsService uiSettings, Window ownerWindow)
    {
        if (_layoutService is not null)
        {
            _layoutService.LayoutChanged -= OnLayoutChanged;
        }

        _layoutService = layoutService;
        _uiSettings = uiSettings;
        _ownerWindow = ownerWindow;
        _layoutService.LayoutChanged += OnLayoutChanged;
        Loc.LanguageChanged += OnLanguageChanged;

        RebuildLayout();
    }

    private void OnLanguageChanged(object? sender, string languageCode) =>
        Dispatcher.UIThread.Post(RebuildLayout);

    private static string GetLocalizedPanelTitle(DockPanelState panel) =>
        panel.Id.ToLowerInvariant() switch
        {
            DockLayoutService.ExplorerPanelId => Loc.Get("panel.explorer"),
            DockLayoutService.WorkspacePanelId => Loc.Get("panel.workspace"),
            DockLayoutService.OutputPanelId => Loc.Get("panel.output"),
            DockLayoutService.TerminalPanelId => Loc.Get("panel.terminal"),
            DockLayoutService.PropertiesPanelId => Loc.Get("panel.properties"),
            _ => panel.Title
        };

    public void RegisterPanel(string id, Control content)
    {
        _panelContents[id] = content;
    }

    public void UnregisterPanel(string id)
    {
        if (_floatingWindows.TryGetValue(id, out var floating))
        {
            floating.CloseWithoutDockBack();
            _floatingWindows.Remove(id);
        }

        _panelContents.Remove(id);
    }

    public void ActivateTab(DockZone zone, string panelId)
    {
        _layoutService?.ActivatePanel(panelId, persist: false);
    }

    public void CloseFloatingWindows()
    {
        foreach (var win in _floatingWindows.Values.ToList())
        {
            win.CloseWithoutDockBack();
        }

        _floatingWindows.Clear();
    }

    private void OnLayoutChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(RebuildLayout);
    }

    private void RebuildLayout()
    {
        if (_layoutService is null)
        {
            return;
        }

        DetachAllControls(RootGrid);
        RootGrid.Children.Clear();
        _activeLeafOverlays.Clear();

        if (_layoutService.RootNode is not null)
        {
            var built = BuildNode(_layoutService.RootNode);
            if (built is not null)
            {
                RootGrid.Children.Add(built);
            }
        }

        SyncFloatingWindows();
    }

    private static void DetachAllControls(Control control)
    {
        switch (control)
        {
            case ContentControl cc:
                cc.Content = null;
                break;
            case Decorator dec when dec.Child is not null:
                DetachAllControls(dec.Child);
                dec.Child = null;
                break;
            case Panel panel:
                foreach (var child in panel.Children.ToList())
                {
                    DetachAllControls(child);
                }
                break;
        }
    }

    private Control? BuildNode(DockNode? node)
    {
        if (_layoutService is null || node is null)
        {
            return null;
        }

        return node switch
        {
            DockLeafNode leaf => BuildLeaf(leaf),
            DockSplitNode split => BuildSplit(split),
            _ => null
        };
    }

    private Control? BuildSplit(DockSplitNode split)
    {
        if (_layoutService is null)
        {
            return null;
        }

        var firstHasVisible = _layoutService.HasVisiblePanel(split.First);
        var secondHasVisible = _layoutService.HasVisiblePanel(split.Second);

        if (!firstHasVisible && !secondHasVisible)
        {
            return null;
        }

        if (!firstHasVisible)
        {
            return BuildNode(split.Second);
        }

        if (!secondHasVisible)
        {
            return BuildNode(split.First);
        }

        var firstControl = BuildNode(split.First);
        var secondControl = BuildNode(split.Second);
        if (firstControl is null)
        {
            return secondControl;
        }

        if (secondControl is null)
        {
            return firstControl;
        }

        var ratio = Math.Clamp(split.Ratio, DockLayoutService.MinSplitRatio, DockLayoutService.MaxSplitRatio);
        var grid = new Grid();

        if (split.Orientation == DockSplitOrientation.Horizontal)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(ratio, GridUnitType.Star)) { MinWidth = 80 });
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(4)));
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1.0 - ratio, GridUnitType.Star)) { MinWidth = 80 });

            Grid.SetColumn(firstControl, 0);
            Grid.SetColumn(secondControl, 2);

            var splitter = CreateSplitter(GridResizeDirection.Columns);
            Grid.SetColumn(splitter, 1);
            splitter.DragCompleted += (_, _) => PersistSplitRatio(split.Id, grid, isHorizontal: true);

            grid.Children.Add(firstControl);
            grid.Children.Add(splitter);
            grid.Children.Add(secondControl);
        }
        else
        {
            grid.RowDefinitions.Add(new RowDefinition(new GridLength(ratio, GridUnitType.Star)) { MinHeight = 60 });
            grid.RowDefinitions.Add(new RowDefinition(new GridLength(4)));
            grid.RowDefinitions.Add(new RowDefinition(new GridLength(1.0 - ratio, GridUnitType.Star)) { MinHeight = 60 });

            Grid.SetRow(firstControl, 0);
            Grid.SetRow(secondControl, 2);

            var splitter = CreateSplitter(GridResizeDirection.Rows);
            Grid.SetRow(splitter, 1);
            splitter.DragCompleted += (_, _) => PersistSplitRatio(split.Id, grid, isHorizontal: false);

            grid.Children.Add(firstControl);
            grid.Children.Add(splitter);
            grid.Children.Add(secondControl);
        }

        return grid;
    }

    private void PersistSplitRatio(string splitNodeId, Grid grid, bool isHorizontal)
    {
        if (_layoutService is null)
        {
            return;
        }

        double firstSize;
        double secondSize;
        if (isHorizontal)
        {
            firstSize = grid.ColumnDefinitions[0].ActualWidth;
            secondSize = grid.ColumnDefinitions[2].ActualWidth;
        }
        else
        {
            firstSize = grid.RowDefinitions[0].ActualHeight;
            secondSize = grid.RowDefinitions[2].ActualHeight;
        }

        var total = firstSize + secondSize;
        if (total > 1)
        {
            _layoutService.SetSplitRatio(splitNodeId, firstSize / total);
        }
    }

    private static GridSplitter CreateSplitter(GridResizeDirection direction)
    {
        var splitter = new GridSplitter
        {
            ResizeDirection = direction,
            Background = Brushes.Transparent
        };
        splitter.PointerEntered += (_, _) =>
            splitter.Bind(GridSplitter.BackgroundProperty, splitter.GetResourceObservable("Theme.Border"));
        splitter.PointerExited += (_, _) =>
            splitter.Background = Brushes.Transparent;
        return splitter;
    }

    private Control? BuildLeaf(DockLeafNode leaf)
    {
        if (_layoutService is null)
        {
            return null;
        }

        var visiblePanels = _layoutService.GetVisiblePanels(leaf);
        if (visiblePanels.Count == 0)
        {
            return null;
        }

        var activePanel = visiblePanels.FirstOrDefault(p =>
                              string.Equals(p.Id, leaf.ActivePanelId, StringComparison.OrdinalIgnoreCase))
                          ?? visiblePanels[0];
        leaf.ActivePanelId = activePanel.Id;

        var hostGrid = new Grid();
        var innerGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };

        // Row 0: Header + Tab strip (draggable!)
        var headerBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(4, 2)
        };
        headerBorder.Bind(Border.BackgroundProperty, headerBorder.GetResourceObservable("Theme.Card"));
        headerBorder.Bind(Border.BorderBrushProperty, headerBorder.GetResourceObservable("Theme.Border"));

        var headerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };

        var tabStrip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center
        };

        foreach (var panel in visiblePanels)
        {
            var isActive = string.Equals(panel.Id, activePanel.Id, StringComparison.OrdinalIgnoreCase);
            tabStrip.Children.Add(CreateTabButton(panel, isActive, visiblePanels.Count > 1));
        }

        var tabScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = tabStrip
        };
        tabScroll.PointerWheelChanged += (_, e) =>
        {
            var delta = Math.Abs(e.Delta.X) > 0.01 ? e.Delta.X : e.Delta.Y;
            if (Math.Abs(delta) > 0.01)
            {
                tabScroll.Offset = new Vector(Math.Max(0, tabScroll.Offset.X - delta * 36), 0);
                e.Handled = true;
            }
        };
        Grid.SetColumn(tabScroll, 0);
        headerGrid.Children.Add(tabScroll);

        // Header actions (Float, Hide/Close)
        var actionsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };

        if (!string.Equals(activePanel.Id, DockLayoutService.WorkspacePanelId, StringComparison.OrdinalIgnoreCase))
        {
            var floatBtn = new Button
            {
                Classes = { "ghost" },
                Padding = new Thickness(5, 1),
                FontSize = 11,
                Content = "⧉"
            };
            ToolTip.SetTip(floatBtn, Loc.Get("editor.floatWindow"));
            floatBtn.Click += (_, _) => _layoutService.MovePanel(activePanel.Id, DockZone.Floating);
            actionsPanel.Children.Add(floatBtn);

            var hideBtn = new Button
            {
                Classes = { "ghost" },
                Padding = new Thickness(5, 1),
                FontSize = 11,
                Content = "×"
            };
            ToolTip.SetTip(hideBtn, Loc.Get("dock.hidePanel"));
            hideBtn.Click += (_, _) =>
            {
                if (activePanel.Id.StartsWith(DockLayoutService.DocumentPanelPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    DynamicPanelClosed?.Invoke(this, activePanel.Id);
                }
                else
                {
                    _layoutService.SetPanelVisible(activePanel.Id, false);
                }
            };
            actionsPanel.Children.Add(hideBtn);
        }

        Grid.SetColumn(actionsPanel, 1);
        headerGrid.Children.Add(actionsPanel);
        headerBorder.Child = headerGrid;
        Grid.SetRow(headerBorder, 0);
        innerGrid.Children.Add(headerBorder);

        // Row 1: Active panel content
        var contentHost = new ContentControl
        {
            Content = _panelContents.GetValueOrDefault(activePanel.Id)
        };
        Grid.SetRow(contentHost, 1);
        innerGrid.Children.Add(contentHost);

        var cardBorder = new Border
        {
            BorderThickness = new Thickness(1),
            Child = innerGrid
        };
        cardBorder.Bind(Border.BackgroundProperty, cardBorder.GetResourceObservable("Theme.Background"));
        cardBorder.Bind(Border.BorderBrushProperty, cardBorder.GetResourceObservable("Theme.Border"));

        hostGrid.Children.Add(cardBorder);

        // Per-leaf 5-way recursive drop overlay (visible only during drag)
        var overlay = CreateLeafDropOverlay(activePanel.Id);
        _activeLeafOverlays.Add(overlay);
        hostGrid.Children.Add(overlay);

        return hostGrid;
    }

    private Control CreateTabButton(DockPanelState panel, bool isActive, bool hasMultiple)
    {
        var label = new TextBlock
        {
            Text = GetLocalizedPanelTitle(panel),
            FontSize = 11,
            FontWeight = isActive ? FontWeight.SemiBold : FontWeight.Normal,
            VerticalAlignment = VerticalAlignment.Center
        };
        label.Bind(
            TextBlock.ForegroundProperty,
            label.GetResourceObservable(isActive ? "Theme.Foreground" : "Theme.MutedForeground"));

        var tab = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 3),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = label
        };

        if (isActive)
        {
            tab.Bind(Border.BackgroundProperty, tab.GetResourceObservable("Theme.Secondary"));
            tab.Bind(Border.BorderBrushProperty, tab.GetResourceObservable("Theme.Border"));
        }
        else
        {
            tab.Background = Brushes.Transparent;
            tab.BorderBrush = Brushes.Transparent;
        }

        tab.ContextMenu = BuildTabContextMenu(panel);

        Point? dragStart = null;
        var dragInitiated = false;

        tab.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(tab).Properties.IsLeftButtonPressed)
            {
                dragStart = e.GetPosition(this);
                dragInitiated = false;
            }
        };

        tab.PointerMoved += async (_, e) =>
        {
            if (dragStart is null || dragInitiated || !e.GetCurrentPoint(tab).Properties.IsLeftButtonPressed)
            {
                return;
            }

            var current = e.GetPosition(this);
            var delta = current - dragStart.Value;
            if (Math.Abs(delta.X) < 6 && Math.Abs(delta.Y) < 6)
            {
                return;
            }

            dragInitiated = true;
            SetAllOverlaysVisible(true);
            try
            {
                var data = new DataObject();
                data.Set(DragDataFormat, panel.Id);
                await DragDrop.DoDragDrop(e, data, DragDropEffects.Move);
            }
            finally
            {
                dragStart = null;
                dragInitiated = false;
                SetAllOverlaysVisible(false);
            }
        };

        tab.PointerReleased += (_, e) =>
        {
            if (!dragInitiated && hasMultiple)
            {
                _layoutService?.ActivatePanel(panel.Id, persist: false);
            }

            dragStart = null;
            dragInitiated = false;
        };

        return tab;
    }

    private ContextMenu BuildTabContextMenu(DockPanelState panel)
    {
        var menu = new ContextMenu();
        var isDoc = panel.Id.StartsWith(DockLayoutService.DocumentPanelPrefix, StringComparison.OrdinalIgnoreCase);

        void AddItem(string headerKey, Action action)
        {
            var item = new MenuItem { Header = Loc.Get(headerKey) };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        AddItem("dock.splitLeft", () => _layoutService?.DockPanelRelative(panel.Id, panel.Id, DockDropPosition.Left));
        AddItem("dock.splitRight", () => _layoutService?.DockPanelRelative(panel.Id, panel.Id, DockDropPosition.Right));
        AddItem("dock.splitTop", () => _layoutService?.DockPanelRelative(panel.Id, panel.Id, DockDropPosition.Top));
        AddItem("dock.splitBottom", () => _layoutService?.DockPanelRelative(panel.Id, panel.Id, DockDropPosition.Bottom));

        if (!string.Equals(panel.Id, DockLayoutService.WorkspacePanelId, StringComparison.OrdinalIgnoreCase))
        {
            menu.Items.Add(new Separator());
            AddItem("editor.floatWindow", () => _layoutService?.MovePanel(panel.Id, DockZone.Floating));
            if (isDoc)
            {
                AddItem("editor.returnToEditor", () => ReturnDocumentToEditorRequested?.Invoke(this, panel.Id));
                AddItem("editor.closeDocument", () => DynamicPanelClosed?.Invoke(this, panel.Id));
            }
            else
            {
                AddItem("dock.hidePanel", () => _layoutService?.SetPanelVisible(panel.Id, false));
            }
        }

        return menu;
    }

    private Grid CreateLeafDropOverlay(string targetPanelId)
    {
        var overlay = new Grid
        {
            IsVisible = false
        };

        // Preview highlight showing the exact area where the panel will be docked.
        var previewHost = new Grid { IsHitTestVisible = false };
        var previewRect = new Border
        {
            IsVisible = false,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(2),
            Margin = new Thickness(2)
        };
        previewRect.Bind(Border.BackgroundProperty, previewRect.GetResourceObservable("Theme.Primary"));
        previewRect.Bind(Border.BorderBrushProperty, previewRect.GetResourceObservable("Theme.Ring"));
        previewRect.Opacity = 0.22;

        // Crisp border outline on top of translucent fill so the target area pops clearly.
        var previewOutline = new Border
        {
            IsVisible = false,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1.5),
            Background = Brushes.Transparent,
            Margin = new Thickness(2)
        };
        previewOutline.Bind(Border.BorderBrushProperty, previewOutline.GetResourceObservable("Theme.Ring"));

        previewHost.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
        previewHost.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
        previewHost.RowDefinitions.Add(new RowDefinition(new GridLength(1, GridUnitType.Star)));
        previewHost.RowDefinitions.Add(new RowDefinition(new GridLength(1, GridUnitType.Star)));
        previewHost.Children.Add(previewRect);
        previewHost.Children.Add(previewOutline);
        overlay.Children.Add(previewHost);

        void ShowPreview(DockDropPosition pos)
        {
            switch (pos)
            {
                case DockDropPosition.Left:
                    SetPreviewBounds(0, 1, 0, 2);
                    break;
                case DockDropPosition.Right:
                    SetPreviewBounds(1, 1, 0, 2);
                    break;
                case DockDropPosition.Top:
                    SetPreviewBounds(0, 2, 0, 1);
                    break;
                case DockDropPosition.Bottom:
                    SetPreviewBounds(0, 2, 1, 1);
                    break;
                default:
                    SetPreviewBounds(0, 2, 0, 2);
                    break;
            }

            previewRect.IsVisible = true;
            previewOutline.IsVisible = true;
        }

        void SetPreviewBounds(int col, int colSpan, int row, int rowSpan)
        {
            Grid.SetColumn(previewRect, col);
            Grid.SetColumnSpan(previewRect, colSpan);
            Grid.SetRow(previewRect, row);
            Grid.SetRowSpan(previewRect, rowSpan);

            Grid.SetColumn(previewOutline, col);
            Grid.SetColumnSpan(previewOutline, colSpan);
            Grid.SetRow(previewOutline, row);
            Grid.SetRowSpan(previewOutline, rowSpan);
        }

        void HidePreview()
        {
            previewRect.IsVisible = false;
            previewOutline.IsVisible = false;
        }

        // Compact Rider / VS-style 5-way icon compass centered in the leaf.
        var compass = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto")
        };

        var topBtn = CreateCompassDropTarget(targetPanelId, DockDropPosition.Top, Loc.Get("dock.zone.top"), ShowPreview, HidePreview);
        var leftBtn = CreateCompassDropTarget(targetPanelId, DockDropPosition.Left, Loc.Get("dock.zone.left"), ShowPreview, HidePreview);
        var centerBtn = CreateCompassDropTarget(targetPanelId, DockDropPosition.Center, Loc.Get("dock.zone.center"), ShowPreview, HidePreview);
        var rightBtn = CreateCompassDropTarget(targetPanelId, DockDropPosition.Right, Loc.Get("dock.zone.right"), ShowPreview, HidePreview);
        var bottomBtn = CreateCompassDropTarget(targetPanelId, DockDropPosition.Bottom, Loc.Get("dock.zone.bottom"), ShowPreview, HidePreview);

        Grid.SetColumn(topBtn, 1); Grid.SetRow(topBtn, 0);
        Grid.SetColumn(leftBtn, 0); Grid.SetRow(leftBtn, 1);
        Grid.SetColumn(centerBtn, 1); Grid.SetRow(centerBtn, 1);
        Grid.SetColumn(rightBtn, 2); Grid.SetRow(rightBtn, 1);
        Grid.SetColumn(bottomBtn, 1); Grid.SetRow(bottomBtn, 2);

        compass.Children.Add(topBtn);
        compass.Children.Add(leftBtn);
        compass.Children.Add(centerBtn);
        compass.Children.Add(rightBtn);
        compass.Children.Add(bottomBtn);

        overlay.Children.Add(compass);
        return overlay;
    }

    private Border CreateCompassDropTarget(
        string targetPanelId,
        DockDropPosition position,
        string tooltipText,
        Action<DockDropPosition> onPreviewShow,
        Action onPreviewHide)
    {
        var icon = CreateDockIcon(position);
        var target = new Border
        {
            Width = 30,
            Height = 30,
            Margin = new Thickness(2),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Opacity = 0.88,
            Child = icon
        };
        target.Bind(Border.BackgroundProperty, target.GetResourceObservable("Theme.Popover"));
        target.Bind(Border.BorderBrushProperty, target.GetResourceObservable("Theme.Border"));
        ToolTip.SetTip(target, tooltipText);
        DragDrop.SetAllowDrop(target, true);

        target.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            if (e.Data.Contains(DragDataFormat))
            {
                e.DragEffects = DragDropEffects.Move;
                target.Opacity = 1.0;
                target.Bind(Border.BackgroundProperty, target.GetResourceObservable("Theme.Accent"));
                target.Bind(Border.BorderBrushProperty, target.GetResourceObservable("Theme.Ring"));
                onPreviewShow(position);
            }
            else
            {
                e.DragEffects = DragDropEffects.None;
            }
        });

        target.AddHandler(DragDrop.DragLeaveEvent, (_, _) =>
        {
            target.Opacity = 0.88;
            target.Bind(Border.BackgroundProperty, target.GetResourceObservable("Theme.Popover"));
            target.Bind(Border.BorderBrushProperty, target.GetResourceObservable("Theme.Border"));
            onPreviewHide();
        });

        target.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            target.Opacity = 0.88;
            onPreviewHide();
            SetAllOverlaysVisible(false);

            if (_layoutService is null)
            {
                return;
            }

            if (e.Data.Get(DragDataFormat) is string draggedId && !string.IsNullOrWhiteSpace(draggedId))
            {
                _layoutService.DockPanelRelative(draggedId, targetPanelId, position);
            }
        });

        return target;
    }

    private static Control CreateDockIcon(DockDropPosition position)
    {
        var frame = new Border
        {
            Width = 14,
            Height = 14,
            CornerRadius = new CornerRadius(2),
            BorderThickness = new Thickness(1.2),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("Theme.PopoverForeground"));

        var fill = new Border
        {
            CornerRadius = new CornerRadius(1)
        };
        fill.Bind(Border.BackgroundProperty, fill.GetResourceObservable("Theme.PopoverForeground"));

        switch (position)
        {
            case DockDropPosition.Left:
                fill.Width = 5;
                fill.HorizontalAlignment = HorizontalAlignment.Left;
                fill.VerticalAlignment = VerticalAlignment.Stretch;
                fill.Margin = new Thickness(1);
                break;
            case DockDropPosition.Right:
                fill.Width = 5;
                fill.HorizontalAlignment = HorizontalAlignment.Right;
                fill.VerticalAlignment = VerticalAlignment.Stretch;
                fill.Margin = new Thickness(1);
                break;
            case DockDropPosition.Top:
                fill.Height = 5;
                fill.HorizontalAlignment = HorizontalAlignment.Stretch;
                fill.VerticalAlignment = VerticalAlignment.Top;
                fill.Margin = new Thickness(1);
                break;
            case DockDropPosition.Bottom:
                fill.Height = 5;
                fill.HorizontalAlignment = HorizontalAlignment.Stretch;
                fill.VerticalAlignment = VerticalAlignment.Bottom;
                fill.Margin = new Thickness(1);
                break;
            default:
                fill.Width = 6;
                fill.Height = 6;
                fill.HorizontalAlignment = HorizontalAlignment.Center;
                fill.VerticalAlignment = VerticalAlignment.Center;
                break;
        }

        frame.Child = fill;
        return frame;
    }

    private void SetAllOverlaysVisible(bool isVisible)
    {
        foreach (var overlay in _activeLeafOverlays)
        {
            overlay.IsVisible = isVisible;
        }
    }

    private void SyncFloatingWindows()
    {
        if (_layoutService is null || _uiSettings is null || _ownerWindow is null)
        {
            return;
        }

        var floatingPanels = _layoutService.GetPanelsInZone(DockZone.Floating);
        var floatingIds = floatingPanels.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var existingId in _floatingWindows.Keys.ToList())
        {
            if (!floatingIds.Contains(existingId))
            {
                _floatingWindows[existingId].CloseWithoutDockBack();
                _floatingWindows.Remove(existingId);
            }
        }

        foreach (var panel in floatingPanels)
        {
            if (_floatingWindows.ContainsKey(panel.Id))
            {
                continue;
            }

            var content = _panelContents.GetValueOrDefault(panel.Id);
            if (content is null)
            {
                continue;
            }

            var win = new FloatingDockWindow(
                panel.Id,
                GetLocalizedPanelTitle(panel),
                content,
                _uiSettings,
                zone => _layoutService.MovePanel(panel.Id, zone));

            _floatingWindows[panel.Id] = win;
            win.Closed += (_, _) => _floatingWindows.Remove(panel.Id);
            win.Show(_ownerWindow);
        }
    }
}
