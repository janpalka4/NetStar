using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using NetStar.Core.Editor;

namespace NetStar.Avalonia.Controls.Editor;

/// <summary>
/// Virtualized hex editor control for binary files (.dll, .exe, .pdb, archives, etc.).
/// Supports scrolling, byte selection, inline hex editing, and saving changes back to disk.
/// </summary>
public sealed class HexEditorControl : UserControl
{
    private const int BytesPerRow = 16;
    private const long MaxLoadBytes = 64L * 1024 * 1024; // 64 MB safety cap

    private readonly TextBlock _infoText = new()
    {
        Classes = { "muted" },
        FontSize = 11.5,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock _selectionText = new()
    {
        Classes = { "muted" },
        FontSize = 11.5,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(12, 0, 0, 0)
    };
    private readonly Button _saveButton = new()
    {
        Content = "Save",
        Classes = { "primary" },
        FontSize = 11.5,
        Height = 26,
        Padding = new Thickness(10, 2),
        IsEnabled = false
    };
    private readonly ScrollBar _scrollBar = new()
    {
        Orientation = Orientation.Vertical,
        Minimum = 0,
        SmallChange = 3,
        LargeChange = 20,
        AllowAutoHide = false
    };
    private readonly HexCanvas _canvas;

    private string? _filePath;
    private byte[] _data = [];
    private long _totalFileLength;
    private bool _isTruncated;
    private bool _isDirty;

    public HexEditorControl()
    {
        _canvas = new HexCanvas(this);
        _saveButton.Click += (_, _) => Save();
        _scrollBar.ValueChanged += (_, e) => _canvas.SetTopRow((long)Math.Round(e.NewValue));

        var leftInfo = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _infoText, _selectionText }
        };

