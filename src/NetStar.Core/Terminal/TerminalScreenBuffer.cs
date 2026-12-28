using System.Text;

namespace NetStar.Core.Terminal;

public enum TerminalColorKind : byte
{
    Default = 0,
    Indexed = 1,
    Rgb = 2
}

public readonly record struct TerminalColor(TerminalColorKind Kind, byte R, byte G, byte B)
{
    public static TerminalColor Default => new(TerminalColorKind.Default, 0, 0, 0);
    public static TerminalColor FromIndex(int index) => new(TerminalColorKind.Indexed, (byte)Math.Clamp(index, 0, 255), 0, 0);
    public static TerminalColor FromRgb(int r, int g, int b) => new(
        TerminalColorKind.Rgb,
        (byte)Math.Clamp(r, 0, 255),
        (byte)Math.Clamp(g, 0, 255),
        (byte)Math.Clamp(b, 0, 255));

    public byte Index => R;
}

[Flags]
public enum TerminalCellAttributes : byte
{
    None = 0,
    Bold = 1 << 0,
    Dim = 1 << 1,
    Italic = 1 << 2,
    Underline = 1 << 3,
    Inverse = 1 << 4,
    Strikethrough = 1 << 5
}

public readonly record struct TerminalCell(
    char Char,
    TerminalColor Foreground,
    TerminalColor Background,
    TerminalCellAttributes Attributes)
{
    public static TerminalCell Empty => new(' ', TerminalColor.Default, TerminalColor.Default, TerminalCellAttributes.None);
}

public readonly record struct TerminalSnapshotLine(TerminalCell[] Cells);

public sealed record TerminalSnapshot(
    int Rows,
    int Cols,
    int CursorRow,
    int CursorCol,
    bool CursorVisible,
    bool IsAlternateScreen,
    int ScrollbackCount,
    TerminalSnapshotLine[] Lines);

/// <summary>
/// Thread-safe emulátor obrazovky VT100 / xterm-256color se scrollback bufferem,
/// alternativní obrazovkou (vim, less, htop) a podporou 16/256/TrueColor barev.
/// </summary>
public sealed class TerminalScreenBuffer
{
    private const int DefaultMaxScrollback = 5000;
    private const int MaxOscBufferLength = 262_144;

    private readonly object _sync = new();
    private readonly int _maxScrollback;
    private readonly List<TerminalCell[]> _scrollback = [];

    private TerminalCell[][] _primaryGrid;
    private TerminalCell[][] _altGrid;
    private TerminalCell[][] _activeGrid;

    private int _rows;
    private int _cols;
    private int _cursorRow;
    private int _cursorCol;
    private int _savedCursorRow;
    private int _savedCursorCol;
    private int _scrollTop;
    private int _scrollBottom;
    private bool _cursorVisible = true;
    private bool _isAlternateScreen;
    private bool _pendingWrap;
    private bool _applicationCursorKeys;
    private bool _bracketedPasteMode;
    private bool _mouseMode1000;
    private bool _mouseMode1002;
    private bool _mouseMode1003;
    private bool _sgrMouseMode;

    private TerminalColor _currentFg = TerminalColor.Default;
    private TerminalColor _currentBg = TerminalColor.Default;
    private TerminalCellAttributes _currentAttrs = TerminalCellAttributes.None;

    // Stav VT parseru
    private enum ParserState { Normal, Escape, Csi, Osc, OscEscape, Charset }
    private ParserState _parserState = ParserState.Normal;
    private readonly StringBuilder _csiBuffer = new(64);
    private readonly StringBuilder _oscBuffer = new(128);

