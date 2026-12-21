using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using NetStar.Core.Sql;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Sql;

/// <summary>
/// Interactive ER diagram renderer built with Avalonia <see cref="DrawingContext"/>.
/// Automatically lays out tables and foreign-key relationships, supports dragging tables,
/// panning, zooming (<c>Ctrl+wheel</c>), hover edge highlighting, and live theme switching.
/// </summary>
public sealed class SqlErDiagramControl : UserControl
{
    private readonly ErCanvas _canvas;
    private readonly TextBlock _infoText = new() { Classes = { "muted" }, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
    private DbSchemaNode? _currentSchema;

    public SqlErDiagramControl()
    {
        _canvas = new ErCanvas();

        var exportHtmlBtn = new Button { Content = "Export HTML", Classes = { "primary" }, FontSize = 11, Height = 24, Padding = new Thickness(8, 1) };
        exportHtmlBtn.Click += async (_, _) => await ExportAsync(asHtml: true);

        var exportSvgBtn = new Button { Content = "Export SVG", Classes = { "ghost" }, FontSize = 11, Height = 24, Padding = new Thickness(8, 1) };
        exportSvgBtn.Click += async (_, _) => await ExportAsync(asHtml: false);

        var fitBtn = new Button { Content = "Fit View", Classes = { "secondary" }, FontSize = 11, Height = 24, Padding = new Thickness(8, 1) };
        fitBtn.Click += (_, _) => _canvas.ResetView();

        var zoomInBtn = new Button { Content = "+", Classes = { "ghost" }, FontSize = 12, Height = 24, Padding = new Thickness(8, 1) };
        zoomInBtn.Click += (_, _) => _canvas.AdjustZoom(1.2);

        var zoomOutBtn = new Button { Content = "−", Classes = { "ghost" }, FontSize = 12, Height = 24, Padding = new Thickness(8, 1) };
        zoomOutBtn.Click += (_, _) => _canvas.AdjustZoom(0.8);

        var rightBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Children = { zoomOutBtn, zoomInBtn, fitBtn, exportSvgBtn, exportHtmlBtn }
        };

        var headerDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(rightBar, Dock.Right);
        headerDock.Children.Add(rightBar);
        headerDock.Children.Add(_infoText);

        var header = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(10, 5),
            Child = headerDock
        };
        header.Bind(Border.BackgroundProperty, header.GetResourceObservable("Theme.Card"));
        header.Bind(Border.BorderBrushProperty, header.GetResourceObservable("Theme.Border"));

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(header, 0);
        Grid.SetRow(_canvas, 1);
        root.Children.Add(header);
        root.Children.Add(_canvas);
        Content = root;
    }

    public void AttachThemeService(IThemeService? themeService) => _canvas.AttachThemeService(themeService);

    public void LoadSchema(DbSchemaNode schema)
    {
        _currentSchema = schema;
        _canvas.LoadSchema(schema);
        var fkCount = schema.Tables.Sum(t => t.ForeignKeys.Count);
        _infoText.Text = $"ER Diagram: {schema.Name} · {schema.Tables.Count} tables · {fkCount} relationships";
    }

    private async Task ExportAsync(bool asHtml)
    {
        if (_currentSchema is null) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = asHtml ? "Export ER Diagram to HTML" : "Export ER Diagram to SVG",
            SuggestedFileName = asHtml ? $"er-{_currentSchema.Name}.html" : $"er-{_currentSchema.Name}.svg",
            DefaultExtension = asHtml ? "html" : "svg"
        });
        if (file is null) return;

        var palette = _canvas.GetActivePalette();
        var positions = _canvas.GetTablePositions();
        var output = asHtml
            ? SqlErDiagramExporter.GenerateHtml(_currentSchema, positions, palette)
            : SqlErDiagramExporter.GenerateSvg(_currentSchema, positions, palette);

        await File.WriteAllTextAsync(file.Path.LocalPath, output);
        _infoText.Text = $"Exported ER diagram to {Path.GetFileName(file.Path.LocalPath)}";
    }

    private sealed class ErCanvas : Control
    {
        private const double TableWidth = 210;
        private const double HeaderHeight = 28;
        private const double RowHeight = 20;

        private sealed class TableBox(DbTableDefinition table, Point position)
        {
            public DbTableDefinition Table { get; } = table;
            public Point Position { get; set; } = position;
            public double Height => HeaderHeight + Math.Max(1, Table.Columns.Count) * RowHeight + 8;
            public Rect Bounds => new(Position.X, Position.Y, TableWidth, Height);
        }

        private readonly List<TableBox> _boxes = [];
        private readonly Typeface _font = new("Inter, Segoe UI, sans-serif");
        private IThemeService? _themeService;
        private double _zoom = 1.0;
        private Point _pan = new(24, 24);
        private TableBox? _dragBox;
        private TableBox? _hoverBox;
        private bool _isPanning;
        private Point _lastPointer;

        public ErCanvas()
        {
            ClipToBounds = true;
            Focusable = true;
        }

        public void AttachThemeService(IThemeService? themeService)
        {
            if (_themeService is not null)
            {
                _themeService.ThemeChanged -= OnThemeChanged;
            }

            _themeService = themeService;
            if (_themeService is not null)
            {
                _themeService.ThemeChanged += OnThemeChanged;
            }
        }

        private void OnThemeChanged(object? sender, ThemeDefinition e) => InvalidateVisual();

        public void LoadSchema(DbSchemaNode schema)
        {
            _boxes.Clear();
            var cols = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(schema.Tables.Count)));
            for (var i = 0; i < schema.Tables.Count; i++)
            {
                var col = i % cols;
                var row = i / cols;
                _boxes.Add(new TableBox(schema.Tables[i], new Point(col * 280, row * 240)));
            }

            ResetView();
        }

        public void ResetView()
        {
            _zoom = 1.0;
            _pan = new Point(24, 24);
            InvalidateVisual();
        }

        public void AdjustZoom(double factor)
        {
            _zoom = Math.Clamp(_zoom * factor, 0.35, 2.5);
            InvalidateVisual();
        }

        public IReadOnlyDictionary<string, (double X, double Y)> GetTablePositions() =>
            _boxes.ToDictionary(b => b.Table.Ref.Name, b => (b.Position.X, b.Position.Y), StringComparer.OrdinalIgnoreCase);

        public SqlErThemePalette GetActivePalette()
        {
            string Hex(string key, string fallbackKey)
            {
                if (ResolveBrush(key) is SolidColorBrush scb) return scb.Color.ToString();
                if (ResolveBrush(fallbackKey) is SolidColorBrush fb) return fb.Color.ToString();
                return "currentColor";
            }

            return new SqlErThemePalette(
                Background: Hex("Editor.Background", "Theme.Background"),
                Card: Hex("Theme.Card", "Theme.Background"),
                Header: Hex("Theme.Secondary", "Theme.Card"),
                Foreground: Hex("Theme.Foreground", "Editor.Foreground"),
                MutedForeground: Hex("Theme.MutedForeground", "Theme.Foreground"),
                Border: Hex("Theme.Border", "Theme.MutedForeground"),
                TableAccent: Hex("Token.Sql.NodeTable", "Theme.Foreground"),
                RelationLine: Hex("Theme.Primary", "Theme.Border"));
        }

        private Point ScreenToWorld(Point p) => new((p.X - _pan.X) / _zoom, (p.Y - _pan.Y) / _zoom);

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var screen = e.GetPosition(this);
            var world = ScreenToWorld(screen);
            _lastPointer = screen;

            _dragBox = _boxes.LastOrDefault(b => b.Bounds.Contains(world));
            if (_dragBox is null)
            {
                _isPanning = true;
            }

            e.Pointer.Capture(this);
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var screen = e.GetPosition(this);
            var delta = screen - _lastPointer;
            _lastPointer = screen;

            if (_dragBox is not null)
            {
                _dragBox.Position = new Point(_dragBox.Position.X + delta.X / _zoom, _dragBox.Position.Y + delta.Y / _zoom);
                InvalidateVisual();
                return;
            }

            if (_isPanning)
            {
                _pan = new Point(_pan.X + delta.X, _pan.Y + delta.Y);
                InvalidateVisual();
                return;
            }

            var hovered = _boxes.LastOrDefault(b => b.Bounds.Contains(ScreenToWorld(screen)));
            if (hovered != _hoverBox)
            {
                _hoverBox = hovered;
                InvalidateVisual();
            }
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            _dragBox = null;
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
        }

        public override void Render(DrawingContext context)
        {
            var bg = ResolveBrush("Editor.Background");
            var card = ResolveBrush("Theme.Card") ?? bg;
            var fg = ResolveBrush("Theme.Foreground");
            var muted = ResolveBrush("Theme.MutedForeground") ?? fg;
            var border = ResolveBrush("Theme.Border") ?? muted;
            var tableAccent = ResolveBrush("Token.Sql.NodeTable") ?? fg;
            var primary = ResolveBrush("Theme.Primary") ?? tableAccent;

            if (bg is not null)
            {
                context.FillRectangle(bg, new Rect(Bounds.Size));
            }

            using (context.PushTransform(Matrix.CreateScale(_zoom, _zoom) * Matrix.CreateTranslation(_pan.X, _pan.Y)))
            {
                var boxMap = _boxes.ToDictionary(b => b.Table.Ref.Name, StringComparer.OrdinalIgnoreCase);

                // Draw FK relationship lines first
                foreach (var src in _boxes)
                {
                    foreach (var fk in src.Table.ForeignKeys)
                    {
                        if (!boxMap.TryGetValue(fk.TargetTable, out var tgt))
                        {
                            continue;
                        }

                        var highlighted = _hoverBox == src || _hoverBox == tgt;
                        var pen = new Pen(highlighted ? primary : border, highlighted ? 2.0 : 1.3);
                        var p1 = new Point(src.Bounds.Center.X, src.Bounds.Center.Y);
                        var p2 = new Point(tgt.Bounds.Center.X, tgt.Bounds.Center.Y);
                        context.DrawLine(pen, p1, p2);
                    }
                }

                // Draw table boxes
                foreach (var box in _boxes)
                {
                    var rect = box.Bounds;
                    var isHovered = box == _hoverBox;
                    if (card is not null)
                    {
                        context.FillRectangle(card, rect, 6);
                    }

                    var headerRect = new Rect(rect.X, rect.Y, rect.Width, HeaderHeight);
                    var secondary = ResolveBrush("Theme.Secondary") ?? card;
                    if (secondary is not null)
                    {
                        context.FillRectangle(secondary, headerRect, 6);
                    }

                    var stroke = isHovered ? primary : border;
                    if (stroke is not null)
                    {
                        context.DrawRectangle(null, new Pen(stroke, isHovered ? 1.8 : 1), rect, 6);
                        context.DrawLine(new Pen(border ?? stroke, 1), new Point(rect.X, rect.Y + HeaderHeight), new Point(rect.Right, rect.Y + HeaderHeight));
                    }

                    if (tableAccent is not null)
                    {
                        DrawText(context, box.Table.Ref.Name, rect.X + 10, rect.Y + 6, 12, FontWeight.SemiBold, tableAccent);
                    }

                    var y = rect.Y + HeaderHeight + 4;
                    foreach (var col in box.Table.Columns)
                    {
                        var prefix = col.IsPrimaryKey ? "PK " : string.Empty;
                        if (fg is not null)
                        {
                            DrawText(context, $"{prefix}{col.Name}", rect.X + 10, y, 11, col.IsPrimaryKey ? FontWeight.SemiBold : FontWeight.Normal, fg);
                        }

                        if (muted is not null)
                        {
                            DrawText(context, col.DataType, rect.Right - 72, y, 10.5, FontWeight.Normal, muted);
                        }

                        y += RowHeight;
                    }
                }
            }
        }

        private void DrawText(DrawingContext ctx, string text, double x, double y, double size, FontWeight weight, IBrush brush)
        {
            var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(_font.FontFamily, FontStyle.Normal, weight), size, brush);
            ctx.DrawText(ft, new Point(x, y));
        }

        private IBrush? ResolveBrush(string key) =>
            this.TryFindResource(key, ActualThemeVariant, out var val) && val is IBrush brush
                ? brush
                : Application.Current?.TryFindResource(key, ActualThemeVariant, out var appVal) == true && appVal is IBrush appBrush
                    ? appBrush
                    : null;
    }
}
