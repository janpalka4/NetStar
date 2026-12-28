using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Rendering;
using Avalonia.Threading;
using NetStar.Core.Settings;
using NetStar.Core.Terminal;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls;

/// <summary>
/// Vlastní interaktivní terminálový widget vykreslovaný přes <see cref="DrawingContext"/> (bez TextBoxu).
/// Podporuje 16/256/TrueColor ANSI barvy, bold/dim/italic/underline/inverse/strikethrough,
/// přímý vstup klávesnice do PTY, scrollback kolečkem myši, výběr textu a kopírování/vkládání.
/// </summary>
public sealed class TerminalViewControl : Control, ICustomHitTest, IDisposable
{
    private const double PaddingX = 8;
    private const double PaddingY = 6;
    private const double ScrollbarWidth = 6;
    private const double ScrollbarHitWidth = 12;
    private const double ScrollbarMargin = 3;
    private const double ScrollbarMinThumbHeight = 24;
    private const double WheelLinesPerNotch = 3.0;

    // Standardní xterm 16-color paleta (tmavý/neutrální kontrast).
    private static readonly Color[] Ansi16 =
    [
        Color.FromRgb(0x18, 0x18, 0x1B), // 0 Black
        Color.FromRgb(0xEF, 0x44, 0x44), // 1 Red
        Color.FromRgb(0x22, 0xC5, 0x5E), // 2 Green
        Color.FromRgb(0xEA, 0xB3, 0x08), // 3 Yellow
        Color.FromRgb(0x3B, 0x82, 0xF6), // 4 Blue
        Color.FromRgb(0xA8, 0x55, 0xF7), // 5 Magenta
        Color.FromRgb(0x06, 0xB6, 0xD4), // 6 Cyan
        Color.FromRgb(0xE4, 0xE4, 0xE7), // 7 White
        Color.FromRgb(0x71, 0x71, 0x7A), // 8 Bright Black
        Color.FromRgb(0xF8, 0x71, 0x71), // 9 Bright Red
        Color.FromRgb(0x4A, 0xDE, 0x80), // 10 Bright Green
        Color.FromRgb(0xFA, 0xCC, 0x15), // 11 Bright Yellow
        Color.FromRgb(0x60, 0xA5, 0xFA), // 12 Bright Blue
        Color.FromRgb(0xC0, 0x84, 0xFC), // 13 Bright Magenta
        Color.FromRgb(0x22, 0xD3, 0xEE), // 14 Bright Cyan
        Color.FromRgb(0xFA, 0xFA, 0xFA)  // 15 Bright White
    ];

    private TerminalSession? _session;
    private IThemeService? _themeService;
    private UiSettingsService? _uiSettings;

    private const string MonoFallbacks =
        "JetBrainsMono Nerd Font, JetBrainsMono NF, JetBrains Mono, Adwaita Mono, Cascadia Mono, Cascadia Code, Fira Code, Consolas, Liberation Mono, Noto Sans Mono, monospace";

    private FontFamily _fontFamily = new(MonoFallbacks);
    private Typeface _regularTypeface;
    private Typeface _boldTypeface;
    private Typeface _italicTypeface;
    private Typeface _boldItalicTypeface;
    private double _fontSize = 13;
    private double _cellWidth = 8;
    private double _cellHeight = 18;

    private int _scrollOffset;
    private double _wheelAccumulator;
    private bool _renderPending;
    private readonly DispatcherTimer _cursorBlinkTimer;
    private bool _cursorBlinkOn = true;

    // Scrollbar drag/hover stav.
    private bool _isDraggingScrollbar;
    private bool _isScrollbarHovered;
    private double _scrollbarDragGrabOffset;

    // Výběr textu myší (řádek/sloupec ve viditelném pohledu).
    private bool _isSelecting;
    private (int Row, int Col)? _selAnchor;
    private (int Row, int Col)? _selEnd;

    // Stav přeposílání myši do PTY (např. agy, tmux, vim se zapnutým mouse trackingem).
    private bool _isForwardingMouseDrag;
    private int _forwardedMouseButton = -1;
    private (int Row, int Col)? _lastForwardedMotionCell;

    // Hoverovaný odkaz (soubor nebo URL) pod kurzorem.
    private (int Row, TerminalLink Link)? _hoveredLink;
    public string? WorkingDirectory { get; set; }
    public event EventHandler<(string FilePath, int Line, int Column)>? FileLinkClicked;

    // Cache barev/štětců z motivu a ANSI palety.
    private IBrush? _defaultBgBrush;
    private IBrush? _defaultFgBrush;
    private IBrush? _cursorBrush;
    private IBrush? _selectionBrush;
    private IBrush? _scrollbarThumbBrush;
    private IBrush? _scrollbarThumbHoverBrush;
    private Color _defaultBgColor;
    private Color _defaultFgColor;
    private readonly Dictionary<uint, SolidColorBrush> _colorBrushCache = new();
    private bool _disposed;

    public int GridRows { get; private set; } = 24;
    public int GridCols { get; private set; } = 80;

    public TerminalViewControl()
    {
        Focusable = true;
        IsHitTestVisible = true;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Ibeam);

        _regularTypeface = new Typeface(_fontFamily, FontStyle.Normal, FontWeight.Normal);
        _boldTypeface = new Typeface(_fontFamily, FontStyle.Normal, FontWeight.Bold);
        _italicTypeface = new Typeface(_fontFamily, FontStyle.Italic, FontWeight.Normal);
        _boldItalicTypeface = new Typeface(_fontFamily, FontStyle.Italic, FontWeight.Bold);

