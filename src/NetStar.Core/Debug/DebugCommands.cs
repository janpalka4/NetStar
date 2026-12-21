using NetStar.Core.Launch;
using NetStar.Sdk;

namespace NetStar.Core.Debug;

/// <summary>
/// Visual Studio-aligned <see cref="IIdeCommand"/> registrations for debugging.
/// </summary>
public sealed class StartOrContinueDebugCommand(DebugService debugService) : IIdeCommand
{
    public const string CommandId = "debug.start";

    public string Id => CommandId;
    public string Title => "Start Debugging";
    public string? DefaultKeyGesture => "F5";
    public string? Context => "workspace";

    public bool CanExecute(object? parameter = null) => debugService.CanStart || debugService.CanContinue;

    public Task ExecuteAsync(object? parameter = null, CancellationToken cancellationToken = default) =>
        debugService.State == DebugSessionState.Paused
            ? debugService.ContinueAsync(cancellationToken)
            : debugService.StartDebuggingAsync(cancellationToken: cancellationToken);
}

public sealed class StartWithoutDebuggingCommand(LaunchService launchService) : IIdeCommand
{
    public const string CommandId = "debug.startWithoutDebugging";

    public string Id => CommandId;
    public string Title => "Start Without Debugging";
    public string? DefaultKeyGesture => "Ctrl+F5";
    public string? Context => "workspace";

    public bool CanExecute(object? parameter = null) => launchService.CanRun;

    public Task ExecuteAsync(object? parameter = null, CancellationToken cancellationToken = default) =>
        launchService.BuildAndRunAsync(cancellationToken);
}

public sealed class StopDebugCommand(DebugService debugService) : IIdeCommand
{
    public const string CommandId = "debug.stop";

    public string Id => CommandId;
    public string Title => "Stop Debugging";
    public string? DefaultKeyGesture => "Shift+F5";
    public string? Context => "debug";

    public bool CanExecute(object? parameter = null) => debugService.CanStop;

    public Task ExecuteAsync(object? parameter = null, CancellationToken cancellationToken = default) =>
        debugService.StopAsync(cancellationToken);
}

public sealed class RestartDebugCommand(DebugService debugService) : IIdeCommand
{
    public const string CommandId = "debug.restart";

    public string Id => CommandId;
    public string Title => "Restart Debugging";
    public string? DefaultKeyGesture => "Ctrl+Shift+F5";
    public string? Context => "debug";

    public bool CanExecute(object? parameter = null) => debugService.CanStop;

    public Task ExecuteAsync(object? parameter = null, CancellationToken cancellationToken = default) =>
        debugService.RestartAsync(cancellationToken);
}

public sealed class PauseDebugCommand(DebugService debugService) : IIdeCommand
{
    public const string CommandId = "debug.pause";

    public string Id => CommandId;
    public string Title => "Pause";
    public string? DefaultKeyGesture => "Ctrl+Alt+Break";
    public string? Context => "debug";

    public bool CanExecute(object? parameter = null) => debugService.CanPause;

    public Task ExecuteAsync(object? parameter = null, CancellationToken cancellationToken = default) =>
        debugService.PauseAsync(cancellationToken);
}

public sealed class StepOverCommand(DebugService debugService) : IIdeCommand
{
    public const string CommandId = "debug.stepOver";

    public string Id => CommandId;
    public string Title => "Step Over";
    public string? DefaultKeyGesture => "F10";
    public string? Context => "debug";

    public bool CanExecute(object? parameter = null) => debugService.CanStep;

    public Task ExecuteAsync(object? parameter = null, CancellationToken cancellationToken = default) =>
        debugService.StepOverAsync(cancellationToken);
}

public sealed class StepIntoCommand(DebugService debugService) : IIdeCommand
{
    public const string CommandId = "debug.stepInto";

    public string Id => CommandId;
    public string Title => "Step Into";
    public string? DefaultKeyGesture => "F11";
    public string? Context => "debug";

    public bool CanExecute(object? parameter = null) => debugService.CanStep;

    public Task ExecuteAsync(object? parameter = null, CancellationToken cancellationToken = default) =>
        debugService.StepIntoAsync(cancellationToken);
}

public sealed class StepOutCommand(DebugService debugService) : IIdeCommand
{
    public const string CommandId = "debug.stepOut";

    public string Id => CommandId;
    public string Title => "Step Out";
    public string? DefaultKeyGesture => "Shift+F11";
    public string? Context => "debug";

    public bool CanExecute(object? parameter = null) => debugService.CanStep;

    public Task ExecuteAsync(object? parameter = null, CancellationToken cancellationToken = default) =>
        debugService.StepOutAsync(cancellationToken);
}

public sealed class DeleteAllBreakpointsCommand(BreakpointStore breakpoints) : IIdeCommand
{
    public const string CommandId = "debug.deleteAllBreakpoints";

    public string Id => CommandId;
    public string Title => "Delete All Breakpoints";
    public string? DefaultKeyGesture => "Ctrl+Shift+F9";
    public string? Context => "workspace";

    public bool CanExecute(object? parameter = null) =>
        breakpoints.AllBreakpoints.Count > 0 || breakpoints.AllFunctionBreakpoints.Count > 0;

    public Task ExecuteAsync(object? parameter = null, CancellationToken cancellationToken = default)
    {
        breakpoints.ClearAllBreakpoints();
        return Task.CompletedTask;
    }
}
