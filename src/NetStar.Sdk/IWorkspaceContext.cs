namespace NetStar.Sdk;

/// <summary>
/// Informace o aktuálně otevřeném řešení / kořenové složce pro pluginy.
/// </summary>
public interface IWorkspaceContext
{
    string? RootPath { get; }

    event EventHandler<string>? WorkspaceOpened;
    event EventHandler? WorkspaceClosed;
}
