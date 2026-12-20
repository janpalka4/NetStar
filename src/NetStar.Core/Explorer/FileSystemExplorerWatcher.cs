namespace NetStar.Core.Explorer;

public sealed class FileSystemExplorerWatcher : IDisposable
{
    private readonly string _rootPath;
    private readonly Action<string?> _onChanged;
    private readonly HashSet<string> _ignoredDirectories;
    private readonly TimeSpan _debounceInterval;
    private readonly Lock _gate = new();
    private readonly HashSet<string> _pendingDirectories = new(StringComparer.OrdinalIgnoreCase);
    private readonly FileSystemWatcher _watcher;
    private readonly Timer _timer;
    private bool _fullRefreshPending;
    private bool _disposed;

    public FileSystemExplorerWatcher(
        string rootPath,
        Action<string?> onChanged,
        IEnumerable<string>? ignoredDirectories = null,
        TimeSpan? debounceInterval = null)
    {
        _rootPath = Path.GetFullPath(rootPath);
        _onChanged = onChanged ?? throw new ArgumentNullException(nameof(onChanged));
        _ignoredDirectories = new HashSet<string>(
            ignoredDirectories ?? [".git"],
            StringComparer.OrdinalIgnoreCase);
        _debounceInterval = debounceInterval ?? TimeSpan.FromMilliseconds(150);

        _timer = new Timer(OnDebounceElapsed, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        _watcher = new FileSystemWatcher(_rootPath)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.CreationTime
        };

        _watcher.Created += OnEntryChanged;
        _watcher.Deleted += OnEntryChanged;
        _watcher.Renamed += OnEntryRenamed;
        _watcher.Error += OnWatcherError;
        _watcher.EnableRaisingEvents = true;
    }

    private void OnEntryChanged(object sender, FileSystemEventArgs e)
    {
        ScheduleForPath(e.FullPath);
    }

    private void OnEntryRenamed(object sender, RenamedEventArgs e)
    {
        ScheduleForPath(e.OldFullPath);
        ScheduleForPath(e.FullPath);
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _fullRefreshPending = true;
            _pendingDirectories.Clear();
            _timer.Change(_debounceInterval, Timeout.InfiniteTimeSpan);
        }
    }

    private void ScheduleForPath(string fullPath)
    {
        if (IsIgnoredPath(fullPath))
        {
            return;
        }

        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory))
        {
            directory = _rootPath;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (!_fullRefreshPending)
            {
                _pendingDirectories.Add(Path.GetFullPath(directory));
            }

            _timer.Change(_debounceInterval, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnDebounceElapsed(object? state)
    {
        string? targetDirectory;
        bool shouldNotify;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (_fullRefreshPending)
            {
                targetDirectory = null;
                shouldNotify = true;
            }
            else if (_pendingDirectories.Count == 1)
            {
                targetDirectory = _pendingDirectories.First();
                shouldNotify = true;
            }
            else if (_pendingDirectories.Count > 1)
            {
                targetDirectory = null;
                shouldNotify = true;
            }
            else
            {
                targetDirectory = null;
                shouldNotify = false;
            }

            _fullRefreshPending = false;
            _pendingDirectories.Clear();
        }

        if (shouldNotify)
        {
            _onChanged(targetDirectory);
        }
    }

    private bool IsIgnoredPath(string fullPath)
    {
        var relative = Path.GetRelativePath(_rootPath, fullPath);
        if (string.IsNullOrEmpty(relative) || relative == ".")
        {
            return false;
        }

        var segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        return segments.Any(segment => _ignoredDirectories.Contains(segment));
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
        _watcher.Created -= OnEntryChanged;
        _watcher.Deleted -= OnEntryChanged;
        _watcher.Renamed -= OnEntryRenamed;
        _watcher.Error -= OnWatcherError;
        _watcher.Dispose();
        _timer.Dispose();
    }
}
