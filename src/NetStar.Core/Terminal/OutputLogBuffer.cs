using System.Text;

namespace NetStar.Core.Terminal;

/// <summary>
/// Represents a contiguous styled span within an <see cref="OutputLogLine"/>.
/// Character offsets (<see cref="Start"/>, <see cref="Length"/>) are relative to
/// <see cref="OutputLogLine.PlainText"/>, which includes the optional <c>[HH:mm:ss] </c> timestamp prefix.
/// </summary>
public sealed record OutputLogSpan(
    int Start,
    int Length,
    string? ForegroundHex = null,
    bool Bold = false,
    bool Underline = false,
    bool IsTimestamp = false,
    TerminalLink? Link = null);

/// <summary>
/// A single parsed line stored in <see cref="OutputLogBuffer"/>.
/// </summary>
public sealed class OutputLogLine
{
    public OutputLogLine(
        string plainText,
        int timestampLength,
        bool isError,
        IReadOnlyList<OutputLogSpan> spans)
    {
        PlainText = plainText;
        TimestampLength = timestampLength;
        IsError = isError;
        Spans = spans;
    }

    public string PlainText { get; }
    public int TimestampLength { get; }
    public bool IsError { get; }
    public IReadOnlyList<OutputLogSpan> Spans { get; }
    public int Length => PlainText.Length;

    /// <summary>
    /// Returns the clickable link covering <paramref name="charIndex"/>, if any.
    /// </summary>
    public TerminalLink? GetLinkAt(int charIndex)
    {
        if (charIndex < 0 || charIndex >= PlainText.Length)
        {
            return null;
        }

        for (var i = 0; i < Spans.Count; i++)
        {
            var span = Spans[i];
            if (span.Link is not null && charIndex >= span.Start && charIndex < span.Start + span.Length)
            {
                return span.Link;
            }
        }

        return null;
    }
}

/// <summary>
/// A logical character position inside <see cref="OutputLogBuffer"/>.
/// </summary>
public readonly record struct OutputLogPosition(int Line, int Column) : IComparable<OutputLogPosition>
{
    public int CompareTo(OutputLogPosition other)
    {
        var lineCmp = Line.CompareTo(other.Line);
        return lineCmp != 0 ? lineCmp : Column.CompareTo(other.Column);
    }

    public static bool operator <(OutputLogPosition left, OutputLogPosition right) => left.CompareTo(right) < 0;
    public static bool operator >(OutputLogPosition left, OutputLogPosition right) => left.CompareTo(right) > 0;
    public static bool operator <=(OutputLogPosition left, OutputLogPosition right) => left.CompareTo(right) <= 0;
    public static bool operator >=(OutputLogPosition left, OutputLogPosition right) => left.CompareTo(right) >= 0;
}

/// <summary>
/// Bounded, UI-independent log buffer for the Output panel.
/// Parses ANSI escape sequences, detects clickable URLs and file paths,
/// and supports exact multiline selection extraction including link text.
/// </summary>
public sealed class OutputLogBuffer
{
    public const int DefaultMaxLines = 10_000;

    private readonly List<OutputLogLine> _lines = [];
    private int _maxLines;

    public OutputLogBuffer(int maxLines = DefaultMaxLines)
    {
        _maxLines = Math.Max(1, maxLines);
    }

    public int MaxLines
    {
        get => _maxLines;
        set => _maxLines = Math.Max(1, value);
    }

    public int Count => _lines.Count;

    public OutputLogLine this[int index] => _lines[index];

    public IReadOnlyList<OutputLogLine> Lines => _lines;

    /// <summary>
    /// Parses and appends one or more lines (if <paramref name="message"/> contains newlines).
    /// Returns the number of oldest lines trimmed to enforce <see cref="MaxLines"/>.
    /// </summary>
    public int Append(
        string? message,
        bool isError = false,
        string? workingDirectory = null,
        DateTime? timestamp = null)
    {
        var text = message ?? string.Empty;
        var ts = (timestamp ?? DateTime.Now).ToString("HH:mm:ss");
        var prefix = $"[{ts}] ";

        // Split on \r\n, \n, or \r while preserving ANSI state across lines.
        var segments = AnsiTextParser.Parse(text);
        var currentText = new StringBuilder();
        var currentSpans = new List<OutputLogSpan>();
        var firstLine = true;

        void StartLine()
        {
            currentText.Clear();
            currentSpans.Clear();
            if (firstLine)
            {
                currentText.Append(prefix);
                currentSpans.Add(new OutputLogSpan(0, prefix.Length, IsTimestamp: true));
                firstLine = false;
            }
        }

        void FlushLine()
        {
            var lineText = currentText.ToString();
            var tsLen = lineText.StartsWith(prefix, StringComparison.Ordinal) ? prefix.Length : 0;
            _lines.Add(new OutputLogLine(lineText, tsLen, isError, currentSpans.ToArray()));
        }

        StartLine();

        foreach (var seg in segments)
        {
            var segText = seg.Text;
            var segPos = 0;
            while (segPos < segText.Length)
            {
                var nlIndex = segText.IndexOfAny(['\r', '\n'], segPos);
                var slice = nlIndex >= 0 ? segText[segPos..nlIndex] : segText[segPos..];

                if (slice.Length > 0)
                {
                    AppendStyledSlice(currentText, currentSpans, slice, seg, workingDirectory);
                }

                if (nlIndex < 0)
                {
                    break;
                }

                FlushLine();
                if (segText[nlIndex] == '\r' && nlIndex + 1 < segText.Length && segText[nlIndex + 1] == '\n')
                {
                    segPos = nlIndex + 2;
                }
                else
                {
                    segPos = nlIndex + 1;
                }

                StartLine();
            }
        }

        FlushLine();

        var trimmed = 0;
        if (_lines.Count > _maxLines)
        {
            trimmed = _lines.Count - _maxLines;
            _lines.RemoveRange(0, trimmed);
        }

        return trimmed;
    }

