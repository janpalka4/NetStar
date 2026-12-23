namespace NetStar.Sdk;

public enum WorkspaceFileChangeKind
{
    Created,
    Changed,
    Deleted,
    Renamed
}

public sealed record WorkspaceFileChange(
    WorkspaceFileChangeKind Kind,
    string FullPath,
    string? OldFullPath = null);

public sealed class WorkspaceFilesChangedEventArgs(
    IReadOnlyList<WorkspaceFileChange> changes,
    bool requiresFullRescan = false) : EventArgs
{
    public IReadOnlyList<WorkspaceFileChange> Changes { get; } = changes;
    public bool RequiresFullRescan { get; } = requiresFullRescan;
}

/// <summary>
/// Informace o aktuálně otevřeném řešení / kořenové složce pro pluginy.
/// </summary>
public interface IWorkspaceContext
{
    string? RootPath { get; }

    event EventHandler<string>? WorkspaceOpened;
    event EventHandler? WorkspaceClosed;

    event EventHandler<WorkspaceFilesChangedEventArgs>? FilesChanged
    {
        add { }
        remove { }
    }
}