    public int Rows { get { lock (_sync) return _rows; } }
    public int Cols { get { lock (_sync) return _cols; } }
    public int ScrollbackCount { get { lock (_sync) return _isAlternateScreen ? 0 : _scrollback.Count; } }
    public bool IsAlternateScreen { get { lock (_sync) return _isAlternateScreen; } }
    public bool ApplicationCursorKeys { get { lock (_sync) return _applicationCursorKeys; } }
    public bool BracketedPasteMode { get { lock (_sync) return _bracketedPasteMode; } }
    public bool MouseTrackingEnabled { get { lock (_sync) return _mouseMode1000 || _mouseMode1002 || _mouseMode1003; } }
    public bool MouseButtonMotionTrackingEnabled { get { lock (_sync) return _mouseMode1002 || _mouseMode1003; } }
    public bool MouseAnyMotionTrackingEnabled { get { lock (_sync) return _mouseMode1003; } }
    public bool SgrMouseMode { get { lock (_sync) return _sgrMouseMode; } }

    public event EventHandler<string>? TitleChanged;
    public event EventHandler<string>? ClipboardWriteRequested;

    public TerminalScreenBuffer(int rows = 24, int cols = 80, int maxScrollback = DefaultMaxScrollback)
    {
        _rows = Math.Max(2, rows);
        _cols = Math.Max(10, cols);
        _maxScrollback = Math.Max(100, maxScrollback);
        _primaryGrid = CreateGrid(_rows, _cols);
        _altGrid = CreateGrid(_rows, _cols);
        _activeGrid = _primaryGrid;
        _scrollTop = 0;
        _scrollBottom = _rows - 1;
    }

    public void Write(ReadOnlySpan<char> text)
    {
        string? newTitle = null;
        string? clipboardText = null;
        lock (_sync)
        {
            foreach (var ch in text)
            {
                ProcessChar(ch, ref newTitle, ref clipboardText);
            }
        }

        if (newTitle is not null)
        {
            TitleChanged?.Invoke(this, newTitle);
        }

        if (clipboardText is not null)
        {
            ClipboardWriteRequested?.Invoke(this, clipboardText);
        }
    }

    public void Resize(int rows, int cols)
    {
        rows = Math.Max(2, rows);
        cols = Math.Max(10, cols);

        lock (_sync)
        {
            if (rows == _rows && cols == _cols)
            {
                return;
            }

            if (rows < _rows && !_isAlternateScreen)
            {
                var overflow = Math.Max(0, _cursorRow - (rows - 1));
                for (var i = 0; i < overflow; i++)
                {
                    _scrollback.Add(_primaryGrid[i]);
                    if (_scrollback.Count > _maxScrollback)
                    {
                        _scrollback.RemoveAt(0);
                    }
                }

                if (overflow > 0)
                {
                    var shifted = CreateGrid(_rows, _cols);
                    var remaining = _rows - overflow;
                    for (var r = 0; r < remaining; r++)
                    {
                        shifted[r] = _primaryGrid[r + overflow];
                    }

                    _primaryGrid = shifted;
                    _cursorRow -= overflow;
                }
            }

            _primaryGrid = ResizeGrid(_primaryGrid, _rows, _cols, rows, cols);
            _altGrid = ResizeGrid(_altGrid, _rows, _cols, rows, cols);
            _activeGrid = _isAlternateScreen ? _altGrid : _primaryGrid;
            _rows = rows;
            _cols = cols;
            _scrollTop = 0;
            _scrollBottom = _rows - 1;
            _cursorRow = Math.Clamp(_cursorRow, 0, _rows - 1);
            _cursorCol = Math.Clamp(_cursorCol, 0, _cols - 1);
            _pendingWrap = false;
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _scrollback.Clear();
            ClearGrid(_activeGrid);
            _cursorRow = 0;
            _cursorCol = 0;
            _pendingWrap = false;
        }
    }

