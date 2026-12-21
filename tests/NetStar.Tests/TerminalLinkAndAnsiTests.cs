using NetStar.Core.Terminal;
using Xunit;

namespace NetStar.Tests;

public sealed class TerminalLinkAndAnsiTests
{
    [Fact]
    public void Detect_FindsFileUriWithLineAndColumn()
    {
        var text = "See file:///home/user/App/Program.cs#L42C7 for details.";
        var links = TerminalLinkDetector.Detect(text);

        var link = Assert.Single(links);
        Assert.Equal(TerminalLinkKind.File, link.Kind);
        Assert.Equal("/home/user/App/Program.cs", link.Target);
        Assert.Equal(42, link.Line);
        Assert.Equal(7, link.Column);
    }

    [Fact]
    public void Detect_FindsHttpUrlAndStripsTrailingPunctuation()
    {
        var text = "Open https://localhost:5001/swagger (ready).";
        var links = TerminalLinkDetector.Detect(text);

        var link = Assert.Single(links);
        Assert.Equal(TerminalLinkKind.Url, link.Kind);
        Assert.Equal("https://localhost:5001/swagger", link.Target);
    }

    [Fact]
    public void Detect_FindsAbsolutePathWithLineAndColumn()
    {
        var text = "/tmp/demo/Main.cs:18:4: warning CS0168";
        var links = TerminalLinkDetector.Detect(text);

        var link = Assert.Single(links);
        Assert.Equal(TerminalLinkKind.File, link.Kind);
        Assert.Equal("/tmp/demo/Main.cs", link.Target);
        Assert.Equal(18, link.Line);
        Assert.Equal(4, link.Column);
    }

    [Fact]
    public void AnsiTextParser_ParsesColorsBoldAndReset()
    {
        var segments = AnsiTextParser.Parse("\x1b[32;1mOK\x1b[0m plain \x1b[38;2;255;0;128mpink\x1b[0m");

        Assert.Equal(3, segments.Count);
        Assert.Equal("OK", segments[0].Text);
        Assert.True(segments[0].Bold);
        Assert.NotNull(segments[0].ForegroundHex);

        Assert.Equal(" plain ", segments[1].Text);
        Assert.Null(segments[1].ForegroundHex);
        Assert.False(segments[1].Bold);

        Assert.Equal("pink", segments[2].Text);
        Assert.Equal("#FF0080", segments[2].ForegroundHex);
    }
}
