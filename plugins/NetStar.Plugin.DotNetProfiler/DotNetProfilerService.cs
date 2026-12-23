using System.Diagnostics;

namespace NetStar.Plugin.DotNetProfiler;

/// <summary>
/// Lightweight cross-platform .NET process profiler using <see cref="Process"/> sampling
/// with optional <c>dotnet-trace</c> capture when available on <c>PATH</c>.
/// </summary>
public sealed class DotNetProfilerService : IDisposable
{
    private const int MaxRecentSamples = 60;
    private readonly List<ProfilerSample> _samples = [];
    private readonly object _gate = new();

    private CancellationTokenSource? _cts;
    private Task? _samplingTask;
    private Process? _dotnetTraceProcess;

    private int _processId;
    private string _processName = string.Empty;
    private DateTime _startedUtc;
    private double _peakCpu;
    private double _peakWorkingSetMb;
    private string? _traceFilePath;

    public bool IsRunning { get; private set; }
    public ProfilerSnapshot? LatestSnapshot { get; private set; }

    public event EventHandler<ProfilerSnapshot>? SnapshotUpdated;
    public event EventHandler<bool>? RunningChanged;

    public Task StartForCurrentProcessAsync(string? workspaceRoot = null, CancellationToken cancellationToken = default) =>
        StartAsync(Environment.ProcessId, workspaceRoot, cancellationToken);

    public async Task StartAsync(int processId, string? workspaceRoot = null, CancellationToken cancellationToken = default)
    {
        if (IsRunning)
        {
            await StopAsync().ConfigureAwait(false);
        }

        using var initial = Process.GetProcessById(processId);
        _processId = processId;
        _processName = initial.ProcessName;
        _startedUtc = DateTime.UtcNow;
        _peakCpu = 0;
        _peakWorkingSetMb = 0;
        _traceFilePath = null;

        lock (_gate)
        {
            _samples.Clear();
        }

        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        TryStartDotNetTrace(processId, workspaceRoot);

        IsRunning = true;
        RunningChanged?.Invoke(this, true);

        var token = _cts.Token;
        _samplingTask = Task.Run(() => SampleLoopAsync(processId, token), token);
    }

    public async Task StopAsync()
    {
        if (!IsRunning && _cts is null)
        {
            return;
        }

        var cts = _cts;
        _cts = null;
        cts?.Cancel();

        if (_samplingTask is not null)
        {
            try
            {
                await _samplingTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected on stop.
            }

            _samplingTask = null;
        }

        StopDotNetTrace();
        cts?.Dispose();

        if (IsRunning)
        {
            IsRunning = false;
            RunningChanged?.Invoke(this, false);
        }
    }

    public static double CalculateCpuPercent(
        TimeSpan previousProcessorTime,
        TimeSpan currentProcessorTime,
        double elapsedSeconds,
        int processorCount)
    {
        if (elapsedSeconds <= 0 || processorCount <= 0)
        {
            return 0;
        }

        var cpuMs = (currentProcessorTime - previousProcessorTime).TotalMilliseconds;
        var totalMs = elapsedSeconds * 1000.0 * processorCount;
        return Math.Clamp(cpuMs / totalMs * 100.0, 0, 100);
    }

    public void Dispose()
    {
        _cts?.Cancel();
        StopDotNetTrace();
        _cts?.Dispose();
        _cts = null;
        IsRunning = false;
    }