    /// <summary>
    /// Vrátí snímek aktivní obrazovky (plus volitelný posun ve scrollbacku pro vykreslení v UI).
    /// </summary>
    public TerminalSnapshot CreateSnapshot(int scrollOffset = 0)
    {
        lock (_sync)
        {
            var sbCount = _isAlternateScreen ? 0 : _scrollback.Count;
            scrollOffset = Math.Clamp(scrollOffset, 0, sbCount);

            var lines = new TerminalSnapshotLine[_rows];
            var startLine = sbCount - scrollOffset;

            for (var r = 0; r < _rows; r++)
            {
                var logicalIndex = startLine + r;
                TerminalCell[] source;
                if (!_isAlternateScreen && logicalIndex < _scrollback.Count)
                {
                    source = _scrollback[logicalIndex];
                }
                else
                {
                    var gridRow = logicalIndex - sbCount;
                    source = gridRow >= 0 && gridRow < _rows ? _activeGrid[gridRow] : CreateRow(_cols);
                }

                var copy = new TerminalCell[_cols];
                Array.Copy(source, copy, Math.Min(source.Length, _cols));
                if (source.Length < _cols)
                {
                    Array.Fill(copy, TerminalCell.Empty, source.Length, _cols - source.Length);
                }

                lines[r] = new TerminalSnapshotLine(copy);
            }

            return new TerminalSnapshot(
                _rows,
                _cols,
                _cursorRow,
                _cursorCol,
                _cursorVisible && scrollOffset == 0,
                _isAlternateScreen,
                sbCount,
                lines);
        }
    }

    /// <summary>
    /// Vytáhne čistý text z rozsahu viditelných buněk (pro kopírování do schránky).
    /// </summary>
    public string GetTextRange(int startRow, int startCol, int endRow, int endCol, int scrollOffset = 0)
    {
        var snapshot = CreateSnapshot(scrollOffset);
        if (startRow > endRow || (startRow == endRow && startCol > endCol))
        {
            (startRow, endRow) = (endRow, startRow);
            (startCol, endCol) = (endCol, startCol);
        }

        startRow = Math.Clamp(startRow, 0, snapshot.Rows - 1);
        endRow = Math.Clamp(endRow, 0, snapshot.Rows - 1);
        startCol = Math.Clamp(startCol, 0, snapshot.Cols - 1);
        endCol = Math.Clamp(endCol, 0, snapshot.Cols - 1);

        var sb = new StringBuilder();
        for (var r = startRow; r <= endRow; r++)
        {
            var cStart = r == startRow ? startCol : 0;
            var cEnd = r == endRow ? endCol : snapshot.Cols - 1;
            var rowCells = snapshot.Lines[r].Cells;
            var lineSb = new StringBuilder();
            for (var c = cStart; c <= cEnd && c < rowCells.Length; c++)
            {
                lineSb.Append(rowCells[c].Char == '\0' ? ' ' : rowCells[c].Char);
            }

            sb.Append(lineSb.ToString().TrimEnd());
            if (r < endRow)
            {
                sb.AppendLine();
            }
        }

        return sb.ToString();
    }

    private void ProcessChar(char ch, ref string? newTitle, ref string? clipboardText)
    {
        switch (_parserState)
        {
            case ParserState.Normal:
                ProcessNormalChar(ch);
                break;

            case ParserState.Escape:
                ProcessEscapeChar(ch);
                break;

            case ParserState.Charset:
                _parserState = ParserState.Normal;
                break;

            case ParserState.Csi:
                if (ch is >= '@' and <= '~')
                {
                    ExecuteCsi(_csiBuffer.ToString(), ch);
                    _csiBuffer.Clear();
                    _parserState = ParserState.Normal;
                }
                else if (ch == '\u001b')
                {
                    _csiBuffer.Clear();
                    _parserState = ParserState.Escape;
                }
                else if (_csiBuffer.Length < 256)
                {
                    _csiBuffer.Append(ch);
                }
                break;

            case ParserState.Osc:
                if (ch == '\u0007')
                {
                    newTitle = FinishOsc(out var clip) ?? newTitle;
                    clipboardText = clip ?? clipboardText;
                    _parserState = ParserState.Normal;
                }
                else if (ch == '\u001b')
                {
                    _parserState = ParserState.OscEscape;
                }
                else if (_oscBuffer.Length < MaxOscBufferLength)
                {
                    _oscBuffer.Append(ch);
                }
                break;

            case ParserState.OscEscape:
                if (ch == '\\')
                {
                    newTitle = FinishOsc(out var clip) ?? newTitle;
                    clipboardText = clip ?? clipboardText;
                }
                _parserState = ParserState.Normal;
                break;
        }
    }

