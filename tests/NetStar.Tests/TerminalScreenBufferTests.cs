using NetStar.Core.Terminal;
using Xunit;

namespace NetStar.Tests;

public sealed class TerminalScreenBufferTests
{
    [Fact]
    public void Write_Parses16Color256ColorTrueColorAndAttributes()
    {
        var buffer = new TerminalScreenBuffer(rows: 5, cols: 40);
        buffer.Write("\u001b[1;32mHi\u001b[0m \u001b[38;5;196mR\u001b[0m \u001b[38;2;10;20;30;48;2;40;50;60;4mT\u001b[0m");

        var snap = buffer.CreateSnapshot();
        var row = snap.Lines[0].Cells;

        // "Hi" bold green (index 2)
        Assert.Equal('H', row[0].Char);
        Assert.Equal(TerminalColor.FromIndex(2), row[0].Foreground);
        Assert.True(row[0].Attributes.HasFlag(TerminalCellAttributes.Bold));

        // "R" 256-color index 196
        Assert.Equal('R', row[3].Char);
        Assert.Equal(TerminalColor.FromIndex(196), row[3].Foreground);
        Assert.Equal(TerminalCellAttributes.None, row[3].Attributes);

        // "T" TrueColor fg/bg + underline
        Assert.Equal('T', row[5].Char);
        Assert.Equal(TerminalColor.FromRgb(10, 20, 30), row[5].Foreground);
        Assert.Equal(TerminalColor.FromRgb(40, 50, 60), row[5].Background);
        Assert.True(row[5].Attributes.HasFlag(TerminalCellAttributes.Underline));
    }

    [Fact]
    public void Write_HandlesSplitEscapeSequencesAcrossChunks()
    {
        var buffer = new TerminalScreenBuffer(rows: 4, cols: 20);
        buffer.Write("\u001b[3");
        buffer.Write("1mERR\u001b[0m");

        var snap = buffer.CreateSnapshot();
        Assert.Equal('E', snap.Lines[0].Cells[0].Char);
        Assert.Equal(TerminalColor.FromIndex(1), snap.Lines[0].Cells[0].Foreground);
        Assert.Equal('R', snap.Lines[0].Cells[2].Char);
    }

    [Fact]
    public void Write_SupportsAlternateScreenAndRestoresPrimary()
    {
        var buffer = new TerminalScreenBuffer(rows: 4, cols: 20);
        buffer.Write("shell");
        Assert.False(buffer.IsAlternateScreen);

        buffer.Write("\u001b[?1049h\u001b[1;1Hvim");
        Assert.True(buffer.IsAlternateScreen);
        var alt = buffer.CreateSnapshot();
        Assert.True(alt.IsAlternateScreen);
        Assert.Equal('v', alt.Lines[0].Cells[0].Char);
        Assert.Equal('m', alt.Lines[0].Cells[2].Char);

        buffer.Write("\u001b[?1049l");
        Assert.False(buffer.IsAlternateScreen);
        var primary = buffer.CreateSnapshot();
        Assert.False(primary.IsAlternateScreen);
        Assert.Equal("shell", primary.GetLineText(0));
    }

    [Fact]
    public void Resize_ShrinkingHeightPreservesOverflowInScrollback()
    {
        var buffer = new TerminalScreenBuffer(rows: 5, cols: 20);
        buffer.Write("line1\r\nline2\r\nline3\r\nline4\r\nline5");

        buffer.Resize(rows: 3, cols: 20);

        Assert.Equal(2, buffer.ScrollbackCount);
        Assert.Equal("line3", buffer.GetTextRange(0, 0, 0, 19, scrollOffset: 0));
        Assert.Equal("line5", buffer.GetTextRange(2, 0, 2, 19, scrollOffset: 0));
        Assert.Equal("line1", buffer.GetTextRange(0, 0, 0, 19, scrollOffset: 2));
        Assert.Equal("line2", buffer.GetTextRange(1, 0, 1, 19, scrollOffset: 2));
    }

