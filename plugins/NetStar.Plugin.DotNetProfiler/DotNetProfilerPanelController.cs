using NetStar.Sdk;

namespace NetStar.Plugin.DotNetProfiler;

/// <summary>
/// Manages the dockable .NET Profiler tool panel via <see cref="IUiService"/>.
/// Automatically shows the panel whenever profiling starts and automatically hides it when profiling stops.
/// </summary>
public sealed class DotNetProfilerPanelController : IDisposable
{
    public const string PanelId = "netstar.plugin.dotnetprofiler.panel";
    public const string MenuStartId = "netstar.plugin.dotnetprofiler.menu.start";
    public const string MenuAttachId = "netstar.plugin.dotnetprofiler.menu.attach";
    public const string MenuStopId = "netstar.plugin.dotnetprofiler.menu.stop";

    private const string TargetKey = "profiler.target";
    private const string ElapsedKey = "profiler.elapsed";
    private const string CpuKey = "profiler.cpu";
    private const string PeakCpuKey = "profiler.peakCpu";
    private const string MemoryKey = "profiler.memory";
    private const string PeakMemoryKey = "profiler.peakMemory";
    private const string PrivateMemoryKey = "profiler.privateMemory";
    private const string ThreadsKey = "profiler.threads";
    private const string CpuChartKey = "profiler.chart.cpu";
    private const string MemoryChartKey = "profiler.chart.memory";
    private const string PrivateMemoryChartKey = "profiler.chart.privateMemory";
    private const string ThreadsChartKey = "profiler.chart.threads";
    private const string SamplesListKey = "profiler.samples";
    private const string StatusKey = "profiler.status";

    private readonly IUiService _ui;
    private readonly IWorkspaceContext? _workspace;
    private readonly DotNetProfilerService _profiler;
    private readonly ILaunchMonitor? _launchMonitor;
    private IUiPanelHandle? _panelHandle;
    private bool _startedByLaunch;

    public DotNetProfilerPanelController(
        IUiService ui,
        IWorkspaceContext? workspace,
        DotNetProfilerService profiler,
        ILaunchMonitor? launchMonitor = null)
    {
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _workspace = workspace;
        _profiler = profiler ?? throw new ArgumentNullException(nameof(profiler));
        _launchMonitor = launchMonitor;
    }

    public void Initialize()
    {
        _panelHandle = _ui.RegisterPanel(new UiPanelDescriptor(
            PanelId,
            ".NET Profiler",
            UiDockZone.Bottom,
            DefaultVisible: false,
            _ => BuildView()));

        _ui.RegisterMenuItem(new UiMenuItemRegistration(
            MenuStartId,
            "Debug",
            "Start .NET Profiler (IDE Process)",
            () => StartCurrentProcessAsync()));

        _ui.RegisterMenuItem(new UiMenuItemRegistration(
            MenuAttachId,
            "Debug",
            "Attach .NET Profiler (PID…)",
            () => PromptAndAttachAsync()));

        _ui.RegisterMenuItem(new UiMenuItemRegistration(
            MenuStopId,
            "Debug",
            "Stop .NET Profiler",
            () => StopAsync()));

        _profiler.RunningChanged += OnRunningChanged;
        _profiler.SnapshotUpdated += OnSnapshotUpdated;

        if (_launchMonitor is not null)
        {
            _launchMonitor.StateChanged += OnLaunchStateChanged;
        }
    }

    public void Dispose()
    {
        if (_launchMonitor is not null)
        {
            _launchMonitor.StateChanged -= OnLaunchStateChanged;
        }

        _profiler.RunningChanged -= OnRunningChanged;
        _profiler.SnapshotUpdated -= OnSnapshotUpdated;

        _ui.UnregisterMenuItem(MenuStartId);
        _ui.UnregisterMenuItem(MenuAttachId);
        _ui.UnregisterMenuItem(MenuStopId);
        _ui.UnregisterPanel(PanelId);
        _panelHandle = null;
    }

