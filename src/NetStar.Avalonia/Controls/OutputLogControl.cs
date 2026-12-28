using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Rendering;
using Avalonia.Threading;
using Avalonia.Utilities;
using NetStar.Core.Terminal;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls;

/// <summary>
/// Read-only, virtualized multiline log control for the Output panel.
/// Supports word wrapping, ANSI colors/bold/underline, timestamps, error styling,
/// clickable URLs and file links, cross-line mouse/Shift+Click selection,
/// Ctrl+C / Ctrl+A, context menu, auto-scrolling, and live theme switching.
/// </summary>
public sealed class OutputLogControl : Control, ICustomHitTest, IDisposable
{
    private const double PaddingX = 12;
    private const double PaddingY = 8;
    private const double LineGap = 3;
    private const double ScrollbarWidth = 6;
    private const double ScrollbarHitWidth = 12;
    private const double ScrollbarMargin = 3;
    private const double ScrollbarMinThumbHeight = 24;
    private const double DragThresholdSq = 16.0;
    private const double WheelPixelsPerNotch = 54.0;
    private const int MaxCachedLayouts = 256;

    private static readonly FontFamily DefaultMonoFont =
        new("JetBrains Mono, Cascadia Code, Fira Code, monospace");

    private readonly OutputLogBuffer _buffer;
    private readonly List<double> _lineHeights = [];
    private readonly List<bool> _lineMeasured = [];
    private readonly Dictionary<int, TextLayout> _layoutCache = new();
    private readonly LinkedList<int> _layoutLru = new();
    private readonly Dictionary<int, LinkedListNode<int>> _layoutLruNodes = new();
    private readonly Dictionary<string, SolidColorBrush> _hexBrushCache = new(StringComparer.OrdinalIgnoreCase);

    private IThemeService? _themeService;
    private double _fontSize = 12;
    private double _singleLineHeight = 18;
    private double _approxCharWidth = 7.2;
    private double _lastWrapWidth = -1;
    private double _totalContentHeight;
    private double _scrollY;
    private bool _followTail = true;
    private bool _scrollEndQueued;

    // Selection state
    private OutputLogPosition? _selectionAnchor;
    private OutputLogPosition? _selectionCaret;
    private bool _isSelecting;
    private Point _pointerDownPos;
    private bool _pointerDragged;
    private TerminalLink? _pendingLinkClick;

    // Scrollbar drag/hover state
    private bool _isDraggingScrollbar;
    private bool _isScrollbarHovered;
    private double _scrollbarGrabOffset;

    // Theme brushes (resolved from DynamicResource / IThemeService — no hardcoded colors)
    private IBrush? _bgBrush;
    private IBrush? _fgBrush;
    private IBrush? _mutedBrush;
    private IBrush? _errorBrush;
    private IBrush? _linkBrush;
    private IBrush? _selectionBrush;
    private IBrush? _scrollbarBrush;
    private IBrush? _scrollbarHoverBrush;
    private bool _brushesDirty = true;

    private readonly MenuItem _copyMenuItem;
    private readonly MenuItem _copyAllMenuItem;
    private readonly MenuItem _selectAllMenuItem;
    private readonly MenuItem _clearMenuItem;
    private bool _disposed;

    public OutputLogControl(int maxLines = OutputLogBuffer.DefaultMaxLines)
    {
        _buffer = new OutputLogBuffer(maxLines);

        Focusable = true;
        IsHitTestVisible = true;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Ibeam);

        UpdateFontMetrics();

        _copyMenuItem = new MenuItem { Header = "Copy", InputGesture = new KeyGesture(Key.C, KeyModifiers.Control) };
        _copyMenuItem.Click += async (_, _) => await CopySelectionAsync();

        _copyAllMenuItem = new MenuItem { Header = "Copy All" };
        _copyAllMenuItem.Click += async (_, _) => await CopyAllAsync();

        _selectAllMenuItem = new MenuItem { Header = "Select All", InputGesture = new KeyGesture(Key.A, KeyModifiers.Control) };
        _selectAllMenuItem.Click += (_, _) => SelectAll();

        _clearMenuItem = new MenuItem { Header = "Clear" };
        _clearMenuItem.Click += (_, _) => Clear();

        ActualThemeVariantChanged += (_, _) => InvalidateTheme();

