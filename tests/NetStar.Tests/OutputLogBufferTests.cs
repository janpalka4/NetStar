using NetStar.Core.Terminal;
using Xunit;

namespace NetStar.Tests;

public sealed class OutputLogBufferTests
{
    private static readonly DateTime FixedTime = new(2026, 12, 28, 14, 35, 9);

    [Fact]
    public void Append_AddsTimestampPrefixAndErrorFlag()
    {
        var buffer = new OutputLogBuffer();
        buffer.Append("Build failed", isError: true, timestamp: FixedTime);

        Assert.Equal(1, buffer.Count);
        var line = buffer[0];
        Assert.True(line.IsError);
        Assert.Equal("[14:35:09] Build failed", line.PlainText);
        Assert.Equal(11, line.TimestampLength);
        Assert.True(line.Spans[0].IsTimestamp);
    }

    [Fact]
    public void Append_ParsesAnsiStylesAndPreservesAcrossNewlines()
    {
        var buffer = new OutputLogBuffer();
        buffer.Append("\x1b[32;1mLine one\nLine two\x1b[0m plain", timestamp: FixedTime);

        Assert.Equal(2, buffer.Count);
        Assert.Equal("[14:35:09] Line one", buffer[0].PlainText);
        Assert.Equal("Line two plain", buffer[1].PlainText);

        var line0Styled = Assert.Single(buffer[0].Spans, s => !s.IsTimestamp);
        Assert.True(line0Styled.Bold);
        Assert.NotNull(line0Styled.ForegroundHex);

        var line1Styled = buffer[1].Spans[0];
        Assert.True(line1Styled.Bold);
        Assert.NotNull(line1Styled.ForegroundHex);

        var line1Plain = buffer[1].Spans[1];
        Assert.False(line1Plain.Bold);
        Assert.Null(line1Plain.ForegroundHex);
    }

    [Fact]
    public void Append_DetectsLinksAndShiftsOffsetsPastTimestamp()
    {
        var buffer = new OutputLogBuffer();
        buffer.Append("Open https://example.com/docs and /tmp/App.cs:12:4", timestamp: FixedTime);

        var line = buffer[0];
        var urlPos = line.PlainText.IndexOf("https://example.com/docs", StringComparison.Ordinal);
        var filePos = line.PlainText.IndexOf("/tmp/App.cs:12:4", StringComparison.Ordinal);

        var urlLink = line.GetLinkAt(urlPos);
        Assert.NotNull(urlLink);
        Assert.Equal(TerminalLinkKind.Url, urlLink!.Kind);
        Assert.Equal("https://example.com/docs", urlLink.Target);
        Assert.Equal(urlPos, urlLink.Start);

        var fileLink = line.GetLinkAt(filePos + 3);
        Assert.NotNull(fileLink);
        Assert.Equal(TerminalLinkKind.File, fileLink!.Kind);
        Assert.Equal("/tmp/App.cs", fileLink.Target);
        Assert.Equal(12, fileLink.Line);
        Assert.Equal(4, fileLink.Column);
        Assert.Equal(filePos, fileLink.Start);
    }

    [Fact]
    public void GetSelectedText_ExtractsSingleAndMultilineIncludingLinks()
    {
        var buffer = new OutputLogBuffer();
        buffer.Append("First https://example.com", timestamp: FixedTime);
        buffer.Append("Second /tmp/Program.cs:5:2", timestamp: FixedTime);
        buffer.Append("Third line", timestamp: FixedTime);

        // Single-line selection including link text
        var single = buffer.GetSelectedText(new OutputLogPosition(0, 11), new OutputLogPosition(0, buffer[0].Length));
        Assert.Equal("First https://example.com", single);

        // Multiline selection spanning all three lines (reversed anchor/caret)
        var multi = buffer.GetSelectedText(new OutputLogPosition(2, 16), new OutputLogPosition(0, 17));
        Assert.Equal(
            "https://example.com\n[14:35:09] Second /tmp/Program.cs:5:2\n[14:35:09] Third",
            multi);
    }

    [Fact]
    public void GetAllText_JoinsLinesWithNewlinesAndClearResets()
    {
        var buffer = new OutputLogBuffer();
        buffer.Append("Alpha", timestamp: FixedTime);
        buffer.Append("Beta", timestamp: FixedTime);

        Assert.Equal("[14:35:09] Alpha\n[14:35:09] Beta", buffer.GetAllText());

        buffer.Clear();
        Assert.Equal(0, buffer.Count);
        Assert.Equal(string.Empty, buffer.GetAllText());
        Assert.Equal(new OutputLogPosition(0, 0), buffer.GetEndPosition());
    }

    [Fact]
    public void Append_EnforcesMaxLinesCapAndReturnsTrimCount()
    {
        var buffer = new OutputLogBuffer(maxLines: 3);
        Assert.Equal(0, buffer.Append("L1", timestamp: FixedTime));
        Assert.Equal(0, buffer.Append("L2", timestamp: FixedTime));
        Assert.Equal(0, buffer.Append("L3", timestamp: FixedTime));
        Assert.Equal(2, buffer.Append("L4\nL5", timestamp: FixedTime));

        Assert.Equal(3, buffer.Count);
        Assert.Equal("[14:35:09] L3", buffer[0].PlainText);
        Assert.Equal("[14:35:09] L4", buffer[1].PlainText);
        Assert.Equal("L5", buffer[2].PlainText);
    }
}
