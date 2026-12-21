using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using NetStar.Core.Sql;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Sql;

/// <summary>
/// Friendly graphical Execution Plan visualizer with a summary bar, Graph/Tree view toggle,
/// bezier connector arrows, relative cost bars, bottleneck highlighting, and pan/zoom support.
/// Uses exclusively semantic shadcn theme tokens via resource lookup.
/// </summary>
public sealed class SqlExecutionPlanControl : UserControl
{
    private readonly TextBlock _summaryText = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _statusText = new()
    {
        Classes = { "muted" },
        FontSize = 11.5,
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis
    };
    private readonly Button _graphTabBtn;
    private readonly Button _treeTabBtn;
    private readonly Button _exportBtn;
    private readonly PlanGraphCanvas _graphCanvas = new();
    private readonly StackPanel _treePanel = new() { Spacing = 2, Margin = new Thickness(10, 8) };
    private readonly ScrollViewer _treeScroller;
    private readonly Grid _contentHost = new();

    private SqlExecutionPlanNode? _root;
    private bool _showGraph = true;

    public SqlExecutionPlanControl()
    {
        _graphTabBtn = MakeBtn("Graph", "secondary", () => SetViewMode(true));
        _treeTabBtn = MakeBtn("Tree", "ghost", () => SetViewMode(false));

        var zoomOutBtn = MakeBtn("−", "ghost", () => _graphCanvas.AdjustZoom(0.85));
        var zoomInBtn = MakeBtn("+", "ghost", () => _graphCanvas.AdjustZoom(1.18));
        var fitBtn = MakeBtn("Fit", "ghost", () => _graphCanvas.ResetView());

        var exportHtmlItem = new MenuItem { Header = "Export as HTML…" };
        exportHtmlItem.Click += async (_, _) => await ExportAsync(asHtml: true);
        var exportJsonItem = new MenuItem { Header = "Export as JSON…" };
        exportJsonItem.Click += async (_, _) => await ExportAsync(asHtml: false);

        _exportBtn = new Button
        {
            Content = "Export ▾",
            Classes = { "ghost" },
            FontSize = 11,
            MinHeight = 24,
            Padding = new Thickness(8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsEnabled = false,
            Flyout = new MenuFlyout { Items = { exportHtmlItem, exportJsonItem } }
        };

        var sep1 = new Border { Width = 1, Height = 16, Margin = new Thickness(4, 0) };
        sep1.Bind(Border.BackgroundProperty, sep1.GetResourceObservable("Theme.Border"));
        var sep2 = new Border { Width = 1, Height = 16, Margin = new Thickness(4, 0) };
        sep2.Bind(Border.BackgroundProperty, sep2.GetResourceObservable("Theme.Border"));

        var rightBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _graphTabBtn, _treeTabBtn, sep1, zoomOutBtn, zoomInBtn, fitBtn, sep2, _exportBtn }
        };