        _cursorBlinkTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(530) };
        _cursorBlinkTimer.Tick += (_, _) =>
        {
            if (IsFocused)
            {
                _cursorBlinkOn = !_cursorBlinkOn;
                InvalidateVisual();
            }
        };

        UpdateFontMetrics();
    }

    public void Attach(TerminalSession session, UiSettingsService uiSettings, IThemeService? themeService = null)
    {
        if (_session is not null)
        {
            _session.ScreenChanged -= OnScreenChanged;
            _session.ClipboardWriteRequested -= OnClipboardWriteRequested;
        }

        if (_uiSettings is not null)
        {
            _uiSettings.EditorFontChanged -= OnEditorFontChanged;
        }

        if (_themeService is not null)
        {
            _themeService.ThemeChanged -= OnThemeChanged;
        }

        _session = session;
        _uiSettings = uiSettings;
        _themeService = themeService;

        _session.ScreenChanged += OnScreenChanged;
        _session.ClipboardWriteRequested += OnClipboardWriteRequested;
        _uiSettings.EditorFontChanged += OnEditorFontChanged;
        if (_themeService is not null)
        {
            _themeService.ThemeChanged += OnThemeChanged;
        }

        ApplyFont(uiSettings.EditorFontFamily, uiSettings.EditorFontSize);
        InvalidateThemeCache();
    }

    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    public void ScrollToBottom()
    {
        if (_scrollOffset != 0)
        {
            _scrollOffset = 0;
            InvalidateVisual();
        }
    }

    public void ClearSelection()
    {
        _selAnchor = null;
        _selEnd = null;
        InvalidateVisual();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        UpdateGridSize();
    }

    protected override void OnGotFocus(GotFocusEventArgs e)
    {
        base.OnGotFocus(e);
        _cursorBlinkOn = true;
        _cursorBlinkTimer.Start();
        InvalidateVisual();
    }

    protected override void OnLostFocus(RoutedEventArgs e)
    {
        base.OnLostFocus(e);
        _cursorBlinkTimer.Stop();
        _cursorBlinkOn = false;
        InvalidateVisual();
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (_session is null || string.IsNullOrEmpty(e.Text))
        {
            return;
        }

        // Kontrolní znaky řeší OnKeyDown; zde posíláme pouze tisknutelný text.
        if (e.Text.Length == 1 && e.Text[0] < ' ')
        {
            return;
        }

        ScrollToBottom();
        ClearSelection();
        _session.SendText(e.Text);
        ResetCursorBlink();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_session is null)
        {
            return;
        }

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

        // Ctrl+Shift+C: kopírování výběru
        if (ctrl && shift && e.Key == Key.C)
        {
            _ = CopySelectionAsync();
            e.Handled = true;
            return;
        }

        // Ctrl+Shift+V, Shift+Insert, nebo Ctrl+V (mimo alternate screen, aby vim měl ^V): vložení ze schránky
        if ((ctrl && shift && e.Key == Key.V) ||
            (shift && !ctrl && !alt && e.Key == Key.Insert) ||
            (ctrl && !shift && !alt && e.Key == Key.V && !_session.Screen.IsAlternateScreen))
        {
            _ = PasteFromClipboardAsync();
            e.Handled = true;
            return;
        }

        // Shift+PageUp / Shift+PageDown: scrollování v historii
        if (shift && e.Key == Key.PageUp)
        {
            AdjustScroll(Math.Max(1, GridRows - 2));
            e.Handled = true;
            return;
        }

        if (shift && e.Key == Key.PageDown)
        {
            AdjustScroll(-Math.Max(1, GridRows - 2));
            e.Handled = true;
            return;
        }

        // Ctrl+A .. Ctrl+Z -> řídicí bajty 0x01 .. 0x1A
        if (ctrl && !alt && e.Key is >= Key.A and <= Key.Z)
        {
            var ctrlByte = (byte)(e.Key - Key.A + 1);
            SendRaw([ctrlByte]);
            e.Handled = true;
            return;
        }

        if (ctrl && !alt)
        {
            byte? specialCtrl = e.Key switch
            {
                Key.Space => 0x00,
                Key.OemOpenBrackets => 0x1B,
                Key.OemBackslash or Key.OemPipe => 0x1C,
                Key.OemCloseBrackets => 0x1D,
                Key.D6 => 0x1E,
                Key.OemMinus => 0x1F,
                _ => null
            };
            if (specialCtrl.HasValue)
            {
                SendRaw([specialCtrl.Value]);
                e.Handled = true;
                return;
            }
        }

        var appCursor = _session.Screen.ApplicationCursorKeys;
        string? seq = e.Key switch
        {
            Key.Enter => "\r",
            Key.Back => "\x7f",
            Key.Tab => shift ? "\x1b[Z" : "\t",
            Key.Escape => "\x1b",
            Key.Up => appCursor ? "\x1bOA" : "\x1b[A",
            Key.Down => appCursor ? "\x1bOB" : "\x1b[B",
            Key.Right => appCursor ? "\x1bOC" : "\x1b[C",
            Key.Left => appCursor ? "\x1bOD" : "\x1b[D",
            Key.Home => appCursor ? "\x1bOH" : "\x1b[H",
            Key.End => appCursor ? "\x1bOF" : "\x1b[F",
            Key.Insert => "\x1b[2~",
            Key.Delete => "\x1b[3~",
            Key.PageUp => "\x1b[5~",
            Key.PageDown => "\x1b[6~",
            Key.F1 => "\x1bOP",
            Key.F2 => "\x1bOQ",
            Key.F3 => "\x1bOR",
            Key.F4 => "\x1bOS",
            Key.F5 => "\x1b[15~",
            Key.F6 => "\x1b[17~",
            Key.F7 => "\x1b[18~",
            Key.F8 => "\x1b[19~",
            Key.F9 => "\x1b[20~",
            Key.F10 => "\x1b[21~",
            Key.F11 => "\x1b[23~",
            Key.F12 => "\x1b[24~",
            _ => null
        };

        if (seq is not null)
        {
            if (alt && !seq.StartsWith('\x1b'))
            {
                seq = "\x1b" + seq;
            }

            SendText(seq);
            e.Handled = true;
            return;
        }

        // Alt + písmeno (např. Alt+B / Alt+F pohyb po slovech v bash)
        if (alt && !ctrl && e.Key is >= Key.A and <= Key.Z)
        {
            var ch = (char)((shift ? 'A' : 'a') + (e.Key - Key.A));
            SendText($"\x1b{ch}");
            e.Handled = true;
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();

        var point = e.GetPosition(this);
        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsLeftButtonPressed &&
            TryGetScrollbarRects(out var track, out var thumb) &&
            point.X >= Bounds.Width - ScrollbarHitWidth)
        {
            _isDraggingScrollbar = true;
            if (point.Y >= thumb.Top && point.Y <= thumb.Bottom)
            {
                _scrollbarDragGrabOffset = point.Y - thumb.Top;
            }
            else
            {
                _scrollbarDragGrabOffset = thumb.Height * 0.5;
                UpdateScrollFromThumbTop(point.Y - _scrollbarDragGrabOffset, track, thumb.Height);
            }

            e.Pointer.Capture(this);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        // Aplikace se zapnutým mouse trackingem (např. agy, tmux, vim) dostávají kliknutí i tažení myší
        // přímo do PTY a samy řídí výběr textu i zápis do schránky přes OSC 52.
        // Podržení Shift obchází tracking a umožní nativní výběr v terminálu (Ctrl+Shift+C).
        var bypassMouseTracking = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (_session is not null && _session.Screen.MouseTrackingEnabled && !bypassMouseTracking)
        {
            var button = props.PointerUpdateKind switch
            {
                PointerUpdateKind.LeftButtonPressed => 0,
                PointerUpdateKind.MiddleButtonPressed => 1,
                PointerUpdateKind.RightButtonPressed => 2,
                _ => -1
            };
            if (button >= 0)
            {
                var cell = HitTestCell(point);
                ClearSelection();
                _isForwardingMouseDrag = true;
                _forwardedMouseButton = button;
                _lastForwardedMotionCell = cell;
                SendMouseSequence(button | GetMouseModifierBits(e.KeyModifiers), cell.Row + 1, cell.Col + 1, isRelease: false);
                e.Pointer.Capture(this);
                e.Handled = true;
                return;
            }
        }

        if (props.IsLeftButtonPressed)
        {
            var cell = HitTestCell(point);
            _isSelecting = true;
            _selAnchor = cell;
            _selEnd = cell;
            e.Pointer.Capture(this);
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = e.GetPosition(this);

        if (_isDraggingScrollbar)
        {
            if (TryGetScrollbarRects(out var track, out var thumb))
            {
                UpdateScrollFromThumbTop(point.Y - _scrollbarDragGrabOffset, track, thumb.Height);
            }

            e.Handled = true;
            return;
        }

        if (_isForwardingMouseDrag && _session is not null)
        {
            if (_session.Screen.MouseButtonMotionTrackingEnabled && _forwardedMouseButton >= 0)
            {
                var cell = HitTestCell(point);
                if (cell != _lastForwardedMotionCell)
                {
                    _lastForwardedMotionCell = cell;
                    SendMouseSequence(
                        (_forwardedMouseButton | 32) | GetMouseModifierBits(e.KeyModifiers),
                        cell.Row + 1,
                        cell.Col + 1,
                        isRelease: false);
                }
            }

            e.Handled = true;
            return;
        }

        var hovered = HasScrollbar() && point.X >= Bounds.Width - ScrollbarHitWidth;
        if (hovered != _isScrollbarHovered)
        {
            _isScrollbarHovered = hovered;
            UpdatePointerCursor();
            InvalidateVisual();
        }

        if (!_isSelecting)
        {
            if (_session is not null &&
                _session.Screen.MouseAnyMotionTrackingEnabled &&
                !e.KeyModifiers.HasFlag(KeyModifiers.Shift) &&
                !hovered)
            {
                var cell = HitTestCell(point);
                if (cell != _lastForwardedMotionCell)
                {
                    _lastForwardedMotionCell = cell;
                    SendMouseSequence(35 | GetMouseModifierBits(e.KeyModifiers), cell.Row + 1, cell.Col + 1, isRelease: false);
                }
            }

            var newHoveredLink = hovered ? null : HitTestLink(point);
            if (!Equals(newHoveredLink, _hoveredLink))
            {
                _hoveredLink = newHoveredLink;
                UpdatePointerCursor();
                InvalidateVisual();
            }

            return;
        }

        _selEnd = HitTestCell(point);
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        var changed = false;
        if (_isScrollbarHovered && !_isDraggingScrollbar)
        {
            _isScrollbarHovered = false;
            changed = true;
        }

        if (_hoveredLink is not null)
        {
            _hoveredLink = null;
            changed = true;
        }

        if (changed)
        {
            UpdatePointerCursor();
            InvalidateVisual();
        }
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

        if (_isForwardingMouseDrag)
        {
            _isForwardingMouseDrag = false;
            var btn = _forwardedMouseButton;
            _forwardedMouseButton = -1;
            _lastForwardedMotionCell = null;
            e.Pointer.Capture(null);
            if (_session is not null && btn >= 0)
            {
                var cell = HitTestCell(e.GetPosition(this));
                SendMouseSequence(btn | GetMouseModifierBits(e.KeyModifiers), cell.Row + 1, cell.Col + 1, isRelease: true);
            }

            e.Handled = true;
            return;
        }

        if (_isSelecting)
        {
            _isSelecting = false;
            e.Pointer.Capture(null);
            if (_selAnchor == _selEnd)
            {
                ClearSelection();
                var clickedLink = HitTestLink(e.GetPosition(this));
                if (clickedLink is not null)
                {
                    ActivateLink(clickedLink.Value.Link);
                }
            }
        }
    }

    private void UpdatePointerCursor()
    {
        if (_isScrollbarHovered)
        {
            Cursor = new Cursor(StandardCursorType.Arrow);
        }
        else if (_hoveredLink is not null)
        {
            Cursor = new Cursor(StandardCursorType.Hand);
        }
        else
        {
            Cursor = new Cursor(StandardCursorType.Ibeam);
        }
    }

    private (int Row, TerminalLink Link)? HitTestLink(Point point)
    {
        if (_session is null)
        {
            return null;
        }

        var (row, col) = HitTestCell(point);
        var snapshot = _session.Screen.CreateSnapshot(_scrollOffset);
        if (row < 0 || row >= snapshot.Lines.Length)
        {
            return null;
        }

        var lineText = ExtractRowText(snapshot.Lines[row].Cells);
        if (string.IsNullOrEmpty(lineText))
        {
            return null;
        }

        var links = TerminalLinkDetector.Detect(lineText, WorkingDirectory);
        foreach (var link in links)
        {
            if (col >= link.Start && col < link.Start + link.Length)
            {
                return (row, link);
            }
        }

        return null;
    }

    private static string ExtractRowText(TerminalCell[] cells)
    {
        var sb = new StringBuilder(cells.Length);
        for (var i = 0; i < cells.Length; i++)
        {
            sb.Append(cells[i].Char == '\0' ? ' ' : cells[i].Char);
        }

        return sb.ToString();
    }

    private void ActivateLink(TerminalLink link)
    {
        if (link.Kind == TerminalLinkKind.File)
        {
            FileLinkClicked?.Invoke(this, (link.Target, link.Line, link.Column));
        }
        else if (link.Kind == TerminalLinkKind.Url)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(link.Target)
                {
                    UseShellExecute = true
                });
            }
            catch
            {
            }
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_session is null)
        {
            return;
        }

        var deltaY = e.Delta.Y;
        if (Math.Abs(deltaY) < 0.001)
        {
            return;
        }

        // Kumulujeme zlomkové delty z touchpadu; diskrétní kolečko (Delta.Y = ±1) scrolluje okamžitě o 3 řádky.
        _wheelAccumulator += deltaY * WheelLinesPerNotch;
        var lines = (int)_wheelAccumulator;
        if (lines == 0)
        {
            e.Handled = true;
            return;
        }

        _wheelAccumulator -= lines;

        // Aplikace se zapnutým mouse trackingem (např. agy, tmux, vim, ink/bubbletea TUI)
        // očekávají xterm wheel escape sekvence místo šipek. Podržení Shift obcházením pošle scroll do scrollbacku.
        var bypassMouseTracking = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (_session.Screen.MouseTrackingEnabled && !bypassMouseTracking)
        {
            var cell = HitTestCell(e.GetPosition(this));
            var col = cell.Col + 1;
            var row = cell.Row + 1;
            var button = lines > 0 ? 64 : 65;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
            {
                button |= 8;
            }
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                button |= 16;
            }

            var count = Math.Clamp(Math.Abs(lines), 1, 5);
            SendMouseSequence(button, row, col, isRelease: false, repeat: count);

            e.Handled = true;
            return;
        }

        // V alternativní obrazovce (less, man, git log, vim, htop) bez mouse trackingu
        // přeposíláme kolečko jako šipky nahoru/dolů.
        if (_session.Screen.IsAlternateScreen)
        {
            var appCursor = _session.Screen.ApplicationCursorKeys;
            var seq = lines > 0
                ? (appCursor ? "\x1bOA" : "\x1b[A")
                : (appCursor ? "\x1bOB" : "\x1b[B");
            var count = Math.Min(Math.Abs(lines), 10);
            var sb = new StringBuilder(seq.Length * count);
            for (var i = 0; i < count; i++)
            {
                sb.Append(seq);
            }

            _session.SendText(sb.ToString());
            e.Handled = true;
            return;
        }

        AdjustScroll(lines);
        e.Handled = true;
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

        context.FillRectangle(_defaultBgBrush!, new Rect(0, 0, width, height));

        if (_session is null)
        {
            return;
        }

        var snapshot = _session.Screen.CreateSnapshot(_scrollOffset);
        _scrollOffset = Math.Clamp(_scrollOffset, 0, snapshot.ScrollbackCount);

        var hasSelection = TryGetNormalizedSelection(out var selStartRow, out var selStartCol, out var selEndRow, out var selEndCol);

        for (var r = 0; r < snapshot.Rows; r++)
        {
            var y = PaddingY + r * _cellHeight;
            if (y > height)
            {
                break;
            }

            var cells = snapshot.Lines[r].Cells;

            // 1) Pozadí buněk a výběr (slučujeme sousední stejné barvy pro rychlý rendering).
            var c = 0;
            while (c < cells.Length)
            {
                var cell = cells[c];
                var isSelected = hasSelection && IsCellSelected(r, c, selStartRow, selStartCol, selEndRow, selEndCol);
                var bg = ResolveEffectiveBackground(cell, isSelected);

                var runEnd = c + 1;
                while (runEnd < cells.Length)
                {
                    var nextSelected = hasSelection && IsCellSelected(r, runEnd, selStartRow, selStartCol, selEndRow, selEndCol);
                    var nextBg = ResolveEffectiveBackground(cells[runEnd], nextSelected);
                    if (nextBg != bg)
                    {
                        break;
                    }

                    runEnd++;
                }

                if (bg is not null)
                {
                    var x = PaddingX + c * _cellWidth;
                    var w = (runEnd - c) * _cellWidth + 0.5;
                    context.FillRectangle(bg, new Rect(x, y, w, _cellHeight));
                }

                c = runEnd;
            }

            // 2) Textové runy se stejným stylem a barvou.
            c = 0;
            while (c < cells.Length)
            {
                var cell = cells[c];
                var ch = cell.Char == '\0' ? ' ' : cell.Char;
                var attrs = cell.Attributes;
                var isSelected = hasSelection && IsCellSelected(r, c, selStartRow, selStartCol, selEndRow, selEndCol);
                var fg = ResolveEffectiveForeground(cell, isSelected);

                var hasDecoration = attrs.HasFlag(TerminalCellAttributes.Underline) ||
                                    attrs.HasFlag(TerminalCellAttributes.Strikethrough);

                if (ch == ' ' && !hasDecoration)
                {
                    c++;
                    continue;
                }

                var sb = new StringBuilder();
                sb.Append(ch);
                var runEnd = c + 1;
                while (runEnd < cells.Length)
                {
                    var next = cells[runEnd];
                    var nextSelected = hasSelection && IsCellSelected(r, runEnd, selStartRow, selStartCol, selEndRow, selEndCol);
                    if (next.Attributes != attrs || ResolveEffectiveForeground(next, nextSelected) != fg)
                    {
                        break;
                    }

                    sb.Append(next.Char == '\0' ? ' ' : next.Char);
                    runEnd++;
                }

                var x = PaddingX + c * _cellWidth;
                var typeface = SelectTypeface(attrs);
                var ft = new FormattedText(
                    sb.ToString(),
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    typeface,
                    _fontSize,
                    fg);
                context.DrawText(ft, new Point(x, y));

                if (attrs.HasFlag(TerminalCellAttributes.Underline))
                {
                    var lineY = y + _cellHeight - 2;
                    context.DrawLine(new Pen(fg, 1), new Point(x, lineY), new Point(x + (runEnd - c) * _cellWidth, lineY));
                }

                if (attrs.HasFlag(TerminalCellAttributes.Strikethrough))
                {
                    var lineY = y + _cellHeight * 0.52;
                    context.DrawLine(new Pen(fg, 1), new Point(x, lineY), new Point(x + (runEnd - c) * _cellWidth, lineY));
                }

                c = runEnd;
            }
        }

        // 2b) Podtržení odkazu pod kurzorem (soubory i URL).
        if (_hoveredLink is var (linkRow, hoveredLink) && linkRow >= 0 && linkRow < snapshot.Rows)
        {
            var lx = PaddingX + hoveredLink.Start * _cellWidth;
            var ly = PaddingY + (linkRow + 1) * _cellHeight - 2;
            var linkBrush = ResolveBrush("Token.Syntax.Type") ?? _defaultFgBrush!;
            context.DrawLine(new Pen(linkBrush, 1), new Point(lx, ly), new Point(lx + hoveredLink.Length * _cellWidth, ly));
        }

        // 3) Kurzor (blok při fokusu, obrys bez fokusu).
        if (snapshot.CursorVisible &&
            snapshot.CursorRow >= 0 && snapshot.CursorRow < snapshot.Rows &&
            snapshot.CursorCol >= 0 && snapshot.CursorCol < snapshot.Cols)
        {
            var cx = PaddingX + snapshot.CursorCol * _cellWidth;
            var cy = PaddingY + snapshot.CursorRow * _cellHeight;
            var cursorRect = new Rect(cx, cy, _cellWidth, _cellHeight);

            if (IsFocused && _cursorBlinkOn)
            {
                context.FillRectangle(_cursorBrush!, cursorRect);
                var cursorChar = snapshot.Lines[snapshot.CursorRow].Cells[snapshot.CursorCol].Char;
                if (cursorChar > ' ')
                {
                    var ft = new FormattedText(
                        cursorChar.ToString(),
                        CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        _regularTypeface,
                        _fontSize,
                        _defaultBgBrush!);
                    context.DrawText(ft, new Point(cx, cy));
                }
            }
            else if (!IsFocused)
            {
                context.DrawRectangle(null, new Pen(_cursorBrush!, 1), cursorRect);
            }
        }

        // 4) Překryvný scrollbar pro historii (zobrazuje se pouze když existuje scrollback).
        if (snapshot.ScrollbackCount > 0 && TryGetScrollbarRects(snapshot.Rows, snapshot.ScrollbackCount, out _, out var thumbRect))
        {
            var thumbBrush = _isScrollbarHovered || _isDraggingScrollbar
                ? _scrollbarThumbHoverBrush!
                : _scrollbarThumbBrush!;
            var radius = thumbRect.Width * 0.5;
            context.DrawRectangle(thumbBrush, null, thumbRect, radius, radius);
        }
    }

    private void SendRaw(byte[] bytes)
    {
        ScrollToBottom();
        ClearSelection();
        _session?.SendBytes(bytes);
        ResetCursorBlink();
    }

    private void SendText(string text)
    {
        ScrollToBottom();
        ClearSelection();
        _session?.SendText(text);
        ResetCursorBlink();
    }

    private void ResetCursorBlink()
    {
        _cursorBlinkOn = true;
        InvalidateVisual();
    }

    private void AdjustScroll(int deltaLines)
    {
        if (_session is null)
        {
            return;
        }

        var max = _session.Screen.ScrollbackCount;
        var next = Math.Clamp(_scrollOffset + deltaLines, 0, max);
        if (next != _scrollOffset)
        {
            _scrollOffset = next;
            InvalidateVisual();
        }
    }

    private bool HasScrollbar() =>
        _session is not null && _session.Screen.ScrollbackCount > 0 && Bounds.Height > ScrollbarMargin * 2 + 8;

    private bool TryGetScrollbarRects(out Rect track, out Rect thumb)
    {
        if (_session is null)
        {
            track = default;
            thumb = default;
            return false;
        }

        return TryGetScrollbarRects(GridRows, _session.Screen.ScrollbackCount, out track, out thumb);
    }

    private bool TryGetScrollbarRects(int visibleRows, int scrollbackCount, out Rect track, out Rect thumb)
    {
        var trackHeight = Bounds.Height - ScrollbarMargin * 2;
        if (scrollbackCount <= 0 || visibleRows <= 0 || trackHeight < ScrollbarMinThumbHeight)
        {
            track = default;
            thumb = default;
            return false;
        }

        var barWidth = _isScrollbarHovered || _isDraggingScrollbar ? ScrollbarWidth + 2 : ScrollbarWidth;
        var x = Math.Max(0, Bounds.Width - ScrollbarMargin - barWidth);
        track = new Rect(x, ScrollbarMargin, barWidth, trackHeight);

        var totalRows = visibleRows + scrollbackCount;
        var thumbHeight = Math.Clamp(trackHeight * visibleRows / totalRows, ScrollbarMinThumbHeight, trackHeight);
        var scrollableTrack = Math.Max(0, trackHeight - thumbHeight);

        // _scrollOffset == 0 -> dole (track bottom); _scrollOffset == scrollbackCount -> nahoře (track top).
        var ratioFromTop = 1.0 - Math.Clamp((double)_scrollOffset / scrollbackCount, 0.0, 1.0);
        var thumbY = track.Top + scrollableTrack * ratioFromTop;
        thumb = new Rect(x, thumbY, barWidth, thumbHeight);
        return true;
    }

    private void UpdateScrollFromThumbTop(double thumbTop, Rect track, double thumbHeight)
    {
        if (_session is null)
        {
            return;
        }

        var maxScroll = _session.Screen.ScrollbackCount;
        if (maxScroll <= 0)
        {
            ScrollToBottom();
            return;
        }

        var scrollableTrack = track.Height - thumbHeight;
        if (scrollableTrack <= 0)
        {
            return;
        }

        var ratioFromTop = Math.Clamp((thumbTop - track.Top) / scrollableTrack, 0.0, 1.0);
        var nextOffset = (int)Math.Round((1.0 - ratioFromTop) * maxScroll);
        nextOffset = Math.Clamp(nextOffset, 0, maxScroll);
        if (nextOffset != _scrollOffset)
        {
            _scrollOffset = nextOffset;
            InvalidateVisual();
        }
    }

    private async Task CopySelectionAsync()
    {
        if (_session is null || !TryGetNormalizedSelection(out var sr, out var sc, out var er, out var ec))
        {
            return;
        }

        var text = _session.Screen.GetTextRange(sr, sc, er, ec, _scrollOffset);
        await SetClipboardTextAsync(text);
    }

    private async Task SetClipboardTextAsync(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.Clipboard is not null)
        {
            try
            {
                await topLevel.Clipboard.SetTextAsync(text);
            }
            catch
            {
            }
        }
    }

    private void OnClipboardWriteRequested(object? sender, string text)
    {
        if (_disposed || string.IsNullOrEmpty(text))
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed)
            {
                _ = SetClipboardTextAsync(text);
            }
        });
    }

    private async Task PasteFromClipboardAsync()
    {
        if (_session is null)
        {
            return;
        }

        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.Clipboard is null)
        {
            return;
        }

        var text = await topLevel.Clipboard.GetTextAsync();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        text = text.Replace("\r\n", "\r").Replace("\n", "\r");
        if (_session.Screen.BracketedPasteMode)
        {
            // Prevent pasted text from prematurely closing bracketed paste mode.
            text = text.Replace("\x1b[201~", string.Empty, StringComparison.Ordinal);
            SendText($"\x1b[200~{text}\x1b[201~");
        }
        else
        {
            SendText(text);
        }
    }

    private static int GetMouseModifierBits(KeyModifiers modifiers)
    {
        var bits = 0;
        if (modifiers.HasFlag(KeyModifiers.Alt))
        {
            bits |= 8;
        }
        if (modifiers.HasFlag(KeyModifiers.Control))
        {
            bits |= 16;
        }
        return bits;
    }

    private void SendMouseSequence(int button, int row, int col, bool isRelease, int repeat = 1)
    {
        if (_session is null)
        {
            return;
        }

        col = Math.Max(1, col);
        row = Math.Max(1, row);
        var count = Math.Max(1, repeat);

        if (_session.Screen.SgrMouseMode)
        {
            var final = isRelease ? 'm' : 'M';
            var seq = $"\x1b[<{button};{col};{row}{final}";
            if (count == 1)
            {
                _session.SendText(seq);
                return;
            }

            var sb = new StringBuilder(seq.Length * count);
            for (var i = 0; i < count; i++)
            {
                sb.Append(seq);
            }

            _session.SendText(sb.ToString());
        }
        else if (col <= 223 && row <= 223)
        {
            var cb = isRelease ? 3 : button;
            var packet = new byte[6 * count];
            for (var i = 0; i < count; i++)
            {
                var offset = i * 6;
                packet[offset] = 0x1B;
                packet[offset + 1] = (byte)'[';
                packet[offset + 2] = (byte)'M';
                packet[offset + 3] = (byte)(32 + cb);
                packet[offset + 4] = (byte)(32 + col);
                packet[offset + 5] = (byte)(32 + row);
            }

            _session.SendBytes(packet);
        }
    }

    private (int Row, int Col) HitTestCell(Point point)
    {
        var col = (int)Math.Floor((point.X - PaddingX) / _cellWidth);
        var row = (int)Math.Floor((point.Y - PaddingY) / _cellHeight);
        return (Math.Clamp(row, 0, Math.Max(0, GridRows - 1)), Math.Clamp(col, 0, Math.Max(0, GridCols - 1)));
    }

    private bool TryGetNormalizedSelection(out int sr, out int sc, out int er, out int ec)
    {
        if (_selAnchor is null || _selEnd is null || _selAnchor == _selEnd)
        {
            sr = sc = er = ec = 0;
            return false;
        }

        var a = _selAnchor.Value;
        var b = _selEnd.Value;
        if (a.Row > b.Row || (a.Row == b.Row && a.Col > b.Col))
        {
            (a, b) = (b, a);
        }

        sr = a.Row;
        sc = a.Col;
        er = b.Row;
        ec = b.Col;
        return true;
    }

    private static bool IsCellSelected(int r, int c, int sr, int sc, int er, int ec)
    {
        if (r < sr || r > er)
        {
            return false;
        }

        if (r == sr && c < sc)
        {
            return false;
        }

        if (r == er && c > ec)
        {
            return false;
        }

        return true;
    }

    private IBrush? ResolveEffectiveBackground(TerminalCell cell, bool isSelected)
    {
        if (isSelected)
        {
            return _selectionBrush;
        }

        var inverse = cell.Attributes.HasFlag(TerminalCellAttributes.Inverse);
        var color = inverse ? cell.Foreground : cell.Background;
        if (color.Kind == TerminalColorKind.Default)
        {
            return inverse ? GetCachedBrush(_defaultFgColor) : null;
        }

        return GetCachedBrush(ResolveTerminalColor(color, isForeground: false));
    }

    private IBrush ResolveEffectiveForeground(TerminalCell cell, bool isSelected)
    {
        var inverse = cell.Attributes.HasFlag(TerminalCellAttributes.Inverse);
        var color = inverse ? cell.Background : cell.Foreground;

        Color resolved;
        if (color.Kind == TerminalColorKind.Default)
        {
            resolved = inverse ? _defaultBgColor : _defaultFgColor;
        }
        else
        {
            resolved = ResolveTerminalColor(color, isForeground: true);
        }

        if (cell.Attributes.HasFlag(TerminalCellAttributes.Dim) && !isSelected)
        {
            resolved = Color.FromArgb(165, resolved.R, resolved.G, resolved.B);
        }

        return GetCachedBrush(resolved);
    }

    private static Color ResolveTerminalColor(TerminalColor color, bool isForeground)
    {
        if (color.Kind == TerminalColorKind.Rgb)
        {
            return Color.FromRgb(color.R, color.G, color.B);
        }

        if (color.Kind == TerminalColorKind.Indexed)
        {
            var idx = color.Index;
            if (idx < 16)
            {
                return Ansi16[idx];
            }

            if (idx < 232)
            {
                // 6x6x6 xterm color cube
                var i = idx - 16;
                var r = i / 36;
                var g = (i % 36) / 6;
                var b = i % 6;
                return Color.FromRgb(CubeValue(r), CubeValue(g), CubeValue(b));
            }

            // 232..255 grayscale ramp
            var gray = (byte)(8 + (idx - 232) * 10);
            return Color.FromRgb(gray, gray, gray);
        }

        return isForeground ? Ansi16[15] : Ansi16[0];
    }

    private static byte CubeValue(int component) =>
        component == 0 ? (byte)0 : (byte)(55 + component * 40);

    private SolidColorBrush GetCachedBrush(Color color)
    {
        var key = ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
        if (!_colorBrushCache.TryGetValue(key, out var brush))
        {
            brush = new SolidColorBrush(color);
            _colorBrushCache[key] = brush;
        }

        return brush;
    }

    private Typeface SelectTypeface(TerminalCellAttributes attrs)
    {
        var bold = attrs.HasFlag(TerminalCellAttributes.Bold);
        var italic = attrs.HasFlag(TerminalCellAttributes.Italic);
        return (bold, italic) switch
        {
            (true, true) => _boldItalicTypeface,
            (true, false) => _boldTypeface,
            (false, true) => _italicTypeface,
            _ => _regularTypeface
        };
    }

    private void OnScreenChanged(object? sender, EventArgs e)
    {
        if (_disposed || _renderPending)
        {
            return;
        }

        _renderPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _renderPending = false;
            if (!_disposed)
            {
                InvalidateVisual();
            }
        }, DispatcherPriority.Render);
    }

    private void OnEditorFontChanged(object? sender, EditorFontSettings font) =>
        Dispatcher.UIThread.Post(() => ApplyFont(font.FontFamily, font.FontSize));

    private void OnThemeChanged(object? sender, ThemeDefinition theme) =>
        Dispatcher.UIThread.Post(InvalidateThemeCache);

    private void ApplyFont(string fontFamily, double fontSize)
    {
        var fallbackChain = string.IsNullOrWhiteSpace(fontFamily)
            ? MonoFallbacks
            : $"{fontFamily}, {MonoFallbacks}";
        _fontFamily = new FontFamily(fallbackChain);
        _fontSize = Math.Max(10, fontSize - 1);
        _regularTypeface = new Typeface(_fontFamily, FontStyle.Normal, FontWeight.Normal);
        _boldTypeface = new Typeface(_fontFamily, FontStyle.Normal, FontWeight.Bold);
        _italicTypeface = new Typeface(_fontFamily, FontStyle.Italic, FontWeight.Normal);
        _boldItalicTypeface = new Typeface(_fontFamily, FontStyle.Italic, FontWeight.Bold);
        UpdateFontMetrics();
        UpdateGridSize();
        InvalidateVisual();
    }

    private void UpdateFontMetrics()
    {
        var sample = new FormattedText(
            "M",
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            _regularTypeface,
            _fontSize,
            Brushes.White);

        _cellWidth = Math.Max(5.0, sample.WidthIncludingTrailingWhitespace);
        _cellHeight = Math.Max(_fontSize * 1.35, Math.Ceiling(sample.Height + 1));
    }

    private void UpdateGridSize()
    {
        var usableWidth = Math.Max(0, Bounds.Width - PaddingX * 2);
        var usableHeight = Math.Max(0, Bounds.Height - PaddingY * 2);
        if (usableWidth < _cellWidth * 10 || usableHeight < _cellHeight * 2)
        {
            return;
        }

        var cols = Math.Max(10, (int)Math.Floor(usableWidth / _cellWidth));
        var rows = Math.Max(2, (int)Math.Floor(usableHeight / _cellHeight));
        if (cols != GridCols || rows != GridRows)
        {
            GridCols = cols;
            GridRows = rows;
            _session?.Resize(rows, cols);
        }
    }

    private void InvalidateThemeCache()
    {
        _defaultBgBrush = null;
        _defaultFgBrush = null;
        _cursorBrush = null;
        _selectionBrush = null;
        _scrollbarThumbBrush = null;
        _scrollbarThumbHoverBrush = null;
        _colorBrushCache.Clear();
        InvalidateVisual();
    }

    private void EnsureBrushes()
    {
        if (_defaultBgBrush is not null)
        {
            return;
        }

        _defaultBgBrush = ResolveBrush("Editor.Background") ?? Brushes.Transparent;
        _defaultFgBrush = ResolveBrush("Editor.Foreground") ?? Brushes.Gray;
        _cursorBrush = ResolveBrush("Editor.Cursor") ?? _defaultFgBrush;
        _selectionBrush = ResolveBrush("Editor.Selection") ?? _defaultFgBrush;
        _defaultBgColor = (_defaultBgBrush as ISolidColorBrush)?.Color ?? Ansi16[0];
        _defaultFgColor = (_defaultFgBrush as ISolidColorBrush)?.Color ?? Ansi16[7];

        var gutterColor = (ResolveBrush("Editor.GutterForeground") as ISolidColorBrush)?.Color
            ?? (ResolveBrush("Theme.MutedForeground") as ISolidColorBrush)?.Color
            ?? _defaultFgColor;
        _scrollbarThumbBrush = new SolidColorBrush(Color.FromArgb(110, gutterColor.R, gutterColor.G, gutterColor.B));
        _scrollbarThumbHoverBrush = new SolidColorBrush(Color.FromArgb(185, gutterColor.R, gutterColor.G, gutterColor.B));
    }

    private static IBrush? ResolveBrush(string key) =>
        Application.Current?.TryFindResource(key, out var value) == true && value is IBrush brush
            ? brush
            : null;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cursorBlinkTimer.Stop();

        if (_session is not null)
        {
            _session.ScreenChanged -= OnScreenChanged;
            _session.ClipboardWriteRequested -= OnClipboardWriteRequested;
        }

        if (_uiSettings is not null)
        {
            _uiSettings.EditorFontChanged -= OnEditorFontChanged;
        }

        if (_themeService is not null)
        {
            _themeService.ThemeChanged -= OnThemeChanged;
        }
    }
}
