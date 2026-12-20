using System.Diagnostics;
using System.Runtime.InteropServices;

namespace NetStar.Core.Terminal;

/// <summary>
/// Pseudoterminál (PTY) pro Linux a macOS běžící přes izolovaný <c>python3</c> <c>pty.openpty()</c> helper.
/// Vyhýbá se nebezpečnému <c>fork()</c> uvnitř vícevláknového CoreCLR runtime a přitom poskytuje
/// plnohodnotný controlling PTY (barvy, <c>isatty</c>, <c>Ctrl+C</c>, <c>Tab</c>, šipky, živý <c>TIOCSWINSZ</c> resize i TUI programy).
/// </summary>
public sealed class PtyProcess : IDisposable
{
    private const byte FrameData = 0x00;
    private const byte FrameResize = 0x01;

    private const string PtyBridgeScript = """
        import fcntl, os, pty, select, signal, struct, sys, termios

        shell = sys.argv[1]
        cwd = sys.argv[2]
        rows = max(2, int(sys.argv[3]))
        cols = max(10, int(sys.argv[4]))

        master_fd, slave_fd = pty.openpty()
        fcntl.ioctl(slave_fd, termios.TIOCSWINSZ, struct.pack("HHHH", rows, cols, 0, 0))

        pid = os.fork()
        if pid == 0:
            os.close(master_fd)
            os.setsid()
            fcntl.ioctl(slave_fd, termios.TIOCSCTTY, 0)
            os.dup2(slave_fd, 0)
            os.dup2(slave_fd, 1)
            os.dup2(slave_fd, 2)
            if slave_fd > 2:
                os.close(slave_fd)
            if cwd and os.path.isdir(cwd):
                os.chdir(cwd)
            env = os.environ.copy()
            env["TERM"] = "xterm-256color"
            env["COLORTERM"] = "truecolor"
            os.execvpe(shell, [shell], env)
            os._exit(127)

        os.close(slave_fd)
        stdin_fd = sys.stdin.fileno()
        stdout_fd = sys.stdout.fileno()
        pending = bytearray()

        def read_exact_from_buf():
            while pending:
                tag = pending[0]
                if tag == 0:
                    if len(pending) < 3:
                        break
                    length = (pending[1] << 8) | pending[2]
                    if len(pending) < 3 + length:
                        break
                    chunk = bytes(pending[3:3 + length])
                    del pending[:3 + length]
                    if chunk:
                        os.write(master_fd, chunk)
                elif tag == 1:
                    if len(pending) < 5:
                        break
                    r = max(2, (pending[1] << 8) | pending[2])
                    c = max(10, (pending[3] << 8) | pending[4])
                    del pending[:5]
                    try:
                        fcntl.ioctl(master_fd, termios.TIOCSWINSZ, struct.pack("HHHH", r, c, 0, 0))
                    except OSError:
                        pass
                else:
                    del pending[:1]

        try:
            fds = [master_fd, stdin_fd]
            while True:
                rlist, _, _ = select.select(fds, [], [])
                if master_fd in rlist:
                    try:
                        data = os.read(master_fd, 8192)
                    except OSError:
                        break
                    if not data:
                        break
                    os.write(stdout_fd, data)
                if stdin_fd in rlist:
                    try:
                        inp = os.read(stdin_fd, 8192)
                    except OSError:
                        break
                    if not inp:
                        break
                    pending.extend(inp)
                    read_exact_from_buf()
        finally:
            try:
                os.killpg(pid, signal.SIGHUP)
            except OSError:
                pass
            try:
                os.killpg(pid, signal.SIGKILL)
            except OSError:
                pass
            try:
                _, status = os.waitpid(pid, 0)
                code = os.waitstatus_to_exitcode(status) if hasattr(os, "waitstatus_to_exitcode") else (status >> 8)
            except OSError:
                code = 0
            os.close(master_fd)
            sys.exit(code)
        """;

    private static readonly Lazy<string?> CachedPythonPath = new(FindPython3);

    private readonly object _writeSync = new();
    private readonly Process _process;
    private readonly Stream _stdin;
    private readonly Stream _stdout;
    private bool _disposed;

    public static bool IsSupported =>
        (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ||
         RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) &&
        CachedPythonPath.Value is not null;

    public bool IsRunning
    {
        get
        {
            try
            {
                return !_disposed && !_process.HasExited;
            }
            catch
            {
                return false;
            }
        }
    }

    public static PtyProcess Start(
        string shellPath,
        string workingDirectory,
        int rows,
        int cols,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var python = CachedPythonPath.Value;
        if (python is null)
        {
            throw new PlatformNotSupportedException("PTY helper requires python3 on Linux/macOS.");
        }

        var psi = new ProcessStartInfo
        {
            FileName = python,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Directory.Exists(workingDirectory) ? workingDirectory : Environment.CurrentDirectory
        };
        psi.ArgumentList.Add("-u");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(PtyBridgeScript);
        psi.ArgumentList.Add(shellPath);
        psi.ArgumentList.Add(workingDirectory);
        psi.ArgumentList.Add(Math.Clamp(rows, 2, 1000).ToString());
        psi.ArgumentList.Add(Math.Clamp(cols, 10, 1000).ToString());

        if (environment is not null)
        {
            foreach (var (k, v) in environment)
            {
                psi.Environment[k] = v;
            }
        }

        var process = new Process { StartInfo = psi };
        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException("Failed to start PTY helper process.");
        }

        return new PtyProcess(process);
    }

    private PtyProcess(Process process)
    {
        _process = process;
        _stdin = process.StandardInput.BaseStream;
        _stdout = process.StandardOutput.BaseStream;
    }

    public int Read(byte[] buffer)
    {
        try
        {
            return _stdout.Read(buffer, 0, buffer.Length);
        }
        catch
        {
            return 0;
        }
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return;
        }

        lock (_writeSync)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                var offset = 0;
                while (offset < data.Length)
                {
                    var chunkLen = Math.Min(32768, data.Length - offset);
                    var frame = new byte[3 + chunkLen];
                    frame[0] = FrameData;
                    frame[1] = (byte)(chunkLen >> 8);
                    frame[2] = (byte)(chunkLen & 0xFF);
                    data.Slice(offset, chunkLen).CopyTo(frame.AsSpan(3));
                    _stdin.Write(frame, 0, frame.Length);
                    offset += chunkLen;
                }

                _stdin.Flush();
            }
            catch
            {
            }
        }
    }

    public void Resize(int rows, int cols)
    {
        var r = Math.Clamp(rows, 2, 1000);
        var c = Math.Clamp(cols, 10, 1000);

        lock (_writeSync)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                Span<byte> frame =
                [
                    FrameResize,
                    (byte)(r >> 8),
                    (byte)(r & 0xFF),
                    (byte)(c >> 8),
                    (byte)(c & 0xFF)
                ];
                _stdin.Write(frame);
                _stdin.Flush();
            }
            catch
            {
            }
        }
    }

    public int? WaitForExit()
    {
        try
        {
            _process.WaitForExit();
            return _process.ExitCode;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        lock (_writeSync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        try
        {
            _stdin.Close();
        }
        catch
        {
        }

        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
        }
        finally
        {
            _process.Dispose();
        }
    }

    private static string? FindPython3()
    {
        foreach (var candidate in new[] { "/usr/bin/python3", "/usr/local/bin/python3", "/opt/homebrew/bin/python3" })
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var full = Path.Combine(dir, "python3");
                if (File.Exists(full))
                {
                    return full;
                }
            }
            catch
            {
            }
        }

        return null;
    }
}