    private async Task SampleLoopAsync(int processId, CancellationToken cancellationToken)
    {
        TimeSpan prevCpu;
        DateTime prevTime = DateTime.UtcNow;

        try
        {
            using var first = Process.GetProcessById(processId);
            prevCpu = first.TotalProcessorTime;
        }
        catch
        {
            await StopFromLoopAsync().ConfigureAwait(false);
            return;
        }

        var cpuCount = Environment.ProcessorCount;

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                using var proc = Process.GetProcessById(processId);
                proc.Refresh();

                if (proc.HasExited)
                {
                    break;
                }

                var now = DateTime.UtcNow;
                var curCpu = proc.TotalProcessorTime;
                var cpuPercent = CalculateCpuPercent(prevCpu, curCpu, (now - prevTime).TotalSeconds, cpuCount);
                prevCpu = curCpu;
                prevTime = now;

                var workingSetMb = proc.WorkingSet64 / (1024.0 * 1024.0);
                var privateMb = proc.PrivateMemorySize64 / (1024.0 * 1024.0);
                var threads = proc.Threads.Count;
                var handles = SafeGetHandleCount(proc);

                if (cpuPercent > _peakCpu) _peakCpu = cpuPercent;
                if (workingSetMb > _peakWorkingSetMb) _peakWorkingSetMb = workingSetMb;

                var sample = new ProfilerSample(now, cpuPercent, workingSetMb, privateMb, threads, handles);
                List<ProfilerSample> recentCopy;
                int count;
                lock (_gate)
                {
                    _samples.Add(sample);
                    if (_samples.Count > MaxRecentSamples)
                    {
                        _samples.RemoveAt(0);
                    }

                    count = _samples.Count;
                    recentCopy = _samples.ToList();
                }

                var snapshot = new ProfilerSnapshot(
                    _processId,
                    _processName,
                    now - _startedUtc,
                    cpuPercent,
                    _peakCpu,
                    workingSetMb,
                    _peakWorkingSetMb,
                    privateMb,
                    threads,
                    handles,
                    count,
                    _traceFilePath,
                    recentCopy);

                LatestSnapshot = snapshot;
                SnapshotUpdated?.Invoke(this, snapshot);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }

        if (!cancellationToken.IsCancellationRequested)
        {
            await StopFromLoopAsync().ConfigureAwait(false);
        }
    }

    private Task StopFromLoopAsync()
    {
        StopDotNetTrace();
        _cts?.Dispose();
        _cts = null;
        if (IsRunning)
        {
            IsRunning = false;
            RunningChanged?.Invoke(this, false);
        }

        return Task.CompletedTask;
    }

    private void TryStartDotNetTrace(int processId, string? workspaceRoot)
    {
        try
        {
            var baseDir = !string.IsNullOrWhiteSpace(workspaceRoot)
                ? Path.Combine(workspaceRoot, ".ns", "profiles")
                : Path.Combine(Path.GetTempPath(), "netstar-profiles");
            Directory.CreateDirectory(baseDir);

            var traceFile = Path.Combine(baseDir, $"profile-{processId}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.nettrace");
            var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "dotnet-trace",
                    ArgumentList = { "collect", "-p", processId.ToString(), "-o", traceFile },
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    RedirectStandardInput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            if (proc.Start())
            {
                _dotnetTraceProcess = proc;
                _traceFilePath = traceFile;
            }
            else
            {
                proc.Dispose();
            }
        }
        catch
        {
            // dotnet-trace is optional; built-in Process sampling continues to work without it.
            _dotnetTraceProcess = null;
            _traceFilePath = null;
        }
    }

    private void StopDotNetTrace()
    {
        var traceProc = _dotnetTraceProcess;
        _dotnetTraceProcess = null;
        if (traceProc is null)
        {
            return;
        }

        try
        {
            if (!traceProc.HasExited)
            {
                try
                {
                    traceProc.StandardInput.WriteLine();
                    traceProc.StandardInput.Flush();
                }
                catch
                {
                    // Ignore stdin write error.
                }

                if (!traceProc.WaitForExit(1500))
                {
                    traceProc.Kill(entireProcessTree: true);
                }
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }
        finally
        {
            traceProc.Dispose();
        }
    }

    private static int SafeGetHandleCount(Process process)
    {
        try
        {
            return process.HandleCount;
        }
        catch
        {
            return 0;
        }
    }
}
