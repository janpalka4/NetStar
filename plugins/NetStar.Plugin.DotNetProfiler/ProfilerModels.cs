namespace NetStar.Plugin.DotNetProfiler;

/// <summary>
/// A single point-in-time metric sample captured from a profiled .NET process.
/// </summary>
public sealed record ProfilerSample(
    DateTime TimestampUtc,
    double CpuPercent,
    double WorkingSetMb,
    double PrivateMemoryMb,
    int ThreadCount,
    int HandleCount);

/// <summary>
/// Aggregated statistics for the active or most recent profiling session.
/// </summary>
public sealed record ProfilerSnapshot(
    int ProcessId,
    string ProcessName,
    TimeSpan Elapsed,
    double CpuPercent,
    double PeakCpuPercent,
    double WorkingSetMb,
    double PeakWorkingSetMb,
    double PrivateMemoryMb,
    int ThreadCount,
    int HandleCount,
    int SampleCount,
    string? TraceFilePath,
    IReadOnlyList<ProfilerSample> RecentSamples);
