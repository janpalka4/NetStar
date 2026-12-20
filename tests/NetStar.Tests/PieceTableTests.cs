using System.Text;
using NetStar.Core.Editor;
using Xunit;

namespace NetStar.Tests;

public sealed class PieceTableTests
{
    [Fact]
    public void EmptyBuffer_HasOneEmptyLine()
    {
        var table = new PieceTable();

        Assert.Equal(0, table.Length);
        Assert.Equal(1, table.LineCount);
        Assert.Equal(string.Empty, table.GetText());
        Assert.Equal(string.Empty, table.GetLine(0));
    }

    [Fact]
    public void InsertDeleteReplace_ProduceExpectedText()
    {
        var table = new PieceTable("Hello World");

        table.Insert(5, ", NetStar");
        Assert.Equal("Hello, NetStar World", table.GetText());

        var removed = table.Delete(5, 9);
        Assert.Equal(", NetStar", removed);
        Assert.Equal("Hello World", table.GetText());

        var replaced = table.Replace(6, 5, "IDE");
        Assert.Equal("World", replaced);
        Assert.Equal("Hello IDE", table.GetText());
    }

    [Fact]
    public void HandlesLfCrLfAndCrLineEndings()
    {
        var table = new PieceTable("one\ntwo\r\nthree\rfour");

        Assert.Equal(4, table.LineCount);
        Assert.Equal("one", table.GetLine(0));
        Assert.Equal("two", table.GetLine(1));
        Assert.Equal("three", table.GetLine(2));
        Assert.Equal("four", table.GetLine(3));
    }

    [Fact]
    public void PositionAndOffset_RoundTripAccurately()
    {
        var table = new PieceTable("alpha\nbeta\ngamma");

        var offset = table.GetOffset(2, 3);
        Assert.Equal(14, offset);

        var (line, col) = table.GetPosition(offset);
        Assert.Equal(2, line);
        Assert.Equal(3, col);

        Assert.Equal(0, table.GetLineFromOffset(0));
        Assert.Equal(1, table.GetLineFromOffset(6));
        Assert.Equal(2, table.GetLineFromOffset(11));
    }

    [Fact]
    public void LargeFile_SupportsFastLineAccessAndEdits()
    {
        const int totalLines = 50_000;
        var sb = new StringBuilder(totalLines * 18);
        for (var i = 0; i < totalLines; i++)
        {
            sb.Append("line ").Append(i).Append(" content\n");
        }

        var table = new PieceTable(sb.ToString());
        Assert.Equal(totalLines + 1, table.LineCount);
        Assert.Equal("line 25000 content", table.GetLine(25_000));

        var insertOffset = table.GetLineStartOffset(25_000);
        table.Insert(insertOffset, "// inserted\n");

        Assert.Equal(totalLines + 2, table.LineCount);
        Assert.Equal("// inserted", table.GetLine(25_000));
        Assert.Equal("line 25000 content", table.GetLine(25_001));
    }
}
