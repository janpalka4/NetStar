using NetStar.Core.Terminal;
using Xunit;

namespace NetStar.Tests;

public sealed class TerminalSessionTests
{
    [Fact]
    public void ResolveDefaultShell_ReturnsNonEmptyShell()
    {
        var shell = TerminalSession.ResolveDefaultShell();
        Assert.False(string.IsNullOrWhiteSpace(shell));
    }

    [Fact]
    public void TerminalAnsiStripper_RemovesColorAndOscSequences()
    {
        const string raw = "\u001b[32mBuild succeeded.\u001b[0m \u001b]0;Window Title\u0007Done";
        var cleaned = TerminalAnsiStripper.Strip(raw);
        Assert.Equal("Build succeeded. Done", cleaned);
    }

    [Fact]
    public async Task StartSendCommandAndStop_ExecutesEchoAndStopsCleanly()
    {
        using var session = new TerminalSession();
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        session.OutputReceived += (_, line) =>
        {
            if (line.Text.Contains("NETSTAR_TERM_OK", StringComparison.Ordinal))
            {
                tcs.TrySetResult(line.Text);
            }
        };

        session.Start(Path.GetTempPath());
        Assert.True(session.IsRunning);

        await session.SendCommandAsync("echo NETSTAR_TERM_OK");
        var received = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("NETSTAR_TERM_OK", received);

        session.Stop();
        Assert.False(session.IsRunning);
    }

    [Fact]
    public void Restart_ReplacesSessionInTargetDirectory()
    {
        using var session = new TerminalSession();
        var tempDir = Path.GetTempPath();

        session.Start(tempDir);
        Assert.True(session.IsRunning);

        session.Restart(tempDir);
        Assert.True(session.IsRunning);

        session.Stop();
        Assert.False(session.IsRunning);
    }
}