        var menu = new ContextMenu
        {
            Items =
            {
                _copyMenuItem,
                _copyAllMenuItem,
                _selectAllMenuItem,
                new Separator(),
                _clearMenuItem
            }
        };
        menu.Opening += (_, _) =>
        {
            _copyMenuItem.IsEnabled = HasSelection;
            _copyAllMenuItem.IsEnabled = _buffer.Count > 0;
            _selectAllMenuItem.IsEnabled = _buffer.Count > 0;
            _clearMenuItem.IsEnabled = _buffer.Count > 0;
        };
        ContextMenu = menu;
    }

    public event EventHandler<string>? UrlClicked;
    public event EventHandler<(string FilePath, int Line, int Column)>? FileLinkClicked;

    public int LineCount => _buffer.Count;

    public bool HasSelection =>
        _selectionAnchor is { } a && _selectionCaret is { } c && a != c;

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

        InvalidateTheme();
    }

    public void Append(string? message, bool isError = false, string? workingDirectory = null)
    {
        var wasNearBottom = IsNearBottom();
        var oldCount = _buffer.Count;
        var trimmed = _buffer.Append(message, isError, workingDirectory);

        if (trimmed > 0)
        {
            var removedHeight = 0.0;
            var removeCount = Math.Min(trimmed, _lineHeights.Count);
            for (var i = 0; i < removeCount; i++)
            {
                removedHeight += _lineHeights[i];
            }

            _lineHeights.RemoveRange(0, removeCount);
            _lineMeasured.RemoveRange(0, removeCount);
            _totalContentHeight = Math.Max(0, _totalContentHeight - removedHeight);
            _scrollY = Math.Max(0, _scrollY - removedHeight);
            ClearLayoutCache();
            AdjustSelectionForTrim(trimmed);
        }

        var addedCount = _buffer.Count - (oldCount - trimmed);
        var wrapWidth = GetWrapWidth();
        for (var i = _buffer.Count - addedCount; i < _buffer.Count; i++)
        {
            var est = EstimateLineHeight(_buffer[i].PlainText, wrapWidth);
            _lineHeights.Add(est);
            _lineMeasured.Add(false);
            _totalContentHeight += est;
        }

        if (wasNearBottom || _followTail)
        {
            _followTail = true;
            QueueScrollToEnd();
        }

        InvalidateVisual();
    }

    public void Clear()
    {
        _buffer.Clear();
        _lineHeights.Clear();
        _lineMeasured.Clear();
        ClearLayoutCache();
        _totalContentHeight = 0;
        _scrollY = 0;
        _followTail = true;
        _selectionAnchor = null;
        _selectionCaret = null;
        _isSelecting = false;
        _pendingLinkClick = null;
        InvalidateVisual();
    }

    public string GetSelectedText()
    {
        if (_selectionAnchor is not { } a || _selectionCaret is not { } c || a == c)
        {
            return string.Empty;
        }

        return _buffer.GetSelectedText(a, c);
    }

    public string GetAllText() => _buffer.GetAllText();

    public void SelectAll()
    {
        if (_buffer.Count == 0)
        {
            _selectionAnchor = null;
            _selectionCaret = null;
            InvalidateVisual();
            return;
        }

        _selectionAnchor = new OutputLogPosition(0, 0);
        _selectionCaret = _buffer.GetEndPosition();
        InvalidateVisual();
    }

    public async Task CopySelectionAsync()
    {
        var text = GetSelectedText();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            await clipboard.SetTextAsync(text);
        }
    }

    public async Task CopyAllAsync()
    {
        var text = GetAllText();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            await clipboard.SetTextAsync(text);
        }
    }

    public void ScrollToEnd()
    {
        _followTail = true;
        var maxScroll = GetMaxScrollY();
        _scrollY = maxScroll;
        InvalidateVisual();
    }

    public bool HitTest(Point point)
    {
        return point.X >= 0 && point.Y >= 0 && point.X <= Bounds.Width && point.Y <= Bounds.Height;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        InvalidateTheme();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty)
        {
            var newWrap = GetWrapWidth();
            if (Math.Abs(newWrap - _lastWrapWidth) > 0.5)
            {
                _lastWrapWidth = newWrap;
                ReestimateAllLineHeights(newWrap);
                ClearLayoutCache();
                if (_followTail)
                {
                    _scrollY = GetMaxScrollY();
                }
                else
                {
                    _scrollY = Math.Clamp(_scrollY, 0, GetMaxScrollY());
                }

                InvalidateVisual();
            }
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        var ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0 || (e.KeyModifiers & KeyModifiers.Meta) != 0;
        var shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;

        if (ctrl && !shift && e.Key == Key.C)
        {
            _ = CopySelectionAsync();
            e.Handled = true;
            return;
        }

        if (ctrl && !shift && e.Key == Key.A)
        {
            SelectAll();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.End && ctrl)
        {
            ScrollToEnd();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Home && ctrl)
        {
            _followTail = false;
            _scrollY = 0;
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.PageDown)
        {
            SetScrollY(_scrollY + Math.Max(_singleLineHeight, Bounds.Height - _singleLineHeight));
            e.Handled = true;
            return;
        }

        if (e.Key == Key.PageUp)
        {
            SetScrollY(_scrollY - Math.Max(_singleLineHeight, Bounds.Height - _singleLineHeight));
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && HasSelection)
        {
            _selectionAnchor = null;
            _selectionCaret = null;
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();

        var props = e.GetCurrentPoint(this).Properties;
        var point = e.GetPosition(this);

        if (props.IsLeftButtonPressed && IsOverScrollbarTrack(point))
        {
            BeginScrollbarDrag(point);
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (props.IsRightButtonPressed)
        {
            // Preserve existing selection if right-clicking inside it; let ContextMenu open.
            return;
        }

        if (!props.IsLeftButtonPressed)
        {
            return;
        }

        _pointerDownPos = point;
        _pointerDragged = false;
        _pendingLinkClick = null;

        var hitPos = HitTestPosition(point, out var hitLink);
        if (e.ClickCount == 2)
        {
            SelectWordAt(hitPos);
            _isSelecting = false;
            e.Handled = true;
            return;
        }

        if (e.ClickCount >= 3)
        {
            SelectLine(hitPos.Line);
            _isSelecting = false;
            e.Handled = true;
            return;
        }

        if ((e.KeyModifiers & KeyModifiers.Shift) != 0 && _selectionAnchor is not null)
        {
            _selectionCaret = hitPos;
            _isSelecting = true;
            e.Pointer.Capture(this);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        _selectionAnchor = hitPos;
        _selectionCaret = hitPos;
        _pendingLinkClick = hitLink;
        _isSelecting = true;
        e.Pointer.Capture(this);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = e.GetPosition(this);

        if (_isDraggingScrollbar)
        {
            UpdateScrollbarDrag(point);
            e.Handled = true;
            return;
        }

        if (_isSelecting)
        {
            var dx = point.X - _pointerDownPos.X;
            var dy = point.Y - _pointerDownPos.Y;
            if (dx * dx + dy * dy >= DragThresholdSq)
            {
                _pointerDragged = true;
                _pendingLinkClick = null;
            }

            if (_pointerDragged)
            {
                // Auto-scroll gently when dragging outside top/bottom bounds.
                if (point.Y < PaddingY)
                {
                    SetScrollY(_scrollY - Math.Min(40, PaddingY - point.Y));
                }
                else if (point.Y > Bounds.Height - PaddingY)
                {
                    SetScrollY(_scrollY + Math.Min(40, point.Y - (Bounds.Height - PaddingY)));
                }

                _selectionCaret = HitTestPosition(point, out _);
                InvalidateVisual();
            }

            e.Handled = true;
            return;
        }

        var hoveredSb = IsOverScrollbarTrack(point);
        if (hoveredSb != _isScrollbarHovered)
        {
            _isScrollbarHovered = hoveredSb;
            InvalidateVisual();
        }

        if (hoveredSb)
        {
            Cursor = new Cursor(StandardCursorType.Arrow);
            return;
        }

        _ = HitTestPosition(point, out var link);
        Cursor = link is not null
            ? new Cursor(StandardCursorType.Hand)
            : new Cursor(StandardCursorType.Ibeam);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (_isDraggingScrollbar)
        {
            _isDraggingScrollbar = false;
            e.Pointer.Capture(null);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (_isSelecting)
        {
            _isSelecting = false;
            e.Pointer.Capture(null);

            var linkToActivate = !_pointerDragged ? _pendingLinkClick : null;
            _pendingLinkClick = null;

            if (linkToActivate is not null)
            {
                ActivateLink(linkToActivate);
            }

            e.Handled = true;
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_isScrollbarHovered)
        {
            _isScrollbarHovered = false;
            InvalidateVisual();
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var deltaY = e.Delta.Y;
        if (Math.Abs(deltaY) < 0.001)
        {
            return;
        }

        SetScrollY(_scrollY - deltaY * WheelPixelsPerNotch);
        e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        EnsureBrushes();

        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        if (_bgBrush is not null)
        {
            context.FillRectangle(_bgBrush, new Rect(0, 0, width, height));
        }

        if (_buffer.Count == 0)
        {
            return;
        }

        var wrapWidth = GetWrapWidth();
        var (firstLine, lineTop) = FindFirstVisibleLine(_scrollY);
        var hasSel = HasSelection;
        var selStart = default(OutputLogPosition);
        var selEnd = default(OutputLogPosition);
        if (hasSel)
        {
            (selStart, selEnd) = OutputLogBuffer.Normalize(_selectionAnchor!.Value, _selectionCaret!.Value);
        }

        var y = lineTop - _scrollY + PaddingY;
        var heightChanged = false;

        for (var i = firstLine; i < _buffer.Count && y < height; i++)
        {
            var layout = GetOrCreateLayout(i, wrapWidth);
            var actualHeight = layout.Height + LineGap;
            if (Math.Abs(actualHeight - _lineHeights[i]) > 0.5 || !_lineMeasured[i])
            {
                var diff = actualHeight - _lineHeights[i];
                _lineHeights[i] = actualHeight;
                _lineMeasured[i] = true;
                _totalContentHeight = Math.Max(0, _totalContentHeight + diff);
                heightChanged = true;
            }

            if (y + actualHeight >= 0)
            {
                if (hasSel && _selectionBrush is not null && i >= selStart.Line && i <= selEnd.Line)
                {
                    var lineLen = _buffer[i].Length;
                    var rangeStart = i == selStart.Line ? selStart.Column : 0;
                    var rangeEnd = i == selEnd.Line ? selEnd.Column : lineLen;
                    var rangeLen = Math.Max(0, rangeEnd - rangeStart);

                    if (rangeLen > 0)
                    {
                        foreach (var rect in layout.HitTestTextRange(rangeStart, rangeLen))
                        {
                            context.FillRectangle(
                                _selectionBrush,
                                new Rect(PaddingX + rect.X, y + rect.Y, rect.Width, rect.Height));
                        }
                    }

                    // Draw a narrow highlight strip at the end of a selected line that spans onto the next line.
                    if (i < selEnd.Line)
                    {
                        var endRect = layout.HitTestTextPosition(lineLen);
                        context.FillRectangle(
                            _selectionBrush,
                            new Rect(PaddingX + endRect.X, y + endRect.Y, _approxCharWidth * 0.65, endRect.Height));
                    }
                }

                layout.Draw(context, new Point(PaddingX, y));
            }

            y += actualHeight;
        }

        if (heightChanged && _followTail)
        {
            _scrollY = GetMaxScrollY();
            Dispatcher.UIThread.Post(InvalidateVisual, DispatcherPriority.Render);
        }

        RenderScrollbar(context, width, height);
    }

    private void RenderScrollbar(DrawingContext context, double width, double height)
    {
        var maxScroll = GetMaxScrollY();
        if (maxScroll <= 0.5)
        {
            return;
        }

        var (thumbY, thumbH) = GetScrollbarThumbRect(height, maxScroll);
        var thumbBrush = _isScrollbarHovered || _isDraggingScrollbar
            ? _scrollbarHoverBrush ?? _mutedBrush
            : _scrollbarBrush ?? _mutedBrush;
        if (thumbBrush is null)
        {
            return;
        }

        var thumbRect = new Rect(
            width - ScrollbarWidth - ScrollbarMargin,
            thumbY,
            ScrollbarWidth,
            thumbH);
        context.FillRectangle(thumbBrush, thumbRect, (float)(ScrollbarWidth / 2));
    }

    private (double ThumbY, double ThumbHeight) GetScrollbarThumbRect(double viewportHeight, double maxScroll)
    {
        var total = Math.Max(viewportHeight, _totalContentHeight + PaddingY * 2);
        var trackHeight = Math.Max(1, viewportHeight - ScrollbarMargin * 2);
        var ratio = Math.Clamp(viewportHeight / total, 0.02, 1.0);
        var thumbH = Math.Clamp(trackHeight * ratio, ScrollbarMinThumbHeight, trackHeight);
        var scrollFraction = maxScroll > 0 ? Math.Clamp(_scrollY / maxScroll, 0, 1) : 0;
        var thumbY = ScrollbarMargin + (trackHeight - thumbH) * scrollFraction;
        return (thumbY, thumbH);
    }

    private bool IsOverScrollbarTrack(Point point)
    {
        return GetMaxScrollY() > 0.5 && point.X >= Bounds.Width - ScrollbarHitWidth;
    }

    private void BeginScrollbarDrag(Point point)
    {
        var maxScroll = GetMaxScrollY();
        if (maxScroll <= 0.5)
        {
            return;
        }

        var (thumbY, thumbH) = GetScrollbarThumbRect(Bounds.Height, maxScroll);
        if (point.Y >= thumbY && point.Y <= thumbY + thumbH)
        {
            _scrollbarGrabOffset = point.Y - thumbY;
        }
        else
        {
            _scrollbarGrabOffset = thumbH / 2;
            UpdateScrollbarDrag(point);
        }

        _isDraggingScrollbar = true;
    }

    private void UpdateScrollbarDrag(Point point)
    {
        var maxScroll = GetMaxScrollY();
        if (maxScroll <= 0.5)
        {
            return;
        }

        var (_, thumbH) = GetScrollbarThumbRect(Bounds.Height, maxScroll);
        var trackHeight = Math.Max(1, Bounds.Height - ScrollbarMargin * 2 - thumbH);
        var fraction = Math.Clamp((point.Y - ScrollbarMargin - _scrollbarGrabOffset) / trackHeight, 0, 1);
        SetScrollY(fraction * maxScroll);
    }

    private void SetScrollY(double value)
    {
        var maxScroll = GetMaxScrollY();
        _scrollY = Math.Clamp(value, 0, maxScroll);
        _followTail = IsNearBottom();
        InvalidateVisual();
    }

    private bool IsNearBottom()
    {
        var maxScroll = GetMaxScrollY();
        return maxScroll <= 0.5 || _scrollY >= maxScroll - _singleLineHeight * 2.0;
    }

    private double GetMaxScrollY()
    {
        var content = _totalContentHeight + PaddingY * 2;
        return Math.Max(0, content - Bounds.Height);
    }

    private double GetWrapWidth()
    {
        var w = Bounds.Width - PaddingX * 2 - ScrollbarWidth - ScrollbarMargin * 2;
        return Math.Max(80, w);
    }

    private void QueueScrollToEnd()
    {
        if (_scrollEndQueued)
        {
            return;
        }

        _scrollEndQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _scrollEndQueued = false;
            if (_followTail)
            {
                _scrollY = GetMaxScrollY();
                InvalidateVisual();
            }
        }, DispatcherPriority.Loaded);
    }

    private OutputLogPosition HitTestPosition(Point point, out TerminalLink? link)
    {
        link = null;
        if (_buffer.Count == 0)
        {
            return new OutputLogPosition(0, 0);
        }

        var wrapWidth = GetWrapWidth();
        var docY = point.Y - PaddingY + _scrollY;
        if (docY < 0)
        {
            return new OutputLogPosition(0, 0);
        }

        var (lineIndex, lineTop) = FindFirstVisibleLine(docY);
        var localY = docY - lineTop;
        var localX = Math.Max(0, point.X - PaddingX);
        var line = _buffer[lineIndex];
        var layout = GetOrCreateLayout(lineIndex, wrapWidth);

        if (localY > layout.Height + LineGap && lineIndex == _buffer.Count - 1)
        {
            return new OutputLogPosition(lineIndex, line.Length);
        }

        var hit = layout.HitTestPoint(new Point(localX, Math.Clamp(localY, 0, Math.Max(0, layout.Height - 0.1))));
        var col = Math.Clamp(hit.TextPosition, 0, line.Length);

        if (hit.IsInside && localX <= layout.WidthIncludingTrailingWhitespace + 2)
        {
            link = line.GetLinkAt(col);
        }

        return new OutputLogPosition(lineIndex, col);
    }

    private (int LineIndex, double LineTop) FindFirstVisibleLine(double scrollY)
    {
        if (_buffer.Count == 0 || scrollY <= 0)
        {
            return (0, 0);
        }

        var acc = 0.0;
        for (var i = 0; i < _lineHeights.Count; i++)
        {
            var h = _lineHeights[i];
            if (acc + h > scrollY)
            {
                return (i, acc);
            }

            acc += h;
        }

        var last = _lineHeights.Count - 1;
        return (last, Math.Max(0, acc - _lineHeights[last]));
    }

    private TextLayout GetOrCreateLayout(int lineIndex, double wrapWidth)
    {
        if (_layoutCache.TryGetValue(lineIndex, out var cached))
        {
            if (_layoutLruNodes.TryGetValue(lineIndex, out var node))
            {
                _layoutLru.Remove(node);
                _layoutLru.AddLast(node);
            }

            return cached;
        }

        EnsureBrushes();
        var line = _buffer[lineIndex];
        var text = line.PlainText;
        var defaultFg = line.IsError ? (_errorBrush ?? _fgBrush) : _fgBrush;
        var regularTypeface = new Typeface(DefaultMonoFont, FontStyle.Normal, FontWeight.Normal);
        var boldTypeface = new Typeface(DefaultMonoFont, FontStyle.Normal, FontWeight.SemiBold);

        var overrides = BuildStyleOverrides(line, defaultFg, regularTypeface, boldTypeface);
        var layout = new TextLayout(
            text: text,
            typeface: regularTypeface,
            fontSize: _fontSize,
            foreground: defaultFg,
            textAlignment: TextAlignment.Left,
            textWrapping: TextWrapping.Wrap,
            textTrimming: TextTrimming.None,
            maxWidth: wrapWidth,
            maxHeight: double.PositiveInfinity,
            textStyleOverrides: overrides);

        if (_layoutCache.Count >= MaxCachedLayouts && _layoutLru.First is { } oldest)
        {
            var evictKey = oldest.Value;
            _layoutLru.RemoveFirst();
            _layoutLruNodes.Remove(evictKey);
            if (_layoutCache.TryGetValue(evictKey, out var evicted))
            {
                evicted.Dispose();
                _layoutCache.Remove(evictKey);
            }
        }

        _layoutCache[lineIndex] = layout;
        var newNode = _layoutLru.AddLast(lineIndex);
        _layoutLruNodes[lineIndex] = newNode;
        return layout;
    }

    private IReadOnlyList<ValueSpan<TextRunProperties>>? BuildStyleOverrides(
        OutputLogLine line,
        IBrush? defaultFg,
        Typeface regularTypeface,
        Typeface boldTypeface)
    {
        if (line.Spans.Count == 0)
        {
            return null;
        }

        var list = new List<ValueSpan<TextRunProperties>>(line.Spans.Count);
        foreach (var span in line.Spans)
        {
            if (span.Length <= 0)
            {
                continue;
            }

            IBrush? brush;
            if (span.IsTimestamp)
            {
                brush = _mutedBrush ?? _fgBrush;
            }
            else if (span.Link is not null)
            {
                brush = _linkBrush ?? defaultFg;
            }
            else if (!string.IsNullOrEmpty(span.ForegroundHex))
            {
                brush = GetOrCreateHexBrush(span.ForegroundHex) ?? defaultFg;
            }
            else
            {
                brush = defaultFg;
            }

            var typeface = span.Bold ? boldTypeface : regularTypeface;
            var decorations = span.Underline || span.Link is not null ? TextDecorations.Underline : null;

            list.Add(new ValueSpan<TextRunProperties>(
                span.Start,
                span.Length,
                new GenericTextRunProperties(
                    typeface,
                    _fontSize,
                    decorations,
                    brush)));
        }

        return list.Count > 0 ? list : null;
    }

    private void SelectWordAt(OutputLogPosition pos)
    {
        if (_buffer.Count == 0)
        {
            return;
        }

        pos = _buffer.Clamp(pos);
        var text = _buffer[pos.Line].PlainText;
        if (text.Length == 0)
        {
            return;
        }

        var idx = Math.Clamp(pos.Column, 0, text.Length - 1);
        static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
        var isWord = IsWordChar(text[idx]);

        var start = idx;
        while (start > 0 && IsWordChar(text[start - 1]) == isWord)
        {
            start--;
        }

        var end = idx + 1;
        while (end < text.Length && IsWordChar(text[end]) == isWord)
        {
            end++;
        }

        _selectionAnchor = new OutputLogPosition(pos.Line, start);
        _selectionCaret = new OutputLogPosition(pos.Line, end);
        InvalidateVisual();
    }

    private void SelectLine(int lineIndex)
    {
        if (_buffer.Count == 0)
        {
            return;
        }

        lineIndex = Math.Clamp(lineIndex, 0, _buffer.Count - 1);
        _selectionAnchor = new OutputLogPosition(lineIndex, 0);
        _selectionCaret = new OutputLogPosition(lineIndex, _buffer[lineIndex].Length);
        InvalidateVisual();
    }

    private void AdjustSelectionForTrim(int trimmed)
    {
        if (_selectionAnchor is { } a)
        {
            var newLine = a.Line - trimmed;
            _selectionAnchor = newLine < 0 ? new OutputLogPosition(0, 0) : new OutputLogPosition(newLine, a.Column);
        }

        if (_selectionCaret is { } c)
        {
            var newLine = c.Line - trimmed;
            if (newLine < 0)
            {
                _selectionAnchor = null;
                _selectionCaret = null;
            }
            else
            {
                _selectionCaret = new OutputLogPosition(newLine, c.Column);
            }
        }
    }

    private void ActivateLink(TerminalLink link)
    {
        if (link.Kind == TerminalLinkKind.Url)
        {
            UrlClicked?.Invoke(this, link.Target);
        }
        else
        {
            FileLinkClicked?.Invoke(this, (link.Target, link.Line, link.Column));
        }
    }

    private void UpdateFontMetrics()
    {
        var ft = new FormattedText(
            "MMMMMMMMMM",
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(DefaultMonoFont),
            _fontSize,
            Brushes.Transparent);
        _approxCharWidth = Math.Max(5.0, ft.Width / 10.0);
        _singleLineHeight = Math.Max(14.0, ft.Height + LineGap);
    }

    private double EstimateLineHeight(string text, double wrapWidth)
    {
        if (text.Length == 0)
        {
            return _singleLineHeight;
        }

        var charsPerLine = Math.Max(10, (int)Math.Floor(wrapWidth / _approxCharWidth));
        var rows = Math.Max(1, (int)Math.Ceiling((double)text.Length / charsPerLine));
        return rows * _singleLineHeight;
    }

    private void ReestimateAllLineHeights(double wrapWidth)
    {
        _totalContentHeight = 0;
        for (var i = 0; i < _buffer.Count; i++)
        {
            var est = EstimateLineHeight(_buffer[i].PlainText, wrapWidth);
            _lineHeights[i] = est;
            _lineMeasured[i] = false;
            _totalContentHeight += est;
        }
    }

    private void ClearLayoutCache()
    {
        foreach (var layout in _layoutCache.Values)
        {
            layout.Dispose();
        }

        _layoutCache.Clear();
        _layoutLru.Clear();
        _layoutLruNodes.Clear();
    }

    private SolidColorBrush? GetOrCreateHexBrush(string hex)
    {
        if (_hexBrushCache.TryGetValue(hex, out var brush))
        {
            return brush;
        }

        if (Color.TryParse(hex, out var color))
        {
            brush = new SolidColorBrush(color);
            _hexBrushCache[hex] = brush;
            return brush;
        }

        return null;
    }

    private void OnThemeChanged(object? sender, ThemeDefinition theme)
    {
        Dispatcher.UIThread.Post(InvalidateTheme);
    }

    private void InvalidateTheme()
    {
        _brushesDirty = true;
        ClearLayoutCache();
        InvalidateVisual();
    }

    private void EnsureBrushes()
    {
        if (!_brushesDirty)
        {
            return;
        }

        _brushesDirty = false;
        _bgBrush = ResolveBrush("Theme.Background");
        _fgBrush = ResolveBrush("Theme.Foreground");
        _mutedBrush = ResolveBrush("Theme.MutedForeground") ?? _fgBrush;
        _errorBrush = ResolveBrush("Token.Diagnostic.Error") ?? _fgBrush;
        _linkBrush = ResolveBrush("Token.Syntax.Type") ?? _fgBrush;
        _selectionBrush = ResolveBrush("Editor.Selection") ?? ResolveBrush("Theme.Accent");
        _scrollbarBrush = ResolveBrush("Theme.Border") ?? _mutedBrush;
        _scrollbarHoverBrush = ResolveBrush("Theme.MutedForeground") ?? _scrollbarBrush;
    }

    private IBrush? ResolveBrush(string key)
    {
        if (this.TryFindResource(key, ActualThemeVariant, out var res) && res is IBrush brush)
        {
            return brush;
        }

        return null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_themeService is not null)
        {
            _themeService.ThemeChanged -= OnThemeChanged;
        }

        ClearLayoutCache();
        _hexBrushCache.Clear();
    }
}