    private void ProcessNormalChar(char ch)
    {
        switch (ch)
        {
            case '\u001b':
                _parserState = ParserState.Escape;
                break;
            case '\r':
                _cursorCol = 0;
                _pendingWrap = false;
                break;
            case '\n':
            case '\v':
            case '\f':
                LineFeed();
                break;
            case '\b':
                if (_cursorCol > 0)
                {
                    _cursorCol--;
                }
                _pendingWrap = false;
                break;
            case '\t':
                _pendingWrap = false;
                var nextTab = ((_cursorCol / 8) + 1) * 8;
                _cursorCol = Math.Min(_cols - 1, nextTab);
                break;
            case '\a':
                break;
            default:
                if (ch >= ' ')
                {
                    PutChar(ch);
                }
                break;
        }
    }

    private void ProcessEscapeChar(char ch)
    {
        switch (ch)
        {
            case '[':
                _csiBuffer.Clear();
                _parserState = ParserState.Csi;
                break;
            case ']':
                _oscBuffer.Clear();
                _parserState = ParserState.Osc;
                break;
            case '(' or ')' or '*' or '+':
                _parserState = ParserState.Charset;
                break;
            case '7':
                _savedCursorRow = _cursorRow;
                _savedCursorCol = _cursorCol;
                _parserState = ParserState.Normal;
                break;
            case '8':
                _cursorRow = Math.Clamp(_savedCursorRow, 0, _rows - 1);
                _cursorCol = Math.Clamp(_savedCursorCol, 0, _cols - 1);
                _pendingWrap = false;
                _parserState = ParserState.Normal;
                break;
            case 'D':
                LineFeed();
                _parserState = ParserState.Normal;
                break;
            case 'E':
                _cursorCol = 0;
                LineFeed();
                _parserState = ParserState.Normal;
                break;
            case 'M':
                ReverseIndex();
                _parserState = ParserState.Normal;
                break;
            case 'c':
                Reset();
                _parserState = ParserState.Normal;
                break;
            default:
                _parserState = ParserState.Normal;
                break;
        }
    }

    private string? FinishOsc(out string? clipboardText)
    {
        clipboardText = null;
        var payload = _oscBuffer.ToString();
        _oscBuffer.Clear();
        var sep = payload.IndexOf(';');
        if (sep <= 0)
        {
            return null;
        }

        var code = payload[..sep];
        if (code is "0" or "2")
        {
            return payload[(sep + 1)..];
        }

        if (code == "52")
        {
            var rest = payload[(sep + 1)..];
            var dataSep = rest.IndexOf(';');
            if (dataSep >= 0)
            {
                var base64Data = rest[(dataSep + 1)..];
                if (!string.IsNullOrEmpty(base64Data) && base64Data != "?")
                {
                    try
                    {
                        var bytes = Convert.FromBase64String(base64Data);
                        clipboardText = Encoding.UTF8.GetString(bytes);
                    }
                    catch (FormatException)
                    {
                    }
                }
            }
        }

        return null;
    }

