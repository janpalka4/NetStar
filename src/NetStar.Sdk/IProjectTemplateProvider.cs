namespace NetStar.Sdk;

/// <summary>
/// Supported input types for a project template option.
/// </summary>
public enum ProjectTemplateOptionType
{
    Text,
    Bool,
    Choice,
    Integer
}

/// <summary>
/// One allowed value for a <see cref="ProjectTemplateOptionType.Choice"/> option.
/// </summary>
public sealed record ProjectTemplateOptionChoice(
    string Value,
    string? Description = null);

/// <summary>
/// Describes a single configurable option exposed by a project or solution template.
/// </summary>
public sealed record ProjectTemplateOption
{
    public required string Name { get; init; }
    public string? ShortName { get; init; }
    public required string DisplayName { get; init; }
    public string Description { get; init; } = string.Empty;
    public ProjectTemplateOptionType Type { get; init; } = ProjectTemplateOptionType.Text;
    public string? DefaultValue { get; init; }
    public IReadOnlyList<ProjectTemplateOptionChoice> Choices { get; init; } = [];
    public bool IsRequired { get; init; }
}

/// <summary>
/// Summary metadata for a project or solution template contributed by a plugin.
/// </summary>
public sealed record ProjectTemplateInfo
{
    public required string ProviderId { get; init; }
    public required string ShortName { get; init; }
    public required string DisplayName { get; init; }
    public string? Description { get; init; }
    public string? Author { get; init; }
    public string? Language { get; init; }
    public string Type { get; init; } = "project";
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<string> AvailableLanguages { get; init; } = [];

    public bool IsSolution =>
        string.Equals(Type, "solution", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Full template definition including all configurable template options.
/// </summary>
public sealed record ProjectTemplateDetails(
    ProjectTemplateInfo Template,
    IReadOnlyList<ProjectTemplateOption> Options);

/// <summary>
/// Parameters required to instantiate a project or solution from a template.
/// </summary>
public sealed record ProjectCreationRequest
{
    public required string ProviderId { get; init; }
    public required string TemplateShortName { get; init; }
    public required string Name { get; init; }
    public required string OutputDirectory { get; init; }
    public string? Language { get; init; }
    public bool CreateSolution { get; init; }
    public string? SolutionName { get; init; }
    public IReadOnlyDictionary<string, string?> OptionValues { get; init; } =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Result of attempting to create a project or solution from a template.
/// </summary>
public sealed record ProjectCreationResult(
    bool Success,
    string? OutputPath,
    string Output,
    string? ErrorMessage = null);

/// <summary>
/// Language-agnostic contract implemented by plugins that supply project and solution templates.
/// </summary>
public interface IProjectTemplateProvider
{
    string Id { get; }
    string DisplayName { get; }
    int Priority => 0;

    Task<IReadOnlyList<ProjectTemplateInfo>> ListTemplatesAsync(
        CancellationToken cancellationToken = default);

    Task<ProjectTemplateDetails?> GetTemplateDetailsAsync(
        string shortName,
        string? language = null,
        CancellationToken cancellationToken = default);

    Task<ProjectCreationResult> CreateAsync(
        ProjectCreationRequest request,
        CancellationToken cancellationToken = default);
}
