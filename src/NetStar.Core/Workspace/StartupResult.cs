namespace NetStar.Core.Workspace;

public enum StartupAction
{
    OpenSolution,
    CreateSolution,
    ContinueWithoutCode
}

public sealed record StartupResult(
    StartupAction Action,
    string? TargetPath = null,
    string? TemplateName = null);
