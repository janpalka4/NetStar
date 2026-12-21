using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace NetStar.Core.Sql;

public interface ISecretStore
{
    bool IsSupported => true;
    Task<string?> GetSecretAsync(string key, CancellationToken cancellationToken = default);
    Task<bool> SetSecretAsync(string key, string secret, CancellationToken cancellationToken = default);
    Task DeleteSecretAsync(string key, CancellationToken cancellationToken = default);
}

/// <summary>
/// Cross-platform OS keystore integration for storing SQL connection passwords securely
/// outside <c>.ns/sql-connections.json</c>.
/// Uses <c>/usr/bin/secret-tool</c> (libsecret / Secret Service) on Linux and
/// <c>/usr/bin/security -i</c> (Keychain, via stdin) on macOS.
/// Windows is not currently supported; callers must not fall back to storing plaintext passwords on disk.
/// </summary>
public sealed class OsSecretStore : ISecretStore
{
    private const string ServiceName = "NetStar.IDE.Sql";
    private const string MacOsBase64Prefix = "netstar-b64:";
    private const string LinuxSecretToolPath = "/usr/bin/secret-tool";
    private const string MacOsSecurityPath = "/usr/bin/security";
    private const int MaxKeyLength = 256;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Action<string>? _diagnosticLogger;

    public OsSecretStore(Action<string>? diagnosticLogger = null)
    {
        _diagnosticLogger = diagnosticLogger;
    }

    public bool IsSupported =>
        (OperatingSystem.IsLinux() && File.Exists(LinuxSecretToolPath)) ||
        (OperatingSystem.IsMacOS() && File.Exists(MacOsSecurityPath));

    public async Task<string?> GetSecretAsync(string key, CancellationToken cancellationToken = default)
    {
        ValidateKey(key);

        if (OperatingSystem.IsLinux())
        {
            var result = await RunCaptureAsync(
                LinuxSecretToolPath,
                ["lookup", "service", ServiceName, "account", key],
                stdin: null,
                suppressStdErrLogging: false,
                cancellationToken).ConfigureAwait(false);
            return result is { ExitCode: 0 } ? StripSingleTrailingNewline(result.StdOut) : null;
        }

        if (OperatingSystem.IsMacOS())
        {
            var result = await RunCaptureAsync(
                MacOsSecurityPath,
                ["find-generic-password", "-s", ServiceName, "-a", key, "-w"],
                stdin: null,
                suppressStdErrLogging: false,
                cancellationToken).ConfigureAwait(false);
            if (result is not { ExitCode: 0 })
            {
                return null;
            }

            var raw = StripSingleTrailingNewline(result.StdOut);
            return raw is null ? null : DecodeMacOsSecret(raw);
        }

        return null;
    }

    public async Task<bool> SetSecretAsync(string key, string secret, CancellationToken cancellationToken = default)
    {
        ValidateKey(key);
        ArgumentException.ThrowIfNullOrEmpty(secret);

        if (OperatingSystem.IsLinux())
        {
            var result = await RunCaptureAsync(
                LinuxSecretToolPath,
                ["store", "--label", $"NetStar SQL ({key})", "service", ServiceName, "account", key],
                stdin: secret,
                suppressStdErrLogging: true,
                cancellationToken).ConfigureAwait(false);
            return result is { ExitCode: 0 };
        }

        if (OperatingSystem.IsMacOS())
        {
            // Pass credentials via `security -i` stdin with `-X <hex>` so the secret never appears
            // in process arguments (ps aux) and contains only [0-9A-F] for the interactive parser.
            // `security -i` often returns ExitCode 0 on EOF even after command errors, so stderr must be empty.
            var command = BuildMacOsAddCommand(ServiceName, key, secret);
            var result = await RunCaptureAsync(
                MacOsSecurityPath,
                ["-i"],
                stdin: command,
                suppressStdErrLogging: true,
                cancellationToken).ConfigureAwait(false);
            return result is { ExitCode: 0 } && string.IsNullOrWhiteSpace(result.StdErr);
        }

        _diagnosticLogger?.Invoke("OS keystore is not supported on this platform; password was not persisted.");
        return false;
    }

