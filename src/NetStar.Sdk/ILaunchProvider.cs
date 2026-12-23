namespace NetStar.Sdk;

/// <summary>
/// Aktuální stav buildu / běhu aktivní launch konfigurace.
/// </summary>
public enum LaunchState
{
    Idle,
    Building,
    Running
}

/// <summary>
/// Jedna řádka výstupu z buildu nebo spuštěného procesu.
/// </summary>
public sealed record LaunchOutputLine(string Text, bool IsError = false);

/// <summary>
/// Popis jedné launch konfigurace (např. profil z Properties/launchSettings.json nebo výchozí projekt).
/// </summary>
public sealed record LaunchProfile
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string? ProjectName { get; init; }
    public string? ProjectPath { get; init; }
    public string CommandName { get; init; } = "Project";
    public string? ExecutablePath { get; init; }
    public string? CommandLineArgs { get; init; }
    public string? WorkingDirectory { get; init; }
    public IReadOnlyList<string> ApplicationUrls { get; init; } = [];
    public bool LaunchBrowser { get; init; }
    public string? LaunchUrl { get; init; }
    public IReadOnlyDictionary<string, string> EnvironmentVariables { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
    public string? SourceFilePath { get; init; }
    public bool IsFromLaunchSettings { get; init; }

    public string DisplayName =>
        string.IsNullOrWhiteSpace(ProjectName) || string.Equals(ProjectName, Name, StringComparison.OrdinalIgnoreCase)
            ? Name
            : $"{ProjectName}: {Name}";
}

/// <summary>
/// Jazykově nezávislý kontrakt pro zjišťování launch profilů, build a spouštění aplikací z pluginů.
/// </summary>
public interface ILaunchProvider
{
    string Id { get; }
    int Priority => 0;

    bool CanHandle(string workspaceRoot);

    Task<IReadOnlyList<LaunchProfile>> DiscoverProfilesAsync(
        string workspaceRoot,
        CancellationToken cancellationToken = default);

    Task<bool> BuildAsync(
        string workspaceRoot,
        LaunchProfile? profile,
        Action<LaunchOutputLine> output,
        CancellationToken cancellationToken = default);

    Task<bool> RunAsync(
        string workspaceRoot,
        LaunchProfile profile,
        Action<LaunchOutputLine> output,
        CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Read-only view of the host's launch lifecycle so plugins (such as profilers)
/// can react automatically when an application starts or stops running.
/// </summary>
public interface ILaunchMonitor
{
    LaunchState State { get; }
    LaunchProfile? SelectedProfile { get; }
    event EventHandler<LaunchState>? StateChanged;
}
