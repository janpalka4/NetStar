using NetStar.Sdk;

namespace NetStar.Core.Workspace;

/// <summary>
/// Watches a workspace root directory for file system changes (create, modify, delete, rename),
/// ignores noisy/generated folders, debounces rapid bursts, and coalesces duplicate events per path.
/// </summary>
public sealed class WorkspaceFileWatcher : IDisposable
{
    public static readonly string[] DefaultIgnoredDirectories =
    [
        ".git",
        ".ns",
        ".vs",
        ".idea",
        "bin",
        "obj",
        "node_modules"
    ];

    private readonly string _rootPath;
    private readonly Action<WorkspaceFilesChangedEventArgs> _onChanged;
    private readonly HashSet<string> _ignoredDirectories;
    private readonly TimeSpan _debounceInterval;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, WorkspaceFileChange> _pendingChanges = new(StringComparer.OrdinalIgnoreCase);
    private readonly FileSystemWatcher _watcher;
    private readonly Timer _timer;
    private bool _requiresFullRescan;
    private bool _disposed;

    public WorkspaceFileWatcher(
        string rootPath,
        Action<WorkspaceFilesChangedEventArgs> onChanged,
        IEnumerable<string>? ignoredDirectories = null,
        TimeSpan? debounceInterval = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        _rootPath = Path.GetFullPath(rootPath);
        _onChanged = onChanged ?? throw new ArgumentNullException(nameof(onChanged));
        _ignoredDirectories = new HashSet<string>(
            ignoredDirectories ?? DefaultIgnoredDirectories,
            StringComparer.OrdinalIgnoreCase);
        _debounceInterval = debounceInterval ?? TimeSpan.FromMilliseconds(250);

        _timer = new Timer(OnDebounceElapsed, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        _watcher = new FileSystemWatcher(_rootPath)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName
                           | NotifyFilters.DirectoryName
                           | NotifyFilters.LastWrite
                           | NotifyFilters.Size
                           | NotifyFilters.CreationTime
        };

        _watcher.Created += OnCreated;
        _watcher.Changed += OnChanged;
        _watcher.Deleted += OnDeleted;
        _watcher.Renamed += OnRenamed;
        _watcher.Error += OnError;
        _watcher.EnableRaisingEvents = true;
    }

    private void OnCreated(object sender, FileSystemEventArgs e) =>
        RecordChange(new WorkspaceFileChange(WorkspaceFileChangeKind.Created, NormalizePath(e.FullPath)));

    private void OnChanged(object sender, FileSystemEventArgs e) =>
        RecordChange(new WorkspaceFileChange(WorkspaceFileChangeKind.Changed, NormalizePath(e.FullPath)));

    private void OnDeleted(object sender, FileSystemEventArgs e) =>
        RecordChange(new WorkspaceFileChange(WorkspaceFileChangeKind.Deleted, NormalizePath(e.FullPath)));

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        var oldPath = NormalizePath(e.OldFullPath);
        var newPath = NormalizePath(e.FullPath);
        var oldIgnored = IsIgnoredPath(oldPath);
        var newIgnored = IsIgnoredPath(newPath);

        if (oldIgnored && newIgnored)
        {
            return;
        }

        if (oldIgnored)
        {
            RecordChange(new WorkspaceFileChange(WorkspaceFileChangeKind.Created, newPath));
            return;
        }

        if (newIgnored)
        {
            RecordChange(new WorkspaceFileChange(WorkspaceFileChangeKind.Deleted, oldPath));
            return;
        }

        RecordChange(new WorkspaceFileChange(WorkspaceFileChangeKind.Renamed, newPath, oldPath));
    }

    private void OnError(object sender, ErrorEventArgs e)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _requiresFullRescan = true;
            _pendingChanges.Clear();
            _timer.Change(_debounceInterval, Timeout.InfiniteTimeSpan);
        }
    }

    private void RecordChange(WorkspaceFileChange change)
    {
        if (IsIgnoredPath(change.FullPath))
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (!_requiresFullRescan)
            {
                if (_pendingChanges.TryGetValue(change.FullPath, out var existing))
                {
                    _pendingChanges[change.FullPath] = Coalesce(existing, change);
                }
                else
                {
                    _pendingChanges[change.FullPath] = change;
                }
            }

            _timer.Change(_debounceInterval, Timeout.InfiniteTimeSpan);
        }
    }

    private static WorkspaceFileChange Coalesce(WorkspaceFileChange existing, WorkspaceFileChange incoming) =>
        (existing.Kind, incoming.Kind) switch
        {
            (WorkspaceFileChangeKind.Created, WorkspaceFileChangeKind.Changed) => existing,
            (WorkspaceFileChangeKind.Renamed, WorkspaceFileChangeKind.Changed) => existing,
            (WorkspaceFileChangeKind.Deleted, WorkspaceFileChangeKind.Created) =>
                new WorkspaceFileChange(WorkspaceFileChangeKind.Changed, incoming.FullPath),
            _ => incoming
        };

    private void OnDebounceElapsed(object? state)
    {
        List<WorkspaceFileChange> batch;
        bool requiresFullRescan;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            requiresFullRescan = _requiresFullRescan;
            batch = _pendingChanges.Values.ToList();
            _requiresFullRescan = false;
            _pendingChanges.Clear();
        }

        if (requiresFullRescan || batch.Count > 0)
        {
            _onChanged(new WorkspaceFilesChangedEventArgs(batch, requiresFullRescan));
        }
    }

    private bool IsIgnoredPath(string fullPath)
    {
        var relative = Path.GetRelativePath(_rootPath, fullPath);
        if (string.IsNullOrEmpty(relative) || relative == ".")
        {
            return false;
        }

        var segments = relative.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        return segments.Any(segment => _ignoredDirectories.Contains(segment));
    }

    private static string NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch
        {
            return path;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _watcher.EnableRaisingEvents = false;
        _watcher.Created -= OnCreated;
        _watcher.Changed -= OnChanged;
        _watcher.Deleted -= OnDeleted;
        _watcher.Renamed -= OnRenamed;
        _watcher.Error -= OnError;
        _watcher.Dispose();
        _timer.Dispose();
    }
}
