using System.Text;

namespace NetStar.Core.Editor;

/// <summary>
/// Paměťově úsporný textový buffer založený na struktuře Piece Table.
/// Optimalizovaný pro velké soubory — čtení viditelného řádku nikdy nematerializuje celý dokument.
/// </summary>
public sealed class PieceTable
{
    private enum BufferKind
    {
        Original,
        Add
    }

    private readonly record struct Piece(BufferKind Buffer, int Start, int Length);

    private readonly string _original;
    private readonly StringBuilder _addBuffer = new();
    private readonly List<Piece> _pieces = [];
    private readonly List<int> _lineStarts = [0];

    private int _length;
    private bool _lineIndexDirty;

    public int Length => _length;

    public int LineCount
    {
        get
        {
            EnsureLineIndex();
            return _lineStarts.Count;
        }
    }

    public PieceTable(string? initialText = null)
    {
        _original = initialText ?? string.Empty;
        _length = _original.Length;

        if (_original.Length > 0)
        {
            _pieces.Add(new Piece(BufferKind.Original, 0, _original.Length));
        }

        _lineIndexDirty = _original.Length > 0;
    }

    public void Insert(int offset, string text)
    {
        if (offset < 0 || offset > _length)
        {
            throw new ArgumentOutOfRangeException(nameof(offset));
        }

        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var addStart = _addBuffer.Length;
        _addBuffer.Append(text);
        var newPiece = new Piece(BufferKind.Add, addStart, text.Length);

        if (_pieces.Count == 0)
        {
            _pieces.Add(newPiece);
        }
        else
        {
            var (pieceIndex, innerOffset) = LocatePiece(offset);
            if (pieceIndex >= _pieces.Count)
            {
                // Pokusíme se sloučit sousední zápis na konci add bufferu.
                var lastIndex = _pieces.Count - 1;
                var last = _pieces[lastIndex];
                if (last.Buffer == BufferKind.Add && last.Start + last.Length == addStart)
                {
                    _pieces[lastIndex] = last with { Length = last.Length + text.Length };
                }
                else
                {
                    _pieces.Add(newPiece);
                }
            }
            else if (innerOffset == 0)
            {
                if (pieceIndex > 0)
                {
                    var prev = _pieces[pieceIndex - 1];
                    if (prev.Buffer == BufferKind.Add && prev.Start + prev.Length == addStart)
                    {
                        _pieces[pieceIndex - 1] = prev with { Length = prev.Length + text.Length };
                        _length += text.Length;
                        _lineIndexDirty = true;
                        return;
                    }
                }

                _pieces.Insert(pieceIndex, newPiece);
            }
            else
            {
                var target = _pieces[pieceIndex];
                var left = new Piece(target.Buffer, target.Start, innerOffset);
                var right = new Piece(target.Buffer, target.Start + innerOffset, target.Length - innerOffset);

                _pieces[pieceIndex] = left;
                _pieces.Insert(pieceIndex + 1, newPiece);
                _pieces.Insert(pieceIndex + 2, right);
            }
        }

        _length += text.Length;
        _lineIndexDirty = true;
    }

    public string Delete(int offset, int length)
    {
        if (offset < 0 || offset > _length)
        {
            throw new ArgumentOutOfRangeException(nameof(offset));
        }

        if (length < 0 || offset + length > _length)
        {
            throw new ArgumentOutOfRangeException(nameof(length));
        }

        if (length == 0)
        {
            return string.Empty;
        }

        var removed = GetText(offset, length);
        var deleteEnd = offset + length;

        var currentOffset = 0;
        var i = 0;
        while (i < _pieces.Count && currentOffset < deleteEnd)
        {
            var piece = _pieces[i];
            var pieceStart = currentOffset;
            var pieceEnd = currentOffset + piece.Length;

            if (pieceEnd <= offset)
            {
                currentOffset = pieceEnd;
                i++;
                continue;
            }

            if (pieceStart >= deleteEnd)
            {
                break;
            }

            var keepLeftLength = Math.Max(0, offset - pieceStart);
            var keepRightStart = Math.Min(piece.Length, deleteEnd - pieceStart);
            var keepRightLength = piece.Length - keepRightStart;

            if (keepLeftLength == 0 && keepRightLength == 0)
            {
                _pieces.RemoveAt(i);
            }
            else if (keepLeftLength > 0 && keepRightLength > 0)
            {
                var left = new Piece(piece.Buffer, piece.Start, keepLeftLength);
                var right = new Piece(piece.Buffer, piece.Start + keepRightStart, keepRightLength);
                _pieces[i] = left;
                _pieces.Insert(i + 1, right);
                break;
            }
            else if (keepLeftLength > 0)
            {
                _pieces[i] = new Piece(piece.Buffer, piece.Start, keepLeftLength);
                i++;
            }
            else
            {
                _pieces[i] = new Piece(piece.Buffer, piece.Start + keepRightStart, keepRightLength);
                break;
            }

            currentOffset = pieceEnd;
        }

        _length -= length;
        _lineIndexDirty = true;
        return removed;
    }

    public string Replace(int offset, int length, string text)
    {
        var removed = Delete(offset, length);
        Insert(offset, text);
        return removed;
    }

    public string GetText() => GetText(0, _length);

