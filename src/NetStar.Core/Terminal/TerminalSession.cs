using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace NetStar.Core.Terminal;

public sealed record TerminalOutputLine(string Text, bool IsError = false);

/// <summary>
/// Odstraňuje běžné ANSI escape sekvence (CSI / OSC) z textu.
/// </summary>
public static partial class TerminalAnsiStripper
{
    public static string Strip(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('\u001b'))
        {
            return text;
        }

        var withoutOsc = OscRegex().Replace(text, string.Empty);
        return CsiRegex().Replace(withoutOsc, string.Empty);
    }

    [GeneratedRegex(@"\x1B\][^\x07\x1B]*(?:\x07|\x1B\\)")]
    private static partial Regex OscRegex();

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]")]
    private static partial Regex CsiRegex();
}

/// <summary>
/// Spravuje plnohodnotnou interaktivní terminálovou relaci (nativní PTY na Linux/macOS,
/// fallback přes přesměrované proudy na Windows) napojenou na <see cref="TerminalScreenBuffer"/>.
/// </summary>
public sealed class TerminalSession : IDisposable
{
    private readonly object _sync = new();
    private PtyProcess? _pty;
    private Process? _fallbackProcess;
    private StreamWriter? _fallbackStdin;
    private Thread? _readerThread;
    private bool _disposed;

    public TerminalScreenBuffer Screen { get; } = new();

    public bool IsRunning
    {
        get
        {
            lock (_sync)
            {
                if (_pty is not null)
                {
                    return _pty.IsRunning;
                }

                return _fallbackProcess is { HasExited: false };
            }
        }
    }

    public string ShellPath { get; private set; } = string.Empty;
    public string WorkingDirectory { get; private set; } = string.Empty;

    public event EventHandler? ScreenChanged;
    public event EventHandler<string>? TitleChanged;
    public event EventHandler<string>? ClipboardWriteRequested;
    public event EventHandler<TerminalOutputLine>? OutputReceived;
    public event EventHandler<int?>? Exited;

    public TerminalSession()
    {
        Screen.TitleChanged += (_, title) => TitleChanged?.Invoke(this, title);
        Screen.ClipboardWriteRequested += (_, text) => ClipboardWriteRequested?.Invoke(this, text);
    }

    public void Start(string? workingDirectory = null, string? shellOverride = null, int rows = 24, int cols = 80)
    {
        PtyProcess? oldPty;
        Process? oldProc;
        StreamWriter? oldStdin;

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            (oldPty, oldProc, oldStdin) = DetachLocked();
        }

        ShutdownBackend(oldPty, oldProc, oldStdin);

        var cwd = ResolveWorkingDirectory(workingDirectory);
        var shell = string.IsNullOrWhiteSpace(shellOverride) ? ResolveDefaultShell() : shellOverride;

        Screen.Resize(rows, cols);
        Screen.Clear();

        if (PtyProcess.IsSupported)
        {
            StartPty(shell, cwd, rows, cols);
        }
        else
        {
            StartFallbackProcess(shell, cwd);
        }

