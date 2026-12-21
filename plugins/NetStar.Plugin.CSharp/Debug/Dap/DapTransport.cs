using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace NetStar.Plugin.CSharp.Debug.Dap;

/// <summary>
/// Asynchronous Debug Adapter Protocol (DAP) transport using <c>Content-Length</c> framed
/// JSON-RPC messages over arbitrary input/output streams.
/// </summary>
public sealed class DapTransport : IAsyncDisposable
{
    private const string ContentLengthHeader = "Content-Length:";

    private readonly Stream _input;
    private readonly Stream _output;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly CancellationTokenSource _disposeCts = new();

    private int _nextSeq;
    private Task? _readLoopTask;
    private bool _disposed;

    public event EventHandler<DapEvent>? EventReceived;
    public event EventHandler<Exception?>? Closed;

    public DapTransport(Stream input, Stream output)
    {
        _input = input ?? throw new ArgumentNullException(nameof(input));
        _output = output ?? throw new ArgumentNullException(nameof(output));
    }

    public void Start()
    {
        if (_readLoopTask is not null)
        {
            return;
        }

        _readLoopTask = Task.Run(() => ReadLoopAsync(_disposeCts.Token));
    }

    public async Task<JsonElement> SendRequestAsync(
        string command,
        object? arguments = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var seq = Interlocked.Increment(ref _nextSeq);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[seq] = tcs;

        using var reg = cancellationToken.Register(() =>
        {
            if (_pending.TryRemove(seq, out var removed))
            {
                removed.TrySetCanceled(cancellationToken);
            }
        });

        try
        {
            var payload = new Dictionary<string, object?>
            {
                ["seq"] = seq,
                ["type"] = "request",
                ["command"] = command
            };

            if (arguments is not null)
            {
                payload["arguments"] = arguments;
            }

            var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(payload, DapJson.Options);
            await WriteFrameAsync(jsonBytes, cancellationToken).ConfigureAwait(false);
            return await tcs.Task.ConfigureAwait(false);
        }
        catch
        {
            _pending.TryRemove(seq, out _);
            throw;
        }
    }

    public async Task<T?> SendRequestAsync<T>(
        string command,
        object? arguments = null,
        CancellationToken cancellationToken = default)
    {
        var response = await SendRequestAsync(command, arguments, cancellationToken).ConfigureAwait(false);
        if (response.TryGetProperty("body", out var body) && body.ValueKind != JsonValueKind.Null)
        {
            return body.Deserialize<T>(DapJson.Options);
        }

        return default;
    }

    private async Task WriteFrameAsync(byte[] body, CancellationToken cancellationToken)
    {
        var header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _output.WriteAsync(header, cancellationToken).ConfigureAwait(false);
            await _output.WriteAsync(body, cancellationToken).ConfigureAwait(false);
            await _output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync(CancellationToken cancellationToken)
    {
        Exception? failure = null;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var contentLength = await ReadContentLengthAsync(cancellationToken).ConfigureAwait(false);
                if (contentLength is null)
                {
                    break;
                }

                var payload = new byte[contentLength.Value];
                await ReadExactAsync(_input, payload, cancellationToken).ConfigureAwait(false);

                using var doc = JsonDocument.Parse(payload);
                HandleMessage(doc.RootElement.Clone());
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            FailAllPending(failure ?? new IOException("DAP stream closed."));
            Closed?.Invoke(this, failure);
        }
    }

    private void HandleMessage(JsonElement root)
    {
        if (!root.TryGetProperty("type", out var typeProp))
        {
            return;
        }

        var messageType = typeProp.GetString();
        if (string.Equals(messageType, "response", StringComparison.Ordinal))
        {
            if (!root.TryGetProperty("request_seq", out var seqProp))
            {
                return;
            }

            var reqSeq = seqProp.GetInt32();
            if (!_pending.TryRemove(reqSeq, out var tcs))
            {
                return;
            }

            var success = !root.TryGetProperty("success", out var successProp) || successProp.GetBoolean();
            if (success)
            {
                tcs.TrySetResult(root);
            }
            else
            {
                var cmd = root.TryGetProperty("command", out var cmdProp) ? cmdProp.GetString() ?? "unknown" : "unknown";
                var msg = root.TryGetProperty("message", out var msgProp) ? msgProp.GetString() ?? "Request failed." : "Request failed.";
                tcs.TrySetException(new DapProtocolException(cmd, msg));
            }
        }
        else if (string.Equals(messageType, "event", StringComparison.Ordinal))
        {
            if (!root.TryGetProperty("event", out var eventProp))
            {
                return;
            }

            var name = eventProp.GetString() ?? string.Empty;
            JsonElement? body = root.TryGetProperty("body", out var bodyProp) ? bodyProp : null;
            EventReceived?.Invoke(this, new DapEvent(name, body));
        }
    }

    private async Task<int?> ReadContentLengthAsync(CancellationToken cancellationToken)
    {
        int? contentLength = null;
        var headerLine = new List<byte>(64);
        var single = new byte[1];

        while (true)
        {
            var read = await _input.ReadAsync(single, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return null;
            }

            var b = single[0];
            if (b == '\n')
            {
                if (headerLine.Count > 0 && headerLine[^1] == '\r')
                {
                    headerLine.RemoveAt(headerLine.Count - 1);
                }

                if (headerLine.Count == 0)
                {
                    return contentLength;
                }

                var line = Encoding.ASCII.GetString(headerLine.ToArray());
                headerLine.Clear();

                if (line.StartsWith(ContentLengthHeader, StringComparison.OrdinalIgnoreCase))
                {
                    var valuePart = line[ContentLengthHeader.Length..].Trim();
                    if (int.TryParse(valuePart, out var parsed) && parsed >= 0)
                    {
                        contentLength = parsed;
                    }
                }
            }
            else
            {
                headerLine.Add(b);
            }
        }
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException("Unexpected end of DAP stream.");
            }

            offset += read;
        }
    }

    private void FailAllPending(Exception ex)
    {
        foreach (var key in _pending.Keys.ToList())
        {
            if (_pending.TryRemove(key, out var tcs))
            {
                tcs.TrySetException(ex);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _disposeCts.CancelAsync().ConfigureAwait(false);

        if (_readLoopTask is not null)
        {
            try
            {
                await _readLoopTask.ConfigureAwait(false);
            }
            catch
            {
            }
        }

        FailAllPending(new ObjectDisposedException(nameof(DapTransport)));
        _writeLock.Dispose();
        _disposeCts.Dispose();
    }
}
