using NetStar.Sdk;

namespace NetStar.Core.Tasks;

/// <summary>
/// Thread-safe registr běžících úloh na pozadí pro zobrazení ve stavovém řádku IDE.
/// </summary>
public sealed class BackgroundTaskService : IBackgroundTaskService
{
    private readonly object _gate = new();
    private readonly Dictionary<string, BackgroundTaskInfo> _tasks = new(StringComparer.Ordinal);

    public IReadOnlyList<BackgroundTaskInfo> ActiveTasks
    {
        get
        {
            lock (_gate)
            {
                return _tasks.Values.ToList();
            }
        }
    }

    public event EventHandler<IReadOnlyList<BackgroundTaskInfo>>? TasksChanged;

    public void Report(BackgroundTaskInfo task)
    {
        ArgumentNullException.ThrowIfNull(task);
        UpdateAndNotify(task.Id, task);
    }

    public void Complete(string taskId, string? detail = null)
    {
        if (string.IsNullOrEmpty(taskId))
        {
            return;
        }

        lock (_gate)
        {
            if (!_tasks.Remove(taskId))
            {
                return;
            }
        }

        NotifyChanged();
    }

    public void Fail(string taskId, string? detail = null)
    {
        if (string.IsNullOrEmpty(taskId))
        {
            return;
        }

        BackgroundTaskInfo? updated = null;
        lock (_gate)
        {
            if (_tasks.TryGetValue(taskId, out var existing))
            {
                updated = existing with { State = BackgroundTaskState.Failed, Detail = detail ?? existing.Detail };
                _tasks.Remove(taskId);
            }
        }

        if (updated is not null)
        {
            NotifyChanged();
        }
    }

    public void Cancel(string taskId)
    {
        if (string.IsNullOrEmpty(taskId))
        {
            return;
        }

        bool removed;
        lock (_gate)
        {
            removed = _tasks.Remove(taskId);
        }

        if (removed)
        {
            NotifyChanged();
        }
    }

    private void UpdateAndNotify(string taskId, BackgroundTaskInfo task)
    {
        lock (_gate)
        {
            if (task.State is BackgroundTaskState.Completed or BackgroundTaskState.Failed or BackgroundTaskState.Cancelled)
            {
                _tasks.Remove(taskId);
            }
            else
            {
                _tasks[taskId] = task;
            }
        }

        NotifyChanged();
    }

    private void NotifyChanged()
    {
        IReadOnlyList<BackgroundTaskInfo> snapshot;
        lock (_gate)
        {
            snapshot = _tasks.Values.ToList();
        }

        TasksChanged?.Invoke(this, snapshot);
    }
}
