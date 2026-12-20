using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using NetStar.Plugin.CSharp.Debug.Dap;
using Xunit;

namespace NetStar.Tests;

public sealed class DapTransportTests
{
    [Fact]
    public async Task SendRequestAsync_CorrelatesResponseAndDispatchesEvents()
    {
        using var clientToServer = new AnonymousPipeServerStream(PipeDirection.Out);
        using var serverRead = new AnonymousPipeClientStream(PipeDirection.In, clientToServer.ClientSafePipeHandle);
        using var serverToClient = new AnonymousPipeServerStream(PipeDirection.Out);
        using var clientRead = new AnonymousPipeClientStream(PipeDirection.In, serverToClient.ClientSafePipeHandle);

        await using var transport = new DapTransport(clientRead, clientToServer);
        var stoppedEvent = new TaskCompletionSource<DapEvent>();
        transport.EventReceived += (_, e) =>
        {
            if (e.EventName == "stopped")
            {
                stoppedEvent.TrySetResult(e);
            }
        };
        transport.Start();

        var requestTask = transport.SendRequestAsync("threads");

        // Read outgoing request frame from pipe
        var requestJson = await ReadFrameAsync(serverRead);
        using var reqDoc = JsonDocument.Parse(requestJson);
        var seq = reqDoc.RootElement.GetProperty("seq").GetInt32();
        Assert.Equal("threads", reqDoc.RootElement.GetProperty("command").GetString());

        // Send an event first, split across small chunks, then the response
        await WriteFrameChunkedAsync(serverToClient, """{"seq":1,"type":"event","event":"stopped","body":{"reason":"breakpoint","threadId":7}}""", chunkSize: 5);
        await WriteFrameChunkedAsync(serverToClient, $$"""{"seq":2,"type":"response","request_seq":{{seq}},"success":true,"command":"threads","body":{"threads":[{"id":7,"name":"Main"}] } }""", chunkSize: 7);

        var response = await requestTask.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(response.GetProperty("success").GetBoolean());
        Assert.Equal("Main", response.GetProperty("body").GetProperty("threads")[0].GetProperty("name").GetString());

        var evt = await stoppedEvent.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(7, evt.Body!.Value.GetProperty("threadId").GetInt32());
    }

    [Fact]
    public async Task SendRequestAsync_FailureResponse_ThrowsDapProtocolException()
    {
        using var clientToServer = new AnonymousPipeServerStream(PipeDirection.Out);
        using var serverRead = new AnonymousPipeClientStream(PipeDirection.In, clientToServer.ClientSafePipeHandle);
        using var serverToClient = new AnonymousPipeServerStream(PipeDirection.Out);
        using var clientRead = new AnonymousPipeClientStream(PipeDirection.In, serverToClient.ClientSafePipeHandle);

        await using var transport = new DapTransport(clientRead, clientToServer);
        transport.Start();

        var requestTask = transport.SendRequestAsync("evaluate", new { expression = "bad" });

        var requestJson = await ReadFrameAsync(serverRead);
        using var reqDoc = JsonDocument.Parse(requestJson);
        var seq = reqDoc.RootElement.GetProperty("seq").GetInt32();

        await WriteFrameChunkedAsync(serverToClient, $$"""{"seq":1,"type":"response","request_seq":{{seq}},"success":false,"command":"evaluate","message":"Syntax error"}""", chunkSize: 16);

        var ex = await Assert.ThrowsAsync<DapProtocolException>(() => requestTask.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal("evaluate", ex.Command);
        Assert.Contains("Syntax error", ex.Message);
    }

    private static async Task<string> ReadFrameAsync(Stream stream)
    {
        var header = new StringBuilder();
        var buf = new byte[1];
        while (true)
        {
            var n = await stream.ReadAsync(buf);
            if (n == 0)
            {
                throw new EndOfStreamException();
            }

            header.Append((char)buf[0]);
            if (header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                break;
            }
        }

        var line = header.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries)[0];
        var length = int.Parse(line["Content-Length:".Length..].Trim());
        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload);
        return Encoding.UTF8.GetString(payload);
    }

    private static async Task WriteFrameChunkedAsync(Stream stream, string json, int chunkSize)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
        var combined = new byte[header.Length + body.Length];
        Buffer.BlockCopy(header, 0, combined, 0, header.Length);
        Buffer.BlockCopy(body, 0, combined, header.Length, body.Length);

        for (var i = 0; i < combined.Length; i += chunkSize)
        {
            var count = Math.Min(chunkSize, combined.Length - i);
            await stream.WriteAsync(combined.AsMemory(i, count));
            await stream.FlushAsync();
        }
    }
}