        var leftInfo = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        };
        _statusText.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(_summaryText, 0);
        Grid.SetColumn(_statusText, 1);
        leftInfo.Children.Add(_summaryText);
        leftInfo.Children.Add(_statusText);

        var headerDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(rightBar, Dock.Right);
        headerDock.Children.Add(rightBar);
        headerDock.Children.Add(leftInfo);

        var header = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(10, 5),
            Child = headerDock
        };
        header.Bind(Border.BackgroundProperty, header.GetResourceObservable("Theme.Card"));
        header.Bind(Border.BorderBrushProperty, header.GetResourceObservable("Theme.Border"));

        _treeScroller = new ScrollViewer
        {
            Content = _treePanel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            IsVisible = false
        };

        _contentHost.Children.Add(_graphCanvas);
        _contentHost.Children.Add(_treeScroller);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(header, 0);
        Grid.SetRow(_contentHost, 1);
        root.Children.Add(header);
        root.Children.Add(_contentHost);
        Content = root;

        ShowEmpty();
    }

    public void ShowEmpty()
    {
        _root = null;
        _exportBtn.IsEnabled = false;
        _summaryText.Text = "Execution Plan";
        _statusText.Text = "Click \"Describe / Plan\" on a SQL query to visualize its plan.";
        _graphCanvas.LoadPlan(null, 0);
        _treePanel.Children.Clear();
        _treePanel.Children.Add(new TextBlock
        {
            Text = "Run \"Describe / Plan\" on a SQL query to visualize its execution plan and detect bottlenecks.",
            Classes = { "muted" },
            FontSize = 12
        });
    }

    public void ShowStatus(string message, bool isError = false)
    {
        _root = null;
        _exportBtn.IsEnabled = false;
        _graphCanvas.LoadPlan(null, 0);
        _summaryText.Text = isError ? "Execution Plan Error" : "Execution Plan";
        _statusText.Text = message;
        _statusText.Bind(TextBlock.ForegroundProperty, _statusText.GetResourceObservable(
            isError ? "Token.Diagnostic.Error" : "Theme.MutedForeground"));

        _treePanel.Children.Clear();
        var tb = new TextBlock { Text = message, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        tb.Bind(TextBlock.ForegroundProperty, tb.GetResourceObservable(
            isError ? "Token.Diagnostic.Error" : "Theme.MutedForeground"));
        _treePanel.Children.Add(tb);
    }

    public void DisplayPlan(SqlExecutionPlanNode? root)
    {
        _root = root;
        if (root is null)
        {
            ShowEmpty();
            return;
        }

        var (count, bottlenecks, totalCost) = AnalyzeStats(root);
        _summaryText.Text = $"{count} ops · Cost {totalCost:F2}";
        if (bottlenecks > 0)
        {
            _statusText.Text = $"⚠ {bottlenecks} bottleneck(s)";
            _statusText.Bind(TextBlock.ForegroundProperty, _statusText.GetResourceObservable("Token.Sql.PlanWarning"));
        }
        else
        {
            _statusText.Text = "✓ No full-scan bottlenecks";
            _statusText.Bind(TextBlock.ForegroundProperty, _statusText.GetResourceObservable("Token.Syntax.String"));
        }

        _exportBtn.IsEnabled = true;
        _graphCanvas.LoadPlan(root, Math.Max(0.0001, totalCost));
        RebuildTree(root, Math.Max(0.0001, totalCost));
        SetViewMode(_showGraph);
    }

    private async Task ExportAsync(bool asHtml)
    {
        if (_root is null) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;

        var ext = asHtml ? "html" : "json";
        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = asHtml ? "Export Execution Plan to HTML" : "Export Execution Plan to JSON",
            SuggestedFileName = $"execution-plan-{DateTime.Now:yyyyMMdd-HHmmss}.{ext}",
            DefaultExtension = ext
        });
        if (file is null) return;

        try
        {
            var output = asHtml
                ? SqlExecutionPlanExporter.GenerateHtml(_root, GetActivePalette())
                : SqlExecutionPlanExporter.GenerateJson(_root);
            await File.WriteAllTextAsync(file.Path.LocalPath, output);
            var msg = $"Exported to {Path.GetFileName(file.Path.LocalPath)}";
            _statusText.Text = msg;
            ToolTip.SetTip(_statusText, msg);
            _statusText.Bind(TextBlock.ForegroundProperty, _statusText.GetResourceObservable("Token.Syntax.String"));
        }
        catch (Exception ex)
        {
            var msg = $"Export failed: {ex.Message}";
            _statusText.Text = msg;
            ToolTip.SetTip(_statusText, msg);
            _statusText.Bind(TextBlock.ForegroundProperty, _statusText.GetResourceObservable("Token.Diagnostic.Error"));
        }
    }

    private SqlPlanThemePalette GetActivePalette()
    {
        string Hex(string key, string fallbackKey = "Theme.Foreground")
        {
            if (TryResolveColor(key, out var c) || TryResolveColor(fallbackKey, out c))
                return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            return "currentColor";
        }

        return new SqlPlanThemePalette(
            Background: Hex("Editor.Background", "Theme.Background"),
            Card: Hex("Theme.Card", "Theme.Background"),
            Secondary: Hex("Theme.Secondary", "Theme.Card"),
            Foreground: Hex("Theme.Foreground"),
            MutedForeground: Hex("Theme.MutedForeground", "Theme.Foreground"),
            Border: Hex("Theme.Border", "Theme.Secondary"),
            Accent: Hex("Token.Sql.NodeTable", "Theme.Foreground"),
            Warning: Hex("Token.Sql.PlanWarning", "Theme.Foreground"),
            Bottleneck: Hex("Token.Sql.PlanBottleneck", "Token.Sql.PlanWarning"));
    }

    private bool TryResolveColor(string key, out Color color)
    {
        if ((this.TryFindResource(key, ActualThemeVariant, out var val) ||
             Application.Current?.TryFindResource(key, ActualThemeVariant, out val) == true))
        {
            if (val is ISolidColorBrush b)
            {
                color = b.Color;
                return true;
            }
            if (val is Color c)
            {
                color = c;
                return true;
            }
        }

        color = default;
        return false;
    }

    private void SetViewMode(bool graph)
    {
        _showGraph = graph;
        _graphCanvas.IsVisible = graph;
        _treeScroller.IsVisible = !graph;
        _graphTabBtn.Classes.Set("secondary", graph);
        _graphTabBtn.Classes.Set("ghost", !graph);
        _treeTabBtn.Classes.Set("secondary", !graph);
        _treeTabBtn.Classes.Set("ghost", graph);
    }

    private void RebuildTree(SqlExecutionPlanNode root, double maxCost)
    {
        _treePanel.Children.Clear();
        RenderTreeRow(root, depth: 0, maxCost);
    }

    private void RenderTreeRow(SqlExecutionPlanNode node, int depth, double maxCost)
    {
        var costPct = node.EstimatedCost.HasValue ? Math.Clamp(node.EstimatedCost.Value / maxCost * 100.0, 0, 100) : 0;
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,84,78,Auto"),
            Margin = new Thickness(depth * 18, 1, 0, 1)
        };

        var chevron = new TextBlock
        {
            Text = "▸",
            Classes = { "muted" },
            FontSize = 11,
            Width = 14,
            VerticalAlignment = VerticalAlignment.Center
        };

        var label = new TextBlock
        {
            Text = (node.IsBottleneck ? "⚠ " : string.Empty) + node.Operation +
                   (string.IsNullOrWhiteSpace(node.ObjectName) ? string.Empty : $"  ({node.ObjectName})"),
            FontSize = 11.5,
            FontWeight = node.IsBottleneck ? FontWeight.SemiBold : FontWeight.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (node.IsBottleneck)
        {
            label.Bind(TextBlock.ForegroundProperty, label.GetResourceObservable("Token.Sql.PlanBottleneck"));
        }

        var labelHost = new DockPanel { LastChildFill = true, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(chevron, Dock.Left);
        labelHost.Children.Add(chevron);
        labelHost.Children.Add(label);

        var costTrack = new Border
        {
            Width = 70,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        costTrack.Bind(Border.BackgroundProperty, costTrack.GetResourceObservable("Theme.Secondary"));

        var costFill = new Border
        {
            Width = Math.Max(0, 70 * (costPct / 100.0)),
            Height = 6,
            CornerRadius = new CornerRadius(3),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        costFill.Bind(Border.BackgroundProperty, costFill.GetResourceObservable(
            node.IsBottleneck ? "Token.Sql.PlanBottleneck" : "Token.Sql.NodeTable"));
        costTrack.Child = costFill;

        var costText = new TextBlock
        {
            Text = node.EstimatedCost.HasValue ? $"{costPct:F0}% ({node.EstimatedCost:F2})" : "—",
            Classes = { "muted" },
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var rowsText = new TextBlock
        {
            Text = node.ActualRows.HasValue
                ? $"{node.ActualRows} rows"
                : node.EstimatedRows.HasValue
                    ? $"~{node.EstimatedRows} rows"
                    : string.Empty,
            Classes = { "muted" },
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 4, 0)
        };

        Grid.SetColumn(labelHost, 0);
        Grid.SetColumn(costTrack, 1);
        Grid.SetColumn(costText, 2);
        Grid.SetColumn(rowsText, 3);
        row.Children.Add(labelHost);
        row.Children.Add(costTrack);
        row.Children.Add(costText);
        row.Children.Add(rowsText);

        var rowBorder = new Border
        {
            Padding = new Thickness(8, 4),
            CornerRadius = new CornerRadius(4),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = row
        };
        rowBorder.Bind(Border.BackgroundProperty, rowBorder.GetResourceObservable("Theme.Card"));
        rowBorder.Bind(Border.BorderBrushProperty, rowBorder.GetResourceObservable(
            node.IsBottleneck ? "Token.Sql.PlanWarning" : "Theme.Border"));
        rowBorder.BorderThickness = new Thickness(node.IsBottleneck ? 1 : 0, 0, 0, 1);

        var detailsHost = new Border
        {
            IsVisible = false,
            Margin = new Thickness(depth * 18 + 16, 2, 4, 4),
            Padding = new Thickness(10, 8),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1)
        };
        detailsHost.Bind(Border.BackgroundProperty, detailsHost.GetResourceObservable("Theme.Secondary"));
        detailsHost.Bind(Border.BorderBrushProperty, detailsHost.GetResourceObservable(
            node.IsBottleneck ? "Token.Sql.PlanWarning" : "Theme.Border"));

        var isExpanded = false;
        var detailsBuilt = false;

        rowBorder.PointerEntered += (_, _) =>
        {
            if (!isExpanded)
            {
                rowBorder.Bind(Border.BackgroundProperty, rowBorder.GetResourceObservable("Theme.Accent"));
            }
        };
        rowBorder.PointerExited += (_, _) =>
        {
            rowBorder.Bind(Border.BackgroundProperty, rowBorder.GetResourceObservable(
                isExpanded ? "Theme.Secondary" : "Theme.Card"));
        };
        rowBorder.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(rowBorder).Properties.IsLeftButtonPressed)
                return;

            isExpanded = !isExpanded;
            chevron.Text = isExpanded ? "▾" : "▸";
            rowBorder.Bind(Border.BackgroundProperty, rowBorder.GetResourceObservable(
                isExpanded ? "Theme.Secondary" : "Theme.Card"));

            if (isExpanded && !detailsBuilt)
            {
                detailsHost.Child = BuildNodeDetails(node, costPct);
                detailsBuilt = true;
            }

            detailsHost.IsVisible = isExpanded;
            e.Handled = true;
        };

        _treePanel.Children.Add(rowBorder);
        _treePanel.Children.Add(detailsHost);

        if (node.Children is not null)
        {
            foreach (var child in node.Children)
            {
                RenderTreeRow(child, depth + 1, maxCost);
            }
        }
    }

    private static Control BuildNodeDetails(SqlExecutionPlanNode node, double costPct)
    {
        var stack = new StackPanel { Spacing = 6 };
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,*")
        };

        var pairs = new List<(string Label, string Value)>
        {
            ("Operation", node.Operation)
        };
        if (!string.IsNullOrWhiteSpace(node.ObjectName))
            pairs.Add(("Object", node.ObjectName));
        if (!string.IsNullOrWhiteSpace(node.IndexName))
            pairs.Add(("Index", node.IndexName));
        if (node.EstimatedCost.HasValue)
            pairs.Add(("Est. Cost", $"{node.EstimatedCost.Value:F4} ({costPct:F1}%)"));
        if (node.EstimatedRows.HasValue)
            pairs.Add(("Est. Rows", $"{node.EstimatedRows.Value:N0}"));
        if (node.ActualRows.HasValue)
            pairs.Add(("Actual Rows", $"{node.ActualRows.Value:N0}"));
        if (node.DurationMs.HasValue)
            pairs.Add(("Duration", $"{node.DurationMs.Value:F2} ms"));
        pairs.Add(("Children", (node.Children?.Count ?? 0).ToString(CultureInfo.InvariantCulture)));

        var rowCount = (pairs.Count + 1) / 2;
        for (var r = 0; r < rowCount; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }

        for (var i = 0; i < pairs.Count; i++)
        {
            var r = i / 2;
            var colOffset = (i % 2) * 2;
            var keyTb = new TextBlock
            {
                Text = pairs[i].Label + ":",
                Classes = { "muted" },
                FontSize = 11,
                Margin = new Thickness(colOffset == 0 ? 0 : 16, 2, 8, 2),
                VerticalAlignment = VerticalAlignment.Center
            };
            var valTb = new SelectableTextBlock
            {
                Text = pairs[i].Value,
                FontSize = 11,
                FontWeight = i == 0 ? FontWeight.SemiBold : FontWeight.Normal,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 8, 2),
                VerticalAlignment = VerticalAlignment.Center
            };
            if (i == 0 && node.IsBottleneck)
            {
                valTb.Bind(TextBlock.ForegroundProperty, valTb.GetResourceObservable("Token.Sql.PlanBottleneck"));
            }

            Grid.SetRow(keyTb, r);
            Grid.SetColumn(keyTb, colOffset);
            Grid.SetRow(valTb, r);
            Grid.SetColumn(valTb, colOffset + 1);
            grid.Children.Add(keyTb);
            grid.Children.Add(valTb);
        }

        stack.Children.Add(grid);

        if (node.Warnings is { Count: > 0 })
        {
            var warnPanel = new StackPanel { Spacing = 2, Margin = new Thickness(0, 2, 0, 0) };
            foreach (var warning in node.Warnings)
            {
                var warnTb = new SelectableTextBlock
                {
                    Text = $"⚠ {warning}",
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap
                };
                warnTb.Bind(TextBlock.ForegroundProperty, warnTb.GetResourceObservable("Token.Sql.PlanWarning"));
                warnPanel.Children.Add(warnTb);
            }

            stack.Children.Add(warnPanel);
        }

        return stack;
    }

    private static (int Count, int Bottlenecks, double MaxCost) AnalyzeStats(SqlExecutionPlanNode node)
    {
        var count = 1;
        var bottlenecks = node.IsBottleneck ? 1 : 0;
        var maxCost = node.EstimatedCost ?? 0;

        if (node.Children is not null)
        {
            foreach (var child in node.Children)
            {
                var (c, b, m) = AnalyzeStats(child);
                count += c;
                bottlenecks += b;
                if (m > maxCost) maxCost = m;
            }
        }

        return (count, bottlenecks, maxCost);
    }

    private static Button MakeBtn(string text, string cls, Action onClick)
    {
        var btn = new Button
        {
            Content = text,
            Classes = { cls },
            FontSize = 11,
            MinHeight = 24,
            Padding = new Thickness(8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private sealed class PlanGraphCanvas : Control
    {
        private const double NodeWidth = 188;
        private const double NodeHeight = 74;
        private const double GapX = 48;
        private const double GapY = 20;

        private sealed class LayoutNode(SqlExecutionPlanNode model)
        {
            public SqlExecutionPlanNode Model { get; } = model;
            public List<LayoutNode> Children { get; } = [];
            public double X { get; set; }
            public double Y { get; set; }
            public double SubtreeHeight { get; set; }
        }

        private LayoutNode? _root;
        private double _maxCost = 1;
        private double _zoom = 1.0;
        private Point _pan = new(24, 20);
        private bool _isPanning;
        private Point _lastPointer;

        public PlanGraphCanvas()
        {
            ClipToBounds = true;
            Focusable = true;
        }

        public void LoadPlan(SqlExecutionPlanNode? root, double maxCost)
        {
            _maxCost = Math.Max(0.0001, maxCost);
            if (root is null)
            {
                _root = null;
                InvalidateVisual();
                return;
            }

            _root = BuildTree(root);
            MeasureSubtree(_root);
            AssignPositions(_root, depth: 0, startY: 0);
            ResetView();
        }

        public void ResetView()
        {
            _zoom = 1.0;
            // Anchor the viewport directly on the root node so tall trees (e.g. 100+ ops) are never off-screen.
            _pan = _root is not null
                ? new Point(24 - _root.X * _zoom, 24 - _root.Y * _zoom)
                : new Point(24, 20);
            InvalidateVisual();
        }

        public void AdjustZoom(double factor)
        {
            _zoom = Math.Clamp(_zoom * factor, 0.35, 2.5);
            InvalidateVisual();
        }

        private static LayoutNode BuildTree(SqlExecutionPlanNode node)
        {
            var ln = new LayoutNode(node);
            if (node.Children is not null)
            {
                foreach (var child in node.Children)
                {
                    ln.Children.Add(BuildTree(child));
                }
            }

            return ln;
        }

        private static void MeasureSubtree(LayoutNode node)
        {
            if (node.Children.Count == 0)
            {
                node.SubtreeHeight = NodeHeight;
                return;
            }

            double total = 0;
            for (var i = 0; i < node.Children.Count; i++)
            {
                MeasureSubtree(node.Children[i]);
                total += node.Children[i].SubtreeHeight;
                if (i < node.Children.Count - 1) total += GapY;
            }

            node.SubtreeHeight = Math.Max(NodeHeight, total);
        }

        private static void AssignPositions(LayoutNode node, int depth, double startY)
        {
            node.X = depth * (NodeWidth + GapX);
            node.Y = startY + (node.SubtreeHeight - NodeHeight) * 0.5;

            var cy = startY;
            foreach (var child in node.Children)
            {
                AssignPositions(child, depth + 1, cy);
                cy += child.SubtreeHeight + GapY;
            }
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            _isPanning = true;
            _lastPointer = e.GetPosition(this);
            e.Pointer.Capture(this);
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (!_isPanning) return;
            var pt = e.GetPosition(this);
            var delta = pt - _lastPointer;
            _lastPointer = pt;
            _pan = new Point(_pan.X + delta.X, _pan.Y + delta.Y);
            InvalidateVisual();
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            _isPanning = false;
            e.Pointer.Capture(null);
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                AdjustZoom(e.Delta.Y > 0 ? 1.12 : 0.89);
                e.Handled = true;
            }
            else
            {
                _pan = new Point(_pan.X + e.Delta.X * 28, _pan.Y + e.Delta.Y * 28);
                InvalidateVisual();
                e.Handled = true;
            }
        }

        public override void Render(DrawingContext context)
        {
            var bg = ResolveBrush("Editor.Background");
            var card = ResolveBrush("Theme.Card") ?? bg;
            var fg = ResolveBrush("Theme.Foreground");
            var muted = ResolveBrush("Theme.MutedForeground") ?? fg;
            var border = ResolveBrush("Theme.Border") ?? muted;
            var accent = ResolveBrush("Token.Sql.NodeTable") ?? fg;
            var warning = ResolveBrush("Token.Sql.PlanWarning") ?? accent;
            var bottleneck = ResolveBrush("Token.Sql.PlanBottleneck") ?? warning;

            if (bg is not null) context.FillRectangle(bg, new Rect(Bounds.Size));
            if (_root is null) return;

            using (context.PushTransform(Matrix.CreateScale(_zoom, _zoom) * Matrix.CreateTranslation(_pan.X, _pan.Y)))
            {
                RenderEdges(context, _root, border, accent);
                RenderNodes(context, _root, card, fg, muted, border, accent, warning, bottleneck);
            }
        }

        private void RenderEdges(DrawingContext ctx, LayoutNode node, IBrush? border, IBrush? accent)
        {
            var p1 = new Point(node.X + NodeWidth, node.Y + NodeHeight * 0.5);
            foreach (var child in node.Children)
            {
                var p2 = new Point(child.X, child.Y + NodeHeight * 0.5);
                var midX = (p1.X + p2.X) * 0.5;
                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    g.BeginFigure(p1, false);
                    g.CubicBezierTo(new Point(midX, p1.Y), new Point(midX, p2.Y), p2);
                }

                var pen = new Pen(child.Model.IsBottleneck ? accent ?? border : border, child.Model.IsBottleneck ? 1.8 : 1.3);
                ctx.DrawGeometry(null, pen, geo);
                RenderEdges(ctx, child, border, accent);
            }
        }

        private void RenderNodes(
            DrawingContext ctx,
            LayoutNode node,
            IBrush? card,
            IBrush? fg,
            IBrush? muted,
            IBrush? border,
            IBrush? accent,
            IBrush? warning,
            IBrush? bottleneck)
        {
            var rect = new Rect(node.X, node.Y, NodeWidth, NodeHeight);
            var isBad = node.Model.IsBottleneck;
            var costPct = node.Model.EstimatedCost.HasValue
                ? Math.Clamp(node.Model.EstimatedCost.Value / _maxCost, 0, 1)
                : 0;

            if (card is not null) ctx.FillRectangle(card, rect, 6);
            ctx.DrawRectangle(null, new Pen(isBad ? warning ?? border : border, isBad ? 1.5 : 1), rect, 6);

            // Relative cost accent bar along top edge
            if (costPct > 0)
            {
                var barColor = isBad ? bottleneck : accent;
                if (barColor is not null)
                {
                    ctx.FillRectangle(barColor, new Rect(rect.X + 1, rect.Y + 1, Math.Max(4, (rect.Width - 2) * costPct), 4), 2);
                }
            }

            var title = (isBad ? "⚠ " : string.Empty) + node.Model.Operation;
            if (fg is not null)
            {
                DrawText(ctx, Truncate(title, 24), rect.X + 10, rect.Y + 11, 11.5, FontWeight.SemiBold, isBad ? bottleneck ?? fg : fg);
            }

            var sub = string.Join(" · ", new[] { node.Model.ObjectName, node.Model.IndexName }.Where(s => !string.IsNullOrWhiteSpace(s)));
            if (muted is not null && sub.Length > 0)
            {
                DrawText(ctx, Truncate(sub, 28), rect.X + 10, rect.Y + 30, 10.5, FontWeight.Normal, muted);
            }

            var costLabel = node.Model.EstimatedCost.HasValue
                ? $"Cost {costPct * 100:F0}% ({node.Model.EstimatedCost:F2})"
                : "Cost —";
            var rowsLabel = node.Model.ActualRows.HasValue
                ? $"{node.Model.ActualRows} rows"
                : node.Model.EstimatedRows.HasValue
                    ? $"~{node.Model.EstimatedRows} rows"
                    : string.Empty;

            if (muted is not null)
            {
                DrawText(ctx, costLabel, rect.X + 10, rect.Y + 50, 10.5, FontWeight.Medium, muted);
                if (rowsLabel.Length > 0)
                {
                    DrawText(ctx, rowsLabel, rect.Right - 64, rect.Y + 50, 10.5, FontWeight.Normal, muted);
                }
            }

            foreach (var child in node.Children)
            {
                RenderNodes(ctx, child, card, fg, muted, border, accent, warning, bottleneck);
            }
        }

        private static string Truncate(string text, int max) =>
            text.Length <= max ? text : text[..(max - 1)] + "…";

        private static void DrawText(DrawingContext ctx, string text, double x, double y, double size, FontWeight weight, IBrush brush)
        {
            var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Inter, Segoe UI, sans-serif", FontStyle.Normal, weight), size, brush);
            ctx.DrawText(ft, new Point(x, y));
        }

        private IBrush? ResolveBrush(string key) =>
            this.TryFindResource(key, ActualThemeVariant, out var val) && val is IBrush b
                ? b
                : Application.Current?.TryFindResource(key, ActualThemeVariant, out var ab) == true && ab is IBrush appBrush
                    ? appBrush
                    : null;
    }
}