        ScreenChanged?.Invoke(this, EventArgs.Empty);
    }

    private void StartPty(string shell, string cwd, int rows, int cols)
    {
        var pty = PtyProcess.Start(shell, cwd, rows, cols);

        lock (_sync)
        {
            if (_disposed)
            {
                pty.Dispose();
                return;
            }

            _pty = pty;
            ShellPath = shell;
            WorkingDirectory = cwd;
        }

        var thread = new Thread(() => RunPtyReaderLoop(pty))
        {
            IsBackground = true,
            Name = "NetStar.Terminal.PtyReader"
        };

        lock (_sync)
        {
            _readerThread = thread;
        }

        thread.Start();
    }

    private void RunPtyReaderLoop(PtyProcess pty)
    {
        var buffer = new byte[8192];
        var decoder = Encoding.UTF8.GetDecoder();
        var charBuffer = new char[8192];

        try
        {
            while (true)
            {
                var bytesRead = pty.Read(buffer);
                if (bytesRead <= 0)
                {
                    break;
                }

                var charsDecoded = decoder.GetChars(buffer, 0, bytesRead, charBuffer, 0, flush: false);
                if (charsDecoded > 0)
                {
                    var span = charBuffer.AsSpan(0, charsDecoded);
                    Screen.Write(span);
                    ScreenChanged?.Invoke(this, EventArgs.Empty);
                    OutputReceived?.Invoke(this, new TerminalOutputLine(new string(span)));
                }
            }
        }
        catch
        {
            // PTY bylo uzavřeno během ukončování relace.
        }

        var exitCode = pty.WaitForExit();
        var shouldNotify = false;
        lock (_sync)
        {
            if (ReferenceEquals(_pty, pty))
            {
                _pty = null;
                shouldNotify = true;
            }
        }

        pty.Dispose();
        if (shouldNotify)
        {
            Exited?.Invoke(this, exitCode);
        }
    }

    private void StartFallbackProcess(string shell, string cwd)
    {
        var psi = new ProcessStartInfo
        {
            FileName = shell,
            WorkingDirectory = cwd,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        var process = new Process
        {
            StartInfo = psi,
            EnableRaisingEvents = true
        };

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                Screen.Write(e.Data + "\r\n");
                ScreenChanged?.Invoke(this, EventArgs.Empty);
                OutputReceived?.Invoke(this, new TerminalOutputLine(e.Data, IsError: false));
            }
        };

        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                Screen.Write($"\u001b[31m{e.Data}\u001b[0m\r\n");
                ScreenChanged?.Invoke(this, EventArgs.Empty);
                OutputReceived?.Invoke(this, new TerminalOutputLine(e.Data, IsError: true));
            }
        };

        process.Exited += (_, _) =>
        {
            int? exitCode = null;
            try
            {
                exitCode = process.ExitCode;
            }
            catch
            {
            }

            lock (_sync)
            {
                if (ReferenceEquals(_fallbackProcess, process))
                {
                    _fallbackProcess = null;
                    _fallbackStdin = null;
                }
            }

            Exited?.Invoke(this, exitCode);
        };

        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException($"Failed to start shell '{shell}'.");
        }

        lock (_sync)
        {
            if (_disposed)
            {
                ShutdownBackend(null, process, process.StandardInput);
                return;
            }

            _fallbackProcess = process;
            _fallbackStdin = process.StandardInput;
            _fallbackStdin.AutoFlush = true;
            ShellPath = shell;
            WorkingDirectory = cwd;
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }

    public void SendBytes(ReadOnlySpan<byte> data)
    {
        PtyProcess? pty;
        StreamWriter? stdin;
        lock (_sync)
        {
            pty = _pty;
            stdin = _fallbackStdin;
        }

        if (pty is not null)
        {
            pty.Write(data);
            return;
        }

        if (stdin is not null)
        {
            try
            {
                var text = Encoding.UTF8.GetString(data);
                stdin.Write(text);
                stdin.Flush();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
            }
        }
    }

    public void SendText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        SendBytes(Encoding.UTF8.GetBytes(text));
    }

    public Task SendCommandAsync(string command, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SendText(command + "\r");
        return Task.CompletedTask;
    }

    public void Resize(int rows, int cols)
    {
        rows = Math.Max(2, rows);
        cols = Math.Max(10, cols);
        Screen.Resize(rows, cols);

        PtyProcess? pty;
        lock (_sync)
        {
            pty = _pty;
        }

        pty?.Resize(rows, cols);
        ScreenChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        Screen.Clear();
        ScreenChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Restart(string? workingDirectory = null, string? shellOverride = null, int? rows = null, int? cols = null)
    {
        Start(
            workingDirectory ?? WorkingDirectory,
            shellOverride,
            rows ?? Screen.Rows,
            cols ?? Screen.Cols);
    }

    public void Stop()
    {
        PtyProcess? pty;
        Process? proc;
        StreamWriter? stdin;
        lock (_sync)
        {
            (pty, proc, stdin) = DetachLocked();
        }

        ShutdownBackend(pty, proc, stdin);
    }

    public void Dispose()
    {
        PtyProcess? pty;
        Process? proc;
        StreamWriter? stdin;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            (pty, proc, stdin) = DetachLocked();
        }

        ShutdownBackend(pty, proc, stdin);
    }

    public static string ResolveDefaultShell()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            foreach (var candidate in new[] { "pwsh.exe", "powershell.exe", "cmd.exe" })
            {
                if (ExistsOnPath(candidate))
                {
                    return candidate;
                }
            }

            return Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe";
        }

        var envShell = Environment.GetEnvironmentVariable("SHELL");
        if (!string.IsNullOrWhiteSpace(envShell) && File.Exists(envShell))
        {
            return envShell;
        }

        foreach (var candidate in new[] { "/bin/bash", "/bin/zsh", "/bin/sh" })
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return "/bin/sh";
    }

    private (PtyProcess? Pty, Process? Proc, StreamWriter? Stdin) DetachLocked()
    {
        var pty = _pty;
        var proc = _fallbackProcess;
        var stdin = _fallbackStdin;
        _pty = null;
        _fallbackProcess = null;
        _fallbackStdin = null;
        _readerThread = null;
        return (pty, proc, stdin);
    }

    private static void ShutdownBackend(PtyProcess? pty, Process? proc, StreamWriter? stdin)
    {
        try
        {
            pty?.Dispose();
        }
        catch
        {
        }

        try
        {
            stdin?.Close();
        }
        catch
        {
        }

        if (proc is not null)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                }
            }
            catch
            {
            }
            finally
            {
                proc.Dispose();
            }
        }
    }

    private static string ResolveWorkingDirectory(string? preferred)
    {
        if (!string.IsNullOrWhiteSpace(preferred) && Directory.Exists(preferred))
        {
            return preferred;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home) && Directory.Exists(home))
        {
            return home;
        }

        return Environment.CurrentDirectory;
    }

    private static bool ExistsOnPath(string executable)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return false;
        }

        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var full = Path.Combine(dir, executable);
                if (File.Exists(full))
                {
                    return true;
                }
            }
            catch
            {
            }
        }

        return false;
    }
}