        var headerDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_saveButton, Dock.Right);
        headerDock.Children.Add(_saveButton);
        headerDock.Children.Add(leftInfo);

        var header = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 6),
            Child = headerDock
        };
        header.Bind(Border.BackgroundProperty, header.GetResourceObservable("Theme.Card"));
        header.Bind(Border.BorderBrushProperty, header.GetResourceObservable("Theme.Border"));

        var bodyGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(_canvas, 0);
        Grid.SetColumn(_scrollBar, 1);
        bodyGrid.Children.Add(_canvas);
        bodyGrid.Children.Add(_scrollBar);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(header, 0);
        Grid.SetRow(bodyGrid, 1);
        root.Children.Add(header);
        root.Children.Add(bodyGrid);
        Content = root;
    }

    public void LoadFile(string filePath)
    {
        if (string.Equals(_filePath, filePath, StringComparison.OrdinalIgnoreCase) && _data.Length > 0)
        {
            return;
        }

        _filePath = filePath;
        _isDirty = false;
        _saveButton.IsEnabled = false;

        try
        {
            var fi = new FileInfo(filePath);
            _totalFileLength = fi.Length;
            _isTruncated = _totalFileLength > MaxLoadBytes;

            var toRead = (int)Math.Min(_totalFileLength, MaxLoadBytes);
            _data = new byte[toRead];
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var offset = 0;
                while (offset < toRead)
                {
                    var read = fs.Read(_data, offset, toRead - offset);
                    if (read == 0) break;
                    offset += read;
                }
            }

            UpdateHeader();
            _canvas.Reset();
            UpdateScrollBar();
        }
        catch (Exception ex)
        {
            _data = [];
            _totalFileLength = 0;
            _infoText.Text = $"{Path.GetFileName(filePath)}   ·   Error: {ex.Message}";
            _canvas.Reset();
            UpdateScrollBar();
        }
    }

    private void Save()
    {
        if (!_isDirty || _isTruncated || string.IsNullOrWhiteSpace(_filePath))
        {
            return;
        }

        try
        {
            File.WriteAllBytes(_filePath, _data);
            _isDirty = false;
            _saveButton.IsEnabled = false;
            UpdateHeader();
        }
        catch (Exception ex)
        {
            _selectionText.Text = $"Save failed: {ex.Message}";
        }
    }

    private void MarkDirty()
    {
        if (_isTruncated)
        {
            return;
        }

        if (!_isDirty)
        {
            _isDirty = true;
            _saveButton.IsEnabled = true;
            UpdateHeader();
        }
    }

    private void UpdateHeader()
    {
        var name = string.IsNullOrEmpty(_filePath) ? string.Empty : Path.GetFileName(_filePath);
        var dirtyMark = _isDirty ? " •" : string.Empty;
        var truncNote = _isTruncated ? "  (first 64 MB, read-only)" : string.Empty;
        _infoText.Text = $"{name}{dirtyMark}   ·   {FileViewerClassifier.FormatFileSize(_totalFileLength)}{truncNote}";
    }

    private void UpdateSelectionInfo(long selectedIndex)
    {
        if (selectedIndex < 0 || selectedIndex >= _data.Length)
        {
            _selectionText.Text = string.Empty;
            return;
        }

        var b = _data[selectedIndex];
        _selectionText.Text = $"Offset: 0x{selectedIndex:X8}   ·   Hex: {b:X2}   ·   Dec: {b}";
    }

    private void UpdateScrollBar()
    {
        var totalRows = (_data.Length + BytesPerRow - 1) / BytesPerRow;
        var visibleRows = Math.Max(1, _canvas.VisibleRows);
        var max = Math.Max(0, totalRows - visibleRows);
        _scrollBar.Maximum = max;
        _scrollBar.ViewportSize = visibleRows;
        _scrollBar.Value = Math.Clamp(_canvas.TopRow, 0, max);
    }

    private sealed class HexCanvas : Control
    {
        private readonly HexEditorControl _owner;
        private readonly Typeface _mono = new("JetBrains Mono, Cascadia Code, Fira Code, Consolas, monospace");
        private const double FontSize = 12.5;
        private const double RowHeight = 19;
        private const double HeaderHeight = 24;
        private const double PaddingX = 12;

        private double _charWidth = 7.6;
        private long _topRow;
        private long _selectedIndex = -1;
        private bool _waitingSecondNibble;

        public long TopRow => _topRow;
        public int VisibleRows => Math.Max(1, (int)Math.Floor(Math.Max(0, Bounds.Height - HeaderHeight) / RowHeight));

        public HexCanvas(HexEditorControl owner)
        {
            _owner = owner;
            Focusable = true;
            ClipToBounds = true;
            MeasureCharWidth();
            SizeChanged += (_, _) => _owner.UpdateScrollBar();
        }

        public void Reset()
        {
            _topRow = 0;
            _selectedIndex = _owner._data.Length > 0 ? 0 : -1;
            _waitingSecondNibble = false;
            _owner.UpdateSelectionInfo(_selectedIndex);
            InvalidateVisual();
        }

        public void SetTopRow(long row)
        {
            var maxRow = Math.Max(0, (_owner._data.Length + BytesPerRow - 1) / BytesPerRow - VisibleRows);
            _topRow = Math.Clamp(row, 0, maxRow);
            InvalidateVisual();
        }

        private void MeasureCharWidth()
        {
            var ft = new FormattedText("0000000000", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _mono, FontSize, Brushes.White);
            _charWidth = Math.Max(6, ft.Width / 10.0);
        }

        private double HexStartX => PaddingX + 11 * _charWidth;
        private double AsciiStartX => HexStartX + (BytesPerRow * 3 + 2) * _charWidth;

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            Focus();

            var pt = e.GetPosition(this);
            if (pt.Y < HeaderHeight || _owner._data.Length == 0)
            {
                return;
            }

            var row = _topRow + (long)Math.Floor((pt.Y - HeaderHeight) / RowHeight);
            var col = -1;

            if (pt.X >= HexStartX && pt.X < AsciiStartX - _charWidth)
            {
                var relX = pt.X - HexStartX;
                var halfSplit = 8 * 3 * _charWidth;
                if (relX >= halfSplit)
                {
                    relX -= _charWidth;
                }

                col = (int)Math.Floor(relX / (3 * _charWidth));
            }
            else if (pt.X >= AsciiStartX)
            {
                col = (int)Math.Floor((pt.X - AsciiStartX) / _charWidth);
            }

            if (col is >= 0 and < BytesPerRow)
            {
                var idx = row * BytesPerRow + col;
                if (idx >= 0 && idx < _owner._data.Length)
                {
                    _selectedIndex = idx;
                    _waitingSecondNibble = false;
                    _owner.UpdateSelectionInfo(_selectedIndex);
                    InvalidateVisual();
                }
            }
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            var deltaRows = (long)Math.Round(-e.Delta.Y * 3);
            if (deltaRows != 0)
            {
                SetTopRow(_topRow + deltaRows);
                _owner._scrollBar.Value = _topRow;
                e.Handled = true;
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (_owner._data.Length == 0)
            {
                return;
            }

            if (e.Key == Key.S && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                _owner.Save();
                e.Handled = true;
                return;
            }

            var move = e.Key switch
            {
                Key.Left => -1L,
                Key.Right => 1L,
                Key.Up => -BytesPerRow,
                Key.Down => BytesPerRow,
                Key.PageUp => -VisibleRows * BytesPerRow,
                Key.PageDown => VisibleRows * BytesPerRow,
                _ => 0L
            };

            if (move != 0)
            {
                _selectedIndex = Math.Clamp((_selectedIndex < 0 ? 0 : _selectedIndex) + move, 0, _owner._data.Length - 1);
                _waitingSecondNibble = false;
                EnsureSelectedVisible();
                _owner.UpdateSelectionInfo(_selectedIndex);
                InvalidateVisual();
                e.Handled = true;
                return;
            }

            if (!_owner._isTruncated && _selectedIndex >= 0 && _selectedIndex < _owner._data.Length)
            {
                var nibble = KeyToHexNibble(e.Key);
                if (nibble >= 0)
                {
                    var cur = _owner._data[_selectedIndex];
                    _owner._data[_selectedIndex] = _waitingSecondNibble
                        ? (byte)((cur & 0xF0) | nibble)
                        : (byte)((nibble << 4) | (cur & 0x0F));

                    _owner.MarkDirty();
                    if (_waitingSecondNibble)
                    {
                        _waitingSecondNibble = false;
                        if (_selectedIndex + 1 < _owner._data.Length)
                        {
                            _selectedIndex++;
                            EnsureSelectedVisible();
                        }
                    }
                    else
                    {
                        _waitingSecondNibble = true;
                    }

                    _owner.UpdateSelectionInfo(_selectedIndex);
                    InvalidateVisual();
                    e.Handled = true;
                }
            }
        }

        private void EnsureSelectedVisible()
        {
            if (_selectedIndex < 0) return;
            var selRow = _selectedIndex / BytesPerRow;
            if (selRow < _topRow)
            {
                SetTopRow(selRow);
                _owner._scrollBar.Value = _topRow;
            }
            else if (selRow >= _topRow + VisibleRows)
            {
                SetTopRow(selRow - VisibleRows + 1);
                _owner._scrollBar.Value = _topRow;
            }
        }

        private static int KeyToHexNibble(Key key) => key switch
        {
            >= Key.D0 and <= Key.D9 => key - Key.D0,
            >= Key.NumPad0 and <= Key.NumPad9 => key - Key.NumPad0,
            >= Key.A and <= Key.F => 10 + (key - Key.A),
            _ => -1
        };

        public override void Render(DrawingContext context)
        {
            var bg = ResolveBrush("Editor.Background") ?? Brushes.Black;
            var fg = ResolveBrush("Editor.Foreground") ?? Brushes.White;
            var muted = ResolveBrush("Theme.MutedForeground") ?? Brushes.Gray;
            var headerBg = ResolveBrush("Theme.Card") ?? bg;
            var border = ResolveBrush("Theme.Border") ?? muted;
            var selection = ResolveBrush("Editor.Selection") ?? Brushes.SlateBlue;
            var nonZero = ResolveBrush("Token.Syntax.Number") ?? fg;

            context.FillRectangle(bg, new Rect(Bounds.Size));
            context.FillRectangle(headerBg, new Rect(0, 0, Bounds.Width, HeaderHeight));
            context.DrawLine(new Pen(border, 1), new Point(0, HeaderHeight - 0.5), new Point(Bounds.Width, HeaderHeight - 0.5));

            var headerText = "Offset     00 01 02 03 04 05 06 07  08 09 0A 0B 0C 0D 0E 0F   ASCII";
            DrawText(context, headerText, PaddingX, 4, muted);

            var data = _owner._data;
            if (data.Length == 0)
            {
                DrawText(context, "(empty binary file)", PaddingX, HeaderHeight + 12, muted);
                return;
            }

            var totalRows = (data.Length + BytesPerRow - 1) / BytesPerRow;
            var endRow = Math.Min(totalRows, _topRow + VisibleRows + 1);

            for (var row = _topRow; row < endRow; row++)
            {
                var y = HeaderHeight + (row - _topRow) * RowHeight + 2;
                var rowOffset = row * BytesPerRow;
                DrawText(context, $"{rowOffset:X8}", PaddingX, y, muted);

                var asciiSb = new StringBuilder(BytesPerRow);
                for (var col = 0; col < BytesPerRow; col++)
                {
                    var idx = rowOffset + col;
                    if (idx >= data.Length)
                    {
                        break;
                    }

                    var b = data[idx];
                    var hexX = HexStartX + col * 3 * _charWidth + (col >= 8 ? _charWidth : 0);
                    if (idx == _selectedIndex)
                    {
                        context.FillRectangle(selection, new Rect(hexX - 2, y - 1, _charWidth * 2 + 4, RowHeight));
                        var ax = AsciiStartX + col * _charWidth;
                        context.FillRectangle(selection, new Rect(ax, y - 1, _charWidth, RowHeight));
                    }

                    DrawText(context, $"{b:X2}", hexX, y, b == 0 ? muted : nonZero);
                    asciiSb.Append(b is >= 0x20 and <= 0x7E ? (char)b : '.');
                }

                DrawText(context, asciiSb.ToString(), AsciiStartX, y, fg);
            }
        }

        private void DrawText(DrawingContext context, string text, double x, double y, IBrush brush)
        {
            var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _mono, FontSize, brush);
            context.DrawText(ft, new Point(x, y));
        }

        private IBrush? ResolveBrush(string key) =>
            this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush
                ? brush
                : Application.Current?.TryFindResource(key, ActualThemeVariant, out var appVal) == true && appVal is IBrush appBrush
                    ? appBrush
                    : null;
    }
}