    [Fact]
    public void Write_ScrollsIntoScrollbackAndExtractsSelectionText()
    {
        var buffer = new TerminalScreenBuffer(rows: 3, cols: 20);
        buffer.Write("line1\r\nline2\r\nline3\r\nline4");

        Assert.Equal(1, buffer.ScrollbackCount);
        Assert.Equal("line2", buffer.GetTextRange(0, 0, 0, 19, scrollOffset: 0));
        Assert.Equal("line1", buffer.GetTextRange(0, 0, 0, 19, scrollOffset: 1));
    }

    [Fact]
    public void Write_ParsesOscWindowTitle()
    {
        var buffer = new TerminalScreenBuffer(rows: 3, cols: 20);
        string? title = null;
        buffer.TitleChanged += (_, t) => title = t;

        buffer.Write("\u001b]0;user@host:~/project\u0007");
        Assert.Equal("user@host:~/project", title);
    }

    [Fact]
    public void Write_TracksMouseReportingModesAndResetsThem()
    {
        var buffer = new TerminalScreenBuffer(rows: 5, cols: 20);
        Assert.False(buffer.MouseTrackingEnabled);
        Assert.False(buffer.MouseButtonMotionTrackingEnabled);
        Assert.False(buffer.MouseAnyMotionTrackingEnabled);
        Assert.False(buffer.SgrMouseMode);

        buffer.Write("\u001b[?1000;1006h");
        Assert.True(buffer.MouseTrackingEnabled);
        Assert.False(buffer.MouseButtonMotionTrackingEnabled);
        Assert.False(buffer.MouseAnyMotionTrackingEnabled);
        Assert.True(buffer.SgrMouseMode);

        buffer.Write("\u001b[?1002h");
        buffer.Write("\u001b[?1000l");
        Assert.True(buffer.MouseTrackingEnabled);
        Assert.True(buffer.MouseButtonMotionTrackingEnabled);
        Assert.False(buffer.MouseAnyMotionTrackingEnabled);

        buffer.Write("\u001b[?1002l\u001b[?1006l");
        Assert.False(buffer.MouseTrackingEnabled);
        Assert.False(buffer.MouseButtonMotionTrackingEnabled);
        Assert.False(buffer.SgrMouseMode);

        buffer.Write("\u001b[?1003h\u001b[?1006h");
        Assert.True(buffer.MouseTrackingEnabled);
        Assert.True(buffer.MouseButtonMotionTrackingEnabled);
        Assert.True(buffer.MouseAnyMotionTrackingEnabled);
        Assert.True(buffer.SgrMouseMode);

        buffer.Write("\u001bc");
        Assert.False(buffer.MouseTrackingEnabled);
        Assert.False(buffer.MouseButtonMotionTrackingEnabled);
        Assert.False(buffer.MouseAnyMotionTrackingEnabled);
        Assert.False(buffer.SgrMouseMode);
    }

    [Fact]
    public void Write_ParsesOsc52ClipboardWritesAndIgnoresQueries()
    {
        var buffer = new TerminalScreenBuffer(rows: 3, cols: 20);
        var received = new List<string>();
        buffer.ClipboardWriteRequested += (_, text) => received.Add(text);

        // BEL-terminated OSC 52 with UTF-8 text.
        var belPayload = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("ahoj světe"));
        buffer.Write($"\u001b]52;c;{belPayload}\u0007");
        Assert.Single(received);
        Assert.Equal("ahoj světe", received[0]);

        // ST-terminated OSC 52.
        var stPayload = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("second copy"));
        buffer.Write($"\u001b]52;c;{stPayload}\u001b\\");
        Assert.Equal(2, received.Count);
        Assert.Equal("second copy", received[1]);

        // Query ('?') and invalid base64 must be ignored.
        buffer.Write("\u001b]52;c;?\u0007");
        buffer.Write("\u001b]52;c;%%%not-base64%%%\u0007");
        Assert.Equal(2, received.Count);
    }
}

file static class TerminalSnapshotTestExtensions
{
    public static string GetLineText(this TerminalSnapshot snapshot, int row) =>
        new string(snapshot.Lines[row].Cells.Select(c => c.Char).ToArray()).TrimEnd();
}