    private void ExecuteCsi(string rawParams, char final)
    {
        var isPrivate = rawParams.StartsWith('?');
        var paramText = isPrivate ? rawParams[1..] : rawParams;
        var parts = string.IsNullOrEmpty(paramText)
            ? []
            : paramText.Split(';');

        int Param(int index, int defaultValue)
        {
            if (index >= parts.Length || string.IsNullOrEmpty(parts[index]))
            {
                return defaultValue;
            }

            return int.TryParse(parts[index], out var val) ? val : defaultValue;
        }

        if (isPrivate)
        {
            if (final is 'h' or 'l')
            {
                var enabled = final == 'h';
                for (var i = 0; i < parts.Length; i++)
                {
                    if (!int.TryParse(parts[i], out var mode))
                    {
                        continue;
                    }

                    switch (mode)
                    {
                        case 1:
                            _applicationCursorKeys = enabled;
                            break;
                        case 25:
                            _cursorVisible = enabled;
                            break;
                        case 47 or 1047:
                            SwitchAlternateScreen(enabled, clearOnEnter: true);
                            break;
                        case 1049:
                            if (enabled)
                            {
                                _savedCursorRow = _cursorRow;
                                _savedCursorCol = _cursorCol;
                                SwitchAlternateScreen(true, clearOnEnter: true);
                            }
                            else
                            {
                                SwitchAlternateScreen(false, clearOnEnter: false);
                                _cursorRow = Math.Clamp(_savedCursorRow, 0, _rows - 1);
                                _cursorCol = Math.Clamp(_savedCursorCol, 0, _cols - 1);
                            }
                            break;
                        case 1000:
                            _mouseMode1000 = enabled;
                            break;
                        case 1002:
                            _mouseMode1002 = enabled;
                            break;
                        case 1003:
                            _mouseMode1003 = enabled;
                            break;
                        case 1006:
                            _sgrMouseMode = enabled;
                            break;
                        case 2004:
                            _bracketedPasteMode = enabled;
                            break;
                    }
                }
            }

            return;
        }

        switch (final)
        {
            case 'A':
                _cursorRow = Math.Max(_scrollTop, _cursorRow - Math.Max(1, Param(0, 1)));
                _pendingWrap = false;
                break;
            case 'B':
                _cursorRow = Math.Min(_scrollBottom, _cursorRow + Math.Max(1, Param(0, 1)));
                _pendingWrap = false;
                break;
            case 'C':
                _cursorCol = Math.Min(_cols - 1, _cursorCol + Math.Max(1, Param(0, 1)));
                _pendingWrap = false;
                break;
            case 'D':
                _cursorCol = Math.Max(0, _cursorCol - Math.Max(1, Param(0, 1)));
                _pendingWrap = false;
                break;
            case 'E':
                _cursorRow = Math.Min(_scrollBottom, _cursorRow + Math.Max(1, Param(0, 1)));
                _cursorCol = 0;
                _pendingWrap = false;
                break;
            case 'F':
                _cursorRow = Math.Max(_scrollTop, _cursorRow - Math.Max(1, Param(0, 1)));
                _cursorCol = 0;
                _pendingWrap = false;
                break;
            case 'G':
                _cursorCol = Math.Clamp(Param(0, 1) - 1, 0, _cols - 1);
                _pendingWrap = false;
                break;
            case 'H' or 'f':
                _cursorRow = Math.Clamp(Param(0, 1) - 1, 0, _rows - 1);
                _cursorCol = Math.Clamp(Param(1, 1) - 1, 0, _cols - 1);
                _pendingWrap = false;
                break;
            case 'd':
                _cursorRow = Math.Clamp(Param(0, 1) - 1, 0, _rows - 1);
                _pendingWrap = false;
                break;
            case 'J':
                EraseInDisplay(Param(0, 0));
                break;
            case 'K':
                EraseInLine(Param(0, 0));
                break;
            case 'X':
                EraseChars(Math.Max(1, Param(0, 1)));
                break;
            case 'L':
                InsertLines(Math.Max(1, Param(0, 1)));
                break;
            case 'M':
                DeleteLines(Math.Max(1, Param(0, 1)));
                break;
            case '@':
                InsertChars(Math.Max(1, Param(0, 1)));
                break;
            case 'P':
                DeleteChars(Math.Max(1, Param(0, 1)));
                break;
            case 'S':
                ScrollUp(_scrollTop, _scrollBottom, Math.Max(1, Param(0, 1)), saveToScrollback: !_isAlternateScreen && _scrollTop == 0);
                break;
            case 'T':
                ScrollDown(_scrollTop, _scrollBottom, Math.Max(1, Param(0, 1)));
                break;
            case 'r':
                var top = Math.Clamp(Param(0, 1) - 1, 0, _rows - 1);
                var bottom = Math.Clamp(Param(1, _rows) - 1, 0, _rows - 1);
                if (top < bottom)
                {
                    _scrollTop = top;
                    _scrollBottom = bottom;
                }
                else
                {
                    _scrollTop = 0;
                    _scrollBottom = _rows - 1;
                }
                _cursorRow = 0;
                _cursorCol = 0;
                _pendingWrap = false;
                break;
            case 's':
                _savedCursorRow = _cursorRow;
                _savedCursorCol = _cursorCol;
                break;
            case 'u':
                _cursorRow = Math.Clamp(_savedCursorRow, 0, _rows - 1);
                _cursorCol = Math.Clamp(_savedCursorCol, 0, _cols - 1);
                _pendingWrap = false;
                break;
            case 'm':
                ApplySgr(parts);
                break;
        }
    }

