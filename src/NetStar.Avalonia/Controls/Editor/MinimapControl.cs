using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using NetStar.Core.Editor;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Editor;

/// <summary>
/// Vlastní odzoomovaný scrollbar (minimap) vykreslovaný přímo přes DrawingContext.
/// Optimalizovaný i pro soubory se stovkami tisíc řádků (konstantní počet vykreslených řádků dle výšky ovládacího prvku)
/// a připravený zvýrazňovat řádky s tipy, varováními a chybami z pluginů.
/// </summary>
public sealed class MinimapControl : Control
{
    public const double DefaultWidth = 96;

    private TextDocument? _document;
    private IThemeService? _themeService;
    private IReadOnlyDictionary<int, DiagnosticSeverity> _lineMarkers = new Dictionary<int, DiagnosticSeverity>();

    private int _firstVisibleLine;
    private int _visibleLineCount = 1;
    private bool _isDragging;

    private IBrush? _backgroundBrush;
    private IBrush? _borderBrush;
    private IBrush? _codeBrush;
    private IBrush? _viewportBrush;
    private IPen? _viewportBorderPen;
    private IBrush? _errorBrush;
    private IBrush? _warningBrush;
    private IBrush? _infoBrush;

    public event EventHandler<double>? ScrollFractionRequested;

    public MinimapControl()
    {
        Width = DefaultWidth;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Hand);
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

