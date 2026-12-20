using NetStar.Sdk;

namespace NetStar.Core.Launch;

public sealed class BuildSolutionCommand(LaunchService launchService) : IIdeCommand
{
    public const string CommandId = "build.solution";

    public string Id => CommandId;
    public string Title => "Build";
    public string? DefaultKeyGesture => "Ctrl+Shift+B";
    public string? Context => "workspace";

    public bool CanExecute(object? parameter = null) => launchService.CanBuild;

    public async Task ExecuteAsync(object? parameter = null, CancellationToken cancellationToken = default)
    {
        await launchService.BuildAsync(cancellationToken).ConfigureAwait(false);
    }
}

public sealed class RunLaunchProfileCommand(LaunchService launchService) : IIdeCommand
{
    public const string CommandId = "run.start";

    public string Id => CommandId;
    public string Title => "Run";
    public string? DefaultKeyGesture => "F5";
    public string? Context => "workspace";

    public bool CanExecute(object? parameter = null) => launchService.CanRun;

    public async Task ExecuteAsync(object? parameter = null, CancellationToken cancellationToken = default)
    {
        await launchService.BuildAndRunAsync(cancellationToken).ConfigureAwait(false);
    }
}

public sealed class StopLaunchProfileCommand(LaunchService launchService) : IIdeCommand
{
    public const string CommandId = "run.stop";

    public string Id => CommandId;
    public string Title => "Stop";
    public string? DefaultKeyGesture => "Shift+F5";
    public string? Context => "workspace";

    public bool CanExecute(object? parameter = null) => launchService.CanStop;

    public Task ExecuteAsync(object? parameter = null, CancellationToken cancellationToken = default) =>
        launchService.StopAsync(cancellationToken);
}