    private void ApplySgr(string[] parts)
    {
        if (parts.Length == 0)
        {
            ResetSgr();
            return;
        }

        for (var i = 0; i < parts.Length; i++)
        {
            var code = string.IsNullOrEmpty(parts[i]) ? 0 : (int.TryParse(parts[i], out var v) ? v : -1);
            switch (code)
            {
                case 0:
                    ResetSgr();
                    break;
                case 1:
                    _currentAttrs |= TerminalCellAttributes.Bold;
                    break;
                case 2:
                    _currentAttrs |= TerminalCellAttributes.Dim;
                    break;
                case 3:
                    _currentAttrs |= TerminalCellAttributes.Italic;
                    break;
                case 4:
                    _currentAttrs |= TerminalCellAttributes.Underline;
                    break;
                case 7:
                    _currentAttrs |= TerminalCellAttributes.Inverse;
                    break;
                case 9:
                    _currentAttrs |= TerminalCellAttributes.Strikethrough;
                    break;
                case 22:
                    _currentAttrs &= ~(TerminalCellAttributes.Bold | TerminalCellAttributes.Dim);
                    break;
                case 23:
                    _currentAttrs &= ~TerminalCellAttributes.Italic;
                    break;
                case 24:
                    _currentAttrs &= ~TerminalCellAttributes.Underline;
                    break;
                case 27:
                    _currentAttrs &= ~TerminalCellAttributes.Inverse;
                    break;
                case 29:
                    _currentAttrs &= ~TerminalCellAttributes.Strikethrough;
                    break;
                case >= 30 and <= 37:
                    _currentFg = TerminalColor.FromIndex(code - 30);
                    break;
                case 38:
                    i = ParseExtendedColor(parts, i, out var fgColor);
                    if (fgColor.HasValue)
                    {
                        _currentFg = fgColor.Value;
                    }
                    break;
                case 39:
                    _currentFg = TerminalColor.Default;
                    break;
                case >= 40 and <= 47:
                    _currentBg = TerminalColor.FromIndex(code - 40);
                    break;
                case 48:
                    i = ParseExtendedColor(parts, i, out var bgColor);
                    if (bgColor.HasValue)
                    {
                        _currentBg = bgColor.Value;
                    }
                    break;
                case 49:
                    _currentBg = TerminalColor.Default;
                    break;
                case >= 90 and <= 97:
                    _currentFg = TerminalColor.FromIndex(code - 90 + 8);
                    break;
                case >= 100 and <= 107:
                    _currentBg = TerminalColor.FromIndex(code - 100 + 8);
                    break;
            }
        }
    }

    private static int ParseExtendedColor(string[] parts, int index, out TerminalColor? color)
    {
        color = null;
        if (index + 1 >= parts.Length || !int.TryParse(parts[index + 1], out var mode))
        {
            return index;
        }

        if (mode == 5 && index + 2 < parts.Length && int.TryParse(parts[index + 2], out var paletteIndex))
        {
            color = TerminalColor.FromIndex(paletteIndex);
            return index + 2;
        }

        if (mode == 2 && index + 4 < parts.Length &&
            int.TryParse(parts[index + 2], out var r) &&
            int.TryParse(parts[index + 3], out var g) &&
            int.TryParse(parts[index + 4], out var b))
        {
            color = TerminalColor.FromRgb(r, g, b);
            return index + 4;
        }

        return index;
    }