    private static void AppendStyledSlice(
        StringBuilder currentText,
        List<OutputLogSpan> currentSpans,
        string slice,
        AnsiTextSegment seg,
        string? workingDirectory)
    {
        var links = TerminalLinkDetector.Detect(slice, workingDirectory);
        if (links.Count == 0)
        {
            var start = currentText.Length;
            currentText.Append(slice);
            currentSpans.Add(new OutputLogSpan(
                start,
                slice.Length,
                seg.ForegroundHex,
                seg.Bold,
                seg.Underline));
            return;
        }

        var pos = 0;
        foreach (var link in links)
        {
            if (link.Start > pos)
            {
                var plain = slice[pos..link.Start];
                var plainStart = currentText.Length;
                currentText.Append(plain);
                currentSpans.Add(new OutputLogSpan(
                    plainStart,
                    plain.Length,
                    seg.ForegroundHex,
                    seg.Bold,
                    seg.Underline));
            }

            var linkText = slice.Substring(link.Start, link.Length);
            var linkStart = currentText.Length;
            currentText.Append(linkText);
            var shiftedLink = link with { Start = linkStart };
            currentSpans.Add(new OutputLogSpan(
                linkStart,
                linkText.Length,
                seg.ForegroundHex,
                seg.Bold,
                Underline: true,
                Link: shiftedLink));
            pos = link.Start + link.Length;
        }

        if (pos < slice.Length)
        {
            var tail = slice[pos..];
            var tailStart = currentText.Length;
            currentText.Append(tail);
            currentSpans.Add(new OutputLogSpan(
                tailStart,
                tail.Length,
                seg.ForegroundHex,
                seg.Bold,
                seg.Underline));
        }
    }

    public void Clear()
    {
        _lines.Clear();
    }

    public OutputLogPosition Clamp(OutputLogPosition position)
    {
        if (_lines.Count == 0)
        {
            return new OutputLogPosition(0, 0);
        }

        var line = Math.Clamp(position.Line, 0, _lines.Count - 1);
        var col = Math.Clamp(position.Column, 0, _lines[line].Length);
        return new OutputLogPosition(line, col);
    }

    public static (OutputLogPosition Start, OutputLogPosition End) Normalize(
        OutputLogPosition a,
        OutputLogPosition b)
    {
        return a <= b ? (a, b) : (b, a);
    }

    /// <summary>
    /// Extracts the exact plain text between <paramref name="anchor"/> and <paramref name="caret"/>
    /// (in either direction), preserving line breaks and including any link text.
    /// </summary>
    public string GetSelectedText(OutputLogPosition anchor, OutputLogPosition caret)
    {
        if (_lines.Count == 0)
        {
            return string.Empty;
        }

        var (start, end) = Normalize(Clamp(anchor), Clamp(caret));
        if (start == end)
        {
            return string.Empty;
        }

        if (start.Line == end.Line)
        {
            return _lines[start.Line].PlainText.Substring(start.Column, end.Column - start.Column);
        }

        var sb = new StringBuilder();
        sb.Append(_lines[start.Line].PlainText[start.Column..]);
        for (var i = start.Line + 1; i < end.Line; i++)
        {
            sb.Append('\n');
            sb.Append(_lines[i].PlainText);
        }

        sb.Append('\n');
        sb.Append(_lines[end.Line].PlainText[..end.Column]);
        return sb.ToString();
    }

    /// <summary>
    /// Returns the entire buffer contents joined with <c>\n</c>.
    /// </summary>
    public string GetAllText()
    {
        if (_lines.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        for (var i = 0; i < _lines.Count; i++)
        {
            if (i > 0)
            {
                sb.Append('\n');
            }

            sb.Append(_lines[i].PlainText);
        }

        return sb.ToString();
    }

    public OutputLogPosition GetEndPosition()
    {
        if (_lines.Count == 0)
        {
            return new OutputLogPosition(0, 0);
        }

        var lastLine = _lines.Count - 1;
        return new OutputLogPosition(lastLine, _lines[lastLine].Length);
    }
}
