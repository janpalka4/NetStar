using NetStar.Sdk;

namespace NetStar.Core.Workspace;

public sealed class WorkspaceContext : IWorkspaceContext
{
    public string? RootPath { get; private set; }

    public event EventHandler<string>? WorkspaceOpened;
    public event EventHandler? WorkspaceClosed;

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

        RootPath = normalized;
        WorkspaceOpened?.Invoke(this, normalized);
    }

    public void Close()
    {
        if (RootPath is null)
        {
            return;
        }

        RootPath = null;
        WorkspaceClosed?.Invoke(this, EventArgs.Empty);
    }
}