    private void ResetSgr()
    {
        _currentFg = TerminalColor.Default;
        _currentBg = TerminalColor.Default;
        _currentAttrs = TerminalCellAttributes.None;
    }

    private void PutChar(char ch)
    {
        if (_pendingWrap)
        {
            _cursorCol = 0;
            LineFeed();
            _pendingWrap = false;
        }

        _activeGrid[_cursorRow][_cursorCol] = new TerminalCell(ch, _currentFg, _currentBg, _currentAttrs);

        if (_cursorCol >= _cols - 1)
        {
            _pendingWrap = true;
        }
        else
        {
            _cursorCol++;
        }
    }

    private void LineFeed()
    {
        _pendingWrap = false;
        if (_cursorRow == _scrollBottom)
        {
            ScrollUp(_scrollTop, _scrollBottom, 1, saveToScrollback: !_isAlternateScreen && _scrollTop == 0);
        }
        else if (_cursorRow < _rows - 1)
        {
            _cursorRow++;
        }
    }

    private void ReverseIndex()
    {
        _pendingWrap = false;
        if (_cursorRow == _scrollTop)
        {
            ScrollDown(_scrollTop, _scrollBottom, 1);
        }
        else if (_cursorRow > 0)
        {
            _cursorRow--;
        }
    }

    private void EraseInDisplay(int mode)
    {
        switch (mode)
        {
            case 0:
                EraseRowRange(_cursorRow, _cursorCol, _cols - 1);
                for (var r = _cursorRow + 1; r < _rows; r++)
                {
                    Array.Fill(_activeGrid[r], TerminalCell.Empty);
                }
                break;
            case 1:
                for (var r = 0; r < _cursorRow; r++)
                {
                    Array.Fill(_activeGrid[r], TerminalCell.Empty);
                }
                EraseRowRange(_cursorRow, 0, _cursorCol);
                break;
            case 2:
                ClearGrid(_activeGrid);
                break;
            case 3:
                _scrollback.Clear();
                ClearGrid(_activeGrid);
                break;
        }
    }

    private void EraseInLine(int mode)
    {
        switch (mode)
        {
            case 0:
                EraseRowRange(_cursorRow, _cursorCol, _cols - 1);
                break;
            case 1:
                EraseRowRange(_cursorRow, 0, _cursorCol);
                break;
            case 2:
                Array.Fill(_activeGrid[_cursorRow], CreateBlankWithBg());
                break;
        }
    }

    private void EraseChars(int count)
    {
        EraseRowRange(_cursorRow, _cursorCol, Math.Min(_cols - 1, _cursorCol + count - 1));
    }

    private void EraseRowRange(int row, int startCol, int endCol)
    {
        if (row < 0 || row >= _rows)
        {
            return;
        }

        var blank = CreateBlankWithBg();
        var s = Math.Clamp(startCol, 0, _cols - 1);
        var e = Math.Clamp(endCol, 0, _cols - 1);
        for (var c = s; c <= e; c++)
        {
            _activeGrid[row][c] = blank;
        }
    }

    private void InsertLines(int count)
    {
        if (_cursorRow < _scrollTop || _cursorRow > _scrollBottom)
        {
            return;
        }

        ScrollDown(_cursorRow, _scrollBottom, count);
    }

    private void DeleteLines(int count)
    {
        if (_cursorRow < _scrollTop || _cursorRow > _scrollBottom)
        {
            return;
        }

        ScrollUp(_cursorRow, _scrollBottom, count, saveToScrollback: false);
    }

    private void InsertChars(int count)
    {
        var row = _activeGrid[_cursorRow];
        count = Math.Min(count, _cols - _cursorCol);
        for (var c = _cols - 1; c >= _cursorCol + count; c--)
        {
            row[c] = row[c - count];
        }

        EraseRowRange(_cursorRow, _cursorCol, _cursorCol + count - 1);
    }