    public async Task DeleteSecretAsync(string key, CancellationToken cancellationToken = default)
    {
        ValidateKey(key);

        if (OperatingSystem.IsLinux())
        {
            await RunCaptureAsync(
                LinuxSecretToolPath,
                ["clear", "service", ServiceName, "account", key],
                stdin: null,
                suppressStdErrLogging: false,
                cancellationToken).ConfigureAwait(false);
        }
        else if (OperatingSystem.IsMacOS())
        {
            await RunCaptureAsync(
                MacOsSecurityPath,
                ["delete-generic-password", "-s", ServiceName, "-a", key],
                stdin: null,
                suppressStdErrLogging: false,
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Validates that a secret key uses only safe ASCII characters and cannot be interpreted as a CLI flag.
    /// </summary>
    public static bool IsValidKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > MaxKeyLength || key[0] == '-')
        {
            return false;
        }

        foreach (var ch in key)
        {
            var valid = (ch >= 'a' && ch <= 'z') ||
                        (ch >= 'A' && ch <= 'Z') ||
                        (ch >= '0' && ch <= '9') ||
                        ch is '_' or '-' or '.';
            if (!valid)
            {
                return false;
            }
        }

        return true;
    }

    internal static void ValidateKey(string key)
    {
        if (!IsValidKey(key))
        {
            throw new ArgumentException(
                "Secret key must be 1-256 characters of [A-Za-z0-9._-] and must not start with '-'.",
                nameof(key));
        }
    }

    /// <summary>
    /// Builds a single interactive command line for <c>/usr/bin/security -i</c> passed via stdin.
    /// Always wraps the UTF-8 secret with an ASCII Base64 envelope and passes it via <c>-X &lt;hex&gt;</c>
    /// so the interactive parser only sees <c>[0-9A-F]</c> and <c>find-generic-password -w</c> always
    /// returns printable ASCII (avoiding unexpected hex output for secrets containing newlines).
    /// </summary>
    public static string BuildMacOsAddCommand(string serviceName, string key, string secret)
    {
        var envelope = MacOsBase64Prefix + Convert.ToBase64String(Utf8NoBom.GetBytes(secret));
        var hex = Convert.ToHexString(Utf8NoBom.GetBytes(envelope));
        return $"add-generic-password -U -s \"{serviceName}\" -a \"{key}\" -X {hex}\n";
    }

    public static string DecodeMacOsSecret(string raw)
    {
        if (!raw.StartsWith(MacOsBase64Prefix, StringComparison.Ordinal))
        {
            return raw;
        }

        var b64 = raw[MacOsBase64Prefix.Length..];
        var bytes = Convert.FromBase64String(b64);
        return Utf8NoBom.GetString(bytes);
    }

    /// <summary>
    /// Removes at most one trailing line ending appended by the CLI tool, preserving any
    /// intentional trailing newlines that are part of the password itself.
    /// </summary>
    public static string? StripSingleTrailingNewline(string output)
    {
        if (output.Length == 0)
        {
            return null;
        }

        if (output.EndsWith("\r\n", StringComparison.Ordinal))
        {
            output = output[..^2];
        }
        else if (output[^1] is '\n' or '\r')
        {
            output = output[..^1];
        }

        return output.Length == 0 ? null : output;
    }

    private sealed record ProcessCaptureResult(int ExitCode, string StdOut, string StdErr);

    private async Task<ProcessCaptureResult?> RunCaptureAsync(
        string absoluteExecutablePath,
        IReadOnlyList<string> args,
        string? stdin,
        bool suppressStdErrLogging,
        CancellationToken cancellationToken)
    {
        if (!Path.IsPathRooted(absoluteExecutablePath) || !File.Exists(absoluteExecutablePath))
        {
            _diagnosticLogger?.Invoke($"Keystore tool not found at '{absoluteExecutablePath}'.");
            return null;
        }

        var psi = new ProcessStartInfo
        {
            FileName = absoluteExecutablePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdin is not null,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (stdin is not null)
        {
            psi.StandardInputEncoding = Utf8NoBom;
        }
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        Process? process = null;
        try
        {
            process = Process.Start(psi);
            if (process is null)
            {
                _diagnosticLogger?.Invoke($"Failed to start keystore tool '{absoluteExecutablePath}'.");
                return null;
            }

            // Read stdout and stderr concurrently to avoid buffer deadlocks.
            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

            if (stdin is not null)
            {
                await process.StandardInput.WriteAsync(stdin.AsMemory(), cancellationToken).ConfigureAwait(false);
                process.StandardInput.Close();
            }

            await Task.WhenAll(stdoutTask, stderrTask, process.WaitForExitAsync(cancellationToken)).ConfigureAwait(false);

            var stdout = stdoutTask.Result;
            var stderr = stderrTask.Result;

            if (process.ExitCode != 0)
            {
                if (suppressStdErrLogging)
                {
                    _diagnosticLogger?.Invoke($"Keystore tool exited with {process.ExitCode}.");
                }
                else if (!string.IsNullOrWhiteSpace(stderr))
                {
                    _diagnosticLogger?.Invoke($"Keystore tool exited with {process.ExitCode}: {stderr.Trim()}");
                }
            }

            return new ProcessCaptureResult(process.ExitCode, stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
        catch (Win32Exception ex)
        {
            TryKill(process);
            _diagnosticLogger?.Invoke($"Failed to execute keystore tool '{absoluteExecutablePath}': {ex.Message}");
            return null;
        }
        catch (IOException ex)
        {
            TryKill(process);
            _diagnosticLogger?.Invoke($"I/O error communicating with keystore tool '{absoluteExecutablePath}': {ex.Message}");
            return null;
        }
        finally
        {
            process?.Dispose();
        }
    }

    private static void TryKill(Process? process)
    {
        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Best-effort cleanup if the process exited between the check and Kill.
        }
    }
}
