using NetStar.Sdk;

namespace NetStar.Core.Workspace;

public sealed class WorkspaceContext : IWorkspaceContext, IDisposable
{
    private WorkspaceFileWatcher? _watcher;

    public string? RootPath { get; private set; }

    public event EventHandler<string>? WorkspaceOpened;
    public event EventHandler? WorkspaceClosed;
    public event EventHandler<WorkspaceFilesChangedEventArgs>? FilesChanged;

    public void Open(string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            Close();
            return;
        }

        var normalized = Path.GetFullPath(rootPath);
        if (string.Equals(RootPath, normalized, StringComparison.Ordinal))
        {
            return;
        }

        StopWatcher();
        RootPath = normalized;
        StartWatcher(normalized);
        WorkspaceOpened?.Invoke(this, normalized);
    }

    public void Close()
    {
        if (RootPath is null)
        {
            return;
        }

        StopWatcher();
        RootPath = null;
        WorkspaceClosed?.Invoke(this, EventArgs.Empty);
    }

    public void NotifyFilesChanged(IReadOnlyList<WorkspaceFileChange> changes, bool requiresFullRescan = false)
    {
        if (requiresFullRescan || changes.Count > 0)
        {
            FilesChanged?.Invoke(this, new WorkspaceFilesChangedEventArgs(changes, requiresFullRescan));
        }
    }

    private void StartWatcher(string rootPath)
    {
        if (!Directory.Exists(rootPath))
        {
            return;
        }

        try
        {
            _watcher = new WorkspaceFileWatcher(rootPath, args => FilesChanged?.Invoke(this, args));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Non-fatal: continue without live file watching if the directory cannot be watched.
            _watcher = null;
        }
    }

    private void StopWatcher()
    {
        _watcher?.Dispose();
        _watcher = null;
    }

    public void Dispose()
    {
        StopWatcher();
    }
}