    private void DeleteChars(int count)
    {
        var row = _activeGrid[_cursorRow];
        count = Math.Min(count, _cols - _cursorCol);
        for (var c = _cursorCol; c < _cols - count; c++)
        {
            row[c] = row[c + count];
        }

        EraseRowRange(_cursorRow, _cols - count, _cols - 1);
    }

    private void ScrollUp(int top, int bottom, int count, bool saveToScrollback)
    {
        count = Math.Clamp(count, 1, bottom - top + 1);
        for (var n = 0; n < count; n++)
        {
            if (saveToScrollback)
            {
                _scrollback.Add(_activeGrid[top]);
                if (_scrollback.Count > _maxScrollback)
                {
                    _scrollback.RemoveAt(0);
                }
            }

            for (var r = top; r < bottom; r++)
            {
                _activeGrid[r] = _activeGrid[r + 1];
            }

            _activeGrid[bottom] = CreateRow(_cols, CreateBlankWithBg());
        }
    }

    private void ScrollDown(int top, int bottom, int count)
    {
        count = Math.Clamp(count, 1, bottom - top + 1);
        for (var n = 0; n < count; n++)
        {
            for (var r = bottom; r > top; r--)
            {
                _activeGrid[r] = _activeGrid[r - 1];
            }

            _activeGrid[top] = CreateRow(_cols, CreateBlankWithBg());
        }
    }

    private void SwitchAlternateScreen(bool alternate, bool clearOnEnter)
    {
        if (_isAlternateScreen == alternate)
        {
            return;
        }

        _isAlternateScreen = alternate;
        _activeGrid = alternate ? _altGrid : _primaryGrid;
        if (alternate && clearOnEnter)
        {
            ClearGrid(_altGrid);
        }

        _scrollTop = 0;
        _scrollBottom = _rows - 1;
        _pendingWrap = false;
    }

    private void Reset()
    {
        _scrollback.Clear();
        ClearGrid(_primaryGrid);
        ClearGrid(_altGrid);
        _isAlternateScreen = false;
        _activeGrid = _primaryGrid;
        _cursorRow = 0;
        _cursorCol = 0;
        _scrollTop = 0;
        _scrollBottom = _rows - 1;
        _cursorVisible = true;
        _pendingWrap = false;
        _applicationCursorKeys = false;
        _bracketedPasteMode = false;
        _mouseMode1000 = false;
        _mouseMode1002 = false;
        _mouseMode1003 = false;
        _sgrMouseMode = false;
        ResetSgr();
    }

    private TerminalCell CreateBlankWithBg() =>
        _currentBg.Kind == TerminalColorKind.Default
            ? TerminalCell.Empty
            : new TerminalCell(' ', TerminalColor.Default, _currentBg, TerminalCellAttributes.None);

    private static TerminalCell[][] CreateGrid(int rows, int cols)
    {
        var grid = new TerminalCell[rows][];
        for (var r = 0; r < rows; r++)
        {
            grid[r] = CreateRow(cols);
        }
        return grid;
    }

    private static TerminalCell[] CreateRow(int cols, TerminalCell fill = default)
    {
        var row = new TerminalCell[cols];
        var value = fill == default ? TerminalCell.Empty : fill;
        Array.Fill(row, value);
        return row;
    }

    private static void ClearGrid(TerminalCell[][] grid)
    {
        for (var r = 0; r < grid.Length; r++)
        {
            Array.Fill(grid[r], TerminalCell.Empty);
        }
    }

    private static TerminalCell[][] ResizeGrid(TerminalCell[][] oldGrid, int oldRows, int oldCols, int newRows, int newCols)
    {
        var newGrid = CreateGrid(newRows, newCols);
        var copyRows = Math.Min(oldRows, newRows);
        var copyCols = Math.Min(oldCols, newCols);
        for (var r = 0; r < copyRows; r++)
        {
            Array.Copy(oldGrid[r], newGrid[r], copyCols);
        }

        return newGrid;
    }
}