        InvalidateThemeCache();
    }

    public void SetDocument(TextDocument? document)
    {
        _document = document;
        InvalidateVisual();
    }

    public void SetViewport(int firstVisibleLine, int visibleLineCount)
    {
        if (_firstVisibleLine == firstVisibleLine && _visibleLineCount == visibleLineCount)
        {
            return;
        }

        _firstVisibleLine = Math.Max(0, firstVisibleLine);
        _visibleLineCount = Math.Max(1, visibleLineCount);
        InvalidateVisual();
    }

    /// <summary>
    /// Nastaví zvýraznění řádků na minimapě (tipy / warningy / chyby).
    /// Jádro tuto kolekci nechává prázdnou, plnit ji budou pluginy.
    /// </summary>
    public void SetLineMarkers(IReadOnlyDictionary<int, DiagnosticSeverity>? markers)
    {
        _lineMarkers = markers ?? new Dictionary<int, DiagnosticSeverity>();
        InvalidateVisual();
    }

    public void InvalidateThemeCache()
    {
        _backgroundBrush = null;
        _borderBrush = null;
        _codeBrush = null;
        _viewportBrush = null;
        _viewportBorderPen = null;
        _errorBrush = null;
        _warningBrush = null;
        _infoBrush = null;
        InvalidateVisual();
    }

    private void EnsureBrushes()
    {
        if (_backgroundBrush is not null)
        {
            return;
        }

        var bg = ResolveBrush("Editor.Background") ?? Brushes.Transparent;
        var fg = ResolveColor("Editor.Foreground");
        var border = ResolveBrush("Theme.Border") ?? Brushes.Transparent;
        var selection = ResolveColor("Editor.Selection");

        _backgroundBrush = bg;
        _borderBrush = border;
        _codeBrush = new SolidColorBrush(Color.FromArgb(95, fg.R, fg.G, fg.B));
        _viewportBrush = new SolidColorBrush(Color.FromArgb(70, selection.R, selection.G, selection.B));
        _viewportBorderPen = new Pen(new SolidColorBrush(Color.FromArgb(140, fg.R, fg.G, fg.B)), 1);

        _errorBrush = ResolveBrush("Token.Diagnostic.Error") ?? _codeBrush;
        _warningBrush = ResolveBrush("Token.Diagnostic.Warning") ?? _codeBrush;
        _infoBrush = ResolveBrush("Token.Diagnostic.Info") ?? _codeBrush;
    }

    private IBrush? ResolveBrush(string key) =>
        Application.Current?.TryFindResource(key, out var value) == true && value is IBrush brush
            ? brush
            : null;

    private Color ResolveColor(string key)
    {
        if (Application.Current?.TryFindResource($"{key}Color", out var c) == true && c is Color color)
        {
            return color;
        }

        if (Application.Current?.TryFindResource(key, out var b) == true && b is ISolidColorBrush solid)
        {
            return solid.Color;
        }

        return Colors.Gray;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        EnsureBrushes();

        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        context.FillRectangle(_backgroundBrush!, new Rect(0, 0, width, height));
        context.FillRectangle(_borderBrush!, new Rect(0, 0, 1, height));

        if (_document is null || _document.LineCount == 0)
        {
            return;
        }

        var lineCount = _document.LineCount;
        const double rowStep = 3.0;
        const double barHeight = 2.0;
        const double paddingLeft = 6.0;
        var maxBarWidth = Math.Max(4.0, width - paddingLeft - 6.0);

        // Pokud je soubor kratší než výška minimapy, kreslíme 1:1; u velkých souborů vzorkujeme.
        var maxRows = Math.Max(1, (int)Math.Floor(height / rowStep));
        var scaleLinesPerRow = lineCount <= maxRows ? 1.0 : (double)lineCount / maxRows;
        var renderedRows = Math.Min(lineCount, maxRows);
        var virtualTotalHeight = Math.Min(height, renderedRows * rowStep);

        for (var row = 0; row < renderedRows; row++)
        {
            var lineIndex = Math.Min(lineCount - 1, (int)Math.Floor(row * scaleLinesPerRow));
            var line = _document.GetLine(lineIndex);
            var y = row * rowStep;

            if (line.Length > 0)
            {
                var (lead, contentLen) = MeasureLineSpan(line);
                if (contentLen > 0)
                {
                    var x = paddingLeft + Math.Min(maxBarWidth - 2, lead * 0.9);
                    var w = Math.Clamp(contentLen * 0.9, 2.0, maxBarWidth - (x - paddingLeft));
                    context.FillRectangle(_codeBrush!, new Rect(x, y, w, barHeight));
                }
            }
        }

        // Zvýraznění řádků s tipy, warningy a chybami (přes celou šířku minimapy pro dobrou viditelnost).
        if (_lineMarkers.Count > 0)
        {
            foreach (var (lineIndex, severity) in _lineMarkers)
            {
                if (lineIndex < 0 || lineIndex >= lineCount)
                {
                    continue;
                }

                var y = lineCount <= maxRows
                    ? lineIndex * rowStep
                    : ((double)lineIndex / lineCount) * virtualTotalHeight;

                var markerBrush = severity switch
                {
                    DiagnosticSeverity.Error => _errorBrush!,
                    DiagnosticSeverity.Warning => _warningBrush!,
                    _ => _infoBrush!
                };

                context.FillRectangle(markerBrush, new Rect(1, y, width - 1, Math.Max(2.5, barHeight)));
            }
        }

        // Indikátor aktuálně viditelného okna (viewport thumb).
        var startFraction = (double)_firstVisibleLine / Math.Max(1, lineCount);
        var lengthFraction = Math.Min(1.0, (double)_visibleLineCount / Math.Max(1, lineCount));
        var viewportY = Math.Clamp(startFraction * virtualTotalHeight, 0, Math.Max(0, virtualTotalHeight - 10));
        var viewportH = Math.Clamp(lengthFraction * virtualTotalHeight, 12, Math.Max(12, virtualTotalHeight - viewportY));

        var viewportRect = new Rect(1, viewportY, Math.Max(0, width - 2), viewportH);
        context.FillRectangle(_viewportBrush!, viewportRect);
        context.DrawRectangle(null, _viewportBorderPen, viewportRect);
    }

    private static (int LeadingSpaces, int ContentLength) MeasureLineSpan(string line)
    {
        var lead = 0;
        var len = Math.Min(line.Length, 160);
        while (lead < len && char.IsWhiteSpace(line[lead]))
        {
            lead++;
        }

        var end = len;
        while (end > lead && char.IsWhiteSpace(line[end - 1]))
        {
            end--;
        }

        return (lead, Math.Max(0, end - lead));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _isDragging = true;
            e.Pointer.Capture(this);
            EmitScrollFraction(e.GetPosition(this).Y);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_isDragging)
        {
            EmitScrollFraction(e.GetPosition(this).Y);
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_isDragging)
        {
            _isDragging = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    private void EmitScrollFraction(double pointerY)
    {
        if (_document is null || _document.LineCount == 0 || Bounds.Height <= 0)
        {
            return;
        }

        var maxRows = Math.Max(1, (int)Math.Floor(Bounds.Height / 3.0));
        var virtualHeight = Math.Min(Bounds.Height, Math.Min(_document.LineCount, maxRows) * 3.0);
        if (virtualHeight <= 0)
        {
            return;
        }

        var fraction = Math.Clamp(pointerY / virtualHeight, 0.0, 1.0);
        ScrollFractionRequested?.Invoke(this, fraction);
    }

    private void OnThemeChanged(object? sender, ThemeDefinition e) =>
        global::Avalonia.Threading.Dispatcher.UIThread.Post(InvalidateThemeCache);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_themeService is not null)
        {
            _themeService.ThemeChanged -= OnThemeChanged;
            _themeService.ThemeChanged += OnThemeChanged;
        }

        InvalidateThemeCache();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_themeService is not null)
        {
            _themeService.ThemeChanged -= OnThemeChanged;
        }
    }
}
