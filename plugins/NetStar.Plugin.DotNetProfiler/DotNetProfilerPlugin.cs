using NetStar.Sdk;

namespace NetStar.Plugin.DotNetProfiler;

/// <summary>
/// Standalone .NET Profiler plugin using <see cref="IUiService"/> to automatically display
/// its tool panel during active profiling sessions and hide it when stopped.
/// </summary>
public sealed class DotNetProfilerPlugin : IPlugin
{
    public string Id => "netstar.plugin.dotnetprofiler";
    public string Name => ".NET Profiler";
    public Version Version => new(0, 1, 0);

    private DotNetProfilerService? _profiler;
    private DotNetProfilerPanelController? _panelController;

    public void Initialize(IPluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Ui is null)
        {
            return;
        }

        _profiler = new DotNetProfilerService();
        _panelController = new DotNetProfilerPanelController(context.Ui, context.Workspace, _profiler, context.Launch);
        _panelController.Initialize();

        context.Commands.Register(new ProfilerCommand(
            "profiler.start",
            ".NET Profiler: Start (IDE Process)",
            () => _panelController.StartCurrentProcessAsync()));
        context.Commands.Register(new ProfilerCommand(
            "profiler.attach",
            ".NET Profiler: Attach to Process (PID…)",
            () => _panelController.PromptAndAttachAsync()));
        context.Commands.Register(new ProfilerCommand(
            "profiler.stop",
            ".NET Profiler: Stop",
            () => _panelController.StopAsync()));
    }

    public void Shutdown()
    {
        _panelController?.Dispose();
        _panelController = null;
        _profiler?.Dispose();
        _profiler = null;
    }
}

internal sealed class ProfilerCommand(
    string id,
    string title,
    Func<Task> executeAsync) : IIdeCommand
{
    public string Id => id;
    public string Title => title;
    public string? DefaultKeyGesture => null;
    public string? Context => null;

    public bool CanExecute(object? parameter = null) => true;

    public Task ExecuteAsync(object? parameter = null, CancellationToken cancellationToken = default) =>
        executeAsync();
}