    public async Task StartCurrentProcessAsync(CancellationToken cancellationToken = default)
    {
        await _profiler.StartForCurrentProcessAsync(_workspace?.RootPath, cancellationToken).ConfigureAwait(false);
    }

    public async Task StartForPidAsync(int processId, CancellationToken cancellationToken = default)
    {
        try
        {
            await _profiler.StartAsync(processId, _workspace?.RootPath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await _ui.ShowMessageAsync("Profiler Error", $"Could not attach to PID {processId}: {ex.Message}", cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task PromptAndAttachAsync(CancellationToken cancellationToken = default)
    {
        var pidText = await _ui.ShowPromptAsync(
            "Attach .NET Profiler",
            "Enter the process ID (PID) to profile:",
            defaultValue: Environment.ProcessId.ToString(),
            placeholder: "e.g. 12345",
            confirmLabel: "Start Profiling",
            cancelLabel: "Cancel",
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(pidText))
        {
            return;
        }

        if (!int.TryParse(pidText.Trim(), out var pid) || pid <= 0)
        {
            await _ui.ShowMessageAsync("Invalid PID", $"'{pidText}' is not a valid process ID.", cancellationToken).ConfigureAwait(false);
            return;
        }

        await StartForPidAsync(pid, cancellationToken).ConfigureAwait(false);
    }

    public Task StopAsync() => _profiler.StopAsync();

    public UiElement BuildView()
    {
        var header = new UiBorder(
            new UiGrid(
                ["*", "Auto"],
                ["Auto"],
                [
                    new UiGridChild(
                        new UiStack(
                            [
                                new UiText("Not running", FontSize: 12, Bold: true, TrimEllipsis: true, Key: TargetKey),
                                new UiText("00:00", FontSize: 11, Muted: true, Key: ElapsedKey)
                            ],
                            Orientation: UiOrientation.Horizontal,
                            Spacing: 10,
                            VerticalAlignment: UiAlignment.Center),
                        Column: 0),
                    new UiGridChild(
                        new UiStack(
                            [
                                new UiButton(
                                    "Attach PID…",
                                    () => PromptAndAttachAsync(),
                                    UiButtonVariant.Secondary,
                                    FontSize: 11,
                                    Padding: UiThickness.Symmetric(8, 3)),
                                new UiButton(
                                    "Stop",
                                    () => StopAsync(),
                                    UiButtonVariant.Destructive,
                                    FontSize: 11,
                                    Padding: UiThickness.Symmetric(10, 3))
                            ],
                            Orientation: UiOrientation.Horizontal,
                            Spacing: 6),
                        Column: 1)
                ]),
            Padding: UiThickness.Symmetric(10, 8),
            BorderThickness: new UiThickness(0, 0, 0, 1),
            UseCardBackground: true);

        var metricsRow = new UiGrid(
            ["*", "*", "*", "*"],
            ["Auto"],
            [
                new UiGridChild(BuildMetricCard("CPU", "0.0 %", CpuKey, "Peak 0.0 %", PeakCpuKey, CpuChartKey, UiColorToken.SyntaxMethod), Column: 0),
                new UiGridChild(BuildMetricCard("Working Set", "0.0 MB", MemoryKey, "Peak 0.0 MB", PeakMemoryKey, MemoryChartKey, UiColorToken.SyntaxType), Column: 1),
                new UiGridChild(BuildMetricCard("Private Memory", "0.0 MB", PrivateMemoryKey, "Committed", null, PrivateMemoryChartKey, UiColorToken.SyntaxString), Column: 2),
                new UiGridChild(BuildMetricCard("Threads", "0", ThreadsKey, "Active OS threads", null, ThreadsChartKey, UiColorToken.SyntaxKeyword), Column: 3)
            ],
            Margin: new UiThickness(8, 8, 8, 4));

        var samplesList = new UiStack(
            [new UiEmptyState("Waiting for profiler samples...")],
            Spacing: 2,
            Key: SamplesListKey);

        var scroll = new UiScrollView(
            new UiStack([metricsRow, new UiSeparator(), new UiText("Recent Samples", FontSize: 11, Bold: true, Muted: true, Margin: new UiThickness(10, 4, 10, 2)), new UiBorder(samplesList, Padding: UiThickness.Symmetric(10, 4))], Spacing: 2),
            HorizontalScroll: false);

        var footer = new UiBorder(
            new UiText("Profiler idle.", FontSize: 11, Muted: true, TrimEllipsis: true, Key: StatusKey),
            Padding: UiThickness.Symmetric(10, 5),
            BorderThickness: new UiThickness(0, 1, 0, 0),
            UseCardBackground: true);

        return new UiGrid(
            ["*"],
            ["Auto", "*", "Auto"],
            [
                new UiGridChild(header, Row: 0),
                new UiGridChild(scroll, Row: 1),
                new UiGridChild(footer, Row: 2)
            ]);
    }

    private static UiElement BuildMetricCard(
        string label,
        string value,
        string valueKey,
        string subtext,
        string? subtextKey,
        string chartKey,
        UiColorToken accent) =>
        new UiBorder(
            new UiStack(
                [
                    new UiText(label, FontSize: 10.5, Muted: true),
                    new UiText(value, FontSize: 15, Bold: true, Color: accent, Key: valueKey),
                    new UiSparkline(
                        [],
                        Color: accent,
                        Height: 42,
                        MinValue: 0,
                        ShowAreaFill: true,
                        ShowLatestDot: true,
                        Margin: new UiThickness(0, 4, 0, 2),
                        Key: chartKey),
                    new UiText(subtext, FontSize: 10.5, Muted: true, Key: subtextKey)
                ],
                Spacing: 2),
            Padding: UiThickness.Symmetric(10, 8),
            BorderThickness: UiThickness.Uniform(1),
            Margin: UiThickness.Symmetric(3, 0),
            CornerRadius: 6,
            UseCardBackground: true);

    private void OnLaunchStateChanged(object? sender, LaunchState state)
    {
        if (state == LaunchState.Running)
        {
            _startedByLaunch = true;
            _panelHandle?.Show();
            _ = StartForLaunchedProfileAsync(_launchMonitor?.SelectedProfile);
        }
        else if (state == LaunchState.Idle && _startedByLaunch)
        {
            _startedByLaunch = false;
            _ = StopAsync();
        }
    }

    private async Task StartForLaunchedProfileAsync(LaunchProfile? profile)
    {
        var targetName = profile?.ProjectName;
        var targetPid = await FindLaunchedProcessIdAsync(targetName).ConfigureAwait(false);
        try
        {
            await _profiler.StartAsync(targetPid ?? Environment.ProcessId, _workspace?.RootPath).ConfigureAwait(false);
        }
        catch
        {
            // Keep panel visible while app is running even if target PID disappears quickly.
        }
    }

    private static async Task<int?> FindLaunchedProcessIdAsync(string? projectName)
    {
        if (string.IsNullOrWhiteSpace(projectName))
        {
            return null;
        }

        var selfPid = Environment.ProcessId;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                var matches = System.Diagnostics.Process.GetProcessesByName(projectName);
                try
                {
                    var match = matches
                        .Where(p => p.Id != selfPid)
                        .OrderByDescending(p =>
                        {
                            try { return p.StartTime; } catch { return DateTime.MinValue; }
                        })
                        .FirstOrDefault();
                    if (match is not null)
                    {
                        return match.Id;
                    }
                }
                finally
                {
                    foreach (var m in matches) m.Dispose();
                }
            }
            catch
            {
                // Ignore process enumeration errors.
            }

            await Task.Delay(250).ConfigureAwait(false);
        }

        return null;
    }

    private void OnRunningChanged(object? sender, bool isRunning)
    {
        if (isRunning)
        {
            _panelHandle?.Show();
            _panelHandle?.SetText(StatusKey, "Profiling started...");
            _ui.SetStatusMessage(".NET Profiler started.");
        }
        else
        {
            _panelHandle?.Hide();
            var last = _profiler.LatestSnapshot;
            var summary = last is null
                ? ".NET Profiler stopped."
                : $".NET Profiler stopped — peak CPU {last.PeakCpuPercent:F1}%, peak memory {last.PeakWorkingSetMb:F1} MB.";
            _panelHandle?.SetText(StatusKey, summary);
            _ui.SetStatusMessage(summary);
        }
    }

    private void OnSnapshotUpdated(object? sender, ProfilerSnapshot snapshot)
    {
        _panelHandle?.SetText(TargetKey, $"{snapshot.ProcessName} (PID {snapshot.ProcessId})");
        _panelHandle?.SetText(ElapsedKey, snapshot.Elapsed.ToString(@"mm\:ss"));
        _panelHandle?.SetText(CpuKey, $"{snapshot.CpuPercent:F1} %");
        _panelHandle?.SetText(PeakCpuKey, $"Peak {snapshot.PeakCpuPercent:F1} %");
        _panelHandle?.SetText(MemoryKey, $"{snapshot.WorkingSetMb:F1} MB");
        _panelHandle?.SetText(PeakMemoryKey, $"Peak {snapshot.PeakWorkingSetMb:F1} MB");
        _panelHandle?.SetText(PrivateMemoryKey, $"{snapshot.PrivateMemoryMb:F1} MB");
        _panelHandle?.SetText(ThreadsKey, snapshot.ThreadCount.ToString());

        var cpuSeries = snapshot.RecentSamples.Select(s => s.CpuPercent).ToList();
        var memSeries = snapshot.RecentSamples.Select(s => s.WorkingSetMb).ToList();
        var privSeries = snapshot.RecentSamples.Select(s => s.PrivateMemoryMb).ToList();
        var thrSeries = snapshot.RecentSamples.Select(s => (double)s.ThreadCount).ToList();

        _panelHandle?.UpdateSparkline(CpuChartKey, cpuSeries, Math.Max(5.0, snapshot.PeakCpuPercent * 1.2));
        _panelHandle?.UpdateSparkline(MemoryChartKey, memSeries, Math.Max(10.0, snapshot.PeakWorkingSetMb * 1.15));
        _panelHandle?.UpdateSparkline(PrivateMemoryChartKey, privSeries, Math.Max(10.0, privSeries.DefaultIfEmpty(0).Max() * 1.15));
        _panelHandle?.UpdateSparkline(ThreadsChartKey, thrSeries, Math.Max(4.0, thrSeries.DefaultIfEmpty(0).Max() * 1.2));

        var rows = new List<UiElement>(snapshot.RecentSamples.Count);
        for (var i = snapshot.RecentSamples.Count - 1; i >= 0; i--)
        {
            var s = snapshot.RecentSamples[i];
            rows.Add(new UiGrid(
                ["80", "*", "*", "*", "*"],
                ["Auto"],
                [
                    new UiGridChild(new UiText(s.TimestampUtc.ToLocalTime().ToString("HH:mm:ss"), FontSize: 11, Muted: true), Column: 0),
                    new UiGridChild(new UiText($"CPU {s.CpuPercent:F1}%", FontSize: 11, Color: UiColorToken.SyntaxMethod), Column: 1),
                    new UiGridChild(new UiText($"WS {s.WorkingSetMb:F1} MB", FontSize: 11, Color: UiColorToken.SyntaxType), Column: 2),
                    new UiGridChild(new UiText($"Priv {s.PrivateMemoryMb:F1} MB", FontSize: 11, Color: UiColorToken.SyntaxString), Column: 3),
                    new UiGridChild(new UiText($"Thr {s.ThreadCount}", FontSize: 11, Muted: true), Column: 4)
                ],
                Margin: new UiThickness(0, 1, 0, 1)));
        }

        _panelHandle?.ReplaceChildren(SamplesListKey, rows);

        var traceInfo = string.IsNullOrWhiteSpace(snapshot.TraceFilePath)
            ? "sampling"
            : $"dotnet-trace → {Path.GetFileName(snapshot.TraceFilePath)}";
        _panelHandle?.SetText(StatusKey, $"Running ({traceInfo}) · {snapshot.SampleCount} samples");
    }
}