    public string GetText(int start, int length)
    {
        if (start < 0 || start > _length)
        {
            throw new ArgumentOutOfRangeException(nameof(start));
        }

        if (length < 0 || start + length > _length)
        {
            throw new ArgumentOutOfRangeException(nameof(length));
        }

        if (length == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(length);
        var remaining = length;
        var (pieceIndex, innerOffset) = LocatePiece(start);

        while (remaining > 0 && pieceIndex < _pieces.Count)
        {
            var piece = _pieces[pieceIndex];
            var take = Math.Min(remaining, piece.Length - innerOffset);
            AppendSlice(sb, piece, innerOffset, take);

            remaining -= take;
            innerOffset = 0;
            pieceIndex++;
        }

        return sb.ToString();
    }

    public char GetCharAt(int offset)
    {
        if (offset < 0 || offset >= _length)
        {
            throw new ArgumentOutOfRangeException(nameof(offset));
        }

        var (pieceIndex, innerOffset) = LocatePiece(offset);
        var piece = _pieces[pieceIndex];
        return piece.Buffer == BufferKind.Original
            ? _original[piece.Start + innerOffset]
            : _addBuffer[piece.Start + innerOffset];
    }

    public int GetLineStartOffset(int lineIndex)
    {
        EnsureLineIndex();
        if (lineIndex < 0 || lineIndex >= _lineStarts.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(lineIndex));
        }

        return _lineStarts[lineIndex];
    }

    /// <summary>
    /// Vrátí délku řádku bez koncového znaku konce řádku (\r nebo \n).
    /// </summary>
    public int GetLineLength(int lineIndex)
    {
        EnsureLineIndex();
        if (lineIndex < 0 || lineIndex >= _lineStarts.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(lineIndex));
        }

        var start = _lineStarts[lineIndex];
        var rawEnd = lineIndex + 1 < _lineStarts.Count ? _lineStarts[lineIndex + 1] : _length;

        if (lineIndex + 1 < _lineStarts.Count)
        {
            // Odečteme znak(y) konce řádku (\r\n, \n nebo \r).
            if (rawEnd > start && GetCharAt(rawEnd - 1) == '\n')
            {
                rawEnd--;
            }

            if (rawEnd > start && GetCharAt(rawEnd - 1) == '\r')
            {
                rawEnd--;
            }
        }

        return Math.Max(0, rawEnd - start);
    }

    public string GetLine(int lineIndex)
    {
        var start = GetLineStartOffset(lineIndex);
        var length = GetLineLength(lineIndex);
        return GetText(start, length);
    }

    public int GetLineFromOffset(int offset)
    {
        EnsureLineIndex();
        var clamped = Math.Clamp(offset, 0, _length);
        var index = _lineStarts.BinarySearch(clamped);
        return index >= 0 ? index : Math.Max(0, ~index - 1);
    }

    public (int Line, int Column) GetPosition(int offset)
    {
        var clamped = Math.Clamp(offset, 0, _length);
        var line = GetLineFromOffset(clamped);
        var lineStart = _lineStarts[line];
        var lineLength = GetLineLength(line);
        var column = Math.Clamp(clamped - lineStart, 0, lineLength);
        return (line, column);
    }

    public int GetOffset(int line, int column)
    {
        EnsureLineIndex();
        var clampedLine = Math.Clamp(line, 0, _lineStarts.Count - 1);
        var lineStart = _lineStarts[clampedLine];
        var lineLength = GetLineLength(clampedLine);
        var clampedCol = Math.Clamp(column, 0, lineLength);
        return lineStart + clampedCol;
    }

    private (int PieceIndex, int InnerOffset) LocatePiece(int offset)
    {
        var current = 0;
        for (var i = 0; i < _pieces.Count; i++)
        {
            var piece = _pieces[i];
            if (offset < current + piece.Length)
            {
                return (i, offset - current);
            }

            current += piece.Length;
        }

        return (_pieces.Count, 0);
    }

    private void AppendSlice(StringBuilder target, Piece piece, int innerOffset, int count)
    {
        if (piece.Buffer == BufferKind.Original)
        {
            target.Append(_original, piece.Start + innerOffset, count);
        }
        else
        {
            for (var i = 0; i < count; i++)
            {
                target.Append(_addBuffer[piece.Start + innerOffset + i]);
            }
        }
    }

    private void EnsureLineIndex()
    {
        if (!_lineIndexDirty)
        {
            return;
        }

        _lineStarts.Clear();
        _lineStarts.Add(0);

        var globalOffset = 0;
        var previousWasCr = false;

        for (var p = 0; p < _pieces.Count; p++)
        {
            var piece = _pieces[p];
            if (piece.Buffer == BufferKind.Original)
            {
                var start = piece.Start;
                var end = start + piece.Length;
                for (var i = start; i < end; i++)
                {
                    var ch = _original[i];
                    globalOffset++;
                    if (ch == '\r')
                    {
                        _lineStarts.Add(globalOffset);
                        previousWasCr = true;
                    }
                    else if (ch == '\n')
                    {
                        if (previousWasCr)
                        {
                            // \r\n patří k jednomu konci řádku — posuneme začátek následujícího řádku za \n.
                            _lineStarts[^1] = globalOffset;
                        }
                        else
                        {
                            _lineStarts.Add(globalOffset);
                        }

                        previousWasCr = false;
                    }
                    else
                    {
                        previousWasCr = false;
                    }
                }
            }
            else
            {
                var start = piece.Start;
                var end = start + piece.Length;
                for (var i = start; i < end; i++)
                {
                    var ch = _addBuffer[i];
                    globalOffset++;
                    if (ch == '\r')
                    {
                        _lineStarts.Add(globalOffset);
                        previousWasCr = true;
                    }
                    else if (ch == '\n')
                    {
                        if (previousWasCr)
                        {
                            _lineStarts[^1] = globalOffset;
                        }
                        else
                        {
                            _lineStarts.Add(globalOffset);
                        }

                        previousWasCr = false;
                    }
                    else
                    {
                        previousWasCr = false;
                    }
                }
            }
        }

        _lineIndexDirty = false;
    }
}
